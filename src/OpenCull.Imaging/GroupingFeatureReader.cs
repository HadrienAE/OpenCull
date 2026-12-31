using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCull.Core;

namespace OpenCull.Imaging;

public sealed record GroupingReadProgress(int Completed, int Total, int Warnings, string Path);
public sealed record GroupingReadResult(IReadOnlyList<GroupingFeature> Features, int Warnings);

public sealed class GroupingFeatureReader(JpegDisplayService loader, InventoryService? inventory = null)
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<InventoryEntry, GroupingFeature> _loaded = new();

    public async Task<GroupingReadResult> ReadEntriesAsync(IReadOnlyList<InventoryEntry> entries,
        IProgress<GroupingReadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var features = new GroupingFeature[entries.Count];
        var missing = new List<int>();
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            var path = entry.Photo!.JpegPath;
            var feature = entry.Feature ?? inventory?.CachedFeature(entry);
            if (feature == null && !_loaded.TryGetValue(entry, out feature)) { missing.Add(index); continue; }
            features[index] = feature.Path == path ? feature : feature with { Path = path };
        }
        if (missing.Count == 0) { return new(features, 0); }
        var result = await ReadManyAsync(missing.Select(i => entries[i].Photo!.JpegPath).ToArray(),
            progress, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < missing.Count; i++)
        {
            var index = missing[i];
            var feature = features[index] = result.Features[i];
            if (feature.Histogram.Length != 0) { _loaded.AddOrUpdate(entries[index], feature); }
        }
        return new(features, result.Warnings);
    }

    /// <summary>Two workers overlap JPEG reads without creating one task or decoder per catalog entry.</summary>
    public async Task<GroupingReadResult> ReadManyAsync(IReadOnlyList<string> paths,
        IProgress<GroupingReadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var features = new GroupingFeature[paths.Count];
        var completed = 0;
        var warnings = 0;
        var sync = new object();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, paths.Count), new ParallelOptions
        {
            MaxDegreeOfParallelism = 2,
            CancellationToken = cancellationToken,
        }, async (index, token) =>
        {
            var warning = false;
            try { features[index] = await ReadAsync(paths[index], token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                warning = true;
                features[index] = new(paths[index], null, 0, [], []);
            }
            lock (sync)
            {
                completed++;
                if (warning) { warnings++; }
                if (clock.ElapsedMilliseconds >= 100 || completed == paths.Count)
                {
                    progress?.Report(new(completed, paths.Count, warnings, paths[index]));
                    clock.Restart();
                }
            }
        }).ConfigureAwait(false);
        return new(features, warnings);
    }

    public async Task<GroupingFeature> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var photo = await loader.LoadAsync(path, 128, cancellationToken).ConfigureAwait(false);
        return Extract(path, photo, cancellationToken);
    }

    internal static GroupingFeature Extract(string path, DisplayPhoto photo, CancellationToken cancellationToken)
    {
        var bitmap = new FormatConvertedBitmap(photo.Bitmap, PixelFormats.Rgb24, null, 0);
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var pixels = new byte[width * height * 3];
        bitmap.CopyPixels(pixels, width * 3, 0);
        var histogram = new double[24];
        var spatial = new double[48];
        // Horizontal gradients suppress broad horizontal bands such as sky and grass.
        const int edge = 16;
        Span<float> details = stackalloc float[edge * edge];
        details.Clear();
        Span<int> samples = stackalloc int[edge * edge];
        samples.Clear();
        var counts = new int[16];
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 3;
                var region = y * edge / height * edge + x * edge / width;
                var luminance = (54 * pixels[offset] + 183 * pixels[offset + 1] + 19 * pixels[offset + 2]) >> 8;
                samples[region]++;
                details[region] += luminance;
                var cell = Math.Min(3, y * 4 / height) * 4 + Math.Min(3, x * 4 / width);
                counts[cell]++;
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = pixels[offset + channel];
                    histogram[channel * 8 + value / 32] += 1.0 / (width * height);
                    spatial[cell * 3 + channel] += value / 255.0;
                }
            }
        }

        for (var cell = 0; cell < 16; cell++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                spatial[cell * 3 + channel] /= Math.Max(1, counts[cell]);
            }
        }

        double Gray(int x, int y)
        {
            var offset = (Math.Min(height - 1, y * height / 8) * width + Math.Min(width - 1, x * width / 9)) * 3;
            return pixels[offset] * 0.299 + pixels[offset + 1] * 0.587 + pixels[offset + 2] * 0.114;
        }

        ulong hash = 0;
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++) { if (Gray(x, y) > Gray(x + 1, y)) { hash |= 1UL << (y * 8 + x); } }
        }

        for (var i = 0; i < details.Length; i++) { details[i] /= Math.Max(1, samples[i]); }
        double energy = 0;
        for (var i = 0; i < details.Length; i++)
        {
            if (i % edge == edge - 1) { continue; }
            var gradient = details[i + 1] - details[i];
            energy += gradient * gradient;
        }
        var capture = photo.Exif.ToCapture();
        return new(path, capture.Taken, hash, histogram, spatial, (double)width / height)
        { Capture = capture, HorizontalContrast = Math.Sqrt(energy / (edge * (edge - 1))) };
    }
}
