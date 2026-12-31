using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.App;

public partial class MainWindow
{
    internal sealed record DraftItem(string Path, string Name, DateTime Modified);
    private static string DraftRoot => Path.Combine(ProfileDirectory, "Drafts");

    private static bool IsManagedDraft(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        return folder is not null && Path.GetFileName(path).Equals("Draft.ocproj", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(Path.GetFileName(folder), "N", out _)
            && string.Equals(Path.GetDirectoryName(folder), DraftRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static FileStream LockDraft(string path)
    {
        if (!IsManagedDraft(path) || !File.Exists(path)) { throw new IOException(UiText.Get("Projet provisoire introuvable.")); }
        ValidationPaths.CheckNoLinks(path);
        ValidationPaths.CheckNoLinks(path + ".lock");
        foreach (var suffix in new[] { "-journal", "-wal", "-shm" }) { ValidationPaths.CheckNoLinks(path + suffix); }
        return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal static DraftItem[] FindDrafts()
    {
        if (!Directory.Exists(DraftRoot)) { return []; }
        var result = new List<DraftItem>();
        foreach (var folder in Directory.EnumerateDirectories(DraftRoot))
        {
            var path = Path.Combine(folder, "Draft.ocproj");
            if (!IsManagedDraft(path)) { continue; }
            try
            {
                using var lease = LockDraft(path);
                var cover = SqliteSessionStore.ReadInterruptedDraftCover(path);
                var name = cover is null ? null : Path.GetFileName(Path.GetDirectoryName(cover));
                result.Add(new(path, string.IsNullOrEmpty(name) ? UiText.Get("Projet provisoire") : name, File.GetLastWriteTime(path)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
            {
                // In-use and unrecognized workspaces are left untouched.
            }
        }
        return result.OrderByDescending(item => item.Modified).ToArray();
    }

    private async Task LoadDraftsAsync(int revision)
    {
        try
        {
            var drafts = await Task.Run(FindDrafts);
            if (_closed || revision != _homeRevision) { return; }
            DraftList.ItemsSource = drafts;
            RecoveryPanel.Visibility = drafts.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error) { _logger.LogWarning(error, "Cannot list drafts"); }
    }

    private async void ResumeDraft(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DraftItem draft } && !_inventoryBusy)
        { await OpenProjectAsync(draft.Path); }
    }

    internal static void DiscardRecovery(DraftItem draft)
    {
        using (var lease = LockDraft(draft.Path))
        {
            if (File.GetLastWriteTime(draft.Path) != draft.Modified) { throw new IOException(UiText.Get("Le projet a changé. Actualisez la liste.")); }
            _ = SqliteSessionStore.ReadCoverPath(draft.Path);
            File.Delete(draft.Path);
        }
        File.Delete(draft.Path + ".lock");
        var folder = Path.GetDirectoryName(draft.Path)!;
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) { Directory.Delete(folder); }
    }

    private void RemoveDraft(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DraftItem draft }) { return; }
        if (ThemedWindow.Confirm(this, UiText.Format($"Supprimer le projet provisoire « {draft.Name} » du {draft.Modified:g} ? Son classement sera perdu. Les photos resteront sur le disque."),
            UiText.Get("Supprimer le projet provisoire"), UiText.Get("Supprimer")) != MessageBoxResult.Yes) { return; }
        try { DiscardRecovery(draft); }
        catch (Exception error) { StatusText.Text = UiText.Get("Suppression impossible : ") + error.Message; }
        ShowHome();
    }
}
