using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    internal Task ContextAction { get; private set; } = Task.CompletedTask;

    private void PhotoGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        _classificationScope = list;
        if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem item)
        {
            // Preserve an existing multi-selection when opening its context menu.
            if (!item.IsSelected)
            {
                list.SelectedItems.Clear();
                item.IsSelected = true;
            }

            e.Handled = true;
            UpdateClassificationControls();
        }
    }

    private void PhotoGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var list = (ListBox)sender;
        var menu = BuildPhotoContextMenu(list);
        list.ContextMenu = menu;
        e.Handled = true;
        if (list.SelectedItems.Count > 0)
        {
            menu.PlacementTarget = list;
            menu.IsOpen = true;
        }
    }

    internal ContextMenu BuildPhotoContextMenu(ListBox? list = null)
    {
        list ??= PhotoGrid;
        var photos = list.SelectedItems.Cast<InventoryEntry>().Select(entry => entry.Photo!).ToArray();
        var classificationPhotos = list.SelectedItems.Cast<InventoryEntry>()
            .SelectMany(entry => ClassificationTargets(entry, ReferenceEquals(list, PhotoGrid))).DistinctBy(photo => photo.JpegPath).ToArray();
        var writable = photos.Length > 0 && CanClassify && _project is not null && !_inventoryBusy && !_decisionSaving
            && !_closingAttempt && !_closed && !_validationPending && !_renamePending && !_mutationPending && _failedBatch is null
            && classificationPhotos.All(photo => !_validatedPhotoPaths.Contains(photo.JpegPath));
        var menu = new ContextMenu();
        var categories = new MenuItem { Header = UiText.Get("Attribuer la catégorie"), IsEnabled = writable };
        var labels = CategoryChoices;
        for (var value = 0; value < labels.Count; value++)
        {
            var category = (PhotoCategory)value;
            var item = new MenuItem
            {
                Header = labels[value],
                IsCheckable = true,
                IsChecked = classificationPhotos.Length > 0 && classificationPhotos.All(photo => photo.Category == category)
            };
            item.Click += (_, _) => ContextAction = ApplySelectionDecisionAsync(classificationPhotos, category, null);
            categories.Items.Add(item);
        }
        var ratings = new MenuItem { Header = UiText.Get("Attribuer la note"), IsEnabled = writable };
        for (var value = 0; value <= 5; value++)
        {
            var rating = value;
            var item = new MenuItem
            {
                Header = value == 0 ? UiText.Get("Sans note") : new string('★', value),
                IsCheckable = true,
                IsChecked = classificationPhotos.Length > 0 && classificationPhotos.All(photo => photo.Rating == rating)
            };
            if (value > 0) { item.SetResourceReference(MenuItem.ForegroundProperty, "Stars"); }
            item.Click += (_, _) => ContextAction = ApplySelectionDecisionAsync(classificationPhotos, null, rating);
            ratings.Items.Add(item);
        }
        menu.Items.Add(categories);
        menu.Items.Add(ratings);
        menu.Items.Add(new Separator());
        var rename = new MenuItem { Header = UiText.Get("Renommer…"), IsEnabled = writable && photos.Length == 1 && (photos[0].RawPath is not null || _lastDocument?.SourceFor(photos[0].JpegPath)?.Mode is ImportMode.Raw or ImportMode.Jpeg or ImportMode.Mixed) };
        rename.Click += (_, _) => ContextAction = OpenRenameAsync(photos[0]);
        menu.Items.Add(rename);
        var compare = new MenuItem { Header = UiText.Get("Comparer"), IsEnabled = !_inventoryBusy && !_closingAttempt && !_closed };
        AddComparisonActions(compare, photos);
        if (list == PhotoGrid && photos.Length == 1 && _groupByPath[photos[0].JpegPath].Members is { Count: > 1 } members)
        {
            var stack = new MenuItem { Header = UiText.Get("Comparer le groupe"), IsEnabled = compare.IsEnabled };
            stack.Click += (_, _) => StartStackComparison(members);
            compare.Items.Insert(0, stack);
        }
        menu.Items.Add(compare);
        if (list == MembersList && photos.Length == 1)
        {
            var keep = new MenuItem { Header = UiText.Get("Rejeter les autres"), IsEnabled = CanKeepOnlySelected };
            keep.Click += (_, _) => ContextAction = KeepOnlySelectedAsync();
            menu.Items.Insert(0, keep);
        }
        menu.Items.Add(new Separator());
        if (ReferenceEquals(list, PhotoGrid))
        {
            var merge = new MenuItem { Header = UiText.Get("Grouper les photos"), IsEnabled = writable && photos.Length > 1 };
            merge.Click += (_, _) => ContextAction = MergeSelectedGroupsAsync();
            menu.Items.Add(merge);
        }
        else
        {
            var split = new MenuItem { Header = UiText.Get("Retirer du groupe"), IsEnabled = writable };
            split.Click += (_, _) => ContextAction = SplitSelectedMembersAsync();
            menu.Items.Add(split);
        }
        var ids = photos.Select(photo => _groupByPath[photo.JpegPath].Id).ToHashSet();
        var groups = _groups.Where(group => ids.Contains(group.Id) && group.Members.Count > 1).ToArray();
        if (groups.Length > 0)
        {
            var ungroup = new MenuItem { Header = UiText.Get("Dégrouper les photos"), IsEnabled = writable &&
                !groups.Any(group => group.Members.Any(_validatedPhotoPaths.Contains)) };
            ungroup.Click += (_, _) =>
            {
                var updated = _groups;
                foreach (var group in groups) { updated = PhotoGrouping.Split(updated, group.Id, group.Members); }
                ContextAction = SaveGroupCorrectionAsync(updated);
            };
            menu.Items.Add(ungroup);
        }
        var reveal = new MenuItem { Header = UiText.Get("Afficher dans l’Explorateur"), IsEnabled = photos.Length == 1 };
        reveal.Click += (_, _) => RevealFile(photos[0].JpegPath);
        menu.Items.Add(reveal);
        var delete = new MenuItem
        {
            Header = UiText.Get("Supprimer…"),
            IsEnabled = !_categorySyncFailed && _project is not null && photos.Length > 0 && !_inventoryBusy
            && !_decisionSaving && !_closingAttempt && !_closed && !_mutationPending && !_renamePending && !_validationPending
        };
        var selectedEntries = list.SelectedItems.Cast<InventoryEntry>().ToArray();
        delete.Click += (_, _) => ContextAction = FileOperationWork = RecycleEntriesAsync(selectedEntries);
        delete.SetResourceReference(MenuItem.ForegroundProperty, "Error");
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        return menu;
    }

}
