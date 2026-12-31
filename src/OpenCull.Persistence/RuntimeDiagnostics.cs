using Microsoft.Data.Sqlite;

namespace OpenCull.Persistence;

/// <summary>Checks packaged native SQLite loading without reading or creating a project file.</summary>
public static class RuntimeDiagnostics
{
    public static string SqliteVersion()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version();";
        return (string)command.ExecuteScalar()!;
    }
}
