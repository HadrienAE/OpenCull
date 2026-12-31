using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private int _step;
    private bool _creatingProject;

    private void StartWizard(FolderEditor folders)
    {
        FoldersPage.Content = folders;
        EditorHost.Content = null;
        GroupingPage.Level = GroupingLevel.High;
        Temporary.IsChecked = false;
        Location.IsEnabled = true;
        ProjectFile.Clear();
        Shell.IsEnabled = false;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false
        });
        Wizard.Visibility = Visibility.Visible;
        ShowStep(0);
        AnimatePage(WizardCard, 30);
        Advance.Focus();
    }

    private void ExitWizard(object sender, RoutedEventArgs e)
    {
        Wizard.Visibility = Visibility.Collapsed;
        WindowChrome.SetWindowChrome(this, _titleChrome);
        Shell.IsEnabled = true;
        FoldersPage.Content = EditorHost.Content = null;
        if (_project is null) { ShowHome(); }
    }

    private static void AnimatePage(UIElement page, double offset)
    {
        if (!SystemParameters.ClientAreaAnimation) { return; }
        var shift = new TranslateTransform();
        page.RenderTransform = shift;
        var duration = TimeSpan.FromMilliseconds(230);
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset, 0, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        });
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });
    }

    private void ShowStep(int index)
    {
        var direction = index < _step ? -1 : 1;
        _step = index;
        WizardError.Text = "";
        Previous.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
        Advance.Content = index == 3 ? UiText.Get("Créer") : UiText.Get("Suivant  →");
        WizardFooter.Visibility = _creatingProject ? Visibility.Collapsed : Visibility.Visible;
        Steps.Children.Clear();
        string[] labels = [UiText.Get("Dossiers de photos"), UiText.Get("Catégories"), UiText.Get("Groupement"), UiText.Get("Sauvegarde"), UiText.Get("Projet créé")];
        WizardTitle.Text = _creatingProject ? (index == 4 ? UiText.Get("Projet créé") : UiText.Get("Création du projet…")) : index switch
        {
            0 => UiText.Get("Dossiers d’importation des photos"),
            1 => UiText.Get("Catégories"),
            2 => UiText.Get("Groupement automatique des photos"),
            _ => UiText.Get("Emplacement du projet")
        };
        Border[] lines = [LineOne, LineTwo, LineThree, LineFour];
        for (var i = 0; i < labels.Length; i++)
        {
            if (i < lines.Length) { lines[i].SetResourceReference(Border.BackgroundProperty, i < index ? "Accent" : "Grip"); }
            var completed = i < index || index == 4;
            var number = new TextBlock
            {
                Text = completed || i == 4 ? "✓" : (i + 1).ToString(),
                FontSize = 15, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            };
            number.SetResourceReference(TextBlock.ForegroundProperty, i <= index ? "Frame" : "Muted");
            var circle = new Border
            {
                Width = 34, Height = 34, Child = number, CornerRadius = new CornerRadius(17),
                BorderThickness = new Thickness(1)
            };
            circle.SetResourceReference(Border.BackgroundProperty, i <= index ? "Accent" : "Frame");
            circle.SetResourceReference(Border.BorderBrushProperty, i <= index ? "Accent" : "Grip");
            var caption = new TextBlock
            {
                Text = labels[i], HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 0),
                FontWeight = i == index ? FontWeights.SemiBold : FontWeights.Normal
            };
            caption.SetResourceReference(TextBlock.ForegroundProperty, i == index ? "Ink" : "Muted");
            Steps.Children.Add(new StackPanel { Children = { circle, caption } });
        }
        UIElement current = _creatingProject ? FinishPage : index switch
        {
            0 => FoldersPage,
            1 => CategoriesPage,
            2 => GroupingPage,
            _ => SavePage
        };
        foreach (UIElement page in Pages.Children) { page.Visibility = page == current ? Visibility.Visible : Visibility.Collapsed; }
        if (_creatingProject)
        {
            FinishMark.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;
        }
        AnimatePage(current, direction * 24);
    }

    private void BackStep(object sender, RoutedEventArgs e) => ShowStep(_step - 1);

    private void ResetWizardCategories(object sender, RoutedEventArgs e)
    {
        ((CategoryEditor)EditorHost.Content).ResetCategories();
        WizardError.Text = "";
    }

    private void ChangeTemporary(object sender, RoutedEventArgs e)
    {
        Location.IsEnabled = Temporary.IsChecked != true;
        WizardError.Text = "";
    }

    private void BrowseProject(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = UiText.Get("Emplacement du nouveau projet"), Filter = UiText.Get("Projet OpenCull (*.ocproj)|*.ocproj"),
            DefaultExt = ".ocproj", AddExtension = true, OverwritePrompt = false,
            FileName = ProjectFile.Text.Length == 0 ? "Session.ocproj" : ProjectFile.Text
        };
        if (dialog.ShowDialog(this) != true) { return; }
        ProjectFile.Text = dialog.FileName;
        WizardError.Text = File.Exists(dialog.FileName) ? UiText.Get("Ce nom existe déjà. Choisissez un autre fichier.") : "";
    }

    private async void NextStep(object sender, RoutedEventArgs e)
    {
        if (_creatingProject || _closingAttempt) { return; }
        var folders = (FolderEditor)FoldersPage.Content;
        try
        {
            if (_step == 0)
            {
                if (!folders.CanContinue) { WizardError.Text = UiText.Get("Sélectionnez au moins un dossier valide."); return; }
                if (!await folders.ResolveFormatsAsync() || FoldersPage.Content != folders) { return; }
                var formats = folders.Folders.Available();
                if (EditorHost.Content is not CategoryEditor previous || previous.Formats != formats)
                {
                    EditorHost.Content = new CategoryEditor(DefaultsFor(formats).Categories, true, _defaults.KeepOriginals, formats);
                }
                ShowStep(1);
                return;
            }
            var editor = (CategoryEditor)EditorHost.Content;
            if (!editor.ValidateDestinations(message => WizardError.Text = message)) { return; }
            var categories = editor.Definitions;
            var keepOriginals = editor.KeepOriginals;
            CategoryDefinitions.Validate(categories);
            if (_step < 3) { ShowStep(_step + 1); return; }
            var temporary = Temporary.IsChecked == true;
            var path = ProjectFile.Text;
            if (!temporary && (path.Length == 0 || File.Exists(path)))
            {
                WizardError.Text = path.Length == 0 ? UiText.Get("Choisissez un emplacement ou cochez « Projet provisoire ».")
                    : UiText.Get("Ce fichier existe déjà. Choisissez un autre nom.");
                return;
            }

            _creatingProject = true;
            ShowStep(3);
            bool created;
            if (temporary) { created = await CreateDraftProjectAsync(folders.Folders, categories, keepOriginals, GroupingPage.Level); }
            else
            {
                created = await CreateProjectAsync(folders.Folders, path, categories, keepOriginals, GroupingPage.Level);
                if (created) { RememberProject(path); }
            }
            if (_closed) { return; }
            if (!created)
            {
                _creatingProject = false;
                ShowStep(3);
                WizardError.Text = _saveError ?? (_project is null ? StatusText.Text : UiText.Get("Création annulée."));
                return;
            }
            await SaveCategoryDefaultsAsync(categories, keepOriginals);
            ShowStep(4);
            await Task.Delay(750);
            if (!_closed)
            {
                ExitWizard(sender, e);
                StartTour(firstProject: true);
            }
        }
        catch (Exception exception)
        {
            _creatingProject = false;
            ShowStep(_step);
            WizardError.Text = exception.Message;
        }
        finally { _creatingProject = false; }
    }
}
