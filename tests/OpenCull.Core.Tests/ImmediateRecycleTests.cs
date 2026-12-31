using System.IO;
using OpenCull.Core;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;

namespace OpenCull.Core.Tests;

public sealed class ImmediateRecycleTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OpenCullRecycle-" + Guid.NewGuid());
    private readonly List<InventoryEntry> _entries = [];
    private string Source => Path.Combine(_folder, "source");
    private string Trash => Path.Combine(_folder, "test-trash");
    private string Project => Path.Combine(_folder, "recycle.ocproj");
    private SessionDocument Document => new(Source, new(true, [".nef"]), _entries, Directory.GetFiles(Source).Length,
        _entries.FirstOrDefault(entry => entry.Photo is not null)?.Photo?.JpegPath, false);
    public ImmediateRecycleTests() { Directory.CreateDirectory(Source); Directory.CreateDirectory(Trash); }

    [Fact]
    public async Task BulkPlanningAcrossFoldersRetainsAllConfirmedCompanionsAndRejectsNewOnes()
    {
        Directory.CreateDirectory(Path.Combine(Source, "nested"));
        for (var index = 0; index < 50; index++)
        {
            var name = index % 2 == 0 ? Path.Combine("nested", $"pair-{index}") : $"pair-{index}";
            Add(name, true, true);
            File.WriteAllText(Path.Combine(Source, name + ".xmp"), "synthetic sidecar");
        }
        // Ambiguity outside the requested stems must not block this selection.
        File.WriteAllText(Path.Combine(Source, "unselected.jpg"), "unselected");
        File.WriteAllText(Path.Combine(Source, "unselected.jpeg"), "unselected");
        var document = Document;
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var service = new ImmediateRecycleService(store, new TestTrash(Trash));
        var plan = await service.PlanAsync(document, _entries);
        Assert.Equal(150, plan.Files.Count);
        Assert.Equal(150, plan.Files.Select(file => file.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        File.WriteAllText(Path.Combine(Source, "nested", "pair-0.jpg.xmp"), "new unconfirmed sidecar");
        await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(plan, document, true));
        Assert.Empty(Directory.GetFiles(Trash));
        Assert.Equal(153, Directory.GetFiles(Source, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task PlansPairsOrphansAndXmpThenCommitsOnlyAfterConfirmation()
    {
        Add("pair", true, true); Add("jpeg-only", true, false); Add("raw-only", false, true);
        foreach (var name in new[] { "pair.xmp", "pair.jpg.xmp", "raw-only.nef.xmp" }) { File.WriteAllText(Path.Combine(Source, name), "existing adjustments"); }
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        await store.SaveGroupsAsync([new("manual", _entries.Where(entry => entry.Photo is not null).Select(entry => entry.Photo!.JpegPath).ToArray(), true)]);
        var removal = new TestTrash(Trash); var service = new ImmediateRecycleService(store, removal);
        var document = await store.ReadAsync(); var plan = await service.PlanAsync(document, _entries);
        Assert.Equal(2, plan.Files.Count(file => RecyclePaths.IsJpeg(file.Source)));
        Assert.Equal(2, plan.Files.Count(file => file.Source.EndsWith(".nef", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(3, plan.Files.Count(file => file.Source.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan, document, false));
        Assert.Null(await store.ReadMutationAsync()); Assert.Equal(0, removal.Calls);
        await service.ExecuteAsync(plan, document, true);
        Assert.Empty((await store.ReadAsync()).Entries); Assert.Empty(await store.ReadGroupsAsync());
        Assert.Null((await store.ReadAsync()).SelectedJpegPath); Assert.True((await store.ReadMutationAsync())!.Finalized);
        Assert.Equal(7, Directory.GetFiles(Trash).Length); Assert.Empty(Directory.GetFiles(Source));
    }

    [Fact]
    public async Task ResumesWhenRemovalSucceededBeforeItsCompletionWasSaved()
    {
        Add("pair", true, true);
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var service = new ImmediateRecycleService(store, new TestTrash(Trash, failAfterMove: true));
        var document = await store.ReadAsync(); var plan = await service.PlanAsync(document, _entries);
        await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(plan, document, true));
        var pending = (await store.ReadMutationAsync())!;
        Assert.Equal(MutationState.Started, pending.Files[0].State);
        Assert.Single((await store.ReadAsync()).Entries);
        await Assert.ThrowsAsync<IOException>(() => store.SaveDecisionAsync(_entries[0].Photo!.JpegPath, PhotoCategory.Rejected, 0));
        await new ImmediateRecycleService(store, new TestTrash(Trash)).ExecuteAsync(pending, await store.ReadAsync(), true, resume: true);
        Assert.Empty((await store.ReadAsync()).Entries); Assert.Equal(2, Directory.GetFiles(Trash).Length);
    }

    [Fact]
    public async Task RefusalNeverDeletesAndCanBeExplicitlyResumed()
    {
        Add("single", true, false);
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var service = new ImmediateRecycleService(store, new TestTrash(Trash, refuse: true));
        var document = await store.ReadAsync(); var plan = await service.PlanAsync(document, _entries);
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ExecuteAsync(plan, document, true));
        Assert.True(File.Exists(plan.Files[0].Source)); Assert.Empty(Directory.GetFiles(Trash));
        var pending = (await store.ReadMutationAsync())!;
        await Assert.ThrowsAsync<IOException>(() => store.AbandonMutationAsync(pending.Id));
        await new ImmediateRecycleService(store, new TestTrash(Trash)).ExecuteAsync(pending, document, true, resume: true);
        Assert.Empty((await store.ReadAsync()).Entries);
    }

    [Fact]
    public async Task NewCompanionsAndChangedSourcesStopWithoutUnconfirmedRemoval()
    {
        Add("single", true, false);
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var removal = new TestTrash(Trash); var service = new ImmediateRecycleService(store, removal);
        var document = await store.ReadAsync(); var plan = await service.PlanAsync(document, _entries);
        File.WriteAllText(Path.Combine(Source, "single.xmp"), "appeared later");
        await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(plan, document, true));
        Assert.Equal(0, removal.Calls); await store.AbandonMutationAsync(plan.Id);
        plan = await service.PlanAsync(document, _entries);
        File.WriteAllText(Path.Combine(Source, "single.jpg"), "modified after preview");
        await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(plan, document, true));
        Assert.Equal(0, removal.Calls); Assert.Empty(Directory.GetFiles(Trash));
    }

    [Fact]
    public async Task NewlyCompletedRawOrphanIsCountedAsAPairAndAmbiguityIsBlocked()
    {
        Add("raw", false, true);
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        File.WriteAllText(Path.Combine(Source, "raw.jpg"), "new JPEG companion");
        var service = new ImmediateRecycleService(store, new TestTrash(Trash));
        var plan = await service.PlanAsync(await store.ReadAsync(), _entries);
        Assert.Equal(2, plan.Files.Count);
        File.WriteAllText(Path.Combine(Source, "raw.jpeg"), "ambiguous JPEG");
        await Assert.ThrowsAsync<IOException>(() => service.PlanAsync(Document, _entries));
        Assert.Null(await store.ReadMutationAsync());
    }

    [Fact]
    public async Task FailedCatalogTransactionCanBeRetriedWithoutRemovingFilesTwice()
    {
        Add("pair", true, true);
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var removal = new TestTrash(Trash); var service = new ImmediateRecycleService(store, removal);
        var document = await store.ReadAsync(); var plan = await service.PlanAsync(document, _entries);
        Sql("CREATE TRIGGER fail_catalog BEFORE DELETE ON inventory BEGIN SELECT RAISE(ABORT,'injected catalog failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => service.ExecuteAsync(plan, document, true));
        Assert.Single((await store.ReadAsync()).Entries); Assert.Equal(2, removal.Calls);
        Sql("DROP TRIGGER fail_catalog;");
        await service.ExecuteAsync((await store.ReadMutationAsync())!, await store.ReadAsync(), true, resume: true);
        Assert.Equal(2, removal.Calls); Assert.Empty((await store.ReadAsync()).Entries);
    }

    private void Add(string name, bool jpeg, bool raw)
    {
        var jpg = Path.Combine(Source, name + ".jpg"); var nef = Path.Combine(Source, name + ".nef");
        if (jpeg) { File.WriteAllText(jpg, "synthetic JPEG"); }
        if (raw) { File.WriteAllText(nef, "opaque RAW"); }
        _entries.Add(new(Path.Combine(Source, name), jpeg && raw ? "Paire complète" : jpeg ? "JPEG isolé" : "RAW isolé",
            jpeg ? jpg : "", raw ? nef : "", "", jpeg ? new(jpg, raw ? nef : null) : null));
    }
    private sealed class TestTrash(string folder, bool failAfterMove = false, bool refuse = false) : IPhotoRemoval
    {
        public int Calls { get; private set; }
        public Task<string> RemoveAsync(PlannedFile file, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (refuse) { throw new OperationCanceledException("Injected refusal"); }
            Calls++; File.Move(file.Source, Path.Combine(folder, Path.GetFileName(file.Source)), false);
            if (failAfterMove) { throw new IOException("Injected interruption after removal"); }
            return Task.FromResult("Isolated test trash");
        }
    }
    private void Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Project};Pooling=False"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }
    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
