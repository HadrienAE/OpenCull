using System.Text.RegularExpressions;

namespace OpenCull.Core;

public enum LibraryOrder { Inventory, Capture, Filename, Rating, Category, Size, Camera, Folder }

public enum PhotoShape { All, Portrait, Landscape, Square }

public sealed record CaptureInfo(DateTime? Taken, string Camera, string Lens, PhotoShape Shape = PhotoShape.All);

public sealed record LibraryFacts(CaptureInfo? Capture = null, long? Bytes = null);

public sealed record LibraryQuery
{
    public LibraryOrder Order { get; init; }
    public bool Descending { get; init; }
    private Regex? _pattern;
    public string Name
    {
        get;
        init
        {
            field = value;
            _pattern = null;
            if (value.Length == 0) { return; }
            try
            {
                _pattern = new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(20));
            }
            catch (RegexParseException) { /* An incomplete expression yields an empty result. */ }
        }
    } = "";
    public IReadOnlySet<string>? Folders { get; init; }
    public IReadOnlySet<string>? Cameras { get; init; }
    public IReadOnlySet<string>? Lenses { get; init; }
    public DateTime? From { get; init; }
    public DateTime? Until { get; init; }
    public TimeOnly? StartTime { get; init; }
    public TimeOnly? EndTime { get; init; }
    public PhotoShape Shape { get; init; }
    public PhotoFiles Format { get; init; }
    public bool? Stacked { get; init; }
    public bool HasFilters => Name.Length > 0 || Folders != null || Cameras != null || Lenses != null
        || From != null || Until != null || StartTime != null || EndTime != null || Shape != PhotoShape.All
        || Format != PhotoFiles.None || Stacked != null;

    public bool Matches(InventoryEntry entry, LibraryFacts facts, bool stacked, string? defaultFolder = null)
    {
        if (entry.Photo is not { } photo) { return false; }
        var info = facts.Capture;
        return (Format == PhotoFiles.None || photo.Components == Format)
            && (Stacked == null || Stacked == stacked)
            && (Folders == null || Folders.Contains(entry.SourceFolder ?? defaultFolder ?? ""))
            && (Cameras == null || Cameras.Contains(info?.Camera ?? ""))
            && (Lenses == null || Lenses.Contains(info?.Lens ?? ""))
            && (Shape == PhotoShape.All || info?.Shape == Shape)
            && MatchesCaptureTime(info?.Taken)
            && (Name.Length == 0 || _pattern != null && (_pattern.IsMatch(Path.GetFileName(photo.JpegPath))
                || photo.RawPath is { } raw && _pattern.IsMatch(Path.GetFileName(raw))));
    }

    private bool MatchesCaptureTime(DateTime? taken)
    {
        if (taken is not { } value) { return From == null && Until == null && StartTime == null && EndTime == null; }
        var time = TimeOnly.FromDateTime(value);
        if (From == null && Until == null && StartTime > EndTime)
        { return time >= StartTime || time <= EndTime; }
        if (From != null && value.Date < From || Until != null && value.Date > Until) { return false; }
        return (StartTime == null || value.Date > From || time >= StartTime)
            && (EndTime == null || value.Date < Until || time <= EndTime);
    }

    // Only representatives enter this sort. Stable ties retain the original inventory order.
    public InventoryEntry[] Sort(InventoryEntry[] entries, Func<InventoryEntry, LibraryFacts> facts)
    {
        if (Order == LibraryOrder.Inventory) { return Descending ? entries.Reverse().ToArray() : entries; }
        object? Key(InventoryEntry entry)
        {
            var photo = entry.Photo!;
            return Order switch
            {
                LibraryOrder.Capture => facts(entry).Capture?.Taken,
                LibraryOrder.Filename => Path.GetFileName(photo.JpegPath),
                LibraryOrder.Rating => photo.Rating,
                LibraryOrder.Category => (int)photo.Category,
                LibraryOrder.Size => facts(entry).Bytes,
                LibraryOrder.Camera => facts(entry).Capture?.Camera is { Length: > 0 } camera ? camera : null,
                LibraryOrder.Folder => Path.GetDirectoryName(photo.JpegPath),
                _ => null
            };
        }
        var comparer = Comparer<object?>.Create((a, b) =>
        {
            if (a == null || b == null) { return a == b ? 0 : a == null ? 1 : -1; }
            var result = a is string text ? StringComparer.OrdinalIgnoreCase.Compare(text, (string)b)
                : ((IComparable)a).CompareTo(b);
            return Descending ? -Math.Sign(result) : result;
        });
        return entries.OrderBy(Key, comparer).ToArray();
    }
}
