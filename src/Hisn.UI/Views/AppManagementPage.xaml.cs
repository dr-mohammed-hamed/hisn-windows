using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Microsoft.Win32;

namespace Hisn.UI.Views;

public partial class AppManagementPage : Page, IVirtualizedScrollPage, IDisposable
{
    private readonly AppManagementViewModel _viewModel;
    private readonly LocalizationService _localizationService;
    private CancellationTokenSource? _lifetimeCts;

    public AppManagementPage(AppManagementViewModel viewModel, LocalizationService localizationService)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));

        DataContext = _viewModel;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnPinCleared(object? sender, EventArgs e) => GuardianPinBox.Password = string.Empty;

    private void OnPolicyMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is UIElement anchor)
        {
            PolicyPopup.PlacementTarget = anchor;
        }

        PolicyPopup.IsOpen = !PolicyPopup.IsOpen;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppManagementViewModel.IsGuardianPromptVisible) &&
            _viewModel.IsGuardianPromptVisible &&
            PolicyPopup.IsOpen)
        {
            PolicyPopup.IsOpen = false;
        }
    }

    private async void OnAppRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppRowViewModel row })
        {
            await LoadRowIconSafelyAsync(row);
        }
    }

    private async void OnAppRowDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is AppRowViewModel row)
        {
            await LoadRowIconSafelyAsync(row);
        }
    }

    private async Task LoadRowIconSafelyAsync(AppRowViewModel row)
    {
        try
        {
            await _viewModel.EnsureRowIconLoadedAsync(row, _lifetimeCts?.Token ?? CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // Page unloaded
        }
        catch (Exception)
        {
            // Keep fallback SymbolIcon; never crash the WPF Dispatcher from async void
        }
    }

    private void OnGuardianPinChanged(object sender, RoutedEventArgs e)
    {
        if (sender is Wpf.Ui.Controls.PasswordBox box)
        {
            _viewModel.GuardianPinInput = box.Password;
        }
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.ConfirmWarningAsync = ShowWarningDialogAsync;
            _viewModel.PinInputCleared -= OnPinCleared;
            _viewModel.PinInputCleared += OnPinCleared;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _lifetimeCts?.Cancel();
            _lifetimeCts?.Dispose();
            _lifetimeCts = new CancellationTokenSource();
            await _viewModel.LoadAppsIfStaleAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            // View unloaded during load
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = ex.Message;
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_viewModel.ConfirmWarningAsync?.Target, this))
        {
            _viewModel.ConfirmWarningAsync = null;
        }

        _viewModel.PinInputCleared -= OnPinCleared;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        PolicyPopup.IsOpen = false;
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
    }

    private async void OnAppToggleClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: AppRowViewModel row })
            {
                await _viewModel.ToggleAppAsync(
                    row,
                    desiredAllowed: row.IsAllowed,
                    cancellationToken: _lifetimeCts?.Token ?? CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // View unloaded during toggle
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnAddExeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Filter = _localizationService.GetString("AppsFileDialogFilter"),
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName))
            {
                await _viewModel.AddManualAppAsync(
                    dialog.FileName,
                    _lifetimeCts?.Token ?? CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // View unloaded during inspection
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = ex.Message;
        }
    }

    private async Task<bool> ShowWarningDialogAsync(string title, string body)
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = body,
            PrimaryButtonText = _localizationService.GetString("AppsWarnDialogConfirm"),
            CloseButtonText = _localizationService.GetString("AppsWarnDialogCancel")
        };

        var result = await box.ShowDialogAsync(
            cancellationToken: _lifetimeCts?.Token ?? CancellationToken.None);
        return result == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    public void Dispose()
    {
        if (ReferenceEquals(_viewModel.ConfirmWarningAsync?.Target, this))
        {
            _viewModel.ConfirmWarningAsync = null;
        }

        _viewModel.PinInputCleared -= OnPinCleared;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
        GC.SuppressFinalize(this);
    }
}
