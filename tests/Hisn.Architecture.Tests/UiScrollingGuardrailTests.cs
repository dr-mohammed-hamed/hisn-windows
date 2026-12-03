using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Xunit;

namespace Hisn.Architecture.Tests;

[Collection("WpfSta")]
public class UiScrollingGuardrailTests(WpfStaTestFixture wpfSta)
{
    private readonly WpfStaTestFixture _wpfSta = wpfSta;
    [Fact]
    public void NavigationPages_MustNotContainNestedScrollViewer()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/Views"));
        Assert.True(Directory.Exists(viewsDir), $"Views directory not found: {viewsDir}");

        var pageFiles = Directory.GetFiles(viewsDir, "*Page.xaml", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(pageFiles);

        foreach (var pageFile in pageFiles)
        {
            var doc = new XmlDocument();
            doc.Load(pageFile);

            var nsmgr = new XmlNamespaceManager(doc.NameTable);
            nsmgr.AddNamespace("wpf", "http://schemas.microsoft.com/winfx/2006/xaml/presentation");
            nsmgr.AddNamespace("ui", "http://schemas.lepo.co/wpfui/2022/xaml");

            var standardScrollViewers = doc.SelectNodes("//wpf:ScrollViewer", nsmgr);
            Assert.True(
                standardScrollViewers is null || standardScrollViewers.Count == 0,
                $"{Path.GetFileName(pageFile)} must not contain <ScrollViewer>; NavigationView already provides DynamicScrollViewer and an inner ScrollViewer swallows MouseWheel events.");

            var dynamicScrollViewers = doc.SelectNodes("//ui:DynamicScrollViewer", nsmgr);
            Assert.True(
                dynamicScrollViewers is null || dynamicScrollViewers.Count == 0,
                $"{Path.GetFileName(pageFile)} must not contain <ui:DynamicScrollViewer>; NavigationView already hosts pages inside DynamicScrollViewer.");
        }
    }

    [Fact]
    public void NavigationView_PageWithoutInnerScrollViewer_ScrollsOnMouseWheel()
    {
        double verticalOffsetAfterWheel = 0;
        double scrollableHeight = 0;

        _wpfSta.Run(() =>
        {
            var stackPanel = new StackPanel();
            for (int i = 0; i < 30; i++)
            {
                stackPanel.Children.Add(new System.Windows.Controls.TextBlock { Text = $"Item {i}", Height = 50 });
            }

            var page = new Page { Content = stackPanel };
            var nav = new NavigationView
            {
                IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
                PaneDisplayMode = NavigationViewPaneDisplayMode.Left
            };
            nav.MenuItems.Add(new NavigationViewItem { Content = "Test", TargetPageType = typeof(Page) });
            nav.SetPageProviderService(new SinglePageProvider(page));

            var window = new Window
            {
                Width = 900,
                Height = 450,
                Content = nav,
                FlowDirection = FlowDirection.RightToLeft,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Opacity = 0
            };

            window.Loaded += (_, _) =>
            {
                try
                {
                    nav.Navigate(typeof(Page));
                    window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();

                    var presenter = FindVisualChild<NavigationViewContentPresenter>(nav);
                    Assert.NotNull(presenter);
                    var outerScrollViewer = FindVisualChild<DynamicScrollViewer>(presenter);
                    Assert.NotNull(outerScrollViewer);

                    scrollableHeight = outerScrollViewer.ScrollableHeight;

                    var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                    {
                        RoutedEvent = UIElement.MouseWheelEvent,
                        Source = stackPanel
                    };
                    stackPanel.RaiseEvent(args);

                    window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();

                    verticalOffsetAfterWheel = outerScrollViewer.VerticalOffset;
                }
                finally
                {
                    window.Close();
                }
            };

            window.ShowDialog();
        });

        Assert.True(scrollableHeight > 0, $"Expected outer DynamicScrollViewer to be scrollable, got {scrollableHeight}.");
        Assert.True(verticalOffsetAfterWheel > 0, $"Expected MouseWheel to scroll outer DynamicScrollViewer, got offset {verticalOffsetAfterWheel}.");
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

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class SinglePageProvider(Page page) : INavigationViewPageProvider
    {
        public object? GetPage(Type pageType) => page;
    }
}
