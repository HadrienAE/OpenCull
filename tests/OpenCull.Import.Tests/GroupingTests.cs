using OpenCull.Core;
using Xunit;

namespace OpenCull.Import.Tests;

public sealed class GroupingTests
{
    private static GroupingFeature Frame(string path, int seconds, int differences = 0, double shift = 0) =>
        new(path, DateTime.UnixEpoch.AddSeconds(seconds), (1UL << differences) - 1, new double[24],
            Enumerable.Repeat(shift, 48).ToArray());

    [Fact]
    public void SliderSeparatesScenePoseAndNearDuplicate()
    {
        var first = Frame("a", 0);
        var scene = Frame("b", 1, 24, 0.14);
        var pose = Frame("b", 1, 16, 0.08);
        var near = Frame("b", 1, 4, 0.02);
        var grouping = new PhotoGrouping();
        Assert.Single(grouping.Analyze([first, scene], level: GroupingLevel.Moderate));
        Assert.Equal(2, grouping.Analyze([first, scene]).Count);
        Assert.Single(grouping.Analyze([first, pose]));
        Assert.Equal(2, grouping.Analyze([first, pose], level: GroupingLevel.VeryHigh).Count);
        Assert.Single(grouping.Analyze([first, near], level: GroupingLevel.VeryHigh));
    }

