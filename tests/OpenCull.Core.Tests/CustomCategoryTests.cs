using System.IO;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;

namespace OpenCull.Core.Tests;

public sealed class CustomCategoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OpenCullCategories-" + Guid.NewGuid());
    public CustomCategoryTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task LegacySettingsUpgradeBareFoldersOnlyOnExplicitSave()
    {
        var path = Path.Combine(_folder, "settings.json");
        var category = Category(move: PhotoFiles.Pair, destination: "jkkjh");
        var original = System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Categories = new[] { category } });
        File.WriteAllText(path, original);
        var preferences = new CategoryPreferences(new UserCategorySettingsStore(path));
        Assert.Equal(category with { Destination = "./jkkjh" }, Assert.Single(preferences.Categories));
        Assert.True(preferences.KeepOriginals);
        Assert.Equal(original, File.ReadAllText(path));
        await preferences.SaveAsync(preferences.Categories);
        Assert.Equal(original, File.ReadAllText(path + ".backup"));
        Assert.Contains("./jkkjh", File.ReadAllText(path));
        Assert.Throws<ArgumentException>(() => CategoryDefinitions.Validate([category]));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData(@"\rooted")]
    [InlineData("C:relative")]
    public void UnsafeDestinationsAreVisibleForRepairButNeverAcceptedAsValid(string folder)
    {
        var path = Path.Combine(_folder, "settings.json");
        var category = Category(move: PhotoFiles.Pair, destination: folder);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Categories = new[] { category } }));
        var loaded = new UserCategorySettingsStore(path).Load();
        Assert.Equal(category, Assert.Single(loaded));
        Assert.Throws<ArgumentException>(() => CategoryDefinitions.Validate(loaded));
    }

    [Fact]
    public async Task RelativeCategoryDestinationsPersistAndAreCreatedOnlyDuringExecution()
    {
        var document = Document(); var photo = document.Entries[0].Photo!;
        var category = Category(move: PhotoFiles.Pair, destination: Path.Combine(".", "Retouches", "Meilleures"));
        var preferences = new CategoryPreferences(new UserCategorySettingsStore(Path.Combine(_folder, "settings.json")));
        await preferences.SaveAsync([category]);
        Assert.Equal(category, Assert.Single(new CategoryPreferences(new UserCategorySettingsStore(Path.Combine(_folder, "settings.json"))).Categories));
        photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category]);
        Assert.Empty(plan.Issues);
        var target = Path.Combine(_folder, "Retouches", "Meilleures");
        Assert.False(Directory.Exists(target));
        Assert.All(plan.Files, file => Assert.Equal(Path.Combine(target, Path.GetFileName(file.Source)), file.Destination));
        var result = await new ValidationExecutor(store, new TestTrash(Path.Combine(_folder, "trash"))).ExecuteAsync(plan, document, true);
        Assert.True(result.Finalized);
        Assert.Equal("synthetic JPEG bytes", File.ReadAllText(Path.Combine(target, "photo.jpg")));
        Assert.Equal("opaque RAW bytes", File.ReadAllText(Path.Combine(target, "photo.nef")));
    }

    [Fact]
    public async Task RelativeCategoryDestinationsCannotEscapeTheSourceTree()
    {
        var document = Document(); var category = Category(move: PhotoFiles.Pair, destination: "../outside");
        document.Entries[0].Photo!.AssignCategory(PhotoCategory.Rejected, category.Id);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category]);
        Assert.Empty(plan.Files);
        Assert.False(Assert.Single(plan.Issues).Blocking);
        Assert.True(File.Exists(document.Entries[0].Photo!.JpegPath));
        Assert.Throws<ArgumentException>(() => CategoryDefinitions.Validate([category with { Destination = "C:incomplete" }]));
    }
    private string Project => Path.Combine(_folder, "session.ocproj");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CorruptProfileUsesDefaultsAndArchivesOnlyWithConsent(bool consent)
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, "{broken");
        File.WriteAllText(path + ".backup", "previous");
        string? backup = null;
        var preferences = SettingsRecovery.Load(path,
            () => new CategoryPreferences(new UserCategorySettingsStore(path)), () => new CategoryPreferences(),
            (_, target) => { backup = target; return consent; }, Assert.Fail);
        Assert.NotNull(backup);
        Assert.Equal(CategoryDefinitions.Defaults, preferences.Categories);
        Assert.Equal("previous", File.ReadAllText(path + ".backup"));
        Assert.Equal(consent, File.Exists(backup));
        Assert.Equal(!consent, File.Exists(path));
        Assert.Equal("{broken", File.ReadAllText(consent ? backup : path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("../outside")]
    [InlineData(@"C:\bad*folder")]
    public async Task InvalidDestinationExcludesWholePairWhileValidCategoryExecutes(string? folder)
    {
        var document = Document();
        var first = document.Entries[0].Photo!;
        var blocked = Category(move: PhotoFiles.Jpeg, delete: PhotoFiles.Raw, destination: folder);
        first.AssignCategory(PhotoCategory.Rejected, blocked.Id);
        var sidecar = Path.ChangeExtension(first.JpegPath, ".xmp");
        File.WriteAllText(sidecar, "edits");
        var good = Category(move: PhotoFiles.Pair, destination: "./Output");
        var next = new LogicalPhoto(Path.Combine(_folder, "next.jpg"), Path.Combine(_folder, "next.nef"));
        next.AssignCategory(PhotoCategory.JpegOnly, good.Id);
        File.WriteAllText(next.JpegPath, "next");
        File.WriteAllText(next.RawPath!, "raw");
        document = document with { Entries = [document.Entries[0], new("next", "Paire complète", next.JpegPath, next.RawPath!, "", next)] };
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [blocked, good]);
        Assert.False(Assert.Single(plan.Issues).Blocking);
        Assert.Equal(2, plan.Files.Count);
        await new ValidationExecutor(store, new TestTrash(Path.Combine(_folder, "trash"))).ExecuteAsync(plan, document, true);
        Assert.True(File.Exists(first.JpegPath));
        Assert.True(File.Exists(first.RawPath));
        Assert.Equal("edits", File.ReadAllText(sidecar));
        Assert.True(File.Exists(Path.Combine(_folder, "Output", "next.jpg")));
    }
    private static CategoryDefinition Category(string name = "Custom", PhotoFiles move = PhotoFiles.None, PhotoFiles delete = PhotoFiles.None, string? destination = null) =>
        new(Guid.NewGuid().ToString("N"), name, move, delete, destination);
    private SessionDocument Document()
    {
        var jpeg = Path.Combine(_folder, "photo.jpg"); var raw = Path.Combine(_folder, "photo.nef");
        File.WriteAllText(jpeg, "synthetic JPEG bytes"); File.WriteAllText(raw, "opaque RAW bytes");
        return new(_folder, new(false, [".nef"]), [new("photo", "Paire complète", jpeg, raw, "", new(jpeg, raw))], 2, jpeg, false);
    }

    [Fact]
    public async Task UserSettingsAreAtomicAndDoNotOverwriteAnotherInstance()
    {
        var path = Path.Combine(_folder, "settings.json");
        var first = new UserCategorySettingsStore(path); var second = new UserCategorySettingsStore(path);
        Assert.Equal(3, first.Load().Count); second.Load();
        var definition = Category("My category");
        await first.SaveAsync([definition]);
        Assert.Equal(definition, Assert.Single(new UserCategorySettingsStore(path).Load()));
        await Assert.ThrowsAsync<IOException>(() => second.SaveAsync([]));
        Assert.Single(new UserCategorySettingsStore(path).Load());
        await first.SaveAsync([]);
        Assert.Empty(new UserCategorySettingsStore(path).Load());
        Assert.True(File.Exists(path + ".backup"));
        File.WriteAllText(path, "broken settings");
        Assert.ThrowsAny<Exception>(() => new UserCategorySettingsStore(path).Load());
    }

    [Fact]
    public void InvalidNamesOverlapsAndMoreThanNineCategoriesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => CategoryDefinitions.Validate([Category("  ")]));
        Assert.Throws<ArgumentException>(() => CategoryDefinitions.Validate([Category(move: PhotoFiles.Raw, delete: PhotoFiles.Pair)]));
        Assert.Throws<ArgumentException>(() => CategoryDefinitions.Validate(Enumerable.Range(0, 10).Select(_ => Category()).ToArray()));
        CategoryDefinitions.Validate(Enumerable.Range(0, 9).Select(_ => Category()).ToArray());
        CategoryDefinitions.Validate([]);
    }

    [Fact]
    public async Task StableIdentitySurvivesReorderRenameAndRemovalWithoutLosingRating()
    {
        var document = Document(); var path = document.SelectedJpegPath!;
        var a = Category("A"); var b = Category("B");
        using (var store = await SqliteSessionStore.CreateAsync(Project, document))
        {
            await store.SaveDecisionAsync(path, PhotoCategory.Rejected, 5, a.Id);
            await store.ReconcileCategoriesAsync([b, a with { Name = "Renamed" }]);
            var photo = (await store.ReadAsync()).Entries[0].Photo!;
            Assert.Equal((PhotoCategory)2, photo.Category); Assert.Equal(a.Id, photo.CategoryId); Assert.Equal(5, photo.Rating);
            await store.ReconcileCategoriesAsync([b, Category("Replacement")]);
            photo = (await store.ReadAsync()).Entries[0].Photo!;
            Assert.Equal(PhotoCategory.Unclassified, photo.Category); Assert.Null(photo.CategoryId); Assert.Equal(5, photo.Rating);
        }
        using var reopened = await SqliteSessionStore.OpenAsync(Project);
        Assert.Null((await reopened.ReadAsync()).Entries[0].Photo!.CategoryId);
    }

    [Fact]
    public async Task DeletedIdentitiesAreRememberedAcrossSettingsReloadAndUnknownOnesArePreserved()
    {
        var settingsPath = Path.Combine(_folder, "settings.json");
        var preferences = new CategoryPreferences(new UserCategorySettingsStore(settingsPath));
        var custom = Category();
        await preferences.SaveAsync([custom]);
        var document = Document(); var photo = document.Entries[0].Photo!;
        photo.AssignCategory(PhotoCategory.Rejected, custom.Id);
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        await preferences.SaveAsync([]);
        var reloaded = new CategoryPreferences(new UserCategorySettingsStore(settingsPath));
        Assert.Contains(custom.Id, reloaded.RemovedIds);
        await store.ReconcileCategoriesAsync(reloaded.Categories, reloaded.RemovedIds);
        Assert.Null((await store.ReadAsync()).Entries[0].Photo!.CategoryId);
        var unknown = Category("From another profile");
        await store.SaveDecisionAsync(photo.JpegPath, PhotoCategory.Custom9, 3, unknown.Id);
        await store.ReconcileCategoriesAsync(reloaded.Categories, reloaded.RemovedIds);
        document = await store.ReadAsync();
        CategoryDefinitions.Reconcile(document, reloaded.Categories, reloaded.RemovedIds);
        Assert.Equal(PhotoCategory.Unclassified, document.Entries[0].Photo!.Category);
        Assert.Equal(unknown.Id, document.Entries[0].Photo!.CategoryId);
        Assert.Equal(unknown.Id, (await store.ReadAsync()).Entries[0].Photo!.CategoryId);
    }

    [Fact]
    public async Task RealSchemaThreeCatalogGetsIdentityAndACompleteBackup()
    {
        using (var store = await SqliteSessionStore.CreateAsync(Project, Document()))
        { await store.SaveDecisionAsync((await store.ReadAsync()).SelectedJpegPath!, PhotoCategory.BestToEdit, 4); }
        using (var connection = new SqliteConnection($"Data Source={Project};Pooling=False"))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = """
                ALTER TABLE inventory RENAME TO inventory_new;
                CREATE TABLE inventory (ordinal INTEGER PRIMARY KEY,name TEXT NOT NULL,status TEXT NOT NULL,jpeg_paths TEXT NOT NULL,
                    raw_paths TEXT NOT NULL,details TEXT NOT NULL,jpeg_path TEXT COLLATE NOCASE UNIQUE,raw_path TEXT,
                    category INTEGER NOT NULL CHECK(category BETWEEN 0 AND 4),rating INTEGER NOT NULL CHECK(rating BETWEEN 0 AND 5),
                    CHECK(jpeg_path IS NOT NULL OR (raw_path IS NULL AND category=0 AND rating=0)));
                INSERT INTO inventory SELECT ordinal,name,status,jpeg_paths,raw_paths,details,jpeg_path,raw_path,category,rating FROM inventory_new;
                DROP TABLE inventory_new; PRAGMA user_version=3;
                """;
            command.ExecuteNonQuery();
        }
        using var upgraded = await SqliteSessionStore.OpenAsync(Project);
        var photo = (await upgraded.ReadAsync()).Entries[0].Photo!;
        Assert.Equal(CategoryDefinitions.LegacyId(PhotoCategory.BestToEdit), photo.CategoryId); Assert.Equal(4, photo.Rating);
        Assert.Single(Directory.GetFiles(_folder, "*.backup-v3-*.ocproj"));
        await upgraded.SaveDecisionAsync(photo.JpegPath, PhotoCategory.Custom9, 3, Category().Id);
        Assert.Equal(PhotoCategory.Custom9, (await upgraded.ReadAsync()).Entries[0].Photo!.Category);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(0, 2)]
    [InlineData(0, 3)]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    public async Task EveryCompatibleMoveDeleteCombinationPreservesUntouchedCompanions(int move, int delete)
    {
        var document = Document(); var photo = document.Entries[0].Photo!;
        var destination = Path.Combine(_folder, "output");
        var category = Category(move: (PhotoFiles)move, delete: (PhotoFiles)delete, destination: destination);
        photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        var jpgXmp = photo.JpegPath + ".xmp"; var rawXmp = photo.RawPath + ".xmp";
        File.WriteAllText(jpgXmp, "JPEG edits"); File.WriteAllText(rawXmp, "RAW edits");
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category]);
        Assert.Empty(plan.Issues);
        var expected = new[] { PhotoFiles.Jpeg, PhotoFiles.Raw }.Count(component => (((PhotoFiles)move | (PhotoFiles)delete) & component) != 0) * 2;
        Assert.Equal(expected, plan.Files.Count);
        if (expected == 0) { return; }
        var result = await new ValidationExecutor(store, new TestTrash(Path.Combine(_folder, "trash"))).ExecuteAsync(plan, document, true);
        Assert.True(result.Finalized);
        foreach (var (source, component) in new[] { (photo.JpegPath, PhotoFiles.Jpeg), (photo.RawPath!, PhotoFiles.Raw), (jpgXmp, PhotoFiles.Jpeg), (rawXmp, PhotoFiles.Raw) })
        {
            var touched = (((PhotoFiles)move | (PhotoFiles)delete) & component) != 0;
            Assert.Equal(!touched, File.Exists(source));
            if (((PhotoFiles)move & component) != 0) { Assert.True(File.Exists(Path.Combine(destination, Path.GetFileName(source)))); }
        }
        var saved = await store.ReadAsync();
        if (((PhotoFiles)delete & PhotoFiles.Jpeg) == 0)
        { Assert.NotNull(saved.Entries[0].Photo); Assert.Equal(category.Id, saved.Entries[0].Photo!.CategoryId); }
        else if (((PhotoFiles)delete & PhotoFiles.Raw) == 0)
        {
            var remaining = Assert.IsType<LogicalPhoto>(saved.Entries[0].Photo);
            Assert.Equal(((PhotoFiles)move & PhotoFiles.Raw) != 0 ? Path.Combine(destination, Path.GetFileName(photo.RawPath!)) : photo.RawPath, remaining.JpegPath);
            Assert.Null(remaining.RawPath);
        }
        else { Assert.Null(saved.Entries[0].Photo); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedXmpFollowsWholePairButBlocksPartialActions(bool wholePair)
    {
        var document = Document(); var photo = document.Entries[0].Photo!;
        var category = Category(move: wholePair ? PhotoFiles.Pair : PhotoFiles.Jpeg, destination: Path.Combine(_folder, "output"));
        photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        var xmp = Path.ChangeExtension(photo.JpegPath, ".xmp"); File.WriteAllText(xmp, "existing Lightroom adjustments");
        var original = File.ReadAllBytes(xmp);
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category]);
        if (!wholePair) { Assert.Empty(plan.Files); Assert.Contains(plan.Issues, issue => issue.Message.Contains("ambiguë")); Assert.True(File.Exists(xmp)); return; }
        Assert.Equal(3, plan.Files.Count);
        await new ValidationExecutor(store, new TestTrash(Path.Combine(_folder, "trash"))).ExecuteAsync(plan, document, true);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(_folder, "output", "photo.xmp")));
    }

    [Fact]
    public async Task NewSidecarAndForgedPartialPlanAreRejectedBeforeRemoval()
    {
        var document = Document(); var photo = document.Entries[0].Photo!;
        var category = Category(delete: PhotoFiles.Pair); photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category]);
        var executor = new ValidationExecutor(store, new TestTrash(Path.Combine(_folder, "trash")));
        await Assert.ThrowsAsync<InvalidDataException>(() => executor.ExecuteAsync(plan with { Files = plan.Files.Take(1).ToArray() }, document, true));
        File.WriteAllText(Path.ChangeExtension(photo.JpegPath, ".xmp"), "new edits");
        await Assert.ThrowsAsync<IOException>(() => executor.ExecuteAsync(plan, document, true));
        Assert.True(File.Exists(photo.JpegPath)); Assert.True(File.Exists(photo.RawPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubfolderOptionPreservesDistinctPairsAndReportsFlatteningCollisions(bool preserve)
    {
        var entries = new List<InventoryEntry>();
        var category = Category(move: PhotoFiles.Pair, destination: Path.Combine(_folder, "output"));
        foreach (var name in new[] { "A", "B" })
        {
            var directory = Path.Combine(_folder, name); Directory.CreateDirectory(directory);
            var jpeg = Path.Combine(directory, "photo.jpg"); var raw = Path.Combine(directory, "photo.nef");
            File.WriteAllText(jpeg, "synthetic " + name); File.WriteAllText(raw, "opaque " + name);
            File.WriteAllText(Path.ChangeExtension(jpeg, ".xmp"), "edits " + name);
            var photo = new LogicalPhoto(jpeg, raw); photo.AssignCategory(PhotoCategory.Rejected, category.Id);
            entries.Add(new(name, "Paire complète", jpeg, raw, "", photo));
        }
        var document = new SessionDocument(_folder, new(true, [".nef"]), entries, 6, entries[0].Photo!.JpegPath, false);
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category], preserveSubfolders: preserve);
        var executor = new ValidationExecutor(store, new TestTrash(Path.Combine(_folder, "trash")));
        if (!preserve)
        {
            Assert.Contains(plan.Issues, issue => issue.Blocking);
            await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(plan, document, true));
            Assert.All(entries, entry => Assert.True(File.Exists(entry.Photo!.JpegPath)));
            return;
        }
        Assert.Equal(6, plan.Files.Count); Assert.Empty(plan.Issues);
        await executor.ExecuteAsync(plan, document, true);
        Assert.True(File.Exists(Path.Combine(category.Destination!, "A", "photo.xmp")));
        Assert.True(File.Exists(Path.Combine(category.Destination!, "B", "photo.nef")));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task RatingsRoundTripThroughExportAndJournal(bool keep, bool existing)
    {
        var document = Document();
        var photo = document.Entries[0].Photo!;
        var jpeg = JpegXmpRating.Update([255, 216, 255, 218, 0, 2, 1, 255, 217], 2);
        File.WriteAllBytes(photo.JpegPath, jpeg);
        var sidecar = Path.ChangeExtension(photo.RawPath!, ".xmp");
        if (existing) { File.WriteAllBytes(sidecar, XmpRating.Update(null, 3)); }
        var target = Path.Combine(_folder, "output");
        var category = Category(move: PhotoFiles.Pair, destination: target);
        photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        photo.Rating = 5;
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category], keepOriginals: keep, exportRatings: true);
        Assert.Empty(plan.Issues);
        Assert.Equal(2, plan.Files.Count(file => file.OutputHash != null));
        Assert.All(plan.Files, file => Assert.Equal(!keep && file.Source == photo.RawPath, file.DirectMove));
        Assert.False(Directory.Exists(target));
        await store.SaveBatchAsync(plan with { Authorized = true });
        var resumed = (await store.ReadValidationAsync())!;
        var result = await new ValidationExecutor(store, new TestTrash(_folder)).ExecuteAsync(resumed, document, true);
        Assert.True(result.Finalized);
        Assert.All(resumed.Files.Where(file => file.OutputHash != null), file =>
            Assert.Equal(new FileInfo(file.Destination!).Length, file.OutputLength));
        using var exported = File.OpenRead(Path.Combine(target, "photo.jpg"));
        Assert.Equal(5, JpegXmpRating.Read(exported));
        Assert.Equal(5, XmpRating.Read(File.ReadAllBytes(Path.Combine(target, "photo.xmp"))));
        Assert.Equal("opaque RAW bytes", File.ReadAllText(Path.Combine(target, "photo.nef")));
        Assert.Equal(keep, File.Exists(photo.JpegPath));
        Assert.Equal(keep && existing, File.Exists(sidecar));
        if (keep) { Assert.Equal(jpeg, File.ReadAllBytes(photo.JpegPath)); }
        if (keep && existing) { Assert.Equal(3, XmpRating.Read(File.ReadAllBytes(sidecar))); }
    }

    [Fact]
    public async Task InvalidSidecarBlocksRatedExportButUnratedAndDisabledExportsPreserveBytes()
    {
        var document = Document();
        var photo = document.Entries[0].Photo!;
        var category = Category(move: PhotoFiles.Pair, destination: "./output");
        photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        File.WriteAllBytes(photo.JpegPath, [255, 216, 255, 218, 0, 2, 1, 255, 217]);
        File.WriteAllText(Path.ChangeExtension(photo.RawPath!, ".xmp"), "invalid");
        var planner = new ValidationPlanner();
        var unrated = await planner.PlanCategoriesAsync(document, [category], exportRatings: true);
        Assert.Equal(3, unrated.Files.Count);
        Assert.All(unrated.Files, file => Assert.Null(file.OutputHash));
        photo.Rating = 4;
        var disabled = await planner.PlanCategoriesAsync(document, [category], exportRatings: false);
        Assert.Equal(3, disabled.Files.Count);
        Assert.All(disabled.Files, file => Assert.Null(file.OutputHash));
        var blocked = await planner.PlanCategoriesAsync(document, [category], exportRatings: true);
        Assert.Empty(blocked.Files);
        Assert.True(Assert.Single(blocked.Issues).Blocking);
    }

    [Fact]
    public async Task RatingPreferenceDefaultsOnAndPersistsAcrossCategoryChanges()
    {
        var path = Path.Combine(_folder, "settings.json");
        var preferences = new CategoryPreferences(new UserCategorySettingsStore(path));
        Assert.True(preferences.ExportRatings);
        await preferences.SaveAsync([Category()], exportRatings: false);
        await preferences.SaveAsync([Category()]);
        Assert.False(new CategoryPreferences(new UserCategorySettingsStore(path)).ExportRatings);
    }

    [Fact]
    public async Task RatedMoveResumesAfterPublicationAndNeverOverwritesAnExistingSidecar()
    {
        var document = Document();
        var photo = document.Entries[0].Photo!;
        var jpeg = JpegXmpRating.Update([255, 216, 255, 218, 0, 2, 1, 255, 217], 2);
        File.WriteAllBytes(photo.JpegPath, jpeg);
        var target = Directory.CreateDirectory(Path.Combine(_folder, "output")).FullName;
        var category = Category(move: PhotoFiles.Pair, destination: target);
        photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        photo.Rating = 4;
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var planner = new ValidationPlanner();
        var plan = await planner.PlanCategoriesAsync(document, [category], exportRatings: true);
        var sidecar = Path.Combine(target, "photo.xmp");
        File.WriteAllText(sidecar, "external edits");
        var collision = await planner.PlanCategoriesAsync(document, [category], exportRatings: true);
        Assert.True(Assert.Single(collision.Issues).Blocking);
        var executor = new ValidationExecutor(store, new TestTrash(_folder));
        await Assert.ThrowsAsync<IOException>(() => executor.ExecuteAsync(plan, document, true));
        Assert.Equal("external edits", File.ReadAllText(sidecar));
        Assert.Equal(jpeg, File.ReadAllBytes(photo.JpegPath));
        Assert.True(File.Exists(photo.RawPath));
        var pending = (await store.ReadValidationAsync())!;
        Assert.Contains(pending.Files, step => step.Rating == 4 && step.State == FileActionState.Verified);
        File.Move(sidecar, sidecar + ".saved");
        var result = await executor.ExecuteAsync(pending, await store.ReadAsync(), true);
        Assert.True(result.Finalized);
        Assert.Equal(4, XmpRating.Read(File.ReadAllBytes(sidecar)));
        Assert.False(File.Exists(photo.JpegPath));
        Assert.False(File.Exists(photo.RawPath));
    }

    private sealed class TestTrash(string folder) : IPhotoRemoval
    {
        public Task<string> RemoveAsync(PlannedFile file, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Directory.CreateDirectory(folder);
            File.Move(file.Source, Path.Combine(folder, Path.GetFileName(file.Source)), false);
            return Task.FromResult("Synthetic test trash");
        }
    }

    [Fact]
    public async Task InterruptedExportResumesWithConfirmedRulesDespiteLaterPreferenceChanges()
    {
        var document = Document(); var photo = document.Entries[0].Photo!;
        var category = Category(delete: PhotoFiles.Pair); photo.AssignCategory(PhotoCategory.Rejected, category.Id);
        File.WriteAllText(Path.ChangeExtension(photo.JpegPath, ".xmp"), "existing edits");
        using var store = await SqliteSessionStore.CreateAsync(Project, document);
        var plan = await new ValidationPlanner().PlanCategoriesAsync(document, [category]);
        var trash = Path.Combine(_folder, "trash");
        await Assert.ThrowsAsync<IOException>(() => new ValidationExecutor(store, new InterruptedTrash(trash)).ExecuteAsync(plan, document, true));
        var changed = category with { Delete = PhotoFiles.None, Move = PhotoFiles.Pair, Destination = Path.Combine(_folder, "new-destination") };
        var settings = new CategoryPreferences(); await settings.SaveAsync([changed]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReconcileCategoriesAsync([changed]));
        var pending = (await store.ReadValidationAsync())!;
        Assert.Equal(PhotoFiles.Pair, pending.Categories![0].Delete);
        await new ValidationExecutor(store, new TestTrash(trash)).ExecuteAsync(pending, await store.ReadAsync(), true);
        Assert.Equal(3, Directory.GetFiles(trash).Length);
        Assert.False(Directory.Exists(changed.Destination));
    }

    private sealed class InterruptedTrash(string folder) : IPhotoRemoval
    {
        public async Task<string> RemoveAsync(PlannedFile file, CancellationToken token)
        {
            await new TestTrash(folder).RemoveAsync(file, token);
            throw new IOException("Injected interruption after removal");
        }
    }
    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
