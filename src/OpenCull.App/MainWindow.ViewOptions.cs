using OpenCull.Core;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Logging;

namespace OpenCull.App;

public partial class MainWindow
{
    private bool _fullScreen;
    private WindowState _priorState;
    public static readonly DependencyProperty TileSizeProperty = DependencyProperty.Register(
        nameof(TileSize), typeof(double), typeof(MainWindow), new PropertyMetadata(144d));
    public double TileSize => (double)GetValue(TileSizeProperty);

    private void FitColumns()
    {
        if (DetailsColumn is null) { return; }
        var expanded = GroupPanel.Visibility == Visibility.Visible;
        if (PreviewArea != null && ToggleDetails != null)
        {
            PreviewArea.Margin = new Thickness(
                !_fullScreen && !expanded && GalleryPanel.Visibility == Visibility.Collapsed ? ToggleGallery.Width : 0,
                0, !_fullScreen && DetailsArea.Visibility == Visibility.Collapsed ? ToggleDetails.Width : 0, 0);
        }
        var compact = ActualWidth < 1100;
        PreviewColumn.MinWidth = compact && expanded ? 180 : 280;
        // The grid can still be wider than the viewport after shrinking a previously enlarged group.
        var viewport = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot((FrameworkElement)Content).Width;
        var maximum = viewport - WindowSurface.Margin.Left - WindowSurface.Margin.Right - GalleryColumn.MinWidth - GalleryHandleColumn.Width.Value
            - PreviewColumn.MinWidth;
        var defaultWidth = compact ? expanded ? 204 : 208 : 232;
        var detailsLimit = Math.Max(MinDetailsWidth, maximum - (expanded ? MinMembersWidth : 0));
        DetailsColumn.Width = new GridLength(DetailsArea?.Visibility == Visibility.Collapsed ? 0
            : Math.Clamp(_detailsWidth ?? defaultWidth, MinDetailsWidth, detailsLimit));
        maximum -= DetailsColumn.Width.Value;
        var preferred = _membersWidth ?? (compact ? 164 : 210);
        MembersColumn.Width = new GridLength(expanded ? Math.Clamp(preferred, MinMembersWidth, Math.Max(MinMembersWidth, maximum)) : 0);
    }

    private void SetTileSize(double size)
    {
        SetValue(TileSizeProperty, size);
        SmallTiles.IsChecked = size == 144;
        MediumTiles.IsChecked = size == 192;
        LargeTiles.IsChecked = size == 256;
    }

    private void ChooseSize(object sender, RoutedEventArgs e)
    {
        SetTileSize(int.Parse((string)((MenuItem)sender).Tag));
        if (IsListView) { SwitchLibraryView(false); }
    }

    private AutoAdvance _advanceMode;

    private void SetAdvanceMode(AutoAdvance mode)
    {
        _advanceMode = mode;
        foreach (MenuItem item in AdvanceMenu.Items) { item.IsChecked = (AutoAdvance)item.Tag == mode; }
        UpdateAdvanceHeader();
    }

    private void UpdateAdvanceHeader()
    {
        var choice = AdvanceOptions.Choices.First(item => item.Mode == _advanceMode);
        AdvanceMenu.Header = $"{choice.Label} ▾";
    }

    private bool _whitePreview;
    private void TogglePreviewBackground(object sender, RoutedEventArgs e) => SetPreviewBackground(!_whitePreview);

    private void SetPreviewBackground(bool white)
    {
        _whitePreview = white;
        var action = white ? UiText.Get("Passer au fond sombre") : UiText.Get("Passer au fond blanc");
        PreviewBackgroundButton.ToolTip = action;
        System.Windows.Automation.AutomationProperties.SetName(PreviewBackgroundButton, action);
        if (white)
        {
            PreviewArea.Resources["PhotoCanvas"] = Brushes.White;
            PreviewArea.Resources["CanvasText"] = Brushes.Black;
        }
        else
        {
            PreviewArea.Resources.Remove("PhotoCanvas");
            PreviewArea.Resources.Remove("CanvasText");
        }
    }

    private sealed record Layout(double Ratio, double Size, bool List, string? Theme, bool? Light = null,
        AutoAdvance AdvanceMode = AutoAdvance.Off, bool? UseDefaultTheme = null, double? MembersWidth = null,
        bool WhitePreview = false, double? DetailsWidth = null);
    private static string LayoutPath => Path.ChangeExtension(RecentFile, "layout.json");

