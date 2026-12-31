using System.IO;
using OpenCull.Core;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;

namespace OpenCull.Core.Tests;

public sealed class PhotoRenameTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OpenCullRename-" + Guid.NewGuid());
    private string Jpeg => Path.Combine(_folder, "photo.JPG");
    private string Raw => Path.Combine(_folder, "photo.NEF");
    private string Project => Path.Combine(_folder, "rename.ocproj");
    private SessionDocument Document => new(_folder, new(false, [".nef", ".cr3"]),
        [new("photo", "Paire complète", Jpeg, Raw, "unchanged details", new(Jpeg, Raw) { Category = PhotoCategory.GoodToEdit, Rating = 4 })], 2, Jpeg, false);

    public PhotoRenameTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Jpeg, "synthetic JPEG bytes");
        File.WriteAllText(Raw, "opaque RAW bytes");
    }

    [Fact]
    public async Task RenamesEveryRecognizedCompanionAndCommitsCatalogAtomically()
    {
        foreach (var suffix in new[] { ".xmp", ".JPG.xmp", ".NEF.xmp" })
        { File.WriteAllText(Path.Combine(_folder, "photo" + suffix), "existing Lightroom adjustments " + suffix); }
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        await store.SaveGroupsAsync([new("manual", [Jpeg], true)]);
        var document = await store.ReadAsync();
        var plan = await new PhotoRenamePlanner().PlanAsync(document, Jpeg, "Renamed photo");
        var bytes = plan.Files.ToDictionary(file => file.Source, file => File.ReadAllBytes(file.Source));
        Assert.Equal(5, plan.Files.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PhotoRenamer(store).ExecuteAsync(plan, document, false));
        Assert.Null(await store.ReadRenameAsync());
        await new PhotoRenamer(store).ExecuteAsync(plan, document, true);
        foreach (var file in plan.Files)
        {
            Assert.False(File.Exists(file.Source));
            Assert.Equal(bytes[file.Source], File.ReadAllBytes(file.Destination));
        }
        var result = await store.ReadAsync();
        var photo = Assert.Single(result.Entries).Photo!;
        Assert.Equal(Path.Combine(_folder, "Renamed photo.JPG"), photo.JpegPath);
        Assert.EndsWith("Renamed photo.NEF", photo.RawPath);
        Assert.Equal(PhotoCategory.GoodToEdit, photo.Category);
        Assert.Equal(4, photo.Rating);
        Assert.Equal(photo.JpegPath, result.SelectedJpegPath);
        Assert.Equal(photo.JpegPath, Assert.Single((await store.ReadGroupsAsync()).Single().Members));
        Assert.True((await store.ReadRenameAsync())!.Finalized);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("bad:name")]
    [InlineData("CON")]
    [InlineData("LPT1.txt")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("")]
    public void RejectsUnsafeOrReservedNames(string name) => Assert.Throws<ArgumentException>(() => PhotoRenamePlanner.ValidateStem(name));

    [Fact]
    public async Task RejectsCollisionsAmbiguityOrphansAndCaseOnlyRenamesWithoutWrites()
    {
        var planner = new PhotoRenamePlanner();
        await Assert.ThrowsAsync<IOException>(() => planner.PlanAsync(Document, Jpeg, "PHOTO"));
        File.WriteAllText(Path.Combine(_folder, "new.cr3"), "other pair");
        await Assert.ThrowsAsync<IOException>(() => planner.PlanAsync(Document, Jpeg, "new"));
        File.WriteAllText(Path.Combine(_folder, "photo.cr3"), "ambiguous RAW");
        await Assert.ThrowsAsync<IOException>(() => planner.PlanAsync(Document, Jpeg, "unique"));
        File.Delete(Path.Combine(_folder, "photo.cr3"));
        File.Delete(Raw);
        await Assert.ThrowsAsync<IOException>(() => planner.PlanAsync(Document, Jpeg, "unique"));
        Assert.True(File.Exists(Jpeg));
        Assert.False(File.Exists(Path.Combine(_folder, "unique.JPG")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ResumesAfterDurableIntentOrMoveOrCompletedStep(int failure)
    {
        var document = Document;
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new PhotoRenamePlanner().PlanAsync(document, Jpeg, "new");
        await Assert.ThrowsAsync<IOException>(() => new PhotoRenamer(new InterruptedJournal(store, failure)).ExecuteAsync(plan, document, true));
        var pending = (await store.ReadRenameAsync())!;
        Assert.False(pending.Finalized);
        await Assert.ThrowsAsync<IOException>(() => store.SaveDecisionAsync(Jpeg, PhotoCategory.Rejected, 0));
        await new PhotoRenamer(store).ExecuteAsync(pending, await store.ReadAsync(), true, resume: true);
        Assert.True((await store.ReadRenameAsync())!.Finalized);
        Assert.All(plan.Files, file => Assert.True(File.Exists(file.Destination)));
        Assert.EndsWith("new.JPG", (await store.ReadAsync()).SelectedJpegPath);
    }

    [Fact]
    public async Task CatalogCommitFailureLeavesAnExplicitRecoverableJournal()
    {
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var plan = await new PhotoRenamePlanner().PlanAsync(Document, Jpeg, "new");
        ExecuteSql("CREATE TRIGGER fail_rename BEFORE UPDATE ON inventory BEGIN SELECT RAISE(ABORT,'test commit failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => new PhotoRenamer(store).ExecuteAsync(plan, Document, true));
        var pending = (await store.ReadRenameAsync())!;
        Assert.All(pending.Files, file => Assert.Equal(RenameState.Completed, file.State));
        Assert.Equal(Jpeg, (await store.ReadAsync()).SelectedJpegPath);
        ExecuteSql("DROP TRIGGER fail_rename;");
        await new PhotoRenamer(store).ExecuteAsync(pending, await store.ReadAsync(), true, resume: true);
        Assert.True((await store.ReadRenameAsync())!.Finalized);
    }

    [Fact]
    public async Task RefusesNewSidecarsChangedBytesAndTamperedDestinations()
    {
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var plan = await new PhotoRenamePlanner().PlanAsync(Document, Jpeg, "new");
        var tampered = plan with { Files = plan.Files.Select(file => file with { Destination = file.Destination + ".other" }).ToArray() };
        await Assert.ThrowsAsync<IOException>(() => new PhotoRenamer(store).ExecuteAsync(tampered, Document, true));
        Assert.Null(await store.ReadRenameAsync());
        File.WriteAllText(Path.Combine(_folder, "photo.xmp"), "appeared after preview");
        await Assert.ThrowsAsync<IOException>(() => new PhotoRenamer(store).ExecuteAsync(plan, Document, true));
        Assert.All(plan.Files, file => Assert.True(File.Exists(file.Source)));
        await store.AbandonRenameAsync(plan.Id);
        await Assert.ThrowsAsync<IOException>(() => store.BeginRenameAsync(plan));
        var next = await new PhotoRenamePlanner().PlanAsync(await store.ReadAsync(), Jpeg, "other");
        var ticks = File.GetLastWriteTimeUtc(Jpeg);
        File.WriteAllText(Jpeg, "changed data");
        File.SetLastWriteTimeUtc(Jpeg, ticks);
        await Assert.ThrowsAsync<IOException>(() => new PhotoRenamer(store).ExecuteAsync(next, Document, true));
        Assert.True(File.Exists(Jpeg));
    }

    private sealed class InterruptedJournal(SqliteSessionStore store, int failure) : IPhotoRenameJournal
    {
        private bool _failed;
        public Task BeginRenameAsync(RenamePlan plan) => store.BeginRenameAsync(plan);
        public Task CommitRenameAsync(RenamePlan plan) => store.CommitRenameAsync(plan);
        public async Task SaveRenameAsync(RenamePlan plan)
        {
            await store.SaveRenameAsync(plan);
            if (_failed) { return; }
            var file = plan.Files[0];
            if (failure < 2 && file.State == RenameState.Moving || failure == 2 && file.State == RenameState.Completed)
            {
                _failed = true;
                if (failure == 1) { File.Move(file.Source, file.Destination); }
                throw new IOException("Injected rename interruption");
            }
        }
    }

    private void ExecuteSql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Project};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
