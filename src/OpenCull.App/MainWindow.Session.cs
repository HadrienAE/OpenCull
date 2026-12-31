using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace OpenCull.App;

public partial class MainWindow
{
    private SqliteSessionStore? _project;
    private SessionDocument? _lastDocument;
    private HashSet<string> _validatedPhotoPaths = new(StringComparer.OrdinalIgnoreCase);
    private Task _saveTail = Task.CompletedTask;
    private int _pendingSaves;
    private bool _progressDirty;
    private bool _progressSaveScheduled;
    private (SqliteSessionStore Store, string? Path, bool Native)? _latestProgress;
    private bool _restoringSession;
    private bool _decisionSaving;
    private bool _inventoryBusy;
    private bool _closingAttempt;
    private bool _closeApproved;
    private string? _saveError;
    private int _totalPhotos;
    private int _classifiedPhotos;
    private int _ratedPhotos;

    private async void NewProject_Click(object sender, RoutedEventArgs e) => await ManageFoldersAsync(true);
    private async void ImportPhotos_Click(object sender, RoutedEventArgs e) => await ManageFoldersAsync(_project is null);

    private async Task ManageFoldersAsync(bool create)
    {
        if (_inventoryBusy || _decisionSaving || _closingAttempt || _closed) { return; }
        var extensions = RawExtensions;
        var editor = new FolderEditor(create ? [] : _lastDocument?.Folders ?? [], create, DisplayLoader, extensions);
        if (create) { StartWizard(editor); return; }
        var dialog = new ThemedWindow
        {
            Owner = this, Content = editor, Title = UiText.Get("OpenCull — Dossiers de photos"), Icon = Icon,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 940, Height = 610,
            MinWidth = 700, MinHeight = 410, Background = Background, Foreground = Foreground
        };
        if (dialog.ShowModal() != true) { return; }
        if (editor.RelocationSource is { } source) { await PickRelocationAsync(source); }
        else { await RefreshSourceAsync(editor.RefreshRequested ? null : editor.Folders); }
    }

    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiText.Get("Ouvrir un projet OpenCull"),
            Filter = UiText.Get("Projet OpenCull (*.ocproj)|*.ocproj"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            await OpenProjectAsync(dialog.FileName);
        }
    }

    internal async Task CreateProjectAsync(string folder, string projectPath)
    {
        if (await CreateProjectAsync([new(Path.GetFullPath(folder), false)], projectPath)) { StartTour(firstProject: true); }
    }

    private async Task<bool> CreateProjectAsync(IReadOnlyList<ImportFolder> folders, string projectPath, IReadOnlyList<CategoryDefinition>? categories = null, bool? keepOriginals = null, GroupingLevel level = GroupingLevel.High)
    {
        if (File.Exists(projectPath))
        {
            SaveText.Text = UiText.Get("Ce fichier existe déjà. Ouvrez-le ou choisissez un autre nom ; aucun fichier n'a été remplacé.");
            return false;
        }

        await LoadFoldersAsync(folders, keepLoadingVisible: true, level: level);
        if (_closed || _lastDocument is null || _project is not null)
        {
            EndLibraryLoading();
            return false;
        }

        SetBusy(true);
        try
        {
            UpdateLibraryLoading(5, UiText.Get("Enregistrement du catalogue"), UiText.Format($"{_allPhotos.Length:N0} photos · {_groups.Count(group => group.Members.Count > 1):N0} groupes à conserver"));
            var selected = SelectedEntry?.Photo?.JpegPath;
            var document = _lastDocument with { SelectedJpegPath = selected, NativeSize = _nativeSize };
            var store = await SqliteSessionStore.CreateAsync(projectPath, document);
            if (_closed)
            {
                store.Dispose();
                return false;
            }

            try
            {
                await store.SaveGroupsAsync(_groups, level);
                await store.ReconcileCategoriesAsync(categories ?? _defaults.Categories, keepOriginals: keepOriginals ?? _defaults.KeepOriginals);
            }
            catch { store.Dispose(); throw; }
            _project = store;
            _categoryPreferences = new CategoryPreferences();
            await _categoryPreferences.SaveAsync(categories ?? _defaults.Categories, keepOriginals ?? _defaults.KeepOriginals);
            UpdateCategoryChoices();
            UpdateProgress(recalculate: true);
            _saveError = null;
            _progressDirty = false;
            StatusText.Text = "";
            _logger.LogInformation("Project created: {Path}", store.ProjectPath);
            return true;
        }
        catch (Exception exception)
        {
            _saveError = UiText.Get("Création impossible : ") + exception.Message;
            _logger.LogError(exception, "Cannot create project");
            return false;
        }
        finally
        {
            EndLibraryLoading();
            SetBusy(false);
            UpdateClassificationControls();
            UpdateSaveStatus();
        }
    }

    internal async Task OpenProjectAsync(string projectPath)
    {
        if (_project is not null && string.Equals(_project.ProjectPath, Path.GetFullPath(projectPath),
            StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SetBusy(true);
        SqliteSessionStore? candidate = null;
        try
        {
            if (!await ConfirmDraftReplacementAsync() || !await FlushSavesAsync())
            {
                return;
            }

            // Validate and read first, preserving the current project on failure.
            candidate = await SqliteSessionStore.OpenAsync(projectPath);
            var document = await candidate.ReadAsync();
            var savedCategories = await candidate.ReadCategoriesAsync();
            var preferences = new CategoryPreferences();
            await preferences.SaveAsync(savedCategories ?? _defaults.Categories, await candidate.ReadKeepOriginalsAsync());
            var removed = savedCategories is null ? _defaults.RemovedIds : preferences.RemovedIds;
            var pendingMutation = await candidate.ReadMutationAsync() is { Finalized: false };
            var pendingRename = await candidate.ReadRenameAsync() is { Finalized: false };
            var savedGroups = await candidate.ReadGroupsAsync();
            var savedLevel = await candidate.ReadGroupingLevelAsync();
            var pendingValidation = await candidate.ReadValidationAsync() is { Authorized: true, Finalized: false };
            if (!pendingValidation && !pendingRename && !pendingMutation)
            {
                await candidate.ReconcileCategoriesAsync(preferences.Categories, removed);
                document = await candidate.ReadAsync();
            }
            CategoryDefinitions.Reconcile(document, preferences.Categories, removed);
            if (_closed)
            {
                return;
            }

            _displayCancellation?.Cancel();
            ResetComparison();
            _project?.Dispose();
            DeleteDraftWorkspace();
            _project = candidate;
            CurrentGroupingLevel = savedLevel;
            candidate = null;
            Home.Visibility = Visibility.Collapsed;
            _categoryPreferences = preferences;
            UpdateCategoryChoices();
            if (IsManagedDraft(_project.ProjectPath)) { _draftFolder = Path.GetDirectoryName(_project.ProjectPath); }
            else { RememberProject(_project.ProjectPath); }
            _groups = savedGroups;
            SetSessionDocument(document);
            _validationPending = pendingValidation;
            _renamePending = pendingRename;
            _mutationPending = pendingMutation;
            _saveError = null;
            _progressDirty = false;
            _restoringSession = true;
            _categorySyncFailed = false;
            try
            {
                PhotoGrid.ItemsSource = null;
                ClearPreview();
                DisplayLoader.Clear();
                _rawExtensions = string.Join(", ", document.Options.RawExtensions);
                ShowFolders(document.Folders);
                var photos = document.Entries.Where(entry => entry.Photo is not null).ToArray();
                _nativeSize = document.NativeSize;
                SetLibraryEntries(photos);
                SelectLibraryPhoto(document.SelectedJpegPath);
                StatusText.Text = "";
            }
            finally
            {
                _restoringSession = false;
            }

            UpdateClassificationControls();
            UpdateProgress(recalculate: true);
            await ShowSelectionAsync();
            if (_project is { } opened) { await DetectMissingSourcesAsync(opened, document); }
            _logger.LogInformation("Project reopened: {Path}", _project?.ProjectPath);
        }
        catch (Exception exception)
        {
            _saveError = UiText.Get("Ouverture impossible : ") + exception.Message;
            _logger.LogError(exception, "Cannot open project");
            return;
        }
        finally
        {
            candidate?.Dispose();
            SetBusy(false);
            UpdateSaveStatus();
        }
        StartTour(firstProject: true);
    }

    private async Task<bool> ReleaseProjectAsync()
    {
        if (!await ConfirmDraftReplacementAsync() || !await FlushSavesAsync())
        {
            return false;
        }

        _project?.Dispose();
        _project = null;
        _categoryPreferences = _defaults;
        UpdateCategoryChoices();
        _categorySyncFailed = false;
        DeleteDraftWorkspace();
        _classificationScope = null;
        _groups = [];
        _allPhotos = [];
        _classificationSummary.Reset([]);
        _totalPhotos = _classifiedPhotos = _ratedPhotos = 0;
        UpdateFilterCounts();
        _validationPending = false;
        _renamePending = false;
        _mutationPending = false;
        ResetComparison();
        _saveError = null;
        _progressDirty = false;
        StatusText.Text = "";
        UpdateSaveStatus();
        return true;
    }

    internal async Task<bool> FlushSavesAsync()
    {
        await DrainWritesAsync();
        if (_progressDirty || _failedBatch is not null)
        {
            SaveText.Text = UiText.Get("Des modifications ne sont pas enregistrées. Réessayez la sauvegarde avant de changer de projet.");
            return false;
        }

        return true;
    }

    private async Task DrainWritesAsync()
    {
        Task pending;
        do
        {
            pending = _saveTail;
            await pending;
        }
        while (!ReferenceEquals(pending, _saveTail));
    }

    private Task EnqueueSave(Func<Task> write, Action committed, Action<Exception> failed)
    {
        var previous = _saveTail;
        _pendingSaves++;
        UpdateSaveStatus();
        async Task RunAsync()
        {
            try
            {
                await previous;
                await write();
                committed();
            }
            catch (Exception exception)
            {
                failed(exception);
                _logger.LogError(exception, "Autosave failed");
            }
            finally
            {
                _pendingSaves--;
                UpdateSaveStatus();
            }
        }

        _saveTail = RunAsync();
        return _saveTail;
    }

    private void QueueProgressSave()
    {
        if (_project is not { } project || _restoringSession || _closed)
        {
            return;
        }

        _progressDirty = true;
        _latestProgress = (project, SelectedEntry?.Photo?.JpegPath, _nativeSize);
        if (_progressSaveScheduled) { return; }
        _progressSaveScheduled = true;
        // Keep at most one navigation writer queued. Intermediate selections have no durable value.
        _ = EnqueueSave(async () =>
        {
            while (_latestProgress is { } snapshot)
            {
                _latestProgress = null;
                await snapshot.Store.SaveProgressAsync(snapshot.Path, snapshot.Native);
            }
        }, () =>
        {
            _progressSaveScheduled = false;
            _progressDirty = false;
        }, exception =>
        {
            _progressSaveScheduled = false;
            _saveError = UiText.Get("Progression non enregistrée : ") + exception.Message;
        });
    }

    internal Task ApplyDecisionAsync(PhotoCategory category, int rating, LogicalPhoto? target = null, bool preserveCategoryIdentity = false)
    {
        var photo = target ?? SelectedEntry?.Photo;
        return photo is null ? Task.CompletedTask : ApplySelectionDecisionAsync([photo],
            preserveCategoryIdentity && category == photo.Category ? null : category, rating);
    }

    private void UpdateClassificationControls()
    {
        if (SelectedFilename is null) { return; }
        UpdateSelectionPresentation();
        UpdateSessionControls();
    }

    private void UpdateSessionControls()
    {
        var idle = !_inventoryBusy && !_closingAttempt && !_closed;
        LibraryLoadingCancel.IsEnabled = CancelButton.IsEnabled = _inventoryBusy && _scanCancellation is { IsCancellationRequested: false } && !_closingAttempt;
        Home.IsEnabled = idle && !_decisionSaving;
        PhotoGrid.IsEnabled = MembersList.IsEnabled = idle;
        PhotoSurface.IsEnabled = idle;
        UpdateZoomAvailability();
        UpdateNavigation();
        UpdateComparisonControls();
        CanClassify = idle && !_decisionSaving && _failedBatch is null
            && !_categorySyncFailed
            && !_validationPending && !_renamePending && !_mutationPending && _project is not null;
        ValidationButton.IsEnabled = idle && _project is not null && !_decisionSaving && !_renamePending && !_mutationPending && !_categorySyncFailed;
        ResumeRenameButton.Visibility = _renamePending ? Visibility.Visible : Visibility.Collapsed;
        ResumeRenameButton.IsEnabled = idle && _project is not null && !_decisionSaving;
        RetrySaveButton.IsEnabled = idle && _project is not null && _pendingSaves == 0
            && (_progressDirty || _failedBatch is not null || _saveError is not null);
        UpdateMenuControls();
        UpdateKeepButton();
        UpdateProgress();
    }

    private void UpdateSaveStatus()
    {
        UpdateProjectTitle();
        SaveText.SetResourceReference(TextBlock.ForegroundProperty, _saveError is not null ? "Error" : "Accent");
        SaveText.Text = _pendingSaves > 0 ? UiText.Format($"Enregistrement en cours ({_pendingSaves})…")
            : _saveError ?? (_project is null ? "" : IsDraftProject
                ? UiText.Get("Projet provisoire · Ctrl+S pour enregistrer") : "");
        UpdateSessionControls();
    }

    private void UpdateProgress(bool recalculate = false)
    {
        if (recalculate)
        {
            _totalPhotos = _classificationSummary.Total;
            _classifiedPhotos = _classificationSummary.Classified;
            _ratedPhotos = _classificationSummary.Rated;
            UpdateFilterCounts();
        }

        ProjectProgressPanel.Visibility = _project is null || _totalPhotos == 0 || _renamePending || _mutationPending
            ? Visibility.Collapsed : Visibility.Visible;
        ClassifiedProgress.Maximum = RatedProgress.Maximum = _totalPhotos;
        ClassifiedProgress.Value = _classifiedPhotos;
        RatedProgress.Value = _ratedPhotos;
    }

    private async void RetrySave_Click(object sender, RoutedEventArgs e)
    {
        if (_categorySyncFailed)
        {
            try { await ApplyCategoryPreferencesAsync(_categoryPreferences.Categories, _categoryPreferences.KeepOriginals); }
            catch { UpdateSaveStatus(); }
            return;
        }
        if (_failedBatch is { } batch)
        {
            _failedBatch = null;
            await ApplyBatchDecisionAsync(batch.Decisions, batch.Kind);
        }
        else
        {
            _saveError = null;
        }

        QueueProgressSave();
        await FlushSavesAsync();
        UpdateSaveStatus();
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (Tour.IsVisible) { e.Cancel = true; FinishTour(this, new()); return; }
        if (_closeApproved)
        {
            return;
        }

        e.Cancel = true;
        if (_closingAttempt)
        {
            return;
        }

        _closingAttempt = true;
        _scanCancellation?.Cancel();
        _displayCancellation?.Cancel();
        _fileCancellation?.Cancel();
        UpdateSessionControls();
        try
        {
            // Leave the original Closing event before requesting the final Close.
            await Task.Yield();
            await FileOperationWork;
            await DrainWritesAsync();
            if (!await ConfirmDraftReplacementAsync()) { return; }
            if ((_progressDirty || _failedBatch is not null) && ThemedWindow.Confirm(this,
                UiText.Get("Des modifications de classement ou de progression n'ont pas pu être enregistrées. Quitter avec les dernières valeurs sauvegardées ?"),
                UiText.Get("Modifications non enregistrées"), UiText.Get("Quitter sans enregistrer")) != MessageBoxResult.Yes)
            {
                return;
            }

            _project?.Dispose();
            _project = null;
            DeleteDraftWorkspace();
            SaveLayout();
            _closeApproved = true;
            Close();
        }
        finally
        {
            _closingAttempt = false;
            if (!_closed)
            {
                UpdateSessionControls();
            }
        }
    }
}
