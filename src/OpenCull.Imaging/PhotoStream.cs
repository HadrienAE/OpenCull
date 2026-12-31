using System.Buffers.Binary;
using System.IO;
using ImageMagick;
using OpenCull.Core;

namespace OpenCull.Imaging;

internal static class PhotoStream
{
    // LibRaw develops the original locally. The JPEG stream is transient and never enters the catalog.
    private static readonly SemaphoreSlim Develop = new(1);

    // RAF headers contain big-endian byte offsets to a standalone camera-rendered JPEG.
    // Read only that segment, never the sensor data, when a valid preview is present.
    internal static T Read<T>(string path, CancellationToken token, Func<Stream, T> decode, Func<Stream> fallback)
    {
        if (Path.GetExtension(path).Equals(".raf", StringComparison.OrdinalIgnoreCase))
        {
            using var input = File.OpenRead(path);
            Span<byte> header = stackalloc byte[92];
            if (input.Length >= header.Length)
            {
                input.ReadExactly(header);
                var offset = BinaryPrimitives.ReadUInt32BigEndian(header[84..]);
                var length = BinaryPrimitives.ReadUInt32BigEndian(header[88..]);
                if (header.StartsWith("FUJIFILMCCD-RAW "u8) && offset >= header.Length
                    && length is >= 4 and <= 32 * 1024 * 1024 && offset <= input.Length - length)
                {
                    token.ThrowIfCancellationRequested();
                    input.Position = offset;
                    var bytes = GC.AllocateUninitializedArray<byte>((int)length);
                    input.ReadExactly(bytes);
                    token.ThrowIfCancellationRequested();
                    if (bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[^2] == 0xff && bytes[^1] == 0xd9)
                    {
                        using var preview = new MemoryStream(bytes, false);
                        try { return decode(preview); }
                        catch (Exception error) when (error is IOException or NotSupportedException or FormatException
                            or ArgumentException or System.Runtime.InteropServices.COMException)
                        {
                            // A damaged preview does not necessarily mean the RAW itself is unreadable.
                        }
                    }
                }
            }
        }
        token.ThrowIfCancellationRequested();
        using var source = fallback();
        return decode(source);
    }

    internal static Stream Open(string path, CancellationToken token)
    {
        if (RecyclePaths.IsJpeg(path)) { return File.OpenRead(path); }
        return new MemoryStream(DevelopRaw(path, token), writable: false);
    }

    internal static byte[] DevelopRaw(string path, CancellationToken token)
    {
        Develop.Wait(token);
        try
        {
            using var input = File.OpenRead(path);
            using var image = new MagickImage();
            image.Progress += (_, progress) => progress.Cancel = token.IsCancellationRequested;
            image.Read(input, MagickFormat.Dng);
            token.ThrowIfCancellationRequested();
            image.AutoOrient();
            image.Quality = 95;
            return image.ToByteArray(MagickFormat.Jpeg);
        }
        catch (MagickException error)
        {
            token.ThrowIfCancellationRequested();
            throw new FileFormatException(UiText.Get("Impossible de décoder le RAW avec LibRaw."), error);
        }
        finally { Develop.Release(); }
    }
}