using System.IO;
using System.Windows;
using System.Windows.Media;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    internal int ThumbnailColumns => FindThumbnailPanel(PhotoGrid)?.Columns ?? 1;

    private bool _thumbnailRecoveryQueued;

    private void ScheduleThumbnailRecovery()
    {
        if (_thumbnailRecoveryQueued || _closed || WindowState == WindowState.Minimized) { return; }
        _thumbnailRecoveryQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _thumbnailRecoveryQueued = false;
            if (_closed || WindowState == WindowState.Minimized) { return; }
            // Restore the realized viewport without resetting selection or scrolling to it.
            if (PhotoGrid.IsVisible)
            {
                FindThumbnailPanel(PhotoGrid)?.InvalidateMeasure();
                PhotoGrid.UpdateLayout();
                RecoverVisibleThumbnails(PhotoGrid);
            }
            if (MembersList.IsVisible) { RecoverVisibleThumbnails(MembersList); }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static void RecoverVisibleThumbnails(DependencyObject root)
    {
        if (root is ThumbnailView thumbnail) { thumbnail.Recover(); return; }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            RecoverVisibleThumbnails(VisualTreeHelper.GetChild(root, index));
        }
    }

    private void ShowFolders(IReadOnlyList<ImportFolder> folders)
    {
        FolderText.Text = folders.Count switch
        {
            0 => UiText.Get("Aucun dossier importé"),
            1 => UiText.Format($"Dossier importé : {new DirectoryInfo(folders[0].Folder).Name}"),
            _ => UiText.Format($"{folders.Count} dossiers importés")
        };
        FolderText.ToolTip = folders.Count == 0 ? null : string.Join(Environment.NewLine, folders.Select(source => source.Folder));
    }

    private void UpdateSelectionPresentation()
    {
        if (SelectedFilename is null)
        {
            return;
        }

        var entry = SelectedEntry;
        SelectedFilename.Text = entry?.Photo is { } photo ? Path.GetFileName(photo.JpegPath) : UiText.Get("Aucune sélection");
        SelectedPairStatus.Text = entry?.Status switch
        {
            null or "Paire complète" or "RAW seul" or "JPEG seul" or "JPEG seul validé" or "RAW seul validé" => "",
            _ => entry.DisplayStatus
        };
        SelectedPairStatus.Visibility = SelectedPairStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        JpegDiskSize.Visibility = entry?.Photo is null ? Visibility.Collapsed : Visibility.Visible;
        RawDiskSize.Visibility = entry?.Photo?.RawPath is null ? Visibility.Collapsed : Visibility.Visible;
        JpegDiskSize.FormatLabel = entry?.Photo?.IsRawOnly == true ? "RAW" : "JPEG";
        JpegDiskSize.Path = entry?.Photo?.JpegPath;
        RawDiskSize.Path = entry?.Photo?.RawPath;
    }

    internal static VirtualizingThumbnailPanel? FindThumbnailPanel(DependencyObject root)
    {
        if (root is VirtualizingThumbnailPanel panel)
        {
            return panel;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindThumbnailPanel(VisualTreeHelper.GetChild(root, index)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
