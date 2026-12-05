using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Hisn.UI.Views;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;
using Xunit;

namespace Hisn.Architecture.Tests;

[Collection("WpfSta")]
public class UiFlowDirectionGuardrailTests(WpfStaTestFixture wpfSta)
{
    private readonly WpfStaTestFixture _wpfSta = wpfSta;

    [Fact]
    public void MainWindow_InitialArabicStartupAndLanguageSwitching_KeepsPagesAlignedWithLanguageFlowDirection()
    {
        _wpfSta.Run(() =>
        {
            var services = new ServiceCollection();
            services.AddSingleton<LocalizationService>();
            services.AddSingleton<Hisn.UI.Services.ThemeService>();
            services.AddSingleton<IIpcClient, OfflineStubIpcClient>();
            services.AddSingleton<INavigationViewPageProvider, DependencyInjectionNavigationViewPageProvider>();
            services.AddSingleton<INavigationService, NavigationService>();
            services.AddSingleton<ISnackbarService, SnackbarService>();
            services.AddSingleton<IContentDialogService, ContentDialogService>();
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<HomeViewModel>();
            services.AddSingleton<SelfControlViewModel>();
            services.AddSingleton<AppManagementViewModel>();
            services.AddSingleton<AccountabilityViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<MainWindow>();
            services.AddTransient<HomePage>();
            services.AddTransient<SelfControlPage>();
            services.AddTransient<AppManagementPage>();
            services.AddTransient<AccountabilityPage>();
            services.AddTransient<SettingsPage>();

            using var provider = services.BuildServiceProvider();
            var localization = provider.GetRequiredService<LocalizationService>();
            var mainWindow = provider.GetRequiredService<MainWindow>();
            var previousMainWindow = Application.Current.MainWindow;
            Application.Current.MainWindow = mainWindow;

            mainWindow.ShowInTaskbar = false;
            mainWindow.ShowActivated = false;
            mainWindow.Opacity = 0;

            var frame = new DispatcherFrame();
            Exception? testException = null;
            var initialLanguage = localization.CurrentLanguage;

            mainWindow.Loaded += (_, _) =>
            {
                try
                {
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    mainWindow.UpdateLayout();

                    var nav = Assert.IsType<NavigationView>(mainWindow.FindName("RootNavigation"));

                    // 1. Initial Arabic startup must already propagate RightToLeft into DynamicScrollViewer & HomePage
                    AssertFlowDirection<HomePage>(mainWindow, nav, FlowDirection.RightToLeft);

                    // 2. Navigating to another page while in Arabic must remain RightToLeft
                    nav.Navigate(typeof(SettingsPage));
                    PumpUi(mainWindow);
                    AssertFlowDirection<SettingsPage>(mainWindow, nav, FlowDirection.RightToLeft);

                    // 3. Switching to English must switch window, scroll container, and active page to LeftToRight
                    localization.ApplyLanguage(SupportedLanguage.English);
                    PumpUi(mainWindow);
                    AssertFlowDirection<SettingsPage>(mainWindow, nav, FlowDirection.LeftToRight);

                    // 4. Navigating to another page while in English must remain LeftToRight
                    nav.Navigate(typeof(SelfControlPage));
                    PumpUi(mainWindow);
                    AssertFlowDirection<SelfControlPage>(mainWindow, nav, FlowDirection.LeftToRight);

                    nav.Navigate(typeof(AppManagementPage));
                    PumpUi(mainWindow);
                    AssertFlowDirection<AppManagementPage>(mainWindow, nav, FlowDirection.LeftToRight);

                    // 5. Switching back to Arabic must restore RightToLeft everywhere
                    localization.ApplyLanguage(SupportedLanguage.Arabic);
                    PumpUi(mainWindow);
                    AssertFlowDirection<AppManagementPage>(mainWindow, nav, FlowDirection.RightToLeft);

                    // 6. Navigating again in Arabic must remain RightToLeft
                    nav.Navigate(typeof(AccountabilityPage));
                    PumpUi(mainWindow);
                    AssertFlowDirection<AccountabilityPage>(mainWindow, nav, FlowDirection.RightToLeft);
                }
                catch (Exception ex)
                {
                    testException = ex;
                }
                finally
                {
                    mainWindow.Hide();
                    frame.Continue = false;
                }
            };

            try
            {
                mainWindow.Show();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                if (localization.CurrentLanguage != initialLanguage)
                {
                    localization.ApplyLanguage(initialLanguage);
                }

                if (mainWindow.FindName("TrayIcon") is IDisposable trayIcon)
                {
                    trayIcon.Dispose();
                }

                Wpf.Ui.Appearance.SystemThemeWatcher.UnWatch(mainWindow);
                Application.Current.MainWindow = previousMainWindow;
            }

            if (testException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(testException).Throw();
            }
        });
    }

    private static void PumpUi(MainWindow mainWindow)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        mainWindow.UpdateLayout();
    }

    private static void AssertFlowDirection<TPage>(MainWindow mainWindow, NavigationView nav, FlowDirection expected)
        where TPage : Page
    {
        Assert.Equal(expected, mainWindow.FlowDirection);

        var presenter = FindVisualChild<NavigationViewContentPresenter>(nav);
        Assert.NotNull(presenter);
        Assert.Equal(expected, presenter.FlowDirection);

        var scrollViewer = FindVisualChild<DynamicScrollViewer>(presenter);
        Assert.NotNull(scrollViewer);
        Assert.Equal(expected, scrollViewer.FlowDirection);

        var page = FindVisualChild<TPage>(scrollViewer);
        Assert.NotNull(page);
        Assert.Equal(expected, page.FlowDirection);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualChild<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class OfflineStubIpcClient : IIpcClient, IDisposable
    {
        public Task<bool> PingServiceAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult<ProtectionSnapshotDto?>(null);
        public Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(DevicePolicyBundle policy, ProtectionTransitionToken? token = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShieldResult>>([]);
        public Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(string reason, ProtectionTransitionToken? transitionToken, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShieldResult>>([]);
        public Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult<GuardianStatusDto?>(null);
        public Task<SetGuardianLockResultDto> SetGuardianLockAsync(string? newPin, int cooldownMinutes, string? currentPin, ProtectionTransitionToken? transitionToken = null, CancellationToken cancellationToken = default) => Task.FromResult(new SetGuardianLockResultDto(false, "Offline", null));
        public Task<UnlockTokenResultDto> RequestUnlockTokenAsync(string? pin, string reason, CancellationToken cancellationToken = default) => Task.FromResult(new UnlockTokenResultDto(false, "Offline", null, null, 0));
        public Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(string outputDirectory, CancellationToken cancellationToken = default) => Task.FromResult(new DiagnosticsExportResultDto(false, null, "Offline"));
        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default) => Task.FromResult<GetManagedAppsResponseDto?>(null);
        public Task<InspectAppFileResponseDto> InspectAppFileAsync(string filePath, CancellationToken cancellationToken = default) => Task.FromResult(new InspectAppFileResponseDto(false, null, "Offline"));
        public Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult<UninstallStatusDto?>(null);
        public Task<UninstallStatusDto?> RequestUninstallAsync(string reason, CancellationToken cancellationToken = default) => Task.FromResult<UninstallStatusDto?>(null);
        public Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default) => Task.FromResult<UninstallStatusDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void Dispose() { }
    }
}
