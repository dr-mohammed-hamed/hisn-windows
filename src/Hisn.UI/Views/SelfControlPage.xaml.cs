using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Hisn.UI.Views;

public partial class SelfControlPage : Page, IDisposable
{
    private readonly SelfControlViewModel _viewModel;
    private readonly LocalizationService? _localizationService;
    private readonly IContentDialogService? _contentDialogService;
    private readonly DispatcherTimer _suggestionDebounceTimer;
    private CancellationTokenSource? _lifetimeCts;
    private string _pendingSuggestionText = string.Empty;
    private bool _suppressNextQuerySubmit;

    public SelfControlPage(
        SelfControlViewModel viewModel,
        LocalizationService? localizationService = null,
        IContentDialogService? contentDialogService = null)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _localizationService = localizationService;
        _contentDialogService = contentDialogService ?? viewModel.ContentDialogService;
        DataContext = _viewModel;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;

        _suggestionDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _suggestionDebounceTimer.Tick += OnSuggestionDebounceTick;
    }

    private void OnPinCleared(object? sender, EventArgs e) => GuardianPinBox.Password = string.Empty;

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _lifetimeCts?.Cancel();
            _lifetimeCts?.Dispose();
            _lifetimeCts = new CancellationTokenSource();

            _viewModel.PinInputCleared -= OnPinCleared;
            _viewModel.PinInputCleared += OnPinCleared;

            if (_contentDialogService is not null &&
                _contentDialogService.GetDialogHostEx() is not null)
            {
                _viewModel.PromptGuardianAuthorizationAsync = ShowGuardianDialogAsync;
            }

            await _viewModel.LoadPolicyIfStaleAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Page unloaded
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = ex.Message;
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_viewModel.PromptGuardianAuthorizationAsync?.Target, this))
        {
            _viewModel.PromptGuardianAuthorizationAsync = null;
        }

        _suggestionDebounceTimer.Stop();
        _viewModel.PinInputCleared -= OnPinCleared;
        CancelActiveViewModelCommands();
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
    }

    private void CancelActiveViewModelCommands()
    {
        _viewModel.LoadPolicyCommand.Cancel();
        _viewModel.ToggleQuickServiceCommand.Cancel();
        _viewModel.SubmitBlockedInputCommand.Cancel();
        _viewModel.SelectSuggestionCommand.Cancel();
        _viewModel.AcceptSuggestedDomainFixCommand.Cancel();
        _viewModel.RemoveBlockedItemCommand.Cancel();
        _viewModel.EnableLocalDnsNowCommand.Cancel();
        _viewModel.SubmitAllowedInputCommand.Cancel();
        _viewModel.RemoveAllowedDomainCommand.Cancel();
        _viewModel.AuthorizeAndSaveCommand.Cancel();
    }

    private void OnGuardianPinChanged(object sender, RoutedEventArgs e)
    {
        if (sender is Wpf.Ui.Controls.PasswordBox box)
        {
            _viewModel.GuardianPinInput = box.Password;
        }
    }

    private async void OnGuardianPinKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_viewModel.AuthorizeAndSaveCommand.CanExecute(null))
                {
                    await _viewModel.AuthorizeAndSaveCommand.ExecuteAsync(null);
                }
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (_viewModel.CancelGuardianPromptCommand.CanExecute(null))
                {
                    _viewModel.CancelGuardianPromptCommand.Execute(null);
                }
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

    private void OnSmartInputTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        _suppressNextQuerySubmit = false;
        var text = args.Text ?? string.Empty;
        _pendingSuggestionText = text;

        if (string.IsNullOrWhiteSpace(text))
        {
            _suggestionDebounceTimer.Stop();
            ApplySuggestionInput(text);
            return;
        }

        _suggestionDebounceTimer.Stop();
        _suggestionDebounceTimer.Start();
    }

    private void OnSuggestionDebounceTick(object? sender, EventArgs e)
    {
        _suggestionDebounceTimer.Stop();
        ApplySuggestionInput(_pendingSuggestionText);
    }

    private void ApplySuggestionInput(string text)
    {
        if (!string.Equals(_viewModel.NewBlockedDomain, text, StringComparison.Ordinal))
        {
            _viewModel.NewBlockedDomain = text;
        }

        SmartBlockInputBox.IsSuggestionListOpen = !string.IsNullOrWhiteSpace(text) && _viewModel.Suggestions.Count > 0;
    }

    private async void OnSmartInputSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        try
        {
            _suggestionDebounceTimer.Stop();
            sender.IsSuggestionListOpen = false;
            if (args.SelectedItem is SiteSuggestionItem item)
            {
                _suppressNextQuerySubmit = true;
                _ = Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() => _suppressNextQuerySubmit = false));
                await _viewModel.SelectSuggestionCommand.ExecuteAsync(item);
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

    private async void OnSmartInputQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_suppressNextQuerySubmit)
        {
            _suppressNextQuerySubmit = false;
            return;
        }

        try
        {
            _suggestionDebounceTimer.Stop();
            sender.IsSuggestionListOpen = false;
            await _viewModel.SubmitBlockedInputCommand.ExecuteAsync(args.QueryText);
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

    private async void OnAllowedInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        try
        {
            e.Handled = true;
            await _viewModel.SubmitAllowedInputCommand.ExecuteAsync(null);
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

    private async Task<GuardianAuthorizationDialogResult> ShowGuardianDialogAsync(
        GuardianAuthorizationDialogRequest request,
        CancellationToken cancellationToken)
    {
        if (_contentDialogService is null)
        {
            return new GuardianAuthorizationDialogResult(false, null);
        }

        var flowDirection = _localizationService?.CurrentLanguage == SupportedLanguage.English
            ? FlowDirection.LeftToRight
            : FlowDirection.RightToLeft;

        var bodyStack = new StackPanel
        {
            FlowDirection = flowDirection
        };

        var messageBlock = new Wpf.Ui.Controls.TextBlock
        {
            Text = request.Message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, request.HasPin ? 12 : 0)
        };
        bodyStack.Children.Add(messageBlock);

        Wpf.Ui.Controls.PasswordBox? pinBox = null;
        if (request.HasPin)
        {
            pinBox = new Wpf.Ui.Controls.PasswordBox
            {
                PlaceholderText = GetLocalizedString("PinPlaceholder"),
                FlowDirection = FlowDirection.LeftToRight,
                Width = 280,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            pinBox.Loaded += static (s, _) => (s as UIElement)?.Focus();
            bodyStack.Children.Add(pinBox);
        }

        var dialog = new ContentDialog
        {
            Title = GetLocalizedString("GuardianAuthHeader"),
            Content = bodyStack,
            PrimaryButtonText = GetLocalizedString("BtnAuthorizeAndSave"),
            CloseButtonText = GetLocalizedString("BtnCancelAction"),
            DefaultButton = ContentDialogButton.Primary,
            FlowDirection = flowDirection
        };

        var lifetimeToken = CancellationToken.None;
        if (_lifetimeCts is { } cts)
        {
            try
            {
                lifetimeToken = cts.Token;
            }
            catch (ObjectDisposedException)
            {
                return new GuardianAuthorizationDialogResult(false, null);
            }
        }

        if (lifetimeToken.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            return new GuardianAuthorizationDialogResult(false, null);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            lifetimeToken);

        var result = await _contentDialogService.ShowAsync(dialog, linkedCts.Token);
        var enteredPin = pinBox?.Password;
        if (pinBox is not null)
        {
            pinBox.Password = string.Empty;
        }

        return new GuardianAuthorizationDialogResult(
            Confirmed: result == ContentDialogResult.Primary,
            Pin: enteredPin);
    }

    private string GetLocalizedString(string key) =>
        _localizationService?.GetString(key) ?? (Application.Current?.TryFindResource(key) as string ?? key);

    private void OnInnerListPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject listControl || e.Handled)
        {
            return;
        }

        var innerScrollViewer = FindVisualChild<ScrollViewer>(listControl);
        var shouldForwardToParent = innerScrollViewer is null ||
            innerScrollViewer.ScrollableHeight <= 0 ||
            (e.Delta > 0 && innerScrollViewer.VerticalOffset <= 0) ||
            (e.Delta < 0 && innerScrollViewer.VerticalOffset >= innerScrollViewer.ScrollableHeight);

        if (!shouldForwardToParent)
        {
            return;
        }

        e.Handled = true;
        var parentEventArgs = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };

        if (VisualTreeHelper.GetParent(listControl) is UIElement parentElement)
        {
            parentElement.RaiseEvent(parentEventArgs);
        }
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

    public void Dispose()
    {
        Loaded -= OnPageLoaded;
        Unloaded -= OnPageUnloaded;
        _suggestionDebounceTimer.Stop();
        _suggestionDebounceTimer.Tick -= OnSuggestionDebounceTick;
        if (ReferenceEquals(_viewModel.PromptGuardianAuthorizationAsync?.Target, this))
        {
            _viewModel.PromptGuardianAuthorizationAsync = null;
        }

        _viewModel.PinInputCleared -= OnPinCleared;
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
        GC.SuppressFinalize(this);
    }
}
