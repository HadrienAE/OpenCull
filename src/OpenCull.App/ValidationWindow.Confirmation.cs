using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenCull.Core;

namespace OpenCull.App;

public partial class ValidationWindow
{
    private TaskCompletionSource<bool>? _answer;

    private Task<bool> ConfirmExportAsync(ValidationBatch batch, int unclassified, int unrated)
    {
        var warnings = new List<string>();
        if (unclassified > 0)
        {
            warnings.Add(unclassified == 1 ? UiText.Get("1 photo sans catégorie restera dans la photothèque sans être exportée.")
                : UiText.Format($"{unclassified:N0} photos sans catégorie resteront dans la photothèque sans être exportées."));
        }
        if (unrated > 0)
        {
            warnings.Add(unrated == 1 ? UiText.Get("1 photo n’a pas de note.") : UiText.Format($"{unrated:N0} photos n’ont pas de note."));
        }
        var skipped = batch.Issues.Count(issue => !issue.Blocking && issue.Message != "Photo déjà validée : laissée intacte.");
        if (skipped > 0)
        {
            warnings.Add(skipped == 1 ? UiText.Get("Un élément à vérifier sera ignoré.") : UiText.Format($"{skipped:N0} éléments à vérifier seront ignorés."));
        }
        var actions = batch.Files.Where(file => !file.Generated && file.State != FileActionState.Completed).GroupBy(file => file.Kind)
            .Select(group =>
            {
                var count = group.Count();
                var action = group.Key switch
                {
                    FileActionKind.Copy => UiText.Get("à copier"),
                    FileActionKind.Move => UiText.Get("à déplacer"),
                    _ => UiText.Get("à envoyer à la Corbeille")
                };
                return (count == 1 ? UiText.Get("1 fichier ") : UiText.Format($"{count:N0} fichiers ")) + action;
            }).ToList();
        var generated = batch.Files.Count(file => file.Generated && file.State != FileActionState.Completed);
        var rated = batch.Files.Count(file => file.Rating > 0 && file.State != FileActionState.Completed);
        if (generated > 0) { actions.Add(UiText.Format($"{generated:N0} XMP à créer")); }
        if (rated > 0) { actions.Add(UiText.Format($"Étoiles sur {rated:N0} fichier(s)")); }
        if (batch.HiddenPhotos.Count > 0)
        {
            actions.Add(RemovalSummary(batch.HiddenPhotos.Count));
        }
        var title = batch.Authorized ? UiText.Get("Reprendre l’export ?") : unclassified > 0 ? UiText.Get("Classement incomplet")
            : unrated > 0 ? UiText.Get("Notes manquantes") : skipped > 0 ? UiText.Get("Éléments ignorés") : UiText.Get("Prêt à exporter");
        var message = warnings.Count > 0 ? string.Join("\n", warnings) : UiText.Get("Toutes les photos sont catégorisées et notées.");
        return AskAsync(title, message, ModeLabel(batch.KeepOriginals),
            actions.Count == 0 ? UiText.Get("Finaliser la mise à jour de la photothèque.") : string.Join(" · ", actions),
            warnings.Count > 0, !batch.KeepOriginals);
    }

    private async Task<bool> AskAsync(string title, string message, string mode, string summary, bool warning, bool destructive)
    {
        if (_closing || _lifetime.IsCancellationRequested) { return false; }
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = answer;
        ConfirmationTitle.Text = title;
        ConfirmationMessage.Text = message;
        ConfirmationMode.Text = mode;
        ConfirmationMode.SetResourceReference(ForegroundProperty, destructive ? "Error" : "Ink");
        ConfirmationSummary.Text = summary;
        ConfirmationBadge.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, warning ? "Warning" : "Success");
        ConfirmationIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Frame");
        ConfirmationIcon.Data = Geometry.Parse(warning ? "M 2,0 L 2,9 M 2,14 L 2,14.4" : "M 1,8 L 6,13 L 16,2");
        ExportContent.IsEnabled = false;
        Confirmation.Visibility = Visibility.Visible;
        DismissButton.Focus();
        try
        {
            if (warning) { SystemSounds.Exclamation.Play(); }
            return await answer.Task;
        }
        finally
        {
            _answer = null;
            Confirmation.Visibility = Visibility.Collapsed;
            ExportContent.IsEnabled = true;
        }
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => _answer?.TrySetResult(false);
    private void Confirm_Click(object sender, RoutedEventArgs e) => _answer?.TrySetResult(true);
    private void Confirmation_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { _answer?.TrySetResult(false); e.Handled = true; }
    }
}
