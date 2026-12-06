using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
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
public sealed class UiPerformanceGuardrailTests(WpfStaTestFixture wpfSta)
{
    private readonly WpfStaTestFixture _wpfSta = wpfSta;

    [Fact]
    public void AppManagementPage_With500Apps_VirtualizesVisualContainersAndDisablesOuterScroll()
    {
        int totalItems = 0;
        int realizedContainers = 0;
        ScrollBarVisibility appsPageOuterScroll = ScrollBarVisibility.Visible;
        ScrollBarVisibility homePageOuterScroll = ScrollBarVisibility.Disabled;

        _wpfSta.Run(() =>
        {
            var stubIpc = new FiveHundredAppsIpcClient();
            var services = new ServiceCollection();
            services.AddSingleton<LocalizationService>();
            services.AddSingleton<Hisn.UI.Services.ThemeService>();
            services.AddSingleton<IIpcClient>(stubIpc);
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
            services.AddSingleton<HomePage>();
            services.AddSingleton<SelfControlPage>();
            services.AddSingleton<AppManagementPage>();
            services.AddSingleton<AccountabilityPage>();
            services.AddSingleton<SettingsPage>();

            using var provider = services.BuildServiceProvider();
            var mainWindow = provider.GetRequiredService<MainWindow>();
            var previousMainWindow = Application.Current.MainWindow;
            Application.Current.MainWindow = mainWindow;

            mainWindow.ShowInTaskbar = false;
            mainWindow.ShowActivated = false;
            mainWindow.Opacity = 0;

            var frame = new DispatcherFrame();
            Exception? testException = null;

            mainWindow.Loaded += async (_, _) =>
            {
                try
                {
                    var nav = Assert.IsType<NavigationView>(mainWindow.FindName("RootNavigation"));
                    PumpUi(mainWindow);

                    var presenter = FindVisualChild<NavigationViewContentPresenter>(nav);
                    Assert.NotNull(presenter);
                    var outerScroll = FindVisualChild<DynamicScrollViewer>(presenter);
                    Assert.NotNull(outerScroll);
                    homePageOuterScroll = outerScroll.VerticalScrollBarVisibility;

                    var appsVm = provider.GetRequiredService<AppManagementViewModel>();
                    await appsVm.LoadAppsAsync();

                    nav.Navigate(typeof(AppManagementPage));
                    PumpUi(mainWindow);

                    appsPageOuterScroll = outerScroll.VerticalScrollBarVisibility;
                    totalItems = appsVm.FilteredApps.Count;

                    var page = Assert.IsType<AppManagementPage>(presenter.Content);
                    var listBox = FindVisualChild<ListBox>(page);
                    Assert.NotNull(listBox);
                    realizedContainers = CountVisualChildren<ListBoxItem>(listBox);
                }
                catch (Exception ex)
                {
                    testException = ex;
                }
                finally
                {
                    mainWindow.Hide();
                    if (mainWindow.FindName("TrayIcon") is IDisposable trayIcon)
                    {
                        trayIcon.Dispose();
                    }

                    Wpf.Ui.Appearance.SystemThemeWatcher.UnWatch(mainWindow);
                    Application.Current.MainWindow = previousMainWindow;
                    frame.Continue = false;
                }
            };

            mainWindow.Show();
            Dispatcher.PushFrame(frame);

            if (testException is not null)
            {
                throw new InvalidOperationException("WPF virtualization test failed.", testException);
            }
        });

        Assert.Equal(500, totalItems);
        Assert.Equal(ScrollBarVisibility.Auto, homePageOuterScroll);
        Assert.Equal(ScrollBarVisibility.Disabled, appsPageOuterScroll);
        Assert.InRange(realizedContainers, 1, 60);
    }

