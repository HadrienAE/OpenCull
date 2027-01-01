using System.IO;
using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.Core.Tests;

public sealed class ValidationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"OpenCullValidation-{Guid.NewGuid()}");
    private readonly List<InventoryEntry> _entries = [];
    private string Source => Path.Combine(_folder, "source");
    private ValidationDestinations Destinations => new(Path.Combine(_folder, "A"), Path.Combine(_folder, "B"), Path.Combine(_folder, "C"), true);
    private SessionDocument Document => new(Source, new(true, [".nef"]), _entries, _entries.Count * 2,
        _entries.FirstOrDefault()?.Photo?.JpegPath, false);

    public ValidationTests() => Directory.CreateDirectory(Source);

    [Fact]
    public async Task PreviewIsReadOnlyAndBlocksCollisions()
    {
        var photo = Add("sub/photo", PhotoCategory.GoodToEdit);
        var original = File.ReadAllBytes(photo.JpegPath);
        var plan = await Plan();
        Assert.Equal(2, plan.Files.Count);
        Assert.False(Directory.Exists(Destinations.B));
        Assert.Equal(original, File.ReadAllBytes(photo.JpegPath));
        Directory.CreateDirectory(Path.Combine(Destinations.B, "sub"));
        File.WriteAllText(Path.Combine(Destinations.B, "sub", "photo.jpg"), "existing content");
        var collision = await Plan();
        Assert.Contains(collision.Issues, issue => issue.Blocking);
        Assert.Equal("existing content", File.ReadAllText(Path.Combine(Destinations.B, "sub", "photo.jpg")));
    }

    [Fact]
    public async Task LeavesOrphansSidecarsAndUnclassifiedPhotosUntouched()
    {
        var orphan = Add("orphan", PhotoCategory.Rejected, raw: false);
        var sidecar = Add("sidecar", PhotoCategory.Rejected);
        File.WriteAllText(Path.ChangeExtension(sidecar.JpegPath, ".xmp"), "existing Lightroom adjustments");
        var unclassified = Add("unclassified", PhotoCategory.Unclassified);
        var eligible = Add("eligible", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await Plan();
        Assert.Equal(2, plan.Files.Count);
        Assert.Equal(2, plan.Issues.Count);
        Assert.All(plan.Issues, issue => Assert.False(issue.Blocking));
        await new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(plan, Document, true);
        Assert.True(File.Exists(orphan.JpegPath));
        Assert.True(File.Exists(sidecar.RawPath));
        Assert.True(File.Exists(unclassified.JpegPath));
        Assert.False(File.Exists(eligible.JpegPath));
    }

    [Fact]
    public async Task MovesAllCopiesBeforeRemovingSourcesAndUpdatesCatalogAndGroups()
    {
        var photo = Add("sub/photo", PhotoCategory.BestToEdit);
        var original = File.ReadAllBytes(photo.JpegPath);
        using var store = await Store();
        await store.SaveGroupsAsync([new("manual", [photo.JpegPath], true)]);
        var plan = await CopyBasedPlan();
        var observing = new FaultJournal(store)
        {
            BeforeFile = step =>
            {
                if (step.State == FileActionState.Removing)
                {
                    Assert.All(plan.Files, file => Assert.True(File.Exists(file.Destination)));
                }
            },
        };
        var result = await new ValidationExecutor(observing, new TestTrash(_folder)).ExecuteAsync(plan, Document, true);
        Assert.True(result.Finalized);
        Assert.All(result.Files, file => Assert.Equal(FileActionState.Completed, file.State));
        var target = Path.Combine(Destinations.C, "sub", "photo.jpg");
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.False(File.Exists(photo.JpegPath));
        Assert.False(File.Exists(photo.RawPath));
        var restored = await store.ReadAsync();
        Assert.Equal(target, restored.Entries[0].Photo!.JpegPath);
        Assert.Equal(3, restored.Entries[0].Photo!.Rating);
        Assert.Equal(target, Assert.Single((await store.ReadGroupsAsync())[0].Members));
        Assert.Contains(target, restored.ValidatedPhotos);
        Assert.Empty((await new ValidationPlanner().PlanAsync(restored, Destinations)).Files);
    }

    [Fact]
    public async Task JpegOnlyAndRejectedUseInjectedRecycleWithoutTouchingRealRecycleBin()
    {
        var jpegOnly = Add("jpeg", PhotoCategory.JpegOnly);
        var rejected = Add("rejected", PhotoCategory.Rejected);
        using var store = await Store();
        var trash = new TestTrash(_folder);
        await new ValidationExecutor(store, trash).ExecuteAsync(await Plan(), Document, true);
        Assert.Equal(3, trash.Removed.Count);
        Assert.True(File.Exists(Path.Combine(Destinations.A, "jpeg.jpg")));
        Assert.False(File.Exists(jpegOnly.RawPath));
        Assert.False(File.Exists(rejected.JpegPath));
        var restored = await store.ReadAsync();
        Assert.Null(restored.Entries[0].Photo!.RawPath);
        Assert.Null(restored.Entries[1].Photo);
    }

    [Fact]
    public async Task RefusesMissingConfirmationChangedClassificationAndTamperedDestination()
    {
        var photo = Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await Plan();
        var executor = new ValidationExecutor(store, new TestTrash(_folder));
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(plan, Document, false));
        Assert.Null(await store.ReadValidationAsync());
        photo.Category = PhotoCategory.Rejected;
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(plan, Document, true));
        photo.Category = PhotoCategory.GoodToEdit;
        var tampered = plan with { Files = plan.Files.Select(file => file with { Destination = Path.Combine(_folder, "unexpected.jpg") }).ToArray() };
        await Assert.ThrowsAsync<InvalidDataException>(() => executor.ExecuteAsync(tampered, Document, true));
        Assert.True(File.Exists(photo.JpegPath));
    }

    [Fact]
    public async Task ChangedSourceNeverGetsRemoved()
    {
        var photo = Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await Plan();
        File.AppendAllText(photo.JpegPath, "external edit");
        await Assert.ThrowsAsync<IOException>(() =>
            new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(plan, Document, true));
        Assert.True(File.Exists(photo.JpegPath));
        Assert.True(File.Exists(photo.RawPath));
        Assert.False(Directory.Exists(Destinations.B));
    }

    [Fact]
    public async Task CorruptedDestinationStopsBeforeAnySourceRemoval()
    {
        var photo = Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await CopyBasedPlan();
        var journal = new FaultJournal(store)
        {
            BeforeFile = step =>
            {
                if (step.State == FileActionState.Verified && step.Source == photo.RawPath)
                {
                    File.WriteAllText(plan.Files[0].Destination!, "external corruption");
                }
            },
        };
        await Assert.ThrowsAsync<IOException>(() => new ValidationExecutor(journal, new TestTrash(_folder)).ExecuteAsync(plan, Document, true));
        Assert.True(File.Exists(photo.JpegPath));
        Assert.True(File.Exists(photo.RawPath));
    }

    [Theory]
    [InlineData(FileActionState.CopyReady)]
    [InlineData(FileActionState.Verified)]
    [InlineData(FileActionState.Completed)]
    public async Task ResumesAcrossCopyPublicationAndSourceRemovalBoundaries(FileActionState failureAt)
    {
        var photo = Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await CopyBasedPlan();
        var failed = false;
        var fault = new FaultJournal(store)
        {
            BeforeFile = step =>
            {
                if (!failed && step.State == failureAt)
                {
                    failed = true;
                    throw new IOException("Injected interruption before journal write");
                }
            },
        };
        await Assert.ThrowsAsync<IOException>(() => new ValidationExecutor(fault, new TestTrash(_folder)).ExecuteAsync(plan, Document, true));
        var pending = (await store.ReadValidationAsync())!;
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveDecisionAsync(photo.JpegPath, PhotoCategory.Rejected, 0));
        var resumed = await new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(pending, Document, true);
        Assert.True(resumed.Finalized);
        Assert.True(File.Exists(Path.Combine(Destinations.B, "photo.jpg")));
        Assert.True(File.Exists(Path.Combine(Destinations.B, "photo.nef")));
        Assert.False(File.Exists(photo.JpegPath));
    }

    [Fact]
    public async Task RecoversCatalogCommitBeforeFinalJournalCommit()
    {
        Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var journal = new FaultJournal(store) { FailAfterCatalogCommit = true };
        var plan = await Plan();
        await Assert.ThrowsAsync<IOException>(() =>
            new ValidationExecutor(journal, new TestTrash(_folder)).ExecuteAsync(plan, Document, true));
        var recovered = (await store.ReadValidationAsync())!;
        Assert.True(recovered.Finalized);
        Assert.Equal(Path.Combine(Destinations.B, "photo.jpg"), (await store.ReadAsync()).Entries[0].Photo!.JpegPath);
    }

    [Fact]
    public async Task RecycleFailurePausesAndCanResumeWithoutLosingTheSource()
    {
        var photo = Add("photo", PhotoCategory.Rejected);
        using var store = await Store();
        var plan = await Plan();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new ValidationExecutor(store, new TestTrash(_folder) { Refuse = true }).ExecuteAsync(plan, Document, true));
        Assert.True(File.Exists(photo.JpegPath));
        Assert.True(File.Exists(photo.RawPath));
        var pending = (await store.ReadValidationAsync())!;
        await new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(pending, Document, true);
        Assert.Null((await store.ReadAsync()).Entries[0].Photo);
    }

    [Fact]
    public async Task NewlyAddedSidecarBlocksExecutionBeforeAnyFileWrites()
    {
        var photo = Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await Plan();
        File.WriteAllText(Path.ChangeExtension(photo.RawPath!, ".xmp"), "new external adjustments");
        await Assert.ThrowsAsync<IOException>(() =>
            new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(plan, Document, true));
        Assert.False(Directory.Exists(Destinations.B));
        Assert.Null(await store.ReadValidationAsync());
        Assert.True(File.Exists(photo.JpegPath));
    }

    [Fact]
    public async Task CancellationAfterRemovalIntentKeepsSourceAndRemainsResumable()
    {
        var photo = Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await CopyBasedPlan();
        using var cancellation = new CancellationTokenSource();
        var journal = new FaultJournal(store)
        {
            BeforeFile = step => { if (step.State == FileActionState.Removing) { cancellation.Cancel(); } },
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ValidationExecutor(journal, new TestTrash(_folder)).ExecuteAsync(plan, Document, true, cancellationToken: cancellation.Token));
        Assert.True(File.Exists(photo.JpegPath));
        var pending = (await store.ReadValidationAsync())!;
        Assert.Contains(pending.Files, file => file.State == FileActionState.Removing);
        Assert.True((await new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(pending, Document, true)).Finalized);
    }

    [Fact]
    public async Task ExplicitlyAbandonedUnstartedPlanCannotBeReactivated()
    {
        var photo = Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await Plan();
        File.AppendAllText(photo.JpegPath, "changed");
        await Assert.ThrowsAsync<IOException>(() =>
            new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(plan, Document, true));
        var pending = (await store.ReadValidationAsync())!;
        Assert.All(pending.Files, file => Assert.Equal(FileActionState.Pending, file.State));
        await store.SaveBatchAsync(pending with { Finalized = true, Error = "Explicit test abandonment" });
        await store.SaveDecisionAsync(photo.JpegPath, PhotoCategory.Unclassified, 3);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveBatchAsync(pending));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveFileAsync(pending.Id, pending.Files[0]));
        Assert.True(File.Exists(photo.JpegPath));
    }

    [Fact]
    public async Task SupportsRelativeAndAbsoluteDestinationsAndDetectsFlatteningCollisions()
    {
        Add("one/photo", PhotoCategory.GoodToEdit);
        Add("two/photo", PhotoCategory.GoodToEdit);
        var relative = await new ValidationPlanner().PlanAsync(Document, new("", "output", "", true));
        Assert.All(relative.Files, file => Assert.StartsWith(Path.Combine(Source, "output"), file.Destination));
        var flat = await new ValidationPlanner().PlanAsync(Document, Destinations with { PreserveSubfolders = false });
        Assert.Contains(flat.Issues, issue => issue.Blocking);
        var outside = await new ValidationPlanner().PlanAsync(Document, new("", "../escape", "", true));
        Assert.Contains(outside.Issues, issue => issue.Blocking);
        Assert.False(Directory.Exists(Path.Combine(Source, "output")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResumesDirectMoveOnEitherSideOfRename(bool beforeRename)
    {
        Add("photo", PhotoCategory.GoodToEdit);
        using var store = await Store();
        var plan = await Plan();
        Assert.All(plan.Files, file => Assert.True(file.DirectMove));
        Assert.Empty(await ExportSpace.CheckAsync(plan.Files, _ => new(0, 100)));
        using var cancellation = new CancellationTokenSource();
        var journal = new FaultJournal(store)
        {
            BeforeFile = file =>
            {
                if (beforeRename && file.State == FileActionState.Moving) { cancellation.Cancel(); }
                if (!beforeRename && file.State == FileActionState.Completed) { throw new IOException("Interrupted after rename"); }
            }
        };
        var execution = new ValidationExecutor(journal, new TestTrash(_folder))
            .ExecuteAsync(plan, Document, true, cancellationToken: cancellation.Token);
        if (beforeRename) { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution); }
        else { await Assert.ThrowsAsync<IOException>(() => execution); }
        var pending = (await store.ReadValidationAsync())!;
        var moving = Assert.Single(pending.Files, file => file.State == FileActionState.Moving);
        Assert.Equal(beforeRename, File.Exists(moving.Source));
        Assert.Equal(!beforeRename, File.Exists(moving.Destination));
        var result = await new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(pending, Document, true);
        Assert.True(result.Finalized);
        foreach (var file in result.Files)
        {
            Assert.False(File.Exists(file.Source));
            Assert.Equal(file.Sha256, await ValidationPaths.HashAsync(file.Destination!, default));
        }
    }

    [Fact]
    public async Task DirectMoveNeverOverwritesALateCollisionOrRecyclesItsCompanion()
    {
        var photo = Add("photo", PhotoCategory.JpegOnly);
        using var store = await Store();
        var plan = await Plan();
        var target = Assert.Single(plan.Files, file => file.DirectMove).Destination!;
        var journal = new FaultJournal(store)
        {
            BeforeFile = file =>
            {
                if (file.State == FileActionState.Moving) { File.WriteAllText(target, "other"); }
            }
        };
        var trash = new TestTrash(_folder);
        await Assert.ThrowsAsync<IOException>(() => new ValidationExecutor(journal, trash).ExecuteAsync(plan, Document, true));
        Assert.Equal("other", File.ReadAllText(target));
        Assert.True(File.Exists(photo.JpegPath));
        Assert.True(File.Exists(photo.RawPath));
        Assert.Empty(trash.Removed);
    }

    private LogicalPhoto Add(string name, PhotoCategory category, bool raw = true)
    {
        var jpeg = Path.Combine(Source, name + ".jpg");
        var companion = raw ? Path.Combine(Source, name + ".nef") : null;
        Directory.CreateDirectory(Path.GetDirectoryName(jpeg)!);
        File.WriteAllText(jpeg, "synthetic JPEG bytes " + name);
        if (companion is not null) { File.WriteAllText(companion, "opaque RAW bytes " + name); }
        var photo = new LogicalPhoto(jpeg, companion) { Category = category, Rating = 3 };
        _entries.Add(new(name, raw ? "Paire complète" : "JPEG isolé", jpeg, companion ?? "", "", photo));
        return photo;
    }

    private Task<SqliteSessionStore> Store() => SqliteSessionStore.CreateAsync(Path.Combine(_folder, "project.ocproj"), Document);
    private Task<ValidationBatch> Plan() => new ValidationPlanner().PlanAsync(Document, Destinations);

    // Older journals and cross-volume moves still use the verified copy path.
    private async Task<ValidationBatch> CopyBasedPlan()
    {
        var plan = await Plan();
        return plan with { Files = plan.Files.Select(file => file with { DirectMove = false }).ToArray() };
    }
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class TestTrash(string root) : IPhotoRemoval
    {
        public List<string> Removed { get; } = [];
        public bool Refuse { get; init; }
        public Task<string> RemoveAsync(PlannedFile file, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Refuse) { throw new OperationCanceledException("Test user refused permanent deletion."); }
            Assert.True(ValidationPaths.IsWithin(root, file.Source));
            var trash = Path.Combine(root, "test-trash");
            Directory.CreateDirectory(trash);
            File.Move(file.Source, Path.Combine(trash, Guid.NewGuid() + Path.GetExtension(file.Source)), false);
            Removed.Add(file.Source);
            return Task.FromResult("Moved to isolated test trash");
        }
    }

    private sealed class FaultJournal(SqliteSessionStore store) : IValidationJournal
    {
        public Action<PlannedFile>? BeforeFile { get; init; }
        public bool FailAfterCatalogCommit { get; init; }
        public Task SaveBatchAsync(ValidationBatch batch) => store.SaveBatchAsync(batch);
        public Task SaveFileAsync(string batchId, PlannedFile file)
        {
            BeforeFile?.Invoke(file);
            return store.SaveFileAsync(batchId, file);
        }

        public async Task CommitResultsAsync(ValidationBatch batch)
        {
            await store.CommitResultsAsync(batch);
            if (FailAfterCatalogCommit) { throw new IOException("Injected interruption after catalog commit"); }
        }
    }
}
