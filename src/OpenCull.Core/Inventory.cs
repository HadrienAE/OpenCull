using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace OpenCull.Core;

public sealed record JpegInfo(int Width, int Height)
{
    public GroupingFeature? Feature { get; init; }
    internal int EmbeddedRating { get; init; }
}

public interface IJpegInspector
{
    // Inspectors must opt into concurrent calls.
    int MaxConcurrency => 1;
    JpegInfo Inspect(string path, CancellationToken cancellationToken = default);
    JpegInfo InspectJpeg(string path, Stream data, CancellationToken token) => Inspect(path, token);
}

public sealed record InventoryOptions(bool Recursive, IReadOnlyCollection<string> RawExtensions)
{
    public static string[] DefaultRawExtensions => [".arw", ".cr2", ".cr3", ".nef", ".nrw", ".dng", ".raf", ".orf", ".rw2", ".pef", ".srw"];
}

public sealed record InventoryEntry(
    string Name,
    string Status,
    string JpegPaths,
    string RawPaths,
    string Details,
    LogicalPhoto? Photo)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayStatus => UiText.Get(Status);
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayDetails => UiText.Get(Details);
    public static bool IsNormal(string status) => status is "Paire complète" or "RAW seul" or "JPEG seul"
        or "JPEG seul validé" or "RAW seul validé" or "Paire validée" or "Rejet validé";

    public string? SourceFolder { get; init; }
    public string? JpegHash { get; init; }
    public RawFileStamp? CompanionStamp { get; init; }

    internal void CheckCompanion()
    {
        if (Photo?.RawPath is { } path && CompanionStamp is { } expected && RawFileStamp.Read(path) != expected)
        { throw new IOException(UiText.Format($"Le RAW {Path.GetFileName(path)} a changé depuis l’import. Actualisez les dossiers de photos.")); }
    }
    public GroupingFeature? Feature { get; init; }
}

public sealed record RawFileStamp(long Size, long ModifiedUtcTicks)
{
    internal static RawFileStamp Read(string path)
    {
        var info = new FileInfo(path);
        return new(info.Length, info.LastWriteTimeUtc.Ticks);
    }
}

public sealed record InventoryResult(IReadOnlyList<InventoryEntry> Entries, int FilesExamined);

public sealed record InventoryProgress(bool InspectingPairs, int Completed, int? Total, string CurrentPath);

/// <summary>Read-only inventory. Only the display source is decoded.</summary>
public sealed class InventoryService(IJpegInspector jpegInspector)
{
    // Only successful inspections can be reused. A timestamp alone cannot identify
    // replacements, and identical bytes under a RAW extension use a different decoder.
    private readonly ConcurrentDictionary<(string Hash, bool Jpeg), JpegInfo> _inspections = new();
    public void ClearCache() => _inspections.Clear();

    public GroupingFeature? CachedFeature(InventoryEntry entry) =>
        entry.Feature ?? (entry.JpegHash != null && entry.Photo is { } photo &&
            _inspections.TryGetValue((entry.JpegHash, !photo.IsRawOnly), out var info) ? info.Feature : null);

