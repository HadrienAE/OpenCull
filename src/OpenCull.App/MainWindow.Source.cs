using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;
using Microsoft.Extensions.Logging;

namespace OpenCull.App;

public partial class MainWindow
{
    internal async Task RefreshSourceAsync(IReadOnlyList<ImportFolder>? folders = null)
    {
        if (_project is not { } project || _inventoryBusy || _decisionSaving || _closingAttempt || _closed || _renamePending || _validationPending || _mutationPending) { return; }
        SetBusy(true);
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        UpdateSessionControls();
        var loadingRevision = BeginLibraryLoading(UiText.Get("Mise à jour des dossiers"));
        UpdateLibraryLoading(1, UiText.Get("Inventaire des sources"), UiText.Get("Recherche des fichiers ajoutés, modifiés ou absents…"));
        try
        {
            if (!await FlushSavesAsync()) { return; }
            var previous = await project.ReadAsync();
            var progress = InventoryLoadingProgress(loadingRevision);
            var replacements = new List<ReplacedPhoto>();
            var document = await Task.Run(() => FolderInventory.UpdateAsync(_inventory, previous, folders ?? previous.Folders,
                folders is null, cancellation.Token, progress, replacements), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (replacements.Count > 0)
            {
                var dialog = new ReplacementWindow(replacements, _categoryPreferences.Categories) { Owner = this };
                if (dialog.ShowModal() != true) { throw new OperationCanceledException(); }
            }
            var photos = document.Entries.Where(entry => entry.Photo is not null).ToArray();
            IReadOnlyList<PhotoGroup> groups;
            if (folders is not null && folders.All(previous.Folders.Contains))
            {
                // Removing sources should not require any other drive to be connected.
                var kept = photos.Select(entry => entry.Photo!.JpegPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                groups = _groups.Select(group => group with { Members = group.Members.Where(kept.Contains).ToArray() })
                    .Where(group => group.Members.Count > 0).ToArray();
            }
            else
            {
                var features = (await ReadGroupingFeaturesAsync(photos, cancellation.Token)).Features;
                UpdateLibraryLoading(4, UiText.Get("Formation des groupes"), UiText.Format($"Comparaison de {features.Count:N0} photos · corrections manuelles conservées"));
                groups = await Task.Run(() => new PhotoGrouping().Analyze(features, _groups, cancellation.Token, CurrentGroupingLevel), cancellation.Token);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            UpdateLibraryLoading(5, UiText.Get("Enregistrement du catalogue"), UiText.Format($"{photos.Length:N0} photos · {groups.Count(group => group.Members.Count > 1):N0} groupes à conserver"));
            await project.ReplaceInventoryAsync(document, groups, ValidationPaths.Signature(previous));
            await DisplayDocumentAsync(await project.ReadAsync(), groups);
            StatusText.Text = folders is null ? UiText.Get("Dossiers actualisés") : UiText.Get("Dossiers du projet mis à jour");
        }
        catch (OperationCanceledException) { StatusText.Text = UiText.Get("Rafraîchissement annulé ; le catalogue enregistré est conservé."); }
        catch (Exception exception) { StatusText.Text = UiText.Get("Rafraîchissement impossible : ") + exception.Message; _logger.LogError(exception, "Source refresh failed"); }
        finally { EndLibraryLoading(); _scanCancellation = null; SetBusy(false); }
    }

    private async Task DisplayDocumentAsync(SessionDocument document, IReadOnlyList<PhotoGroup> groups)
    {
        CategoryDefinitions.Reconcile(document, _categoryPreferences.Categories, _categoryPreferences.RemovedIds);
        _restoringSession = true;
        try
        {
            ResetComparison(); ClearPreview(); DisplayLoader.Clear();
            ShowFolders(document.Folders);
            SetSessionDocument(document); _groups = groups;
            if (_project?.ProjectPath is { } documentPath && !IsDraftProject) { _ = Task.Run(() => RefreshCoverAsync(documentPath)); }
            SetLibraryEntries(document.Entries.Where(entry => entry.Photo is not null).ToArray());
            SelectLibraryPhoto(document.SelectedJpegPath);
        }
        finally { _restoringSession = false; }
        UpdateClassificationControls(); UpdateProgress(recalculate: true);
        await ShowSelectionAsync();
    }

    private void RevealFile(string path)
    {
        try
        {
            if (!File.Exists(path)) { throw new FileNotFoundException(UiText.Get("Fichier absent."), path); }
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true };
            start.ArgumentList.Add("/select,"); start.ArgumentList.Add(Path.GetFullPath(path));
            Process.Start(start);
        }
        catch (Exception exception) { StatusText.Text = UiText.Get("Explorateur indisponible : ") + exception.Message; }
    }
}
