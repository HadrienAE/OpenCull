using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenCull.App;

public sealed class ZoomOverview : FrameworkElement
{
    protected override Size MeasureOverride(Size availableSize) =>
        new(0, double.IsFinite(availableSize.Width) ? Math.Min(MaxHeight, availableSize.Width * 2 / 3) : MinHeight);

    private PhotoViewer? _viewer;
    private Rect _image = Rect.Empty;
    private double _scale;
    private Vector _grabOffset;
    private Point FrameCenter => new(ViewFrame.X + ViewFrame.Width / 2, ViewFrame.Y + ViewFrame.Height / 2);
    internal Rect ViewFrame { get; private set; }

    internal void Update(PhotoViewer viewer)
    {
        if (IsMouseCaptured && (viewer != _viewer || !viewer.Viewport.CanPan)) { ReleaseMouseCapture(); }
        _viewer = viewer;
        Cursor = viewer.Viewport.CanPan ? Cursors.Hand : Cursors.Arrow;
        UpdateGeometry();
        InvalidateVisual();
    }

    internal bool BeginPan(Point position)
    {
        if (_viewer?.Viewport.CanPan != true || !_image.Contains(position) || ViewFrame.IsEmpty) { return false; }
        _grabOffset = ViewFrame.Contains(position) ? position - FrameCenter : default;
        MoveFrame(position);
        return true;
    }

    internal void MoveFrame(Point position)
    {
        if (_viewer is null || _scale <= 0 || ViewFrame.IsEmpty) { return; }
        var target = position - _grabOffset;
        _viewer.PanBy((FrameCenter - target) / _scale);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (BeginPan(e.GetPosition(this))) { CaptureMouse(); e.Handled = true; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) { return; }
        if (e.LeftButton != MouseButtonState.Pressed) { ReleaseMouseCapture(); return; }
        MoveFrame(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) { return; }
        MoveFrame(e.GetPosition(this));
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateGeometry();
    }

    private void UpdateGeometry()
    {
        _image = ViewFrame = Rect.Empty;
        if (_viewer?.Source is null || ActualWidth <= 0 || ActualHeight <= 0) { return; }
        var viewport = _viewer.Viewport;
        var bounds = viewport.Bounds;
        double scale = Math.Min(ActualWidth / bounds.Width, ActualHeight / bounds.Height);
        _scale = scale;
        var image = new Rect((ActualWidth - bounds.Width * scale) / 2, (ActualHeight - bounds.Height * scale) / 2,
            bounds.Width * scale, bounds.Height * scale);
        _image = image;
        ViewFrame = Rect.Intersect(image, new Rect(image.X - bounds.X * scale, image.Y - bounds.Y * scale,
            viewport.ViewWidth * scale, viewport.ViewHeight * scale));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_viewer?.Source is not { } photo || _image.IsEmpty) { return; }
        dc.DrawImage(photo, _image);
        if (ViewFrame.IsEmpty) { return; }
        dc.DrawRectangle(null, new Pen(Brushes.Black, 3), ViewFrame);
        dc.DrawRectangle(null, new Pen(Brushes.Red, 1.5), ViewFrame);
    }
}
