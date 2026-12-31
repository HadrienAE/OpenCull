using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class StudioInterfaceTests
{
    [Fact]
    public async Task ContactSheetRecyclesScrollsResizesAndKeepsEssentialControlsVisible()
    {
        var folder = Directory.CreateTempSubdirectory("OpenCull-Studio-").FullName;
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                for (var index = 0; index < 8; index++) { Landscape(Path.Combine(folder, $"{index:000}.jpg"), index); }
                for (var index = 8; index < 160; index++) { File.Copy(Path.Combine(folder, $"{index % 8:000}.jpg"), Path.Combine(folder, $"{index:000}.jpg")); }
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                { WindowState = WindowState.Normal, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show(); await window.CreateProjectAsync(folder, Path.Combine(folder, "studio.ocproj"));
                    var grid = window.PhotoGrid;
                    Assert.Equal(160, grid.Items.Count);
                    foreach (var size in new[] { new Size(1480, 920), new Size(1100, 720), new Size(900, 600) })
                    {
                        window.Width = size.Width; window.Height = size.Height; window.UpdateLayout();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Assert.InRange(Descendants<ListBoxItem>(grid).Count(), 1, 100);
                        var root = (FrameworkElement)window.Content;
                        foreach (var control in new FrameworkElement[] { window.MainMenu, window.ValidationButton, window.PhotoSurface, window.FitButton, window.NativeButton })
                        {
                            Assert.True(control.IsVisible);
                            var point = control.TranslatePoint(new Point(), root);
                            Assert.InRange(point.X, -1, root.ActualWidth + 1);
                            Assert.InRange(point.Y, -1, root.ActualHeight + 1);
                            Assert.True(point.X + control.ActualWidth <= root.ActualWidth + 1);
                            Assert.True(point.Y + control.ActualHeight <= root.ActualHeight + 1);
                        }
                    }
                    grid.SelectedIndex = grid.Items.Count - 1; grid.ScrollIntoView(grid.SelectedItem);
                    await window.ShowSelectionAsync();
                    Assert.EndsWith("159.jpg", ((InventoryEntry)grid.SelectedItem).Photo!.JpegPath);
                    await PhotoBrowserTests.WaitUntilAsync(() => Descendants<ThumbnailView>(grid).Any(thumbnail => Descendants<Image>(thumbnail).Any(image => image.Source != null)));
                    var selected = grid.SelectedItem;
                    window.SwitchLibraryView(true); Assert.True(window.IsListView); Assert.Same(selected, grid.SelectedItem);
                    window.SwitchLibraryView(false); Assert.False(window.IsListView); Assert.Same(selected, grid.SelectedItem);
                    window.Width = 1480; window.Height = 920; window.UpdateLayout(); Capture(window, "studio-1480");
                }
                finally { window.Close(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
            });
        }
        finally { Directory.Delete(folder, true); }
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

    private static void Capture(Window window, string name)
    {
        var content = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        image.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        var previews = Path.Combine(AppContext.BaseDirectory, "Previews");
        Directory.CreateDirectory(previews);
        using var output = File.Create(Path.Combine(previews, name + ".png"));
        encoder.Save(output);
    }

    private static void Landscape(string path, int variant)
    {
        var width = variant % 3 == 1 ? 640 : 960;
        var height = variant % 3 == 1 ? 900 : 640;
        var skies = new[] { "#BDCCD0", "#D6C4A6", "#B5C6BA", "#BBC4D7", "#D3B9A2", "#AEBFB9", "#D2D0BD", "#B6C9CD" };
        var ground = new[] { "#3E6269", "#675845", "#42564A", "#4D5770", "#77634F", "#435B56", "#6C7353", "#375F68" };
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString(skies[variant])), null,
                new Rect(0, 0, width, height));
            drawing.DrawEllipse(new SolidColorBrush(Color.FromRgb(236, 225, 193)), null,
                new Point(width * 0.72, height * 0.24), width * 0.085, width * 0.085);
            var hills = Geometry.Parse(FormattableString.Invariant($"M 0,{height * 0.58} L {width * 0.2},{height * 0.3} L {width * 0.48},{height * 0.58} L {width * 0.7},{height * 0.42} L {width},{height * 0.62} L {width},{height} L 0,{height} Z"));
            drawing.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString(ground[variant])), null, hills);
            var foreground = Geometry.Parse(FormattableString.Invariant($"M 0,{height * 0.78} L {width * 0.34},{height * 0.55} L {width * 0.62},{height * 0.75} L {width},{height * 0.57} L {width},{height} L 0,{height} Z"));
            drawing.DrawGeometry(new SolidColorBrush(Color.FromArgb(170, 23, 42, 43)), null, foreground);
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=271}", "Boîtier");
        metadata.SetQuery("/app1/ifd/{ushort=272}", "de démonstration");
        metadata.SetQuery("/app1/ifd/exif/{ushort=33434}", (250UL << 32) | 1);
        metadata.SetQuery("/app1/ifd/exif/{ushort=33437}", (10UL << 32) | 56);
        metadata.SetQuery("/app1/ifd/exif/{ushort=34855}", (ushort)200);
        metadata.SetQuery("/app1/ifd/exif/{ushort=37386}", (1UL << 32) | 35);
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
        using var output = File.Create(path);
        encoder.Save(output);
    }
}
