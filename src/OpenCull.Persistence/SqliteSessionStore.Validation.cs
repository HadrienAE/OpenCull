using System.Text.Json;
using OpenCull.Core;

namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore : IValidationJournal
{
    public Task<ValidationBatch?> ReadValidationAsync() => RunAsync(connection =>
    {
        var batch = ReadState<ValidationBatch>(connection, "active-validation");
        if (batch is null) { return null; }
        var updates = new Dictionary<string, PlannedFile>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM project_state WHERE key LIKE $prefix;";
        command.Parameters.AddWithValue("$prefix", "validation-step:" + batch.Id + ":%");
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var step = JsonSerializer.Deserialize<PlannedFile>(reader.GetString(0))!;
                updates[step.Id] = step;
            }
        }

        batch = batch with { Files = batch.Files.Select(step => updates.GetValueOrDefault(step.Id) ?? step).ToArray() };
        if (!batch.Finalized && ReadState<bool>(connection, "applied:" + batch.Id))
        {
            batch = batch with { Finalized = true, Error = null };
            using var transaction = connection.BeginTransaction();
            var json = JsonSerializer.Serialize(batch);
            Execute(connection, transaction, "UPDATE project_state SET value=$value WHERE key='active-validation' OR key=$history;",
                ("$value", json), ("$history", "validation:" + batch.Id));
            WriteValidationLease(connection, transaction, batch);
            transaction.Commit();
        }

        return batch;
    });

    public Task SaveBatchAsync(ValidationBatch batch) => RunAsync(connection =>
    {
        EnsureNoActiveRename(connection);
        EnsureNoActiveMutation(connection);
        using var transaction = connection.BeginTransaction();
        var existing = ReadState<ValidationBatch>(connection, "active-validation", transaction);
        if (existing is { Finalized: true } && existing.Id == batch.Id && !batch.Finalized)
        {
            throw new InvalidOperationException(UiText.Get("Une validation terminée ne peut pas être réactivée."));
        }
        if (existing is { Authorized: true, Finalized: false } && existing.Id != batch.Id)
        {
            throw new InvalidOperationException(UiText.Get("Une validation interrompue doit être reprise avant d'en préparer une autre."));
        }

        var json = JsonSerializer.Serialize(batch);
        if (existing is null || existing.Id != batch.Id)
        {
            foreach (var file in batch.Files)
            {
                Execute(connection, transaction, "INSERT INTO project_state VALUES($key,$value) ON CONFLICT(key) DO NOTHING;",
                    ("$key", "validation-identity:" + batch.Id + ":" + file.Id), ("$value", JsonSerializer.Serialize(file)));
            }
        }

        WriteValidationLease(connection, transaction, batch);
        Execute(connection, transaction, "INSERT INTO project_state VALUES('active-validation',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", json));
        Execute(connection, transaction, "INSERT INTO project_state VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$key", "validation:" + batch.Id), ("$value", json));
        transaction.Commit();
        return true;
    });

    public Task SaveFileAsync(string batchId, PlannedFile file) => RunAsync(connection =>
    {
        using var transaction = connection.BeginTransaction();
        var active = ReadState<ValidationLease>(connection, "validation-lease", transaction);
        var original = ReadState<PlannedFile>(connection, "validation-identity:" + batchId + ":" + file.Id, transaction);
        if (active is not { Authorized: true, Finalized: false } || active.Id != batchId
            || original is null || file with { State = original.State, RemovalResult = original.RemovalResult } != original)
        {
            throw new InvalidOperationException(UiText.Get("Le journal n'autorise plus cette opération."));
        }

        Execute(connection, transaction, "INSERT INTO project_state VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$key", "validation-step:" + batchId + ":" + file.Id), ("$value", JsonSerializer.Serialize(file)));
        transaction.Commit();
        return true;
    });

    public Task CommitResultsAsync(ValidationBatch batch) => RunAsync(connection =>
    {
        if (batch.Files.Any(step => step.State != FileActionState.Completed))
        {
            throw new InvalidDataException(UiText.Get("Toutes les opérations doivent être terminées avant la mise à jour du catalogue."));
        }

        using var transaction = connection.BeginTransaction();
        if (ReadState<bool>(connection, "applied:" + batch.Id, transaction)) { transaction.Commit(); return true; }
        var mappings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var before = ReadInventoryForResults(connection, transaction);
        var hashes = ReadState<string?[]>(connection, "jpeg-hashes", transaction) ?? [];
        var hashesChanged = false;
        foreach (var pair in batch.Files.GroupBy(step => step.PhotoPath, StringComparer.OrdinalIgnoreCase))
        {
            var original = before[pair.Key];
            var jpeg = pair.SingleOrDefault(step => step.Source.Equals(pair.Key, StringComparison.OrdinalIgnoreCase));
            var raw = pair.SingleOrDefault(step => step.Source.Equals(original.RawPath, StringComparison.OrdinalIgnoreCase));
            var newJpeg = jpeg is null && !batch.KeepOriginals ? original.JpegPath : jpeg?.Destination;
            var newRaw = raw is null && !batch.KeepOriginals ? original.RawPath : raw?.Destination;
            // The primary catalog path also represents standalone RAW files.
            if (newJpeg is null && newRaw is not null)
            {
                (newJpeg, newRaw) = (newRaw, null);
                if (original.Ordinal < hashes.Length)
                {
                    hashes[original.Ordinal] = raw?.Sha256;
                    hashesChanged = true;
                }
            }
            if (jpeg?.OutputHash is { } outputHash && original.Ordinal < hashes.Length)
            {
                hashes[original.Ordinal] = outputHash;
                hashesChanged = true;
            }
            var rawOnly = newJpeg != null && !RecyclePaths.IsJpeg(newJpeg);
            mappings[pair.Key] = newJpeg;
            var changed = Execute(connection, transaction, """
                UPDATE inventory SET name=$name,jpeg_paths=$jpegs,raw_paths=$raws,
                    jpeg_path=$jpeg,raw_path=CASE WHEN $jpeg IS NULL THEN NULL ELSE $raw END,status=$status,details='Validation terminée',
                    category=CASE WHEN $jpeg IS NULL THEN 0 ELSE category END,
                    category_id=CASE WHEN $jpeg IS NULL THEN NULL ELSE category_id END,
                    rating=CASE WHEN $jpeg IS NULL THEN 0 ELSE rating END
                WHERE jpeg_path=$old;
                """, ("$name", newJpeg is null ? Path.GetFileNameWithoutExtension(pair.Key) : Path.Combine(
                    Path.GetDirectoryName(newJpeg)!, Path.GetFileNameWithoutExtension(newJpeg))),
                ("$jpegs", rawOnly ? "" : newJpeg ?? ""), ("$raws", rawOnly ? newJpeg : newRaw ?? ""), ("$jpeg", newJpeg), ("$raw", newRaw),
                ("$status", newJpeg is null ? "Rejet validé" : rawOnly ? "RAW seul validé" : newRaw is null ? "JPEG seul validé" : "Paire validée"),
                ("$old", pair.Key));
            if (changed != 1) { throw new InvalidDataException(UiText.Get("Le catalogue a été modifié pendant la validation.")); }
        }

        if (hashesChanged)
        {
            Execute(connection, transaction, "UPDATE project_state SET value=$value WHERE key='jpeg-hashes';",
                ("$value", JsonSerializer.Serialize(hashes)));
        }

        if (batch.KeepOriginals)
        {
            foreach (var path in batch.HiddenPhotos)
            {
                Execute(connection, transaction, "DELETE FROM inventory WHERE jpeg_path=$path;", ("$path", path));
                mappings[path] = null;
            }
            var excluded = ReadState<string[]>(connection, "excluded-originals", transaction) ?? [];
            WriteExcludedOriginals(connection, transaction, excluded.Union(mappings.Keys, StringComparer.OrdinalIgnoreCase));
        }

        var groups = ReadState<PhotoGroup[]>(connection, "groups", transaction) ?? [];
        var updated = groups.Select(group => group with
        {
            Members = group.Members.Select(path => mappings.TryGetValue(path, out var mapped) ? mapped : path)
                .Where(path => path is not null).Select(path => path!).ToArray(),
        }).Where(group => group.Members.Count > 0).ToArray();
        Execute(connection, transaction, "INSERT INTO project_state VALUES('groups',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(updated)));
        foreach (var mapping in mappings)
        {
            Execute(connection, transaction, "UPDATE session SET selected_jpeg=$new WHERE selected_jpeg=$old;",
                ("$new", mapping.Value), ("$old", mapping.Key));
        }

        var validated = (ReadState<string[]>(connection, "validated-photos", transaction) ?? [])
            .Concat(mappings.Values.Where(path => path is not null).Select(path => path!))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Execute(connection, transaction, "INSERT INTO project_state VALUES('validated-photos',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(validated)));

        Execute(connection, transaction, "INSERT INTO project_state VALUES($key,'true');", ("$key", "applied:" + batch.Id));
        transaction.Commit();
        return true;
    });

    private static Dictionary<string, (string JpegPath, string? RawPath, int Ordinal)> ReadInventoryForResults(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT jpeg_path,raw_path,ordinal FROM inventory WHERE jpeg_path IS NOT NULL;";
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, (string, string?, int)>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) { result.Add(reader.GetString(0), (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2))); }
        return result;
    }

    private static void EnsureNoActiveValidation(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        EnsureNoActiveRename(connection);
        EnsureNoActiveMutation(connection);
        var lease = ReadState<ValidationLease>(connection, "validation-lease");
        if (lease is { Authorized: true, Finalized: false }
            || lease is null && ReadState<ValidationBatch>(connection, "active-validation") is { Authorized: true, Finalized: false })
        {
            throw new InvalidOperationException(UiText.Get("Reprenez la validation interrompue avant de modifier le classement."));
        }
    }

    private static void WriteValidationLease(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, ValidationBatch batch) =>
        Execute(connection, transaction,
            "INSERT INTO project_state VALUES('validation-lease',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(new ValidationLease(batch.Id, batch.Authorized, batch.Finalized))));

    private sealed record ValidationLease(string Id, bool Authorized, bool Finalized);

    private static void EnsureNotValidated(Microsoft.Data.Sqlite.SqliteConnection connection, string path,
        Microsoft.Data.Sqlite.SqliteTransaction? transaction = null)
    {
        if ((ReadState<string[]>(connection, "validated-photos", transaction) ?? []).Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(UiText.Get("Cette photo est déjà validée. Créez un nouveau projet pour la traiter à nouveau."));
        }
    }
}
