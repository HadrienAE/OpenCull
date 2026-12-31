namespace OpenCull.Persistence;

/// <summary>Preserve established settings without copying, replacing or splitting a user's profile.</summary>
public static class UserDataPaths
{
    public static string SettingsDirectory(string localAppData)
    {
        var current = Path.Combine(localAppData, "OpenCull");
        var legacy = Path.Combine(localAppData, "Culling");
        static bool HasSettings(string folder) => File.Exists(Path.Combine(folder, "settings.json"))
            || File.Exists(Path.Combine(folder, "shortcuts.json"));
        return HasSettings(current) || !HasSettings(legacy) ? current : legacy;
    }
}
