using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace OpenCull.App;

public sealed class PhotoHistogram : FrameworkElement
{
    protected override Size MeasureOverride(Size availableSize) =>
        new(0, double.IsFinite(availableSize.Width) ? Math.Min(MaxHeight, availableSize.Width / 2) : MinHeight);

    private Drawing? _previous;
    private Drawing? _current;
    private readonly byte[] _sample = new byte[5 * 5 * 4];
    private FormatConvertedBitmap? _pixels;
    internal int? Marker { get; private set; }

    private static int Luminance(int r, int g, int b) => (54 * r + 183 * g + 19 * b + 128) >> 8;

    internal void Track(PhotoViewer viewer, Point? pointer)
    {
        int? value = null;
        if (pointer is { } p && viewer.Source is { } source &&
            p.X >= 0 && p.Y >= 0 && p.X < viewer.ActualWidth && p.Y < viewer.ActualHeight)
        {
            var bounds = viewer.Viewport.Bounds;
            double u = (p.X - bounds.X) / bounds.Width;
            double v = (p.Y - bounds.Y) / bounds.Height;
            if (u is >= 0 and < 1 && v is >= 0 and < 1)
            {
                value = Sample(source, (int)(u * source.PixelWidth), (int)(v * source.PixelHeight));
            }
        }
        if (value is null) { _pixels = null; }
        if (Marker == value) { return; }
        Marker = value;
        InvalidateVisual();
    }

    private int Sample(BitmapSource source, int x, int y)
    {
        if (_pixels?.Source != source)
        {
            _pixels = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        }
        int left = Math.Max(0, x - 2), top = Math.Max(0, y - 2);
        int width = Math.Min(source.PixelWidth, x + 3) - left;
        int height = Math.Min(source.PixelHeight, y + 3) - top;
        _pixels.CopyPixels(new Int32Rect(left, top, width, height), _sample, width * 4, 0);
        int sum = 0, count = width * height;
        for (int i = 0; i < count * 4; i += 4)
        {
            sum += Luminance(_sample[i + 2], _sample[i + 1], _sample[i]);
        }
        return (sum + count / 2) / count;
    }
    private static readonly DependencyProperty BlendProperty = DependencyProperty.Register(
        "Blend", typeof(double), typeof(PhotoHistogram), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    internal static int[][] Count(BitmapSource source, CancellationToken token)
    {
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        var bins = new[] { new int[256], new int[256], new int[256], new int[256] };
        int stride = bitmap.PixelWidth * 4;
        var buffer = new byte[stride * Math.Min(32, bitmap.PixelHeight)];
        for (int y = 0; y < bitmap.PixelHeight; y += 32)
        {
            token.ThrowIfCancellationRequested();
            int height = Math.Min(32, bitmap.PixelHeight - y);
            bitmap.CopyPixels(new Int32Rect(0, y, bitmap.PixelWidth, height), buffer, stride, 0);
            for (int i = 0; i < height * stride; i += 4)
            {
                int b = buffer[i], g = buffer[i + 1], r = buffer[i + 2];
                bins[0][r]++;
                bins[1][g]++;
                bins[2][b]++;
                bins[3][Luminance(r, g, b)]++;
            }
        }
        return bins;
    }

    private static Drawing Plot(BitmapSource bitmap, CancellationToken token)
    {
        var bins = Count(bitmap, token);
        // Smooth over adjacent tones before scaling all channels together.
        var curves = bins.Select(channel => Enumerable.Range(0, 256).Select(x =>
            (channel[Math.Max(0, x - 2)] + 4d * channel[Math.Max(0, x - 1)] + 6d * channel[x] +
             4d * channel[Math.Min(255, x + 1)] + channel[Math.Min(255, x + 2)]) / 16).ToArray()).ToArray();
        double peak = curves.Max(channel => channel.Max());
        var red = curves[0];
        var green = curves[1];
        var blue = curves[2];
        var plot = new DrawingGroup();
        using (var dc = plot.Open())
        {
            // Explicit overlap areas avoid blending away the lower channels.
            Area(x => red[x], Color.FromRgb(189, 47, 42));
            Area(x => green[x], Color.FromRgb(40, 137, 64));
            Area(x => blue[x], Color.FromRgb(24, 86, 164));
            Area(x => Math.Min(red[x], green[x]), Color.FromRgb(157, 145, 53));
            Area(x => Math.Min(red[x], blue[x]), Color.FromRgb(132, 75, 145));
            Area(x => Math.Min(green[x], blue[x]), Color.FromRgb(43, 137, 152));
            Area(x => Math.Min(red[x], Math.Min(green[x], blue[x])), Color.FromRgb(191, 191, 191));
            Area(x => curves[3][x], Color.FromArgb(58, 224, 224, 224));

            void Area(Func<int, double> sample, Color color)
            {
                var shape = new StreamGeometry();
                using (var path = shape.Open())
                {
                    path.BeginFigure(new Point(0, 100), true, false);
                    for (int x = 0; x < 256; x++)
                    {
                        // Keep low-frequency tones legible even beside a narrow, dominant peak.
                        double height = 98 * Math.Sqrt(sample(x) / peak);
                        path.LineTo(new Point(x, 100 - height), true, false);
                    }
                    path.LineTo(new Point(255, 100), true, false);
                }
                dc.DrawGeometry(new SolidColorBrush(color), null, shape);
            }
        }
        plot.Freeze();
        return plot;
    }

    internal async Task ShowAsync(BitmapSource source, CancellationToken token)
    {
        var plot = await Task.Run(() => Plot(source, token), token);
        token.ThrowIfCancellationRequested();
        _previous = _current;
        _current = plot;
        BeginAnimation(BlendProperty, _previous is not null && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145)) { FillBehavior = FillBehavior.Stop }
            : null);
        InvalidateVisual();
    }

    internal void Clear()
    {
        Marker = null;
        _pixels = null;
        _current = _previous = null;
        BeginAnimation(BlendProperty, null);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_current is null) { return; }
        var blend = (double)GetValue(BlendProperty);
        dc.PushTransform(new ScaleTransform(ActualWidth / 255, ActualHeight / 100));
        if (_previous != null && blend < 1)
        {
            dc.PushOpacity(1 - blend);
            dc.DrawDrawing(_previous);
            dc.Pop();
        }
        dc.PushOpacity(blend);
        dc.DrawDrawing(_current);
        dc.Pop();
        dc.Pop();
        if (Marker is int level && ActualWidth >= 3)
        {
            var x = Math.Clamp(level * ActualWidth / 255, 1.5, ActualWidth - 1.5);
            var top = new Point(x, 0);
            var bottom = new Point(x, ActualHeight);
            dc.PushOpacity(0.65);
            dc.DrawLine(new Pen(Brushes.Black, 1.5), top, bottom);
            dc.DrawLine(new Pen(Brushes.White, 0.8), top, bottom);
            dc.Pop();
        }
    }
}
