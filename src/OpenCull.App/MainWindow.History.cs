using System.Windows;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private enum EditKind { New, Undo, Redo }
    private sealed record HistoryEntry(PhotoDecision[] Decisions, bool AutoAdvanced);
    private readonly LinkedList<HistoryEntry> _undo = new();
    private readonly LinkedList<HistoryEntry> _redo = new();
    private (PhotoDecision[] Decisions, EditKind Kind)? _failedBatch;

    private async void Undo_Click(object sender, RoutedEventArgs e) => await ReplayAsync(true);
    private async void Redo_Click(object sender, RoutedEventArgs e) => await ReplayAsync(false);

    internal Task ReplayAsync(bool undo)
    {
        var entry = (undo ? _undo : _redo).Last;
        return entry is null ? Task.CompletedTask
            : ApplyBatchDecisionAsync(entry.Value.Decisions, undo ? EditKind.Undo : EditKind.Redo);
    }

    private bool ShouldAdvance(PhotoDecision before, PhotoDecision after) => _advanceMode switch
    {
        AutoAdvance.Category => after.Category != PhotoCategory.Unclassified && before.Category != after.Category,
        AutoAdvance.Rating => after.Rating > 0 && before.Rating != after.Rating,
        AutoAdvance.Both => after.Category != PhotoCategory.Unclassified && after.Rating > 0,
        _ => false
    };

    internal Task ApplySelectionDecisionAsync(LogicalPhoto[] photos, PhotoCategory? category, int? rating)
    {
        var decisions = photos.DistinctBy(photo => photo.JpegPath, StringComparer.OrdinalIgnoreCase)
            .Select(photo => new PhotoDecision(photo.JpegPath, category ?? photo.Category, rating ?? photo.Rating,
                category is null ? photo.CategoryId : CategoryId(category.Value)))
            .ToArray();
        return ApplyBatchDecisionAsync(decisions, EditKind.New);
    }

    private async Task ApplyBatchDecisionAsync(PhotoDecision[] decisions, EditKind kind)
    {
        if (_project is not { } project || decisions.Length == 0 || _inventoryBusy || _decisionSaving || _categorySyncFailed
            || _closingAttempt || _closed || _validationPending || _renamePending || _mutationPending || _failedBatch is not null
            || decisions.Any(item => _validatedPhotoPaths.Contains(item.Path) || !_photosByPath.ContainsKey(item.Path))) { return; }

        var before = decisions.Select(item => _photosByPath[item.Path].Photo!)
            .Select(photo => new PhotoDecision(photo.JpegPath, photo.Category, photo.Rating, photo.CategoryId)).ToArray();
        if (before.SequenceEqual(decisions)) { return; }
        bool IsCurrent() => ActiveComparison is null && NavigationIndex >= 0
            && PhotoGrid.SelectedItems.Count == 1 && MembersList.SelectedItems.Count <= 1
            && StringComparer.OrdinalIgnoreCase.Equals(SelectedEntry?.Photo?.JpegPath, decisions[0].Path);
        var advance = kind == EditKind.New && decisions.Length == 1 && ShouldAdvance(before[0], decisions[0]) && IsCurrent();
        _decisionSaving = true;
        UpdateSessionControls();
        try
        {
            await EnqueueSave(() => project.SaveCategoryDecisionsAsync(decisions), () =>
            {
                // Capture the next visible path before a filter can remove the edited photo.
                var returnOnUndo = kind == EditKind.Undo && _undo.Last!.Value.AutoAdvanced;
                var autoAdvanced = advance && IsCurrent();
                var next = autoAdvanced && NavigationIndex + 1 < _navigationEntries.Length
                    ? _navigationEntries[NavigationIndex + 1].Photo!.JpegPath : null;
                if (kind == EditKind.Undo) { _undo.RemoveLast(); }
                else if (kind == EditKind.Redo) { _redo.RemoveLast(); }
                else { _redo.Clear(); }
                var history = kind == EditKind.Undo ? _redo : _undo;
                history.AddLast(new HistoryEntry(before, autoAdvanced));
                if (history.Count > 100) { history.RemoveFirst(); }
                var membershipChanged = false;
                foreach (var item in decisions)
                {
                    membershipChanged |= CommitPhotoDecision(_photosByPath[item.Path].Photo!, item.Category, item.Rating, item.CategoryId);
                }
                _saveError = null;
                UpdateCommittedClassification(membershipChanged);
                var target = returnOnUndo ? decisions[0].Path : next;
                if (target is not null && ActiveComparison is null && _navigationIndices.TryGetValue(target, out var index))
                {
                    Navigate(index - NavigationIndex);
                }
            }, exception =>
            {
                _failedBatch = (decisions, kind);
                _saveError = UiText.Get("Classement non enregistré, valeurs précédentes conservées : ") + exception.Message;
                UpdateClassificationControls();
            });
        }
        finally
        {
            _decisionSaving = false;
            UpdateSessionControls();
        }
    }
}
