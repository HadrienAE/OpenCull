using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using OpenCull.Core;
using Microsoft.Win32;

namespace OpenCull.App;

public partial class MainWindow
{
    private string? _draftFolder;
    internal bool IsDraftProject => _draftFolder is not null;
    internal string? DraftProjectPath => IsDraftProject ? _project?.ProjectPath : null;
    internal Func<MessageBoxResult>? UnsavedProjectPrompt { get; set; }

    private async Task<bool> CreateDraftProjectAsync(IReadOnlyList<ImportFolder> folders, IReadOnlyList<CategoryDefinition> categories, bool keepOriginals, GroupingLevel level)
    {
        var workspace = Path.Combine(ProfileDirectory, "Drafts", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var path = Path.Combine(workspace, "Draft.ocproj");
        await CreateProjectAsync(folders, path, categories, keepOriginals, level);
        if (_project?.ProjectPath != path)
        {
            if (_project is null) { ShowHome(); }
            if (!Directory.EnumerateFileSystemEntries(workspace).Any()) { Directory.Delete(workspace); }
            return false;
        }
        _draftFolder = workspace;
        StatusText.Text = "";
        UpdateSaveStatus();
        return true;
    }

    private async Task SaveCategoryDefaultsAsync(IReadOnlyList<CategoryDefinition> categories, bool keepOriginals)
    {
        if (!DefaultsFor(_lastDocument?.Folders.Available() ?? PhotoFiles.Pair).Categories.SequenceEqual(categories) || _defaults.KeepOriginals != keepOriginals)
        {
            try { await RememberCategoriesAsync(categories, keepOriginals); }
            catch (Exception exception) { StatusText.Text = UiText.Get("Préférences non enregistrées : ") + exception.Message; }
        }
        UpdateSaveStatus();
    }

    private async void SaveProject_Click(object sender, RoutedEventArgs e) => await SaveProjectAsync();

    internal async Task<bool> SaveProjectAsync(string? path = null)
    {
        if (_project is not { } project || _decisionSaving || _closed || !await FlushSavesAsync()) { return false; }
        if (!IsDraftProject) { UpdateSaveStatus(); return true; }
        if (path is null)
        {
            var dialog = new SaveFileDialog
            {
                Title = UiText.Get("Sauvegarder le projet OpenCull"),
                Filter = UiText.Get("Projet OpenCull (*.ocproj)|*.ocproj"),
                DefaultExt = ".ocproj",
                FileName = "Session.ocproj",
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(DialogOwner) != true) { return false; }
            path = dialog.FileName;
        }

        var wasBusy = _inventoryBusy;
        SetBusy(true);
        try
        {
            // SQLite backup includes groups, classifications, and selection in one consistent snapshot.
            var saved = await project.CreateCopyAsync(path);
            _project = saved;
            RememberProject(saved.ProjectPath);
            project.Dispose();
            DeleteDraftWorkspace();
            _saveError = null;
            StatusText.Text = "";
            return true;
        }
        catch (Exception exception)
        {
            _saveError = UiText.Get("Sauvegarde impossible ; le projet provisoire est conservé : ") + exception.Message;
            _logger.LogError(exception, "Cannot publish draft project");
            return false;
        }
        finally { SetBusy(wasBusy); UpdateSaveStatus(); }
    }

    private async Task<bool> ConfirmDraftReplacementAsync()
    {
        if (!IsDraftProject) { return true; }
        var answer = UnsavedProjectPrompt?.Invoke() ?? PromptToSaveDraft();
        return answer == MessageBoxResult.No || (answer == MessageBoxResult.Yes && await SaveProjectAsync());
    }

    private MessageBoxResult PromptToSaveDraft()
    {
        var answer = MessageBoxResult.Cancel;
        var dialog = new ThemedWindow
        {
            Owner = this, Title = UiText.Get("Enregistrer le projet ?"), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Width = 424, SizeToContent = SizeToContent.Height, UseLayoutRounding = true,
            FontFamily = FontFamily
        };
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        dialog.SetResourceReference(BackgroundProperty, "Frame");
        var content = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = content;
        var message = new TextBlock
        {
            Text = UiText.Get("Sans enregistrement, vous perdrez le classement et les notes de ce projet. Vos photos resteront sur le disque."),
            TextWrapping = TextWrapping.Wrap, LineHeight = 18, Margin = new Thickness(0, 8, 0, 20)
        };
        message.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        content.Children.Add(message);

        var actions = new DockPanel();
        var discard = new Button { Content = UiText.Get("Ne pas enregistrer") };
        discard.SetResourceReference(StyleProperty, "DangerButton");
        discard.Click += (_, _) => { answer = MessageBoxResult.No; dialog.Close(); };
        actions.Children.Add(discard);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = UiText.Get("Annuler"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = UiText.Get("Enregistrer…") };
        save.SetResourceReference(StyleProperty, "PrimaryButton");
        save.Click += (_, _) => { answer = MessageBoxResult.Yes; dialog.Close(); };
        right.Children.Add(cancel);
        right.Children.Add(save);
        actions.Children.Add(right);
        content.Children.Add(actions);
        dialog.ContentRendered += (_, _) => cancel.Focus();
        dialog.ShowModal();
        return answer;
    }

    private void DeleteDraftWorkspace()
    {
        if (_draftFolder is not { } folder) { return; }
        _draftFolder = null;
        try
        {
            // Delete only the two known work files, never recurse into a source or user-selected directory.
            File.Delete(Path.Combine(folder, "Draft.ocproj"));
            File.Delete(Path.Combine(folder, "Draft.ocproj.lock"));
            Directory.Delete(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Draft workspace retained at {Path}", folder);
        }
    }

    private void UpdateProjectTitle()
    {
        var dirty = IsDraftProject || _pendingSaves > 0 || _progressDirty || _failedBatch is not null;
        var name = IsDraftProject ? UiText.Get("Projet provisoire") : _project is null ? UiText.Get("Photos") : Path.GetFileNameWithoutExtension(_project.ProjectPath);
        var caption = $"{name}{(dirty ? " *" : "")}";
        ProjectCaption.Text = _project is null ? "OpenCull" : caption;
        Title = $"{caption} — OpenCull";
    }
}
