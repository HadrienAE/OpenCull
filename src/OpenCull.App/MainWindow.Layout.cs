using OpenCull.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shell;

namespace OpenCull.App;

public partial class MainWindow
{
    private readonly WindowChrome _titleChrome = ThemedWindow.CreateChrome();

    private void CaptionSpace_Changed(object sender, SizeChangedEventArgs e)
    {
        // Center in the window where possible, keeping space for the name on small displays.
        var space = (FrameworkElement)sender;
        var left = space.TranslatePoint(new Point(), TitleBar).X;
        var limit = Math.Max(0, e.NewSize.Width - 140);
        var offset = Math.Clamp(TitleBar.ActualWidth - 2 * left - e.NewSize.Width, -limit, limit);
        ProjectCaption.Margin = new Thickness(Math.Max(0, offset), 0, Math.Max(0, -offset), 0);
    }

    private void UpdateWindowFrame()
    {
        WindowSurface.Margin = ThemedWindow.FrameInset(this, _titleChrome, _fullScreen);
        FitColumns();
    }

    private const double MinMembersWidth = 156;
    private double? _membersWidth;
    private const double MinDetailsWidth = 204;
    private double? _detailsWidth;

    private (bool Gallery, bool Details) _restorePanels = (true, true);
    private GridLength? _hiddenGalleryWidth;

    private void ToggleSide_Click(object sender, RoutedEventArgs e)
    {
        var gallery = GalleryPanel.Visibility == Visibility.Visible;
        var details = DetailsArea.Visibility == Visibility.Visible;
        SetPanels(sender == ToggleGallery ? !gallery : gallery, sender == ToggleDetails ? !details : details);
        _restorePanels = (true, true);
    }

    private void TogglePanels_Click(object sender, RoutedEventArgs e)
    {
        var gallery = GalleryPanel.Visibility == Visibility.Visible;
        var details = DetailsArea.Visibility == Visibility.Visible;
        if (gallery || details)
        {
            _restorePanels = (gallery, details);
            SetPanels(false, false);
        }
        else { SetPanels(_restorePanels.Gallery, _restorePanels.Details); }
    }

    private void SetPanels(bool gallery, bool details)
    {
        GalleryPanel.Visibility = GallerySplitter.Visibility = gallery ? Visibility.Visible : Visibility.Collapsed;
        DetailsArea.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        GalleryColumn.MinWidth = gallery ? 320 : 0;
        if (!gallery)
        {
            _hiddenGalleryWidth ??= GalleryColumn.Width;
            GalleryColumn.Width = new GridLength(0);
        }
        else if (_hiddenGalleryWidth is { } previousWidth)
        {
            GalleryColumn.Width = previousWidth;
            _hiddenGalleryWidth = null;
        }
        GalleryHandleColumn.Width = new GridLength(gallery ? GallerySplitter.Width : 0);
        GalleryDirection.ScaleX = gallery ? 1 : -1;
        DetailsDirection.ScaleX = details ? -1 : 1;
        Grid.SetColumn(ToggleDetails, details ? 4 : 3);
        ToggleDetails.HorizontalAlignment = details ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ToggleGallery.ToolTip = gallery ? UiText.Get("Masquer la photothèque") : UiText.Get("Afficher la photothèque");
        ToggleDetails.ToolTip = details ? UiText.Get("Masquer les détails") : UiText.Get("Afficher les détails");
        PanelsMenu.Header = gallery || details ? UiText.Get("Masquer les panneaux latéraux") : UiText.Get("Restaurer les panneaux latéraux");
        FitColumns();
        if (gallery && PhotoGrid.SelectedItem is { } selected) { PhotoGrid.ScrollIntoView(selected); }
    }

    private void Splitter_DragDelta(object sender, DragDeltaEventArgs e) => ResizePane(sender, e.HorizontalChange);

    private void Splitter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) { return; }
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 30 : 10;
        ResizePane(sender, e.Key == Key.Left ? -step : step);
        e.Handled = true;
    }

    private void ResizePane(object sender, double delta)
    {
        var available = GalleryColumn.ActualWidth + PreviewColumn.ActualWidth;
        if (sender == MembersSplitter || sender == DetailsSplitter)
        {
            var details = sender == DetailsSplitter;
            var column = details ? DetailsColumn : MembersColumn;
            var minimum = details ? MinDetailsWidth : MinMembersWidth;
            var oldWidth = column.ActualWidth;
            var limit = oldWidth + PreviewColumn.ActualWidth - PreviewColumn.MinWidth;
            var widthToApply = Math.Clamp(oldWidth + (details ? -delta : delta), minimum, Math.Max(minimum, limit));
            if (details) { _detailsWidth = widthToApply; }
            else { _membersWidth = widthToApply; }
            column.Width = new GridLength(widthToApply);
            available += oldWidth - widthToApply;
            delta = 0;
        }
        if (GalleryPanel.Visibility != Visibility.Visible) { return; }
        var maximum = Math.Max(GalleryColumn.MinWidth, available - PreviewColumn.MinWidth);
        var width = Math.Clamp(GalleryColumn.ActualWidth + delta, GalleryColumn.MinWidth, maximum);
        // Keep both columns proportional so shrinking the whole window still respects their minima.
        GalleryColumn.Width = new GridLength(width, GridUnitType.Star);
        PreviewColumn.Width = new GridLength(Math.Max(PreviewColumn.MinWidth, available - width), GridUnitType.Star);
    }
}
