using OpenCull.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Globalization;

namespace OpenCull.App;

/// <summary>Responsive contact sheet with pixel scrolling and one overscan row.</summary>
public sealed class VirtualizingThumbnailPanel : VirtualizingPanel, IScrollInfo
{
    // Two tiles fit in the 320-DIP gallery even with padding and a vertical scrollbar.
    public static readonly DependencyProperty PreferredWidthProperty = DependencyProperty.Register(
        nameof(PreferredWidth), typeof(double), typeof(VirtualizingThumbnailPanel),
        new FrameworkPropertyMetadata(144d, FrameworkPropertyMetadataOptions.AffectsMeasure),
        value => value is double width && width >= 120 && width <= 360);
    public double PreferredWidth
    {
        get => (double)GetValue(PreferredWidthProperty);
        set => SetValue(PreferredWidthProperty, value);
    }
    public static readonly DependencyProperty ListModeProperty = DependencyProperty.Register(
        nameof(ListMode), typeof(bool), typeof(VirtualizingThumbnailPanel), new PropertyMetadata(false));
    public bool ListMode { get => (bool)GetValue(ListModeProperty); set => SetValue(ListModeProperty, value); }
    private static readonly DependencyProperty SectionsProperty = DependencyProperty.RegisterAttached(
        UiText.Get("Sections"), typeof(IReadOnlyList<LibrarySection>), typeof(VirtualizingThumbnailPanel),
        new FrameworkPropertyMetadata(Array.Empty<LibrarySection>(), FrameworkPropertyMetadataOptions.AffectsMeasure));
    internal static void SetSections(ItemsControl owner, IReadOnlyList<LibrarySection> sections) =>
        owner.SetValue(SectionsProperty, sections);
    internal static IReadOnlyList<LibrarySection> GetSections(ItemsControl owner) =>
        (IReadOnlyList<LibrarySection>)owner.GetValue(SectionsProperty);
    private const double HeaderHeight = 36;
    private IReadOnlyList<LibrarySection> _sections = [];
    private double[] _headers = [];
    private double[] _tops = [];
    private int[] _columns = [];
    private int _layoutColumns;
    private double _layoutHeight;
    private double _horizontal;
    private double TileHeight => ListMode ? 80 : PreferredWidth + 40;

