using System.IO;
using OpenCull.Core;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;

namespace OpenCull.Core.Tests;

public sealed class SqliteSessionStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"OpenCullSession-{Guid.NewGuid()}");
    private string ProjectPath => Path.Combine(_folder, "session.ocproj");

    public SqliteSessionStoreTests() => Directory.CreateDirectory(_folder);

    [Theory]
    [InlineData(".ocproj")]
    [InlineData(".OCPROJ")]
    public async Task OpenCullProjectExtensionRoundTrips(string extension)
    {
        var path = Path.Combine(_folder, "new-project" + extension);
        using (var store = await SqliteSessionStore.CreateAsync(path, Document()))
        { await store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), PhotoCategory.BestToEdit, 4); }
        using var reopened = await SqliteSessionStore.OpenAsync(path);
        Assert.Equal(4, (await reopened.ReadAsync()).Entries[0].Photo!.Rating);
    }

    [Theory]
    [InlineData(".culling")]
    [InlineData(".jpg")]
    public async Task UnsupportedExtensionsAreRejectedWithoutTouchingExistingFiles(string extension)
    {
        var path = Path.Combine(_folder, "untouched" + extension);
        var bytes = new byte[] { 1, 2, 3, 4 };
        await File.WriteAllBytesAsync(path, bytes);
        await Assert.ThrowsAsync<ArgumentException>(() => SqliteSessionStore.OpenAsync(path));
        await Assert.ThrowsAsync<ArgumentException>(() => SqliteSessionStore.CreateAsync(path, Document()));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(path + ".lock"));
    }

    [Fact]
    public async Task ReopensInventoryDecisionsOptionsAndProgressWithoutPhotoAccess()
    {
        var original = Document();
        using (var store = await SqliteSessionStore.CreateAsync(ProjectPath, original))
        {
            await store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), PhotoCategory.BestToEdit, 5);
            await store.SaveProgressAsync(Path.Combine(FictionalRoot, "B.jpg"), true);
        }

        using var reopened = await SqliteSessionStore.OpenAsync(ProjectPath);
        var restored = await reopened.ReadAsync();
        Assert.Equal(original.RootFolder, restored.RootFolder);
        Assert.Equal(original.Options.Recursive, restored.Options.Recursive);
        Assert.Equal(original.Options.RawExtensions, restored.Options.RawExtensions);
        Assert.Equal(original.FilesExamined, restored.FilesExamined);
        Assert.Equal(Path.Combine(FictionalRoot, "B.jpg"), restored.SelectedJpegPath);
        Assert.True(restored.NativeSize);
        Assert.Equal(4, restored.Entries.Count);
        for (var index = 0; index < original.Entries.Count; index++)
        {
            var before = original.Entries[index];
            var after = restored.Entries[index];
            Assert.Equal(before.Name, after.Name);
            Assert.Equal(before.Status, after.Status);
            Assert.Equal(before.JpegPaths, after.JpegPaths);
            Assert.Equal(before.RawPaths, after.RawPaths);
            Assert.Equal(before.Details, after.Details);
            Assert.Equal(before.Photo?.JpegPath, after.Photo?.JpegPath);
            Assert.Equal(before.Photo?.RawPath, after.Photo?.RawPath);
        }

        Assert.Equal(PhotoCategory.BestToEdit, restored.Entries[0].Photo!.Category);
        Assert.Equal(5, restored.Entries[0].Photo!.Rating);
        Assert.Equal(PhotoCategory.Unclassified, restored.Entries[1].Photo!.Category);
        Assert.Null(restored.Entries[2].Photo);
    }

    [Fact]
    public async Task UnknownPhotoNeverChangesExistingDecisionsOrProgress()
    {
        using var store = await SqliteSessionStore.CreateAsync(ProjectPath, Document());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SaveDecisionAsync("missing.jpg", PhotoCategory.Rejected, 3));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveProgressAsync("missing.jpg", true));
        var restored = await store.ReadAsync();
        Assert.Equal(0, restored.Entries[0].Photo!.Rating);
        Assert.Equal(Path.Combine(FictionalRoot, "A.jpg"), restored.SelectedJpegPath);
        Assert.False(restored.NativeSize);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(10, 0)]
    [InlineData(1, -1)]
    [InlineData(1, 6)]
    public async Task InvalidDecisionIsRejectedWithoutChangingDatabase(int category, int rating)
    {
        using var store = await SqliteSessionStore.CreateAsync(ProjectPath, Document());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), (PhotoCategory)category, rating));
        Assert.Equal(PhotoCategory.Unclassified, (await store.ReadAsync()).Entries[0].Photo!.Category);
    }

    [Fact]
    public async Task FailedDecisionTransactionRollsBackCategoryAndRating()
    {
        using var store = await SqliteSessionStore.CreateAsync(ProjectPath, Document());
        await store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), PhotoCategory.GoodToEdit, 2);
        Execute("""
            CREATE TRIGGER fail_decision AFTER UPDATE ON inventory
            BEGIN SELECT RAISE(ABORT,'injected write failure'); END;
            """);
        await Assert.ThrowsAsync<SqliteException>(() =>
            store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), PhotoCategory.Rejected, 5));
        var restored = await store.ReadAsync();
        Assert.Equal(PhotoCategory.GoodToEdit, restored.Entries[0].Photo!.Category);
        Assert.Equal(2, restored.Entries[0].Photo!.Rating);
        Execute("DROP TRIGGER fail_decision;");
        await store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), PhotoCategory.Rejected, 5);
        Assert.Equal(5, (await store.ReadAsync()).Entries[0].Photo!.Rating);
    }

    [Fact]
    public async Task FailedProgressTransactionRollsBackBothFields()
    {
        using var store = await SqliteSessionStore.CreateAsync(ProjectPath, Document());
        Execute("""
            CREATE TRIGGER fail_progress AFTER UPDATE ON session
            BEGIN SELECT RAISE(ABORT,'injected progress failure'); END;
            """);
        await Assert.ThrowsAsync<SqliteException>(() => store.SaveProgressAsync(Path.Combine(FictionalRoot, "B.jpg"), true));
        var restored = await store.ReadAsync();
        Assert.Equal(Path.Combine(FictionalRoot, "A.jpg"), restored.SelectedJpegPath);
        Assert.False(restored.NativeSize);
    }

    [Fact]
    public async Task AbandonedTransactionDoesNotReplaceLastCommittedValues()
    {
        using (var store = await SqliteSessionStore.CreateAsync(ProjectPath, Document()))
        {
            await store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), PhotoCategory.JpegOnly, 4);
        }

        using (var connection = Connect())
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE inventory SET category=1,rating=0 WHERE jpeg_path IS NOT NULL;";
            command.ExecuteNonQuery();
            // Disposal without COMMIT deliberately abandons the interrupted unit of work.
        }

        using var reopened = await SqliteSessionStore.OpenAsync(ProjectPath);
        var photo = (await reopened.ReadAsync()).Entries[0].Photo!;
        Assert.Equal(PhotoCategory.JpegOnly, photo.Category);
        Assert.Equal(4, photo.Rating);
    }

    [Fact]
    public async Task ExistingFileIsNeverTruncatedByCreate()
    {
        File.WriteAllText(ProjectPath, "existing content");
        var before = File.ReadAllBytes(ProjectPath);
        await Assert.ThrowsAsync<IOException>(() => SqliteSessionStore.CreateAsync(ProjectPath, Document()));
        Assert.Equal(before, File.ReadAllBytes(ProjectPath));
    }

    [Fact]
    public async Task RejectsUnrelatedCorruptAndFutureProjectsWithoutChangingThem()
    {
        File.WriteAllText(ProjectPath, "not SQLite");
        var corrupt = File.ReadAllBytes(ProjectPath);
        await Assert.ThrowsAsync<SqliteException>(() => SqliteSessionStore.OpenAsync(ProjectPath));
        Assert.Equal(corrupt, File.ReadAllBytes(ProjectPath));
        File.Delete(ProjectPath);

        using (var connection = Connect(create: true))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unrelated(id INTEGER);";
            command.ExecuteNonQuery();
        }

        var unrelated = File.ReadAllBytes(ProjectPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => SqliteSessionStore.OpenAsync(ProjectPath));
        Assert.Equal(unrelated, File.ReadAllBytes(ProjectPath));
        File.Delete(ProjectPath);

        using (await SqliteSessionStore.CreateAsync(ProjectPath, Document())) { }
        Execute("PRAGMA user_version=99;");
        var future = File.ReadAllBytes(ProjectPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => SqliteSessionStore.OpenAsync(ProjectPath));
        Assert.Equal(future, File.ReadAllBytes(ProjectPath));
    }

    [Fact]
    public async Task SecondEditorIsRejectedAndLeaseIsReleasedOnDispose()
    {
        using (var store = await SqliteSessionStore.CreateAsync(ProjectPath, Document()))
        {
            await Assert.ThrowsAsync<IOException>(() => SqliteSessionStore.OpenAsync(ProjectPath));
            await store.SaveDecisionAsync(Path.Combine(FictionalRoot, "A.jpg"), PhotoCategory.Rejected, 0);
        }

        using var reopened = await SqliteSessionStore.OpenAsync(ProjectPath);
        Assert.Equal(PhotoCategory.Rejected, (await reopened.ReadAsync()).Entries[0].Photo!.Category);
    }

    [Fact]
    public async Task ConcurrentRequestsPreserveIndependentPhotos()
    {
        var entries = Enumerable.Range(0, 20).Select(index =>
            Entry($"{index}.jpg", new LogicalPhoto($"fictional/{index}.jpg"))).ToArray();
        var document = Document() with { Entries = entries, SelectedJpegPath = null };
        using var store = await SqliteSessionStore.CreateAsync(ProjectPath, document);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(index =>
            store.SaveDecisionAsync($"fictional/{index}.jpg", (PhotoCategory)(index % 5), index % 6)));
        var restored = await store.ReadAsync();
        for (var index = 0; index < 20; index++)
        {
            Assert.Equal((PhotoCategory)(index % 5), restored.Entries[index].Photo!.Category);
            Assert.Equal(index % 6, restored.Entries[index].Photo!.Rating);
        }

        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", command.ExecuteScalar());
        command.CommandText = "SELECT sqlite_version();";
        Assert.True(Version.Parse((string)command.ExecuteScalar()!) >= new Version(3, 50, 2));
    }

    [Fact]
    public async Task CreationFailureDoesNotLeavePartialSchema()
    {
        var document = Document();
        document = document with { Entries = [document.Entries[0] with { Name = null! }] };
        await Assert.ThrowsAsync<SqliteException>(() => SqliteSessionStore.CreateAsync(ProjectPath, document));
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table';";
        Assert.Equal(0L, command.ExecuteScalar());
        command.CommandText = "PRAGMA user_version;";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public async Task ParameterizedPathsAndNullSelectionRoundTrip()
    {
        var path = "fictional/O'Brien; é.jpg";
        var document = Document() with
        {
            Entries = [Entry(path, new LogicalPhoto(path))],
            SelectedJpegPath = null,
        };
        using var store = await SqliteSessionStore.CreateAsync(ProjectPath, document);
        await store.SaveDecisionAsync(path, PhotoCategory.BestToEdit, 5);
        await store.SaveProgressAsync(null, true);
        var restored = await store.ReadAsync();
        Assert.Equal(path, Assert.Single(restored.Entries).Photo!.JpegPath);
        Assert.Equal(5, restored.Entries[0].Photo!.Rating);
        Assert.Null(restored.SelectedJpegPath);
        Assert.True(restored.NativeSize);
    }

    [Fact]
    public async Task MissingProjectIsNotCreatedAndDuplicatePathsAreRejected()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => SqliteSessionStore.OpenAsync(ProjectPath));
        Assert.False(File.Exists(ProjectPath));
        var document = Document();
        document = document with { Entries = [document.Entries[0], document.Entries[0]] };
        await Assert.ThrowsAsync<InvalidDataException>(() => SqliteSessionStore.CreateAsync(ProjectPath, document));
        Assert.False(File.Exists(ProjectPath));
    }

    [Fact]
    public async Task DecisionsNeverModifySourceOrSidecarFiles()
    {
        var jpeg = Path.Combine(_folder, "test.jpg");
        var raw = Path.Combine(_folder, "test.nef");
        var sidecar = Path.Combine(_folder, "test.xmp");
        foreach (var path in new[] { jpeg, raw, sidecar })
        {
            File.WriteAllText(path, "fictional untouched data");
        }

        var original = new[] { jpeg, raw, sidecar }.ToDictionary(path => path, File.ReadAllBytes);
        var document = Document() with { Entries = [Entry("test", new LogicalPhoto(jpeg, raw))], SelectedJpegPath = jpeg };
        using var store = await SqliteSessionStore.CreateAsync(ProjectPath, document);
        await store.SaveDecisionAsync(jpeg, PhotoCategory.Rejected, 5);
        foreach (var (path, bytes) in original)
        {
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }

    private static string FictionalRoot => Path.Combine(Path.GetTempPath(), "OpenCull-NonexistentFixture");

    private static SessionDocument Document() => new(FictionalRoot,
        new(true, [".nef", ".cr3"]),
        [
            Entry("A", new(Path.Combine(FictionalRoot, "A.jpg"), Path.Combine(FictionalRoot, "A.nef"))),
            Entry("B", new(Path.Combine(FictionalRoot, "B.jpg"))),
            new("orphan", "RAW isolé", "", Path.Combine(FictionalRoot, "orphan.nef"), "Opaque.", null),
            new("ambiguous", "Appairage ambigu", "a.jpg | a.jpeg", "a.nef", "Deux JPEG.", null),
        ], 7, Path.Combine(FictionalRoot, "A.jpg"), false);

    private static InventoryEntry Entry(string name, LogicalPhoto photo) =>
        new(name, photo.RawPath is null ? "JPEG isolé" : "Paire complète",
            photo.JpegPath, photo.RawPath ?? "", "32 × 16", photo);

    private SqliteConnection Connect(bool create = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ProjectPath,
            Pooling = false,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
        }.ToString());
        connection.Open();
        return connection;
    }

    private void Execute(string sql)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
