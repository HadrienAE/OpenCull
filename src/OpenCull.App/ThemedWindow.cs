using OpenCull.Core;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;

namespace OpenCull.App;

public class ThemedWindow : Window
{
    internal bool? ShowModal()
    {
        var area = SystemParameters.WorkArea;
        // Leave the owner visible around the initial frame without limiting manual resizing.
        Width = Math.Min(Width, Math.Max(MinWidth, Math.Min(area.Width, Owner?.ActualWidth ?? area.Width) - 64));
        Height = Math.Min(Height, Math.Max(MinHeight, Math.Min(area.Height, Owner?.ActualHeight ?? area.Height) - 64));
        var backdrop = Owner switch
        {
            MainWindow main => main.DialogBackdrop,
            ThemedWindow parent => parent.Template.FindName("DialogBackdrop", parent) as Border,
            _ => null
        };
        if (backdrop is null) { return ShowDialog(); }
        var previous = backdrop.Visibility;
        backdrop.Visibility = Visibility.Visible;
        try { return ShowDialog(); }
        finally { backdrop.Visibility = previous; }
    }

    internal static MessageBoxResult Confirm(Window owner, string message, string title, string action,
        bool warning = true, string? alternative = null)
    {
        var result = MessageBoxResult.Cancel;
        var dialog = new ThemedWindow
        {
            Owner = owner, Title = title, Width = 480, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, UseLayoutRounding = true
        };
        dialog.SetResourceReference(BackgroundProperty, "Frame");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = SystemParameters.WorkArea.Height * 0.55,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 19 }
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = UiText.Get("Annuler"), IsCancel = true };
        buttons.Children.Add(cancel);
        void AddAction(string label, MessageBoxResult choice, string style)
        {
            var button = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0) };
            button.SetResourceReference(StyleProperty, style);
            button.Click += (_, _) => { result = choice; dialog.Close(); };
            buttons.Children.Add(button);
        }
        if (alternative != null) { AddAction(alternative, MessageBoxResult.No, "DangerButton"); }
        AddAction(action, MessageBoxResult.Yes, warning ? "DangerButton" : "PrimaryButton");
        body.Children.Add(buttons);
        dialog.Content = body;
        dialog.ContentRendered += (_, _) =>
        {
            cancel.Focus();
            if (warning) { System.Media.SystemSounds.Exclamation.Play(); }
        };
        dialog.ShowModal();
        return result;
    }

    public ThemedWindow()
    {
        SetResourceReference(TemplateProperty, "DialogFrame");
        var chrome = CreateChrome();
        WindowChrome.SetWindowChrome(this, chrome);
        void UpdateFrame()
        {
            chrome.ResizeBorderThickness = ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize
                ? new Thickness(0) : new Thickness(6);
            Padding = FrameInset(this, chrome);
        }
        SourceInitialized += (_, _) => UpdateFrame();
        StateChanged += (_, _) => UpdateFrame();
        DpiChanged += (_, _) => UpdateFrame();
    }

    internal static WindowChrome CreateChrome() => new()
    {
        CaptionHeight = 30,
        ResizeBorderThickness = new Thickness(6),
        GlassFrameThickness = new Thickness(0),
        CornerRadius = new CornerRadius(0),
        UseAeroCaptionButtons = false
    };

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    internal static Thickness FrameInset(Window window, WindowChrome chrome, bool fullScreen = false)
    {
        // Windows places the invisible resize frame outside the work area when maximized.
        var inset = 0d;
        if (window.WindowState == WindowState.Maximized && !fullScreen)
        {
            const int sizeFrame = 32, paddedBorder = 92;
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            var dpi = (uint)Math.Round(scale.PixelsPerInchX);
            inset = (GetSystemMetricsForDpi(sizeFrame, dpi) + GetSystemMetricsForDpi(paddedBorder, dpi)) / scale.DpiScaleX;
        }
        chrome.CaptionHeight = 36 - chrome.ResizeBorderThickness.Top + inset;
        return new Thickness(inset);
    }
}
