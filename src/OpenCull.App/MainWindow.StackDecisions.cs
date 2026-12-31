using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private ListBox? _classificationScope;

    private LogicalPhoto[] SelectedClassificationTargets()
    {
        if (_classificationScope == MembersList && MembersList.SelectedItems.Count > 0
            || _classificationScope is null && MembersList.SelectedItem is not null)
        { return MembersList.SelectedItems.Cast<InventoryEntry>().Select(entry => entry.Photo!).ToArray(); }
        return PhotoGrid.SelectedItems.Cast<InventoryEntry>().SelectMany(entry => ClassificationTargets(entry, true))
            .DistinctBy(photo => photo.JpegPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async void ClassificationScope_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list || ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is not ListBoxItem item) { return; }
        _classificationScope = list;
        var returnToStack = list == PhotoGrid && item.IsSelected && MembersList.SelectedItem is not null;
        if (returnToStack)
        {
            _updatingMembers = true;
            try { MembersList.SelectedItems.Clear(); }
            finally { _updatingMembers = false; }
        }
        UpdateClassificationControls();
        if (returnToStack) { QueueProgressSave(); await ShowSelectionAsync(); }
    }

    private Task ClassifySelectedAsync(PhotoCategory? category, int? rating) =>
        ApplySelectionDecisionAsync(SelectedClassificationTargets(), category, rating);

    public static readonly DependencyProperty StackDecisionsProperty = DependencyProperty.Register(nameof(StackDecisions), typeof(IReadOnlyDictionary<string, StackDecision>), typeof(MainWindow));
    public IReadOnlyDictionary<string, StackDecision>? StackDecisions { get => (IReadOnlyDictionary<string, StackDecision>?)GetValue(StackDecisionsProperty); private set => SetValue(StackDecisionsProperty, value); }
    private readonly HashSet<string> _dirtyDecisionGroups = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, StackDecision> _stackDecisions = new(StringComparer.OrdinalIgnoreCase);

    private void RefreshStackDecisions(bool rebuild = false)
    {
        if (rebuild) { _stackDecisions = new(StringComparer.OrdinalIgnoreCase); }
        var groups = rebuild ? _classificationGroups.Values.DistinctBy(group => group.Id)
            : _dirtyDecisionGroups.Select(path => _classificationGroups.GetValueOrDefault(path)).OfType<PhotoGroup>().DistinctBy(group => group.Id);
        foreach (var group in groups)
        {
            var photos = group.Members.Select(path => _photosByPath[path].Photo!).ToArray();
            var representative = group.Members.First(_groupByPath.ContainsKey);
            var summary = new StackDecision(photos.All(photo => photo.CategoryId == photos[0].CategoryId) ? (int)photos[0].Category : null,
                photos.All(photo => photo.Rating == photos[0].Rating) ? photos[0].Rating : null,
                photos.Length, photos.Length - _groupByPath[representative].Members.Count);
            _stackDecisions[representative] = summary;
        }
        _dirtyDecisionGroups.Clear();
        // Replace the DP value without cloning the full catalog after every decision.
        ClearValue(StackDecisionsProperty); StackDecisions = _stackDecisions;
    }

    private LogicalPhoto[] ClassificationTargets(InventoryEntry entry, bool wholeStack) =>
        wholeStack && _classificationGroups.TryGetValue(entry.Photo!.JpegPath, out var group)
            ? group.Members.Select(path => _photosByPath[path].Photo!).ToArray() : [entry.Photo!];

    private static bool IsLibraryEditor(DependencyObject element)
    {
        for (var parent = element; parent is not null; parent = VisualTreeHelper.GetParent(parent))
        { if (parent is ListBox list) { return list.Name == "PhotoGrid"; } }
        return false;
    }

    private async void ThumbnailCategory_Requested(object sender, CategoryRequestedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: InventoryEntry entry } element)
        { await ApplySelectionDecisionAsync(ClassificationTargets(entry, IsLibraryEditor(element)), e.Category, null); }
    }
}
