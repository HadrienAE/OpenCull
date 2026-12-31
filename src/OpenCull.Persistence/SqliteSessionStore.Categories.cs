using OpenCull.Core;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore
{
    private static void UpgradeCategories(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var columns = connection.CreateCommand();
        columns.Transaction = transaction;
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('inventory') WHERE name='category_id';";
        if ((long)columns.ExecuteScalar()! != 0) { return; }
        Execute(connection, transaction, """
            ALTER TABLE inventory RENAME TO inventory_legacy;
            CREATE TABLE inventory (
                ordinal INTEGER PRIMARY KEY, name TEXT NOT NULL, status TEXT NOT NULL,
                jpeg_paths TEXT NOT NULL, raw_paths TEXT NOT NULL, details TEXT NOT NULL,
                jpeg_path TEXT COLLATE NOCASE UNIQUE, raw_path TEXT,
                category INTEGER NOT NULL CHECK(category BETWEEN 0 AND 9),
                rating INTEGER NOT NULL CHECK(rating BETWEEN 0 AND 5), category_id TEXT,
                CHECK(jpeg_path IS NOT NULL OR (raw_path IS NULL AND category=0 AND rating=0))
            );
            INSERT INTO inventory SELECT *, CASE WHEN category=0 THEN NULL
                ELSE printf('0000000000000000000000000000000%d',category) END FROM inventory_legacy;
            DROP TABLE inventory_legacy;
            """);
    }

    public Task<CategoryDefinition[]?> ReadCategoriesAsync() => ReadStateAsync<CategoryDefinition[]>("project-categories");

    public async Task<bool> ReadKeepOriginalsAsync() => await ReadStateAsync<bool?>("keep-originals").ConfigureAwait(false) ?? true;

    public Task ReconcileCategoriesAsync(IReadOnlyList<CategoryDefinition> categories, IReadOnlySet<string>? removedIds = null, bool? keepOriginals = null)
    {
        CategoryDefinitions.Validate(categories, checkDestinations: false);
        var snapshot = categories.ToArray();
        return RunAsync(connection =>
        {
            EnsureNoActiveValidation(connection);
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var placeholders = snapshot.Select((_, index) => "$id" + index).ToArray();
            for (var index = 0; index < snapshot.Length; index++) { command.Parameters.AddWithValue(placeholders[index], snapshot[index].Id); }
            command.CommandText = snapshot.Length == 0
                ? "UPDATE inventory SET category=0,category_id=NULL WHERE category!=0 OR category_id IS NOT NULL;"
                : $"UPDATE inventory SET category=0,category_id=NULL WHERE (category!=0 OR category_id IS NOT NULL) AND (category_id IS NULL OR category_id NOT IN ({string.Join(',', placeholders)}));";
            if (removedIds is null) { command.ExecuteNonQuery(); }
            else
            {
                foreach (var id in removedIds)
                {
                    Execute(connection, transaction, "UPDATE inventory SET category=0,category_id=NULL WHERE category_id=$id;", ("$id", id));
                }
            }
            for (var index = 0; index < snapshot.Length; index++)
            {
                Execute(connection, transaction, "UPDATE inventory SET category=$code WHERE category_id=$id AND category!=$code;",
                    ("$code", index + 1), ("$id", snapshot[index].Id));
            }
            Execute(connection, transaction, "INSERT INTO project_state VALUES('project-categories',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
                ("$value", JsonSerializer.Serialize(snapshot)));
            if (keepOriginals.HasValue)
            {
                Execute(connection, transaction, "INSERT INTO project_state VALUES('keep-originals',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
                    ("$value", JsonSerializer.Serialize(keepOriginals.Value)));
            }
            transaction.Commit();
            return true;
        });
    }
}
