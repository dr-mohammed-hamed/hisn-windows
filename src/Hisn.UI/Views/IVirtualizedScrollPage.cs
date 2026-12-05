namespace Hisn.UI.Views;

/// <summary>
/// Marker interface for pages that manage their own virtualized scrolling viewport
/// (e.g., via a virtualized <see cref="System.Windows.Controls.ListBox"/> in a <c>*</c> Grid row).
/// When navigated to, <see cref="MainWindow"/> disables the outer <c>DynamicScrollViewer</c>
/// vertical scrollbar so WPF does not measure the page with infinite height.
/// </summary>
public interface IVirtualizedScrollPage;
