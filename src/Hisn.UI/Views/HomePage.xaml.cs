using System.Windows;
using System.Windows.Controls;
using Hisn.UI.ViewModels;

namespace Hisn.UI.Views;

public partial class HomePage : Page, IDisposable
{
    private readonly HomeViewModel _viewModel;
    private CancellationTokenSource? _lifetimeCts;

    public HomePage(HomeViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _lifetimeCts?.Cancel();
            _lifetimeCts?.Dispose();
            _lifetimeCts = new CancellationTokenSource();
            await _viewModel.RefreshStatusIfStaleAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Page unloaded
        }
        catch (Exception)
        {
            // Prevent unhandled exception in async void Loaded handler from crashing WPF Dispatcher
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
    }

    public void Dispose()
    {
        Loaded -= OnPageLoaded;
        Unloaded -= OnPageUnloaded;
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
        GC.SuppressFinalize(this);
    }
}
