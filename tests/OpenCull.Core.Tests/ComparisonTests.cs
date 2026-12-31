using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class ComparisonTests
{
    [Fact]
    public void SynchronizesNormalizedCenterAtTheSamePixelZoom()
    {
        var a = new PhotoViewport();
        var b = new PhotoViewport();
        a.Resize(500, 400);
        b.Resize(500, 400);
        a.SetImage(3000, 2000);
        b.SetImage(6000, 4000);
        a.ZoomAt(2, 250, 200);
        a.PanBy(-200, -100);
        b.SynchronizeFrom(a);
        Assert.Equal(a.Zoom, b.Zoom);
        Assert.Equal(a.CenterX / a.ImageWidth, b.CenterX / b.ImageWidth, 8);
        Assert.Equal(a.CenterY / a.ImageHeight, b.CenterY / b.ImageHeight, 8);
        a.Fit();
        b.SynchronizeFrom(a);
        Assert.True(b.IsFitMode);
    }

    [Fact]
    public async Task AlternatesPinnedImagesAndSynchronizesBothViewersWithoutReopeningFiles()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"OpenCullCompare-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        var a = Path.Combine(folder, "a.jpg");
        var b = Path.Combine(folder, "b.jpg");
        PhotoBrowserTests.CreateJpeg(a, 1400, 1000);
        PhotoBrowserTests.CreateJpeg(b, 1400, 1000);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var comparison = new ComparisonView(new JpegDisplayService(1), a, b);
                var window = new Window
                {
                    Content = comparison,
                    Width = 1200,
                    Height = 820,
                    Left = -30000,
                    Top = -30000,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    WindowState = WindowState.Normal,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                try
                {
                    window.Show();
                    await comparison.InitializeAsync();
                    var viewerA = (PhotoViewer)comparison.FindName("ViewerA");
                    var viewerB = (PhotoViewer)comparison.FindName("ViewerB");
                    var originalA = viewerA.Source;
                    var originalB = viewerB.Source;
                    Assert.NotNull(originalA);
                    Assert.NotNull(originalB);
                    File.Delete(a);
                    File.Delete(b);
                    for (var index = 0; index < 20; index++) { comparison.ToggleImage(); }
                    Assert.Same(originalA, viewerA.Source);
                    Assert.Same(originalB, viewerB.Source);
                    viewerA.ZoomTo(2);
                    viewerA.PanBy(new(-40, -20));
                    Assert.Equal(viewerA.Viewport.Zoom, viewerB.Viewport.Zoom);
                    Assert.Equal(viewerA.Viewport.CenterX, viewerB.Viewport.CenterX, 6);
                    ((CheckBox)comparison.FindName("OverlayMode")).IsChecked = false;
                    window.UpdateLayout();
                    Assert.True(viewerA.IsVisible);
                    Assert.True(viewerB.IsVisible);
                    viewerA.ZoomRelativeTo(2);
                    window.Width = 900;
                    window.UpdateLayout();
                    Assert.Equal(2, viewerA.Viewport.RelativeZoom, 6);
                    Assert.Equal(2, viewerB.Viewport.RelativeZoom, 6);
                    ((Button)comparison.FindName("NativeComparisonButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.Width = 1100;
                    window.UpdateLayout();
                    Assert.Equal(1, viewerA.Viewport.Zoom, 6);
                    Assert.Equal(1, viewerB.Viewport.Zoom, 6);
                    viewerB.Fit();
                    Assert.True(viewerA.Viewport.IsFitMode);
                    Assert.True(viewerB.Viewport.IsFitMode);
                }
                finally { await comparison.StopAsync(); window.Close(); }
            });
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
