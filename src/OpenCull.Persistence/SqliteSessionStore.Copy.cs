namespace OpenCull.Persistence;

public sealed partial class SqliteSessionStore
{
    /// <summary>Publish a consistent snapshot under a new name without overwriting another project.</summary>
    public Task<SqliteSessionStore> CreateCopyAsync(string path) => RunAsync(source =>
    {
        var destination = new SqliteSessionStore(path);
        try
        {
            using (new FileStream(destination.ProjectPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            using var target = destination.Connect();
            source.BackupDatabase(target);
            return destination;
        }
        catch
        {
            // Retain failed output for diagnosis; the working project remains open and unchanged.
            destination.Dispose();
            throw;
        }
    });
}
