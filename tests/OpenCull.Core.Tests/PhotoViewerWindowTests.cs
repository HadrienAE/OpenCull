using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class PhotoViewerWindowTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"OpenCullZoom-{Guid.NewGuid()}");

    public PhotoViewerWindowTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task WheelSliderButtonsAndKeyboardOperateWithoutReloadingImage()
    {
        var path = Path.Combine(_folder, "photo.jpg");
        PhotoBrowserTests.CreateJpeg(path, 2000, 1200);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.LoadFolderAsync(_folder);
                await window.ShowSelectionAsync();
                var viewer = (PhotoViewer)window.FindName("PhotoSurface");
                var source = viewer.Source;
                Assert.NotNull(source);
                var initialZoom = viewer.Viewport.Zoom;
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                {
                    RoutedEvent = Mouse.MouseWheelEvent,
                };
                viewer.RaiseEvent(wheel);
                Assert.True(wheel.Handled);
                Assert.True(viewer.Viewport.Zoom > initialZoom);
                var slider = (Slider)window.FindName("ZoomSlider");
                slider.Value = Math.Log2(2.5);
                Assert.Equal(2.5, viewer.Viewport.RelativeZoom, 8);
                ((Button)window.FindName("FitButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(viewer.Viewport.IsFitMode);
                Assert.Equal(0, slider.Value, 6);
                Assert.Contains("100", ((TextBlock)window.FindName("ZoomText")).Text);
                ((Button)window.FindName("NativeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, viewer.Viewport.Zoom, 8);
                var dpi = VisualTreeHelper.GetDpi(viewer);
                Assert.Equal(2000 / dpi.DpiScaleX, viewer.Viewport.Bounds.Width, 6);
                Assert.Equal(1200 / dpi.DpiScaleY, viewer.Viewport.Bounds.Height, 6);

                viewer.ZoomTo(2);
                var before = viewer.Viewport.Bounds;
                viewer.PanBy(new(-40, -20));
                Assert.Equal(before.X - 40, viewer.Viewport.Bounds.X, 6);
                Assert.Equal(before.Y - 20, viewer.Viewport.Bounds.Y, 6);
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(viewer),
                    Environment.TickCount, Key.Right)
                { RoutedEvent = Keyboard.KeyDownEvent };
                var beforeKey = viewer.Viewport.CenterX;
                viewer.RaiseEvent(key);
                Assert.True(key.Handled);
                Assert.True(viewer.Viewport.CenterX > beforeKey);

                // Once pixels are loaded, zoom/pan must not reopen the source file.
                await DeleteWhenReleasedAsync(path);
                slider.Value = Math.Log2(4);
                viewer.PanBy(new(20, 20));
                await window.DetailLoading;
                Assert.Same(source, viewer.Source);
                Assert.Equal(4, viewer.Viewport.RelativeZoom, 8);
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task FullResolutionUpgradePreservesZoomAndPanAndCannotReplaceNextPhoto()
    {
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "a.jpg"), 3000, 1800);
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "b.jpg"), 14, 22);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.LoadFolderAsync(_folder);
                await window.ShowSelectionAsync();
                var viewer = (PhotoViewer)window.FindName("PhotoSurface");
                Assert.Equal(2048, viewer.Source!.PixelWidth);
                viewer.ZoomTo(2.25);
                viewer.PanBy(new(-70, -30));
                var centerX = viewer.Viewport.CenterX;
                var centerY = viewer.Viewport.CenterY;
                await window.DetailLoading;
                Assert.Equal(3000, viewer.Source.PixelWidth);
                Assert.Equal(2.25, viewer.Viewport.Zoom, 8);
                Assert.Equal(centerX, viewer.Viewport.CenterX, 8);
                Assert.Equal(centerY, viewer.Viewport.CenterY, 8);

                // A fresh preview starts another asynchronous detail request, then selection changes.
                await window.ShowSelectionAsync();
                Assert.Equal(2048, viewer.Source!.PixelWidth);
                viewer.ZoomTo(3);
                var oldDetail = window.DetailLoading;
                window.Navigate(1);
                await window.ShowSelectionAsync();
                await oldDetail;
                Assert.Equal(14, viewer.Source!.PixelWidth);
                Assert.Equal(22, viewer.Source.PixelHeight);
                Assert.Equal(14, viewer.Viewport.ImageWidth);
                Assert.Contains("b.jpg", ((TextBlock)window.FindName("SelectedFilename")).Text);
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task HighResolutionFailureKeepsPreviewAndNavigationAvailable()
    {
        var path = Path.Combine(_folder, "a.jpg");
        PhotoBrowserTests.CreateJpeg(path, 3000, 1800);
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "b.jpg"), 20, 10);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.LoadFolderAsync(_folder);
                await window.ShowSelectionAsync();
                var viewer = (PhotoViewer)window.FindName("PhotoSurface");
                var preview = viewer.Source;
                Assert.Equal(2048, preview!.PixelWidth);
                await DeleteWhenReleasedAsync(path);
                viewer.ZoomTo(1);
                await window.DetailLoading;
                Assert.Same(preview, viewer.Source);
                Assert.Equal(1, viewer.Viewport.Zoom);
                Assert.Contains("aperçu conservé", ((TextBlock)window.FindName("PhotoStatus")).ToolTip as string);
                window.Navigate(1);
                await window.ShowSelectionAsync();
                Assert.Equal(20, viewer.Source!.PixelWidth);
                Assert.Contains("b.jpg", ((TextBlock)window.FindName("SelectedFilename")).Text);
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Theory]
    [InlineData("PhotoSurface")]
    [InlineData("PhotoGrid")]
    [InlineData("ZoomSlider")]
    [InlineData("NativeButton")]
    public async Task SpaceFitsImageFromPhotoGridAndZoomControls(string targetName)
    {
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "photo.jpg"), 1200, 900);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.LoadFolderAsync(_folder);
                await window.ShowSelectionAsync();
                var viewer = (PhotoViewer)window.FindName("PhotoSurface");
                viewer.ZoomTo(2.5);
                viewer.PanBy(new(-50, -40));
                var source = viewer.Source;
                var target = (UIElement)window.FindName(targetName);
                var key = Space(target);
                target.RaiseEvent(key);
                Assert.True(key.Handled);
                Assert.True(viewer.Viewport.IsFitMode);
                Assert.Equal(viewer.Viewport.FitZoom, viewer.Viewport.Zoom, 8);
                Assert.Equal(600, viewer.Viewport.CenterX, 8);
                Assert.Equal(450, viewer.Viewport.CenterY, 8);
                Assert.Same(source, viewer.Source);
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task SpaceInRawExtensionsDoesNotResetImageZoom()
    {
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "photo.jpg"), 1200, 900);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.LoadFolderAsync(_folder);
                await window.ShowSelectionAsync();
                var viewer = (PhotoViewer)window.FindName("PhotoSurface");
                viewer.ZoomTo(2.5);
                var textBox = UiTestHost.InputField(window);
                // The editable field is attached to the current workspace for routed-input isolation.
                window.UpdateLayout();
                textBox.RaiseEvent(Space(textBox));
                Assert.False(viewer.Viewport.IsFitMode);
                Assert.Equal(2.5, viewer.Viewport.Zoom, 8);
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    public async Task ChangingPhotoAlwaysFitsAndSavesNewMode(bool native, int navigation)
    {
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "a.jpg"), 1200, 900);
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "b.jpg"), 1000, 600);
        var project = Path.Combine(_folder, "session.ocproj");
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(_folder, project);
                await window.ShowSelectionAsync();
                var viewer = (PhotoViewer)window.FindName("PhotoSurface");
                viewer.ZoomTo(native ? 1 : 2.5);
                viewer.PanBy(new(-50, -40));
                Assert.True(await window.FlushSavesAsync());
                var grid = (ListBox)window.FindName("PhotoGrid");
                switch (navigation)
                {
                    case 0: window.Navigate(1); break;
                    case 1: grid.SelectedIndex = 1; break;
                    case 2: UiTestHost.Next(window); break;
                }

                await window.ShowSelectionAsync();
                Assert.True(await window.FlushSavesAsync());
                Assert.Equal(1, grid.SelectedIndex);
                Assert.True(viewer.Viewport.IsFitMode);
                Assert.Equal(viewer.Viewport.FitZoom, viewer.Viewport.Zoom, 8);
                Assert.Equal(500, viewer.Viewport.CenterX, 8);
                Assert.Equal(300, viewer.Viewport.CenterY, 8);
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));

        using var store = await SqliteSessionStore.OpenAsync(project);
        var document = await store.ReadAsync();
        Assert.False(document.NativeSize);
        Assert.Equal(Path.Combine(_folder, "b.jpg"), document.SelectedJpegPath);
    }

    private static KeyEventArgs Space(UIElement target) => new(Keyboard.PrimaryDevice,
        PresentationSource.FromVisual(target), Environment.TickCount, Key.Space)
    {
        RoutedEvent = Keyboard.PreviewKeyDownEvent,
    };

    private static async Task DeleteWhenReleasedAsync(string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                // Visible thumbnails can briefly read the same synthetic source.
                await Task.Delay(20);
            }
        }
    }

    [Fact]
    public async Task FreeZoomKeepsSessionCompatibleAndReopensInFitMode()
    {
        PhotoBrowserTests.CreateJpeg(Path.Combine(_folder, "photo.jpg"), 800, 600);
        var project = Path.Combine(_folder, "session.ocproj");
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var first = Window();
            try
            {
                first.Show();
                await first.CreateProjectAsync(_folder, project);
                await first.ShowSelectionAsync();
                var viewer = (PhotoViewer)first.FindName("PhotoSurface");
                viewer.ZoomTo(1);
                Assert.True(await first.FlushSavesAsync());
                viewer.ZoomTo(2.5);
                viewer.PanBy(new(-50, -50));
                Assert.True(await first.FlushSavesAsync());
            }
            finally
            {
                await CloseAsync(first);
            }

            var second = Window();
            try
            {
                second.Show();
                await second.OpenProjectAsync(project);
                var viewer = (PhotoViewer)second.FindName("PhotoSurface");
                Assert.NotNull(viewer.Source);
                Assert.True(viewer.Viewport.IsFitMode);
                Assert.Equal(viewer.Viewport.FitZoom, viewer.Viewport.Zoom, 8);
            }
            finally
            {
                await CloseAsync(second);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static MainWindow Window() => new(
        new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
    {
        WindowStartupLocation = WindowStartupLocation.Manual,
        WindowState = WindowState.Normal,
        Left = -30000,
        Top = -30000,
        ShowActivated = false,
        ShowInTaskbar = false,
    };

    private static async Task CloseAsync(MainWindow window)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => completion.TrySetResult();
        window.Close();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
