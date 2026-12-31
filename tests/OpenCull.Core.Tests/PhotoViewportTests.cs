using OpenCull.Core;

namespace OpenCull.Core.Tests;

public sealed class PhotoViewportTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void RelativeZoomDoublesFitAndOneReturnsToResponsiveFit(double dpi)
    {
        var viewport = Viewport(dpi);
        var fitted = viewport.Bounds;
        Assert.Equal(1, viewport.RelativeZoom);
        viewport.ZoomRelativeAt(2, 500, 400);
        Assert.Equal(2, viewport.RelativeZoom, 8);
        Assert.Equal(fitted.Width * 2, viewport.Bounds.Width, 8);
        Assert.Equal(fitted.Height * 2, viewport.Bounds.Height, 8);
        viewport.ZoomRelativeAt(1, 400, 300);
        Assert.True(viewport.IsFitMode);
        viewport.Resize(900, 600, dpi, dpi);
        Assert.Equal(1, viewport.RelativeZoom, 8);
    }

    [Fact]
    public void RelativeComparisonMatchesPercentagesForDifferentImagesAndViewSizes()
    {
        var a = Viewport();
        var b = new PhotoViewport();
        b.Resize(600, 500, 1.5, 1.5);
        b.SetImage(4000, 6000);
        a.ZoomRelativeAt(3, 500, 400);
        a.PanBy(-70, -40);
        b.SynchronizeFrom(a, relativeToFit: true);
        Assert.Equal(a.RelativeZoom, b.RelativeZoom, 8);
        Assert.Equal(a.CenterX / a.ImageWidth, b.CenterX / b.ImageWidth, 8);
        a.Fit();
        b.SynchronizeFrom(a, relativeToFit: true);
        Assert.True(b.IsFitMode);
        Assert.Equal(1, b.RelativeZoom, 8);
    }

    [Theory]
    [InlineData(6000, 4000, 1000, 800, 1, 1.0 / 6)]
    [InlineData(4000, 6000, 1000, 800, 1, 800.0 / 6000)]
    [InlineData(6000, 4000, 1000, 800, 1.5, 0.25)]
    public void FitPreservesAspectAndCentersImage(int width, int height,
        double viewWidth, double viewHeight, double dpi, double expectedZoom)
    {
        var viewport = new PhotoViewport();
        viewport.Resize(viewWidth, viewHeight, dpi, dpi);
        viewport.SetImage(width, height);
        Assert.Equal(expectedZoom, viewport.Zoom, 8);
        var bounds = viewport.Bounds;
        Assert.Equal(viewWidth / 2, bounds.X + bounds.Width / 2, 8);
        Assert.Equal(viewHeight / 2, bounds.Y + bounds.Height / 2, 8);
        Assert.Equal((double)width / height, bounds.Width / bounds.Height, 8);
        Assert.False(viewport.CanPan);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void ZoomPreservesSourcePointUnderPointer(double dpi)
    {
        var viewport = Viewport(dpi);
        const double pointerX = 250;
        const double pointerY = 325;
        var before = SourcePoint(viewport, pointerX, pointerY);
        viewport.ZoomAt(2, pointerX, pointerY);
        var after = SourcePoint(viewport, pointerX, pointerY);
        Assert.Equal(before.X, after.X, 7);
        Assert.Equal(before.Y, after.Y, 7);
        Assert.Equal(2, viewport.Zoom);
        Assert.False(viewport.IsFitMode);
    }

    [Fact]
    public void NativeZoomUsesScreenDpiRatherThanPrintDpi()
    {
        var viewport = Viewport(1.5);
        viewport.ZoomAt(1, 500, 400);
        Assert.Equal(6000 / 1.5, viewport.Bounds.Width, 8);
        Assert.Equal(4000 / 1.5, viewport.Bounds.Height, 8);
    }

    [Fact]
    public void DragMovesImageWithPointerAndStopsAtBothEdges()
    {
        var viewport = Viewport();
        viewport.ZoomAt(1, 500, 400);
        var before = viewport.Bounds;
        viewport.PanBy(150, -90);
        Assert.Equal(before.X + 150, viewport.Bounds.X, 8);
        Assert.Equal(before.Y - 90, viewport.Bounds.Y, 8);
        viewport.PanBy(1_000_000, 1_000_000);
        Assert.Equal(0, viewport.Bounds.X, 8);
        Assert.Equal(0, viewport.Bounds.Y, 8);
        viewport.PanBy(-1_000_000, -1_000_000);
        Assert.Equal(viewport.ViewWidth, viewport.Bounds.X + viewport.Bounds.Width, 8);
        Assert.Equal(viewport.ViewHeight, viewport.Bounds.Y + viewport.Bounds.Height, 8);
    }

    [Fact]
    public void FittingAxisStaysCenteredWhileOtherAxisCanPan()
    {
        var viewport = new PhotoViewport();
        viewport.Resize(1000, 800);
        viewport.SetImage(6000, 1000);
        viewport.ZoomAt(0.5, 500, 400);
        viewport.PanBy(-300, 200);
        Assert.Equal(150, viewport.Bounds.Y, 8);
        Assert.Equal(-1300, viewport.Bounds.X, 8);
    }

    [Fact]
    public void FitFollowsResizeButCustomZoomAndImagePointArePreserved()
    {
        var viewport = Viewport();
        viewport.Resize(1200, 900);
        Assert.Equal(0.2, viewport.Zoom, 8);
        viewport.ZoomAt(2, 600, 450);
        viewport.PanBy(-100, -100);
        var centerX = viewport.CenterX;
        var centerY = viewport.CenterY;
        viewport.Resize(1000, 700, 2, 2);
        Assert.Equal(2, viewport.Zoom, 8);
        Assert.Equal(centerX, viewport.CenterX, 8);
        Assert.Equal(centerY, viewport.CenterY, 8);
        Assert.False(viewport.IsFitMode);
        viewport.Fit();
        Assert.True(viewport.IsFitMode);
        Assert.Equal(0.333333333333, viewport.Zoom, 8);
    }

    [Fact]
    public void ZoomIsBoundedAndTinyFitRemainsAccessible()
    {
        var viewport = Viewport();
        viewport.ZoomAt(1_000_000, 500, 400);
        Assert.Equal(viewport.FitZoom * PhotoViewport.MaximumRelativeZoom, viewport.Zoom, 8);
        viewport.ZoomAt(-2, 500, 400);
        Assert.Equal(viewport.FitZoom, viewport.Zoom, 8);
        Assert.False(viewport.CanPan);
        viewport.Resize(10, 10);
        viewport.Fit();
        Assert.Equal(10.0 / 6000, viewport.Zoom, 8);
        Assert.Equal(viewport.Zoom, viewport.MinimumZoom);
    }

    [Fact]
    public void NewImageAndClearResetViewportWithoutReusingOldPosition()
    {
        var viewport = Viewport();
        viewport.ZoomAt(4, 500, 400);
        viewport.PanBy(-100, -100);
        viewport.SetImage(200, 400);
        Assert.True(viewport.IsFitMode);
        Assert.Equal(100, viewport.CenterX);
        Assert.Equal(200, viewport.CenterY);
        viewport.Clear();
        Assert.False(viewport.HasImage);
        Assert.False(viewport.CanPan);
        Assert.Equal(0, viewport.Bounds.Width);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteGeometryIsRejectedWithoutChangingZoom(double value)
    {
        var viewport = Viewport();
        var zoom = viewport.Zoom;
        Assert.Throws<ArgumentOutOfRangeException>(() => viewport.ZoomAt(value, 500, 400));
        Assert.Throws<ArgumentOutOfRangeException>(() => viewport.PanBy(value, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => viewport.Resize(1000, 800, value, 1));
        Assert.Equal(zoom, viewport.Zoom);
    }

    private static PhotoViewport Viewport(double dpi = 1)
    {
        var viewport = new PhotoViewport();
        viewport.Resize(1000, 800, dpi, dpi);
        viewport.SetImage(6000, 4000);
        return viewport;
    }

    private static (double X, double Y) SourcePoint(PhotoViewport viewport, double x, double y)
    {
        var bounds = viewport.Bounds;
        return ((x - bounds.X) / bounds.Width * viewport.ImageWidth,
            (y - bounds.Y) / bounds.Height * viewport.ImageHeight);
    }
}