    [Fact]
    public void NearDuplicatesCanSurroundAnAlternateFraming()
    {
        var frames = new[] { Frame("a", 0), Frame("b", 13, 17), Frame("c", 16, 5) };
        var groups = new PhotoGrouping().Analyze(frames, level: GroupingLevel.VeryHigh);
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { "a", "c" }, groups[0].Members);
        Assert.Equal("b", Assert.Single(groups[1].Members));
    }

    [Fact]
    public void NearDuplicateRunContinuesAfterAnInterruptedPair()
    {
        var frames = new[] { Frame("a", 0), Frame("other", 1, 17) }
            .Concat(Enumerable.Range(0, 5).Select(i => Frame($"copy{i}", 2, 5))).ToArray();
        var groups = new PhotoGrouping().Analyze(frames, level: GroupingLevel.VeryHigh);
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { "a", "copy0", "copy1", "copy2", "copy3", "copy4" }, groups[0].Members);
        Assert.Equal("other", Assert.Single(groups[1].Members));
    }

    [Theory]
    [InlineData(GroupingLevel.Moderate, GroupingLevel.High, 24, 34)]
    [InlineData(GroupingLevel.High, GroupingLevel.VeryHigh, 16, 20)]
    public void CloserNeighborsCannotCrossAnExistingBoundary(
        GroupingLevel parent, GroupingLevel child, int middle, int last)
    {
        var frames = new[] { Frame("a", 0), Frame("b", 1, middle), Frame("c", 2, last) };
        var engine = new PhotoGrouping();
        Assert.Equal(new[] { "a", "b" }, engine.Analyze(frames, level: parent)[0].Members);
        Assert.Single(engine.Analyze(frames[1..], level: child));
        Assert.Equal(3, engine.Analyze(frames, level: child).Count);
    }

    [Fact]
    public void NearDuplicateLookaheadCannotJumpAcrossParentGroups()
    {
        var frames = new[] { Frame("a", 0), Frame("other", 1, 40), Frame("copy", 2) };
        foreach (var level in Enum.GetValues<GroupingLevel>())
        {
            Assert.Equal(3, new PhotoGrouping().Analyze(frames, level: level).Count);
        }
    }

    [Theory]
    [InlineData(10, 0.21, 0.59, 4.8)]
    [InlineData(9, 0.50, 1.71, 25.7)]
    public void SimilarFramesAreNotAlwaysNearDuplicates(int differences, double histogram, double spatial, double contrast)
    {
        var first = Frame("a", 0) with { HorizontalContrast = contrast };
        var second = Frame("b", 1, differences, spatial / 48) with { HorizontalContrast = contrast };
        second.Histogram[0] = histogram;
        var grouping = new PhotoGrouping();
        Assert.Single(grouping.Analyze([first, second], level: GroupingLevel.High));
        Assert.Equal(2, grouping.Analyze([first, second], level: GroupingLevel.VeryHigh).Count);
    }

    [Theory]
    [InlineData(22, 0.53, 1.22, 15.8, true)]
    [InlineData(21, 0.14, 0.30, 16.4, true)]
    [InlineData(22, 0.53, 1.22, 11, false)]
    [InlineData(22, 0.53, 1.8, 15.8, false)]
    [InlineData(30, 0.14, 0.30, 16.4, false)]
    public void NearDuplicatesNeedCorroborationWhenPointSamplesDiffer(
        int differences, double histogram, double spatial, double contrast, bool expected)
    {
        var first = Frame("a", 0) with { HorizontalContrast = 17 };
        var second = Frame("b", 1, differences, spatial / 48) with { HorizontalContrast = contrast };
        second.Histogram[0] = histogram;
        var groups = new PhotoGrouping().Analyze([first, second], level: GroupingLevel.VeryHigh);
        Assert.Equal(expected ? 1 : 2, groups.Count);
        if (expected) { Assert.Single(new PhotoGrouping().Analyze([first, second], level: GroupingLevel.High)); }
    }

    [Fact]
    public void AdjacentColourShiftsRequireMatchingStructureAndContrast()
    {
        var first = Frame("a", 0) with { HorizontalContrast = 4.2, AspectRatio = 1.5 };
        var second = Frame("b", 20, 15, 0.06) with { HorizontalContrast = 4.8, AspectRatio = 1.5 };
        for (var channel = 0; channel < 3; channel++)
        {
            var start = channel * 8;
            first.Histogram[start] = 1;
            second.Histogram[start] = 0.5;
            second.Histogram[start + 1] = 0.5;
        }

        var grouping = new PhotoGrouping();
        Assert.Equal(2, grouping.Analyze([first, second], level: GroupingLevel.VeryHigh).Count);
        foreach (var level in new[] { GroupingLevel.High, GroupingLevel.Moderate })
        {
            Assert.Single(grouping.Analyze([first, second], level: level));
            Assert.Equal(2, grouping.Analyze([first, second with { HorizontalContrast = 14 }], level: level).Count);
            var changed = second with { Spatial = (double[])second.Spatial.Clone() };
            Array.Fill(changed.Spatial, 0.35, 0, 6);
            Assert.Equal(2, grouping.Analyze([first, changed], level: level).Count);
        }
        second.Histogram[1] = 0;
        second.Histogram[6] = 0.5;
        Assert.Equal(2, grouping.Analyze([first, second]).Count);
    }

    [Fact]
    public void SharedHorizonDoesNotOverrideDifferentForegrounds()
    {
        var first = Frame("a", 0) with { HorizontalContrast = 13.83, AspectRatio = 1.5 };
        var second = Frame("b", 115, 15, 1.627 / 48) with { HorizontalContrast = 4.20, AspectRatio = 1.5 };
        second.Histogram[0] = 1.151;
        foreach (var level in Enum.GetValues<GroupingLevel>())
        {
            Assert.Equal(2, new PhotoGrouping().Analyze([first, second], level: level).Count);
        }
    }

    [Fact]
    public void HighAcceptsStableEdgesDespitePointChangesButRejectsReversedEdges()
    {
        var first = Frame("a", 0) with { HorizontalContrast = 16.2 };
        var second = Frame("b", 1, 33) with { HorizontalContrast = 16.2 };
        second.Histogram[0] = 1.24;
        for (var i = 0; i < 48; i++)
        {
            first.Spatial[i] = 0.3 + i / 3 % 4 * 0.04;
            second.Spatial[i] = first.Spatial[i] + 0.05;
        }

        var engine = new PhotoGrouping();
        Assert.Single(engine.Analyze([first, second], level: GroupingLevel.High));
        Assert.Equal(2, engine.Analyze([first, second], level: GroupingLevel.VeryHigh).Count);
        Array.Reverse(second.Spatial);
        Assert.Single(engine.Analyze([first, second], level: GroupingLevel.Moderate));
        Assert.Equal(2, engine.Analyze([first, second], level: GroupingLevel.High).Count);
    }

    [Fact]
    public void SmallPoseChangeNeedsStrongSupportingEvidenceAtHighProximity()
    {
        var first = Frame("a", 0) with { HorizontalContrast = 28.71, AspectRatio = 0.66 };
        var second = Frame("b", 2, 33, 1.239 / 48) with { HorizontalContrast = 28.38, AspectRatio = 0.66 };
        second.Histogram[0] = 0.264;
        var grouping = new PhotoGrouping();
        Assert.Single(grouping.Analyze([first, second], level: GroupingLevel.Moderate));
        Assert.Single(grouping.Analyze([first, second]));
        Assert.Equal(2, grouping.Analyze([first, second], level: GroupingLevel.VeryHigh).Count);
        Assert.Equal(2, grouping.Analyze([first, second with { HorizontalContrast = 14 }]).Count);
        Assert.Equal(2, grouping.Analyze([first, second with { AspectRatio = 1.5 }]).Count);
        second.Histogram[0] = 0.8;
        Assert.Equal(2, grouping.Analyze([first, second]).Count);
    }

    [Fact]
    public void ManualSplitsAndMergesSurviveEveryLevel()
    {
        var photos = new[] { Frame("a", 0), Frame("b", 1), Frame("c", 2) };
        var original = new PhotoGroup("manual", ["a", "b", "c"], true);
        var corrections = PhotoGrouping.Split([original], original.Id, ["b"]);
        foreach (var level in Enum.GetValues<GroupingLevel>())
        {
            var groups = new PhotoGrouping().Analyze(photos, corrections, level: level);
            Assert.Equal(2, groups.Count);
            Assert.All(groups, group => Assert.True(group.Manual));
            Assert.Contains(groups, group => group.Members.SequenceEqual(["a", "c"]));
        }
    }

    [Fact]
    public void CaptureTimeOnlyOrdersComparisons()
    {
        var shots = new[] { Frame("a", 0), Frame("b", 14400, 2, 0.01) };
        foreach (var level in Enum.GetValues<GroupingLevel>())
        {
            var group = Assert.Single(new PhotoGrouping().Analyze(shots.Reverse().ToArray(), level: level));
            Assert.Equal(new[] { "a", "b" }, group.Members);
        }
    }

    [Fact]
    public void ModerateAllowsReframingWithCompatibleColoursAndStructure()
    {
        var first = Frame("a", 0) with { AspectRatio = 0.66 };
        var others = new[]
        {
            Frame("b", 53, 25, 0.132) with { AspectRatio = 0.66 },
            Frame("b", 15, 27, 0.041) with { AspectRatio = 0.66 },
            Frame("b", 1) with { AspectRatio = 1.5 },
            Frame("b", 1) with { AspectRatio = 0.8 },
            Frame("b", 1, 1, 0.12) with { AspectRatio = 0.66 }
        };
        foreach (var other in others)
        {
            var grouping = new PhotoGrouping();
            Assert.Single(grouping.Analyze([first, other], level: GroupingLevel.Moderate));
            Assert.Equal(2, grouping.Analyze([first, other]).Count);
            Assert.Equal(2, grouping.Analyze([first, other], level: GroupingLevel.VeryHigh).Count);
        }
    }

    [Fact]
    public void ModerateAcceptsAnExposureShiftedReverseViewOnlyWithBurstSupport()
    {
        var first = Frame("a", 0) with { HorizontalContrast = 15, DifferenceHash = 0x1111111111111111UL };
        var second = first with { Path = "b", CapturedAt = DateTime.UnixEpoch.AddSeconds(1) };
        var reverse = Frame("c", 2) with { HorizontalContrast = 14, DifferenceHash = 0x7777777777777777UL };
        for (var i = 0; i < 48; i++)
        {
            var column = i / 3 % 4;
            first.Spatial[i] = 0.2 + 0.2 * column;
            reverse.Spatial[i] = 0.4 - 0.1 * column;
        }
        first.Histogram[0] = reverse.Histogram[3] = 1;
        var grouping = new PhotoGrouping();
        Assert.Single(grouping.Analyze([first, second, reverse], level: GroupingLevel.Moderate));
        Assert.Equal(2, grouping.Analyze([first, reverse], level: GroupingLevel.Moderate).Count);
        Assert.Equal(2, grouping.Analyze([first, second, reverse], level: GroupingLevel.High).Count);
        Array.Fill(reverse.Spatial, 0.25);
        Assert.Equal(2, grouping.Analyze([first, second, reverse], level: GroupingLevel.Moderate).Count);
    }

    [Fact]
    public void ModerateAllowsReframingButRejectsConflictingGradientsDespiteSimilarColours()
    {
        var first = Frame("a", 0) with { AspectRatio = 0.67, HorizontalContrast = 15 };
        var second = Frame("b", 1, 33, 4.21 / 48) with { AspectRatio = 1.5, HorizontalContrast = 16 };
        second.Histogram[0] = 1.45;
        var grouping = new PhotoGrouping();
        Assert.Single(grouping.Analyze([first, second], level: GroupingLevel.Moderate));

        var other = Frame("c", 2, 38, 2.38 / 48) with { AspectRatio = 1.5, HorizontalContrast = 13 };
        other.Histogram[0] = 0.83;
        Assert.Equal(2, grouping.Analyze([first, other], level: GroupingLevel.Moderate).Count);
    }

    [Fact]
    public void ModerateRejectsUnrelatedScenesDespiteSimilarColoursOrPointSamples()
    {
        var first = Frame("a", 0) with { AspectRatio = 1.5, HorizontalContrast = 5 };
        var second = Frame("b", 1, 15) with { AspectRatio = 1.5, HorizontalContrast = 5 };
        bool Together(GroupingFeature other) =>
            new PhotoGrouping().Analyze([first, other], level: GroupingLevel.Moderate).Count == 1;

        Assert.False(Together(second with { AspectRatio = 4.6 }));
        Assert.False(Together(second with { Spatial = Enumerable.Repeat(0.2, 48).ToArray() }));
        Assert.False(Together(second with { DifferenceHash = uint.MaxValue, Spatial = Enumerable.Repeat(0.1, 48).ToArray() }));
        // A uniform brightness shift preserves edges. Alternating columns of the same mean do not.
        Array.Fill(second.Spatial, 0.04);
        Assert.True(Together(second));
        for (var i = 0; i < second.Spatial.Length; i++)
        {
            second.Spatial[i] = i / 3 % 2 == 0 ? 0.02 : 0.06;
        }
        Assert.False(Together(second));
    }
}
