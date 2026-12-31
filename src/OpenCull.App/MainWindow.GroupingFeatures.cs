using OpenCull.Core;
using OpenCull.Imaging;

namespace OpenCull.App;

public partial class MainWindow
{
    private readonly GroupingFeatureReader _groupingReader;

    private async Task<GroupingReadResult> ReadGroupingFeaturesAsync(InventoryEntry[] entries, CancellationToken token)
    {
        var revision = _libraryLoadRevision;
        UpdateLibraryLoading(3, UiText.Get("Analyse des photos pour les groupes"), UiText.Format($"0 / {entries.Length:N0} photos analysées"), 0, entries.Length);
        var progress = new Progress<GroupingReadProgress>(item =>
        {
            if (revision != _libraryLoadRevision) { return; }
            UpdateLibraryLoading(3, UiText.Get("Analyse des photos pour les groupes"),
                UiText.Format($"{item.Completed:N0} / {item.Total:N0} photos analysées · {item.Warnings:N0} lectures indisponibles"),
                item.Completed, item.Total, item.Path);
        });
        return await Task.Run(() => _groupingReader.ReadEntriesAsync(entries, progress, token), token);
    }
}
