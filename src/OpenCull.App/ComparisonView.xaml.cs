using OpenCull.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenCull.Imaging;

namespace OpenCull.App;

public partial class ComparisonView : UserControl
{
    private readonly JpegDisplayService _loader;
    private string _pathA;
    private string _pathB;
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _initialization;
    private bool _synchronizing;
    private bool _showB;
    private bool _nativeComparison;
    private bool _ready;

    public ComparisonView(JpegDisplayService loader, string pathA, string pathB)
    {
        if (string.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(UiText.Get("Choisissez deux JPEG distincts."));
        }

        _loader = loader;
        _pathA = pathA;
        _pathB = pathB;
        InitializeComponent();
        ApplyLayout();
        RefreshKeyboardHints();
        Loaded += async (_, _) => await InitializeAsync();
    }

    public event EventHandler? ExitRequested;
    internal event Action<PhotoViewer>? OverviewChanged;
    internal void RefreshKeyboardHints()
    {
        var keys = KeyboardShortcuts.Current;
        PreviousCandidate.ToolTip = keys.Describe("stackPrevious", UiText.Get("Candidate précédente"));
        NextCandidate.ToolTip = keys.Describe("stackNext", UiText.Get("Candidate suivante"));
        PromoteCandidate.ToolTip = keys.Describe("stackPromote", UiText.Get("Rejeter la référence actuelle et la remplacer par B"));
        KeepReference.ToolTip = keys.Describe("stackKeep", UiText.Get("Rejeter les autres photos après confirmation"));
        ToggleButton.Content = UiText.Get("Alterner A/B");
        ToggleButton.ToolTip = keys.Describe("toggle", UiText.Get("Alterner A/B"));
        FitButton.ToolTip = keys.Describe("fit", UiText.Get("Ajuster et recentrer"));
        NativeComparisonButton.ToolTip = keys.Describe("native", UiText.Get("Taille réelle"));
        ExitButton.ToolTip = keys.Describe("exitComparison", UiText.Get("Quitter la comparaison"));
    }
    private void Exit_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);
    private Task? _disposal;
    public Task StopAsync() => _disposal ??= StopCoreAsync();
    private async Task StopCoreAsync()
    {
        _lifetime.Cancel();
        _ready = false;
        _candidateImage = null;
        ViewerA.Clear();
        ViewerB.Clear();
        await (_initialization ?? Task.CompletedTask);
        _lifetime.Dispose();
    }

    internal Task InitializeAsync() => _initialization ??= LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            // Strong references in the viewers pin both originals even when the shared cache evicts them.
            var images = await Task.WhenAll(_loader.LoadAsync(_pathA, 0, _lifetime.Token),
                _loader.LoadAsync(_pathB, 0, _lifetime.Token));
            _lifetime.Token.ThrowIfCancellationRequested();
            _synchronizing = true;
            try
            {
                SetPhoto(ViewerA, images[0]);
                SetPhoto(ViewerB, images[1]);
            }
            finally
            {
                _synchronizing = false;
            }

            _candidateImage = images[1];
            _ready = true;
            UpdatePair();
            RefreshStack();
            ToggleButton.IsEnabled = true;
            UpdateStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            ComparisonStatus.Text = UiText.Get("Comparaison indisponible : ") + exception.Message;
        }
    }

    private static void SetPhoto(PhotoViewer viewer, DisplayPhoto photo)
    {
        var rotated = photo.Exif.Orientation is >= 5 and <= 8;
        viewer.SetImage(photo.Bitmap, rotated ? photo.Exif.Height : photo.Exif.Width,
            rotated ? photo.Exif.Width : photo.Exif.Height, false);
    }

    private void Viewer_ViewChanged(object? sender, EventArgs e)
    {
        if (!_ready || _synchronizing)
        {
            return;
        }

        var source = ReferenceEquals(sender, ViewerA) ? ViewerA : ViewerB;
        if (_nativeComparison && (source.Viewport.IsFitMode || Math.Abs(source.Viewport.Zoom - 1) > 0.000001)) { _nativeComparison = false; }
        ViewerA.PreserveRelativeZoomOnResize = ViewerB.PreserveRelativeZoomOnResize = !_nativeComparison;
        _synchronizing = true;
        try
        {
            if (ReferenceEquals(sender, ViewerA))
            {
                ViewerB.SynchronizeFrom(ViewerA, relativeToFit: !_nativeComparison);
            }
            else
            {
                ViewerA.SynchronizeFrom(ViewerB, relativeToFit: !_nativeComparison);
            }
        }
        finally
        {
            _synchronizing = false;
        }
        UpdateStatus();
    }

    internal void ToggleImage()
    {
        if (!_ready)
        {
            return;
        }

        _showB = !_showB;
        OverlayMode.IsChecked = true;
        ApplyLayout();
    }

    private void ApplyLayout()
    {
        var split = OverlayMode.IsChecked != true;
        SecondColumn.Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(ViewerB, split ? 1 : 0);
        Grid.SetColumn(LabelB, split ? 1 : 0);
        ViewerA.Visibility = split || !_showB ? Visibility.Visible : Visibility.Hidden;
        ViewerB.Visibility = split || _showB ? Visibility.Visible : Visibility.Hidden;
        LabelA.Visibility = ViewerA.Visibility;
        LabelB.Visibility = ViewerB.Visibility;
        if (_ready) { UpdateStatus(); }
    }

    private void UpdatePair()
    {
        LabelA.Text = $"A  ·  {Path.GetFileName(_pathA)}";
        LabelB.Text = $"B  ·  {Path.GetFileName(_pathB)}";
        LabelA.ToolTip = _pathA;
        LabelB.ToolTip = _pathB;
        PairChanged?.Invoke(_pathA, _pathB);
    }

    private void Header_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var requiredWidth = 2 * (ExitButton.DesiredSize.Width + 8) + ComparisonTitle.DesiredSize.Width;
        Grid.SetRow(ComparisonTitle, e.NewSize.Width < requiredWidth ? 1 : 0);
    }

    private void UpdateStatus()
    {
        // Move captions into the unused space above fitted photos without resizing the viewers.
        LabelA.RenderTransform = new System.Windows.Media.TranslateTransform(0, Math.Max(0, ViewerA.Viewport.Bounds.Y));
        LabelB.RenderTransform = new System.Windows.Media.TranslateTransform(0, Math.Max(0, ViewerB.Viewport.Bounds.Y));
        OverviewChanged?.Invoke(ViewerA.Visibility == Visibility.Visible ? ViewerA : ViewerB);
        ComparisonStatus.Text =
            (OverlayMode.IsChecked != true ? UiText.Get("Côte à côte") : _showB ? UiText.Get("B affichée") : UiText.Get("A affichée"))
        + $"  ·  A {ViewerA.Viewport.RelativeZoom * 100:0.#} % / B {ViewerB.Viewport.RelativeZoom * 100:0.#} %";
    }

    private void Layout_Changed(object sender, RoutedEventArgs e) => ApplyLayout();
    private void Toggle_Click(object sender, RoutedEventArgs e) => ToggleImage();
    private void Fit_Click(object sender, RoutedEventArgs e) => ViewerA.Fit();
    private void Native_Click(object sender, RoutedEventArgs e)
    {
        _nativeComparison = true;
        ViewerA.PreserveRelativeZoomOnResize = ViewerB.PreserveRelativeZoomOnResize = false;
        _synchronizing = true;
        try { ViewerA.NativeSize(); ViewerB.NativeSize(); }
        finally { _synchronizing = false; }
        UpdateStatus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var action = KeyboardShortcuts.Current.Resolve(e.Key == Key.System ? e.SystemKey : e.Key,
            Keyboard.Modifiers, KeyContext);
        if (e.IsRepeat && action is "stackPromote" or "stackKeep") { e.Handled = true; return; }
        if (action is not null && ExecuteShortcut(action)) { e.Handled = true; }
    }

    internal bool ExecuteShortcut(string action)
    {
        if (action.StartsWith("stack", StringComparison.Ordinal)) { _ = RunStackAsync(action); return true; }
        if (action == "exitComparison") { ExitRequested?.Invoke(this, EventArgs.Empty); return true; }
        if (action == "toggle") { ToggleImage(); return true; }
        if (action == "native") { Native_Click(this, new RoutedEventArgs()); return true; }
        return ViewerA.ExecuteShortcut(action);
    }
}
