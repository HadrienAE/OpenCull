using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

internal partial class ImportFormatPanel : UserControl
{
    internal ImportFormatPanel(string folder, FormatSummary counts)
    {
        InitializeComponent();
        Heading.Text = FolderEditor.DetectionMessage(counts);
        Folder.Text = folder;
        Folder.ToolTip = folder;
        Pairs.Text = counts.Pairs.ToString("N0");
        Jpegs.Text = counts.Jpegs.ToString("N0");
        Raws.Text = counts.Raws.ToString("N0");
        PairLabel.Text = counts.Pairs > 1 ? UiText.Get("Paires JPEG + RAW") : UiText.Get("Paire JPEG + RAW");
        JpegLabel.Text = counts.Jpegs > 1 ? UiText.Get("JPEG seuls") : UiText.Get("JPEG seul");
        RawLabel.Text = counts.Raws > 1 ? UiText.Get("RAW seuls") : UiText.Get("RAW seul");
        if (counts.Ambiguous > 0)
        {
            Ambiguous.Visibility = Visibility.Visible;
            Ambiguous.Text = counts.Ambiguous == 1
                ? UiText.Get("Un nom correspond à plusieurs fichiers. Vérifiez l’association dans l’inventaire.")
                : UiText.Format($"{counts.Ambiguous:N0} noms correspondent à plusieurs fichiers. Vérifiez les associations dans l’inventaire.");
        }
        Choices.ItemsSource = new[]
        {
            UiText.Get("JPEG + RAW · Signaler les paires incomplètes"),
            UiText.Get("JPEG uniquement"), UiText.Get("RAW uniquement"), UiText.Get("Tous les formats · Accepter les fichiers seuls")
        };
        Choices.SelectionChanged += (_, _) => Impact.Text = FolderEditor.ModeImpact((ImportMode)Choices.SelectedIndex);
        Choices.SelectedIndex = 0;
    }
}
