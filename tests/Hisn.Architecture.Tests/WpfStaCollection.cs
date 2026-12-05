using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hisn.UI.Converters;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace Hisn.Architecture.Tests;

[CollectionDefinition("WpfSta")]
public sealed class WpfStaTestSuite : ICollectionFixture<WpfStaTestFixture>;

public sealed class WpfStaTestFixture : IDisposable
{
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly Thread _staThread;
    private Dispatcher? _dispatcher;
    private Exception? _startupException;

    public WpfStaTestFixture()
    {
        _staThread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Name = "Hisn.Architecture.Tests.WpfSta"
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
        _ready.Wait();

        if (_startupException is not null)
        {
            _ready.Dispose();
            throw new InvalidOperationException("Failed to initialize WPF STA test fixture.", _startupException);
        }
    }

    public void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_dispatcher is null || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            throw new InvalidOperationException("WPF STA dispatcher is not initialized or has already shut down.");
        }

        Exception? actionException = null;
        _dispatcher.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                actionException = ex;
            }
        });

        if (actionException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(actionException).Throw();
        }
    }

    private void RunMessageLoop()
    {
        try
        {
            if (Application.Current is null)
            {
                var app = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };
                app.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
                app.Resources.MergedDictionaries.Add(new ControlsDictionary());
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Hisn.UI;component/Resources/Styles.xaml", UriKind.Absolute)
                });
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Hisn.UI;component/Resources/Strings.ar.xaml", UriKind.Absolute)
                });
                app.Resources["BoolToVisibility"] = new BooleanToVisibilityConverter();
                app.Resources["StringNotEmptyToVisibility"] = new StringNotEmptyToVisibilityConverter();
                app.Resources["InverseBoolToVisibility"] = new InverseBoolToVisibilityConverter();
                app.Resources["ToneToInfoBarSeverity"] = new ToneToInfoBarSeverityConverter();
                app.Resources["BoolToAppearance"] = new BoolToAppearanceConverter();
            }

            _dispatcher = Dispatcher.CurrentDispatcher;
        }
        catch (Exception ex)
        {
            _startupException = ex;
        }
        finally
        {
            _ready.Set();
        }

        if (_startupException is null)
        {
            Dispatcher.Run();
        }
    }

    public void Dispose()
    {
        _dispatcher?.InvokeShutdown();
        _staThread.Join(TimeSpan.FromSeconds(5));
        _ready.Dispose();
    }
}
