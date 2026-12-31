namespace OpenCull.Core;

public readonly record struct ImageBounds(double X, double Y, double Width, double Height);

/// <summary>Screen geometry in DIPs; zoom 1 means one source pixel per physical screen pixel.</summary>
public sealed class PhotoViewport
{
    private const double MaximumFitScale = 32;
    public const double MaximumRelativeZoom = 50;
    public double MaximumZoom => FitZoom * MaximumRelativeZoom;
    public int ImageWidth { get; private set; }
    public int ImageHeight { get; private set; }
    public double ViewWidth { get; private set; }
    public double ViewHeight { get; private set; }
    public double DpiScaleX { get; private set; } = 1;
    public double DpiScaleY { get; private set; } = 1;
    public double Zoom { get; private set; } = 1;
    public double CenterX { get; private set; }
    public double CenterY { get; private set; }
    public bool IsFitMode { get; private set; } = true;
    public bool HasImage => ImageWidth > 0 && ImageHeight > 0;
    public double FitZoom => HasImage && ViewWidth > 0 && ViewHeight > 0
        ? Math.Min(MaximumFitScale, Math.Min(ViewWidth * DpiScaleX / ImageWidth, ViewHeight * DpiScaleY / ImageHeight))
        : 1;
    public double MinimumZoom => FitZoom;
    private bool _native;
    /// <summary>User-facing scale: one means fitted; the internal Zoom remains a physical pixel scale.</summary>
    public double RelativeZoom => HasImage ? Zoom / FitZoom : 1;

    public void ZoomRelativeAt(double ratio, double pointerX, double pointerY)
    {
        RequireFinite(ratio, nameof(ratio));
        RequireFinite(pointerX, nameof(pointerX));
        RequireFinite(pointerY, nameof(pointerY));
        if (Math.Abs(ratio - 1) < 0.000001) { Fit(); }
        else { ZoomAt(ratio * FitZoom, pointerX, pointerY); }
    }
    public bool CanPan => HasImage && (Bounds.Width > ViewWidth + 0.01 || Bounds.Height > ViewHeight + 0.01);
    public ImageBounds Bounds => new(
        ViewWidth / 2 - CenterX * Zoom / DpiScaleX,
        ViewHeight / 2 - CenterY * Zoom / DpiScaleY,
        ImageWidth * Zoom / DpiScaleX,
        ImageHeight * Zoom / DpiScaleY);

    public void SetImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ImageWidth = width;
        ImageHeight = height;
        Fit();
    }

    public void Clear()
    {
        _native = false;
        ImageWidth = ImageHeight = 0;
        CenterX = CenterY = 0;
        Zoom = 1;
        IsFitMode = true;
    }

    public void Resize(double width, double height, double dpiScaleX = 1, double dpiScaleY = 1)
    {
        RequireFinite(width, nameof(width));
        RequireFinite(height, nameof(height));
        RequireFinite(dpiScaleX, nameof(dpiScaleX));
        RequireFinite(dpiScaleY, nameof(dpiScaleY));
        if (width < 0 || height < 0 || dpiScaleX <= 0 || dpiScaleY <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        ViewWidth = width;
        ViewHeight = height;
        DpiScaleX = dpiScaleX;
        DpiScaleY = dpiScaleY;
        if (IsFitMode || (!_native && Zoom <= FitZoom))
        {
            Fit();
        }
        else
        {
            Zoom = _native ? Math.Min(1, MaximumZoom) : Math.Clamp(Zoom, MinimumZoom, MaximumZoom);
            ClampCenter();
        }
    }

    public void Fit()
    {
        _native = false;
        IsFitMode = true;
        Zoom = FitZoom;
        CenterX = ImageWidth / 2.0;
        CenterY = ImageHeight / 2.0;
    }

    public void ZoomAt(double zoom, double pointerX, double pointerY)
        => ApplyZoom(zoom, pointerX, pointerY, false);

    public void NativeSize() => ApplyZoom(1, ViewWidth / 2, ViewHeight / 2, true);

    private void ApplyZoom(double zoom, double pointerX, double pointerY, bool native)
    {
        RequireFinite(zoom, nameof(zoom));
        RequireFinite(pointerX, nameof(pointerX));
        RequireFinite(pointerY, nameof(pointerY));
        if (!HasImage)
        {
            return;
        }

        if (!native && zoom <= FitZoom)
        {
            if (Zoom >= FitZoom || zoom > Zoom) { Fit(); }
            return;
        }
        _native = native;
        var sourceX = CenterX + (pointerX - ViewWidth / 2) * DpiScaleX / Zoom;
        var sourceY = CenterY + (pointerY - ViewHeight / 2) * DpiScaleY / Zoom;
        Zoom = Math.Min(zoom, MaximumZoom);
        IsFitMode = false;
        CenterX = sourceX - (pointerX - ViewWidth / 2) * DpiScaleX / Zoom;
        CenterY = sourceY - (pointerY - ViewHeight / 2) * DpiScaleY / Zoom;
        ClampCenter();
    }

    public void ZoomToRegion(ImageBounds region)
    {
        if (!HasImage || !(region.Width > 0 && region.Height > 0) || ViewWidth <= 0 || ViewHeight <= 0) { return; }
        var factor = Math.Min(ViewWidth / region.Width, ViewHeight / region.Height);
        if (factor <= 1) { return; }
        var centerX = CenterX + (region.X + region.Width / 2 - ViewWidth / 2) * DpiScaleX / Zoom;
        var centerY = CenterY + (region.Y + region.Height / 2 - ViewHeight / 2) * DpiScaleY / Zoom;
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY)) { return; }
        _native = IsFitMode = false;
        Zoom = Math.Clamp(Zoom * factor, MinimumZoom, MaximumZoom);
        CenterX = centerX;
        CenterY = centerY;
        ClampCenter();
    }

    public void PanBy(double deltaX, double deltaY)
    {
        RequireFinite(deltaX, nameof(deltaX));
        RequireFinite(deltaY, nameof(deltaY));
        if (!CanPan)
        {
            return;
        }

        CenterX -= deltaX * DpiScaleX / Zoom;
        CenterY -= deltaY * DpiScaleY / Zoom;
        ClampCenter();
    }

    /// <summary>Copies a view using normalized image coordinates, allowing different image dimensions.</summary>
    public void SynchronizeFrom(PhotoViewport source, bool relativeToFit = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!HasImage || !source.HasImage)
        {
            return;
        }

        if (source.IsFitMode)
        {
            Fit();
            return;
        }

        IsFitMode = false;
        _native = source._native && !relativeToFit;
        Zoom = _native ? Math.Min(1, MaximumZoom)
            : Math.Clamp(relativeToFit && source.FitZoom != FitZoom
                ? source.RelativeZoom * FitZoom : source.Zoom, MinimumZoom, MaximumZoom);
        CenterX = source.CenterX / source.ImageWidth * ImageWidth;
        CenterY = source.CenterY / source.ImageHeight * ImageHeight;
        ClampCenter();
    }

    private void ClampCenter()
    {
        var halfWidth = ViewWidth * DpiScaleX / (2 * Zoom);
        var halfHeight = ViewHeight * DpiScaleY / (2 * Zoom);
        CenterX = halfWidth >= ImageWidth / 2.0 ? ImageWidth / 2.0
            : Math.Clamp(CenterX, halfWidth, ImageWidth - halfWidth);
        CenterY = halfHeight >= ImageHeight / 2.0 ? ImageHeight / 2.0
            : Math.Clamp(CenterY, halfHeight, ImageHeight - halfHeight);
    }

    private static void RequireFinite(double value, string parameter)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(parameter);
        }
    }
}
