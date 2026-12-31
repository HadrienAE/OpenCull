using OpenCull.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenCull.App;

public sealed partial class PreferencesWindow
{
    private readonly KeyboardShortcuts _shortcuts;
    private Dictionary<string, ShortcutGesture?[]> _shortcutDraft;
    private readonly TabControl _tabs = new();
    private Action? _rebuildShortcutRows;

    internal bool ResetShortcuts(Func<bool> confirm)
    {
        if (!confirm()) { return false; }
        _shortcutDraft.Clear(); _error.Text = ""; _rebuildShortcutRows?.Invoke();
        return true;
    }

    private TabItem CreateShortcutsTab()
    {
        var panel = new StackPanel { Margin = new Thickness(4, 12, 8, 4) };
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var tab = new TabItem { Header = UiText.Get("Raccourcis"), Content = scroll };
        void Rebuild()
        {
            panel.Children.Clear();
            var definitions = Definitions;
            panel.Children.Add(new TextBlock
            {
                Text = UiText.Get("Cliquez sur un emplacement, puis tapez le raccourci. La croix le retire."),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            foreach (var section in KeyboardShortcuts.Actions.GroupBy(action => action.Section))
            {
                var header = CreateRow();
                header.Margin = new Thickness(0, 14, 0, 6);
                header.Children.Add(new TextBlock { Text = section.Key, FontSize = 14, FontWeight = FontWeights.SemiBold });
                for (var index = 0; index < 2; index++)
                {
                    var title = new TextBlock { Text = index == 0 ? UiText.Get("Principal") : UiText.Get("Secondaire") };
                    title.SetResourceReference(StyleProperty, "SectionTitle");
                    Grid.SetColumn(title, index + 1);
                    header.Children.Add(title);
                }
                panel.Children.Add(header);
                foreach (var action in section)
                {
                    var row = CreateRow();
                    var label = action.Label;
                    if (action.Id.StartsWith("category", StringComparison.Ordinal) && int.TryParse(action.Id[8..], out var slot) && slot > 0)
                    { label += slot <= definitions.Count ? " — " + definitions[slot - 1].Name : UiText.Get(" — (non utilisée)"); }
                    row.Children.Add(new TextBlock { Text = label, ToolTip = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                    AddSlot(row, action.Id, label, 0);
                    AddSlot(row, action.Id, label, 1);
                    panel.Children.Add(row);
                }
            }
        }
        _rebuildShortcutRows = Rebuild;
        Rebuild();
        return tab;
    }

    private static Grid CreateRow()
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        return row;
    }

    private void AddSlot(Grid row, string id, string label, int index)
    {
        var cell = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
        var capture = new Button { Padding = new Thickness(6, 2, 6, 2) };
        var clear = new Button { Content = "×", Width = 26, Padding = new Thickness(0), ToolTip = UiText.Get("Retirer ce raccourci") };
        clear.SetResourceReference(StyleProperty, "QuietButton");
        var name = (index == 0 ? UiText.Get("Raccourci principal") : UiText.Get("Raccourci secondaire")) + " · " + label;
        AutomationProperties.SetName(capture, name);
        AutomationProperties.SetName(clear, UiText.Get("Retirer · ") + name);
        DockPanel.SetDock(clear, Dock.Right);
        cell.Children.Add(clear);
        cell.Children.Add(capture);
        Grid.SetColumn(cell, index + 1);
        row.Children.Add(cell);

        var capturing = false;
        void Refresh()
        {
            capturing = false;
            capture.ClearValue(BorderBrushProperty);
            var gesture = KeyboardShortcuts.GetSlots(id, _shortcutDraft).ElementAtOrDefault(index);
            var text = gesture?.ToString() ?? UiText.Get("Non attribué");
            capture.Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
            capture.ToolTip = gesture is null ? UiText.Get("Attribuer un raccourci") : UiText.Format($"{text} - Modifier le raccourci");
            capture.SetResourceReference(ForegroundProperty, gesture is null ? "Muted" : "Ink");
            clear.Visibility = gesture is null ? Visibility.Hidden : Visibility.Visible;
        }
        void Assign(ShortcutGesture? gesture)
        {
            try
            {
                _shortcutDraft = KeyboardShortcuts.EditSlot(_shortcutDraft, id, index, gesture);
                _error.Text = "";
                Refresh();
            }
            catch (Exception exception) { _error.Text = exception.Message; }
        }
        Refresh();
        capture.Click += (_, _) =>
        {
            capturing = true;
            capture.SetResourceReference(BorderBrushProperty, "Accent");
            capture.Content = UiText.Get("Appuyez sur une touche…");
        };
        capture.LostKeyboardFocus += (_, _) => Refresh();
        capture.PreviewKeyDown += (_, e) =>
        {
            if (!capturing) { return; }
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab) { return; }
            e.Handled = true;
            if (e.IsRepeat || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift) { return; }
            Assign(new ShortcutGesture(key, Keyboard.Modifiers));
        };
        clear.Click += (_, _) => Assign(null);
    }
}
