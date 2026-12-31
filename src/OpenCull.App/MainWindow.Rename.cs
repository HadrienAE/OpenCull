using System.Windows;
using OpenCull.Core;
using Microsoft.Extensions.Logging;

namespace OpenCull.App;

public partial class MainWindow
{
    private bool _renamePending;
    private async void ResumeRename_Click(object sender, RoutedEventArgs e) => await OpenRenameAsync(null);

    private async Task OpenRenameAsync(LogicalPhoto? photo)
    {
        if (IsDraftProject && !await SaveProjectAsync()) { return; }
        if (_project is not { } project || _inventoryBusy || _decisionSaving || _closingAttempt || _closed || _categorySyncFailed
            || _validationPending || _mutationPending) { return; }
        _decisionSaving = true;
        UpdateSessionControls();
        try
        {
            if (!await FlushSavesAsync()) { return; }
            var pending = await project.ReadRenameAsync();
            if (pending?.Finalized != false) { pending = null; }
            if (photo is null && pending is null) { return; }
            var before = await project.ReadAsync();
            if (_closed || _closingAttempt) { return; }
            var dialog = new RenameWindow(project, before, pending?.JpegPath ?? photo!.JpegPath, pending) { Owner = this };
            dialog.ShowModal();
            if (!dialog.Changed) { return; }
            _renamePending = await project.ReadRenameAsync() is { Finalized: false };
            if (!_renamePending) { await project.ReconcileCategoriesAsync(_categoryPreferences.Categories, _categoryPreferences.RemovedIds); }
            var document = await project.ReadAsync();
            await DisplayDocumentAsync(document, await project.ReadGroupsAsync());
            StatusText.Text = _renamePending ? UiText.Get("Renommage interrompu : reprenez-le avant de classer ou valider.")
                : "";
        }
        catch (Exception exception)
        {
            _renamePending = true;
            StatusText.Text = UiText.Get("Renommage à vérifier : ") + exception.Message;
            _logger.LogError(exception, "Cannot refresh renamed photo");
        }
        finally { _decisionSaving = false; UpdateSessionControls(); }
    }
}
