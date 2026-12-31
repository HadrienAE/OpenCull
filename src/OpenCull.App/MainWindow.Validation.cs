using OpenCull.Core;
using System.Windows;
using Microsoft.Extensions.Logging;

namespace OpenCull.App;

public partial class MainWindow
{
    private bool _validationPending;

    private async void Validation_Click(object sender, RoutedEventArgs e)
    {
        if (IsDraftProject && !await SaveProjectAsync()) { return; }
        if (_project is null || !await FlushSavesAsync()) { return; }
        try
        {
            var dialog = new ValidationWindow(_project, _categoryPreferences.Categories, _categoryPreferences.KeepOriginals, _defaults.ExportRatings) { Owner = this };
            dialog.ShowModal();
            if (!dialog.RequiresProjectReload) { return; }
            var document = await _project.ReadAsync();
            _validationPending = await _project.ReadValidationAsync() is { Authorized: true, Finalized: false };
            if (!_validationPending) { await _project.ReconcileCategoriesAsync(_categoryPreferences.Categories, _categoryPreferences.RemovedIds); document = await _project.ReadAsync(); }
            _nativeSize = document.NativeSize;
            await DisplayDocumentAsync(document, await _project.ReadGroupsAsync());
            StatusText.Text = _validationPending ? UiText.Get("Validation interrompue : utilisez Exporter pour la reprendre.")
                : "";
        }
        catch (Exception exception)
        {
            // A missing project drive must not turn an async UI event into a process crash.
            _validationPending = true;
            StatusText.Text = UiText.Get("Impossible de relire le projet après validation : ") + exception.Message;
            _logger.LogError(exception, "Cannot refresh project after validation");
            UpdateSessionControls();
        }
    }

    private void SetSessionDocument(Core.SessionDocument? document)
    {
        if (document is null) { _inventory.ClearCache(); }
        _lastDocument = document;
        if (_inventoryWindow is { } inventory) { inventory.InventoryGrid.ItemsSource = document?.Entries; }
        _validatedPhotoPaths = document?.ValidatedPhotos.ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}
