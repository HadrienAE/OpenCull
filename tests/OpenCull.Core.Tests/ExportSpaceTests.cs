using System.IO;
using OpenCull.Core;

namespace OpenCull.Core.Tests;

public sealed class ExportSpaceTests
{
    private static PlannedFile Copy(string path, long length) =>
        new("id", @"C:\photo.jpg", PhotoCategory.Unclassified, FileActionKind.Copy, @"C:\photo.jpg",
            path, length, 0, "");

    [Theory]
    [InlineData(94, false, false)]
    [InlineData(95, false, false)]
    [InlineData(96, true, false)]
    [InlineData(100, true, false)]
    [InlineData(101, false, true)]
    public void WarningStartsBelowFivePercent(long required, bool low, bool blocked)
    {
        var space = new ExportSpace("D", required, new DiskCapacity(100, 100));
        Assert.Equal(blocked, space.Blocked);
        Assert.Equal(low, space.Low);
    }

    [Fact]
    public async Task ResumedExportCountsOnlyFreshWritesIncludingSidecars()
    {
        var files = new[]
        {
            Copy(@"D:\a.jpg", 20) with { State = FileActionState.Copying },
            Copy(@"d:\folder\b.xmp", 0) with { Rating = 2, Generated = true, OutputLength = 12 },
            Copy(@"D:\done.jpg", 90) with { State = FileActionState.CopyReady },
            Copy(@"D:\verified.jpg", 90) with { State = FileActionState.Verified },
            Copy(@"E:\b.jpg", 8) with { Kind = FileActionKind.Move },
            Copy(@"E:\trash.jpg", 40) with { Destination = null, Kind = FileActionKind.Recycle }
        };
        var calls = 0;
        var volumes = await ExportSpace.CheckAsync(files, root =>
        {
            calls++;
            return root == @"D:\" ? new(31, 100) : new(50, 100);
        });
        Assert.Equal(2, calls);
        Assert.Equal(32, volumes[0].Required);
        Assert.True(volumes[0].Blocked);
        Assert.Equal(8, volumes[1].Required);
        Assert.False(volumes[1].Blocked);
    }

    [Fact]
    public async Task MissingShareBlocksEvenWhenCopiesAreReady()
    {
        var files = new[] { Copy(@"\\server\photos\a.jpg", 10) with { State = FileActionState.CopyReady } };
        Assert.Empty(await ExportSpace.CheckAsync(files, _ => new(100, 200)));
        var volume = Assert.Single(await ExportSpace.CheckAsync(files, _ => throw new IOException()));
        Assert.True(volume.Blocked);
        Assert.Null(volume.Capacity);
    }
}
