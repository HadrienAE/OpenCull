using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Win32;

namespace OpenCull.App;

public partial class ValidationWindow : ThemedWindow
{
    private readonly SqliteSessionStore _store;
    private JpegDisplayService? _previewLoader;
    public JpegDisplayService PreviewLoader => _previewLoader ??= (Owner as MainWindow)?.DisplayLoader ?? new JpegDisplayService(8 * 1024 * 1024);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _previewDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly ObservableCollection<OperationRow> _operations = [];
    private readonly Dictionary<string, OperationRow> _rowsById = new(StringComparer.Ordinal);
    private readonly HashSet<string> _verifiedCopies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _unpairedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string[]> _anomalyNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<CategoryDefinition>? _categories;
    private CancellationTokenSource? _workCancellation;
    private Task _work = Task.CompletedTask;
    private Task? _initialization;
    private ValidationBatch? _batch;
    private bool _busy;
    private bool _executing;
    private bool _closeApproved;
    private bool _closing;
    private int _workGeneration;
    private readonly bool _exportRatings;
    private readonly bool _keepOriginals;
    private int _copyTotal;
    internal bool RequiresProjectReload { get; private set; }

    public ValidationWindow(SqliteSessionStore store, IReadOnlyList<CategoryDefinition>? categories = null, bool keepOriginals = false, bool exportRatings = false)
    {
        _exportRatings = exportRatings;
        _keepOriginals = keepOriginals;
        _store = store; _categories = categories?.ToArray();
        InitializeComponent();
        OperationsGrid.ItemsSource = _operations;
        if (_categories is not null) { DestinationOptions.Visibility = Visibility.Collapsed; ShowCategoryRules(_categories, _keepOriginals); }
        _previewDelay.Tick += async (_, _) => { _previewDelay.Stop(); await PreviewAsync(); };
        Loaded += async (_, _) => await InitializeAsync();
        Closing += Window_Closing;
        Closed += (_, _) => { _previewDelay.Stop(); _lifetime.Dispose(); };
    }

    internal Task InitializeAsync() => _initialization ??= RunAsync(async token =>
    {
        var document = await _store.ReadAsync();
        ShowUnpaired(document);
        _batch = await _store.ReadValidationAsync();
        if (_batch is { Finalized: false })
        {
            DestinationA.Text = _batch.Destinations.A; DestinationB.Text = _batch.Destinations.B; DestinationC.Text = _batch.Destinations.C;
            PreserveSubfolders.IsChecked = _batch.Destinations.PreserveSubfolders;
            await ShowBatchAsync(token);
        }
        else { await PreparePreviewAsync(token); }
    });

    internal Task PreviewAsync() { _previewDelay.Stop(); return RunAsync(PreparePreviewAsync); }

    private async Task PreparePreviewAsync(CancellationToken token)
    {
        var active = await _store.ReadValidationAsync();
        if (active is { Authorized: true, Finalized: false }) { _batch = active; await ShowBatchAsync(token); return; }
        // Invalidate before asynchronous reads so stale inputs can never be executed.
        _batch = null; _operations.Clear(); _rowsById.Clear();
        SpacePanel.Visibility = Visibility.Collapsed;
        ValidationStatus.Text = UiText.Get("Préparation du tableau · vérification des sources et destinations…");
        var document = await _store.ReadAsync();
        ShowUnpaired(document);
        var destinations = new ValidationDestinations(DestinationA.Text.Trim(), DestinationB.Text.Trim(), DestinationC.Text.Trim(), PreserveSubfolders.IsChecked == true);
        _batch = _categories is null ? await new ValidationPlanner().PlanAsync(document, destinations, Progress(), token)
            : await new ValidationPlanner().PlanCategoriesAsync(document, _categories, Progress(), token, PreserveSubfolders.IsChecked == true, _keepOriginals, _exportRatings);
        DestinationOptions.IsExpanded = false;
        await ShowBatchAsync(token);
    }

    private async void Execute_Click(object sender, RoutedEventArgs e) => await ExecuteAsync();