    // Section geometry changes only when the catalog, column count or tile size changes.
    private double LayoutSections(IReadOnlyList<LibrarySection> sections, int count)
    {
        if (sections.Count == 0)
        {
            _sections = sections;
            _headers = _tops = [];
            _columns = [];
            return Math.Ceiling((double)count / Columns) * TileHeight;
        }
        if (ReferenceEquals(_sections, sections) && Columns == _layoutColumns && TileHeight == _layoutHeight
            && count == _tops.Length) { return ExtentHeight; }
        _layoutColumns = Columns;
        _layoutHeight = TileHeight;
        _sections = sections;
        _headers = new double[sections.Count];
        _tops = new double[count];
        _columns = new int[count];
        var top = 0d;
        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            _headers[i] = top;
            top += HeaderHeight;
            for (var j = 0; j < section.Length && section.Start + j < count; j++)
            {
                _tops[section.Start + j] = top + j / Columns * TileHeight;
                _columns[section.Start + j] = j % Columns;
            }
            top += Math.Ceiling((double)section.Length / Columns) * TileHeight;
        }
        return top;
    }

    private static int LowerBound(double[] values, double target)
    {
        int lo = 0, hi = values.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (values[mid] < target) { lo = mid + 1; } else { hi = mid; }
        }
        return lo;
    }

    private int HeaderAt(Point point)
    {
        var y = point.Y + _offset;
        var index = LowerBound(_headers, y + 0.001) - 1;
        return index >= 0 && y < _headers[index] + HeaderHeight ? index : -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var index = HeaderAt(e.GetPosition(this));
        if (index < 0) { base.OnMouseLeftButtonDown(e); return; }
        e.Handled = true;
        (Window.GetWindow(this) as MainWindow)?.ToggleSection(_sections[index].Key);
    }

    protected override void OnQueryCursor(QueryCursorEventArgs e)
    {
        if (HeaderAt(Mouse.GetPosition(this)) < 0) { base.OnQueryCursor(e); return; }
        e.Cursor = Cursors.Hand;
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_headers.Length == 0 || ViewportWidth < 100) { return; }
        var ink = (Brush)FindResource("Ink");
        var muted = (Brush)FindResource("Muted");
        var background = (Brush)FindResource("Panel");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        FormattedText Text(string text, Brush brush) =>
            new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, brush, dpi);
        for (var i = LowerBound(_headers, _offset - HeaderHeight); i < _headers.Length; i++)
        {
            var y = _headers[i] - _offset;
            if (y >= ViewportHeight) { break; }
            var section = _sections[i];
            dc.DrawRoundedRectangle(background, null, new Rect(3, y + 3, ViewportWidth - 6, 30), 5, 5);
            var count = Text(section.Photos == 1 ? UiText.Get("1 photo") : UiText.Format($"{section.Photos:N0} photos"), muted);
            var label = Text(section.Label, ink);
            label.MaxTextWidth = Math.Max(1, ViewportWidth - count.Width - 54);
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(Text(section.Collapsed ? "▶" : "▼", muted), new Point(11, y + 10));
            dc.DrawText(label, new Point(30, y + 10));
            dc.DrawText(count, new Point(ViewportWidth - count.Width - 12, y + 10));
        }
    }
    private double _previousHeight = 184;
    private Size _extent;
    private Size _viewport;
    private double _offset;
    private double _tileWidth = 144;

    public int Columns { get; private set; } = 1;
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; } = true;
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _horizontal;
    public double VerticalOffset => _offset;
    public ScrollViewer? ScrollOwner { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : PreferredWidth;
        var height = double.IsFinite(availableSize.Height) ? Math.Max(0, availableSize.Height) : TileHeight;
        var owner = ItemsControl.GetItemsOwner(this);
        var count = owner?.Items.Count ?? 0;
        var columns = ListMode ? 1 : Math.Max(1, (int)(width / PreferredWidth));
        var resizing = columns != Columns || TileHeight != _previousHeight;
        var previousIndex = resizing && _tops.Length > 0
            ? Math.Min(_tops.Length - 1, LowerBound(_tops, _offset - _previousHeight + 0.01)) : -1;
        var previousDelta = previousIndex >= 0 ? _offset - _tops[previousIndex] : 0;
        if (resizing)
        {
            // Keep the first visible photo in the top row while resizing the gallery.
            var anchor = (int)(_offset / _previousHeight) * Columns;
            _offset = anchor / columns * TileHeight + _offset % _previousHeight / _previousHeight * TileHeight;
            _previousHeight = TileHeight;
            Columns = columns;
        }
        _tileWidth = ListMode ? Math.Max(896, width) : width / Columns;
        _viewport = new(width, height);
        _extent = new(ListMode ? _tileWidth : width, LayoutSections(owner == null ? [] : GetSections(owner), count));
        if (previousIndex >= 0 && previousIndex < _tops.Length) { _offset = _tops[previousIndex] + previousDelta; }
        _horizontal = Math.Clamp(_horizontal, 0, ExtentWidth - width);
        InvalidateVisual();
        _offset = Math.Clamp(_offset, 0, Math.Max(0, ExtentHeight - ViewportHeight));
        ScrollOwner?.InvalidateScrollInfo();

        if (count == 0)
        {
            return _viewport;
        }

        var first = Math.Max(0, (int)(_offset / TileHeight) - 1) * Columns;
        var last = Math.Min(count - 1, ((int)Math.Ceiling((_offset + height) / TileHeight) + 1) * Columns - 1);
        if (_tops.Length != 0)
        {
            first = LowerBound(_tops, _offset - 2 * TileHeight);
            last = LowerBound(_tops, _offset + height + TileHeight) - 1;
        }
        // InternalChildren connects a new panel to its generator before the first measure.
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        // A replaced ItemsPanel may receive one last measure after its generator is detached.
        if (generator is null) { return _viewport; }
        // Recycle before realizing, so a large scroll never accumulates all traversed items.
        for (var index = children.Count - 1; index >= 0; index--)
        {
            var position = new GeneratorPosition(index, 0);
            var itemIndex = generator.IndexFromGeneratorPosition(position);
            if (itemIndex < first || itemIndex > last)
            {
                if (generator is IRecyclingItemContainerGenerator recycling)
                {
                    recycling.Recycle(position, 1);
                }
                else
                {
                    generator.Remove(position, 1);
                }

                RemoveInternalChildRange(index, 1);
            }
        }

        if (first > last) { return _viewport; }
        var start = generator.GeneratorPositionFromIndex(first);
        var childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
        using (generator.StartAt(start, GeneratorDirection.Forward, true))
        {
            for (var itemIndex = first; itemIndex <= last; itemIndex++, childIndex++)
            {
                var child = (UIElement)generator.GenerateNext(out var created);
                if (created || !InternalChildren.Contains(child))
                {
                    if (childIndex >= InternalChildren.Count)
                    {
                        AddInternalChild(child);
                    }
                    else
                    {
                        InsertInternalChild(childIndex, child);
                    }

                    generator.PrepareItemContainer(child);
                }

                child.Measure(new(_tileWidth, TileHeight));
            }
        }

        return _viewport;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var index = 0; index < InternalChildren.Count; index++)
        {
            var itemIndex = ItemContainerGenerator.IndexFromGeneratorPosition(new(index, 0));
            var column = _columns.Length == 0 ? itemIndex % Columns : _columns[itemIndex];
            var top = _tops.Length == 0 ? itemIndex / Columns * TileHeight : _tops[itemIndex];
            InternalChildren[index].Arrange(new Rect(column * _tileWidth - _horizontal,
                top - _offset, _tileWidth, TileHeight));
        }

        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        ItemContainerGenerator.RemoveAll();
        RemoveInternalChildRange(0, InternalChildren.Count);
        _offset = 0;
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        if (index < 0) { return; }
        var top = index < _tops.Length ? _tops[index] : index / Columns * TileHeight;
        if (top < _offset)
        {
            SetVerticalOffset(top);
        }
        else if (top + TileHeight > _offset + ViewportHeight)
        {
            SetVerticalOffset(top + TileHeight - ViewportHeight);
        }
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        var child = visual as DependencyObject;
        while (child is not null && VisualTreeHelper.GetParent(child) != this)
        {
            child = VisualTreeHelper.GetParent(child);
        }

        if (child is UIElement element)
        {
            var index = InternalChildren.IndexOf(element);
            if (index >= 0)
            {
                BringIndexIntoView(ItemContainerGenerator.IndexFromGeneratorPosition(new(index, 0)));
            }
        }

        return rectangle;
    }

    public void SetVerticalOffset(double offset)
    {
        if (double.IsNaN(offset))
        {
            return;
        }

        var next = Math.Clamp(offset, 0, Math.Max(0, ExtentHeight - ViewportHeight));
        if (Math.Abs(next - _offset) > 0.01)
        {
            _offset = next;
            ScrollOwner?.InvalidateScrollInfo();
            InvalidateMeasure();
        }
    }

    public void LineUp() => SetVerticalOffset(_offset - TileHeight);
    public void LineDown() => SetVerticalOffset(_offset + TileHeight);
    public void PageUp() => SetVerticalOffset(_offset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(_offset + ViewportHeight);
    public void MouseWheelUp() => SetVerticalOffset(_offset - TileHeight);
    public void MouseWheelDown() => SetVerticalOffset(_offset + TileHeight);
    public void SetHorizontalOffset(double offset)
    {
        if (!ListMode || double.IsNaN(offset)) { return; }
        _horizontal = Math.Clamp(offset, 0, Math.Max(0, ExtentWidth - ViewportWidth));
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateArrange();
    }
    public void LineLeft() => SetHorizontalOffset(_horizontal - 16);
    public void LineRight() => SetHorizontalOffset(_horizontal + 16);
    public void PageLeft() => SetHorizontalOffset(_horizontal - ViewportWidth);
    public void PageRight() => SetHorizontalOffset(_horizontal + ViewportWidth);
    public void MouseWheelLeft() => SetHorizontalOffset(_horizontal - 48);
    public void MouseWheelRight() => SetHorizontalOffset(_horizontal + 48);
}
