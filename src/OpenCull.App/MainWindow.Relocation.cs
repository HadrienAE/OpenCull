using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.App;

public partial class MainWindow
{
    private async Task DetectMissingSourcesAsync(SqliteSessionStore store, SessionDocument document)
    {
        var unavailable = await Task.Run(() => document.Folders.Where(folder => !Directory.Exists(folder.Folder))
            .Select(folder => folder.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase));
        if (_closed || _project != store || unavailable.Count == 0) { return; }
        StatusText.Text = UiText.Format($"Dossiers indisponibles · {unavailable.Count} — Fichier › Dossiers de photos");
    }

    private async Task PickRelocationAsync(string source)
    {
        var picker = new OpenFolderDialog { Title = UiText.Get("Nouvel emplacement de ") + source };
        if (picker.ShowDialog(this) != true) { return; }
        await RelocateSourceAsync(source, picker.FolderName, plan =>
        {
            var missing = plan.Missing.Count;
            var preview = string.Join("\n", plan.Missing.Take(4));
            return ThemedWindow.Confirm(this,
                UiText.Format($"{source}\n→ {picker.FolderName}\n\nFichiers retrouvés : {plan.Found}\nFichiers manquants : {missing}\n{preview}") +
                (missing > 4 ? UiText.Format($"\n… et {missing - 4} autres") : "") +
                UiText.Get("\n\nVérifiez qu’il s’agit des mêmes photos. La correspondance se fait par chemin relatif. Les classements sont conservés, même pour les fichiers manquants.\n\nMettre à jour le catalogue ?"),
                UiText.Get("Relocaliser un dossier"), UiText.Get("Mettre à jour"), warning: missing > 0) == MessageBoxResult.Yes;
        });
    }

    internal async Task RelocateSourceAsync(string source, string destination, Func<SourceRelocation, bool> confirm)
    {
        if (_project is not { } project || _inventoryBusy || _decisionSaving || _closingAttempt || _closed ||
            _validationPending || _renamePending || _mutationPending || _categorySyncFailed) { return; }
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        SetBusy(true);
        try
        {
            if (!await FlushSavesAsync()) { return; }
            var previous = await project.ReadAsync();
            var groups = await project.ReadGroupsAsync();
            StatusText.Text = UiText.Get("Vérification du nouveau dossier…");
            var plan = await Task.Run(() => SourceRelocation.Prepare(previous, groups, source, destination, cancellation.Token));
            cancellation.Token.ThrowIfCancellationRequested();
            if (!confirm(plan)) { StatusText.Text = UiText.Get("Relocalisation annulée."); return; }
            _scanCancellation = null;
            UpdateSessionControls();
            await project.ReplaceInventoryAsync(plan.Document, plan.Groups, ValidationPaths.Signature(previous));
            if (_closed) { return; }
            await DisplayDocumentAsync(plan.Document, plan.Groups);
            StatusText.Text = plan.Missing.Count == 0 ? UiText.Get("Dossier relocalisé.")
                : UiText.Format($"Dossier relocalisé · Fichiers manquants : {plan.Missing.Count} — Fichier › Inventaire des photos");
            await DetectMissingSourcesAsync(project, plan.Document);
        }
        catch (OperationCanceledException) { StatusText.Text = UiText.Get("Relocalisation annulée."); }
        catch (Exception error)
        {
            StatusText.Text = UiText.Get("Erreur de relocalisation : ") + error.Message;
            _logger.LogError(error, "Cannot relocate source");
        }
        finally { _scanCancellation = null; SetBusy(false); }
    }
}