    [Fact]
    public void NavigationView_ReusesSingletonPageInstancesAcrossNavigation()
    {
        HomePage? firstHomePage = null;
        HomePage? secondHomePage = null;

        _wpfSta.Run(() =>
        {
            var stubIpc = new FiveHundredAppsIpcClient();
            var services = new ServiceCollection();
            services.AddSingleton<LocalizationService>();
            services.AddSingleton<Hisn.UI.Services.ThemeService>();
            services.AddSingleton<IIpcClient>(stubIpc);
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
            services.AddSingleton<HomePage>();
            services.AddSingleton<SelfControlPage>();
            services.AddSingleton<AppManagementPage>();
            services.AddSingleton<AccountabilityPage>();
            services.AddSingleton<SettingsPage>();

            using var provider = services.BuildServiceProvider();
            var mainWindow = provider.GetRequiredService<MainWindow>();
            var previousMainWindow = Application.Current.MainWindow;
            Application.Current.MainWindow = mainWindow;

            mainWindow.ShowInTaskbar = false;
            mainWindow.ShowActivated = false;
            mainWindow.Opacity = 0;

            var frame = new DispatcherFrame();
            Exception? testException = null;

            mainWindow.Loaded += (_, _) =>
            {
                try
                {
                    var nav = Assert.IsType<NavigationView>(mainWindow.FindName("RootNavigation"));
                    PumpUi(mainWindow);

                    var presenter = FindVisualChild<NavigationViewContentPresenter>(nav);
                    Assert.NotNull(presenter);

                    firstHomePage = Assert.IsType<HomePage>(presenter.Content);

                    nav.Navigate(typeof(SelfControlPage));
                    PumpUi(mainWindow);
                    Assert.IsType<SelfControlPage>(presenter.Content);

                    nav.Navigate(typeof(HomePage));
                    PumpUi(mainWindow);
                    secondHomePage = Assert.IsType<HomePage>(presenter.Content);
                }
                catch (Exception ex)
                {
                    testException = ex;
                }
                finally
                {
                    mainWindow.Hide();
                    if (mainWindow.FindName("TrayIcon") is IDisposable trayIcon)
                    {
                        trayIcon.Dispose();
                    }

                    Wpf.Ui.Appearance.SystemThemeWatcher.UnWatch(mainWindow);
                    Application.Current.MainWindow = previousMainWindow;
                    frame.Continue = false;
                }
            };

            mainWindow.Show();
            Dispatcher.PushFrame(frame);

            if (testException is not null)
            {
                throw new InvalidOperationException("WPF singleton page navigation test failed.", testException);
            }
        });

        Assert.NotNull(firstHomePage);
        Assert.Same(firstHomePage, secondHomePage);
    }

    [Fact]
    public void NavigationPages_DynamicListsMustUseVirtualizedControls()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/Views"));
        Assert.True(Directory.Exists(viewsDir), $"Views directory not found: {viewsDir}");

