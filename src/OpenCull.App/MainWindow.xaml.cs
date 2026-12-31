using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Documents;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace OpenCull.App;

public partial class MainWindow : Window
{
    private readonly InventoryService _inventory;
    private readonly ILogger<MainWindow> _logger;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _displayCancellation;
    private bool _nativeSize;
    private bool _closed;

    public JpegDisplayService DisplayLoader { get; }

    public MainWindow(InventoryService inventory, JpegDisplayService displayLoader, ILogger<MainWindow> logger, CategoryPreferences? categoryPreferences = null)
    {
        _inventory = inventory;
        DisplayLoader = displayLoader;
        _groupingReader = new GroupingFeatureReader(displayLoader, inventory);
        _logger = logger;
        _defaults = _categoryPreferences = categoryPreferences ?? new CategoryPreferences();
        InitializeComponent();
        PhotoSurface.MouseMove += (_, e) => Histogram.Track(PhotoSurface, e.GetPosition(PhotoSurface));
        PhotoSurface.MouseLeave += (_, _) => Histogram.Track(PhotoSurface, null);
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, _titleChrome);
        SizeChanged += (_, _) => FitColumns();
        Activated += (_, _) => ScheduleThumbnailRecovery();
        StateChanged += (_, _) => { UpdateWindowFrame(); ScheduleThumbnailRecovery(); };
        DpiChanged += (_, _) => UpdateWindowFrame();
        SourceInitialized += (_, _) => UpdateWindowFrame();
        PhotoGrid.IsVisibleChanged += (_, _) => ScheduleThumbnailRecovery();
        LoadLayout();
        UpdateCategoryChoices();
        RefreshKeyboardHints();
        Title = UiText.Format($"OpenCull v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)} — Photos");
        InitializeFilters();
        Closing += Window_Closing;
        Loaded += (_, _) => { if (_project is null && !_inventoryBusy) { ShowHome(); } };
        Closed += (_, _) =>
        {
            EndLibraryLoading();
            EndComparison();
            _closed = true;
            _queryCancellation.Cancel();
            _scanCancellation?.Cancel();
            _displayCancellation?.Cancel();
            PhotoGrid.ItemsSource = null;
            ClearPreview();
            DisplayLoader.Clear();
        };
    }

    internal Task LoadFolderAsync(string folder, bool keepLoadingVisible = false) =>
        LoadFoldersAsync([new(System.IO.Path.GetFullPath(folder), false)], keepLoadingVisible);

    private async Task LoadFoldersAsync(IReadOnlyList<ImportFolder> folders, bool keepLoadingVisible = false, GroupingLevel level = GroupingLevel.High)
    {
        SetBusy(true);
        if (!await ReleaseProjectAsync())
        {
            SetBusy(false);
            return;
        }

        Home.Visibility = Visibility.Collapsed;
        CurrentGroupingLevel = level;
        _groups = [];
        SetSessionDocument(null);
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        _displayCancellation?.Cancel();
        SetBusy(true);
        PhotoGrid.ItemsSource = null;
        ClearPreview();
        DisplayLoader.Clear();
        ShowFolders(folders);
        var loadingRevision = BeginLibraryLoading(UiText.Get("Import des photos"));
        UpdateLibraryLoading(1, UiText.Get("Inventaire du dossier"), UiText.Get("Recherche des fichiers…"));
        StatusText.Text = UiText.Get("Inventaire en cours…");
        var extensions = RawExtensions;
        var options = new InventoryOptions(folders[0].Recursive, extensions);
        try
        {
            var empty = new SessionDocument(folders[0].Folder, options, [], 0, null, false) { Folders = [] };
            var result = await FolderInventory.UpdateAsync(_inventory, empty, folders, false, cancellation.Token,
                InventoryLoadingProgress(loadingRevision)).WaitAsync(cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested)
            {
                return;
            }

            SetSessionDocument(result);
            var photos = result.Entries.Where(entry => entry.Photo is not null).ToArray();
            SetLibraryEntries(photos);
            await AnalyzeImportedGroupsAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var pairs = result.Entries.Count(entry => entry.Status == "Paire complète");
            StatusText.Text = UiText.Format($"{result.FilesExamined} fichiers examinés ; {pairs} paires complètes ; ")
                + UiText.Format($"{photos.Length} photos affichables. Détails dans Fichier › Inventaire des photos.");
            if (photos.Length > 0)
            {
                PhotoGrid.SelectedIndex = 0;
            }

            UpdateSessionControls();

            _logger.LogInformation("Inventory completed: {Files} files, {Entries} entries",
                result.FilesExamined, result.Entries.Count);
        }
        catch (OperationCanceledException)
        {
            SetSessionDocument(null);
            EndLibraryLoading();
            StatusText.Text = UiText.Get("Import interrompu. Les fichiers restent intacts.");
            _logger.LogInformation("Inventory cancelled");
        }
        catch (Exception exception)
        {
            SetSessionDocument(null);
            EndLibraryLoading();
            StatusText.Text = UiText.Format($"Inventaire impossible : {exception.Message}");
            _logger.LogError(exception, "Inventory failed");
        }
        finally
        {
            if (!keepLoadingVisible) { EndLibraryLoading(); }
            _scanCancellation = null;
            if (!_closed)
            {
                SetBusy(false);
            }
        }
    }

    private async void PhotoGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingLibrary || !ReferenceEquals(e.Source, PhotoGrid)) { return; }
        _classificationScope = _restoringSession ? null : PhotoGrid;
        ShowGroupMembers();
        if (PhotoStatus is not null)
        {
            UpdateClassificationControls();
            if (!_restoringSession)
            {
                // Every new selection starts fitted, including after viewing at actual pixel size.
                _nativeSize = false;
                QueueProgressSave();
            }

            await ShowSelectionAsync();
        }
    }

    internal async Task ShowSelectionAsync(bool preserveComparison = false)
    {
        if (!preserveComparison) { EndComparison(); }
        _displayCancellation?.Cancel();
        ClearPreview(keepHistogram: true);
        UpdateNavigation();
        if (_closed || SelectedEntry is not InventoryEntry { Photo: { } logicalPhoto })
        {
            Histogram.Clear();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _displayCancellation = cancellation;
        var path = logicalPhoto.JpegPath;
        var index = NavigationIndex;
        try
        {
            var photo = await DisplayLoader.LoadAsync(path, _nativeSize ? 0 : 2048, cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested || !ReferenceEquals(_displayCancellation, cancellation))
            {
                return;
            }

            DisplaySelectedPhoto(path, photo);
            ShowExif(photo.Exif);
            // Prefetch only adjacent fitted previews; native-resolution images are never prefetched.
            await Task.WhenAll(PrefetchAsync(index, cancellation.Token), ShowHistogramAsync(photo, cancellation.Token));
        }
        catch (OperationCanceledException)
        {
            // A subsequent selection owns the preview.
        }
        catch (Exception exception)
        {
            if (!_closed && !cancellation.IsCancellationRequested && ReferenceEquals(_displayCancellation, cancellation))
            {
                PhotoStatus.Text = "⚠";
                Histogram.Clear();
                PhotoStatus.ToolTip = exception.Message;
                PreviewMessage.Text = UiText.Get("Photo indisponible");
                _logger.LogWarning(exception, "Cannot display {Path}", path);
            }
        }
        finally
        {
            if (ReferenceEquals(_displayCancellation, cancellation))
            {
                _displayCancellation = null;
            }
        }
    }

    private async Task PrefetchAsync(int index, CancellationToken token)
    {
        foreach (var neighbor in new[] { index + 1, index - 1 })
        {
            token.ThrowIfCancellationRequested();
            if (neighbor < 0 || neighbor >= _navigationEntries.Length
                || _navigationEntries[neighbor] is not InventoryEntry { Photo: { } photo })
            {
                continue;
            }

            try
            {
                await DisplayLoader.LoadAsync(photo.JpegPath, 2048, token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogDebug(exception, "Prefetch failed for {Path}", photo.JpegPath);
            }
        }
    }

    internal void ShowExif(PhotoExif? exif)
    {
        ExifText.Children.Clear();
        static string Value(string? raw, string prefix = "") => string.IsNullOrWhiteSpace(raw) ? "—" : prefix + raw.Replace('.', ',');
        ShotIso.Text = Value(exif?.Iso, "ISO ");
        ShotFocal.Text = Value(exif?.FocalLength);
        ShotAperture.Text = Value(exif?.Aperture, "f/");
        ShotExposure.Text = Value(exif?.Exposure);
        if (exif is null)
        {
            ExifText.Children.Add(new TextBlock { Text = UiText.Get("Aucune photo sélectionnée."), FontSize = 11 });
            return;
        }

        void Field(string name, string? value)
        {
            var line = new TextBlock { FontSize = 11, LineHeight = 16, FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            var label = new Run(name + " : ") { FontWeight = FontWeights.SemiBold };
            label.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            line.Inlines.Add(label);
            var displayed = string.IsNullOrWhiteSpace(value) ? "—" : value;
            line.Inlines.Add(new Run(displayed));
            line.ToolTip = $"{name} : {displayed}";
            ExifText.Children.Add(line);
        }
        var date = exif.TakenAt;
        if (date.Length >= 10 && date[4] is ':' or '-' && date[7] is ':' or '-')
        {
            date = date[..10].Replace(':', '/').Replace('-', '/') + date[10..];
        }
        Field(UiText.Get("Date"), date);
        Field(UiText.Get("Définition"), $"{exif.Width} × {exif.Height} px");
        Field(UiText.Get("Boîtier"), exif.Camera);
        Field(UiText.Get("Objectif"), exif.Lens);
        if (exif.Warning is { } warning) { Field(UiText.Get("Attention"), warning); }
    }

    private void CopyMetadata(object sender, RoutedEventArgs e)
    {
        var fields = ExifText.Children.OfType<TextBlock>().Select(row => row.ToolTip as string ?? row.Text);
        var settings = ShotSettings.Children.OfType<TextBlock>().Select(row => $"{row.ToolTip} : {row.Text}");
        try { Clipboard.SetText(string.Join(Environment.NewLine, fields.Concat(settings))); }
        catch (System.Runtime.InteropServices.COMException error) { _logger.LogWarning(error, "Clipboard is unavailable"); }
    }

    private async Task ShowHistogramAsync(DisplayPhoto photo, CancellationToken token)
    {
        try { await Histogram.ShowAsync(photo.Bitmap, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) { Histogram.Clear(); }
            _logger.LogWarning(error, "Cannot render JPEG histogram");
        }
    }

    private void ClearPreview(bool keepHistogram = false)
    {
        if (!keepHistogram) { Histogram.Clear(); }
        ClearPhotoSurface();
        PhotoStatus.Text = "";
        PhotoStatus.ToolTip = null;
        PreviewMessage.Text = UiText.Get("Sélectionnez une photo");
        ShowExif(null);
    }

    private ListBox NavigationList => MembersList.IsVisible && MembersList.SelectedItem is not null ? MembersList : PhotoGrid;
    private InventoryEntry[] _navigationEntries = [];
    private Dictionary<string, int> _navigationIndices = new(StringComparer.OrdinalIgnoreCase);
    private int NavigationIndex => SelectedEntry?.Photo is { } photo ? _navigationIndices.GetValueOrDefault(photo.JpegPath, -1) : -1;

    internal void Navigate(int delta)
    {
        if (_navigationEntries.Length == 0) { return; }
        var entry = _navigationEntries[Math.Clamp(NavigationIndex + delta, 0, _navigationEntries.Length - 1)];
        var path = entry.Photo!.JpegPath;
        var representative = _groupByPath.TryGetValue(path, out var group) ? _photosByPath[group.Members[0]] : entry;
        PhotoGrid.SelectedItem = representative;
        if (MembersList.Items.Contains(entry)) { MembersList.SelectedItem = entry; MembersList.ScrollIntoView(entry); }
        PhotoGrid.ScrollIntoView(representative);
    }

    private void UpdateNavigation()
    {
        var available = !_inventoryBusy && !_closingAttempt && !_closed;
        FitButton.IsEnabled = NativeButton.IsEnabled = available && PhotoGrid.SelectedIndex >= 0;
    }

    private static bool HasInputControlAncestor(DependencyObject? element, bool ratingShortcut, bool categoryShortcut = false)
    {
        while (element is not null)
        {
            if (element is TextBoxBase or ComboBoxItem or MenuBase) { return true; }
            if (element is ComboBox box) { return !ratingShortcut || box.IsDropDownOpen || box.IsEditable; }
            if (element is StarRating && !ratingShortcut && !categoryShortcut) { return true; }
            element = element is System.Windows.Media.Visual
                ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private void ShowShortcutHelp(object sender, RoutedEventArgs e) =>
        new ShortcutHelpWindow(CategoryChoices) { Owner = this }.ShowModal();

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (FilterPopup.IsOpen) { return; }
        if (Tour.IsVisible) { HandleTourKey(e); return; }
        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) { ShowShortcutHelp(sender, e); }
            return;
        }
        if (Wizard.Visibility == Visibility.Visible) { return; }
        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && !_fullScreen && Workspace.IsVisible
            && !_inventoryBusy && !HasInputControlAncestor(e.OriginalSource as DependencyObject, true))
        {
            e.Handled = true;
            if (!e.IsRepeat) { TogglePanels_Click(sender, e); }
            return;
        }
        if (e.Key is Key.Z or Key.Y && Keyboard.Modifiers == ModifierKeys.Control &&
            !Home.IsVisible && !HasInputControlAncestor(e.OriginalSource as DependencyObject, true))
        {
            e.Handled = true;
            if (!e.IsRepeat) { await ReplayAsync(e.Key == Key.Z); }
            return;
        }
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat && SaveProjectMenu.IsEnabled) { await SaveProjectAsync(); }
            return;
        }
        if (_fullScreen && e.Key == Key.Escape && ActiveComparison is null)
        {
            ToggleFullScreen(sender, e);
            e.Handled = true;
            return;
        }
        if (Home.IsVisible || _inventoryBusy || _closingAttempt || GallerySplitter.IsKeyboardFocusWithin || MembersSplitter.IsKeyboardFocusWithin) { return; }
        var context = ActiveComparison is { } active ? active.KeyContext
            : PhotoSurface.IsKeyboardFocusWithin ? ShortcutContext.Viewer : ShortcutContext.Library;
        var action = KeyboardShortcuts.Current.Resolve(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, context);
        if (action == "fullScreen" && FullScreenMenu.IsEnabled)
        {
            e.Handled = true;
            if (!e.IsRepeat) { ToggleFullScreen(sender, e); }
            return;
        }
        if (action is null) { return; }
        var ratingShortcut = action.StartsWith("rating", StringComparison.Ordinal);
        var categoryShortcut = action.StartsWith("category", StringComparison.Ordinal);
        if (HasInputControlAncestor(e.OriginalSource as DependencyObject, ratingShortcut, categoryShortcut)) { return; }
        if ((ZoomSlider.IsKeyboardFocusWithin || e.OriginalSource is Slider) && action != "fit" && !ratingShortcut) { return; }
        e.Handled = true;
        if (e.IsRepeat && action is "fit" or "native" or "toggle" or "markA" or "markB" or "compare" or "stackPromote" or "stackKeep") { return; }
        // The library selection represents the entire stack, not the current candidate.
        if (context == ShortcutContext.Stack && (categoryShortcut || ratingShortcut)) { return; }
        if (categoryShortcut)
        {
            if (e.IsRepeat && _advanceMode is AutoAdvance.Category or AutoAdvance.Both) { return; }
            var code = int.Parse(action[8..], System.Globalization.CultureInfo.InvariantCulture);
            if (code <= _categoryPreferences.Categories.Count && CanClassify && _project is not null)
            { await ClassifySelectedAsync((PhotoCategory)code, null); }
            return;
        }
        if (ratingShortcut)
        {
            if (!e.IsRepeat && CanClassify && _project is not null)
            {
                var photos = SelectedClassificationTargets();
                var rating = int.Parse(action[6..], System.Globalization.CultureInfo.InvariantCulture);
                await ApplySelectionDecisionAsync(photos, null, KeyboardShortcuts.ToggleRating(rating, photos.Select(photo => photo.Rating)));
            }
            return;
        }
        if (ActiveComparison is { } comparison)
        {
            if (action == "exitComparison") { EndComparison(); }
            else { comparison.ExecuteShortcut(action); }
            return;
        }
        switch (action)
        {
            case "previous": Navigate(-1); break;
            case "next": Navigate(1); break;
            case "rowPrevious" when PhotoGrid.IsKeyboardFocusWithin: Navigate(-ThumbnailColumns); break;
            case "rowNext" when PhotoGrid.IsKeyboardFocusWithin: Navigate(ThumbnailColumns); break;
            case "fit" when !e.IsRepeat: Fit_Click(sender, e); break;
            case "native": Native_Click(sender, e); break;
            case "markA": CaptureComparison(true); break;
            case "markB": CaptureComparison(false); break;
            case "compare": CompareSelection(ComparisonSelection()); break;
            case "mosaic": SwitchLibraryView(false); break;
            case "list": SwitchLibraryView(true); break;
            default: PhotoSurface.ExecuteShortcut(action); break;
        }
    }

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        _nativeSize = false;
        QueueProgressSave();
        PhotoSurface.Fit();
    }

    private void Native_Click(object sender, RoutedEventArgs e)
    {
        _nativeSize = true;
        QueueProgressSave();
        PhotoSurface.NativeSize();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCancellation is not { IsCancellationRequested: false } cancellation) { return; }
        LibraryLoadingCancel.Content = UiText.Get("Annulation…");
        LibraryLoadingCancel.IsEnabled = CancelButton.IsEnabled = false;
        cancellation.Cancel();
    }

    private void SetBusy(bool busy)
    {
        _inventoryBusy = busy;
        QueryButton.IsEnabled = SortButton.IsEnabled = !busy;
        UpdateSessionControls();
        UpdateNavigation();
    }
}
