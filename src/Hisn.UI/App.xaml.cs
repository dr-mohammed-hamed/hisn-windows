using System.Threading;
using System.Windows;
using Hisn.Ipc.Contracts;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Hisn.UI.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wpf.Ui;
using Wpf.Ui.Abstractions;

namespace Hisn.UI;

public partial class App : Application, IDisposable
{
    private const string MutexName = @"Local\HisnUI_SingleInstance_Mutex";
    private const string ActivationEventName = @"Local\HisnUI_Activation_Event";

    private readonly IHost _host;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activationEvent;
    private RegisteredWaitHandle? _registeredWaitHandle;
    private bool _ownsMutex;
    private bool _disposed;

    public App()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                // Core Services
                services.AddSingleton<LocalizationService>();
                services.AddSingleton<Hisn.UI.Services.ThemeService>();
                services.AddSingleton<IIpcClient, NamedPipeIpcClient>();
                services.AddSingleton<AppIconLoaderService>();

                // WPF-UI Navigation & Feedback Services
                services.AddSingleton<INavigationViewPageProvider, DependencyInjectionNavigationViewPageProvider>();
                services.AddSingleton<INavigationService, NavigationService>();
                services.AddSingleton<ISnackbarService, SnackbarService>();
                services.AddSingleton<IContentDialogService, ContentDialogService>();

                // ViewModels
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<HomeViewModel>();
                services.AddSingleton<SelfControlViewModel>();
                services.AddSingleton<AppManagementViewModel>();
                services.AddSingleton<AccountabilityViewModel>();
                services.AddSingleton<SettingsViewModel>();

                // Views
                services.AddSingleton<MainWindow>();
                services.AddTransient<HomePage>();
                services.AddTransient<SelfControlPage>();
                services.AddTransient<AppManagementPage>();
                services.AddTransient<AccountabilityPage>();
                services.AddTransient<SettingsPage>();
            })
            .Build();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, MutexName, out createdNew);
        }
        catch (AbandonedMutexException)
        {
            createdNew = true;
        }
        catch (UnauthorizedAccessException)
        {
            createdNew = false;
        }

        if (!createdNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ActivationEventName);
                existingEvent.Set();
            }
            catch (Exception)
            {
                // Silently swallow if event cannot be opened or signaled
            }

            Shutdown();
            return;
        }

        _ownsMutex = true;
        _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);

        _host.Start();
        _host.Services.GetRequiredService<Hisn.UI.Services.ThemeService>().Initialize();

        var startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        var mainWindow = _host.Services.GetRequiredService<MainWindow>();

        _registeredWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activationEvent,
            (_, _) =>
            {
                Dispatcher.InvokeAsync(mainWindow.RestoreWindow);
            },
            null,
            Timeout.Infinite,
            false);

        if (startMinimized)
        {
            mainWindow.StartMinimizedToTray();
        }
        else
        {
            mainWindow.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex)
        {
            try
            {
                Task.Run(() => _host.StopAsync(TimeSpan.FromSeconds(3))).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
            }
        }

        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            _registeredWaitHandle?.Unregister(null);
            _registeredWaitHandle = null;

            if (_activationEvent is not null)
            {
                _activationEvent.Dispose();
                _activationEvent = null;
            }

            if (_singleInstanceMutex is not null)
            {
                if (_ownsMutex)
                {
                    try
                    {
                        _singleInstanceMutex.ReleaseMutex();
                    }
                    catch (ApplicationException)
                    {
                    }
                }

                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
            }

            _host.Dispose();
        }

        _disposed = true;
    }
}
