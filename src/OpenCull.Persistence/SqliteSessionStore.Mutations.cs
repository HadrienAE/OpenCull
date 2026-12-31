using System.Text.Json;
using OpenCull.Core;
using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore : IFileMutationJournal
{
    public Task<FileMutationBatch?> ReadMutationAsync() => ReadStateAsync<FileMutationBatch>("active-mutation");
    public Task BeginMutationAsync(FileMutationBatch plan) => RunAsync(connection =>
    {
        EnsureNoActiveValidation(connection);
        FileMutationRules.Validate(plan, ReadDocument(connection));
        if (plan.Files.Any(file => file.State != MutationState.Pending) || ReadState<FileMutationBatch>(connection, "active-mutation")?.Id == plan.Id)
        { throw new IOException(UiText.Get("Plan déjà utilisé.")); }
        using var transaction = connection.BeginTransaction(); WriteMutation(connection, transaction, plan); transaction.Commit(); return true;
    });
    public Task SaveMutationAsync(FileMutationBatch plan) => RunAsync(connection =>
    {
        RequireMutation(connection, plan);
        using var transaction = connection.BeginTransaction(); WriteMutation(connection, transaction, plan); transaction.Commit(); return true;
    });
    public Task CommitMutationAsync(FileMutationBatch plan) => RunAsync(connection =>
    {
        var stored = RequireMutation(connection, plan);
        var document = ReadDocument(connection);
        FileMutationRules.Validate(plan, document);
        if (stored.Files.Any(file => file.State != MutationState.Completed) || plan.Files.Any(file => file.State != MutationState.Completed))
        { throw new IOException(UiText.Get("Opérations non terminées.")); }
        using var transaction = connection.BeginTransaction();
        if (plan.Kind == MutationKind.Recycle)
        {
            var removed = plan.Files.Select(file => file.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var remaining = document.Entries.Where(entry => !RecyclePaths.EntryPaths(entry).Any(removed.Contains)).ToArray();
            var paths = remaining.Where(entry => entry.Photo is not null).Select(entry => entry.Photo!.JpegPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var groups = (ReadState<PhotoGroup[]>(connection, "groups", transaction) ?? []).Select(group => group with
            { Members = group.Members.Where(paths.Contains).ToArray() }).Where(group => group.Members.Count > 0).ToArray();
            var updated = document with
            {
                Entries = remaining,
                FilesExamined = Math.Max(0, document.FilesExamined - plan.Files.Count),
                SelectedJpegPath = document.SelectedJpegPath is { } selected && paths.Contains(selected) ? selected : paths.FirstOrDefault()
            };
            WriteInventory(connection, transaction, updated, groups);
            Execute(connection, transaction, "INSERT INTO project_state VALUES('validated-photos',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
                ("$value", JsonSerializer.Serialize(document.ValidatedPhotos.Where(paths.Contains).ToArray())));
        }
        WriteMutation(connection, transaction, plan with { Finalized = true, Error = null }); transaction.Commit(); return true;
    });
    public Task AbandonMutationAsync(string id) => RunAsync(connection =>
    {
        var plan = ReadState<FileMutationBatch>(connection, "active-mutation");
        if (plan is null || plan.Id != id || plan.Finalized || plan.Files.Any(file => file.State != MutationState.Pending)) { throw new IOException(UiText.Get("Ce plan a déjà commencé.")); }
        using var transaction = connection.BeginTransaction(); WriteMutation(connection, transaction, plan with { Finalized = true, Error = "Abandoned before any file operation." }); transaction.Commit(); return true;
    });
    private static FileMutationBatch RequireMutation(SqliteConnection connection, FileMutationBatch plan)
    {
        var stored = ReadState<FileMutationBatch>(connection, "active-mutation");
        if (stored is null || stored.Finalized || plan.Finalized || stored with { Files = plan.Files, Error = plan.Error } != plan
            || stored.Files.Count != plan.Files.Count || stored.Files.Zip(plan.Files).Any(pair =>
                pair.First with { State = MutationState.Pending } != pair.Second with { State = MutationState.Pending }
                || !Enum.IsDefined(pair.Second.State) || pair.Second.State < pair.First.State))
        { throw new IOException(UiText.Get("Journal de fichiers inactif ou modifié.")); }
        return stored;
    }
    private static void WriteMutation(SqliteConnection connection, SqliteTransaction transaction, FileMutationBatch plan)
    {
        var json = JsonSerializer.Serialize(plan);
        Execute(connection, transaction, "INSERT INTO project_state VALUES('active-mutation',$value) ON CONFLICT(key) DO UPDATE SET value=$value;", ("$value", json));
        Execute(connection, transaction, "INSERT INTO project_state VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=$value;", ("$key", "mutation:" + plan.Id), ("$value", json));
    }
    private static void EnsureNoActiveMutation(SqliteConnection connection)
    {
        if (ReadState<FileMutationBatch>(connection, "active-mutation") is { Finalized: false }) { throw new IOException(UiText.Get("Reprenez l'opération de fichiers interrompue.")); }
    }
}
