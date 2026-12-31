using System.Text.Json;
using OpenCull.Core;
using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore : IPhotoRenameJournal
{
    public Task<RenamePlan?> ReadRenameAsync() => ReadStateAsync<RenamePlan>("active-rename");

    public Task BeginRenameAsync(RenamePlan plan) => RunAsync(connection =>
    {
        EnsureNoActiveValidation(connection);
        if (ReadState<RenamePlan>(connection, "active-rename")?.Id == plan.Id)
        { throw new IOException(UiText.Get("Un ancien plan ne peut pas être réactivé.")); }
        PhotoRenamePlanner.ValidateStructure(plan, ReadDocument(connection));
        if (plan.Files.Any(file => file.State != RenameState.Pending)) { throw new IOException(UiText.Get("Plan initial déjà commencé.")); }
        using var transaction = connection.BeginTransaction();
        WriteRename(connection, transaction, plan);
        transaction.Commit();
        return true;
    });

    public Task SaveRenameAsync(RenamePlan plan) => RunAsync(connection =>
    {
        RequireRename(connection, plan);
        using var transaction = connection.BeginTransaction();
        WriteRename(connection, transaction, plan);
        transaction.Commit();
        return true;
    });

    public Task AbandonRenameAsync(string id) => RunAsync(connection =>
    {
        var plan = ReadState<RenamePlan>(connection, "active-rename");
        if (plan is null || plan.Id != id || plan.Finalized || plan.Files.Any(file => file.State != RenameState.Pending))
        { throw new IOException(UiText.Get("Seul un renommage non commencé peut être abandonné.")); }
        using var transaction = connection.BeginTransaction();
        WriteRename(connection, transaction, plan with { Finalized = true, Error = "Abandoned before any file step started." });
        transaction.Commit();
        return true;
    });

    public Task CommitRenameAsync(RenamePlan plan) => RunAsync(connection =>
    {
        var stored = RequireRename(connection, plan);
        if (plan.Files.Any(file => file.State != RenameState.Completed) || stored.Files.Any(file => file.State != RenameState.Completed))
        { throw new IOException(UiText.Get("Le renommage des fichiers n'est pas terminé.")); }
        PhotoRenamePlanner.ValidateStructure(plan, ReadDocument(connection));
        var jpeg = plan.Files.Single(file => string.Equals(file.Source, plan.JpegPath, StringComparison.OrdinalIgnoreCase)).Destination;
        var raw = plan.RawPath == null ? null : plan.Files.Single(file => string.Equals(file.Source, plan.RawPath, StringComparison.OrdinalIgnoreCase)).Destination;
        using var transaction = connection.BeginTransaction();
        if (Execute(connection, transaction, """
            UPDATE inventory SET name=$name,jpeg_paths=$jpegFiles,raw_paths=$rawFiles,jpeg_path=$jpeg,raw_path=$raw WHERE jpeg_path=$old;
            """, ("$name", Path.ChangeExtension(jpeg, null)), ("$jpeg", jpeg), ("$raw", (object?)raw ?? DBNull.Value),
                ("$jpegFiles", RecyclePaths.IsJpeg(jpeg) ? jpeg : ""), ("$rawFiles", RecyclePaths.IsJpeg(jpeg) ? raw ?? "" : jpeg), ("$old", plan.JpegPath)) != 1)
        { throw new IOException(UiText.Get("Photo absente du catalogue.")); }
        Execute(connection, transaction, "UPDATE session SET selected_jpeg=$new WHERE selected_jpeg=$old;", ("$new", jpeg), ("$old", plan.JpegPath));
        var groups = (ReadState<PhotoGroup[]>(connection, "groups", transaction) ?? []).Select(group => group with
        {
            Members = group.Members.Select(path => string.Equals(path, plan.JpegPath, StringComparison.OrdinalIgnoreCase) ? jpeg : path).ToArray(),
        }).ToArray();
        Execute(connection, transaction, "INSERT INTO project_state VALUES('groups',$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$value", JsonSerializer.Serialize(groups)));
        WriteRename(connection, transaction, plan with { Finalized = true, Error = null });
        transaction.Commit();
        return true;
    });

    private static RenamePlan RequireRename(SqliteConnection connection, RenamePlan plan)
    {
        var original = ReadState<RenamePlan>(connection, "active-rename");
        if (original is null || original.Finalized || original.Id != plan.Id || plan.Finalized
            || original with { Files = plan.Files, Error = plan.Error } != plan
            || original.Files.Count != plan.Files.Count || original.Files.Zip(plan.Files).Any(pair =>
                pair.First with { State = RenameState.Pending } != pair.Second with { State = RenameState.Pending }
                || !Enum.IsDefined(pair.Second.State) || pair.Second.State < pair.First.State))
        { throw new IOException(UiText.Get("Journal de renommage inactif ou modifié.")); }
        return original;
    }

    private static void WriteRename(SqliteConnection connection, SqliteTransaction transaction, RenamePlan plan)
    {
        var value = JsonSerializer.Serialize(plan);
        Execute(connection, transaction, "INSERT INTO project_state VALUES('active-rename',$value) ON CONFLICT(key) DO UPDATE SET value=$value;", ("$value", value));
        Execute(connection, transaction, "INSERT INTO project_state VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=$value;",
            ("$key", "rename:" + plan.Id), ("$value", value));
    }

    private static void EnsureNoActiveRename(SqliteConnection connection)
    {
        if (ReadState<RenamePlan>(connection, "active-rename") is { Finalized: false })
        { throw new IOException(UiText.Get("Reprenez le renommage interrompu avant de modifier le projet.")); }
    }
}