        // Small fixed-size summary lists explicitly allowlisted (max ~6 items).
        var allowlistedItemsControlPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "HomePage.xaml"
        };

        var pageFiles = Directory.GetFiles(viewsDir, "*Page.xaml", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(pageFiles);

        foreach (var pageFile in pageFiles)
        {
            var fileName = Path.GetFileName(pageFile);
            var doc = new XmlDocument();
            doc.Load(pageFile);

            var nsmgr = new XmlNamespaceManager(doc.NameTable);
            nsmgr.AddNamespace("wpf", "http://schemas.microsoft.com/winfx/2006/xaml/presentation");

            if (!allowlistedItemsControlPages.Contains(fileName))
            {
                var itemsControls = doc.SelectNodes("//wpf:ItemsControl", nsmgr);
                Assert.True(
                    itemsControls is null || itemsControls.Count == 0,
                    $"{fileName} must not use <ItemsControl> for dynamic lists; use a virtualized <ListBox> or <ListView> instead.");
            }

            var listBoxes = doc.SelectNodes("//wpf:ListBox | //wpf:ListView", nsmgr);
            if (listBoxes is not null)
            {
                foreach (XmlNode node in listBoxes)
                {
                    var isVirtualizing = node.Attributes?["VirtualizingPanel.IsVirtualizing"]?.Value
                        ?? node.Attributes?["VirtualizingStackPanel.IsVirtualizing"]?.Value;
                    var canContentScroll = node.Attributes?["ScrollViewer.CanContentScroll"]?.Value;

                    Assert.True(
                        string.Equals(isVirtualizing, "True", StringComparison.OrdinalIgnoreCase),
                        $"{fileName} contains a <{node.LocalName}> without VirtualizingPanel.IsVirtualizing=\"True\".");
                    Assert.True(
                        string.Equals(canContentScroll, "True", StringComparison.OrdinalIgnoreCase),
                        $"{fileName} contains a <{node.LocalName}> without ScrollViewer.CanContentScroll=\"True\".");
                }
            }
        }
    }

    [Fact]
    public void ViewModels_MustNotBlockUiThreadOrUseClearAddLoops()
    {
        var vmDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/ViewModels"));
        Assert.True(Directory.Exists(vmDir), $"ViewModels directory not found: {vmDir}");

        var vmFiles = Directory.GetFiles(vmDir, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(vmFiles);

        var syncWaitPattern = new Regex(@"\.(Result|Wait\(|GetAwaiter\(\)\.GetResult\(\))", RegexOptions.Compiled);
        var clearAddPattern = new Regex(@"\b(\w+)\.Clear\(\);\s*foreach\s*\([^)]+\)\s*\{\s*\1\.Add\(", RegexOptions.Compiled | RegexOptions.Singleline);

        foreach (var vmFile in vmFiles)
        {
            var content = File.ReadAllText(vmFile);
            var fileName = Path.GetFileName(vmFile);

            Assert.False(
                syncWaitPattern.IsMatch(content),
                $"{fileName} must not block the UI thread synchronously (.Result / .Wait() / .GetAwaiter().GetResult()).");

            Assert.False(
                clearAddPattern.IsMatch(content),
                $"{fileName} must use RangeObservableCollection<T>.ReplaceAll(...) instead of Clear() + foreach Add().");
        }
    }

    private static void PumpUi(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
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

    private static int CountVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = 0;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T)
            {
                count++;
            }

            count += CountVisualChildren<T>(child);
        }

        return count;
    }

    private sealed class FiveHundredAppsIpcClient : IIpcClient
    {
        private readonly IReadOnlyList<ManagedAppItemDto> _apps = Enumerable.Range(1, 500)
            .Select(i => new ManagedAppItemDto(
                $@"C:\Apps\App{i:D3}\app{i:D3}.exe",
                $"Sample Application {i:D3}",
                AppTrustTier.UserManaged,
                IsAllowed: i % 2 == 0,
                IsRunning: false,
                SignatureStatus: AppSignatureStatus.ValidSigned,
                PublisherName: "Sample Publisher",
                WarningReasonKey: null))
            .ToArray();

        public Task<bool> PingServiceAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<ProtectionSnapshotDto?>(null);

        public Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(DevicePolicyBundle policy, ProtectionTransitionToken? token = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ShieldResult>>([]);

        public Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(string reason, ProtectionTransitionToken? transitionToken, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ShieldResult>>([]);

        public Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<GuardianStatusDto?>(null);

        public Task<SetGuardianLockResultDto> SetGuardianLockAsync(string? newPin, int cooldownMinutes, string? currentPin, ProtectionTransitionToken? transitionToken = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new SetGuardianLockResultDto(false, "Offline", null));

        public Task<UnlockTokenResultDto> RequestUnlockTokenAsync(string? pin, string reason, CancellationToken cancellationToken = default)
            => Task.FromResult(new UnlockTokenResultDto(false, "Offline", null, null, 0));

        public Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(string outputDirectory, CancellationToken cancellationToken = default)
            => Task.FromResult(new DiagnosticsExportResultDto(false, null, "Offline"));

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default)
            => GetManagedAppsAsync(forceRefresh: false, cancellationToken);

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(bool forceRefresh, CancellationToken cancellationToken = default)
            => Task.FromResult<GetManagedAppsResponseDto?>(new GetManagedAppsResponseDto(false, _apps));

        public Task<InspectAppFileResponseDto> InspectAppFileAsync(string filePath, CancellationToken cancellationToken = default)
            => Task.FromResult(new InspectAppFileResponseDto(false, null, "Offline"));

        public Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> RequestUninstallAsync(string reason, CancellationToken cancellationToken = default)
            => Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<UninstallStatusDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
