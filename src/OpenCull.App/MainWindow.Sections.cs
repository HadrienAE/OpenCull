using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

internal enum SectionMode { None, Day, Hour, Folder, Camera }
internal sealed record LibrarySection(string Key, string Label, int Start, int Length, int Photos, bool Collapsed);

public partial class MainWindow
{
    private SectionMode _sectionMode;
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private int _sectionRevision;
    private static CultureInfo SectionCulture => UiText.Culture;

    private void AddSectionMenu(ContextMenu menu)
    {
        var sections = new MenuItem { Header = UiText.Get("Sections") };
        string[] labels = [UiText.Get("Aucune"), UiText.Get("Par jour"), UiText.Get("Par heure"), UiText.Get("Par dossier"), UiText.Get("Par appareil")];
        foreach (var mode in Enum.GetValues<SectionMode>())
        {
            var item = new MenuItem { Header = labels[(int)mode], IsCheckable = true, IsChecked = _sectionMode == mode };
            item.Click += async (_, _) => await SetSectionsAsync(mode);
            sections.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(sections);
        if (_sectionMode == SectionMode.None) { return; }
        var expand = new MenuItem { Header = UiText.Get("Tout déplier"), IsEnabled = _collapsed.Count > 0 };
        expand.Click += (_, _) => { _collapsed.Clear(); RebuildLibrary(); };
        var collapse = new MenuItem { Header = UiText.Get("Tout replier") };
        collapse.Click += (_, _) =>
        {
            _collapsed.UnionWith(VirtualizingThumbnailPanel.GetSections(PhotoGrid).Select(section => section.Key));
            RebuildLibrary();
        };
        menu.Items.Add(expand);
        menu.Items.Add(collapse);
    }

    internal async Task SetSectionsAsync(SectionMode mode)
    {
        var revision = ++_sectionRevision;
        try
        {
            if (mode is SectionMode.Day or SectionMode.Hour or SectionMode.Camera)
            {
                SortButton.ToolTip = UiText.Get("Lecture des métadonnées…");
                await (_captureTask ??= PrepareQueryAsync(true, _queryCancellation.Token));
            }
            if (_closed || revision != _sectionRevision) { return; }
            if (_sectionMode != mode) { _collapsed.Clear(); }
            _sectionMode = mode;
            UpdateQueryButton();
            RebuildLibrary();
            ConfigureLibraryPanel();
            if (PhotoGrid.SelectedItem is { } selected) { PhotoGrid.ScrollIntoView(selected); }
        }
        catch (OperationCanceledException) { }
        finally { if (revision == _sectionRevision) { SortButton.ToolTip = UiText.Get("Tri et sections"); } }
    }

    private string SectionKey(InventoryEntry entry)
    {
        var capture = FactsFor(entry).Capture;
        return _sectionMode switch
        {
            SectionMode.Day => capture?.Taken?.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            SectionMode.Hour => capture?.Taken?.ToString("yyyyMMddHH", CultureInfo.InvariantCulture),
            SectionMode.Camera => capture?.Camera.Trim(),
            SectionMode.Folder => Path.GetDirectoryName(entry.Photo!.JpegPath),
            _ => null
        } ?? "";
    }

    private string SectionLabel(string key, InventoryEntry first)
    {
        if (key.Length == 0)
        {
            return _sectionMode switch
            {
                SectionMode.Folder => UiText.Get("Dossier inconnu"),
                SectionMode.Camera => UiText.Get("Appareil inconnu"),
                _ => UiText.Get("Date inconnue")
            };
        }
        if (_sectionMode == SectionMode.Folder && Path.GetFileName(key) is { Length: > 0 } name)
        { return name + "   -   " + key; }
        if (_sectionMode is SectionMode.Folder or SectionMode.Camera) { return key; }
        var date = FactsFor(first).Capture!.Taken!.Value;
        var label = date.ToString(_sectionMode == SectionMode.Day ? UiText.Get("dddd d MMMM yyyy") : UiText.Get("d MMM yyyy · HH'h'"), SectionCulture);
        return char.ToUpper(label[0], SectionCulture) + label[1..];
    }

    private InventoryEntry[] ArrangeSections(InventoryEntry[] entries)
    {
        var sections = new List<LibrarySection>();
        if (_sectionMode != SectionMode.None)
        {
            var groups = entries.GroupBy(SectionKey, StringComparer.OrdinalIgnoreCase).ToArray();
            var known = groups.Where(group => group.Key.Length > 0);
            var sorted = _query.Descending ? known.OrderByDescending(g => g.Key, StringComparer.OrdinalIgnoreCase)
                : known.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            var result = new List<InventoryEntry>(entries.Length);
            foreach (var group in sorted.Concat(groups.Where(group => group.Key.Length == 0)))
            {
                var collapsed = _collapsed.Contains(group.Key);
                var count = group.Sum(entry => _groupByPath[entry.Photo!.JpegPath].Members.Count);
                sections.Add(new(group.Key, SectionLabel(group.Key, group.First()), result.Count,
                    collapsed ? 0 : group.Count(), count, collapsed));
                if (!collapsed) { result.AddRange(group); }
            }
            entries = result.ToArray();
        }
        VirtualizingThumbnailPanel.SetSections(PhotoGrid, sections);
        FindThumbnailPanel(PhotoGrid)?.InvalidateMeasure();
        EmptyLibrary.Visibility = entries.Length == 0 && sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        return entries;
    }

    internal void ToggleSection(string key)
    {
        if (!_collapsed.Add(key)) { _collapsed.Remove(key); }
        var panel = FindThumbnailPanel(PhotoGrid);
        var offset = panel?.VerticalOffset ?? 0;
        RebuildLibrary();
        PhotoGrid.UpdateLayout();
        panel?.SetVerticalOffset(offset);
    }
}
