using System.Windows;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private bool _mutationPending;
    private CancellationTokenSource? _fileCancellation;
    internal Task FileOperationWork { get; private set; } = Task.CompletedTask;
    private void ResumeMutation_Click(object sender, RoutedEventArgs e) => FileOperationWork = ResumeMutationAsync();

    private async Task ResumeMutationAsync()
    {
        if (_project is not { } project || _decisionSaving || _inventoryBusy || _closingAttempt || _closed) { return; }
        _decisionSaving = true; UpdateSessionControls();
        using var cancellation = new CancellationTokenSource(); _fileCancellation = cancellation;
        var completed = false; var needsRefresh = false;
        try
        {
            var plan = await project.ReadMutationAsync();
            if (plan is not { Finalized: false }) { return; }
            var unstarted = plan.Files.All(file => file.State == MutationState.Pending);
            var answer = ThemedWindow.Confirm(this, (plan.Kind == MutationKind.Recycle ? RecycleSummary(plan, (await project.ReadAsync()).Options) : UiText.Get("Transformation JPEG interrompue :")) + "\n" + string.Join("\n", plan.Files.Select(file => file.Source))
                + (unstarted ? UiText.Get("\n\nAucun fichier traité. Annuler conserve le journal pour une reprise ultérieure.") : UiText.Get("\n\nReprendre les fichiers restants ?")),
                UiText.Get("Reprendre les fichiers"), UiText.Get("Reprendre"), alternative: unstarted ? UiText.Get("Abandonner le plan") : null);
            if (unstarted && answer == MessageBoxResult.No) { await project.AbandonMutationAsync(plan.Id); return; }
            if (answer != MessageBoxResult.Yes) { return; }
            if (plan.Kind == MutationKind.Transform)
            { await new PhotoTransformService(project).ExecuteAsync(plan, await project.ReadAsync(), true, resume: true, token: cancellation.Token); }
            else
            { await new ImmediateRecycleService(project, CreateWindowsRemoval()).ExecuteAsync(plan, await project.ReadAsync(), true, resume: true, token: cancellation.Token); }
            completed = true; needsRefresh = plan.Kind == MutationKind.Transform;
            if (!_closingAttempt) { await DisplayDocumentAsync(await project.ReadAsync(), await project.ReadGroupsAsync()); }
        }
        catch (OperationCanceledException) { StatusText.Text = UiText.Get("Reprise interrompue ; le journal est conservé."); }
        catch (Exception exception) { StatusText.Text = UiText.Get("Reprise impossible : ") + exception.Message; }
        finally
        {
            try
            {
                _mutationPending = await project.ReadMutationAsync() is { Finalized: false };
                if (!_mutationPending) { await project.ReconcileCategoriesAsync(_categoryPreferences.Categories, _categoryPreferences.RemovedIds); }
            }
            catch { _mutationPending = true; }
            _fileCancellation = null; _decisionSaving = false; UpdateSessionControls();
        }
        if (completed && needsRefresh && !_closingAttempt && !_closed) { await RefreshSourceAsync(); }
    }
}
