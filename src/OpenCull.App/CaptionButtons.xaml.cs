using System.Windows;
using System.Windows.Controls;

namespace OpenCull.App;

public partial class CaptionButtons : UserControl
{
    public CaptionButtons()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            var resize = Window.GetWindow(this).ResizeMode;
            MinimizeButton.Visibility = resize == ResizeMode.NoResize ? Visibility.Collapsed : Visibility.Visible;
            MaximizeButton.Visibility = resize is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip
                ? Visibility.Visible : Visibility.Collapsed;
        };
    }

    private Window Host => Window.GetWindow(this);

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(Host);

    private void ToggleMaximize_Click(object sender, RoutedEventArgs e)
    {
        if (Host.WindowState == WindowState.Maximized) { SystemCommands.RestoreWindow(Host); }
        else { SystemCommands.MaximizeWindow(Host); }
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(Host);
}
