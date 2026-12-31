using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private readonly Stopwatch _libraryLoadClock = new();
    private DispatcherTimer? _libraryLoadTimer;
    private int _libraryLoadRevision;
    private int _libraryLoadStage;

    private int BeginLibraryLoading(string title)
    {
        _libraryLoadRevision++;
        _libraryLoadStage = 0;
        LibraryLoadingCancel.Content = UiText.Get("Annuler");
        LibraryLoadingTitle.Text = title;
        if (_creatingProject)
        {
            LibraryLoadingPanel.Child = null;
            WizardLoadingHost.Child = LoadingContent;
        }
        else { LibraryLoadingPanel.Visibility = Visibility.Visible; }
        PhotoGrid.Visibility = Visibility.Hidden;
        LibraryLoadingFile.Text = "";
        _libraryLoadClock.Restart();
        if (_libraryLoadTimer is null)
        {
            _libraryLoadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _libraryLoadTimer.Tick += (_, _) => UpdateLibraryLoadingElapsed();
        }
        _libraryLoadTimer.Start();
        UpdateLibraryLoadingElapsed();
        return _libraryLoadRevision;
    }

    private void UpdateLibraryLoading(int stage, string phase, string detail, int? completed = null, int? total = null, string? path = null)
    {
        if (_closed || !_libraryLoadClock.IsRunning || stage < _libraryLoadStage) { return; }
        _libraryLoadStage = stage;
        LibraryLoadingCancel.Visibility = stage == 5 ? Visibility.Collapsed : Visibility.Visible;
        LibraryLoadingPhase.Text = UiText.Format($"Étape {stage}/5 · {phase}");
        LibraryLoadingDetail.Text = detail + (total is > 0 ? $" · {Math.Clamp(100.0 * (completed ?? 0) / total.Value, 0, 100):0} %" : "");
        StatusText.Text = phase + " : " + LibraryLoadingDetail.Text;
        LibraryLoadingBar.IsIndeterminate = total is null;
        LibraryLoadingBar.Value = total is > 0 ? Math.Clamp(100.0 * (completed ?? 0) / total.Value, 0, 100) : 0;
        LibraryLoadingFile.Text = path is null ? "" : Path.GetFileName(path);
        LibraryLoadingFile.ToolTip = path;
        UpdateLibraryLoadingElapsed();
    }

    private IProgress<InventoryProgress> InventoryLoadingProgress(int revision) => new Progress<InventoryProgress>(item =>
    {
        // Ignore delayed dispatcher reports from a finished scan or an earlier phase.
        if (revision != _libraryLoadRevision) { return; }
        var count = item.InspectingPairs ? UiText.Format($"{item.Completed:N0} / {item.Total:N0} photos vérifiées et analysées")
            : UiText.Format($"{item.Completed:N0} fichiers examinés · recherche des JPEG et RAW");
        UpdateLibraryLoading(item.InspectingPairs ? 2 : 1, item.InspectingPairs ? UiText.Get("Lecture et analyse des photos") : UiText.Get("Inventaire du dossier"),
            count, item.Completed, item.Total, item.CurrentPath);
    });

    private void UpdateLibraryLoadingElapsed() => LibraryLoadingElapsed.Text =
        UiText.Format($"Temps écoulé : {_libraryLoadClock.Elapsed:hh\\:mm\\:ss}");

    private void EndLibraryLoading()
    {
        _libraryLoadRevision++;
        _libraryLoadTimer?.Stop();
        _libraryLoadClock.Stop();
        LibraryLoadingBar.IsIndeterminate = false;
        LibraryLoadingPanel.Visibility = Visibility.Collapsed;
        if (WizardLoadingHost.Child != null)
        {
            WizardLoadingHost.Child = null;
            LibraryLoadingPanel.Child = LoadingContent;
        }
        PhotoGrid.Visibility = Visibility.Visible;
    }
}
