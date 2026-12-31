using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCull.Imaging;

namespace OpenCull.Core.Tests;

public sealed class JpegDisplayServiceTests : IDisposable
{
    [Fact]
    public void MetadataVectorsDisplayTheirValuesInsteadOfRuntimeTypeNames()
    {
        Assert.Equal("Lens 24–70mm", MetadataValueFormatter.Format(new[] { " Lens 24–70mm\0", "", "Lens 24–70mm" }));
        Assert.Equal("Wide · Tele", MetadataValueFormatter.Format(new object[] { new[] { "Wide" }, "Tele" }));
        Assert.Equal("400 · 800", MetadataValueFormatter.Format(new ushort[] { 400, 800 }));
        Assert.Equal("", MetadataValueFormatter.Format(null));
        Assert.Equal("Test Lens", MetadataValueFormatter.Format("Test Lens"));
    }

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"OpenCullDisplay-{Guid.NewGuid()}");

    public JpegDisplayServiceTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task LoadsScaledFrozenBitmapWithExifAndReleasesSource()
    {
        var path = Create("metadata.jpg", metadata: true);
        var before = File.ReadAllBytes(path);
        var photo = await new JpegDisplayService().LoadAsync(path, 16);
        Assert.Equal(16, photo.Bitmap.PixelWidth);
        Assert.Equal(8, photo.Bitmap.PixelHeight);
        Assert.True(photo.Bitmap.IsFrozen);
        Assert.Equal(32, photo.Exif.Width);
        Assert.Equal(16, photo.Exif.Height);
        Assert.Equal("Test Camera", photo.Exif.Camera);
        Assert.Equal("Test Lens", photo.Exif.Lens);
        Assert.Equal("2026:11:02 12:34:56", photo.Exif.TakenAt);
        Assert.Equal("1/125 s", photo.Exif.Exposure);
        Assert.Equal("2.8", photo.Exif.Aperture);
        Assert.Equal("400", photo.Exif.Iso);
        Assert.Equal("50 mm", photo.Exif.FocalLength);
        Assert.Null(photo.Exif.Warning);
        Assert.Equal(before, File.ReadAllBytes(path));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task MissingExifIsAllowedAndNativeResolutionDoesNotUpscale()
    {
        var path = Create("plain.jpg");
        var service = new JpegDisplayService();
        var native = await service.LoadAsync(path, 0);
        var fit = await service.LoadAsync(path, 2048);
        Assert.Equal(32, native.Bitmap.PixelWidth);
        Assert.Equal(16, native.Bitmap.PixelHeight);
        Assert.Equal(32, fit.Bitmap.PixelWidth);
        Assert.Equal((ushort)1, native.Exif.Orientation);
        Assert.Empty(native.Exif.Camera);
        Assert.Empty(native.Exif.Exposure);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task AppliesEveryExifOrientationIncludingMirrors(int orientation)
    {
        var path = Create($"orientation-{orientation}.jpg", orientation: (ushort)orientation);
        var photo = await new JpegDisplayService().LoadAsync(path, 0);
        using var stream = File.OpenRead(path);
        var original = new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var raw = Pixels(original);
        var actual = Pixels(photo.Bitmap);
        var width = original.PixelWidth;
        var height = original.PixelHeight;
        Assert.Equal(orientation >= 5 ? height : width, photo.Bitmap.PixelWidth);
        Assert.Equal(orientation >= 5 ? width : height, photo.Bitmap.PixelHeight);
        for (var y = 0; y < photo.Bitmap.PixelHeight; y++)
        {
            for (var x = 0; x < photo.Bitmap.PixelWidth; x++)
            {
                var (sourceX, sourceY) = orientation switch
                {
                    2 => (width - 1 - x, y),
                    3 => (width - 1 - x, height - 1 - y),
                    4 => (x, height - 1 - y),
                    5 => (y, x),
                    6 => (y, height - 1 - x),
                    7 => (width - 1 - y, height - 1 - x),
                    8 => (width - 1 - y, x),
                    _ => (x, y),
                };
                for (var channel = 0; channel < 4; channel++)
                {
                    Assert.Equal(raw[(sourceY * width + sourceX) * 4 + channel],
                        actual[(y * photo.Bitmap.PixelWidth + x) * 4 + channel]);
                }
            }
        }
    }

    [Fact]
    public async Task CacheReusesImagesButInvalidatesAfterFileChange()
    {
        var path = Create("cached.jpg");
        var service = new JpegDisplayService();
        var original = await service.LoadAsync(path, 16);
        Assert.Same(original, await service.LoadAsync(path, 16));
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));
        Assert.NotSame(original, await service.LoadAsync(path, 16));
        Assert.NotSame(original, await service.LoadAsync(path, 0));
        service.Clear();
        Assert.Equal(0, service.CachedBytes);
        Assert.Equal(0, service.CachedCount);
        Assert.NotSame(original, await service.LoadAsync(path, 16));
    }

    [Fact]
    public async Task LruEvictsLeastRecentlyUsedWithinBudget()
    {
        var a = Create("a.jpg");
        var b = Create("b.jpg");
        var c = Create("c.jpg");
        var service = new JpegDisplayService(8192);
        var first = await service.LoadAsync(a, 0);
        var second = await service.LoadAsync(b, 0);
        Assert.Same(first, await service.LoadAsync(a, 0));
        await service.LoadAsync(c, 0);
        Assert.InRange(service.CachedBytes, 1, 8192);
        Assert.Equal(2, service.CachedCount);
        Assert.Same(first, await service.LoadAsync(a, 0));
        Assert.NotSame(second, await service.LoadAsync(b, 0));
        Assert.InRange(service.CachedBytes, 1, 8192);
    }

    [Fact]
    public async Task OversizedEntryIsReturnedWithoutCaching()
    {
        var path = Create("oversize.jpg");
        var service = new JpegDisplayService(1);
        Assert.NotNull(await service.LoadAsync(path, 0));
        Assert.Equal(0, service.CachedBytes);
        Assert.Equal(0, service.CachedCount);
    }

    [Fact]
    public async Task CancellationDoesNotCacheAndNextRequestSucceeds()
    {
        var path = Create("cancelled.jpg");
        var service = new JpegDisplayService();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LoadAsync(path, 192, cancellation.Token));
        Assert.Equal(0, service.CachedCount);
        Assert.NotNull(await service.LoadAsync(path, 192));
    }

    [Fact]
    public async Task RejectsMissingRawAndInvalidJpegContentWithoutCaching()
    {
        var service = new JpegDisplayService();
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.LoadAsync(Path.Combine(_folder, "absent.nef"), 192));
        var bad = Path.Combine(_folder, "bad.jpg");
        File.WriteAllText(bad, "not a JPEG");
        await Assert.ThrowsAsync<FileFormatException>(() => service.LoadAsync(bad, 192));
        Assert.Equal(0, service.CachedCount);
    }

    [Fact]
    public async Task DeletedFileIsNotReturnedFromStaleCache()
    {
        var path = Create("deleted.jpg");
        var service = new JpegDisplayService();
        await service.LoadAsync(path, 192);
        File.Delete(path);
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.LoadAsync(path, 192));
    }

    private string Create(string name, bool metadata = false, ushort orientation = 1)
    {
        var path = Path.Combine(_folder, name);
        var data = new byte[32 * 16 * 3];
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var offset = (y * 32 + x) * 3;
                data[offset] = (byte)(x * 7);
                data[offset + 1] = (byte)(y * 13);
                data[offset + 2] = (byte)((x + y) * 5);
            }
        }

        var bitmap = BitmapSource.Create(32, 16, 96, 96, PixelFormats.Rgb24, null, data, 32 * 3);
        var exif = new BitmapMetadata("jpg");
        exif.SetQuery("/app1/ifd/{ushort=274}", orientation);
        if (metadata)
        {
            exif.SetQuery("/app1/ifd/{ushort=271}", "Test");
            exif.SetQuery("/app1/ifd/{ushort=272}", "Camera");
            exif.SetQuery("/app1/ifd/exif/{ushort=42036}", "Test Lens");
            exif.SetQuery("/app1/ifd/exif/{ushort=36867}", "2026:11:02 12:34:56");
            exif.SetQuery("/app1/ifd/exif/{ushort=33434}", (125UL << 32) | 1);
            exif.SetQuery("/app1/ifd/exif/{ushort=33437}", (10UL << 32) | 28);
            exif.SetQuery("/app1/ifd/exif/{ushort=34855}", (ushort)400);
            exif.SetQuery("/app1/ifd/exif/{ushort=37386}", (1UL << 32) | 50);
        }

        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap, null, exif, null));
        using var output = File.Create(path);
        encoder.Save(output);
        return path;
    }

    private static byte[] Pixels(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return pixels;
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
