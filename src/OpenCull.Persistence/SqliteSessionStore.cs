using System.Text.Json;
using OpenCull.Core;
using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

/// <summary>A single-project, serialized transactional writer. Never opens photo files.</summary>
public sealed partial class SqliteSessionStore : IDisposable
{
    private const long ApplicationId = 0x43554C4C;
    private const long SchemaVersion = 5;
    private readonly FileStream _lease;
    private readonly SemaphoreSlim _gate = new(1);
    private bool _disposed;

    private SqliteSessionStore(string path)
    {
        ProjectPath = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".ocproj", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(UiText.Get("Choisissez un fichier de projet .ocproj, jamais une photo."), nameof(path));
        }

        // An OS-held lease prevents two OpenCull windows from editing the same project.
        _lease = new FileStream(ProjectPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public string ProjectPath { get; }

    public static string? ReadCoverPath(string path) => ReadCoverPath(path, SqliteOpenMode.ReadOnly);

    // A hot rollback journal needs a writable connection after an interrupted transaction.
    public static string? ReadInterruptedDraftCover(string path) => ReadCoverPath(path, SqliteOpenMode.ReadWrite);

    private static string? ReadCoverPath(string path, SqliteOpenMode mode)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 1
        }.ToString());
        connection.Open();
        ValidateHeader(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT jpeg_path FROM inventory WHERE jpeg_path IS NOT NULL ORDER BY ordinal LIMIT 1;";
        return command.ExecuteScalar() as string;
    }

    public static Task<SqliteSessionStore> CreateAsync(string path, SessionDocument document) => Task.Run(() =>
    {
        ValidateDocument(document);
        var store = new SqliteSessionStore(path);
        try
        {
            // Reserve without truncation. An existing file is never overwritten.
            using (new FileStream(store.ProjectPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            using var connection = store.Connect();
            using var transaction = connection.BeginTransaction();
            Execute(connection, transaction, $"""
                PRAGMA application_id={ApplicationId};
                PRAGMA user_version={SchemaVersion};
                CREATE TABLE session (
                    id INTEGER PRIMARY KEY CHECK(id=1),
                    root_folder TEXT NOT NULL,
                    recursive INTEGER NOT NULL CHECK(recursive IN (0,1)),
                    raw_extensions TEXT NOT NULL,
                    files_examined INTEGER NOT NULL CHECK(files_examined>=0),
                    selected_jpeg TEXT,
                    native_size INTEGER NOT NULL CHECK(native_size IN (0,1))
                );
                CREATE TABLE inventory (
                    ordinal INTEGER PRIMARY KEY,
                    name TEXT NOT NULL,
                    status TEXT NOT NULL,
                    jpeg_paths TEXT NOT NULL,
                    raw_paths TEXT NOT NULL,
                    details TEXT NOT NULL,
                    jpeg_path TEXT COLLATE NOCASE UNIQUE,
                    raw_path TEXT,
                    category INTEGER NOT NULL CHECK(category BETWEEN 0 AND 9),
                    rating INTEGER NOT NULL CHECK(rating BETWEEN 0 AND 5),
                    category_id TEXT,
                    source_folder TEXT,
                    CHECK(jpeg_path IS NOT NULL OR (raw_path IS NULL AND category=0 AND rating=0))
                );
                CREATE TABLE project_state (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                """);
            Execute(connection, transaction, """
                INSERT INTO session VALUES(1,$folder,$recursive,$extensions,$files,$selected,$native);
                """,
                ("$folder", document.RootFolder), ("$recursive", document.Options.Recursive ? 1 : 0),
                ("$extensions", JsonSerializer.Serialize(document.Options.RawExtensions)),
                ("$files", document.FilesExamined), ("$selected", document.SelectedJpegPath),
                ("$native", document.NativeSize ? 1 : 0));

            WriteFolders(connection, transaction, document);
            WriteValidatedPhotos(connection, transaction, document);
            InsertInventory(connection, transaction, document.Entries);

            transaction.Commit();
            return store;
        }
        catch
        {
            // A failed new project is retained for diagnosis; no existing file is removed.
            store.Dispose();
            throw;
        }
    });

    public static Task<SqliteSessionStore> OpenAsync(string path) => Task.Run(() =>
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(UiText.Get("Le fichier de projet est introuvable."), path);
        }

        var store = new SqliteSessionStore(path);
        try
        {
            using var connection = store.Connect();
            ValidateHeader(connection);
            UpgradeSchema(connection, store.ProjectPath);
            _ = ReadDocument(connection);
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    });

    public Task<SessionDocument> ReadAsync() => RunAsync(connection => ReadDocument(connection));

    public Task SaveDecisionAsync(string jpegPath, PhotoCategory category, int rating, string? categoryId = null)
    {
        // Validate before entering the write queue; constraints also enforce these in SQLite.
        _ = new LogicalPhoto(jpegPath) { Category = category, Rating = rating };
        if (categoryId is not null && !Guid.TryParseExact(categoryId, "N", out _)) { throw new ArgumentException(UiText.Get("Identifiant de catégorie invalide.")); }
        return RunAsync(connection =>
        {
            EnsureNoActiveValidation(connection);
            EnsureNotValidated(connection, jpegPath);
            using var transaction = connection.BeginTransaction();
            var changed = Execute(connection, transaction,
                "UPDATE inventory SET category=$category, rating=$rating,category_id=$id WHERE jpeg_path=$path;",
                ("$category", (int)category), ("$rating", rating), ("$path", jpegPath),
                ("$id", categoryId ?? (category == PhotoCategory.Unclassified ? null : CategoryDefinitions.LegacyId(category))));
            if (changed != 1)
            {
                throw new InvalidOperationException(UiText.Get("Cette photo n'appartient pas au projet."));
            }

            transaction.Commit();
            return true;
        });
    }

    public Task SaveProgressAsync(string? selectedJpegPath, bool nativeSize) => RunAsync(connection =>
    {
        using var transaction = connection.BeginTransaction();
        if (selectedJpegPath is not null)
        {
            using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = "SELECT COUNT(*) FROM inventory WHERE jpeg_path=$path;";
            check.Parameters.AddWithValue("$path", selectedJpegPath);
            if ((long)check.ExecuteScalar()! != 1)
            {
                throw new InvalidOperationException(UiText.Get("La sélection n'appartient pas au projet."));
            }
        }

        Execute(connection, transaction, "UPDATE session SET selected_jpeg=$path, native_size=$native WHERE id=1;",
            ("$path", selectedJpegPath), ("$native", nativeSize ? 1 : 0));
        transaction.Commit();
        return true;
    });

    private async Task<T> RunAsync<T>(Func<SqliteConnection, T> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await Task.Run(() =>
            {
                using var connection = Connect();
                ValidateHeader(connection);
                return action(connection);
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ProjectPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 3,
        }.ToString());
        try
        {
            connection.Open();
            // FULL durability; default rollback journal, no persistent WAL/SHM companions.
            Execute(connection, null, "PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void ValidateHeader(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA application_id;";
        if ((long)command.ExecuteScalar()! != ApplicationId)
        {
            throw new InvalidDataException(UiText.Get("Ce fichier n'est pas un projet OpenCull."));
        }

        command.CommandText = "PRAGMA user_version;";
        var version = (long)command.ExecuteScalar()!;
        if (version is < 1 or > SchemaVersion)
        {
            throw new InvalidDataException(UiText.Get("Version de projet non prise en charge. Le fichier n'a pas été migré."));
        }
    }

    private static void UpgradeSchema(SqliteConnection connection, string path)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        var version = (long)command.ExecuteScalar()!;
        if (version == SchemaVersion) { return; }
        // Preserve the original before changing the inventory schema.
        File.Copy(path, path + $".backup-v{version}-{Guid.NewGuid():N}.ocproj", overwrite: false);
        using var transaction = connection.BeginTransaction();
        if (version == 1) { Execute(connection, transaction, "CREATE TABLE project_state (key TEXT PRIMARY KEY, value TEXT NOT NULL);"); }
        UpgradeCategories(connection, transaction);
        Execute(connection, transaction, "ALTER TABLE inventory ADD COLUMN source_folder TEXT;");
        Execute(connection, transaction, $"PRAGMA user_version={SchemaVersion};");
        transaction.Commit();
    }

    private static SessionDocument ReadDocument(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT root_folder,recursive,raw_extensions,files_examined,selected_jpeg,native_size FROM session WHERE id=1;";
        string root;
        InventoryOptions options;
        int files;
        string? selected;
        bool native;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                throw new InvalidDataException(UiText.Get("Session manquante."));
            }

            root = reader.GetString(0);
            options = new(reader.GetBoolean(1), JsonSerializer.Deserialize<string[]>(reader.GetString(2))
                ?? throw new InvalidDataException(UiText.Get("Extensions RAW manquantes.")));
            files = reader.GetInt32(3);
            selected = reader.IsDBNull(4) ? null : reader.GetString(4);
            native = reader.GetBoolean(5);
        }

        var stamps = ReadState<RawFileStamp?[]>(connection, "raw-stamps", transaction) ?? [];
        var hashes = ReadState<string?[]>(connection, "jpeg-hashes", transaction) ?? [];
        command.CommandText = "SELECT name,status,jpeg_paths,raw_paths,details,jpeg_path,raw_path,category,rating,category_id,source_folder,ordinal FROM inventory ORDER BY ordinal;";
        var entries = new List<InventoryEntry>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                LogicalPhoto? photo = null;
                if (!reader.IsDBNull(5))
                {
                    photo = new LogicalPhoto(reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6))
                    {
                        Category = (PhotoCategory)reader.GetInt32(7),
                        Rating = reader.GetInt32(8),
                    };
                    photo.AssignCategory(photo.Category, reader.IsDBNull(9) ? photo.CategoryId : reader.GetString(9));
                }

                entries.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), photo)
                {
                    SourceFolder = reader.IsDBNull(10) ? root : reader.GetString(10),
                    CompanionStamp = photo?.RawPath is null ? null : stamps.ElementAtOrDefault(reader.GetInt32(11)),
                    JpegHash = photo is null ? null : hashes.ElementAtOrDefault(reader.GetInt32(11))
                });
            }
        }

        var document = new SessionDocument(root, options, entries, files, selected, native)
        {
            Folders = ReadState<ImportFolder[]>(connection, "import-folders", transaction) ?? [new(root, options.Recursive, files)],
            ExcludedOriginals = ReadState<string[]>(connection, "excluded-originals", transaction) ?? [],
            ValidatedPhotos = ReadState<string[]>(connection, "validated-photos", transaction) ?? [],
        };
        ValidateDocument(document);
        transaction.Commit();
        return document;
    }

    private static void ValidateDocument(SessionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(document.RootFolder);
        if (document.FilesExamined < 0 || document.Options.RawExtensions is null)
        {
            throw new InvalidDataException(UiText.Get("Options de session invalides."));
        }

        ImportFolder.Validate(document.Folders);
        var roots = document.Folders.Select(folder => folder.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Entries)
        {
            if (!roots.Contains(entry.SourceFolder ?? document.RootFolder))
            { throw new InvalidDataException(UiText.Get("Dossier d’origine inconnu dans le catalogue.")); }
            if (entry.Photo is { } photo && !paths.Add(photo.JpegPath))
            {
                throw new InvalidDataException(UiText.Get("Plusieurs photos ont le même chemin JPEG."));
            }
        }

        if (document.SelectedJpegPath is not null && !paths.Contains(document.SelectedJpegPath))
        {
            throw new InvalidDataException(UiText.Get("La dernière photo sélectionnée n'appartient pas au projet."));
        }
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            if (!_disposed)
            {
                _disposed = true;
                _lease.Dispose();
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
