using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Automation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenCull.Core;
using Microsoft.Win32;

namespace OpenCull.App;

internal sealed partial class CategoryEditor : UserControl
{
    private readonly ObservableCollection<CategoryRow> _rows;
    private readonly ListBox _list = new() { AllowDrop = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly Button _add = new() { Content = UiText.Get("+  Ajouter une catégorie") };
    private readonly CheckBox _keepOriginals = new() { Content = UiText.Get("Conserver les originaux"), FontWeight = FontWeights.SemiBold };
    internal bool KeepOriginals => _keepOriginals.IsChecked == true;
    private readonly List<(CategoryRow Row, TextBox Field, Border Highlight)> _destinations = [];
    private readonly TextBlock _transferTitle;
    private readonly TextBlock _removalTitle;
    private Action<string>? _showDestinationError;
    private Point _dragStart;
    private readonly ScrollViewer _categoryScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    internal PhotoFiles Formats { get; }

    private IEnumerable<CategoryDefinition> Adapt(IEnumerable<CategoryDefinition> categories)
    {
        foreach (var category in categories)
        {
            if (Formats == PhotoFiles.Pair) { yield return category; continue; }
            if (category.Move != PhotoFiles.None && (category.Move & Formats) == 0) { continue; }
            yield return category with { Move = category.Move & Formats, Delete = category.Delete & Formats };
        }
    }

    public CategoryEditor(IReadOnlyList<CategoryDefinition> categories, bool creating, bool keepOriginals, PhotoFiles formats = PhotoFiles.Pair)
    {
        Formats = formats;
        _rows = new(Adapt(categories).Select(category => new CategoryRow(category)));
        var content = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var explanation = new TextBlock
        {
            Text = UiText.Get("Pendant le tri, attribuez une catégorie à chaque photo. Définissez ici les actions à appliquer lors de l’export."),
            TextAlignment = TextAlignment.Left, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
            FontSize = 14, Margin = new Thickness(4, 0, 4, 12)
        };
        explanation.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        DockPanel.SetDock(explanation, Dock.Top);
        content.Children.Add(explanation);
        var intro = new TextBlock
        {
            Text = UiText.Get("Saisissez un chemin complet ou ./Export pour créer un sous-dossier dans chaque dossier importé."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 8, 0)
        };
        if (!creating) { intro.Text += UiText.Get(" Faites glisser les poignées pour réordonner les catégories."); }
        intro.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        intro.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_add, Dock.Right);
        header.Children.Add(_add);
        header.Children.Add(intro);
        DockPanel.SetDock(header, Dock.Top);
        _keepOriginals.IsChecked = keepOriginals;
        var protection = new Border
        {
            CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1),
            Margin = new Thickness(4, 0, 4, 8), Padding = new Thickness(12, 8, 12, 9)
        };
        protection.SetResourceReference(Border.BackgroundProperty, "Raised");
        var description = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        };
        description.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        protection.Child = new StackPanel { Children = { _keepOriginals, description } };
        var headings = CreateRowGrid();
        headings.Margin = new Thickness(10, 0, 10, 2);
        TextBlock Header(int column, string title)
        {
            var label = new TextBlock { Text = title, FontSize = 11, Margin = new Thickness(4, 0, 0, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(label, column);
            headings.Children.Add(label);
            return label;
        }
        Header(2, UiText.Get("Catégorie"));
        _transferTitle = Header(3, "");
        _removalTitle = Header(4, "");
        Header(5, UiText.Get("Destination"));
        void UpdateProtection()
        {
            _transferTitle.Text = KeepOriginals ? UiText.Get("Copier") : UiText.Get("Déplacer");
            _removalTitle.Text = KeepOriginals ? UiText.Get("Retirer de la photothèque") : UiText.Get("Supprimer");
            protection.SetResourceReference(Border.BorderBrushProperty, KeepOriginals ? "Accent" : "Grip");
            description.Text = KeepOriginals
                ? UiText.Get("OpenCull copie les fichiers sélectionnés. Les fichiers retirés de la photothèque restent sur le disque.")
                : UiText.Get("À l’export, OpenCull déplace ou supprime les originaux selon les règles de chaque catégorie.");
            AutomationProperties.SetHelpText(_keepOriginals, description.Text);
        }
        _keepOriginals.Checked += (_, _) => UpdateProtection();
        _keepOriginals.Unchecked += (_, _) => UpdateProtection();
        UpdateProtection();
        DockPanel.SetDock(protection, Dock.Top);
        content.Children.Add(protection);
        content.Children.Add(header);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        var listHost = new Grid();
        listHost.Children.Add(_list);
        _dropLine.SetResourceReference(Border.BackgroundProperty, "Accent");
        listHost.Children.Add(_dropLine);
        DockPanel.SetDock(headings, Dock.Top);
        content.Children.Add(headings);
        _categoryScroll.Content = listHost;
        content.Children.Add(_categoryScroll);
        Content = content;
        _add.Click += (_, _) =>
        {
            if (_rows.Count >= CategoryDefinitions.Maximum) { return; }
            _rows.Add(new CategoryRow(new(Guid.NewGuid().ToString("N"), UiText.Get("Nouvelle catégorie"), PhotoFiles.None, PhotoFiles.None))); RebuildRows();
        };
        PreviewMouseMove += DragRow_MouseMove;
        PreviewMouseLeftButtonUp += FinishDrag;
        LostMouseCapture += (_, _) => { if (!IsMouseCaptured) { EndDrag(); } };
        PreviewKeyDown += (_, e) =>
        {
            if (_draggedRow is not null && e.Key == Key.Escape) { EndDrag(); e.Handled = true; }
        };
        Unloaded += (_, _) => EndDrag();
        RebuildRows();
    }

    internal IReadOnlyList<CategoryDefinition> Definitions => _rows.Select(row => row.Definition).ToArray();
    internal void MoveRow(int from, int to) { _rows.Move(from, to); RebuildRows(); }
    internal void RemoveRow(int index) { _rows.RemoveAt(index); RebuildRows(); }
    internal void ResetCategories()
    {
        EndDrag();
        _rows.Clear();
        foreach (var definition in Adapt(CategoryDefinitions.Defaults)) { _rows.Add(new CategoryRow(definition)); }
        RebuildRows();
    }

    internal bool ValidateDestinations(Action<string> showError)
    {
        _showDestinationError = showError;
        var first = RefreshDestinationErrors();
        if (first is null) { return true; }
        first.Focus();
        first.BringIntoView();
        return false;
    }

    private TextBox? RefreshDestinationErrors()
    {
        if (_showDestinationError is null) { return null; }
        TextBox? first = null;
        var message = "";
        foreach (var (row, field, highlight) in _destinations)
        {
            var error = row.Move == PhotoFiles.None ? null
                : string.IsNullOrWhiteSpace(row.Destination) ? UiText.Get("Emplacement de sauvegarde manquant")
                : !ValidationPaths.IsDestination(row.Destination) ? UiText.Get("Indiquez un chemin complet ou un sous-dossier comme ./Export") : null;
            highlight.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            field.ToolTip = error ?? row.Destination;
            AutomationProperties.SetHelpText(field, error ?? "");
            if (error != null && first == null)
            {
                first = field;
                message = UiText.Format($"{error} pour « {row.Name} ».");
            }
        }
        _showDestinationError(message);
        if (first == null) { _showDestinationError = null; }
        return first;
    }

    private static Grid CreateRowGrid()
    {
        var grid = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        foreach (var width in new[] { new GridLength(28), new GridLength(28), new GridLength(1, GridUnitType.Star),
            new GridLength(104), new GridLength(150), new GridLength(1.25, GridUnitType.Star), new GridLength(26) })
        { grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width }); }
        return grid;
    }

    private void RebuildRows()
    {
        _destinations.Clear();
        _list.Items.Clear();
        for (var index = 0; index < _rows.Count; index++)
        {
            var row = _rows[index];
            var grid = CreateRowGrid();
            grid.DataContext = row;
            void Add(UIElement element, int column) { Grid.SetColumn(element, column); grid.Children.Add(element); }
            var handle = new Button { Content = "⠿", FontSize = 17, Padding = new Thickness(0), ToolTip = UiText.Get("↑ / ↓ - Déplacer la catégorie"), Cursor = Cursors.SizeNS };
            handle.SetResourceReference(StyleProperty, "QuietButton");
            handle.PreviewMouseLeftButtonDown += (_, e) => BeginDrag(row, e);
            handle.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down)) { return; }
                var position = _rows.IndexOf(row);
                MoveRow(position, Math.Clamp(position + (e.Key == Key.Up ? -1 : 1), 0, _rows.Count - 1)); e.Handled = true;
            };
            Add(handle, 0); Add(new TextBlock { Text = (index + 1).ToString(), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }, 1);
            var name = new TextBox { Text = row.Definition.DisplayName, Margin = new Thickness(4, 0, 8, 0), MinWidth = 90, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(name, UiText.Get("Nom de catégorie"));
            name.TextChanged += (_, _) => { row.Name = name.Text; RefreshDestinationErrors(); };
            Add(name, 2);
            var move = Selector(row.Move); var delete = Selector(row.Delete);
            AutomationProperties.SetLabeledBy(move, _transferTitle);
            AutomationProperties.SetLabeledBy(delete, _removalTitle);
            Add(move, 3);
            Add(delete, 4);
            var destination = new Grid { Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            destination.ColumnDefinitions.Add(new ColumnDefinition());
            destination.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var destinationText = new TextBox { Text = row.Destination ?? "", ToolTip = row.Destination, MinWidth = 40 };
            AutomationProperties.SetName(destinationText, UiText.Get("Dossier de destination"));
            ToolTipService.SetInitialShowDelay(destinationText, 800);
            ToolTipService.SetShowDuration(destinationText, 30000);
            destinationText.TextChanged += (_, _) =>
            {
                row.Destination = string.IsNullOrWhiteSpace(destinationText.Text) ? null : destinationText.Text.Trim();
                destinationText.ToolTip = row.Destination;
                RefreshDestinationErrors();
            };
            var browse = new Button { Content = "…", Width = 28, Padding = new Thickness(2), Margin = new Thickness(4, 0, 0, 0), ToolTip = UiText.Get("Choisir le dossier de destination") };
            browse.Click += (_, _) =>
            {
                var dialog = new OpenFolderDialog { Title = UiText.Get("Destination de « ") + row.Name + " »", Multiselect = false };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                {
                    destinationText.Text = dialog.FolderName;
                }
            };
            destination.Children.Add(destinationText); Grid.SetColumn(browse, 1); destination.Children.Add(browse);
            var highlight = new Border
            {
                IsHitTestVisible = false, CornerRadius = new CornerRadius(5), Margin = new Thickness(-1),
                BorderThickness = new Thickness(2), Visibility = Visibility.Collapsed
            };
            highlight.SetResourceReference(Border.BorderBrushProperty, "Error");
            destination.Children.Add(highlight);
            _destinations.Add((row, destinationText, highlight));
            Add(destination, 5);
            void Refresh()
            {
                row.Move = (PhotoFiles)((ComboBoxItem)move.SelectedItem).Tag; row.Delete = (PhotoFiles)((ComboBoxItem)delete.SelectedItem).Tag;
                foreach (ComboBoxItem item in move.Items) { item.IsEnabled = (((PhotoFiles)item.Tag) & row.Delete) == 0; }
                foreach (ComboBoxItem item in delete.Items) { item.IsEnabled = (((PhotoFiles)item.Tag) & row.Move) == 0; }
                delete.IsEnabled = row.Move != Formats;
                destination.Visibility = row.Move == PhotoFiles.None ? Visibility.Hidden : Visibility.Visible;
            }
            move.SelectionChanged += (_, _) => { Refresh(); RefreshDestinationErrors(); }; delete.SelectionChanged += (_, _) => Refresh(); Refresh();
            var remove = new Button { Content = "×", FontSize = 15, Padding = new Thickness(0), ToolTip = UiText.Get("Supprimer la catégorie et déclasser ses photos") };
            remove.SetResourceReference(StyleProperty, "DangerButton");
            remove.Click += (_, _) => { _rows.Remove(row); RebuildRows(); }; Add(remove, 6);
            _list.Items.Add(new ListBoxItem { Margin = new Thickness(0, -3, 0, -3), Content = grid, DataContext = row, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        RefreshDestinationErrors();
        _add.IsEnabled = _rows.Count < CategoryDefinitions.Maximum;
    }

    private ComboBox Selector(PhotoFiles value)
    {
        var box = new ComboBox { Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(5, 3, 5, 3) };
        string[] labels = [UiText.Get("Rien"), UiText.Get("Les deux"), "JPEG", "RAW"];
        PhotoFiles[] values = [PhotoFiles.None, PhotoFiles.Pair, PhotoFiles.Jpeg, PhotoFiles.Raw];
        for (var index = 0; index < labels.Length; index++)
        {
            if ((values[index] & Formats) != values[index]) { continue; }
            box.Items.Add(new ComboBoxItem { Content = labels[index], Tag = values[index] });
            if (values[index] == value) { box.SelectedIndex = box.Items.Count - 1; }
        }
        return box;
    }

    private sealed class CategoryRow(CategoryDefinition definition)
    {
        public string Id { get; } = definition.Id;
        public string Name { get; set; } = definition.Name;
        public PhotoFiles Move { get; set; } = definition.Move;
        public PhotoFiles Delete { get; set; } = definition.Delete;
        public string? Destination { get; set; } = definition.Destination;
        public CategoryDefinition Definition => new(Id, Name.Trim(), Move, Delete, Move == PhotoFiles.None ? null : Destination);
    }
}
