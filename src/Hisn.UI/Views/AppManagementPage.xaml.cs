using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Microsoft.Win32;
using Wpf.Ui;

namespace Hisn.UI.Views;

public partial class AppManagementPage : Page, IVirtualizedScrollPage, IDisposable
{
    private sealed record RowIconLoadRegistration(AppRowViewModel Row, CancellationTokenSource Cts);

    private readonly AppManagementViewModel _viewModel;
    private readonly LocalizationService _localizationService;
    private readonly IContentDialogService? _contentDialogService;
    private readonly ConditionalWeakTable<FrameworkElement, RowIconLoadRegistration> _rowIconLoadTokens = [];
    private CancellationTokenSource? _lifetimeCts;

    public AppManagementPage(
        AppManagementViewModel viewModel,
        LocalizationService localizationService,
        IContentDialogService? contentDialogService = null)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _contentDialogService = contentDialogService;

        DataContext = _viewModel;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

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
        try
        {
            if (sender is FrameworkElement element && element.DataContext is AppRowViewModel row)
            {
                await LoadRowIconSafelyAsync(element, row);
            }
        }
        catch (Exception)
        {
            // Never crash the WPF Dispatcher from async void
        }
    }

    private async void OnAppRowDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement element)
            {
                if (e.NewValue is AppRowViewModel row)
                {
                    if (_rowIconLoadTokens.TryGetValue(element, out var active) && ReferenceEquals(active.Row, row))
                    {
                        return;
                    }

                    CancelRowIconLoad(element);
                    await LoadRowIconSafelyAsync(element, row);
                }
                else
                {
                    CancelRowIconLoad(element);
                }
            }
        }
        catch (Exception)
        {
            // Never crash the WPF Dispatcher from async void
        }
    }

    private void CancelRowIconLoad(FrameworkElement element)
    {
        if (_rowIconLoadTokens.TryGetValue(element, out var existing))
        {
            _rowIconLoadTokens.Remove(element);
            existing.Cts.Cancel();
            existing.Cts.Dispose();
        }
    }

    private async Task LoadRowIconSafelyAsync(FrameworkElement container, AppRowViewModel row)
    {
        if (row.HasAppIcon)
        {
            return;
        }

        if (_rowIconLoadTokens.TryGetValue(container, out var active) && ReferenceEquals(active.Row, row))
        {
            return;
        }

        CancelRowIconLoad(container);

        if (_lifetimeCts is not { } lifetimeCts)
        {
            return;
        }

        CancellationTokenSource? rowCts = null;
        try
        {
            rowCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token);
            _rowIconLoadTokens.AddOrUpdate(container, new RowIconLoadRegistration(row, rowCts));
            await _viewModel.EnsureRowIconLoadedAsync(row, rowCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Row recycled or page unloaded
        }
        catch (ObjectDisposedException)
        {
            // Page unloaded concurrently
        }
        catch (Exception)
        {
            // Keep fallback SymbolIcon; never crash the WPF Dispatcher from async void
        }
        finally
        {
            if (rowCts is not null &&
                _rowIconLoadTokens.TryGetValue(container, out var current) &&
                ReferenceEquals(current.Cts, rowCts))
            {
                _rowIconLoadTokens.Remove(container);
            }

            rowCts?.Dispose();
        }
    }

    private async void OnChooseFallbackKeyFileClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new OpenFileDialog
            {
                Filter = _localizationService.GetString("KeyFileDialogFilter"),
                CheckFileExists = true,
                Multiselect = false
            };

            if (picker.ShowDialog() != true)
            {
                return;
            }

            var (ok, content, errKey) = SelfControlKeyDialogHelper.ReadKeyFileSafely(picker.FileName);
            if (!ok || string.IsNullOrWhiteSpace(content))
            {
                _viewModel.GuardianPromptMessage = _localizationService.GetString(errKey ?? "KeyFileInvalidError");
                return;
            }

            _viewModel.GuardianPinInput = content;
            if (_viewModel.AuthorizeAndSaveCommand.CanExecute(null))
            {
                await _viewModel.AuthorizeAndSaveCommand.ExecuteAsync(null);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.ConfirmWarningAsync = ShowWarningDialogAsync;
            if (_contentDialogService is not null && _contentDialogService.GetDialogHostEx() is not null)
            {
                _viewModel.PromptKeyFileAsync = (headerKey, message, ct) =>
                    SelfControlKeyDialogHelper.ShowKeyFileAuthorizationDialogAsync(_contentDialogService, _localizationService, headerKey, message, ct);
            }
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

        _viewModel.PromptKeyFileAsync = null;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        PolicyPopup.IsOpen = false;
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
    }

    private async void OnRestrictionModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (sender is ComboBox combo &&
                (combo.IsDropDownOpen || combo.IsKeyboardFocusWithin) &&
                combo.Tag is AppRowViewModel row &&
                combo.SelectedValue is AppRestrictionMode nextMode)
            {
                await _viewModel.SetAppRestrictionModeAsync(
                    row,
                    nextMode,
                    _lifetimeCts?.Token ?? CancellationToken.None);
                if (combo.SelectedValue is AppRestrictionMode currentSelected && currentSelected != row.RestrictionMode)
                {
                    combo.SelectedValue = row.RestrictionMode;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // View unloaded during restriction mode change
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
        Loaded -= OnPageLoaded;
        Unloaded -= OnPageUnloaded;
        if (ReferenceEquals(_viewModel.ConfirmWarningAsync?.Target, this))
        {
            _viewModel.ConfirmWarningAsync = null;
        }

        _viewModel.PromptKeyFileAsync = null;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
        GC.SuppressFinalize(this);
    }
}
