using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private InventoryWindow? _inventoryWindow;
    private Window DialogOwner => (Window?)_inventoryWindow ?? this;
    private string _rawExtensions = string.Join(", ", InventoryOptions.DefaultRawExtensions);

    private string[] RawExtensions => _rawExtensions.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async void Inventory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new InventoryWindow { Owner = this };
        dialog.RawExtensionsBox.Text = _rawExtensions;
        dialog.RawExtensionsBox.IsEnabled = _project is null;
        if (_project is not null) { dialog.ExtensionHint.Text = UiText.Get("Extensions définies à la création du projet."); }
        dialog.ManageFolders.IsEnabled = ImportMenu.IsEnabled;
        dialog.InventoryGrid.ItemsSource = _lastDocument?.Entries;
        dialog.InventoryGrid.ContextMenuOpening += Inventory_ContextMenuOpening;
        dialog.InventoryGrid.PreviewMouseRightButtonDown += Inventory_RightClick;
        dialog.Closing += (_, args) => args.Cancel = _decisionSaving;
        _inventoryWindow = dialog;
        bool manage;
        try { manage = dialog.ShowModal() == true; }
        finally { _inventoryWindow = null; }
        if (_project is null) { _rawExtensions = dialog.RawExtensionsBox.Text; }
        if (manage) { await ManageFoldersAsync(_project is null); }
    }

    private void UpdateMenuControls()
    {
        if (CloseProjectMenu is null) { return; }
        var idle = !_inventoryBusy && !_decisionSaving && !_closingAttempt && !_closed;
        UndoMenu.IsEnabled = CanClassify && _undo.Count > 0;
        RedoMenu.IsEnabled = CanClassify && _redo.Count > 0;
        NewProjectMenu.IsEnabled = OpenProjectMenu.IsEnabled = idle;
        StatisticsMenu.IsEnabled = FullScreenMenu.IsEnabled = idle && !_decisionSaving && _project is not null;
        SaveProjectMenu.IsEnabled = idle && _project is not null;
        PreferencesMenu.IsEnabled = InventoryMenu.IsEnabled = idle;
        CloseProjectMenu.IsEnabled = idle && _project is not null;
        ResumeMutationButton.Visibility = _mutationPending ? Visibility.Visible : Visibility.Collapsed;
        ResumeMutationButton.IsEnabled = idle && _project is not null;
        ImportMenu.IsEnabled = idle && !_renamePending && !_validationPending && !_mutationPending && !_categorySyncFailed;
        if (_inventoryWindow is { } inventory) { inventory.ManageFolders.IsEnabled = ImportMenu.IsEnabled; }
    }

    private async void CloseProject_Click(object sender, RoutedEventArgs e) => await CloseProjectAsync();
    internal async Task CloseProjectAsync()
    {
        if (_inventoryBusy || _decisionSaving || _closingAttempt || _closed) { return; }
        SetBusy(true);
        try
        {
            if (!await ReleaseProjectAsync()) { return; }
            _restoringSession = true;
            try
            {
                SetSessionDocument(null);
                SetLibraryEntries([]);
                ClearPreview(); DisplayLoader.Clear();
                FolderText.Text = UiText.Get("Aucun dossier ouvert"); FolderText.ToolTip = null;
                StatusText.Text = "";
                ShowHome();
                UpdateProgress(recalculate: true);
            }
            finally { _restoringSession = false; }
        }
        finally { SetBusy(false); UpdateClassificationControls(); }
    }

    private AppTheme _theme;

    private void SetTheme(AppTheme theme)
    {
        ThemePalette.Set(theme);
        _theme = theme;
        foreach (MenuItem item in ThemeMenu.Items) { item.IsChecked = (AppTheme)item.Tag == theme; }
    }

    private void ChooseTheme(object sender, RoutedEventArgs e) => SetTheme((AppTheme)((MenuItem)sender).Tag);

    private void RestoreView_Click(object sender, RoutedEventArgs e) => RestoreDefaultView();
    internal void RestoreDefaultView()
    {
        EndComparison();
        SetPanels(true, true);
        GalleryColumn.Width = new GridLength(0.95, GridUnitType.Star);
        PreviewColumn.Width = new GridLength(1.7, GridUnitType.Star);
        SetTileSize(144);
        ResetLibraryViewOptions();
        _nativeSize = false;
        PhotoSurface.Fit();
        QueueProgressSave();
    }
    partial void ResetLibraryViewOptions();
    private void Information_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ThemedWindow
        {
            Owner = this, Title = UiText.Get("À propos d’OpenCull"), Icon = this.Icon,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, UseLayoutRounding = true
        };
        dialog.SetResourceReference(BackgroundProperty, "Panel");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        var content = new StackPanel { Margin = new Thickness(20) };
        var title = new TextBlock { Text = "OpenCull  " + typeof(MainWindow).Assembly.GetName().Version?.ToString(3) };
        title.SetResourceReference(StyleProperty, "DialogHeading");
        content.Children.Add(title);
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("Tri et comparaison de photos JPEG et RAW. Les catégories et les notes sont enregistrées dans le projet."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 20)
        });
        var close = new Button { Content = UiText.Get("Fermer"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.SetResourceReference(StyleProperty, "PrimaryButton");
        content.Children.Add(close);
        dialog.Content = content;
        dialog.ShowModal();
    }
}
