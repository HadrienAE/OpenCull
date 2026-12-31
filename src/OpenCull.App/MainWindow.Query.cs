using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Text.RegularExpressions;
using OpenCull.Core;
using OpenCull.Imaging;

namespace OpenCull.App;

public partial class MainWindow
{
    private LibraryQuery _query = new();
    private InventoryEntry[]? _querySubset;
    private readonly Dictionary<string, LibraryFacts> _facts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LibraryFacts Unknown = new();

    private LibraryFacts FactsFor(InventoryEntry entry) => _facts.GetValueOrDefault(entry.Photo!.JpegPath, Unknown);

    private CancellationTokenSource _queryCancellation = new();
    private Task? _captureTask;
    private Task? _sizeTask;
    private int _sortRevision;
    private string[] _cameras = [];
    private string[] _lenses = [];

    private void ResetQuery()
    {
        FilterPopup.IsOpen = false;
        _queryCancellation.Cancel();
        _queryCancellation.Dispose();
        _queryCancellation = new();
        _captureTask = _sizeTask = null;
        _sortRevision++;
        _sectionRevision++;
        _sectionMode = SectionMode.None;
        _collapsed.Clear();
        VirtualizingThumbnailPanel.SetSections(PhotoGrid, []);
        ConfigureLibraryPanel();
        SortButton.ToolTip = UiText.Get("Tri et sections");
        _query = new();
        _querySubset = null;
        _facts.Clear();
        UpdateQueryButton();
    }

    private void UpdateQueryButton()
    {
        QueryIcon.SetResourceReference(ForegroundProperty, _query.HasFilters ? "Accent" : "Ink");
        QueryButton.SetResourceReference(BackgroundProperty, _query.HasFilters ? "AccentDim" : "Panel");
        QueryIndicator.Visibility = _query.HasFilters ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetItemStatus(QueryButton,
            _query.HasFilters ? UiText.Get("Filtres avancés actifs") : "");
        SortIcon.SetResourceReference(ForegroundProperty,
            _sectionMode != SectionMode.None || _query.Order != LibraryOrder.Inventory || _query.Descending ? "Accent" : "Muted");
    }

    private async void Query_Click(object sender, RoutedEventArgs e)
    {
        var folders = _lastDocument?.Folders.Select(folder => folder.Folder).ToArray() ?? [];
        var filters = new LibraryFilters(() => _query, ApplyQuery, folders);
        filters.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) { return; }
            args.Handled = true;
            FilterPopup.IsOpen = false;
            QueryButton.Focus();
        };
        FilterPopup.Child = filters;
        FilterPopup.IsOpen = true;
        filters.Filename.Focus();
        try
        {
            await (_captureTask ??= PrepareQueryAsync(true, _queryCancellation.Token));
            if (FilterPopup.Child == filters)
            {
                var date = SelectedEntry is { } selected ? FactsFor(selected).Capture?.Taken : null;
                filters.ShowMetadata(_cameras, _lenses, date ?? _facts.Values.FirstOrDefault(v => v.Capture?.Taken != null)?.Capture?.Taken);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void FilterPopup_Closed(object sender, EventArgs e)
    {
        if (FilterPopup.Child is LibraryFilters filters) { filters.FinishTyping(); }
        FilterPopup.Child = null;
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, VerticalOffset = 3, PlacementTarget = SortButton };
        void Add(string name, bool selected, LibraryOrder order, bool descending)
        {
            var item = new MenuItem { Header = name, IsChecked = selected, IsCheckable = true };
            item.Click += async (_, _) => await SortLibraryAsync(order, descending);
            menu.Items.Add(item);
        }
        void Criterion(string label, LibraryOrder order) => Add(label, order == _query.Order, order, _query.Descending);
        Criterion(UiText.Get("Date de prise de vue"), LibraryOrder.Capture);
        Criterion(UiText.Get("Nom du fichier"), LibraryOrder.Filename);
        Criterion(UiText.Get("Note"), LibraryOrder.Rating);
        Criterion(UiText.Get("Catégorie"), LibraryOrder.Category);
        Criterion(UiText.Get("Taille JPEG + RAW"), LibraryOrder.Size);
        Criterion(UiText.Get("Appareil"), LibraryOrder.Camera);
        Criterion(UiText.Get("Dossier"), LibraryOrder.Folder);
        menu.Items.Add(new Separator());
        Add(UiText.Get("Croissant"), !_query.Descending, _query.Order, false);
        Add(UiText.Get("Décroissant"), _query.Descending, _query.Order, true);
        AddSectionMenu(menu);
        SortButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    internal async Task SortLibraryAsync(LibraryOrder order, bool descending)
    {
        var revision = ++_sortRevision;
        SortButton.ToolTip = UiText.Get("Préparation du tri…");
        try
        {
            if (order is LibraryOrder.Capture or LibraryOrder.Camera)
            { await (_captureTask ??= PrepareQueryAsync(true, _queryCancellation.Token)); }
            if (order == LibraryOrder.Size)
            { await (_sizeTask ??= PrepareQueryAsync(false, _queryCancellation.Token)); }
            if (revision == _sortRevision && !_closed)
            { ApplyQuery(_query with { Order = order, Descending = descending }); }
        }
        catch (OperationCanceledException) { }
        finally { if (revision == _sortRevision) { SortButton.ToolTip = UiText.Get("Tri et sections"); } }
    }

    internal void ApplyQuery(LibraryQuery query)
    {
        _query = query;
        UpdateQueryButton();
        ApplyFilters();
        if (PhotoGrid.SelectedItem is { } selected) { PhotoGrid.ScrollIntoView(selected); }
    }

    private InventoryEntry[] QueryEntries()
    {
        if (!_query.HasFilters)
        {
            _querySubset = null;
            return _allPhotos;
        }
        var members = _query.Stacked == null ? null : _groups.Where(g => g.Members.Count > 1)
            .SelectMany(g => g.Members).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            return _querySubset = _allPhotos.Where(entry => _query.Matches(entry, FactsFor(entry),
                members?.Contains(entry.Photo!.JpegPath) == true, _lastDocument?.RootFolder)).ToArray();
        }
        catch (RegexMatchTimeoutException) { return _querySubset = []; }
    }

    // Read each column once per inventory. Publish on the dispatcher so simultaneous
    // size and metadata requests cannot overwrite one another's cached values.
    private async Task PrepareQueryAsync(bool metadata, CancellationToken token)
    {
        var entries = _allPhotos;
        var values = new LibraryFacts[entries.Length];
        await Task.Run(() =>
        {
            for (var i = 0; i < entries.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[i];
                var photo = entry.Photo!;
                var path = photo.JpegPath;
                try
                {
                    values[i] = metadata
                        ? new(_inventory.CachedFeature(entry)?.Capture ?? JpegDisplayService.ReadCapture(path, token))
                        : new(Bytes: new FileInfo(path).Length + (photo.RawPath is { } raw ? new FileInfo(raw).Length : 0));
                }
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                {
                    values[i] = Unknown;
                }
            }
        }, token);
        token.ThrowIfCancellationRequested();
        for (var i = 0; i < entries.Length; i++)
        {
            var old = FactsFor(entries[i]);
            _facts[entries[i].Photo!.JpegPath] = metadata ? old with { Capture = values[i].Capture }
                : old with { Bytes = values[i].Bytes };
        }
        if (!metadata) { return; }
        string[] Options(Func<CaptureInfo, string> select) => values.Select(v => v.Capture).OfType<CaptureInfo>()
            .Select(select).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        _cameras = Options(info => info.Camera);
        _lenses = Options(info => info.Lens);
    }
}
