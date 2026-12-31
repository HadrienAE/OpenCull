using OpenCull.Core;

namespace OpenCull.Core.Tests;

public sealed class ClassificationSummaryTests
{
    [Fact]
    public void ThousandsOfCommittedChangesMatchFullCountsAndCategoryIntersections()
    {
        var photos = Enumerable.Range(0, 10000).Select(index => new LogicalPhoto($"{index}.jpg")
        {
            Category = (PhotoCategory)(index % 5),
            Rating = index % 6,
        }).ToArray();
        var summary = new ClassificationSummary();
        summary.Reset(photos);
        var random = new Random(724);
        for (var index = 0; index < 5000; index++)
        {
            var photo = photos[random.Next(photos.Length)];
            var category = (PhotoCategory)random.Next(5);
            var rating = random.Next(6);
            summary.Change(photo.Category, photo.Rating, category, rating);
            photo.Category = category;
            photo.Rating = rating;
        }
        Assert.Equal(photos.Length, summary.Total);
        Assert.Equal(photos.Count(photo => photo.Category != PhotoCategory.Unclassified), summary.Classified);
        Assert.Equal(photos.Count(photo => photo.Rating > 0), summary.Rated);
        var filter = new LibraryFilter();
        filter.Categories.Clear();
        filter.Categories.UnionWith([PhotoCategory.Unclassified, PhotoCategory.BestToEdit]);
        Assert.Equal(filter.RatingCounts(photos), summary.RatingCounts(filter.Categories));
        summary.Reset([]);
        Assert.Equal(0, summary.Total);
        Assert.Equal(0, summary.Classified);
        Assert.Equal(0, summary.Rated);
        Assert.All(summary.RatingCounts(Enum.GetValues<PhotoCategory>()), count => Assert.Equal(0, count));
    }
}