    private async Task<(JpegInfo Info, string Hash)> InspectAsync(string path, CancellationToken token)
    {
        ValidationPaths.CheckNoLinks(path);
        // Keep the source read-locked on Windows between hashing and decoding.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var jpeg = RecyclePaths.IsJpeg(path);
        var length = stream.Length;
        // Bound memory even with several concurrent decoders. Larger files stay streamed.
        var buffer = jpeg && length <= 16 * 1024 * 1024 ? ArrayPool<byte>.Shared.Rent((int)length) : null;
        try
        {
            string hash;
            if (buffer != null)
            {
                await stream.ReadExactlyAsync(buffer.AsMemory(0, (int)length), token).ConfigureAwait(false);
                hash = Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, (int)length)));
            }
            else { hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)); }

            var key = (hash, jpeg);
            if (!_inspections.TryGetValue(key, out var info))
            {
                if (buffer != null)
                {
                    using var data = new MemoryStream(buffer, 0, (int)length, writable: false);
                    info = jpegInspector.InspectJpeg(path, data, token);
                }
                else { info = jpegInspector.Inspect(path, token); }
                if (jpeg)
                {
                    using var data = buffer == null ? null : new MemoryStream(buffer, 0, (int)length, writable: false);
                    Stream header = (Stream?)data ?? stream;
                    header.Position = 0;
                    info = info with { EmbeddedRating = RatingTransfer.ReadJpeg(header) };
                }
                token.ThrowIfCancellationRequested();
                if (info.Feature != null && _inspections.Count < 65536) { _inspections.TryAdd(key, info); }
            }
            return (info, hash);
        }
        finally { if (buffer != null) { ArrayPool<byte>.Shared.Return(buffer); } }
    }

    public static IEnumerable<IGrouping<string, string>> GroupCandidates(IEnumerable<string> candidates) =>
        candidates.GroupBy(path =>
            Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path)), StringComparer.OrdinalIgnoreCase);

    public Task<InventoryResult> ScanAsync(
        string folder,
        InventoryOptions options,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default,
        IProgress<InventoryProgress>? detailedProgress = null, ImportMode mode = ImportMode.Pairs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(options);
        var extensions = options.RawExtensions.Select(extension => extension.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (extensions.Any(extension => extension.Length < 2 || extension[0] != '.'
            || extension.Skip(1).Any(character => !char.IsLetterOrDigit(character)))
            || extensions.Contains(".jpg") || extensions.Contains(".jpeg"))
        {
            throw new ArgumentException(UiText.Get("Extensions RAW invalides : utilisez .nef, .cr3, etc., sans JPEG."));
        }

        return Task.Run(() => Scan(Path.GetFullPath(folder), options.Recursive, extensions, progress, cancellationToken, detailedProgress, mode),
            cancellationToken);
    }

    private Task<InventoryResult> Scan(string folder, bool recursive, HashSet<string> rawExtensions,
        IProgress<int>? progress, CancellationToken token, IProgress<InventoryProgress>? detailedProgress, ImportMode mode)
    {
        var (entries, candidates, examined) = Discover(folder, recursive, rawExtensions, progress, token, detailedProgress);
        candidates.RemoveAll(path => !mode.Includes(path));
        return InspectCandidates(folder, entries, candidates, examined, progress, token, detailedProgress, mode);
    }

    // Preview uses the same traversal as import, but decodes only the visible thumbnails.
    public static (List<InventoryEntry> Issues, List<string> Candidates, int Examined) Discover(
        string folder, bool recursive, HashSet<string> rawExtensions, IProgress<int>? progress,
        CancellationToken token, IProgress<InventoryProgress>? detailedProgress)
    {
        var entries = new List<InventoryEntry>();
        var candidates = new List<string>();
        var pending = new Stack<string>();
        pending.Push(folder);
        var examined = 0;
        detailedProgress?.Report(new(false, 0, null, folder));
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Reparse points are excluded to avoid loops and leaving the selected tree.
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    entries.Add(new(current, "Dossier ignoré", "", "", "Lien ou point de réanalyse.", null));
                    continue;
                }

                foreach (var path in Directory.EnumerateFiles(current))
                {
                    token.ThrowIfCancellationRequested();
                    examined++;
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    {
                        entries.Add(new(path, "Fichier ignoré", "", "", "Lien ou point de réanalyse.", null));
                    }
                    else if (IsJpeg(path) || rawExtensions.Contains(Path.GetExtension(path)))
                    {
                        candidates.Add(path);
                    }

                    if (examined % 100 == 0)
                    {
                        progress?.Report(examined);
                        detailedProgress?.Report(new(false, examined, null, path));
                    }
                }

                if (recursive)
                {
                    foreach (var child in Directory.EnumerateDirectories(current))
                    {
                        token.ThrowIfCancellationRequested();
                        pending.Push(child);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                entries.Add(new(current, "Erreur d'accès", "", "", exception.Message, null));
            }
        }

        return (entries, candidates, examined);
    }

    private async Task<InventoryResult> InspectCandidates(string folder, List<InventoryEntry> entries, List<string> candidates, int examined,
        IProgress<int>? progress, CancellationToken token, IProgress<InventoryProgress>? detailedProgress, ImportMode mode)
    {
        // Full directory + stem prevents pairing across different subdirectories.
        var pairs = GroupCandidates(candidates)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var inspected = 0;
        var reportClock = System.Diagnostics.Stopwatch.StartNew();
        detailedProgress?.Report(new(true, 0, pairs.Length, pairs.FirstOrDefault()?.FirstOrDefault() ?? folder));
        var results = new InventoryEntry[pairs.Length];
        var progressLock = new object();
        await Parallel.ForEachAsync(Enumerable.Range(0, pairs.Length), new ParallelOptions
        {
            MaxDegreeOfParallelism = jpegInspector.MaxConcurrency,
            CancellationToken = token
        }, async (index, workerToken) =>
        {
            var group = pairs[index];
            var jpegs = group.Where(IsJpeg).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var raws = group.Where(path => !IsJpeg(path)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var errors = new List<string>();
            JpegInfo? info = null;
            string? hash = null;
            RawFileStamp? stamp = null;
            if (jpegs.Length == 1 && raws.Length == 1)
            {
                try { stamp = RawFileStamp.Read(raws[0]); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { errors.Add($"{Path.GetFileName(raws[0])} : {ex.Message}"); }
            }
            var rawOnly = jpegs.Length == 0 && raws.Length == 1 && mode != ImportMode.Pairs;
            var primary = rawOnly ? raws : jpegs;
            foreach (var jpeg in primary)
            {
                workerToken.ThrowIfCancellationRequested();
                try
                {
                    if (primary.Length == 1 && raws.Length <= 1)
                    {
                        (info, hash) = await InspectAsync(jpeg, workerToken).ConfigureAwait(false);
                    }
                    else { info = jpegInspector.Inspect(jpeg, workerToken); }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                    or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException
                    or InvalidOperationException or FormatException)
                {
                    errors.Add($"{Path.GetFileName(jpeg)} : {exception.Message}");
                }
            }

            var ambiguous = jpegs.Length > 1 || raws.Length > 1;
            var status = ambiguous ? "Appairage ambigu" : errors.Count > 0 ? (rawOnly ? "RAW illisible" : "JPEG illisible")
                : rawOnly ? "RAW seul" : raws.Length == 0 && mode != ImportMode.Pairs ? "JPEG seul"
                : jpegs.Length == 0 ? "RAW isolé" : raws.Length == 0 ? "JPEG isolé" : "Paire complète";
            var photo = !ambiguous && errors.Count == 0 && primary.Length == 1
                ? new LogicalPhoto(primary[0], rawOnly ? null : raws.SingleOrDefault()) : null;
            if (photo != null) { photo.Rating = RatingTransfer.Import(photo, info?.EmbeddedRating ?? 0); }
            var feature = photo == null ? null : info?.Feature;
            if (feature != null && feature.Path != photo!.JpegPath) { feature = feature with { Path = photo.JpegPath }; }
            var details = errors.Count > 0 ? string.Join(" | ", errors)
                : info is not null ? $"{info.Width} × {info.Height}" : "Compagnon opaque, non ouvert.";
            results[index] = new(group.Key, status, string.Join(" | ", jpegs), string.Join(" | ", raws), details, photo)
                { JpegHash = hash, Feature = feature, CompanionStamp = stamp };
            lock (progressLock)
            {
                inspected++;
                if (reportClock.ElapsedMilliseconds >= 100 || inspected == pairs.Length)
                {
                    detailedProgress?.Report(new(true, inspected, pairs.Length, primary.FirstOrDefault() ?? group.Key));
                    reportClock.Restart();
                }
            }
        }).ConfigureAwait(false);
        entries.AddRange(results);

        token.ThrowIfCancellationRequested();
        progress?.Report(examined);
        return new(entries, examined);
    }

    private static bool IsJpeg(string path) =>
        Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path).Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
}
