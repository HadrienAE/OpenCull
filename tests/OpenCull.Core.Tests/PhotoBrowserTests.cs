using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class PhotoBrowserTests
{
    [Fact]
    public async Task BrowserVirtualizesNavigatesAndKeepsLatestSelection()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"OpenCullBrowser-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        try
        {
            CreateJpeg(Path.Combine(folder, "000.jpg"), 20, 10);
            // Alternate orientations so the virtualization fixture stays unstacked.
            CreateJpeg(Path.Combine(folder, "001.jpg"), 10, 20);
            for (var index = 2; index < 240; index++)
            {
                File.Copy(Path.Combine(folder, $"{index % 2:000}.jpg"), Path.Combine(folder, $"{index:000}.jpg"));
            }

            CreateJpeg(Path.Combine(folder, "last.jpg"), 14, 22);
            File.WriteAllText(Path.Combine(folder, "orphan.nef"), "opaque fake RAW");
            await OnDispatcherAsync(async () =>
            {
                var loader = new JpegDisplayService();
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), loader,
                    NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    WindowState = WindowState.Normal,
                    Left = -30000,
                    Top = -30000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                try
                {
                    // Off-screen WPF window: real layout and recycling without interrupting the desktop.
                    window.Show();
                    await window.LoadFolderAsync(folder);
                    var grid = (ListBox)window.FindName("PhotoGrid");
                    var inventory = UiTestHost.Inventory(window);
                    var fit = (PhotoViewer)window.FindName("PhotoSurface");
                    Assert.Equal(241, grid.Items.Count);
                    Assert.Equal(242, inventory.Count);
                    await window.ShowSelectionAsync();
                    window.UpdateLayout();
                    Assert.InRange(Descendants<ListBoxItem>(grid).Count(), 1, 40);
                    await WaitUntilAsync(() => Descendants<ThumbnailView>(grid).Any(view =>
                        Descendants<Image>(view).Any(image => image.Source is not null)));

                    // Start a preview then immediately navigate: an older completion must not win.
                    window.Navigate(1);
                    grid.SelectedIndex = grid.Items.Count - 1;
                    grid.ScrollIntoView(grid.SelectedItem);
                    await window.ShowSelectionAsync();
                    var selectedBitmap = Assert.IsAssignableFrom<BitmapSource>(fit.Source);
                    Assert.Equal(14, selectedBitmap.PixelWidth);
                    Assert.Equal(22, selectedBitmap.PixelHeight);
                    Assert.Contains("last.jpg", ((TextBlock)window.FindName("SelectedFilename")).Text);
                    Assert.Contains(UiTestHost.Descendants<TextBlock>(window.ExifText), text => (text.ToolTip as string ?? text.Text).Contains("14") && (text.ToolTip as string ?? text.Text).Contains("22"));
                    Assert.Equal(grid.Items.Count - 1, grid.SelectedIndex);
                    window.Navigate(1);
                    Assert.Equal(240, grid.SelectedIndex);

                    ((Button)window.FindName("NativeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var native = (PhotoViewer)window.FindName("PhotoSurface");
                    await WaitUntilAsync(() => native.Source is not null);
                    var dpi = VisualTreeHelper.GetDpi(window);
                    Assert.Equal(14 / dpi.DpiScaleX, native.Viewport.Bounds.Width, 5);
                    Assert.Equal(22 / dpi.DpiScaleY, native.Viewport.Bounds.Height, 5);

                    // Reopen an empty folder while older thumbnail/prefetch requests may still complete.
                    var empty = Path.Combine(folder, "empty");
                    Directory.CreateDirectory(empty);
                    await window.LoadFolderAsync(empty);
                    Assert.Empty(grid.Items.Cast<object>());
                    Assert.Null(fit.Source);
                    Assert.Null(native.Source);
                }
                finally
                {
                    window.Close();
                }
            }).WaitAsync(TimeSpan.FromSeconds(45));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("WPF did not finish loading the expected image.");
            }

            await Task.Delay(20);
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T item)
            {
                yield return item;
            }

            foreach (var descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    internal static Task OnDispatcherAsync(Func<Task> action) => UiTestHost.RunAsync(action);

    internal static void CreateJpeg(string path, int width, int height)
    {
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null,
            new byte[width * height * 3], width * 3);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = File.Create(path);
        encoder.Save(output);
    }
}
