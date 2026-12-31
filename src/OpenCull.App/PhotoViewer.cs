using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCull.Core;

namespace OpenCull.App;

/// <summary>A clipped, interactive image surface. Zoom and pan never decode an image.</summary>
public sealed class PhotoViewer : FrameworkElement
{
    private static readonly Dictionary<(int Size, bool Plus), Cursor> Magnifiers = new();

    private bool ClickResetsZoom => Viewport.RelativeZoom > 1.000001;

    private bool _selectRegion;
    private void UpdateCursor() => Cursor = _dragPosition is not null ? (_selectRegion ? Cursors.Cross : Cursors.SizeAll)
        : Source is null ? Cursors.Arrow : Magnifier(!ClickResetsZoom);

    private Cursor Magnifier(bool plus)
    {
        var size = Math.Clamp((int)Math.Round(32 * VisualTreeHelper.GetDpi(this).DpiScaleX), 32, 255);
        if (Magnifiers.TryGetValue((size, plus), out var cursor)) { return cursor; }
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(size / 32d, size / 32d));
            var center = new Point(10, 10);
            foreach (var outline in new[] { true, false })
            {
                var pen = new Pen(outline ? Brushes.Black : Brushes.White, outline ? 3.2 : 1.6)
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                context.DrawLine(pen, new Point(15.5, 15.5), new Point(21, 21));
                context.DrawEllipse(null, pen, center, 7.5, 7.5);
                context.DrawLine(pen, new Point(7, 10), new Point(13, 10));
                if (plus) { context.DrawLine(pen, new Point(10, 7), new Point(10, 13)); }
            }
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var png = new System.IO.MemoryStream();
        encoder.Save(png);
        using var stream = new System.IO.MemoryStream();
        using var writer = new System.IO.BinaryWriter(stream);
        // Single PNG-backed CUR entry with its hotspot at the lens center.
        var hotspot = (byte)Math.Round(size * 10 / 32d);
        writer.Write(new byte[] { 0, 0, 2, 0, 1, 0, (byte)size, (byte)size, 0, 0, hotspot, 0, hotspot, 0 });
        writer.Write((int)png.Length);
        writer.Write(22);
        png.WriteTo(stream);
        stream.Position = 0;
        return Magnifiers[(size, plus)] = new Cursor(stream, scaleWithDpi: false);
    }

    private static readonly DependencyProperty CanvasBrushProperty = DependencyProperty.Register(
        "CanvasBrush", typeof(Brush), typeof(PhotoViewer), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));
    private Point? _pressPosition;
    private Point? _dragPosition;

    public PhotoViewer()
    {
        SetResourceReference(CanvasBrushProperty, "PhotoCanvas");
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, UiText.Get("Photo : clic pour zoomer ou ajuster, molette pour zoomer, glisser pour déplacer"));
    }

    public PhotoViewport Viewport { get; } = new();
    public BitmapSource? Source { get; private set; }
    public bool PreserveRelativeZoomOnResize { get; set; }
    public event EventHandler? ViewChanged;

    public void SetImage(BitmapSource source, int originalWidth, int originalHeight, bool nativeSize)
    {
        StopDragging();
        Source = source;
        UpdateViewportSize();
        Viewport.SetImage(originalWidth, originalHeight);
        if (nativeSize)
        {
            Viewport.NativeSize();
        }

        NotifyChanged();
    }

    public void ReplaceBitmap(BitmapSource source)
    {
        Source = source;
        NotifyChanged();
    }

    public void Clear()
    {
        StopDragging();
        Source = null;
        Viewport.Clear();
        NotifyChanged();
    }

    public void Fit()
    {
        Viewport.Fit();
        NotifyChanged();
    }

    public void ZoomAt(double zoom, Point point)
    {
        Viewport.ZoomAt(zoom, point.X, point.Y);
        NotifyChanged();
    }

    public void ZoomTo(double zoom) => ZoomAt(zoom, new(ActualWidth / 2, ActualHeight / 2));

    public void NativeSize()
    {
        Viewport.NativeSize();
        NotifyChanged();
    }

    public void ZoomRelativeTo(double ratio)
    {
        Viewport.ZoomRelativeAt(ratio, ActualWidth / 2, ActualHeight / 2);
        NotifyChanged();
    }

    public void PanBy(Vector delta)
    {
        Viewport.PanBy(delta.X, delta.Y);
        NotifyChanged();
    }

    public void SynchronizeFrom(PhotoViewer source, bool relativeToFit = false)
    {
        Viewport.SynchronizeFrom(source.Viewport, relativeToFit);
        NotifyChanged();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle((Brush)GetValue(CanvasBrushProperty), null,
            new Rect(0, 0, ActualWidth, ActualHeight));
        if (Source is not null)
        {
            var bounds = Viewport.Bounds;
            drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
            drawingContext.DrawImage(Source, new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
            if (_selectRegion && _dragPosition is { } end && SelectionRect(end) is { IsEmpty: false } selection)
            {
                drawingContext.DrawRectangle(null, new Pen(Brushes.Black, 3), selection);
                drawingContext.DrawRectangle(new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), new Pen(Brushes.White, 1), selection);
            }
            drawingContext.Pop();
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateViewportSize();
        NotifyChanged();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateViewportSize();
        NotifyChanged();
    }

    private void UpdateViewportSize()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var relative = Viewport.RelativeZoom;
        var preserve = PreserveRelativeZoomOnResize && Viewport.HasImage && !Viewport.IsFitMode;
        Viewport.Resize(ActualWidth, ActualHeight, dpi.DpiScaleX, dpi.DpiScaleY);
        // Paired viewers resize sequentially; keep their shared percentage stable during layout.
        if (preserve) { Viewport.ZoomRelativeAt(relative, ActualWidth / 2, ActualHeight / 2); }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Source is null)
        {
            return;
        }

        StopDragging();
        ZoomAt(Viewport.Zoom * Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (Source is null)
        {
            return;
        }

        if (CaptureMouse()) { BeginGesture(e.GetPosition(this), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); }
        e.Handled = true;
    }

    internal void BeginGesture(Point position, bool shift = false)
    {
        _pressPosition = position;
        _dragPosition = null;
        _selectRegion = shift || !Viewport.CanPan;
    }

    private Rect SelectionRect(Point end)
    {
        if (_pressPosition is not { } start) { return Rect.Empty; }
        var b = Viewport.Bounds;
        var image = new Rect(b.X, b.Y, b.Width, b.Height);
        var visible = Rect.Intersect(image, new Rect(RenderSize));
        return Rect.Intersect(visible, new Rect(start, end));
    }

    private static bool IsDrag(Point origin, Point current) =>
        Math.Abs(current.X - origin.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(current.Y - origin.Y) >= SystemParameters.MinimumVerticalDragDistance;

    internal void MoveGesture(Point position)
    {
        if (_pressPosition is not { } origin || (_dragPosition is null && !IsDrag(origin, position))) { return; }
        var previous = _dragPosition ?? origin;
        _dragPosition = position;
        if (_selectRegion) { UpdateCursor(); InvalidateVisual(); }
        else if (Viewport.CanPan) { PanBy(position - previous); }
    }

    internal void EndGesture(Point position)
    {
        if (_pressPosition is not { } origin) { return; }
        var clicked = _dragPosition is null && !IsDrag(origin, position);
        var region = _selectRegion ? SelectionRect(position) : Rect.Empty;
        StopDragging();
        if (!clicked && Source != null && region.Width >= SystemParameters.MinimumHorizontalDragDistance &&
            region.Height >= SystemParameters.MinimumVerticalDragDistance)
        {
            Viewport.ZoomToRegion(new(region.X, region.Y, region.Width, region.Height));
            NotifyChanged();
            return;
        }
        if (!clicked || Source is null) { return; }
        if (ClickResetsZoom) { Fit(); return; }
        var bounds = Viewport.Bounds;
        if (!new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height).Contains(origin)) { return; }
        ZoomAt(Viewport.FitZoom * 2, origin);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressPosition is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            MoveGesture(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_pressPosition is not null)
        {
            EndGesture(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _pressPosition = _dragPosition = null;
        InvalidateVisual();
        UpdateCursor();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var action = KeyboardShortcuts.Current.Resolve(e.Key == Key.System ? e.SystemKey : e.Key,
            Keyboard.Modifiers, ShortcutContext.Viewer);
        if (action is not null && ExecuteShortcut(action)) { e.Handled = true; }
    }

    internal bool ExecuteShortcut(string action)
    {
        if (Source is null) { return false; }
        switch (action)
        {
            case "panLeft": PanBy(new(40, 0)); break;
            case "panRight": PanBy(new(-40, 0)); break;
            case "panUp": PanBy(new(0, 40)); break;
            case "panDown": PanBy(new(0, -40)); break;
            case "zoomIn": ZoomTo(Viewport.Zoom * 1.2); break;
            case "zoomOut": ZoomTo(Viewport.Zoom / 1.2); break;
            case "fit": Fit(); break;
            case "native": NativeSize(); break;
            default: return false;
        }
        return true;
    }

    private void StopDragging()
    {
        _pressPosition = _dragPosition = null;
        UpdateCursor();
        InvalidateVisual();
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private void NotifyChanged()
    {
        UpdateCursor();
        RenderOptions.SetBitmapScalingMode(this,
            Viewport.Zoom >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }
}
