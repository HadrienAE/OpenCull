using System.Text.Json;
using OpenCull.Core;
using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore
{
    private Task<T?> ReadStateAsync<T>(string key) => RunAsync(connection => ReadState<T>(connection, key));

    public async Task<IReadOnlyList<PhotoGroup>> ReadGroupsAsync() =>
        await ReadStateAsync<PhotoGroup[]>("groups").ConfigureAwait(false) ?? [];

    public async Task<GroupingLevel> ReadGroupingLevelAsync() =>
        await ReadStateAsync<GroupingLevel?>("groupingLevel").ConfigureAwait(false) ?? GroupingLevel.High;

    public Task SaveGroupsAsync(IReadOnlyList<PhotoGroup> groups, GroupingLevel? level = null) => RunAsync(connection =>
    {
        EnsureNoActiveValidation(connection);
        var validPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT jpeg_path FROM inventory WHERE jpeg_path IS NOT NULL;";
            using var reader = command.ExecuteReader();
            while (reader.Read()) { validPaths.Add(reader.GetString(0)); }
        }

        PhotoGrouping.Validate(groups, validPaths);
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "INSERT INTO project_state VALUES('groups',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(groups)));
        if (level.HasValue)
        {
            Execute(connection, transaction, "INSERT INTO project_state VALUES('groupingLevel',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
                ("$value", JsonSerializer.Serialize(level.Value)));
        }
        transaction.Commit();
        return true;
    });

    public Task SaveDecisionsAsync(IReadOnlyList<(string Path, PhotoCategory Category, int Rating)> decisions)
        => SaveCategoryDecisionsAsync(decisions.Select(item => new PhotoDecision(item.Path, item.Category, item.Rating,
            item.Category == PhotoCategory.Unclassified ? null : CategoryDefinitions.LegacyId(item.Category))).ToArray());

    public Task SaveCategoryDecisionsAsync(IReadOnlyList<PhotoDecision> decisions)
    {
        var snapshot = decisions.ToArray();
        foreach (var item in snapshot)
        {
            var photo = new LogicalPhoto(item.Path) { Rating = item.Rating };
            photo.AssignCategory(item.Category, item.CategoryId);
        }
        return RunAsync(connection =>
        {
            EnsureNoActiveValidation(connection);
            using var transaction = connection.BeginTransaction();
            var validated = (ReadState<string[]>(connection, "validated-photos", transaction) ?? [])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE inventory SET category=$category,rating=$rating,category_id=$id WHERE jpeg_path=$path;";
            var category = command.Parameters.Add("$category", SqliteType.Integer);
            var rating = command.Parameters.Add("$rating", SqliteType.Integer);
            var path = command.Parameters.Add("$path", SqliteType.Text);
            var id = command.Parameters.Add("$id", SqliteType.Text);
            command.Prepare();
            foreach (var item in snapshot)
            {
                if (validated.Contains(item.Path)) { throw new InvalidOperationException(UiText.Get("Une photo du groupe est déjà validée.")); }
                category.Value = (int)item.Category;
                rating.Value = item.Rating;
                path.Value = item.Path;
                id.Value = (object?)item.CategoryId ?? DBNull.Value;
                if (command.ExecuteNonQuery() != 1)
                {
                    throw new InvalidDataException(UiText.Get("Une photo n'appartient pas au projet."));
                }
            }

            transaction.Commit();
            return true;
        });
    }

    private static T? ReadState<T>(SqliteConnection connection, string key, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM project_state WHERE key=$key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json) : default;
    }
}
