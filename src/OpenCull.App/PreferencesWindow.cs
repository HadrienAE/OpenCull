using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

public sealed partial class PreferencesWindow : ThemedWindow
{
    private readonly Func<bool, Task>? _saveRatings;
    private readonly CategoryEditor _editor;
    private readonly Button _save = new() { Content = UiText.Get("Enregistrer"), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _reset = new() { Content = UiText.Get("Réinitialiser") };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly Func<IReadOnlyList<CategoryDefinition>, bool, Task> _apply;
    private readonly TabItem _generalTab = new() { Header = UiText.Get("Général") };
    private readonly CheckBox _ratings = new()
    {
        Content = UiText.Get("Exporter les étoiles dans les JPEG et les fichiers XMP des RAW")
    };
    private readonly ComboBox _language = new() { MinWidth = 210, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly string _savedLanguage = LanguageSettings.Read();
    private bool _saving;
    internal GroupingLevel? SavedGroupingLevel { get; private set; }
    internal GroupingSelector Grouping { get; } = new();

    public PreferencesWindow(IReadOnlyList<CategoryDefinition> categories, Func<IReadOnlyList<CategoryDefinition>, bool, Task> apply, bool keepOriginals, KeyboardShortcuts? shortcuts = null, GroupingLevel? groupingLevel = null, PhotoFiles formats = PhotoFiles.Pair, bool exportRatings = true, Func<bool, Task>? saveRatings = null)
    {
        _ratings.IsChecked = exportRatings;
        _saveRatings = saveRatings;
        _shortcuts = shortcuts ?? KeyboardShortcuts.Current;
        _shortcutDraft = _shortcuts.Snapshot();
        _apply = apply;
        _editor = new(categories, false, keepOriginals, formats);
        _editor.ValidateDestinations(message => _error.Text = message);
        Title = UiText.Get("Préférences"); Width = 1120; Height = 660; MinWidth = 900; MinHeight = 440;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/OpenCull;component/Assets/OpenCull.ico"));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "Frame"); SetResourceReference(ForegroundProperty, "Ink");
        _save.SetResourceReference(StyleProperty, "PrimaryButton");
        _error.SetResourceReference(TextBlock.ForegroundProperty, "Error");
        var root = new DockPanel { Margin = new Thickness(16) };
        var footer = new StackPanel();
        footer.Children.Add(_error);
        var buttons = new DockPanel();
        _reset.SetResourceReference(StyleProperty, "QuietButton");
        buttons.Children.Add(_reset);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(actions);
        var cancel = new Button { Content = UiText.Get("Annuler") };
        cancel.Click += (_, _) => Close();
        actions.Children.Add(cancel); actions.Children.Add(_save); footer.Children.Add(buttons);
        _reset.Click += (_, _) =>
        {
            if (_tabs.SelectedItem is TabItem { Content: CategoryEditor }) { ResetCategories(); }
            else if (_tabs.SelectedItem == _generalTab)
            {
                _language.SelectedValue = LanguageSettings.SystemLanguage;
                _ratings.IsChecked = true;
            }
            else if (_tabs.SelectedItem is TabItem { Content: GroupingSelector }) { Grouping.Level = GroupingLevel.High; }
            else
            {
                ResetShortcuts(() => ThemedWindow.Confirm(this,
                    UiText.Get("Restaurer tous les raccourcis par défaut ? Les changements seront appliqués après Enregistrer."),
                    UiText.Get("Raccourcis"), UiText.Get("Restaurer"), warning: false) == MessageBoxResult.Yes);
            }
        };
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var tabs = _tabs;
        Grouping.Margin = new Thickness(12);
        Grouping.IsEnabled = groupingLevel.HasValue;
        Grouping.Level = groupingLevel ?? GroupingLevel.High;
        Grouping.ShowProjectNotice(groupingLevel.HasValue);
        var groupingTab = new TabItem { Header = UiText.Get("Groupement"), Content = Grouping };
        var shortcutsTab = CreateShortcutsTab();
        _generalTab.Content = CreateGeneralSettings();
        tabs.Items.Add(_generalTab);
        tabs.Items.Add(new TabItem { Header = UiText.Get("Catégories"), Content = _editor });
        tabs.Items.Add(groupingTab);
        tabs.Items.Add(shortcutsTab);
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs)) { return; }
            _reset.IsEnabled = tabs.SelectedItem != groupingTab || groupingLevel.HasValue;
            _reset.Content = tabs.SelectedItem == shortcutsTab ? UiText.Get("Restaurer les raccourcis par défaut…") : UiText.Get("Réinitialiser");
            if (tabs.SelectedItem == shortcutsTab) { _rebuildShortcutRows?.Invoke(); }
        };
        root.Children.Add(tabs);
        var background = new Grid(); background.SetResourceReference(Panel.BackgroundProperty, "Frame"); background.Children.Add(root); Content = background;
        _save.Click += async (_, _) => await SaveAsync();
        PreviewKeyDown += (_, e) => { if (_saving) { e.Handled = true; } };
        Closing += (_, e) => { if (_saving) { e.Cancel = true; } };
    }

    private ScrollViewer CreateGeneralSettings()
    {
        var panel = new StackPanel
        {
            Margin = new Thickness(20), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left
        };

        void Heading(string text) => panel.Children.Add(new TextBlock
        {
            Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12)
        });

        void Hint(string text)
        {
            var hint = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            panel.Children.Add(hint);
        }

        Heading(UiText.Get("Langue de l’interface"));
        _language.DisplayMemberPath = "Value";
        _language.SelectedValuePath = "Key";
        _language.ItemsSource = LanguageSettings.Choices;
        _language.SelectedValue = _savedLanguage;
        System.Windows.Automation.AutomationProperties.SetName(_language, UiText.Get("Langue de l’interface"));
        panel.Children.Add(_language);
        Hint(UiText.Get("Les modifications prendront effet au prochain démarrage d’OpenCull."));

        panel.Children.Add(new Separator { Margin = new Thickness(0, 22, 0, 22) });
        Heading(UiText.Get("Métadonnées"));
        panel.Children.Add(_ratings);
        Hint(UiText.Get("Seuls les fichiers copiés ou déplacés vers une destination reçoivent les étoiles. ") +
            UiText.Get("Une photo sans note conserve ses métadonnées. Les fichiers RAW restent inchangés."));

        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    internal IReadOnlyList<CategoryDefinition> Definitions => _editor.Definitions;
    internal void MoveRow(int from, int to) => _editor.MoveRow(from, to);
    internal void RemoveRow(int index) => _editor.RemoveRow(index);
    internal void ResetCategories()
    {
        _editor.ResetCategories();
        _error.Text = UiText.Get("Catégories par défaut restaurées. Confirmez pour les appliquer.");
    }

    internal async Task<bool> SaveAsync()
    {
        if (_saving) { return false; }
        var level = Grouping.IsEnabled ? Grouping.Level : (GroupingLevel?)null;
        _saving = true; _save.IsEnabled = _reset.IsEnabled = false;
        // Disabled WPF controls can switch to the system white background.
        // Lock interaction without changing the controls' visual state.
        var resetEnabled = _tabs.SelectedItem is not TabItem { Content: GroupingSelector } || Grouping.IsEnabled;
        _tabs.IsHitTestVisible = false;
        System.Windows.Input.Keyboard.ClearFocus();
        try
        {
            var definitions = Definitions;
            CategoryDefinitions.Validate(definitions);
            KeyboardShortcuts.Validate(_shortcutDraft);
            await _apply(definitions, _editor.KeepOriginals);
            if (_saveRatings != null) { await _saveRatings(_ratings.IsChecked == true); }
            await Task.Run(() => _shortcuts.Save(_shortcutDraft));
            if (_language.SelectedValue is string language && language != _savedLanguage)
            {
                LanguageSettings.Save(language);
            }
            SavedGroupingLevel = level;
            _saving = false;
            Close();
            return true;
        }
        catch (Exception exception) { _error.Text = exception.Message; return false; }
        finally { _saving = false; _tabs.IsHitTestVisible = true; _save.IsEnabled = true; _reset.IsEnabled = resetEnabled; }
    }

}
