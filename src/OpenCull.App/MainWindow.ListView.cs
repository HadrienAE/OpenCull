using OpenCull.Core;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace OpenCull.App;

public sealed class RawPresenceConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is string ? UiText.Get("RAW associé") : "—";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
public sealed class StackLabelConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values[0] is string path
        && values[1] is IReadOnlyDictionary<string, int> sizes && sizes.TryGetValue(path, out var count) && count > 1 ? UiText.Format($"GROUPE · {count} photos") : "";
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public partial class MainWindow
{
    private ItemsPanelTemplate? _mosaicPanel;
    internal bool IsListView { get; private set; }
    private void Mosaic_Click(object sender, RoutedEventArgs e) => SwitchLibraryView(false);
    private void List_Click(object sender, RoutedEventArgs e) => SwitchLibraryView(true);
    internal void SwitchLibraryView(bool list)
    {
        IsListView = list;
        ConfigureLibraryPanel();
        PhotoGrid.ItemTemplate = (DataTemplate)FindResource(list ? "PhotoListRow" : "PhotoTile");
        ScrollViewer.SetHorizontalScrollBarVisibility(PhotoGrid, list ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        ListHeader.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        MosaicModeButton.IsEnabled = list; ListModeButton.IsEnabled = !list;
        PhotoGrid.UpdateLayout();
        if (PhotoGrid.SelectedItem is not null) { PhotoGrid.ScrollIntoView(PhotoGrid.SelectedItem); }
    }
    private void ConfigureLibraryPanel()
    {
        _mosaicPanel ??= PhotoGrid.ItemsPanel;
        if (!IsListView) { PhotoGrid.ItemsPanel = _mosaicPanel; return; }
        if (_sectionMode == SectionMode.None)
        {
            PhotoGrid.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            return;
        }
        var factory = new FrameworkElementFactory(typeof(VirtualizingThumbnailPanel));
        factory.SetValue(VirtualizingThumbnailPanel.ListModeProperty, true);
        PhotoGrid.ItemsPanel = new ItemsPanelTemplate(factory);
    }

    private void Library_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (IsListView && e.HorizontalChange != 0) { ListHeader.ScrollToHorizontalOffset(e.HorizontalOffset); }
    }
}
