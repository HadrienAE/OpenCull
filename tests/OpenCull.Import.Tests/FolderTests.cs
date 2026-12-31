using OpenCull.Core;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace OpenCull.Import.Tests;

public sealed class FolderTests : IDisposable
{
    private sealed class Inspector : IJpegInspector
    {
        public JpegInfo Inspect(string path, CancellationToken cancellationToken = default) => new(320, 240);
    }

    private sealed class CountingInspector : IJpegInspector
    {
        public int Reads;
        public int MaxConcurrency => 4;
        public JpegInfo Inspect(string path, CancellationToken token = default)
        {
            Interlocked.Increment(ref Reads);
            return new(320, 240) { Feature = new(path, null, 1, new double[24], new double[48]) };
        }
    }

    [Fact]
    public async Task CachedAnalysisUsesContentAndKeepsCatalogOrder()
    {
        var folder = _temp.CreateSubdirectory("analysis").FullName;
        var paths = Enumerable.Range(0, 20).Select(i => Path.Combine(folder, $"{i:D2}.jpg")).ToArray();
        foreach (var path in paths.Reverse()) { File.WriteAllText(path, path); }
        var inspector = new CountingInspector();
        var inventory = new InventoryService(inspector);
        Task<InventoryResult> Scan() => inventory.ScanAsync(folder, new(false, InventoryOptions.DefaultRawExtensions),
            mode: ImportMode.Jpeg);
        var initial = await Scan();
        Assert.Equal(paths, initial.Entries.Select(e => e.Feature!.Path));
        Assert.Equal(20, inspector.Reads);
        var copy = Path.Combine(folder, "copy.jpg");
        File.Copy(paths[0], copy);
        var refreshed = await Scan();
        Assert.Equal(copy, refreshed.Entries.Last().Feature!.Path);
        Assert.Equal(20, inspector.Reads);
        var time = File.GetLastWriteTimeUtc(copy);
        File.Copy(paths[1], copy, true);
        File.WriteAllText(copy, new string('x', paths[0].Length));
        File.SetLastWriteTimeUtc(copy, time);
        var changed = await Scan();
        Assert.NotEqual(initial.Entries[0].JpegHash, changed.Entries.Last().JpegHash);
        Assert.Equal(21, inspector.Reads);
        inventory.ClearCache();
        await Scan();
        Assert.Equal(42, inspector.Reads);
    }

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("OpenCull-import-");
    private readonly InventoryService _inventory = new(new Inspector());
    private static CategoryDefinition[] PairExport(string destination) =>
        CategoryDefinitions.Defaults.Select(c => c.Id == CategoryDefinitions.LegacyId(PhotoCategory.GoodToEdit)
            ? c with { Move = PhotoFiles.Pair, Delete = PhotoFiles.None, Destination = destination }
            : c with { Destination = destination }).ToArray();

    private string Pair(string folder)
    {
        var path = _temp.CreateSubdirectory(folder).FullName;
        File.WriteAllText(Path.Combine(path, "DSC.JPG"), "jpeg");
        File.WriteAllText(Path.Combine(path, "DSC.RAF"), "raw");
        return path;
    }
    private static SessionDocument Empty(string root) =>
        new(root, new(false, InventoryOptions.DefaultRawExtensions), [], 0, null, false) { Folders = [] };

