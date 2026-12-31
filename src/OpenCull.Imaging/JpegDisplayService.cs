using System.Globalization;
using OpenCull.Core;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenCull.Imaging;

public sealed record PhotoExif(
    int Width, int Height, ushort Orientation, string Camera, string Lens,
    string TakenAt, string Exposure, string Aperture, string Iso, string FocalLength,
    string? Warning)
{
    internal CaptureInfo ToCapture() => new(
        DateTime.TryParseExact(TakenAt, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null,
        Camera, Lens, Width == Height ? PhotoShape.Square :
            (Width < Height) ^ (Orientation is >= 5 and <= 8) ? PhotoShape.Portrait : PhotoShape.Landscape);
}

public sealed record DisplayPhoto(BitmapSource Bitmap, PhotoExif Exif);

/// <summary>Read-only photo loading. Frozen bitmaps may cross dispatcher boundaries.</summary>
public sealed class JpegDisplayService
{
    private readonly object _sync = new();
    private readonly object _rawSync = new();
    private readonly SemaphoreSlim _workers = new(2);
    private readonly SemaphoreSlim _rawWorkers = new(2);
    private readonly Dictionary<CacheKey, LinkedListNode<CacheItem>> _cache = [];
    private readonly LinkedList<CacheItem> _recent = [];
    private readonly long _budget;
    private long _bytes;
    private long _generation;

    public JpegDisplayService(long cacheBudgetBytes = 96 * 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cacheBudgetBytes);
        _budget = cacheBudgetBytes;
    }

    public long CachedBytes { get { lock (_sync) { return _bytes; } } }
    public int CachedCount { get { lock (_sync) { return _cache.Count; } } }

    public void Clear()
    {
        lock (_sync)
        {
            _cache.Clear();
            _recent.Clear();
            _bytes = 0;
            _generation++;
        }
    }

    /// <param name="maxEdge">Maximum decoded edge in pixels; zero means original resolution.</param>
    public async Task<DisplayPhoto> LoadAsync(string path, int maxEdge, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(maxEdge);
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            throw new ArgumentException(UiText.Get("Extension photo manquante."), nameof(path));
        }

        // File metadata, cache lookup and decoding all run outside the UI thread.
        var workers = RecyclePaths.IsJpeg(path) ? _workers : _rawWorkers;
        await workers.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                long generation;
                lock (_sync) { generation = _generation; }
                var file = new FileInfo(Path.GetFullPath(path));
                var key = new CacheKey(file.FullName.ToUpperInvariant(), file.Length, file.LastWriteTimeUtc.Ticks, maxEdge);
                if (Lookup(key)?.Photo is { } cached) { return cached; }

                var photo = PhotoStream.Read(file.FullName, cancellationToken,
                    stream => Decode(stream, maxEdge, cancellationToken),
                    () => OpenSource(file.FullName, key, generation, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();
                // Include the source retained by an orientation transform.
                var cost = checked((long)photo.Bitmap.PixelWidth * photo.Bitmap.PixelHeight
                    * Math.Max(4, (photo.Bitmap.Format.BitsPerPixel + 7) / 8) * 2);
                Remember(new CacheItem(key, photo, cost), generation);
                return photo;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            workers.Release();
        }
    }

    private CacheItem? Lookup(CacheKey key)
    {
        lock (_sync)
        {
            if (!_cache.TryGetValue(key, out var node)) { return null; }
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value;
        }
    }

    private void Remember(CacheItem item, long generation)
    {
        lock (_sync)
        {
            if (generation != _generation || item.Bytes > _budget || _cache.ContainsKey(item.Key)) { return; }
            while (_bytes + item.Bytes > _budget && _recent.Last is { } oldest)
            {
                _recent.RemoveLast();
                _cache.Remove(oldest.Value.Key);
                _bytes -= oldest.Value.Bytes;
            }
            _cache.Add(item.Key, _recent.AddFirst(item));
            _bytes += item.Bytes;
        }
    }

    private Stream OpenSource(string path, CacheKey key, long generation, CancellationToken token)
    {
        if (RecyclePaths.IsJpeg(path)) { return File.OpenRead(path); }
        // Thumbnail, fitted preview and native zoom share one RAW development.
        // The intermediate JPEG competes with bitmaps for the same bounded budget.
        var sourceKey = key with { MaxEdge = -1 };
        lock (_rawSync)
        {
            token.ThrowIfCancellationRequested();
            if (Lookup(sourceKey)?.Developed is { } cached) { return new MemoryStream(cached, false); }
            var bytes = PhotoStream.DevelopRaw(path, token);
            Remember(new CacheItem(sourceKey, null, bytes.Length, bytes), generation);
            return new MemoryStream(bytes, false);
        }
    }

    internal static DisplayPhoto Decode(Stream stream, int maxEdge, CancellationToken token)
    {
        stream.Position = 0;
        if (stream.ReadByte() != 0xff || stream.ReadByte() != 0xd8)
        {
            throw new FileFormatException(UiText.Get("Le contenu n'est pas un JPEG."));
        }

        stream.Position = 0;
        var decoder = new JpegBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        var exif = ReadExif(frame, width, height);
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (maxEdge > 0 && Math.Max(width, height) > maxEdge)
        {
            if (width >= height)
            {
                bitmap.DecodePixelWidth = maxEdge;
            }
            else
            {
                bitmap.DecodePixelHeight = maxEdge;
            }
        }

        bitmap.EndInit();
        bitmap.Freeze();
        token.ThrowIfCancellationRequested();
        var oriented = ApplyOrientation(bitmap, exif.Orientation);
        oriented.Freeze();
        return new(oriented, exif);
    }

    private static BitmapSource ApplyOrientation(BitmapSource source, ushort orientation)
    {
        var matrix = orientation switch
        {
            2 => new Matrix(-1, 0, 0, 1, 0, 0),
            3 => new Matrix(-1, 0, 0, -1, 0, 0),
            4 => new Matrix(1, 0, 0, -1, 0, 0),
            5 => new Matrix(0, 1, 1, 0, 0, 0),
            6 => new Matrix(0, 1, -1, 0, 0, 0),
            7 => new Matrix(0, -1, -1, 0, 0, 0),
            8 => new Matrix(0, -1, 1, 0, 0, 0),
            _ => Matrix.Identity,
        };
        return matrix.IsIdentity ? source : new TransformedBitmap(source, new MatrixTransform(matrix));
    }

    public static CaptureInfo ReadCapture(string path, CancellationToken token) =>
        PhotoStream.Read(path, token, stream =>
        {
            var frame = new JpegBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            return ReadExif(frame, frame.PixelWidth, frame.PixelHeight).ToCapture();
        }, () => PhotoStream.Open(path, token));

    private static PhotoExif ReadExif(BitmapFrame frame, int width, int height)
    {
        string? warning = null;
        BitmapMetadata? metadata = null;
        try
        {
            metadata = frame.Metadata as BitmapMetadata;
        }
        catch (Exception exception) when (IsMetadataError(exception))
        {
            warning = UiText.Get("Métadonnées illisibles : ") + exception.Message;
        }

        object? Query(string query)
        {
            try
            {
                return metadata?.GetQuery(query);
            }
            catch (Exception exception) when (IsMetadataError(exception))
            {
                warning = UiText.Get("Certaines métadonnées sont illisibles.");
                return null;
            }
        }

        string Text(string query) => MetadataValueFormatter.Format(Query(query));
        string Rational(string query, string suffix)
        {
            var value = Query(query);
            if (value is not ulong packed || (uint)(packed >> 32) == 0)
            {
                return "";
            }

            var number = (double)(uint)packed / (uint)(packed >> 32);
            return number.ToString("0.####", CultureInfo.InvariantCulture) + suffix;
        }

        var orientationValue = Query("/app1/ifd/{ushort=274}");
        var orientation = orientationValue is ushort value && value is >= 1 and <= 8 ? value : (ushort)1;
        var camera = string.Join(" ", new[] { Text("/app1/ifd/{ushort=271}"), Text("/app1/ifd/{ushort=272}") }
            .Where(value => value.Length > 0));
        var lens = Text("/app1/ifd/exif/{ushort=42036}");
        var takenAt = Text("/app1/ifd/exif/{ushort=36867}");
        var rawExposure = Query("/app1/ifd/exif/{ushort=33434}");
        var exposure = MetadataValueFormatter.Exposure(rawExposure);
        var aperture = Rational("/app1/ifd/exif/{ushort=33437}", "");
        var iso = Text("/app1/ifd/exif/{ushort=34855}");
        var focalLength = Rational("/app1/ifd/exif/{ushort=37386}", " mm");
        return new(width, height, orientation, camera, lens, takenAt, exposure, aperture, iso, focalLength, warning);
    }

    private static bool IsMetadataError(Exception exception) => exception is NotSupportedException
        or ArgumentException or InvalidOperationException or FormatException or IOException
        or System.Runtime.InteropServices.COMException;

    private sealed record CacheKey(string Path, long Length, long ModifiedTicks, int MaxEdge);
    private sealed record CacheItem(CacheKey Key, DisplayPhoto? Photo, long Bytes, byte[]? Developed = null);
}
