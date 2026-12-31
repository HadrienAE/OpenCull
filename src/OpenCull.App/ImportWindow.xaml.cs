using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenCull.Core;
using OpenCull.Imaging;

namespace OpenCull.App;

public partial class FolderEditor : UserControl
{
    private sealed record SourceRow(ImportFolder Source, bool Create, bool Dirty)
    {
        public Visibility ActionVisibility => Create ? Visibility.Collapsed : Visibility.Visible;
        public bool CanRelocate => !Dirty;
        public string ActionHint => Dirty ? PendingHint : UiText.Get("Choisir le nouvel emplacement de ce dossier");
        public string Folder => Source.Folder;
        public string Name => new DirectoryInfo(Folder).Name;
        public string Scope => Source.Recursive ? UiText.Get("Sous-dossiers inclus") : UiText.Get("Dossier seul");
    }

    private sealed record PreviewFile(string File, bool Paired)
    {
        public string Name => Path.GetFileName(File);
    }

    private readonly List<ImportFolder> _folders;
    private readonly IReadOnlyList<ImportFolder> _original;
    private readonly HashSet<string> _extensions;
    private readonly bool _create;
    private CancellationTokenSource? _preview;
    internal bool CanContinue { get; private set; }
    public JpegDisplayService Loader { get; }
    public IReadOnlyList<ImportFolder> Folders => _folders.ToArray();

    public FolderEditor(IReadOnlyList<ImportFolder> folders, bool create, JpegDisplayService loader, IEnumerable<string> extensions)
    {
        _original = folders;
        _folders = folders.ToList();
        _extensions = extensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _create = create;
        Loader = loader;
        InitializeComponent();
        if (create) { Heading.Visibility = Actions.Visibility = Visibility.Collapsed; }
        Unloaded += (_, _) => { _preview?.Cancel(); PreviewList.ItemsSource = null; };
        RefreshSources(0);
    }

    private static string PendingHint => UiText.Get("Appliquez ou annulez les modifications des dossiers avant de continuer.");
    internal string? RelocationSource { get; private set; }
    internal bool RefreshRequested { get; private set; }

