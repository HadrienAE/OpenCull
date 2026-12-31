using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private InventoryEntry[] _allPhotos = [];
    private IReadOnlyList<PhotoGroup> _groups = [];
    private Dictionary<string, InventoryEntry> _photosByPath = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, PhotoGroup> _groupByPath = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, PhotoGroup> _classificationGroups = new(StringComparer.OrdinalIgnoreCase);
    private bool _refreshingLibrary;
    private bool _updatingMembers;
    private InventoryEntry? SelectedEntry => _classificationScope == PhotoGrid ? PhotoGrid.SelectedItem as InventoryEntry
        : MembersList?.SelectedItem as InventoryEntry ?? PhotoGrid.SelectedItem as InventoryEntry;
    public static readonly DependencyProperty GroupSizesProperty = DependencyProperty.Register(nameof(GroupSizes),
        typeof(IReadOnlyDictionary<string, int>), typeof(MainWindow));
    public IReadOnlyDictionary<string, int>? GroupSizes { get => (IReadOnlyDictionary<string, int>?)GetValue(GroupSizesProperty); private set => SetValue(GroupSizesProperty, value); }
    public static readonly DependencyProperty StackMembersProperty = DependencyProperty.Register(nameof(StackMembers),
        typeof(IReadOnlyDictionary<string, IReadOnlyList<string>>), typeof(MainWindow));
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? StackMembers { get => (IReadOnlyDictionary<string, IReadOnlyList<string>>?)GetValue(StackMembersProperty); private set => SetValue(StackMembersProperty, value); }

    private void SetLibraryEntries(InventoryEntry[] entries)
    {
        _undo.Clear();
        _redo.Clear();
        ResetQuery();
        _allPhotos = entries;
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed || !ReferenceEquals(_allPhotos, entries) || !PhotoGrid.IsVisible) { return; }
            FindThumbnailPanel(PhotoGrid)?.InvalidateMeasure();
            PhotoGrid.UpdateLayout();
            if (PhotoGrid.SelectedItem is { } selected) { PhotoGrid.ScrollIntoView(selected); }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        _classificationSummary.Reset(entries.Select(entry => entry.Photo!));
        _photosByPath = entries.ToDictionary(entry => entry.Photo!.JpegPath, StringComparer.OrdinalIgnoreCase);
        var covered = _groups.SelectMany(group => group.Members).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _groups = _groups.Concat(entries.Where(entry => !covered.Contains(entry.Photo!.JpegPath))
            .Select(entry => new PhotoGroup(Guid.NewGuid().ToString("N"), [entry.Photo!.JpegPath], false))).ToArray();
        RebuildLibrary();
    }

    private static string LibraryCount(int visible, int total, int stacks)
    {
        var prefix = visible == total ? "" : $"{visible:N0} / ";
        var count = total == 1 ? UiText.Get("1 photo") : UiText.Format($"{total:N0} photos");
        return prefix + count + (stacks == 0 ? "" : stacks == 1 ? UiText.Get(" · 1 groupe") : UiText.Format($" · {stacks:N0} groupes"));
    }

    private void RebuildLibrary()
    {
        var selected = SelectedEntry?.Photo?.JpegPath;
        var visible = QueryEntries().Where(entry => _filter.Matches(entry.Photo!)).ToArray();
        var paths = visible.Select(entry => entry.Photo!.JpegPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Navigation follows the filter, while library edits always address the full catalog group.
        var catalogGroups = _groups.Select(group => group with { Members = group.Members.Where(_photosByPath.ContainsKey).ToArray() })
            .Where(group => group.Members.Any(paths.Contains)).ToArray();
        _classificationGroups = catalogGroups.SelectMany(group => group.Members.Select(path => (path, group)))
            .ToDictionary(item => item.path, item => item.group, StringComparer.OrdinalIgnoreCase);
        var filteredGroups = catalogGroups.Select(group => group with { Members = group.Members.Where(paths.Contains).ToArray() }).ToArray();
        _groupByPath = filteredGroups.SelectMany(group => group.Members.Select(path => (path, group)))
            .Where(item => _photosByPath.ContainsKey(item.path)).ToDictionary(item => item.path, item => item.group, StringComparer.OrdinalIgnoreCase);
        GroupInfo.Text = LibraryCount(visible.Length, _allPhotos.Length, catalogGroups.Count(group => group.Members.Count > 1));
        GroupSizes = _groupByPath.ToDictionary(item => item.Key, item => _classificationGroups[item.Key].Members.Count, StringComparer.OrdinalIgnoreCase);
        StackMembers = filteredGroups.Where(group => group.Members.Count > 1)
            .ToDictionary(group => group.Members[0], group => group.Members, StringComparer.OrdinalIgnoreCase);
        var representatives = visible.Where(entry => !_groupByPath.TryGetValue(entry.Photo!.JpegPath, out var group)
            || string.Equals(group.Members[0], entry.Photo.JpegPath, StringComparison.OrdinalIgnoreCase)).ToArray();
        representatives = ArrangeSections(_query.Sort(representatives, FactsFor));
        _navigationEntries = representatives.SelectMany(entry => _groupByPath.TryGetValue(entry.Photo!.JpegPath, out var group)
            ? group.Members.Select(path => _photosByPath[path]) : [entry]).ToArray();
        _navigationIndices = _navigationEntries.Select((entry, index) => (entry.Photo!.JpegPath, index))
            .ToDictionary(item => item.JpegPath, item => item.index, StringComparer.OrdinalIgnoreCase);
        RefreshStackDecisions(rebuild: true);
        _refreshingLibrary = true;
        try
        {
            PhotoGrid.ItemsSource = representatives;
            if (selected != null && !_navigationIndices.ContainsKey(selected)) { selected = null; }
            SelectLibraryPhoto(selected);
        }
        finally { _refreshingLibrary = false; }
        ShowGroupMembers(selected);
        UpdateFilterCounts();
        if (SelectedEntry is null) { _displayCancellation?.Cancel(); ClearPreview(); }
        UpdateClassificationControls();
    }

    private void SelectLibraryPhoto(string? path)
    {
        var representative = path is not null && _groupByPath.TryGetValue(path, out var group) ? group.Members[0] : path;
        PhotoGrid.SelectedItem = representative is not null && _groupByPath.ContainsKey(representative)
            ? _photosByPath.GetValueOrDefault(representative) : null;
        ShowGroupMembers(path);
    }

    private void ShowGroupMembers(string? selectedPath = null)
    {
        if (MembersList is null) { return; }
        _updatingMembers = true;
        try
        {
            var path = (PhotoGrid.SelectedItem as InventoryEntry)?.Photo?.JpegPath;
            var members = path is not null && _groupByPath.TryGetValue(path, out var group) && _classificationGroups[path].Members.Count > 1
                ? group.Members.Where(_photosByPath.ContainsKey).Select(member => _photosByPath[member]).ToArray() : [];
            MembersList.ItemsSource = members;
            MembersList.SelectedItem = _classificationScope == PhotoGrid ? null : members.FirstOrDefault(entry => string.Equals(entry.Photo!.JpegPath, selectedPath, StringComparison.OrdinalIgnoreCase));
            GroupPanel.Visibility = members.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            FitColumns();
            var total = members.Length > 0 ? _classificationGroups[path!].Members.Count : 0;
            GroupHeading.Text = total == members.Length ? UiText.Format($"GROUPE · {total} PHOTOS") : UiText.Format($"GROUPE · {members.Length} / {total}");
        }
        finally { _updatingMembers = false; }
        UpdateKeepButton();
    }

    private async void Members_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingMembers || _refreshingLibrary || !ReferenceEquals(e.Source, MembersList)) { return; }
        _classificationScope = MembersList;
        UpdateClassificationControls();
        _nativeSize = false;
        QueueProgressSave();
        await ShowSelectionAsync();
    }

    private void UpdateKeepButton()
    {
        if (KeepOnlyButton is null) { return; }
        KeepOnlyButton.IsEnabled = MembersList.Items.Count > 1 && !_inventoryBusy && !_closingAttempt && !_closed;
    }

    private bool CanKeepOnlySelected => CanClassify && HasRejectionCategory && MembersList.Items.Count > 1
        && MembersList.SelectedItems.Count == 1
        && MembersList.Items.Cast<InventoryEntry>().All(entry => !_validatedPhotoPaths.Contains(entry.Photo!.JpegPath));

    private void KeepOnly_Click(object sender, RoutedEventArgs e)
    {
        if (KeepOnlyButton.IsEnabled)
        {
            StartStackComparison(MembersList.Items.Cast<InventoryEntry>().Select(entry => entry.Photo!.JpegPath).ToArray());
        }
    }

    internal Task KeepOnlySelectedAsync()
    {
        if (!CanKeepOnlySelected || MembersList.SelectedItem is not InventoryEntry chosen) { return Task.CompletedTask; }
        var others = MembersList.Items.Cast<InventoryEntry>().Where(entry => !ReferenceEquals(entry, chosen)).Select(entry => entry.Photo!).ToArray();
        return RejectPhotosAsync(others);
    }

    private Task RejectPhotosAsync(LogicalPhoto[] others)
    {
        var rejected = _categoryPreferences.Categories.Select((category, index) => (category.Id, Code: (PhotoCategory)(index + 1)))
            .Single(category => category.Id == CategoryDefinitions.LegacyId(PhotoCategory.Rejected)).Code;
        return ApplySelectionDecisionAsync(others, rejected, null);
    }

    internal GroupingLevel CurrentGroupingLevel { get; private set; } = GroupingLevel.High;

    private async Task<(IReadOnlyList<PhotoGroup> Groups, int Warnings)> AnalyzeGroupsAsync(GroupingLevel level, CancellationToken token)
    {
        var result = await ReadGroupingFeaturesAsync(_allPhotos, token);
        var features = result.Features;
        UpdateLibraryLoading(4, UiText.Get("Formation des groupes"), UiText.Format($"Comparaison visuelle de {features.Count:N0} photos"));
        var groups = await Task.Run(() => new PhotoGrouping().Analyze(features, _groups, token, level), token);
        return (groups, result.Warnings);
    }

    private async Task AnalyzeImportedGroupsAsync(CancellationToken token)
    {
        var result = await AnalyzeGroupsAsync(CurrentGroupingLevel, token);
        _groups = result.Groups;
        RebuildLibrary();
        GroupInfo.Text = LibraryCount(_allPhotos.Length, _allPhotos.Length, _groups.Count(group => group.Members.Count > 1))
            + (result.Warnings > 0 ? UiText.Format($" · {result.Warnings} lectures indisponibles") : "");
    }

    internal async Task RegroupAsync(GroupingLevel level)
    {
        if (_project is not { } project || CurrentGroupingLevel == level || !CanClassify || _closingAttempt) { return; }
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        SetBusy(true);
        BeginLibraryLoading(UiText.Get("Regroupement des photos"));
        try
        {
            if (!await FlushSavesAsync()) { return; }
            var result = await AnalyzeGroupsAsync(level, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            UpdateLibraryLoading(5, UiText.Get("Enregistrement"), UiText.Get("Mise à jour des groupes automatiques…"));
            await project.SaveGroupsAsync(result.Groups, level);
            if (_closed) { return; }
            CurrentGroupingLevel = level;
            _groups = result.Groups;
            RebuildLibrary();
            StatusText.Text = result.Warnings == 0 ? "" : UiText.Format($"{result.Warnings} photos non analysées.");
            await ShowSelectionAsync();
        }
        catch (OperationCanceledException) { StatusText.Text = UiText.Get("Analyse annulée. Les groupes précédents sont conservés."); }
        catch (Exception error) { StatusText.Text = UiText.Get("Regroupement impossible : ") + error.Message; }
        finally { EndLibraryLoading(); _scanCancellation = null; SetBusy(false); }
    }

    internal Task MergeSelectedGroupsAsync()
    {
        if (!CanClassify || _project is null) { return Task.CompletedTask; }
        var ids = PhotoGrid.SelectedItems.Cast<InventoryEntry>().Select(entry => _groupByPath[entry.Photo!.JpegPath].Id).ToArray();
        return SaveGroupCorrectionAsync(PhotoGrouping.Merge(_groups, ids));
    }

    internal Task SplitSelectedMembersAsync()
    {
        if (!CanClassify || _project is null || MembersList.SelectedItems.Count == 0) { return Task.CompletedTask; }
        var path = ((InventoryEntry)MembersList.SelectedItem).Photo!.JpegPath;
        return SaveGroupCorrectionAsync(PhotoGrouping.Split(_groups, _groupByPath[path].Id,
            MembersList.SelectedItems.Cast<InventoryEntry>().Select(entry => entry.Photo!.JpegPath)));
    }

    private async Task SaveGroupCorrectionAsync(IReadOnlyList<PhotoGroup> groups)
    {
        if (_project is not { } project) { return; }
        _decisionSaving = true;
        UpdateSessionControls();
        try
        {
            await EnqueueSave(() => project.SaveGroupsAsync(groups), () =>
            {
                _groups = groups;
                RebuildLibrary();
                _saveError = null;
                UpdateClassificationControls();
            }, exception => _saveError = UiText.Get("Correction des groupes non enregistrée : ") + exception.Message);
            if (ReferenceEquals(_groups, groups)) { await ShowSelectionAsync(); }
        }
        finally { _decisionSaving = false; UpdateSessionControls(); }
    }
}
