using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private IPhotoRemoval CreateWindowsRemoval() => new WindowsPhotoRemoval(new WindowInteropHelper(DialogOwner).Handle, path =>
        Dispatcher.InvokeAsync(() => ThemedWindow.Confirm(DialogOwner,
            UiText.Get("La Corbeille Windows est indisponible pour cet emplacement réseau.\n\nSupprimer définitivement ce fichier ?\n") + path + UiText.Get("\n\nCette action est irréversible."),
            UiText.Get("Suppression définitive"), UiText.Get("Supprimer définitivement")) == MessageBoxResult.Yes).Task);

    private static string RecycleSummary(FileMutationBatch plan, InventoryOptions options)
    {
        var jpeg = plan.Files.Count(file => RecyclePaths.IsJpeg(file.Source));
        var raw = plan.Files.Count(file => options.RawExtensions.Contains(Path.GetExtension(file.Source), StringComparer.OrdinalIgnoreCase));
        var xmp = plan.Files.Count(file => Path.GetExtension(file.Source).Equals(".xmp", StringComparison.OrdinalIgnoreCase));
        var done = plan.Files.Count(file => file.State == MutationState.Completed);
        return UiText.Format($"Corbeille : {jpeg} JPEG · {raw} RAW · {xmp} XMP") + (done > 0 ? UiText.Format($" · {done} fichiers déjà traités") : "");
    }

    private async Task RecycleEntriesAsync(InventoryEntry[] entries)
    {
        if (IsDraftProject && !await SaveProjectAsync()) { return; }
        if (_project is not { } project || entries.Length == 0 || _inventoryBusy || _decisionSaving || _closingAttempt || _closed
            || _renamePending || _validationPending || _mutationPending) { return; }
        _decisionSaving = true; UpdateSessionControls();
        using var cancellation = new CancellationTokenSource(); _fileCancellation = cancellation;
        try
        {
            if (!await FlushSavesAsync()) { return; }
            var document = await project.ReadAsync();
            var service = new ImmediateRecycleService(project, CreateWindowsRemoval());
            var plan = await service.PlanAsync(document, entries, cancellation.Token);
            var message = RecycleSummary(plan, document.Options) + "\n\n" + string.Join("\n", plan.Files.Take(20).Select(file => file.Source))
                + (plan.Files.Count > 20 ? UiText.Format($"\n… et {plan.Files.Count - 20} autres fichiers") : "")
                + UiText.Get("\n\nEnvoyer ces fichiers à la Corbeille ? Les XMP associés sont inclus. Les sauvegardes techniques .bak sont conservées.");
            if (ThemedWindow.Confirm(DialogOwner, message, UiText.Get("Confirmer la suppression"), UiText.Get("Envoyer à la Corbeille")) != MessageBoxResult.Yes) { return; }
            await service.ExecuteAsync(plan, document, true, token: cancellation.Token);
            if (!_closingAttempt) { await DisplayDocumentAsync(await project.ReadAsync(), await project.ReadGroupsAsync()); }
            StatusText.Text = UiText.Get("Fichiers traités par la Corbeille ; catalogue actualisé.");
        }
        catch (OperationCanceledException) { StatusText.Text = UiText.Get("Suppression interrompue ou refusée. Reprenez le journal si des fichiers ont déjà été traités."); }
        catch (Exception exception) { StatusText.Text = UiText.Get("Suppression non terminée : ") + exception.Message; }
        finally
        {
            try { _mutationPending = await project.ReadMutationAsync() is { Finalized: false }; }
            catch { _mutationPending = true; }
            _fileCancellation = null; _decisionSaving = false; UpdateSessionControls();
        }
    }

    private void Inventory_RightClick(object sender, MouseButtonEventArgs e)
    {
        var grid = (DataGrid)sender;
        if (ItemsControl.ContainerFromElement(grid, e.OriginalSource as DependencyObject) is DataGridRow row)
        {
            if (!row.IsSelected) { grid.SelectedItems.Clear(); row.IsSelected = true; }
            e.Handled = true;
        }
    }
    private void Inventory_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var grid = (DataGrid)sender;
        var entries = grid.SelectedItems.Cast<InventoryEntry>().ToArray();
        if (entries.Length == 0) { return; }
        var menu = new ContextMenu();
        var delete = new MenuItem
        {
            Header = UiText.Get("Supprimer…"),
            IsEnabled = _project is not null && !_inventoryBusy && !_decisionSaving
            && !_closingAttempt && !_closed && !_mutationPending && !_renamePending && !_validationPending
        };
        delete.Click += (_, _) => FileOperationWork = RecycleEntriesAsync(entries);
        delete.SetResourceReference(MenuItem.ForegroundProperty, "Error");
        var reveal = new MenuItem { Header = UiText.Get("Afficher dans l’Explorateur"), IsEnabled = entries.Length == 1 };
        reveal.Click += (_, _) =>
        {
            var path = RecyclePaths.EntryPaths(entries[0]).FirstOrDefault(File.Exists);
            if (path is not null) { RevealFile(path); } else { StatusText.Text = UiText.Get("Aucun fichier présent pour cette entrée."); }
        };
        menu.Items.Add(reveal);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        grid.ContextMenu = menu; menu.PlacementTarget = grid; menu.IsOpen = true;
    }
}
