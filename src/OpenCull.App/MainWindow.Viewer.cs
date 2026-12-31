using OpenCull.Core;
using System.IO;
using System.Windows;
using OpenCull.Imaging;
using Microsoft.Extensions.Logging;

namespace OpenCull.App;

public partial class MainWindow
{
    private bool _updatingViewer;
    private string? _displayedPath;
    private CancellationTokenSource? _detailCancellation;
    private bool _detailFailed;
    private string? _detailError;
    private int _photoGeneration;
    internal Task DetailLoading { get; private set; } = Task.CompletedTask;

    private void DisplaySelectedPhoto(string path, DisplayPhoto photo)
    {
        _displayedPath = path;
        _updatingViewer = true;
        try
        {
            var rotated = photo.Exif.Orientation is >= 5 and <= 8;
            PhotoSurface.SetImage(photo.Bitmap, rotated ? photo.Exif.Height : photo.Exif.Width,
                rotated ? photo.Exif.Width : photo.Exif.Height, _nativeSize);
        }
        finally
        {
            _updatingViewer = false;
        }

        UpdateZoomControls();
        RequestFullResolution();
    }

    private void ClearPhotoSurface()
    {
        _photoGeneration++;
        _detailCancellation?.Cancel();
        _detailCancellation = null;
        DetailLoading = Task.CompletedTask;
        _displayedPath = null;
        _detailFailed = false;
        _detailError = null;
        _updatingViewer = true;
        try
        {
            PhotoSurface.Clear();
        }
        finally
        {
            _updatingViewer = false;
        }

        UpdateZoomControls();
    }

    private void PhotoSurface_ViewChanged(object? sender, EventArgs e)
    {
        if (_updatingViewer || PhotoSurface?.Source is null)
        {
            return;
        }

        var native = !PhotoSurface.Viewport.IsFitMode && Math.Abs(PhotoSurface.Viewport.Zoom - 1) < 0.00001;
        if (_nativeSize != native)
        {
            _nativeSize = native;
            QueueProgressSave();
        }

        UpdateZoomControls();
        RequestFullResolution();
    }

    private void RequestFullResolution()
    {
        if (_detailCancellation is null)
        {
            DetailLoading = EnsureFullResolutionAsync();
        }
    }

    private void ActionsResized(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        ZoomText.Visibility = width < 158 ? Visibility.Collapsed : Visibility.Visible;
        ZoomTrackColumn.Width = width < 270 ? GridLength.Auto : new GridLength(9, GridUnitType.Star);
        ZoomSlider.Visibility = width < 270 ? Visibility.Collapsed : Visibility.Visible;
        ZoomOutButton.Visibility = ZoomInButton.Visibility = width < 206 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateZoomAvailability()
    {
        var enabled = PhotoSurface.Source is not null && !_closed && !_inventoryBusy && !_closingAttempt;
        ZoomSlider.IsEnabled = enabled;
        ZoomInButton.IsEnabled = enabled && PhotoSurface.Viewport.RelativeZoom < Core.PhotoViewport.MaximumRelativeZoom;
        ZoomOutButton.IsEnabled = enabled && PhotoSurface.Viewport.RelativeZoom > 1;
    }

    private void UpdateZoomControls()
    {
        var available = PhotoSurface.Source is not null;
        Histogram.Track(PhotoSurface, PhotoSurface.IsMouseOver
            ? System.Windows.Input.Mouse.GetPosition(PhotoSurface) : null);
        if (ActiveComparison is null) { Overview.Update(PhotoSurface); }
        PreviewPlaceholder.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
        UpdateZoomAvailability();
        _updatingViewer = true;
        try
        {
            // Equal travel for each doubling, independent of resolution and fit scale.
            var viewport = PhotoSurface.Viewport;
            ZoomSlider.Maximum = Math.Log2(Core.PhotoViewport.MaximumRelativeZoom);
            ZoomSlider.Value = Math.Log2(Math.Max(1, viewport.RelativeZoom));
        }
        finally
        {
            _updatingViewer = false;
        }

        ZoomText.Text = available ? $"{PhotoSurface.Viewport.RelativeZoom * 100:0.#} %" : "—";
        System.Windows.Automation.AutomationProperties.SetItemStatus(ZoomSlider, ZoomText.Text);
        if (available && _displayedPath is not null)
        {
            PhotoStatus.Text = _detailError is null ? "" : "⚠";
            PhotoStatus.ToolTip = _detailError;
        }
    }

    private async Task EnsureFullResolutionAsync()
    {
        if (_closed || _detailFailed || _detailCancellation is not null || _displayedPath is not { } path
            || PhotoSurface.Source is not { } bitmap)
        {
            return;
        }

        var viewport = PhotoSurface.Viewport;
        var decodedScale = Math.Min((double)bitmap.PixelWidth / viewport.ImageWidth,
            (double)bitmap.PixelHeight / viewport.ImageHeight);
        if (decodedScale >= 1 || viewport.Zoom <= decodedScale + 0.000001)
        {
            return;
        }

        var generation = _photoGeneration;
        using var cancellation = new CancellationTokenSource();
        _detailCancellation = cancellation;
        UpdateZoomControls();
        try
        {
            var full = await DisplayLoader.LoadAsync(path, 0, cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested || generation != _photoGeneration)
            {
                return;
            }

            if (full.Bitmap.PixelWidth != viewport.ImageWidth || full.Bitmap.PixelHeight != viewport.ImageHeight)
            {
                throw new IOException(UiText.Get("La photo a changé de dimensions depuis son ouverture. Sélectionnez-le à nouveau."));
            }

            // Keep exactly the same zoom and center while upgrading the pixels.
            PhotoSurface.ReplaceBitmap(full.Bitmap);
        }
        catch (OperationCanceledException)
        {
            // Another selected photo owns the viewport.
        }
        catch (Exception exception)
        {
            if (!_closed && generation == _photoGeneration)
            {
                _detailFailed = true;
                _detailError = UiText.Get("Haute résolution indisponible, aperçu conservé : ") + exception.Message;
                _logger.LogWarning(exception, "Cannot load full resolution for {Path}", path);
            }
        }
        finally
        {
            if (ReferenceEquals(_detailCancellation, cancellation))
            {
                _detailCancellation = null;
                UpdateZoomControls();
            }
        }
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingViewer && PhotoSurface?.Source is not null)
        {
            PhotoSurface.ZoomRelativeTo(Math.Pow(2, e.NewValue));
        }
    }

    private static readonly double[] ZoomSteps =
        [100, 125, 150, 200, 300, 400, 600, 800, 1200, 1600, 2400, 3200, 4000, 5000];

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => StepZoom(true);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => StepZoom(false);

    private void StepZoom(bool increase)
    {
        var viewport = PhotoSurface.Viewport;
        var current = Math.Round(viewport.RelativeZoom * 100, 6);
        var target = increase
            ? ZoomSteps.FirstOrDefault(value => value > current, Core.PhotoViewport.MaximumRelativeZoom * 100)
            : ZoomSteps.LastOrDefault(value => value < current, 100);
        if (target == 100) { PhotoSurface.Fit(); }
        else { PhotoSurface.ZoomRelativeTo(target / 100); }
    }
}
