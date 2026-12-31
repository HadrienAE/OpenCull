using System.Text.Json;
using OpenCull.Core;
using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore
{
    public Task ReplaceInventoryAsync(SessionDocument document, IReadOnlyList<PhotoGroup> groups, string expectedSignature) => RunAsync(connection =>
    {
        EnsureNoActiveValidation(connection);
        var previous = ReadDocument(connection);
        if (ValidationPaths.Signature(previous) != expectedSignature)
        { throw new IOException(UiText.Get("Le projet a changé pendant le rafraîchissement.")); }
        ValidateDocument(document);
        PhotoGrouping.Validate(groups, document.Entries.Where(entry => entry.Photo is not null).Select(entry => entry.Photo!.JpegPath).ToHashSet(StringComparer.OrdinalIgnoreCase));
        using var transaction = connection.BeginTransaction();
        WriteInventory(connection, transaction, document, groups);
        WriteFolders(connection, transaction, document);
        WriteValidatedPhotos(connection, transaction, document);
        transaction.Commit();
        return true;
    });

    private static void WriteValidatedPhotos(SqliteConnection connection, SqliteTransaction transaction, SessionDocument document)
    {
        Execute(connection, transaction, "INSERT INTO project_state VALUES('validated-photos',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(document.ValidatedPhotos)));
        WriteExcludedOriginals(connection, transaction, document.ExcludedOriginals);
    }

    private static void WriteExcludedOriginals(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<string> paths)
    {
        Execute(connection, transaction, "INSERT INTO project_state VALUES('excluded-originals',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(paths)));
    }

    private static void WriteFolders(SqliteConnection connection, SqliteTransaction transaction, SessionDocument document)
    {
        Execute(connection, transaction, "UPDATE session SET root_folder=$root,recursive=$recursive WHERE id=1;",
            ("$root", document.RootFolder), ("$recursive", document.Options.Recursive ? 1 : 0));
        Execute(connection, transaction, "INSERT INTO project_state VALUES('import-folders',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(document.Folders)));
    }

    private static void WriteInventory(SqliteConnection connection, SqliteTransaction transaction, SessionDocument document, IReadOnlyList<PhotoGroup> groups)
    {
        Execute(connection, transaction, "DELETE FROM inventory;");
        InsertInventory(connection, transaction, document.Entries);
        Execute(connection, transaction, "UPDATE session SET files_examined=$files,selected_jpeg=$selected,native_size=$native WHERE id=1;",
            ("$files", document.FilesExamined), ("$selected", document.SelectedJpegPath), ("$native", document.NativeSize ? 1 : 0));
        Execute(connection, transaction, "INSERT INTO project_state VALUES('groups',$value) ON CONFLICT(key) DO UPDATE SET value=$value;", ("$value", JsonSerializer.Serialize(groups)));
    }
}
