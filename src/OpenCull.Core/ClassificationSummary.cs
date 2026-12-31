namespace OpenCull.Core;

/// <summary>Small category/rating histogram; committed edits do not rescan the catalog.</summary>
public sealed class ClassificationSummary
{
    private readonly int[,] _counts = new int[10, 6];
    public int Total { get; private set; }
    public int Classified { get; private set; }
    public int Rated { get; private set; }

    public void Reset(IEnumerable<LogicalPhoto> photos)
    {
        Array.Clear(_counts);
        Total = Classified = Rated = 0;
        foreach (var photo in photos)
        {
            _counts[(int)photo.Category, photo.Rating]++;
            Total++;
            if (photo.Category != PhotoCategory.Unclassified) { Classified++; }
            if (photo.Rating > 0) { Rated++; }
        }
    }

    public void Change(PhotoCategory previousCategory, int previousRating, PhotoCategory category, int rating)
    {
        _counts[(int)previousCategory, previousRating]--;
        _counts[(int)category, rating]++;
        Classified += (category != PhotoCategory.Unclassified ? 1 : 0) - (previousCategory != PhotoCategory.Unclassified ? 1 : 0);
        Rated += (rating > 0 ? 1 : 0) - (previousRating > 0 ? 1 : 0);
    }

    public int[] RatingCounts(IEnumerable<PhotoCategory> categories)
    {
        var counts = new int[6];
        foreach (var category in categories)
        {
            for (var rating = 0; rating < counts.Length; rating++) { counts[rating] += _counts[(int)category, rating]; }
        }
        return counts;
    }
}
