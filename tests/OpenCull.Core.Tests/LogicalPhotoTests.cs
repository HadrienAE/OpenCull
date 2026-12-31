using OpenCull.Core;

namespace OpenCull.Core.Tests;

public sealed class LogicalPhotoTests
{
    [Fact]
    public void ConstructionPreservesReferencesAndDefaults()
    {
        var photo = new LogicalPhoto("fictional/photo.jpg", "fictional/photo.raw");
        Assert.Equal("fictional/photo.jpg", photo.JpegPath);
        Assert.Equal("fictional/photo.raw", photo.RawPath);
        Assert.Equal(PhotoCategory.Unclassified, photo.Category);
        Assert.Equal(0, photo.Rating);
    }

    [Fact]
    public void CompanionMayBeAbsent()
    {
        Assert.Null(new LogicalPhoto("fictional/photo.jpg").RawPath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingJpegReferenceIsRejected(string? path)
    {
        Assert.ThrowsAny<ArgumentException>(() => new LogicalPhoto(path!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void EmptyCompanionReferenceIsRejected(string path)
    {
        Assert.ThrowsAny<ArgumentException>(() => new LogicalPhoto("fake.jpg", path));
    }

    [Theory]
    [InlineData(PhotoCategory.Unclassified, 0)]
    [InlineData(PhotoCategory.Rejected, 1)]
    [InlineData(PhotoCategory.JpegOnly, 2)]
    [InlineData(PhotoCategory.GoodToEdit, 3)]
    [InlineData(PhotoCategory.BestToEdit, 4)]
    public void CategoryCodesAreStableAndRatingIsIndependent(PhotoCategory category, int code)
    {
        var photo = new LogicalPhoto("fake.jpg") { Rating = 5, Category = category };
        Assert.Equal(code, (int)photo.Category);
        Assert.Equal(5, photo.Rating);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void RatingDoesNotChangeCategory(int rating)
    {
        var photo = new LogicalPhoto("fake.jpg") { Category = PhotoCategory.GoodToEdit, Rating = rating };
        Assert.Equal(rating, photo.Rating);
        Assert.Equal(PhotoCategory.GoodToEdit, photo.Category);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void InvalidRatingPreservesPreviousValue(int rating)
    {
        var photo = new LogicalPhoto("fake.jpg") { Rating = 3 };
        Assert.Throws<ArgumentOutOfRangeException>(() => photo.Rating = rating);
        Assert.Equal(3, photo.Rating);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void InvalidCategoryPreservesPreviousValue(int category)
    {
        var photo = new LogicalPhoto("fake.jpg") { Category = PhotoCategory.BestToEdit };
        Assert.Throws<ArgumentOutOfRangeException>(() => photo.Category = (PhotoCategory)category);
        Assert.Equal(PhotoCategory.BestToEdit, photo.Category);
    }
}
