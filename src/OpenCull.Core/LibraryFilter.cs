namespace OpenCull.Core;

public sealed class LibraryFilter
{
    public HashSet<PhotoCategory> Categories { get; } = Enumerable.Range(0, 5).Select(value => (PhotoCategory)value).ToHashSet();
    public HashSet<int> Ratings { get; } = [];
    public bool Restricted => Categories.Count != 5 || Ratings.Count != 0;
    public bool Matches(LogicalPhoto photo) => Categories.Contains(photo.Category) && (Ratings.Count == 0 || Ratings.Contains(photo.Rating));
    public int[] RatingCounts(IEnumerable<LogicalPhoto> photos)
    {
        var counts = new int[6];
        foreach (var photo in photos) { if (Categories.Contains(photo.Category)) { counts[photo.Rating]++; } }
        return counts;
    }
    public void Reset() { Categories.Clear(); Categories.UnionWith(Enumerable.Range(0, 5).Select(value => (PhotoCategory)value)); Ratings.Clear(); }
}
