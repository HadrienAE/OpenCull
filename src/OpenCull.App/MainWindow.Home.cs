using OpenCull.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using OpenCull.Persistence;

namespace OpenCull.App;

public partial class MainWindow
{
    internal static string ProfileDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenCull");
    private static string RecentFile => Path.Combine(ProfileDirectory, "recent.json");
    private static string CoverFile(string path) => Path.Combine(ProfileDirectory, "Covers",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))) + ".jpg");
    private static readonly object HistoryGate = new();
    private int _homeRevision;

    private sealed record RecentProject(string ProjectPath, string? Cover, bool Available)
    {
        public string Name => Path.GetFileNameWithoutExtension(ProjectPath);
        public string Location => Available ? Path.GetDirectoryName(ProjectPath) ?? "" : UiText.Get("Projet indisponible");
    }

    private static string[] ReadRecent() => File.Exists(RecentFile)
        ? (JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentFile)) ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
                && path.EndsWith(".ocproj", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()
        : [];

    private void RememberProject(string path) => UpdateHistory(path, null);

    private void UpdateHistory(string? add, string? remove)
    {
        try
        {
            Directory.CreateDirectory(ProfileDirectory);
            lock (HistoryGate)
            {
                using var lease = new FileStream(RecentFile + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                var prior = ReadRecent();
                var recent = prior.Where(p => !string.Equals(p, remove, StringComparison.OrdinalIgnoreCase));
                if (add is not null) { recent = recent.Prepend(add); }
                var paths = recent.Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
                var temp = RecentFile + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(paths));
                File.Move(temp, RecentFile, true);
                foreach (var old in prior.Except(paths, StringComparer.OrdinalIgnoreCase))
                {
                    if (File.Exists(CoverFile(old))) { File.Delete(CoverFile(old)); }
                }
            }
        }
        catch (Exception error) { _logger.LogWarning(error, "Unable to update recent projects"); return; }
        if (add is not null) { _ = Task.Run(() => RefreshCoverAsync(add)); }
    }

    private async Task<RecentProject> RefreshCoverAsync(string path)
    {
        await CoverUpdates.WaitAsync();
        try { return await ReadOrUpdateCoverAsync(path); }
        finally { CoverUpdates.Release(); }
    }

    private static readonly SemaphoreSlim CoverUpdates = new(2);

    private async Task<RecentProject> ReadOrUpdateCoverAsync(string path)
    {
        var cached = CoverFile(path);
        string? source;
        try { source = SqliteSessionStore.ReadCoverPath(path); }
        catch (Exception error)
        {
            _logger.LogDebug(error, "Recent project unavailable: {Path}", path);
            return new(path, File.Exists(cached) ? cached : null, false);
        }
        try
        {
            byte[]? data = null;
            if (source is not null && File.Exists(source))
            {
                var image = await DisplayLoader.LoadAsync(source, 320, CancellationToken.None);
                var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
                encoder.Frames.Add(BitmapFrame.Create(image.Bitmap));
                using var buffer = new MemoryStream();
                encoder.Save(buffer);
                data = buffer.ToArray();
            }
            lock (HistoryGate)
            {
                using var lease = new FileStream(RecentFile + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                if (ReadRecent().Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    if (data is not null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
                        File.WriteAllBytes(cached + ".tmp", data);
                        File.Move(cached + ".tmp", cached, true);
                    }
                    else if (source is null && File.Exists(cached)) { File.Delete(cached); }
                }
            }
        }
        catch (Exception error) { _logger.LogDebug(error, "Cover unavailable"); }
        return new(path, File.Exists(cached) ? cached : File.Exists(source) ? source : null, true);
    }

    private void ForgetRecent(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: RecentProject item }) { return; }
        UpdateHistory(null, item.ProjectPath);
        ShowHome();
    }

    private async void LocateRecent(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: RecentProject item }) { await LocateAsync(item); }
    }

    private async Task LocateAsync(RecentProject item)
    {
        var picker = new OpenFileDialog { Title = UiText.Get("Retrouver le projet"), Filter = UiText.Get("Projet OpenCull (*.ocproj)|*.ocproj"), FileName = Path.GetFileName(item.ProjectPath) };
        if (picker.ShowDialog(this) != true) { return; }
        await RelocateProjectAsync(item.ProjectPath, picker.FileName);
    }

    internal async Task RelocateProjectAsync(string oldPath, string newPath)
    {
        await OpenProjectAsync(newPath);
        if (string.Equals(_project?.ProjectPath, newPath, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase))
        { UpdateHistory(null, oldPath); }
    }

    private async void ShowHome()
    {
        UpdateProjectTitle();
        var revision = ++_homeRevision;
        Home.Visibility = Visibility.Visible;
        RecoveryPanel.Visibility = Visibility.Collapsed;
        _ = LoadDraftsAsync(revision);
        RecentGrid.ItemsSource = null;
        EmptyRecent.Visibility = Visibility.Collapsed;
        try
        {
            var paths = ReadRecent();
            EmptyRecent.Visibility = paths.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var items = new System.Collections.ObjectModel.ObservableCollection<RecentProject>(
                paths.Select(path => new RecentProject(path, null, true)));
            RecentGrid.ItemsSource = items;
            await Task.WhenAll(paths.Select(async (path, index) =>
            {
                var item = await Task.Run(() => RefreshCoverAsync(path));
                if (revision == _homeRevision && !_closed && Home.IsVisible) { items[index] = item; }
            }));
        }
        catch (Exception error) { StatusText.Text = UiText.Get("Historique indisponible : ") + error.Message; }
    }

    private async void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RecentProject item } && !_inventoryBusy)
        { if (item.Available) { await OpenProjectAsync(item.ProjectPath); } else { await LocateAsync(item); } }
    }
}