    private void Relocate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SourceRow { CanRelocate: true } row })
        {
            RelocationSource = row.Folder;
            Window.GetWindow(this).DialogResult = true;
        }
    }

    private void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        RefreshRequested = true;
        Window.GetWindow(this).DialogResult = true;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = UiText.Get("Ajouter des dossiers à la photothèque"), Multiselect = true };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) { return; }
        AddFolders(picker.FolderNames);
    }

    internal static string[] DroppedFolders(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] paths ? paths.Where(Directory.Exists).ToArray() : [];

    private void FolderDrag(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFolders(e.Data).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void FolderDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var folders = DroppedFolders(e.Data);
        if (folders.Length > 0) { AddFolders(folders); }
    }

    internal void AddFolders(IEnumerable<string> paths)
    {
        var first = _folders.Count;
        foreach (var path in paths)
        {
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!_folders.Any(item => string.Equals(Path.TrimEndingDirectorySeparator(item.Folder), folder, StringComparison.OrdinalIgnoreCase)))
            { _folders.Add(new(folder, false)); }
        }
        if (_folders.Count == first) { Hint.Text = UiText.Get("Ces dossiers figurent déjà dans la liste."); return; }
        RefreshSources(first);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var index = Sources.SelectedIndex;
        if (index < 0) { return; }
        _folders.RemoveAt(index);
        RefreshSources(Math.Min(index, _folders.Count - 1));
    }

    private void Recursive_Click(object sender, RoutedEventArgs e)
    {
        var index = Sources.SelectedIndex;
        if (index < 0) { return; }
        _folders[index] = _folders[index] with { Recursive = Recursive.IsChecked == true };
        RefreshSources(index);
    }

    private void RefreshSources(int selected)
    {
        var dirty = !_original.SequenceEqual(_folders);
        RefreshAll.Visibility = _create ? Visibility.Collapsed : Visibility.Visible;
        RefreshAll.IsEnabled = !dirty && _folders.Count > 0;
        RefreshAll.ToolTip = dirty ? PendingHint : UiText.Get("Rechercher les changements dans tous les dossiers");
        Sources.ItemsSource = _folders.Select(folder => new SourceRow(folder, _create, dirty)).ToArray();
        Sources.SelectedIndex = _folders.Count == 0 ? -1 : selected;
        SourceCount.Text = UiText.Format($"Dossiers de photos ({_folders.Count})");
        if (_folders.Count == 0)
        {
            PreviewStatus.Text = "";
            Empty.Text = UiText.Get("Ajoutez ou déposez ici un ou plusieurs dossiers de photos JPEG ou RAW.");
            Remove.IsEnabled = Recursive.IsEnabled = false;
            Recursive.IsChecked = false;
        }
        var removing = _original.Any(old => !_folders.Any(item =>
            string.Equals(item.Folder, old.Folder, StringComparison.OrdinalIgnoreCase) && (!old.Recursive || item.Recursive)));
        Apply.Content = _create ? UiText.Get("Importer") : removing ? UiText.Get("Appliquer les retraits") : UiText.Get("Appliquer");
        Apply.IsEnabled = CanContinue = _create ? _folders.Count > 0 : dirty;
        Hint.SetResourceReference(TextBlock.ForegroundProperty, removing ? "Stars" : "Muted");
        Hint.Text = removing
            ? UiText.Get("Les photos retirées perdront leur classement dans ce projet. Les originaux resteront sur le disque.")
            : _create ? UiText.Get("Sélectionnez un dossier pour voir ses photos et choisir si vous souhaitez inclure ses sous-dossiers. Les originaux restent en place.")
            : UiText.Get("Les originaux restent dans leurs dossiers.");
        try { ImportFolder.Validate(_folders); }
        catch (InvalidDataException exception)
        {
            Hint.Text = exception.Message;
            Hint.SetResourceReference(TextBlock.ForegroundProperty, "Error");
            Apply.IsEnabled = CanContinue = false;
        }
    }

    private async void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        _preview?.Cancel();
        PreviewList.ItemsSource = null;
        if (Sources.SelectedItem is not SourceRow row) { return; }
        Remove.IsEnabled = Recursive.IsEnabled = true;
        Recursive.IsChecked = row.Source.Recursive;
        Empty.Text = UiText.Get("Recherche des images…");
        PreviewStatus.Text = "";
        using var request = new CancellationTokenSource();
        _preview = request;
        try
        {
            var result = await Task.Run(() =>
            {
                var discovery = InventoryService.Discover(row.Folder, row.Source.Recursive, _extensions, null, request.Token, null);
                var files = new List<PreviewFile>();
                foreach (var group in InventoryService.GroupCandidates(discovery.Candidates))
                {
                    request.Token.ThrowIfCancellationRequested();
                    var candidates = group.Where(path => !_original.Contains(row.Source) || row.Source.Mode.Includes(path)).ToArray();
                    var jpegs = candidates.Where(RecyclePaths.IsJpeg).ToArray();
                    if (jpegs.Length == 0) { foreach (var raw in candidates) { files.Add(new(raw, false)); } }
                    var paired = jpegs.Length == 1 && candidates.Length == 2;
                    foreach (var jpeg in jpegs) { files.Add(new(jpeg, paired)); }
                }
                files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.File, b.File));
                return (Files: files, Pairs: files.Count(file => file.Paired), Issues: discovery.Issues.Count);
            }, request.Token);
            if (request.IsCancellationRequested) { return; }
            var rawCount = result.Files.Count(file => !RecyclePaths.IsJpeg(file.File));
            PreviewStatus.Text = (rawCount == result.Files.Count ? $"{rawCount:N0} RAW"
                : UiText.Format($"{result.Files.Count - rawCount:N0} JPEG · {result.Pairs:N0} avec RAW") + (rawCount > 0 ? UiText.Format($" · {rawCount} RAW sans JPEG") : ""))
                + (result.Issues == 0 ? "" : UiText.Format($" · {result.Issues:N0} éléments ignorés ou inaccessibles"));
            Empty.Text = result.Files.Count == 0 ? UiText.Get("Aucune photo à afficher dans ce dossier.") : "";
            PreviewList.ItemsSource = result.Files;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!request.IsCancellationRequested) { Empty.Text = exception.Message; }
        }
        finally { if (ReferenceEquals(_preview, request)) { _preview = null; } }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        try { if (await ResolveFormatsAsync() && IsLoaded) { Window.GetWindow(this).DialogResult = true; } }
        catch (Exception error) { Hint.Text = error.Message; }
    }
}
