using System.Windows;
using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.App;

public partial class MainWindow
{
    private readonly CategoryPreferences _defaults;
    private readonly Dictionary<PhotoFiles, CategoryPreferences> _formatSettings = new();

    private CategoryPreferences DefaultsFor(PhotoFiles formats)
    {
        if (formats == PhotoFiles.Pair) { return _defaults; }
        if (!_formatSettings.TryGetValue(formats, out var settings))
        {
            var path = System.IO.Path.Combine(ProfileDirectory, $"categories-{formats}.json");
            settings = SettingsRecovery.Categories(path, _defaults.Categories);
            _formatSettings.Add(formats, settings);
        }
        return settings;
    }

    private async Task RememberCategoriesAsync(IReadOnlyList<CategoryDefinition> categories, bool keepOriginals)
    {
        var settings = DefaultsFor(_lastDocument?.Folders.Available() ?? PhotoFiles.Pair);
        await settings.SaveAsync(categories, keepOriginals);
        if (settings != _defaults && _defaults.KeepOriginals != keepOriginals)
        { await _defaults.SaveAsync(_defaults.Categories, keepOriginals); }
    }
    private CategoryPreferences _categoryPreferences;
    private bool _categorySyncFailed;
    public static readonly DependencyProperty CategoryChoicesProperty = DependencyProperty.Register(nameof(CategoryChoices), typeof(IReadOnlyList<string>), typeof(MainWindow));
    public IReadOnlyList<string> CategoryChoices { get => (IReadOnlyList<string>)GetValue(CategoryChoicesProperty); private set => SetValue(CategoryChoicesProperty, value); }
    private IEnumerable<PhotoCategory> AvailableCategories => Enumerable.Range(0, _categoryPreferences.Categories.Count + 1).Select(index => (PhotoCategory)index);
    private string? CategoryId(PhotoCategory category) => category == PhotoCategory.Unclassified ? null : _categoryPreferences.Categories[(int)category - 1].Id;
    private bool HasRejectionCategory => _categoryPreferences.Categories.Any(category => category.Id == CategoryDefinitions.LegacyId(PhotoCategory.Rejected)
        && category.Move == PhotoFiles.None && category.Delete == (_lastDocument?.Folders.Available() ?? PhotoFiles.Pair));

    private void UpdateCategoryChoices()
    {
        CategoryChoices = new[] { UiText.Get("0 — Non catégorisée") }.Concat(_categoryPreferences.Categories.Select((category, index) => $"{index + 1} — {category.DisplayName}")).ToArray();
        _filter.Categories.Clear();
        _filter.Categories.UnionWith(AvailableCategories);
    }

    private async void Preferences_Click(object sender, RoutedEventArgs e)
    {
        var preferences = new PreferencesWindow(_categoryPreferences.Categories, ApplyCategoryPreferencesAsync,
            _categoryPreferences.KeepOriginals,
            groupingLevel: CanClassify ? CurrentGroupingLevel : null, formats: _lastDocument?.Folders.Available() ?? PhotoFiles.Pair,
            exportRatings: _defaults.ExportRatings, saveRatings: enabled => enabled == _defaults.ExportRatings
                ? Task.CompletedTask : _defaults.SaveAsync(_defaults.Categories, exportRatings: enabled)) { Owner = this };
        preferences.ShowModal();
        RefreshKeyboardHints();
        if (preferences.SavedGroupingLevel is { } level) { await RegroupAsync(level); }
    }

    private void RefreshKeyboardHints()
    {
        var shortcuts = KeyboardShortcuts.Current;
        FullScreenMenu.InputGestureText = shortcuts.Hint("fullScreen");
        FitButton.ToolTip = shortcuts.Describe("fit", UiText.Get("Ajuster et recentrer"));
        NativeButton.ToolTip = shortcuts.Describe("native", UiText.Get("Taille réelle"));
        ZoomInButton.ToolTip = shortcuts.Describe("zoomIn", UiText.Get("Agrandir"));
        ZoomOutButton.ToolTip = shortcuts.Describe("zoomOut", UiText.Get("Réduire"));
        MosaicModeButton.ToolTip = shortcuts.Describe("mosaic", UiText.Get("Afficher la grille"));
        ListModeButton.ToolTip = shortcuts.Describe("list", UiText.Get("Afficher la liste"));
        LeaveFull.ToolTip = shortcuts.Describe("fullScreen", UiText.Get("Quitter le plein écran"));
        PhotoSurface.ToolTip = UiText.Get("Clic pour zoomer ou ajuster · Glisser pour cadrer\nAprès zoom, glisser pour déplacer ou Maj + glisser pour recadrer");
        if (ActiveComparison is { } comparison) { comparison.RefreshKeyboardHints(); }
    }

    internal async Task ApplyCategoryPreferencesAsync(IReadOnlyList<CategoryDefinition> categories, bool keepOriginals)
    {
        var changed = !_categoryPreferences.Categories.SequenceEqual(categories) || _categoryPreferences.KeepOriginals != keepOriginals;
        if ((_validationPending || _renamePending || _mutationPending) && changed)
        {
            throw new InvalidOperationException(UiText.Get("Terminez l’opération sur les fichiers avant de modifier les catégories."));
        }
        if (!await FlushSavesAsync()) { throw new InvalidOperationException(UiText.Get("Réessayez la sauvegarde du projet avant de modifier les catégories.")); }
        if (!changed && !_categorySyncFailed) { return; }
        await RememberCategoriesAsync(categories, keepOriginals);
        if (!ReferenceEquals(_defaults, _categoryPreferences)) { await _categoryPreferences.SaveAsync(categories, keepOriginals); }
        SetBusy(true);
        try
        {
            UpdateCategoryChoices();
            if (_project is { } project)
            {
                // An interrupted authorized file plan keeps its persisted classification until recovery.
                if (!_validationPending && !_renamePending && !_mutationPending) { await project.ReconcileCategoriesAsync(categories, _categoryPreferences.RemovedIds, keepOriginals); }
                var document = await project.ReadAsync();
                CategoryDefinitions.Reconcile(document, categories, _categoryPreferences.RemovedIds);
                await DisplayDocumentAsync(document, await project.ReadGroupsAsync());
            }
            else { RebuildLibrary(); }
            _categorySyncFailed = false;
            _saveError = null;
        }
        catch (Exception exception)
        {
            _categorySyncFailed = true;
            _saveError = UiText.Get("Réglages enregistrés ; actualisation du projet à réessayer : ") + exception.Message;
            throw;
        }
        finally { SetBusy(false); UpdateClassificationControls(); UpdateSaveStatus(); }
    }
}