    [Theory]
    [InlineData(ImportMode.Jpeg, "DSC.JPG", "DSC.RAF")]
    [InlineData(ImportMode.Raw, "DSC.RAF", "DSC.JPG")]
    public async Task ForcedFormatLeavesCounterpartUntouched(ImportMode mode, string selected, string ignored)
    {
        var folder = Pair("forced");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false, Mode: mode)], false, default);
        var photo = Assert.Single(doc.Entries).Photo!;
        Assert.Equal(Path.Combine(folder, selected), photo.JpegPath);
        using var store = await SqliteSessionStore.CreateAsync(Path.Combine(_temp.FullName, "single.ocproj"), doc);
        var recycle = await new ImmediateRecycleService(store, new NoRemoval()).PlanAsync(doc, doc.Entries);
        Assert.Equal(photo.JpegPath, Assert.Single(recycle.Files).Source);
        var rename = await new PhotoRenamePlanner().PlanAsync(doc, photo.JpegPath, "New");
        await new PhotoRenamer(store).ExecuteAsync(rename, doc, true);
        Assert.True(File.Exists(Path.Combine(folder, ignored)));
        var renamed = Assert.Single((await store.ReadAsync()).Entries).Photo!;
        Assert.Equal(Path.Combine(folder, "New" + Path.GetExtension(selected)), renamed.JpegPath);
        Assert.Null(renamed.RawPath);
        Assert.True(File.Exists(renamed.JpegPath));
    }

    [Fact]
    public async Task MixedRawCannotBeDiscardedForMissingJpeg()
    {
        var folder = Pair("mixed");
        File.Delete(Path.Combine(folder, "DSC.JPG"));
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false, Mode: ImportMode.Mixed)], false, default);
        Assert.Single(doc.Entries).Photo!.Category = PhotoCategory.JpegOnly;
        var batch = await new ValidationPlanner().PlanCategoriesAsync(doc, CategoryDefinitions.Defaults);
        Assert.False(batch.HasChanges);
        var message = Assert.Single(batch.Issues).Message;
        Assert.Contains("Déplacer le JPEG", message);
        Assert.Contains("Supprimer le RAW", message);
        Assert.Contains("Seul le RAW", message);
    }

    [Theory]
    [InlineData(ImportMode.Jpeg, "DSC.JPG", "DSC.RAF")]
    [InlineData(ImportMode.Raw, "DSC.RAF", "DSC.JPG")]
    public async Task SingleFormatMoveOnlyExportsSelectedFile(ImportMode mode, string selected, string ignored)
    {
        var folder = Pair("move");
        var target = Path.Combine(_temp.FullName, "target");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false, Mode: mode)], false, default);
        var categories = CategoryDefinitions.Defaults.Select(c => c with { Destination = target }).ToArray();
        using var store = await SqliteSessionStore.CreateAsync(Path.Combine(_temp.FullName, "move.ocproj"), doc);
        await store.SaveDecisionAsync(Path.Combine(folder, selected), mode == ImportMode.Jpeg ? PhotoCategory.JpegOnly : PhotoCategory.GoodToEdit, 3);
        doc = await store.ReadAsync();
        var batch = await new ValidationPlanner().PlanCategoriesAsync(doc, categories);
        Assert.Equal(FileActionKind.Move, Assert.Single(batch.Files).Kind);
        await new ValidationExecutor(store, new NoRemoval()).ExecuteAsync(batch, doc, true);
        Assert.False(File.Exists(Path.Combine(folder, selected)));
        Assert.True(File.Exists(Path.Combine(folder, ignored)));
        Assert.True(File.Exists(Path.Combine(target, selected)));
        Assert.Equal(Path.Combine(target, selected), Assert.Single((await store.ReadAsync()).Entries).Photo!.JpegPath);
    }

    [Fact]
    public async Task MissingRawDoesNotReappearWithSavedDecisions()
    {
        var folder = Pair("missing-raw");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false)], false, default);
        var photo = Assert.Single(doc.Entries).Photo!;
        photo.Category = PhotoCategory.GoodToEdit;
        photo.Rating = 4;
        File.Delete(photo.RawPath!);
        var updated = await FolderInventory.UpdateAsync(_inventory, doc, doc.Folders, true, default);
        var entry = Assert.Single(updated.Entries);
        Assert.Empty(entry.RawPaths);
        Assert.Null(entry.Photo!.RawPath);
        Assert.Equal(photo.CategoryId, entry.Photo.CategoryId);
        Assert.Equal(4, entry.Photo.Rating);
    }

    [Fact]
    public async Task ExportIgnoresSidecarsFromAnotherDottedStem()
    {
        var folder = Pair("dotted");
        var target = Path.Combine(_temp.FullName, "copies");
        foreach (var name in new[] { "DSC.edit.JPG", "DSC.edit.RAF", "DSC.edit.xmp", "DSC.JPG.xmp", "DSC.RAF.XMP", "DSC.xmp" })
        { File.WriteAllText(Path.Combine(folder, name), name); }
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false)], false, default);
        doc.Entries.Single(entry => entry.Photo!.JpegPath.EndsWith("DSC.JPG", StringComparison.Ordinal)).Photo!.Category = PhotoCategory.GoodToEdit;
        var categories = PairExport(target);
        using var store = await SqliteSessionStore.CreateAsync(Path.Combine(_temp.FullName, "dots.ocproj"), doc);
        var batch = await new ValidationPlanner().PlanCategoriesAsync(doc, categories, keepOriginals: true);
        Assert.Equal(5, batch.Files.Count);
        Assert.DoesNotContain(batch.Files, file => file.Source.Contains("DSC.edit", StringComparison.Ordinal));
        var result = await new ValidationExecutor(store, new NoRemoval()).ExecuteAsync(batch, doc, true);
        Assert.True(result.Finalized);
        Assert.Equal(5, Directory.GetFiles(target).Length);
    }

    [Fact]
    public async Task ChangedJpegRequiresExplicitChoiceEvenWithSameLengthAndTimestamp()
    {
        var folder = Pair("changed");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false)], false, default);
        var photo = Assert.Single(doc.Entries).Photo!;
        photo.Category = PhotoCategory.Rejected;
        photo.Rating = 3;
        var db = Path.Combine(_temp.FullName, "changed.ocproj");
        using (await SqliteSessionStore.CreateAsync(db, doc)) { }
        using var store = await SqliteSessionStore.OpenAsync(db);
        var previous = await store.ReadAsync();
        var timestamp = File.GetLastWriteTimeUtc(photo.JpegPath);
        File.WriteAllText(photo.JpegPath, "next");
        File.SetLastWriteTimeUtc(photo.JpegPath, timestamp);
        var categories = CategoryDefinitions.Defaults.Select(c => c with { Destination = Path.Combine(_temp.FullName, "out") }).ToArray();
        foreach (var keep in new[] { false, true })
        {
            var batch = await new ValidationPlanner().PlanCategoriesAsync(previous, categories, keepOriginals: keep);
            Assert.Contains(batch.Issues, issue => issue.Blocking);
            Assert.Empty(batch.Files);
            Assert.Empty(batch.HiddenPhotos);
        }
        var changed = new List<ReplacedPhoto>();
        var updated = await FolderInventory.UpdateAsync(_inventory, previous, previous.Folders, true, default, replacements: changed);
        var replacement = Assert.Single(changed);
        var current = Assert.Single(updated.Entries).Photo!;
        Assert.Equal(0, current.Rating);
        Assert.Null(current.CategoryId);
        Assert.Equal(3, Assert.Single((await store.ReadAsync()).Entries).Photo!.Rating);
        replacement.RestoreDecision();
        Assert.Equal(3, current.Rating);
        Assert.Equal(PhotoCategory.Rejected, current.Category);
        await store.ReplaceInventoryAsync(updated, [], ValidationPaths.Signature(previous));
        changed.Clear();
        var saved = await store.ReadAsync();
        var same = await FolderInventory.UpdateAsync(_inventory, saved, saved.Folders, true, default, replacements: changed);
        Assert.Empty(changed);
        Assert.Equal(3, Assert.Single(same.Entries).Photo!.Rating);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacedRawCompanionMustNotBeRecycled(bool resize)
    {
        var folder = Pair("replace-raw");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false)], false, default);
        Assert.Single(doc.Entries).Photo!.Category = PhotoCategory.JpegOnly;
        using var store = await SqliteSessionStore.CreateAsync(Path.Combine(_temp.FullName, "replace.ocproj"), doc);
        doc = await store.ReadAsync();
        var path = Path.Combine(folder, "DSC.RAF");
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, resize ? "different raw" : "new");
        File.SetLastWriteTimeUtc(path, resize ? time : time.AddMinutes(2));
        var categories = CategoryDefinitions.Defaults.Select(c => c with { Destination = "./output" }).ToArray();
        var plan = await new ValidationPlanner().PlanCategoriesAsync(doc, categories);
        Assert.Empty(plan.Files);
        Assert.True(Assert.Single(plan.Issues).Blocking);
        var changes = new List<ReplacedPhoto>();
        var refreshed = await FolderInventory.UpdateAsync(_inventory, doc, doc.Folders, true, default, replacements: changes);
        Assert.Single(changes);
        Assert.Equal(PhotoCategory.Unclassified, Assert.Single(refreshed.Entries).Photo!.Category);
    }

    private sealed class TestBin(string folder) : IPhotoRemoval
    {
        public Task<string> RemoveAsync(PlannedFile file, CancellationToken token)
        {
            File.Move(file.Source, Path.Combine(folder, Path.GetFileName(file.Source)));
            return Task.FromResult("Test bin");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefaultRetouchKeepsRawInCatalog(bool keep)
    {
        var folder = Pair("retouch");
        var target = Path.Combine(_temp.FullName, "output");
        var categories = CategoryDefinitions.Defaults.Select(c => c with { Destination = target }).ToArray();
        Assert.Collection(categories,
            c => Assert.Equal(("Supprimer", PhotoFiles.None, PhotoFiles.Pair), (c.Name, c.Move, c.Delete)),
            c => Assert.Equal(("Conserver JPEG", PhotoFiles.Jpeg, PhotoFiles.Raw), (c.Name, c.Move, c.Delete)),
            c => Assert.Equal(("À retoucher", PhotoFiles.Raw, PhotoFiles.Jpeg), (c.Name, c.Move, c.Delete)));
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false)], false, default);
        using var store = await SqliteSessionStore.CreateAsync(Path.Combine(_temp.FullName, "retouch.ocproj"), doc);
        await store.SaveDecisionAsync(Path.Combine(folder, "DSC.JPG"), PhotoCategory.GoodToEdit, 5);
        doc = await store.ReadAsync();
        var plan = await new ValidationPlanner().PlanCategoriesAsync(doc, categories, keepOriginals: keep);
        await new ValidationExecutor(store, new TestBin(_temp.CreateSubdirectory("bin").FullName)).ExecuteAsync(plan, doc, true);
        var saved = await store.ReadAsync();
        var photo = Assert.Single(saved.Entries).Photo!;
        Assert.True(photo.IsRawOnly);
        Assert.Equal(await ValidationPaths.HashAsync(photo.JpegPath, default), Assert.Single(saved.Entries).JpegHash);
        Assert.Equal(Path.Combine(target, "DSC.RAF"), photo.JpegPath);
        Assert.Contains(photo.JpegPath, saved.ValidatedPhotos);
        Assert.Equal(PhotoCategory.GoodToEdit, photo.Category);
        Assert.Equal(5, photo.Rating);
        Assert.True(File.Exists(photo.JpegPath));
        Assert.False(File.Exists(Path.Combine(target, "DSC.JPG")));
        Assert.Equal(keep, File.Exists(Path.Combine(folder, "DSC.JPG")));
        Assert.Equal(keep, File.Exists(Path.Combine(folder, "DSC.RAF")));
    }

    private sealed class NoRemoval : IPhotoRemoval
    {
        public Task<string> RemoveAsync(PlannedFile file, CancellationToken token) =>
            throw new InvalidOperationException("Copy mode must never remove a file.");
    }

    private sealed class InterruptAfterCopy(CancellationTokenSource cancellation) : IProgress<ValidationExecutionProgress>
    {
        public void Report(ValidationExecutionProgress update)
        {
            if (update.File.State == FileActionState.Verified) { cancellation.Cancel(); }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyModeLeavesRejectedAndExcludedFilesOnDisk(bool onlyRejected)
    {
        var folder = Pair("photos");
        var target = Path.Combine(_temp.FullName, "copies");
        if (!onlyRejected)
        {
            File.WriteAllText(Path.Combine(folder, "Other.JPG"), "jpeg");
            File.WriteAllText(Path.Combine(folder, "Other.RAF"), "raw");
            File.WriteAllText(Path.Combine(folder, "Unrated.JPG"), "jpeg");
            File.WriteAllText(Path.Combine(folder, "Unrated.RAF"), "raw");
            File.WriteAllText(Path.Combine(folder, "Incomplete.JPG"), "jpeg");
        }
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false)], false, default);
        foreach (var entry in doc.Entries)
        {
            entry.Photo!.Category = Path.GetFileName(entry.Photo.JpegPath) switch
            {
                "DSC.JPG" => PhotoCategory.Rejected,
                "Unrated.JPG" => PhotoCategory.Unclassified,
                _ => PhotoCategory.JpegOnly
            };
        }
        var categories = CategoryDefinitions.Defaults.Select(c => c with { Destination = target }).ToArray();
        using var store = await SqliteSessionStore.CreateAsync(Path.Combine(_temp.FullName, "copy.ocproj"), doc);
        var planner = new ValidationPlanner();
        var originalPlan = await planner.PlanCategoriesAsync(doc, categories, keepOriginals: false);
        Assert.Contains(originalPlan.Files, file => file.Kind == FileActionKind.Recycle);
        Assert.Empty(originalPlan.HiddenPhotos);
        var plan = await planner.PlanCategoriesAsync(doc, categories, keepOriginals: true);
        Assert.Single(plan.HiddenPhotos);
        Assert.Equal(onlyRejected ? 0 : 1, plan.Files.Count);
        await new ValidationExecutor(store, new NoRemoval()).ExecuteAsync(plan, doc, true);
        Assert.Equal(onlyRejected ? 2 : 7, Directory.GetFiles(folder).Length);
        var saved = await store.ReadAsync();
        Assert.Equal(onlyRejected ? 0 : 3, saved.Entries.Count);
        if (!onlyRejected)
        {
            Assert.Contains(saved.Entries, entry => entry.Photo?.JpegPath == Path.Combine(folder, "Unrated.JPG"));
            Assert.Contains(saved.Entries, entry => entry.Photo?.JpegPath == Path.Combine(folder, "Incomplete.JPG"));
            var copy = Assert.Single(saved.Entries, entry => entry.Photo?.JpegPath == Path.Combine(target, "Other.JPG")).Photo!;
            Assert.Equal(Path.Combine(target, "Other.JPG"), copy.JpegPath);
            Assert.Null(copy.RawPath);
            Assert.Single(Directory.GetFiles(target));
        }
        var refreshed = await FolderInventory.UpdateAsync(_inventory, saved, saved.Folders, true, default);
        Assert.Equal(saved.Entries.Count, refreshed.Entries.Count);
    }

    [Fact]
    public async Task CopyOnlyExportResumesWithoutTouchingOriginals()
    {
        var folder = Pair("photos");
        var target = Path.Combine(_temp.FullName, "copies");
        File.WriteAllText(Path.Combine(folder, "DSC.xmp"), "metadata");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false)], false, default);
        var photo = Assert.Single(doc.Entries).Photo!;
        photo.Category = PhotoCategory.GoodToEdit;
        photo.Rating = 4;
        var categories = PairExport(target);
        var db = Path.Combine(_temp.FullName, "copy.ocproj");
        using (var store = await SqliteSessionStore.CreateAsync(db, doc))
        {
            var batch = await new ValidationPlanner().PlanCategoriesAsync(doc, categories, keepOriginals: true);
            Assert.Equal(3, batch.Files.Count);
            Assert.All(batch.Files, file => Assert.Equal(FileActionKind.Copy, file.Kind));
            using var cancel = new CancellationTokenSource();
            var executor = new ValidationExecutor(store, new NoRemoval());
            await Assert.ThrowsAsync<InvalidDataException>(() => executor.ExecuteAsync(batch with { KeepOriginals = false }, doc, true));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(batch, doc, true,
                cancellationToken: cancel.Token, executionProgress: new InterruptAfterCopy(cancel)));
        }
        using var reopened = await SqliteSessionStore.OpenAsync(db);
        var pending = (await reopened.ReadValidationAsync())!;
        Assert.True(pending.KeepOriginals && pending.Authorized && !pending.Finalized);
        var result = await new ValidationExecutor(reopened, new NoRemoval()).ExecuteAsync(pending, await reopened.ReadAsync(), true);
        Assert.True(result.Finalized);
        foreach (var file in result.Files) { Assert.Equal(File.ReadAllBytes(file.Source), File.ReadAllBytes(file.Destination!)); }
        var copy = Assert.Single((await reopened.ReadAsync()).Entries).Photo!;
        Assert.Equal(Path.Combine(target, "DSC.JPG"), copy.JpegPath);
        Assert.Equal(Path.Combine(target, "DSC.RAF"), copy.RawPath);
        Assert.Equal(4, copy.Rating);
    }

    [Fact]
    public async Task AbsoluteExportSharesOneDestinationAcrossSources()
    {
        var a = Pair("one");
        var b = Pair("two");
        foreach (var file in Directory.GetFiles(b)) { File.Move(file, Path.Combine(b, "Other" + Path.GetExtension(file))); }
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(a), [new(a, false), new(b, false)], false, default);
        foreach (var entry in doc.Entries) { entry.Photo!.Category = PhotoCategory.GoodToEdit; }
        var target = Path.Combine(_temp.FullName, "out");
        var categories = PairExport(target);
        CategoryDefinitions.Validate(categories);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(doc, categories);
        Assert.Empty(plan.Issues);
        Assert.Equal(4, plan.Files.Count);
        CategoryExportRules.Validate(plan, doc);
        Assert.All(plan.Files, f => Assert.Equal(Path.Combine(target, Path.GetFileName(f.Source)), f.Destination));
    }

    [Fact]
    public async Task EditAndReopenPreservesOtherFoldersAndNeverDeletesFiles()
    {
        var a = Pair("one");
        var b = Pair("two");
        var sub = Pair(Path.Combine("two", "sub"));
        var path = Path.Combine(_temp.FullName, "test.ocproj");
        var first = await FolderInventory.UpdateAsync(_inventory, Empty(a), [new(a, false), new(b, true)], false, default);
        Assert.Equal(3, first.Entries.Count);
        using (var store = await SqliteSessionStore.CreateAsync(path, first))
        {
            await store.SaveDecisionAsync(Path.Combine(b, "DSC.JPG"), PhotoCategory.GoodToEdit, 4);
            var before = await store.ReadAsync();
            var after = await FolderInventory.UpdateAsync(_inventory, before, [new(b, false)], false, default);
            await store.ReplaceInventoryAsync(after, [], ValidationPaths.Signature(before));
        }
        using var reopened = await SqliteSessionStore.OpenAsync(path);
        var saved = await reopened.ReadAsync();
        Assert.Equal(b, saved.RootFolder);
        Assert.False(Assert.Single(saved.Folders).Recursive);
        Assert.Equal(4, Assert.Single(saved.Entries).Photo!.Rating);
        var empty = await FolderInventory.UpdateAsync(_inventory, saved, [], false, default);
        await reopened.ReplaceInventoryAsync(empty, [], ValidationPaths.Signature(saved));
        Assert.Empty((await reopened.ReadAsync()).Folders);
        foreach (var dir in new[] { a, b, sub }) { Assert.Equal(2, Directory.GetFiles(dir).Length); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RelativeDestinationsResolveUnderEachImportRoot(bool preserve)
    {
        var a = Path.GetDirectoryName(Pair(Path.Combine("one", "Session")))!;
        var b = Pair("two");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(a), [new(a, true), new(b, false)], false, default);
        foreach (var entry in doc.Entries) { entry.Photo!.Category = PhotoCategory.GoodToEdit; }
        var categories = PairExport("./Export");
        var batch = await new ValidationPlanner().PlanCategoriesAsync(doc, categories, preserveSubfolders: preserve, keepOriginals: true);
        Assert.Empty(batch.Issues);
        Assert.Equal(4, batch.Files.Count);
        foreach (var name in new[] { "DSC.JPG", "DSC.RAF" })
        {
            Assert.Contains(batch.Files, f => f.Destination == Path.Combine(a, "Export", preserve ? "Session" : "", name));
            Assert.Contains(batch.Files, f => f.Destination == Path.Combine(b, "Export", name));
        }
    }

    [Fact]
    public async Task MissingRawExplainsSkippedCopy()
    {
        var folder = Pair("orphan");
        File.Delete(Path.Combine(folder, "DSC.RAF"));
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(folder), [new(folder, false, Mode: ImportMode.Pairs)], false, default);
        Assert.Single(doc.Entries).Photo!.Category = PhotoCategory.GoodToEdit;
        var batch = await new ValidationPlanner().PlanCategoriesAsync(doc, CategoryDefinitions.Defaults, keepOriginals: true);
        var message = Assert.Single(batch.Issues).Message;
        Assert.Contains("Copier le RAW", message);
        Assert.Contains("Il manque le RAW", message);
    }

    [Theory]
    [InlineData("./")]
    [InlineData("./../outside")]
    [InlineData(@".\Export\..\outside")]
    public void InvalidRelativePathsAreRejected(string path) => Assert.False(ValidationPaths.IsDestination(path));

    [Fact]
    public async Task BareDestinationsAndOverlapsAreRejected()
    {
        var a = Pair("one");
        var b = Pair("two");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(a), [new(a, false), new(b, false)], false, default);
        foreach (var entry in doc.Entries) { entry.Photo!.Category = PhotoCategory.GoodToEdit; }
        var categories = CategoryDefinitions.Defaults.Select(c => c with { Destination = "out" }).ToArray();
        Assert.Throws<ArgumentException>(() => CategoryDefinitions.Validate(categories));
        var excluded = await new ValidationPlanner().PlanCategoriesAsync(doc, categories);
        Assert.Empty(excluded.Files);
        Assert.Equal(2, excluded.Issues.Count);
        Assert.All(excluded.Issues, issue => Assert.False(issue.Blocking));
        Assert.Throws<IOException>(() => ValidationPaths.Destination(a, "out", Path.Combine(a, "DSC.JPG"), false));
        Assert.Throws<InvalidDataException>(() => ImportFolder.Validate([new(a, true), new(Path.Combine(a, "sub"), false)]));
        Assert.Throws<InvalidDataException>(() => ImportFolder.Validate([new(a, false), new(a, true)]));
        Assert.Null(doc.SourceFor(Path.Combine(_temp.FullName, "outside.jpg")));
    }

    [Fact]
    public async Task LegacyProjectKeepsOriginalFolderAndBackup()
    {
        var source = Pair("old");
        var db = Path.Combine(_temp.FullName, "legacy.ocproj");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(source), [new(source, true)], false, default);
        using (var store = await SqliteSessionStore.CreateAsync(db, doc))
        {
            await store.SaveDecisionAsync(Path.Combine(source, "DSC.JPG"), PhotoCategory.BestToEdit, 5);
        }
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE inventory DROP COLUMN source_folder; DELETE FROM project_state WHERE key='import-folders'; PRAGMA user_version=4;";
            command.ExecuteNonQuery();
        }
        var bytes = File.ReadAllBytes(db);
        using var migrated = await SqliteSessionStore.OpenAsync(db);
        var read = await migrated.ReadAsync();
        Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_temp.FullName, "*.backup-v4-*.ocproj"))));
        Assert.True(Assert.Single(read.Folders).Recursive);
        Assert.Equal(source, Assert.Single(read.Entries).SourceFolder);
        Assert.Equal(5, read.Entries[0].Photo!.Rating);
    }

    [Fact]
    public async Task AddAndRemoveWorkWithAnOfflineSourceAndCancelledRefresh()
    {
        var a = Pair("one");
        var b = Pair("two");
        var once = await FolderInventory.UpdateAsync(_inventory, Empty(a), [new(a, false)], false, default);
        Directory.Move(a, a + "-offline");
        var both = await FolderInventory.UpdateAsync(_inventory, once, [new(a, false), new(b, false)], false, default);
        Assert.Equal(2, both.Entries.Count);
        await Assert.ThrowsAsync<IOException>(() => FolderInventory.UpdateAsync(_inventory, both, both.Folders, true, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FolderInventory.UpdateAsync(_inventory, both, [], false, new CancellationToken(true)));
        var remaining = await FolderInventory.UpdateAsync(_inventory, both, [new(b, false)], false, default);
        Assert.Equal(b, Assert.Single(remaining.Entries).SourceFolder);
    }

    [Fact]
    public async Task SplittingAndRecombiningFoldersKeepsDecisionsByPath()
    {
        var root = Pair("shoot");
        var child = Pair(Path.Combine("shoot", "portraits"));
        var subpath = Path.Combine(child, "DSC.JPG");
        var original = await FolderInventory.UpdateAsync(_inventory, Empty(root), [new(root, true)], false, default);
        var photo = original.Entries.Single(entry => entry.Photo?.JpegPath == subpath).Photo!;
        photo.Rating = 5;
        photo.Category = PhotoCategory.BestToEdit;
        var split = await FolderInventory.UpdateAsync(_inventory, original, [new(root, false), new(child, false)], false, default);
        Assert.Equal(2, split.Entries.Count);
        Assert.Equal(5, split.Entries.Single(entry => entry.SourceFolder == child).Photo!.Rating);
        var combined = await FolderInventory.UpdateAsync(_inventory, split, [new(root, true)], false, default);
        Assert.Equal(2, combined.Entries.Count);
        Assert.Equal(PhotoCategory.BestToEdit, combined.Entries.Single(entry => entry.Photo?.JpegPath == subpath).Photo!.Category);
    }

    [Fact]
    public void PreviewHonoursRecursionAndFileTypesWithoutOpeningRawFiles()
    {
        var folder = Pair("shots");
        Pair(Path.Combine("shots", "sub"));
        File.WriteAllText(Path.Combine(folder, "ignore.txt"), "not a photo");
        var extensions = new HashSet<string>(InventoryOptions.DefaultRawExtensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, InventoryService.Discover(folder, false, extensions, null, default, null).Candidates.Count);
        Assert.Equal(4, InventoryService.Discover(folder, true, extensions, null, default, null).Candidates.Count);
    }

    [Fact]
    public async Task CoverFollowsCatalogOrderWithoutTakingEditorLease()
    {
        var a = Pair("z");
        var b = Pair("a");
        var db = Path.Combine(_temp.FullName, "cover.ocproj");
        var doc = await FolderInventory.UpdateAsync(_inventory, Empty(a), [new(a, false), new(b, false)], false, default);
        using var store = await SqliteSessionStore.CreateAsync(db, doc);
        Assert.Equal(Path.Combine(a, "DSC.JPG"), SqliteSessionStore.ReadCoverPath(db));
        var remaining = await FolderInventory.UpdateAsync(_inventory, doc, [new(b, false)], false, default);
        await store.ReplaceInventoryAsync(remaining, [], ValidationPaths.Signature(doc));
        Assert.Equal(Path.Combine(b, "DSC.JPG"), SqliteSessionStore.ReadCoverPath(db));
        var empty = await FolderInventory.UpdateAsync(_inventory, remaining, [], false, default);
        await store.ReplaceInventoryAsync(empty, [], ValidationPaths.Signature(remaining));
        Assert.Null(SqliteSessionStore.ReadCoverPath(db));
    }

    [Fact]
    public async Task ProjectCategoriesRemainIndependentOfLaterUserDefaults()
    {
        var db = Path.Combine(_temp.FullName, "source.ocproj");
        var settings = Path.Combine(_temp.FullName, "settings.json");
        var defaults = new CategoryPreferences(new UserCategorySettingsStore(settings));
        var categories = defaults.Categories.Select(c => c with { Name = "Photo " + c.Name }).ToArray();
        Assert.True(defaults.KeepOriginals);
        await defaults.SaveAsync(categories, false);
        using (var store = await SqliteSessionStore.CreateAsync(db, Empty(_temp.FullName)))
        {
            await store.ReconcileCategoriesAsync(categories, keepOriginals: false);
        }
        Assert.Equal(categories, new CategoryPreferences(new UserCategorySettingsStore(settings)).Categories);
        Assert.False(new CategoryPreferences(new UserCategorySettingsStore(settings)).KeepOriginals);
        await defaults.SaveAsync(CategoryDefinitions.Defaults, true);
        using var reopened = await SqliteSessionStore.OpenAsync(db);
        Assert.Equal(categories, await reopened.ReadCategoriesAsync());
        Assert.False(await reopened.ReadKeepOriginalsAsync());
    }

    [Fact]
    public void PairGroupsRespectDirectoryAndIgnoreCase()
    {
        var a = Pair("one");
        var b = Pair("two");
        var groups = InventoryService.GroupCandidates([Path.Combine(a, "DSC.JPG"), Path.Combine(a, "dsc.raf"),
            Path.Combine(b, "DSC.JPG"), Path.Combine(b, "DSC.RAF"), Path.Combine(b, "DSC.NEF")]).ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal(2, groups[0].Count());
        Assert.Equal(3, groups[1].Count());
    }

    [Fact]
    public void StatisticsTrackReassignmentsAndClearedStars()
    {
        var summary = new ClassificationSummary();
        var photo = new LogicalPhoto("photo.jpg", null);
        summary.Reset([photo]);
        summary.Change(PhotoCategory.Unclassified, 0, (PhotoCategory)1, 5);
        Assert.Equal(1, summary.RatingCounts([(PhotoCategory)1])[5]);
        summary.Change((PhotoCategory)1, 5, (PhotoCategory)2, 0);
        Assert.Equal(0, summary.Rated);
        Assert.Equal(1, summary.Classified);
        Assert.Equal(1, summary.RatingCounts([(PhotoCategory)2])[0]);
    }

    [Fact]
    public void ZoomRegionCentersSelectionAtHighDpiAndRespectsZoomLimit()
    {
        var view = new PhotoViewport();
        view.Resize(800, 600, 1.5, 1.5);
        view.SetImage(4000, 3000);
        view.ZoomToRegion(new(100, 150, 200, 150));
        Assert.Equal(4, view.RelativeZoom, 8);
        Assert.Equal(1000, view.CenterX, 8);
        Assert.Equal(1125, view.CenterY, 8);
        view.ZoomToRegion(new(300, 225, 1, 1));
        Assert.Equal(50, view.RelativeZoom, 8);
    }

    [Fact]
    public void OnlyNativeSizeCanGoBelowFit()
    {
        var view = new PhotoViewport();
        view.Resize(800, 600);
        view.SetImage(400, 300);
        view.ZoomAt(1, 200, 150);
        Assert.True(view.IsFitMode);
        view.NativeSize();
        Assert.Equal(0.5, view.RelativeZoom);
        view.ZoomAt(0.8, 200, 150);
        Assert.Equal(1, view.Zoom);
        view.ZoomAt(1.2, 200, 150);
        Assert.True(view.IsFitMode);
        view.ZoomRelativeAt(0.5, 200, 150);
        Assert.Equal(1, view.RelativeZoom);
        view.SetImage(1000, 750);
        view.NativeSize();
        view.ZoomAt(0.7, 200, 150);
        Assert.True(view.IsFitMode);
        view.ZoomAt(1.1, 200, 150);
        view.Resize(1200, 900);
        Assert.True(view.IsFitMode);
    }

    [Fact]
    public void ZoomLimitFollowsFitAcrossResizeAndComparison()
    {
        var view = new PhotoViewport();
        view.Resize(600, 400);
        view.SetImage(6000, 4000);
        view.ZoomAt(250, 300, 200);
        Assert.Equal(50, view.RelativeZoom, 8);
        view.Resize(300, 200);
        Assert.Equal(50, view.RelativeZoom, 8);
        var other = new PhotoViewport();
        other.Resize(200, 150);
        other.SetImage(12000, 8000);
        other.SynchronizeFrom(view);
        Assert.Equal(50, other.RelativeZoom, 8);
        other.ZoomRelativeAt(600, 100, 75);
        Assert.Equal(50, other.RelativeZoom, 8);
        other.Fit();
        Assert.Equal(1, other.RelativeZoom);
    }

    [Fact]
    public async Task RelocationKeepsNestedPathsStacksSelectionAndMissingPhotosAcrossReopen()
    {
        var source = Pair("old");
        var nested = Pair(Path.Combine("old", "sub"));
        var other = Pair("untouched");
        var target = Pair("new");
        var file = Path.Combine(_temp.FullName, "relocate.ocproj");
        var original = await FolderInventory.UpdateAsync(_inventory, Empty(source),
            [new(source, true), new(other, false)], false, default);
        var selected = Path.Combine(nested, "DSC.JPG");
        var rootPhoto = Path.Combine(source, "DSC.JPG");
        var document = original with { SelectedJpegPath = selected, ValidatedPhotos = [rootPhoto] };
        var id = Guid.NewGuid().ToString("N");
        using (var store = await SqliteSessionStore.CreateAsync(file, document))
        {
            await store.SaveDecisionAsync(selected, PhotoCategory.GoodToEdit, 4, id);
            await store.SaveGroupsAsync([new("manual", [rootPhoto, selected], true)]);
            var before = await store.ReadAsync();
            var groups = await store.ReadGroupsAsync();
            Assert.Throws<InvalidDataException>(() => SourceRelocation.Prepare(before, groups, source, other));
            var plan = SourceRelocation.Prepare(before, groups, source, target);
            Assert.Equal(2, plan.Missing.Count);
            Assert.Equal(2, plan.Found);
            Assert.Equal(selected, before.SelectedJpegPath);
            await store.ReplaceInventoryAsync(plan.Document, plan.Groups, ValidationPaths.Signature(before));
        }
        using var reopened = await SqliteSessionStore.OpenAsync(file);
        var saved = await reopened.ReadAsync();
        var updated = Path.Combine(target, "sub", "DSC.JPG");
        Assert.Equal(updated, saved.SelectedJpegPath);
        var entry = saved.Entries.Single(item => item.Photo?.JpegPath == updated);
        Assert.Equal("Fichier manquant", entry.Status);
        Assert.Equal(4, entry.Photo!.Rating);
        Assert.Equal(id, entry.Photo.CategoryId);
        Assert.Equal(target, saved.RootFolder);
        Assert.Equal(Path.Combine(target, "DSC.JPG"), Assert.Single(saved.ValidatedPhotos));
        Assert.Contains(saved.Entries, item => item.SourceFolder == other);
        var group = Assert.Single(await reopened.ReadGroupsAsync());
        Assert.True(group.Manual);
        Assert.Contains(updated, group.Members);
        Assert.True(File.Exists(selected));
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
