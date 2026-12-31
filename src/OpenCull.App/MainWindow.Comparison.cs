using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    public static readonly DependencyProperty ComparisonAPathProperty = DependencyProperty.Register(nameof(ComparisonAPath), typeof(string), typeof(MainWindow));
    public static readonly DependencyProperty ComparisonBPathProperty = DependencyProperty.Register(nameof(ComparisonBPath), typeof(string), typeof(MainWindow));
    public string? ComparisonAPath { get => (string?)GetValue(ComparisonAPathProperty); private set => SetValue(ComparisonAPathProperty, value); }
    public string? ComparisonBPath { get => (string?)GetValue(ComparisonBPathProperty); private set => SetValue(ComparisonBPathProperty, value); }
    internal ComparisonView? ActiveComparison { get; private set; }
    internal Task ComparisonLoading { get; private set; } = Task.CompletedTask;
    private string? _comparisonA;
    private string? _comparisonB;

    private LogicalPhoto[] ComparisonSelection()
    {
        var list = _classificationScope == PhotoGrid ? PhotoGrid : NavigationList;
        return list.SelectedItems.Cast<InventoryEntry>().Select(item => item.Photo!).ToArray();
    }

    private void AddComparisonActions(ItemsControl menu, LogicalPhoto[] selection)
    {
        void Choice(string label, bool enabled, Action action, string? shortcut = null)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            if (shortcut != null) { item.InputGestureText = KeyboardShortcuts.Current.Hint(shortcut); }
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var paired = _comparisonA != null && _comparisonB != null;
        Choice(selection.Length == 2 ? UiText.Get("Comparer les deux photos sélectionnées") : UiText.Get("Comparer A et B"),
            selection.Length == 2 || paired, () => CompareSelection(selection), "compare");
        menu.Items.Add(new Separator());
        Choice(UiText.Get("Définir comme référence (A)"), selection.Length == 1, () => AssignComparison(true, selection[0].JpegPath), "markA");
        Choice(UiText.Get("Définir comme candidate (B)"), selection.Length == 1, () => AssignComparison(false, selection[0].JpegPath), "markB");
        if (_comparisonA is null && _comparisonB is null) { return; }
        menu.Items.Add(new Separator());
        if (paired) { Choice(UiText.Get("Effacer A et B"), true, ResetComparison); }
        else { Choice((_comparisonA != null ? UiText.Get("Retirer A · ") : UiText.Get("Retirer B · ")) + Path.GetFileName(_comparisonA ?? _comparisonB), true, ResetComparison); }
    }

    private void CompareSelection(LogicalPhoto[] selection)
    {
        if (selection.Length == 2)
        {
            _comparisonA = selection[0].JpegPath;
            _comparisonB = selection[1].JpegPath;
            UpdateComparisonControls();
        }
        StartComparison();
    }

    internal void CaptureComparison(bool first)
    {
        if (SelectedEntry?.Photo is not { } photo) { return; }
        var current = first ? _comparisonA : _comparisonB;
        AssignComparison(first, string.Equals(current, photo.JpegPath, StringComparison.OrdinalIgnoreCase) ? null : photo.JpegPath);
    }

    private void AssignComparison(bool first, string? path)
    {
        EndComparison();
        if (first) { _comparisonA = path; } else { _comparisonB = path; }
        if (path != null && string.Equals(_comparisonA, _comparisonB, StringComparison.OrdinalIgnoreCase))
        {
            if (first) { _comparisonB = null; } else { _comparisonA = null; }
        }
        UpdateComparisonControls();
        if (_comparisonA != null && _comparisonB != null) { StartComparison(); }
    }

    private void StartComparison()
    {
        if (_comparisonA is not null && _comparisonB is not null)
        {
            ShowComparison(new ComparisonView(DisplayLoader, _comparisonA, _comparisonB));
        }
    }

    internal void StartStackComparison(IReadOnlyList<string> members, Func<string, int, bool>? confirm = null)
    {
        var comparison = new ComparisonView(DisplayLoader, members[0], members[1]);
        var project = _project;
        async Task<bool> RejectAsync(string[] paths)
        {
            if (ActiveComparison != comparison || project != _project || !HasRejectionCategory
                || paths.Any(path => !_photosByPath.ContainsKey(path) || _validatedPhotoPaths.Contains(path))) { return false; }
            var photos = paths.Select(path => _photosByPath[path].Photo!).ToArray();
            await RejectPhotosAsync(photos);
            return ActiveComparison == comparison && project == _project
                && photos.All(photo => photo.CategoryId == CategoryDefinitions.LegacyId(PhotoCategory.Rejected));
        }

        comparison.PairChanged += (reference, candidate) =>
        {
            if (ActiveComparison != comparison) { return; }
            ComparisonAPath = reference;
            ComparisonBPath = candidate;
            if (!_photosByPath.TryGetValue(candidate, out var entry) || !MembersList.Items.Contains(entry)) { return; }

            // Follow B without triggering the normal selection handler that exits comparison.
            _updatingMembers = true;
            try
            {
                _classificationScope = MembersList;
                MembersList.SelectedItem = entry;
                MembersList.ScrollIntoView(entry);
            }
            finally { _updatingMembers = false; }
            UpdateClassificationControls();
            QueueProgressSave();
            _ = ShowSelectionAsync(preserveComparison: true);
        };
        comparison.WinnerChosen += path =>
        {
            if (ActiveComparison != comparison) { return; }
            EndComparison();
            if (_navigationIndices.TryGetValue(path, out var index)) { Navigate(index - NavigationIndex); }
        };
        comparison.ConfigureStack(members, HasRejectionCategory, RejectAsync, confirm ?? ((path, count) =>
            ThemedWindow.Confirm(this,
                UiText.Format($"Conserver « {Path.GetFileName(path)} » sans modifier son classement ?\n\n") +
                UiText.Format($"Les autres photos de cette comparaison ({count}) seront classées comme rejetées. Aucun fichier ne sera supprimé."),
                UiText.Get("Conserver uniquement la référence"), UiText.Get("Confirmer")) == MessageBoxResult.Yes));
        ShowComparison(comparison, members[0], members[1]);
    }

    private void ShowComparison(ComparisonView comparison, string? reference = null, string? candidate = null)
    {
        EndComparison();
        ActiveComparison = comparison;
        if (reference != null)
        {
            ComparisonAPath = reference;
            ComparisonBPath = candidate;
        }
        comparison.OverviewChanged += Overview.Update;
        comparison.ExitRequested += (_, _) => EndComparison();
        ComparisonHost.Child = comparison;
        ComparisonHost.Visibility = Visibility.Visible;
        SinglePreview.Visibility = Visibility.Hidden;
        SingleActions.IsEnabled = false;
        SinglePreviewFooter.Visibility = Visibility.Collapsed;
        ComparisonLoading = comparison.InitializeAsync();
    }

    private void UpdateComparisonControls()
    {
        if (ActiveComparison?.KeyContext == ShortcutContext.Stack) { return; }
        ComparisonAPath = _comparisonA;
        ComparisonBPath = _comparisonB;
    }

    private void EndComparison()
    {
        if (ActiveComparison is { } comparison)
        {
            ActiveComparison = null;
            UpdateComparisonControls();
            comparison.OverviewChanged -= Overview.Update;
            ComparisonHost.Child = null;
            ComparisonHost.Visibility = Visibility.Collapsed;
            SinglePreview.Visibility = Visibility.Visible;
            Overview.Update(PhotoSurface);
            SingleActions.IsEnabled = true;
            SinglePreviewFooter.Visibility = Visibility.Visible;
            _ = comparison.StopAsync();
        }
    }

    private void ResetComparison()
    {
        EndComparison();
        _comparisonA = _comparisonB = null;
        UpdateComparisonControls();
    }
}
