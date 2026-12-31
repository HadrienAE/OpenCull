using System.IO;
using System.Text.Json;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;

namespace OpenCull.Core.Tests;

public sealed class GroupingTests
{
    [Fact]
    public async Task BoundedFeatureBatchKeepsInputOrderAndReportsUnavailableImages()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullFeatureBatch-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var paths = Enumerable.Range(0, 40).Select(index => Path.Combine(folder, $"{index}.jpg")).ToArray();
            foreach (var path in paths) { PhotoBrowserTests.CreateJpeg(path, 48, 24); }
            File.Delete(paths[17]);
            var loader = new JpegDisplayService(8192);
            var reader = new GroupingFeatureReader(loader);
            var result = await reader.ReadManyAsync(paths);
            Assert.Equal(paths, result.Features.Select(feature => feature.Path));
            Assert.Equal(1, result.Warnings);
            Assert.Empty(result.Features[17].Histogram);
            Assert.All(result.Features.Where((_, index) => index != 17), feature => Assert.Equal(24, feature.Histogram.Length));
            Assert.InRange(loader.CachedBytes, 0, 8192);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadManyAsync(paths, cancellationToken: cancelled.Token));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task SchemaTwoUpgradePreservesGroupsAndRatingsAndBacksUpTheOriginal()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullSchema3-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "old.ocproj");
        try
        {
            using (var store = await SqliteSessionStore.CreateAsync(path, new(folder, new(false, []), [Entry("a.jpg")], 1, "a.jpg", false)))
            {
                await store.SaveDecisionAsync("a.jpg", PhotoCategory.BestToEdit, 5);
                await store.SaveGroupsAsync([new("manual", ["a.jpg"], true)]);
            }
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open(); using var command = connection.CreateCommand();
                command.CommandText = "ALTER TABLE inventory DROP COLUMN source_folder; PRAGMA user_version=2;"; command.ExecuteNonQuery();
            }
            using var reopened = await SqliteSessionStore.OpenAsync(path);
            Assert.Equal(5, (await reopened.ReadAsync()).Entries[0].Photo!.Rating);
            Assert.True(Assert.Single(await reopened.ReadGroupsAsync()).Manual);
            var backup = Assert.Single(Directory.GetFiles(folder, "*.backup-v2-*.ocproj"));
            using var backupConnection = new SqliteConnection($"Data Source={backup};Mode=ReadOnly;Pooling=False");
            backupConnection.Open(); using var backupCommand = backupConnection.CreateCommand();
            backupCommand.CommandText = "PRAGMA user_version;"; Assert.Equal(2L, backupCommand.ExecuteScalar());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void VisuallyIdenticalBurstsSurvivePauses()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "grouping-annotated.json")));
        var samples = fixture.RootElement.GetProperty("samples").EnumerateArray().ToArray();
        var features = samples.Select(row => Feature(row.GetProperty("path").GetString()!,
            row.GetProperty("seconds").GetDouble(), row.GetProperty("scene").GetInt32())).ToArray();
        var expected = samples.GroupBy(row => row.GetProperty("expected").GetString())
            .Select(group => string.Join("|", group.Select(row => row.GetProperty("path").GetString()).Order())).Order().ToArray();
        var actual = new PhotoGrouping().Analyze(features).Select(group => string.Join("|", group.Members.Order())).Order().ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CompleteLinkPreventsSimilarityChains()
    {
        var a = Feature("a.jpg", 0);
        var b = Feature("b.jpg", 0.1) with { DifferenceHash = 0xFFFFUL, Spatial = Enumerable.Repeat(0.09, 48).ToArray() };
        var c = Feature("c.jpg", 0.2) with { DifferenceHash = 0xFFFFFFFFUL, Spatial = Enumerable.Repeat(0.18, 48).ToArray() };
        var groups = new PhotoGrouping().Analyze([a, b, c]);
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { "a.jpg", "b.jpg" }, groups[0].Members);
        Assert.Equal("c.jpg", Assert.Single(groups[1].Members));
    }

    [Fact]
    public void ManualMergesAndSplitsSurviveReanalysis()
    {
        var features = new[] { Feature("a.jpg", 0), Feature("b.jpg", 0.1), Feature("c.jpg", 0.2) };
        var initial = new PhotoGrouping().Analyze(features);
        var split = PhotoGrouping.Split(initial, initial[0].Id, ["b.jpg"]);
        Assert.All(split, group => Assert.True(group.Manual));
        var analyzed = new PhotoGrouping().Analyze(features, split);
        Assert.Equal(split.Select(group => group.Id), analyzed.Select(group => group.Id));
        var merged = PhotoGrouping.Merge(analyzed, analyzed.Select(group => group.Id));
        Assert.True(Assert.Single(merged).Manual);
        Assert.Equal(3, merged[0].Members.Count);
    }

    [Fact]
    public void UndatedPhotosCanGroupAndCancellationPropagates()
    {
        var features = new[] { Feature("a.jpg", 0) with { CapturedAt = null }, Feature("b.jpg", 0) with { CapturedAt = null } };
        Assert.Single(new PhotoGrouping().Analyze(features));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => new PhotoGrouping().Analyze(features, cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task PersistsCorrectionsAndRollsBackBatchDecisions()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"OpenCullGroups-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "groups.ocproj");
        var entries = new[] { Entry("a.jpg"), Entry("b.jpg") };
        try
        {
            using (var store = await SqliteSessionStore.CreateAsync(path, new(folder, new(false, []), entries, 2, "a.jpg", false)))
            {
                await store.SaveGroupsAsync([new("manual", ["a.jpg", "b.jpg"], true)]);
                await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveGroupsAsync(
                    [new("one", ["a.jpg"], true), new("two", ["a.jpg"], true)]));
                await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveDecisionsAsync(
                    [("a.jpg", PhotoCategory.Rejected, 4), ("unknown.jpg", PhotoCategory.Rejected, 2)]));
                Assert.Equal(PhotoCategory.Unclassified, (await store.ReadAsync()).Entries[0].Photo!.Category);
                await store.SaveDecisionsAsync([("a.jpg", PhotoCategory.BestToEdit, 5), ("b.jpg", PhotoCategory.Rejected, 2)]);
            }

            using var reopened = await SqliteSessionStore.OpenAsync(path);
            var group = Assert.Single(await reopened.ReadGroupsAsync());
            Assert.Equal("manual", group.Id);
            Assert.True(group.Manual);
            Assert.Equal(2, group.Members.Count);
            Assert.Equal(5, (await reopened.ReadAsync()).Entries[0].Photo!.Rating);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task UpgradesVersionOneAtomicallyAndRetainsAUniqueBackup()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"OpenCullMigration-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "old.ocproj");
        try
        {
            using (var store = await SqliteSessionStore.CreateAsync(path, new(folder, new(false, []), [Entry("a.jpg")], 1, "a.jpg", false)))
            {
                await store.SaveDecisionAsync("a.jpg", PhotoCategory.GoodToEdit, 4);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DROP TABLE project_state; ALTER TABLE inventory DROP COLUMN source_folder; PRAGMA user_version=1;";
                command.ExecuteNonQuery();
            }

            using var reopened = await SqliteSessionStore.OpenAsync(path);
            Assert.Equal(4, (await reopened.ReadAsync()).Entries[0].Photo!.Rating);
            Assert.Empty(await reopened.ReadGroupsAsync());
            Assert.Single(Directory.GetFiles(folder, "*.backup-v1-*.ocproj"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task FeatureReaderReportsMissingRawAndMissingCaptureDate()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"OpenCullFeatures-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "sample.jpg");
            PhotoBrowserTests.CreateJpeg(path, 32, 16);
            var reader = new GroupingFeatureReader(new JpegDisplayService());
            var feature = await reader.ReadAsync(path);
            Assert.Null(feature.CapturedAt);
            Assert.Equal(24, feature.Histogram.Length);
            Assert.Equal(48, feature.Spatial.Length);
            await Assert.ThrowsAsync<FileNotFoundException>(() => reader.ReadAsync(Path.Combine(folder, "never-opened.nef")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static GroupingFeature Feature(string path, double seconds, int scene = 0) => new(path,
        new DateTime(2026, 11, 2).AddSeconds(seconds), scene == 0 ? 0UL : ulong.MaxValue,
        Enumerable.Range(0, 24).Select(index => index % 8 == scene ? 1.0 : 0.0).ToArray(),
        Enumerable.Repeat((double)scene, 48).ToArray());

    private static InventoryEntry Entry(string path) => new(path, "JPEG isolé", path, "", "", new(path));
}