    private void LoadLayout()
    {
        SetTileSize(144);
        foreach (var choice in AdvanceOptions.Choices)
        {
            var item = new MenuItem { Header = choice.Label, Tag = choice.Mode, IsCheckable = true };
            item.Click += (_, _) => SetAdvanceMode(choice.Mode);
            AdvanceMenu.Items.Add(item);
        }
        SetAdvanceMode(AutoAdvance.Off);
        var theme = AppTheme.Argent;
        try
        {
            if (!File.Exists(LayoutPath) || JsonSerializer.Deserialize<Layout>(File.ReadAllText(LayoutPath)) is not { } layout) { return; }
            if (layout.Ratio is > 0 and < 1)
            {
                GalleryColumn.Width = new GridLength(layout.Ratio, GridUnitType.Star);
                PreviewColumn.Width = new GridLength(1 - layout.Ratio, GridUnitType.Star);
            }
            if (layout.Size is 144 or 192 or 256) { SetTileSize(layout.Size); }
            _membersWidth = layout.MembersWidth;
            _detailsWidth = layout.DetailsWidth;
            _whitePreview = layout.WhitePreview;
            if (layout.List) { SwitchLibraryView(true); }
            if (Enum.IsDefined(layout.AdvanceMode)) { SetAdvanceMode(layout.AdvanceMode); }
            // Older layouts stored Iris even when the user had never chosen a theme.
            if (Enum.TryParse<AppTheme>(layout.Theme, out var saved) && Enum.IsDefined(saved))
            {
                if (!(layout.UseDefaultTheme ?? (saved == AppTheme.Iris))) { theme = saved; }
            }
            else if (layout.Light == true) { theme = AppTheme.Porcelaine; }
        }
        catch (Exception error) { _logger.LogWarning(error, "Cannot restore layout"); }
        finally { SetTheme(theme); SetPreviewBackground(_whitePreview); }
    }

    private void SaveLayout()
    {
        try
        {
            var gallery = (_hiddenGalleryWidth ?? GalleryColumn.Width).Value;
            var layout = new Layout(gallery / (gallery + PreviewColumn.Width.Value), TileSize, IsListView, _theme.ToString(),
                AdvanceMode: _advanceMode, UseDefaultTheme: _theme == AppTheme.Argent, MembersWidth: _membersWidth,
                WhitePreview: _whitePreview, DetailsWidth: _detailsWidth);
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutPath)!);
            File.WriteAllText(LayoutPath, JsonSerializer.Serialize(layout));
        }
        catch (Exception error) { _logger.LogWarning(error, "Cannot save layout"); }
    }

    private void ToggleFullScreen(object sender, RoutedEventArgs e)
    {
        _fullScreen = !_fullScreen;
        if (_fullScreen) { _priorState = WindowState; }
        WindowState = WindowState.Normal;
        TitleBar.Visibility = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, _fullScreen ? null : _titleChrome);
        WindowStyle = _fullScreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = _fullScreen ? WindowState.Maximized : _priorState;
        Grid.SetRow(Workspace, _fullScreen ? 0 : 1);
        Grid.SetRowSpan(Workspace, _fullScreen ? 3 : 1);
        Grid.SetColumn(PreviewArea, _fullScreen ? 0 : 3);
        Grid.SetColumnSpan(PreviewArea, _fullScreen ? 5 : 1);
        foreach (var panel in new FrameworkElement[] { Workspace, LibraryArea, PreviewArea })
        {
            Panel.SetZIndex(panel, _fullScreen ? 10 : 0);
        }
        LeaveFull.Visibility = _fullScreen ? Visibility.Visible : Visibility.Collapsed;
        ToggleGallery.Visibility = ToggleDetails.Visibility = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        FitColumns();
        PhotoGrid.Focus();
    }

    private void ShowStatistics(object sender, RoutedEventArgs e)
    {
        var summary = _classificationSummary;
        var rows = new StackPanel { Margin = new Thickness(22) };
        var title = new TextBlock { Text = UiText.Format($"Total  {summary.Total:N0}     Catégorisées  {summary.Classified:N0}     Notes  {summary.Rated:N0}") };
        title.SetResourceReference(StyleProperty, "DialogHeading");
        rows.Children.Add(title);
        void Row(string label, int count)
        {
            var line = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            line.Children.Add(new TextBlock { Text = label, Width = 165, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = label });
            var value = new TextBlock { Text = count.ToString("N0"), Width = 72, TextAlignment = TextAlignment.Right };
            DockPanel.SetDock(value, Dock.Right);
            line.Children.Add(value);
            var bar = new ProgressBar { Height = 6, Maximum = Math.Max(1, summary.Total), Value = count };
            bar.SetResourceReference(ForegroundProperty, "Accent");
            line.Children.Add(bar);
            rows.Children.Add(line);
        }
        foreach (var category in AvailableCategories) { Row(CategoryChoices[(int)category], summary.RatingCounts([category]).Sum()); }
        rows.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 4) });
        var counts = summary.RatingCounts(AvailableCategories);
        for (var i = 0; i <= 5; i++) { Row(i == 0 ? UiText.Get("Sans note") : new string('★', i), counts[i]); }
        rows.Children.Add(new Button { Content = UiText.Get("Fermer"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) });
        new ThemedWindow
        {
            Owner = this, Title = UiText.Get("Statistiques du projet"), Width = 540, SizeToContent = SizeToContent.Height,
            MaxHeight = ActualHeight * .9, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, Foreground = Foreground, Content = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        }.ShowModal();
    }
}
