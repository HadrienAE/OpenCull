using OpenCull.Core;
using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore
{
    private static void InsertInventory(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<InventoryEntry> entries)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO inventory VALUES($ordinal,$name,$status,$jpegs,$raws,$details,$jpeg,$raw,$category,$rating,$id,$folder);";
        var ordinal = command.Parameters.Add("$ordinal", SqliteType.Integer);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        var status = command.Parameters.Add("$status", SqliteType.Text);
        var jpegs = command.Parameters.Add("$jpegs", SqliteType.Text);
        var raws = command.Parameters.Add("$raws", SqliteType.Text);
        var details = command.Parameters.Add("$details", SqliteType.Text);
        var jpeg = command.Parameters.Add("$jpeg", SqliteType.Text);
        var raw = command.Parameters.Add("$raw", SqliteType.Text);
        var category = command.Parameters.Add("$category", SqliteType.Integer);
        var rating = command.Parameters.Add("$rating", SqliteType.Integer);
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var folder = command.Parameters.Add("$folder", SqliteType.Text);
        // Reuse a prepared statement and its parameters inside the existing atomic transaction.
        command.Prepare();
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            ordinal.Value = index;
            folder.Value = (object?)entry.SourceFolder ?? DBNull.Value;
            name.Value = (object?)entry.Name ?? DBNull.Value;
            status.Value = (object?)entry.Status ?? DBNull.Value;
            jpegs.Value = (object?)entry.JpegPaths ?? DBNull.Value;
            raws.Value = (object?)entry.RawPaths ?? DBNull.Value;
            details.Value = (object?)entry.Details ?? DBNull.Value;
            jpeg.Value = (object?)entry.Photo?.JpegPath ?? DBNull.Value;
            raw.Value = (object?)entry.Photo?.RawPath ?? DBNull.Value;
            category.Value = (int)(entry.Photo?.Category ?? PhotoCategory.Unclassified);
            rating.Value = entry.Photo?.Rating ?? 0;
            id.Value = (object?)entry.Photo?.CategoryId ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
        Execute(connection, transaction, "INSERT INTO project_state VALUES('raw-stamps',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", System.Text.Json.JsonSerializer.Serialize(entries.Select(entry => entry.CompanionStamp))));
        // Ordinals survive renames and deletions. A full inventory rewrite replaces both lists atomically.
        Execute(connection, transaction, "INSERT INTO project_state VALUES('jpeg-hashes',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", System.Text.Json.JsonSerializer.Serialize(entries.Select(entry => entry.JpegHash))));
    }
}
