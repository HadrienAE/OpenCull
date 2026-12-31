using System.Windows;
using OpenCull.Core;

namespace OpenCull.App;

public partial class FolderEditor
{
    private readonly Dictionary<(string Folder, bool Recursive), ImportMode> _resolved = new();

    internal async Task<bool> ResolveFormatsAsync()
    {
        if (!IsEnabled) { return false; }
        IsEnabled = false;
        var hint = Hint.Text;
        try
        {
            for (var index = 0; index < _folders.Count; index++)
            {
                var source = _folders[index];
                if (_original.Contains(source)) { continue; }
                var key = (source.Folder, source.Recursive);
                if (!_resolved.TryGetValue(key, out var mode))
                {
                    Hint.Text = UiText.Get("Vérification des formats…");
                    var summary = await Task.Run(() => FormatSummary.Count(InventoryService.Discover(
                        source.Folder, source.Recursive, _extensions, null, CancellationToken.None, null).Candidates));
                    if (!IsLoaded) { return false; }
                    var selection = summary.Automatic ?? ChooseMode(Window.GetWindow(this), source.Folder, summary);
                    if (selection is null) { return false; }
                    mode = selection.Value;
                    _resolved[key] = mode;
                }
                _folders[index] = source with { Mode = mode };
            }
            return true;
        }
        finally { IsEnabled = true; Hint.Text = hint; }
    }

    internal static ImportMode? ChooseMode(Window owner, string folder, FormatSummary counts)
    {
        var dialog = new ThemedWindow
        {
            Owner = owner, Title = UiText.Get("Formats à importer"), Width = 568, MinWidth = 480, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize
        };
        dialog.SetResourceReference(BackgroundProperty, "Frame");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        dialog.MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height - 40);
        var panel = new ImportFormatPanel(folder, counts);
        dialog.Content = panel;
        panel.Confirm.Click += (_, _) => dialog.DialogResult = true;
        return dialog.ShowModal() == true ? (ImportMode)panel.Choices.SelectedIndex : null;
    }

    internal static string DetectionMessage(FormatSummary counts) =>
        (counts.Jpegs + counts.Raws) switch
        {
            0 => UiText.Get("Associations à vérifier"),
            1 => UiText.Get("1 fichier sans paire"),
            var total => UiText.Format($"{total:N0} fichiers sans paire")
        };

    internal static string ModeImpact(ImportMode mode) => mode switch
    {
        ImportMode.Pairs => UiText.Get("Seules les paires complètes peuvent être exportées. Les JPEG seuls restent visibles dans la photothèque, les RAW seuls dans l’inventaire."),
        ImportMode.Jpeg => UiText.Get("Seuls les JPEG sont importés. Les RAW sont ignorés, même si un JPEG du même nom existe."),
        ImportMode.Raw => UiText.Get("Seuls les RAW sont importés. Les JPEG sont ignorés, même si un RAW du même nom existe."),
        ImportMode.Mixed => UiText.Get("Les paires restent associées. Vous pouvez aussi trier et exporter les JPEG et RAW seuls si leur catégorie le permet."),
        _ => ""
    };
}
