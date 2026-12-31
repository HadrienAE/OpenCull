using System.IO;
using System.Windows;
using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.App;

internal static class SettingsRecovery
{
    internal static CategoryPreferences Categories(string path, IReadOnlyList<CategoryDefinition>? fallback = null) =>
        Load(path, () => new CategoryPreferences(new UserCategorySettingsStore(path), fallback),
            () => new CategoryPreferences(fallback: fallback), Confirm, Warn);

    internal static void Shortcuts(string path) =>
        Load(path, () => { KeyboardShortcuts.Initialize(path); return true; }, () => false, Confirm, Warn);

    private static bool Confirm(string path, string backup) =>
        MessageBox.Show(UiText.Format($"Réglages illisibles : {path}\n\nRestaurer les valeurs par défaut ? ") +
            UiText.Format($"L’original sera conservé ici :\n{backup}\n\nNon : utiliser des réglages temporaires sans modifier le fichier."),
            "OpenCull", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private static void Warn(string message) =>
        MessageBox.Show(message, "OpenCull", MessageBoxButton.OK, MessageBoxImage.Warning);

    internal static T Load<T>(string path, Func<T> read, Func<T> temporary,
        Func<string, string, bool> confirm, Action<string> warn)
    {
        try { return read(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            try
            {
                // Retry under the same lease as settings writers before offering a reset.
                using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                try { return read(); }
                catch (Exception invalid) when (invalid is System.Text.Json.JsonException or InvalidDataException or ArgumentException)
                {
                    if (!File.Exists(path)) { throw; }
                    var backup = path + "." + Guid.NewGuid().ToString("N") + ".backup";
                    if (!confirm(path, backup)) { return temporary(); }
                    File.Move(path, backup, overwrite: false);
                    return read();
                }
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                warn(UiText.Format($"Réglages temporaires pour {path}.\n{failure.Message}"));
                return temporary();
            }
        }
    }
}
