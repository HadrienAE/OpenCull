using OpenCull.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenCull.App;

public partial class ShortcutHelpWindow : ThemedWindow
{
    private sealed record Entry(string Section, string Label, params string[] Keys);
    private readonly List<Entry> _entries = [
        new(UiText.Get("Général"), UiText.Get("Afficher les raccourcis"), "F1"),
        new(UiText.Get("Général"), UiText.Get("Enregistrer le projet"), "Ctrl+S"),
        new(UiText.Get("Général"), UiText.Get("Annuler le classement"), "Ctrl+Z"),
        new(UiText.Get("Général"), UiText.Get("Rétablir le classement"), "Ctrl+Y"),
        new(UiText.Get("Général"), UiText.Get("Masquer ou restaurer les panneaux"), "Tab"),
        new(UiText.Get("Général"), UiText.Get("Quitter le plein écran"), UiText.Get("Échap")),
        new(UiText.Get("Général"), UiText.Get("Fermer la fenêtre"), "Alt+F4")
    ];

    public ShortcutHelpWindow(IReadOnlyList<string> categories)
    {
        InitializeComponent();
        foreach (var action in KeyboardShortcuts.Actions)
        {
            var label = action.Label;
            if (action.Id.StartsWith("category", StringComparison.Ordinal) && int.TryParse(action.Id[8..], out int slot) && slot > 0)
            {
                label = slot < categories.Count ? categories[slot] : UiText.Format($"{label} · non utilisée");
            }
            var section = action.Section == UiText.Get("Navigation") ? UiText.Get("Photothèque") : action.Section;
            _entries.Add(new Entry(section, label, KeyboardShortcuts.Current.Gestures(action.Id).Select(g => g.ToString()).ToArray()));
        }
        _entries.Add(new(UiText.Get("Visualisation"), UiText.Get("Agrandir une zone après zoom"), UiText.Get("Maj + glisser")));
        Search.TextChanged += (_, _) => RenderResults();
        Loaded += (_, _) => Search.Focus();
        RenderResults();
    }

    private void ClearSearch(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Search.Focus();
    }

    private void RenderResults()
    {
        var term = Search.Text.Trim();
        Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LeftSections.Children.Clear();
        RightSections.Children.Clear();
        Results.ScrollToTop();
        int left = 0, right = 0;
        foreach (var section in _entries.Where(entry =>
            $"{entry.Section} {entry.Label} {string.Join(" ", entry.Keys)}".Contains(term, StringComparison.CurrentCultureIgnoreCase))
            .GroupBy(entry => entry.Section))
        {
            var column = left <= right ? LeftSections : RightSections;
            var header = new TextBlock { Text = section.Key, FontSize = 14, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, column.Children.Count == 0 ? 0 : 16, 0, 6) };
            header.SetResourceReference(ForegroundProperty, "Accent");
            column.Children.Add(header);
            foreach (var entry in section) { column.Children.Add(CreateRow(entry)); }
            if (column == LeftSections) { left += section.Count() + 2; }
            else { right += section.Count() + 2; }
        }
        NoMatches.Visibility = left == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static UIElement CreateRow(Entry entry)
    {
        var row = new DockPanel { MinHeight = 30, Margin = new Thickness(0, 1, 0, 1) };
        var keys = new WrapPanel { MaxWidth = 160, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(keys, Dock.Right);
        row.Children.Add(keys);
        if (entry.Keys.Length == 0)
        {
            var unassigned = new TextBlock { Text = UiText.Get("Non attribué"), FontSize = 11 };
            unassigned.SetResourceReference(ForegroundProperty, "Muted");
            keys.Children.Add(unassigned);
        }
        foreach (var key in entry.Keys)
        {
            var cap = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1, 1, 1, 2),
                Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(4, 1, 0, 1), MinWidth = 28,
                Child = new TextBlock { Text = key, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap } };
            cap.SetResourceReference(Border.BackgroundProperty, "Raised");
            cap.SetResourceReference(Border.BorderBrushProperty, "Line");
            keys.Children.Add(cap);
        }
        row.Children.Add(new TextBlock { Text = entry.Label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
