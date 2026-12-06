using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Hisn.UI.Views;

public partial class MainWindow : FluentWindow
{
    private readonly LocalizationService _localizationService;
    private readonly Hisn.UI.Services.ThemeService? _themeService;
    private bool _isExplicitExit;
    private bool _hasInitialNavigated;
    private bool _isThemeWatcherActive;
    private NavigationViewContentPresenter? _cachedContentPresenter;
    private DynamicScrollViewer? _cachedOuterScrollViewer;

    public MainWindow(
        MainViewModel viewModel,
        LocalizationService localizationService,
        INavigationService navigationService,
        INavigationViewPageProvider pageProvider,
        ISnackbarService? snackbarService = null,
        IContentDialogService? contentDialogService = null,
        Hisn.UI.Services.ThemeService? themeService = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(navigationService);
        ArgumentNullException.ThrowIfNull(pageProvider);
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _themeService = themeService;

        InitializeComponent();
        DataContext = viewModel;
        snackbarService?.SetSnackbarPresenter(SnackbarPresenter);
        contentDialogService?.SetDialogHost(RootContentDialog);

        SyncSystemThemeWatcher();
        if (_themeService is not null)
        {
            _themeService.ThemeChanged += OnThemeChanged;
        }

        if (Application.Current is not null)
        {
            Application.Current.SessionEnding += OnSessionEnding;
        }

        _localizationService.LanguageChanged += OnLanguageChanged;
        navigationService.SetNavigationControl(RootNavigation);
        RootNavigation.SetPageProviderService(pageProvider);
        RootNavigation.Navigated += OnRootNavigationNavigated;
        Loaded += (_, _) =>
        {
            if (!_hasInitialNavigated)
            {
                _hasInitialNavigated = true;
                RootNavigation.Navigate(typeof(HomePage));
            }

            ApplyCurrentFlowDirection();
            if (!TrayIcon.IsRegistered)
            {
                TrayIcon.Register();
            }
        };
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _isExplicitExit = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        Rect workArea = SystemParameters.WorkArea;

        if (Height > workArea.Height)
        {
            Height = Math.Max(MinHeight, workArea.Height * 0.9);
        }

        if (Width > workArea.Width)
        {
            Width = Math.Max(MinWidth, workArea.Width * 0.9);
        }

        Top = Math.Max(workArea.Top, (workArea.Height - Height) / 2 + workArea.Top);
        Left = Math.Max(workArea.Left, (workArea.Width - Width) / 2 + workArea.Left);
    }

    public void StartMinimizedToTray()
    {
        new WindowInteropHelper(this).EnsureHandle();
        if (!TrayIcon.IsRegistered)
        {
            TrayIcon.Register();
        }

        ApplyCurrentFlowDirection();
    }

    public void RestoreWindow()
    {
        ShowInTaskbar = true;
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ApplyCurrentFlowDirection();
        Activate();
        Focus();
    }

    public void ExitApplication()
    {
        _isExplicitExit = true;
        TrayIcon.Dispose();
        Application.Current.Shutdown();
    }

    private void OnTrayIconLeftClick(object sender, RoutedEventArgs e)
    {
        RestoreWindow();
    }

    private void OnTrayIconLeftDoubleClick(object sender, RoutedEventArgs e)
    {
        RestoreWindow();
    }

    private void OnTrayOpenClick(object sender, RoutedEventArgs e)
    {
        RestoreWindow();
    }

    private void OnTrayExitClick(object sender, RoutedEventArgs e)
    {
        ExitApplication();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExplicitExit)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        TrayIcon.Dispose();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _localizationService.LanguageChanged -= OnLanguageChanged;
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        RootNavigation.Navigated -= OnRootNavigationNavigated;

        if (Application.Current is not null)
        {
            Application.Current.SessionEnding -= OnSessionEnding;
        }

        if (_isThemeWatcherActive)
        {
            SystemThemeWatcher.UnWatch(this);
            _isThemeWatcherActive = false;
        }

        TrayIcon.Dispose();
        base.OnClosed(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        SyncSystemThemeWatcher();
    }

    private void SyncSystemThemeWatcher()
    {
        var shouldWatch = (_themeService?.CurrentTheme ?? AppThemePreference.System) == AppThemePreference.System;
        if (shouldWatch && !_isThemeWatcherActive)
        {
            SystemThemeWatcher.Watch(this);
            _isThemeWatcherActive = true;
        }
        else if (!shouldWatch && _isThemeWatcherActive)
        {
            SystemThemeWatcher.UnWatch(this);
            _isThemeWatcherActive = false;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyCurrentFlowDirection();
    }

    private void OnRootNavigationNavigated(NavigationView sender, NavigatedEventArgs args)
    {
        ApplyCurrentFlowDirection();
        ApplyPageScrollMode(args.Page);
    }

    private (NavigationViewContentPresenter? Presenter, DynamicScrollViewer? ScrollViewer) GetNavigationContainers()
    {
        if (_cachedContentPresenter is null || VisualTreeHelper.GetParent(_cachedContentPresenter) is null)
        {
            _cachedContentPresenter = FindVisualChild<NavigationViewContentPresenter>(RootNavigation);
            _cachedOuterScrollViewer = null;
        }

        if (_cachedContentPresenter is not null &&
            (_cachedOuterScrollViewer is null || VisualTreeHelper.GetParent(_cachedOuterScrollViewer) is null))
        {
            _cachedOuterScrollViewer = FindVisualChild<DynamicScrollViewer>(_cachedContentPresenter);
        }

        return (_cachedContentPresenter, _cachedOuterScrollViewer);
    }

    private void ApplyPageScrollMode(object? navigatedPage)
    {
        var (presenter, scrollViewer) = GetNavigationContainers();
        if (presenter is null || scrollViewer is null)
        {
            return;
        }

        var activePage = navigatedPage ?? presenter.Content;
        if (activePage is IVirtualizedScrollPage)
        {
            scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            if (activePage is FrameworkElement pageElement)
            {
                pageElement.VerticalAlignment = VerticalAlignment.Stretch;
            }
        }
        else
        {
            scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
    }

    private void ApplyCurrentFlowDirection()
    {
        var direction = _localizationService.CurrentLanguage == SupportedLanguage.Arabic
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        if (FlowDirection != direction)
        {
            FlowDirection = direction;
        }

        // NavigationViewContentPresenter derives from Frame (InheritanceBehavior.SkipToAppNow),
        // which prevents its DynamicScrollViewer template child and navigated Pages from inheriting
        // MainWindow.FlowDirection on initial load.
        var (presenter, scrollViewer) = GetNavigationContainers();
        if (presenter is not null)
        {
            if (scrollViewer is not null &&
                scrollViewer.FlowDirection != direction)
            {
                scrollViewer.FlowDirection = direction;
            }

            if (presenter.Content is FrameworkElement pageContent &&
                pageContent.FlowDirection != direction)
            {
                pageContent.FlowDirection = direction;
            }
        }

        if (TrayIcon.Menu is { } trayMenu && trayMenu.FlowDirection != direction)
        {
            trayMenu.FlowDirection = direction;
        }

        if (SnackbarPresenter.FlowDirection != direction)
        {
            SnackbarPresenter.FlowDirection = direction;
        }

        if (RootContentDialog.FlowDirection != direction)
        {
            RootContentDialog.FlowDirection = direction;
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
}
