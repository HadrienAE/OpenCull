using System.Buffers;
using System.IO;
using System.Windows.Media.Imaging;
using OpenCull.Core;

namespace OpenCull.Imaging;

public sealed class WpfJpegInspector : IJpegInspector
{
    public int MaxConcurrency => Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    public JpegInfo Inspect(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return PhotoStream.Read(path, cancellationToken, stream => InspectJpeg(path, stream, cancellationToken),
            () => PhotoStream.Open(path, cancellationToken));
    }

    public JpegInfo InspectJpeg(string path, Stream stream, CancellationToken cancellationToken)
    {
        var decoder = new JpegBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        // Validate every pixel in bounded strips, avoiding thousands of managed/WIC calls per JPEG.
        var stride = checked((frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8);
        var rowsPerStrip = Math.Min(frame.PixelHeight, Math.Max(1, 1024 * 1024 / stride));
        var strip = ArrayPool<byte>.Shared.Rent(checked(stride * rowsPerStrip));
        try
        {
            for (var y = 0; y < frame.PixelHeight; y += rowsPerStrip)
            {
                cancellationToken.ThrowIfCancellationRequested();
                frame.CopyPixels(new System.Windows.Int32Rect(0, y, frame.PixelWidth, Math.Min(rowsPerStrip, frame.PixelHeight - y)), strip, stride, 0);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(strip); }

        var info = new JpegInfo(frame.PixelWidth, frame.PixelHeight);
        try
        {
            var display = JpegDisplayService.Decode(stream, 128, cancellationToken);
            return info with { Feature = GroupingFeatureReader.Extract(path, display, cancellationToken) };
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            // A grouping failure must not discard a readable photo. The reader can retry independently.
            return info;
        }
    }
}
