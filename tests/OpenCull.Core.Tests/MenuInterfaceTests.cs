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
public sealed class MenuInterfaceTests
{
    [Fact]
    public async Task CategoryAndNestedMenusRenderWithApplicationChromeInBothThemes()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(),
                NullLogger<MainWindow>.Instance, RegressionData.Preferences())
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                WindowState = WindowState.Normal,
                Left = -30000,
                Top = -30000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            ContextMenu? menu = null;
            try
            {
                window.Show();
                var button = (Button)window.FindName("CategoryFilterButton");
                foreach (var light in new[] { false, true })
                {
                    ThemePalette.Set(light ? AppTheme.Porcelaine : AppTheme.Argent);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    menu = button.ContextMenu;
                    Assert.NotNull(menu);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var chrome = Assert.IsType<Border>(menu.Template.FindName("MenuChrome", menu));
                    Assert.Equal(new CornerRadius(6), chrome.CornerRadius);
                    Assert.Equal(((SolidColorBrush)window.FindResource("Panel")).Color, ((SolidColorBrush)chrome.Background).Color);
                    var separator = Assert.IsType<Separator>(menu.Items[2]);
                    var line = Assert.IsType<Border>(VisualTreeHelper.GetChild(separator, 0));
                    Assert.Equal(((SolidColorBrush)window.FindResource("Line")).Color, ((SolidColorBrush)line.Background).Color);
                    var choice = Assert.IsType<MenuItem>(menu.Items[3]);
                    Assert.True(choice.IsChecked);
                    var glyph = Assert.IsType<System.Windows.Shapes.Path>(choice.Template.FindName("CheckGlyph", choice));
                    Assert.Equal(Visibility.Visible, glyph.Visibility);
                    choice.IsChecked = false;
                    Assert.Equal(Visibility.Collapsed, glyph.Visibility);
                    Assert.True(menu.IsOpen);
                    Capture(menu, $"categories-{(light ? "light" : "dark")}");
                    menu.IsOpen = false;

                    menu = new ContextMenu { PlacementTarget = button };
                    var parent = new MenuItem { Header = "Attribuer la note" };
                    parent.Items.Add(new MenuItem { Header = "★★★★★", IsCheckable = true, IsChecked = true });
                    parent.Items.Add(new MenuItem { Header = "Indisponible", IsEnabled = false });
                    menu.Items.Add(parent);
                    menu.IsOpen = true;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    parent.IsSubmenuOpen = true;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var popup = Assert.IsType<Popup>(parent.Template.FindName("PART_Popup", parent));
                    Assert.True(popup.IsOpen);
                    Assert.Equal(PlacementMode.Right, popup.Placement);
                    Capture((FrameworkElement)popup.Child, $"submenu-{(light ? "light" : "dark")}");
                    menu.IsOpen = false;
                }
            }
            finally
            {
                if (menu is not null) { menu.IsOpen = false; }
                ThemePalette.Set(AppTheme.Argent);
                window.Close();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
        }).WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void Capture(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var directory = System.IO.Path.Combine(AppContext.BaseDirectory, "Previews");
        Directory.CreateDirectory(directory);
        using var output = File.Create(System.IO.Path.Combine(directory, $"{name}.png"));
        encoder.Save(output);
    }
}