    private void Errors_Click(object sender, RoutedEventArgs e)
    {
        if (_batch is null) { return; }
        var errors = _batch.Issues.Where(issue => issue.Blocking).ToArray();
        if (errors.Length == 0) { return; }
        var details = string.Join("\n\n", errors.Take(3).Select(issue => $"{issue.Path}\n{issue.Message}"));
        if (errors.Length > 3) { details += UiText.Format($"\n\nListe complète dans le tableau de l’export ({errors.Length:N0} erreurs)."); }
        ShowExportError(details);
    }

    private void ShowExportError(string message)
    {
        if (_closing || !IsVisible) { return; }
        MessageBox.Show(this, message, UiText.Get("OpenCull — Export bloqué"), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    internal Task ExecuteAsync(IPhotoRemoval? removal = null, Func<int, int, Task<bool>>? confirmIncomplete = null)
    {
        if (_busy || _spaceBlocked || _batch is not { Finalized: false } || !_batch.HasChanges || _batch.Issues.Any(issue => issue.Blocking)) { return Task.CompletedTask; }
        _previewDelay.Stop(); _executing = true;
        return RunAsync(async token =>
        {
            var document = await _store.ReadAsync();
            var validated = document.ValidatedPhotos.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var photos = document.Entries.Select(entry => entry.Photo).OfType<LogicalPhoto>().Where(photo => !validated.Contains(photo.JpegPath)).ToArray();
            var unclassified = photos.Count(photo => photo.Category == PhotoCategory.Unclassified);
            var unrated = photos.Count(photo => photo.Rating == 0);
            token.ThrowIfCancellationRequested();
            var proceed = confirmIncomplete == null
                ? await ConfirmExportAsync(_batch!, unclassified, unrated)
                : await confirmIncomplete(unclassified, unrated);
            if (!proceed)
            {
                WorkProgressText.Text = UiText.Get("Export annulé. Aucune nouvelle opération lancée.");
                return;
            }
            token.ThrowIfCancellationRequested();
            await RefreshSpaceAsync(token);
            if (_spaceBlocked) { ShowBatch(); return; }
            SpacePanel.Visibility = Visibility.Collapsed;
            var owner = new WindowInteropHelper(this).Handle;
            removal ??= new WindowsPhotoRemoval(owner, path => Dispatcher.InvokeAsync(() =>
                AskAsync(UiText.Get("Suppression définitive"), UiText.Get("La Corbeille est indisponible. Supprimer définitivement ce fichier ?"),
                    UiText.Get("Cette action est irréversible"), path, true, true)).Task.Unwrap());
            StateColumn.Visibility = Visibility.Visible;
            InitializeExecutionProgress();
            var generation = _workGeneration;
            var progress = new Progress<ValidationExecutionProgress>(update =>
            {
                if (!_busy || _closeApproved || generation != _workGeneration) { return; }
                if (IsCopy(update.File) && update.File.State >= FileActionState.Verified) { _verifiedCopies.Add(update.File.Id); }
                if (_rowsById.TryGetValue(update.File.Id, out var row))
                {
                    row.Update(update.File);
                    if (update.File.State == FileActionState.Completed) { _operations.Remove(row); _rowsById.Remove(update.File.Id); }
                }
                UpdateExecutionProgress(update.Completed);
            });
            RequiresProjectReload = true;
            try { _batch = await new ValidationExecutor(_store, removal).ExecuteAsync(_batch!, document, true, Progress(), token, progress); }
            finally
            {
                _batch = await _store.ReadValidationAsync() ?? _batch;
                ShowUnpaired(await _store.ReadAsync());
                await ShowBatchAsync(_lifetime.Token);
            }
        });
    }

    private static bool IsCopy(PlannedFile file) => !file.DirectMove && file.Kind != FileActionKind.Recycle;

    private void InitializeExecutionProgress()
    {
        _verifiedCopies.Clear();
        _copyTotal = _batch!.Files.Count(IsCopy);
        foreach (var file in _batch!.Files.Where(file => IsCopy(file) && file.State >= FileActionState.Verified)) { _verifiedCopies.Add(file.Id); }
        UpdateExecutionProgress(_batch.Files.Count(file => file.State == FileActionState.Completed));
    }

    private void UpdateExecutionProgress(int completed)
    {
        if (_batch is null) { return; }
        if (_batch.Files.Count == 0)
        {
            WorkProgress.IsIndeterminate = !_batch.Finalized;
            WorkProgress.Value = _batch.Finalized ? WorkProgress.Maximum : 0;
            WorkProgressText.Text = UiText.Get("Mise à jour de la photothèque uniquement. Aucun fichier modifié.");
            return;
        }
        WorkProgress.IsIndeterminate = false; WorkProgress.Maximum = Math.Max(1, _batch.Files.Count + _copyTotal);
        WorkProgress.Value = completed + _verifiedCopies.Count;
        WorkProgressText.Text = _copyTotal == 0
            ? UiText.Format($"{completed:N0} / {_batch.Files.Count:N0} fichiers traités")
            : UiText.Format($"{completed:N0} / {_batch.Files.Count:N0} fichiers traités · {_verifiedCopies.Count:N0} / {_copyTotal:N0} copies vérifiées");
    }

    private IProgress<string> Progress()
    {
        var generation = _workGeneration;
        return new Progress<string>(message => { if (_busy && !_closeApproved && generation == _workGeneration) { ValidationStatus.Text = message; } });
    }

    private Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy) { return _work; }
        _busy = true; _workGeneration++;
        WorkProgress.IsIndeterminate = !_executing;
        WorkProgressText.Text = "";
        UpdateControls();
        async Task Run()
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _workCancellation = cancellation;
            try { await action(cancellation.Token); }
            catch (OperationCanceledException) { ValidationStatus.Text = UiText.Get("Travail annulé ; toute validation commencée reste reprenable."); }
            catch (Exception exception)
            {
                ValidationStatus.Text = UiText.Get("Opération arrêtée : ") + exception.Message;
                ShowExportError(exception.Message);
            }
            finally { _workCancellation = null; _busy = _executing = false; UpdateControls(); }
        }
        return _work = Run();
    }

    private static string RemovalSummary(int count) => count == 1
        ? UiText.Get("1 photo à retirer de la photothèque") : UiText.Format($"{count:N0} photos à retirer de la photothèque");

    private async Task ShowBatchAsync(CancellationToken token)
    {
        await RefreshSpaceAsync(token);
        ShowBatch();
    }

    private void ShowBatch()
    {
        if (_batch is null) { return; }
        StateColumn.Visibility = _batch.Authorized && !_batch.Finalized ? Visibility.Visible : Visibility.Collapsed;
        ShowExportMode(_batch.KeepOriginals);
        if (_batch.Categories is not null) { DestinationOptions.Visibility = Visibility.Collapsed; ShowCategoryRules(_batch.Categories, _batch.KeepOriginals); }
        else if (_batch is { Authorized: true, Finalized: false })
        { RulesGrid.Visibility = Visibility.Collapsed; DestinationOptions.Visibility = Visibility.Visible; CategoryRulesPanel.Visibility = Visibility.Visible; CategoryRulesHint.Text = UiText.Get("Plan antérieur : les destinations et règles déjà confirmées sont conservées."); }
        _operations.Clear(); _rowsById.Clear();
        var paths = new ExportPaths(_batch.Files.Select(file => (file.Source, file.Destination))
            .Concat(_batch.HiddenPhotos.Select(path => (path, (string?)null))));
        foreach (var file in _batch.Files.Where(file => file.State != FileActionState.Completed))
        { var row = new OperationRow(file, paths); _operations.Add(row); _rowsById.Add(file.Id, row); }
        ShowIssues();
        var remaining = _operations.Count switch
        {
            0 => UiText.Get("Aucune opération prévue."),
            1 => _batch.Authorized ? UiText.Get("1 opération restante.") : UiText.Get("1 opération à confirmer."),
            _ => _batch.Authorized ? UiText.Format($"{_operations.Count:N0} opérations restantes.") : UiText.Format($"{_operations.Count:N0} opérations à confirmer.")
        };
        if (!_batch.Finalized && _batch.HiddenPhotos.Count > 0)
        {
            var copies = _operations.Count switch
            {
                0 => "",
                1 => UiText.Get("1 fichier à copier · "),
                _ => UiText.Format($"{_operations.Count:N0} fichiers à copier · ")
            };
            remaining = $"{copies}{RemovalSummary(_batch.HiddenPhotos.Count)}.";
            foreach (var path in _batch.HiddenPhotos) { _operations.Add(new OperationRow(path)); }
        }
        ValidationStatus.Text = _batch.Finalized ? UiText.Get("Export terminé. Catalogue et groupes actualisés.")
            : _batch.Error ?? (_batch.Authorized ? UiText.Get("Export interrompu. ") + remaining : remaining);
        if (_batch.Authorized) { InitializeExecutionProgress(); }
        else
        {
            WorkProgressText.Text = _batch.Issues.Any(issue => issue.Blocking)
                ? UiText.Get("Résolvez les blocages avant de valider.")
                : !_batch.HasChanges ? UiText.Get("Aucune modification à appliquer.")
                : UiText.Get("Vérifiez les sources et les destinations avant de valider.");
        }
        UpdateControls();
    }

    private void ShowUnpaired(SessionDocument document)
    {
        _unpairedPaths.Clear(); _anomalyNames.Clear();
        var entries = document.Entries.Where(entry => !InventoryEntry.IsNormal(entry.Status)).ToArray();
        foreach (var entry in entries)
        {
            foreach (var path in RecyclePaths.EntryPaths(entry)) { _unpairedPaths[path] = entry.DisplayStatus; }
        }
        foreach (var group in entries.Where(entry => entry.Photo is null).GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
        { _anomalyNames[group.Key] = group.SelectMany(RecyclePaths.EntryPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); }
        ShowIssues();
    }

    private void ShowIssues()
    {
        var messages = _unpairedPaths.ToDictionary(item => item.Key, item => new List<string> { item.Value }, StringComparer.OrdinalIgnoreCase);
        var blocking = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var issue in _batch?.Issues ?? [])
        {
            var paths = _anomalyNames.TryGetValue(issue.Path, out var actual) && actual.Length > 0 ? actual : [issue.Path];
            foreach (var path in paths)
            {
                if (!messages.TryGetValue(path, out var details)) { messages[path] = details = []; }
                // The inventory status already explains this generic warning for the same file.
                if (!(details.Count > 0 && issue.Message == "Anomalie d'inventaire : fichiers laissés intacts.") && !details.Contains(issue.Message))
                { details.Add(UiText.Get(issue.Message)); }
                if (issue.Blocking) { blocking.Add(path); }
            }
        }
        IssuesList.ItemsSource = messages.OrderByDescending(item => blocking.Contains(item.Key)).ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(item => new IssueRow(item.Key, blocking.Contains(item.Key), item.Value)).ToArray();
        IssuesPanel.Header = UiText.Format($"⚠ À vérifier · {messages.Count:N0}   |   Blocages · {blocking.Count:N0}");
        if (messages.Count > 0 && IssuesPanel.Visibility != Visibility.Visible) { IssuesPanel.IsExpanded = true; }
        IssuesPanel.Visibility = messages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _blockingIssues = blocking.Count > 0;
        LayoutReview();
    }

    internal sealed class IssueRow(string path, bool blocking, List<string> messages)
    {
        public string FullPath => path;
        public string PreviewPath => path;
        public string Name => Path.GetFileName(path) is { Length: > 0 } name ? name : path;
        public bool Blocking => blocking;
        public string Status => blocking ? UiText.Get("Bloquant") : UiText.Get("Inchangé");
        public string Reason => messages[0];
        public string Details => string.Join(Environment.NewLine, messages.Skip(1));
    }

    private bool _manualSplit;
    private bool _blockingIssues;

    private void ExportContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep both tables reachable when the category rules or several drives are visible.
        var spare = Math.Max(0, e.NewSize.Height - 500);
        SpaceViewport.MaxHeight = Math.Min(116, 60 + spare * 0.3);
        UpdateOptionsHeight();
    }

    private void UpdateOptionsHeight()
    {
        var spare = Math.Max(0, ExportContent.ActualHeight - 500);
        var warnings = IssuesPanel.IsExpanded && IssuesPanel.Visibility == Visibility.Visible;
        var extra = (OperationsPanel.IsExpanded ? 0 : 60) + (warnings ? 0 : 64);
        ExportOptions.MaxHeight = Math.Min(264, 104 + extra + spare * 0.7);
    }

    private void ReviewArea_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutReview();

    private void ReviewExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) { LayoutReview(); }
    }

    private void ReviewDragStarted(object sender, DragStartedEventArgs e) => _manualSplit = true;

    private void ReviewSplitter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down) { _manualSplit = true; }
    }

    private void ResetReviewSplit(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _manualSplit = false;
        LayoutReview();
    }

    private void LayoutReview()
    {
        UpdateOptionsHeight();
        var operations = OperationsPanel.IsExpanded;
        var warnings = IssuesPanel.Visibility == Visibility.Visible && IssuesPanel.IsExpanded;
        OperationsGrid.Visibility = operations ? Visibility.Visible : Visibility.Collapsed;
        var open = operations && warnings;
        ReviewSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        var height = Math.Max(0, ReviewArea.ActualHeight - ReviewSplitter.Height);
        OperationsRow.MinHeight = open ? Math.Min(60, height * 0.38) : 0;
        WarningsRow.MinHeight = open ? Math.Min(72, height * 0.45) : 0;
        if (!open)
        {
            _manualSplit = false;
            OperationsRow.Height = operations ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            WarningsRow.Height = warnings ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            return;
        }
        if (_manualSplit || height == 0) { return; }

        // Measure short lists at the actual width so wrapped details get enough room.
        var count = IssuesList.Items.Count;
        var fraction = _blockingIssues ? 0.60 : count > 10 ? 0.50 : 0.35;
        if (!_blockingIssues && count <= 3 && ReviewArea.ActualWidth > 0)
        {
            WarningArea.Measure(new Size(ReviewArea.ActualWidth, double.PositiveInfinity));
            fraction = Math.Min(1 - OperationsRow.MinHeight / height, Math.Ceiling(WarningArea.DesiredSize.Height) / height);
        }
        // Both rows use star sizing so a manual split survives window resizing.
        OperationsRow.Height = new GridLength(1 - fraction, GridUnitType.Star);
        WarningsRow.Height = new GridLength(fraction, GridUnitType.Star);
    }

    private static string ModeLabel(bool keep) => keep ? UiText.Get("Originaux conservés") : UiText.Get("Originaux NON CONSERVÉS");

    private void ShowExportMode(bool keep)
    {
        ModeTitle.Text = ModeLabel(keep);
        ModeTitle.SetResourceReference(ForegroundProperty, keep ? "Success" : "Error");
        ExportModeHint.Text = keep
            ? UiText.Get("Les photos retirées de la photothèque OpenCull resteront sur le disque.")
            : UiText.Get("Les fichiers seront déplacés ou envoyés à la Corbeille selon les règles de chaque catégorie.");
    }

    private void ShowCategoryRules(IReadOnlyList<CategoryDefinition> categories, bool keepOriginals)
    {
        static string Label(PhotoFiles value) => value switch
        {
            PhotoFiles.Pair => "JPEG + RAW", PhotoFiles.Jpeg => "JPEG", PhotoFiles.Raw => "RAW", _ => "—"
        };
        ShowExportMode(keepOriginals);
        CategoryRulesPanel.Visibility = Visibility.Visible;
        RulesGrid.Visibility = Visibility.Visible;
        TransferRule.Header = keepOriginals ? UiText.Get("Copier") : UiText.Get("Déplacer");
        DeleteRule.Header = keepOriginals ? UiText.Get("Retirer de la photothèque") : UiText.Get("Supprimer");
        DeleteRule.Width = new DataGridLength(keepOriginals ? 190 : 112);
        RulesGrid.ItemsSource = categories.Select(category => new
        {
            Name = category.DisplayName,
            Transfer = Label(category.Move),
            Delete = Label(category.Delete),
            Folder = category.Move == PhotoFiles.None ? "—" : category.Destination ?? UiText.Get("Dossier à choisir")
        }).ToArray();
        CategoryRulesHint.Text = UiText.Get("Modifier ces règles dans Options › Préférences › Catégories.");
    }

    private void UpdateControls()
    {
        if (ExecuteButton is null) { return; }
        var pending = _batch is { Authorized: true, Finalized: false }; var finished = _batch is { Finalized: true };
        Destinations.IsEnabled = PreserveSubfolders.IsEnabled = !_busy && !pending && !finished;
        var blocked = _batch?.Issues.Any(issue => issue.Blocking) == true;
        ErrorsButton.Visibility = !_busy && !finished && blocked ? Visibility.Visible : Visibility.Collapsed;
        RefreshSpaceButton.IsEnabled = !_busy;
        ExecuteButton.IsEnabled = !_busy && _batch is { Finalized: false } && _batch.HasChanges && !blocked && !_spaceBlocked;
        ExecuteButton.Content = pending ? UiText.Get("Reprendre la validation") : UiText.Get("Valider les opérations");
        ExecuteButton.Visibility = _busy || finished || blocked ? Visibility.Collapsed : Visibility.Visible;
        FinishButton.Visibility = !_busy && finished ? Visibility.Visible : Visibility.Collapsed;
        DiscardButton.IsEnabled = !_busy && pending && _batch!.Files.All(file => file.State == FileActionState.Pending);
        DiscardButton.Visibility = DiscardButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        CancelWorkButton.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        WorkProgress.Visibility = _busy || _batch?.Authorized == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Inputs_Changed(object sender, RoutedEventArgs e)
    {
        if (_busy || ExecuteButton is null || _batch is { Authorized: true, Finalized: false } || !IsLoaded) { return; }
        _batch = null; _operations.Clear(); _rowsById.Clear(); IssuesList.ItemsSource = null; IssuesPanel.Visibility = Visibility.Collapsed;
        LayoutReview();
        SpacePanel.Visibility = Visibility.Collapsed;
        ValidationStatus.Text = UiText.Get("Actualisation du tableau…"); UpdateControls();
        _previewDelay.Stop(); _previewDelay.Start();
    }

    private async void Discard_Click(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        var current = await _store.ReadValidationAsync();
        if (current is not { Authorized: true, Finalized: false } || current.Files.Any(file => file.State != FileActionState.Pending))
        { throw new InvalidOperationException(UiText.Get("Un plan ayant commencé des opérations ne peut pas être abandonné automatiquement.")); }
        _batch = current with { Finalized = true, Error = "Unstarted plan explicitly abandoned." };
        RequiresProjectReload = true;
        await _store.SaveBatchAsync(_batch); await ShowBatchAsync(token);
        ValidationStatus.Text = UiText.Get("Plan non commencé abandonné. Aucun fichier déplacé ou supprimé.");
    });

    private void ChooseDestination_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = UiText.Get("Choisir une destination") };
        if (dialog.ShowDialog(this) != true) { return; }
        var textBox = (((Button)sender).Tag as string) switch { "A" => DestinationA, "B" => DestinationB, _ => DestinationC };
        textBox.Text = dialog.FolderName;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _workCancellation?.Cancel();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closeApproved) { return; }
        e.Cancel = true;
        if (_closing) { return; }
        _closing = true; _answer?.TrySetResult(false); _previewDelay.Stop(); _lifetime.Cancel();
        await Task.Yield(); await _work;
        _closeApproved = true; Close();
    }

    internal sealed class ExportPaths
    {
        private readonly Dictionary<string, string> _common = new(StringComparer.OrdinalIgnoreCase);

        public ExportPaths(IEnumerable<(string Source, string? Destination)> rows)
        {
            foreach (var (source, destination) in rows)
            {
                if (destination is not null && !SameRoot(source, destination)) { continue; }
                Include(source);
                if (destination is not null) { Include(destination); }
            }
        }

        private static bool SameRoot(string source, string destination) =>
            string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase);

        private void Include(string path)
        {
            var root = Path.GetPathRoot(path)!;
            if (!_common.TryGetValue(root, out var common))
            {
                _common[root] = Path.GetDirectoryName(path)!;
                return;
            }
            // Compare whole directory names so Session and Session-2 are never conflated.
            while (common.Length > root.Length && !path.StartsWith(common + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                common = Path.GetDirectoryName(common)!;
            }
            _common[root] = common;
        }

        public (FileLabel Source, FileLabel Destination) Labels(string source, string destination)
        {
            if (!SameRoot(source, destination)) { return (new(source, source), new(destination, destination)); }
            var common = _common[Path.GetPathRoot(source)!];
            var parent = Path.GetDirectoryName(common);
            return (new(source, Path.GetFileName(source)),
                new(destination, parent is null ? destination : Path.GetRelativePath(parent, destination)));
        }
    }

    internal sealed class FileLabel(string fullPath, string displayPath)
    {
        public string FullPath => fullPath;
        public string? PreviewPath { get; set; }
        public string Extension { get; } = Path.GetExtension(fullPath);
        public string Stem => displayPath[..^Extension.Length];
        public string FullStem => FullPath[..^Extension.Length];

        public string Type => Extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "JPEG",
            "" or ".xmp" => "",
            _ => "RAW"
        };
    }

    private sealed class OperationRow : INotifyPropertyChanged
    {
        private PlannedFile? file;
        public OperationRow(string source)
        {
            Source = new(source, Path.GetFileName(source));
            Source.PreviewPath = source;
            Destination = new(UiText.Get("Sur le disque, sans modification"), UiText.Get("Sur le disque, sans modification"));
        }
        public OperationRow(PlannedFile planned, ExportPaths paths)
        {
            file = planned;
            if (planned.Destination is { } path) { (Source, Destination) = paths.Labels(planned.Source, path); }
            else
            {
                Source = new(planned.Source, Path.GetFileName(planned.Source));
                Destination = new(UiText.Get("Corbeille Windows"), UiText.Get("Corbeille Windows"));
            }
            Source.PreviewPath = planned.PhotoPath;
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Action => file is { Generated: true } ? UiText.Format($"Créer XMP · {file.Rating}★")
            : file is { Rating: > 0 } ? $"{(file.Kind == FileActionKind.Copy ? UiText.Get("Copier") : UiText.Get("Déplacer"))} · {file.Rating}★"
            : file?.Kind switch { null => UiText.Get("Retirer de la photothèque"), FileActionKind.Copy => UiText.Get("Copier"), FileActionKind.Move => UiText.Get("Déplacer"), _ => UiText.Get("Supprimer") };
        public FileLabel Source { get; }
        public FileLabel Destination { get; }
        public string State => file?.State switch
        {
            null => UiText.Get("À la fin de l’export"),
            FileActionState.Pending => UiText.Get("En attente"),
            FileActionState.Copying => UiText.Get("Copie en cours"),
            FileActionState.CopyReady => UiText.Get("Copie prête"),
            FileActionState.Verified => UiText.Get("Copie vérifiée"),
            FileActionState.Removing => UiText.Get("Retrait en cours"),
            FileActionState.Moving => UiText.Get("Déplacement en cours"),
            _ => UiText.Get("Terminé"),
        };
        public void Update(PlannedFile updated) { file = updated; PropertyChanged?.Invoke(this, new(nameof(State))); }
    }
}
