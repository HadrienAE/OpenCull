using OpenCull.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenCull.Imaging;

namespace OpenCull.App;

/// <summary>Loads only realized cells; cancellation and identity checks protect recycled cells.</summary>
public sealed class ThumbnailView : Border
{
    public static readonly DependencyProperty JpegPathProperty = DependencyProperty.Register(
        nameof(JpegPath), typeof(string), typeof(ThumbnailView), new PropertyMetadata(null, OnRequestChanged));
    public static readonly DependencyProperty LoaderProperty = DependencyProperty.Register(
        nameof(Loader), typeof(JpegDisplayService), typeof(ThumbnailView), new PropertyMetadata(null, OnRequestChanged));
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _message = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };
    private CancellationTokenSource? _loading;

    public ThumbnailView()
    {
        var grid = new Grid();
        grid.Children.Add(_image);
        grid.Children.Add(_message);
        Child = grid;
        Loaded += (_, _) => ScheduleReload();
        // A temporary loss of visibility must not discard an already decoded image.
        IsVisibleChanged += (_, _) => Recover();
        Unloaded += (_, _) =>
        {
            _loading?.Cancel();
            _image.Source = null;
        };
    }

    public string? JpegPath { get => (string?)GetValue(JpegPathProperty); set => SetValue(JpegPathProperty, value); }
    public JpegDisplayService? Loader { get => (JpegDisplayService?)GetValue(LoaderProperty); set => SetValue(LoaderProperty, value); }

    private static void OnRequestChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (ThumbnailView)sender;
        view._image.Source = null;
        view.ScheduleReload();
    }

    private bool _queued;
    internal void Recover()
    {
        if (!IsLoaded || !IsVisible || _queued || _loading is { IsCancellationRequested: false }) { return; }
        if (_image.Source is null) { ScheduleReload(); }
        else { _image.InvalidateVisual(); }
    }

    private void ScheduleReload()
    {
        _loading?.Cancel();
        if (_queued) { return; }
        _queued = true;
        // Wait for ancestor bindings, visibility and recycled item containers to settle.
        Dispatcher.InvokeAsync(() =>
        {
            _queued = false;
            Reload();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private async void Reload()
    {
        _loading?.Cancel();
        _message.Text = "";
        _message.ToolTip = null;
        if (!IsLoaded || JpegPath is not { } path || Loader is not { } loader)
        {
            _image.Source = null;
            return;
        }
        if (!IsVisible) { return; }
        _image.Source = null;

        using var cancellation = new CancellationTokenSource();
        _loading = cancellation;
        _message.Text = UiText.Get("Chargement…");
        try
        {
            var photo = await loader.LoadAsync(path, 192, cancellation.Token);
            if (!cancellation.IsCancellationRequested && ReferenceEquals(_loading, cancellation) && IsLoaded)
            {
                _image.Source = photo.Bitmap;
                _message.Text = "";
            }
        }
        catch (OperationCanceledException)
        {
            // An unloaded or recycled cell has no result to display.
        }
        catch (Exception exception)
        {
            if (!cancellation.IsCancellationRequested && ReferenceEquals(_loading, cancellation) && IsLoaded)
            {
                _message.Text = UiText.Get("Photo indisponible");
                _message.ToolTip = exception.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_loading, cancellation))
            {
                _loading = null;
            }
        }
    }
}
