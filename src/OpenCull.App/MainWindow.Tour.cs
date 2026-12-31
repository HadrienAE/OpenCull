using OpenCull.Core;
using System.IO;
using Microsoft.Extensions.Logging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenCull.App;

public partial class MainWindow
{
    private sealed record TourStep(FrameworkElement Target, string Title, string Text);

    private TourStep[] BuildTour() =>
    [
        new(GalleryPanel, UiText.Get("Photothèque"), UiText.Get("Retrouvez ici les photos de votre projet. Attribuez à chacune une catégorie personnalisée et une note de 1 à 5 étoiles.")),
        new(PreviewArea, UiText.Get("Aperçu"), UiText.Get("Examinez une photo ou comparez deux images. Cliquez sur un détail pour zoomer, puis cliquez à nouveau pour revenir à la vue d’ensemble.")),
        new(NavigationPanel, UiText.Get("Navigation"), UiText.Get("Quand vous zoomez, le cadre rouge indique la zone visible. Faites-le glisser pour explorer le reste de la photo.")),
        new(HistogramPanel, UiText.Get("Histogramme"), UiText.Get("Les courbes montrent la répartition des tons, des ombres à gauche aux hautes lumières à droite. Retrouvez dessous les réglages de prise de vue (ISO, focale, ouverture et temps de pose).")),
        new(MetadataPanel, UiText.Get("Métadonnées"), UiText.Get("Consultez la date de prise de vue, les dimensions de l’image, le boîtier et l’objectif utilisés.")),
        new(DiskSizePanel, UiText.Get("Taille sur le disque"), UiText.Get("Vérifiez l’espace occupé par la photo sur votre disque.")),
        new(AdvanceControls, UiText.Get("Avance auto."), UiText.Get("Passez automatiquement à la photo suivante après avoir attribué une catégorie, une note ou les deux.")),
        new(LibraryCommandBar, UiText.Get("Filtres"), UiText.Get("Filtrez par catégorie et par note. L’entonnoir ouvre les filtres avancés.")),
        new(GalleryPanel, UiText.Get("Comparaison"), UiText.Get("Sélectionnez deux photos, faites un clic droit et choisissez « Comparer ». Alternez entre les deux images ou affichez-les côte à côte pour repérer les différences.")),
        new(ValidationButton, UiText.Get("Exporter"), UiText.Get("Une fois vos photos catégorisées, ouvrez l’export pour vérifier les actions prévues et leurs destinations. Rien n’est appliqué avant votre confirmation.")),
        new(OptionsMenu, UiText.Get("Raccourcis"), UiText.Get("Appuyez sur F1 pour afficher les raccourcis clavier. Pour accélérer votre tri, personnalisez-les dans Options › Préférences › Raccourcis.")),
        new(MainMenu, UiText.Get("Réglages"), UiText.Get("Choisissez votre thème dans Fenêtre › Thème et ajustez vos préférences dans Options. Vous pouvez aussi revenir ici avec Options › Rejouer le tutoriel."))
    ];

    private TourStep[] _tourSteps = [];
    private int _tourStep;
    private (bool Gallery, bool Details, double Scroll, IInputElement? Focus) _beforeTour;
    private readonly Dictionary<Expander, bool> _expansion = new();

    private void ReplayTour_Click(object sender, RoutedEventArgs e) => StartTour();

    private void StartTour(bool firstProject = false)
    {
        if (!Workspace.IsVisible || Tour.IsVisible || _inventoryBusy || _closingAttempt || _closed || _fullScreen || Wizard.IsVisible) { return; }
        if (firstProject)
        {
            var marker = Path.Combine(ProfileDirectory, "tour.seen");
            if (File.Exists(marker)) { return; }
            try
            {
                Directory.CreateDirectory(ProfileDirectory);
                using var claim = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(marker)) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Unable to persist the first project tour flag");
            }
        }
        _beforeTour = (GalleryPanel.IsVisible, DetailsArea.IsVisible, DetailsScroll.VerticalOffset, Keyboard.FocusedElement);
        _tourSteps = BuildTour();
        foreach (var panel in _tourSteps.Select(s => s.Target).OfType<Expander>())
        {
            _expansion[panel] = panel.IsExpanded;
        }
        Shell.IsHitTestVisible = false;
        SetPanels(true, true);
        Tour.Visibility = Visibility.Visible;
        ShowTourStep(0);
        Tour.SizeChanged += ResizeTour;
    }

    private void ShowTourStep(int index)
    {
        _tourStep = index;
        var step = _tourSteps[index];
        var last = index == _tourSteps.Length - 1;
        TourProgress.Text = UiText.Format($"Étape {index + 1} sur {_tourSteps.Length}");
        TourTitle.Text = step.Title;
        TourBody.Text = step.Text;
        TourBack.IsEnabled = index > 0;
        TourNext.Content = last ? UiText.Get("Terminer") : UiText.Get("Suivant");
        TourNext.ToolTip = last ? UiText.Get("→ - Terminer le tutoriel") : UiText.Get("→ - Étape suivante");
        if (step.Target is Expander expander) { expander.IsExpanded = true; }
        TourCard.Width = step.Target == PreviewArea ? 292 : 336;
        TourNext.Focus();
        PositionTour();
    }

    private void MoveTour(object sender, RoutedEventArgs e)
    {
        var next = _tourStep + (sender == TourBack ? -1 : 1);
        if (next == _tourSteps.Length) { FinishTour(sender, e); }
        else if (next >= 0) { ShowTourStep(next); }
    }

    private void FinishTour(object sender, RoutedEventArgs e)
    {
        Tour.SizeChanged -= ResizeTour;
        Tour.Visibility = Visibility.Collapsed;
        Shell.IsHitTestVisible = true;
        foreach (var (panel, expanded) in _expansion) { panel.IsExpanded = expanded; }
        _expansion.Clear();
        DetailsScroll.ScrollToVerticalOffset(_beforeTour.Scroll);
        SetPanels(_beforeTour.Gallery, _beforeTour.Details);
        if (_beforeTour.Focus is UIElement { IsVisible: true } previous) { previous.Focus(); }
        _beforeTour = default;
    }

    private void HandleTourKey(KeyEventArgs e)
    {
        if (e.Key is Key.Tab or Key.Space or Key.Enter && Tour.IsKeyboardFocusWithin && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) { return; }
        e.Handled = true;
        if (e.IsRepeat) { return; }
        if (e.Key == Key.Escape) { FinishTour(this, e); }
        if (e.Key == Key.Right) { MoveTour(TourNext, e); }
        if (e.Key == Key.Left) { MoveTour(TourBack, e); }
    }

    private void ResizeTour(object sender, SizeChangedEventArgs e) => PositionTour();

    private void PositionTour()
    {
        var target = _tourSteps[_tourStep].Target;
        UpdateLayout();
        if (target is Expander)
        {
            target.BringIntoView();
            UpdateLayout();
        }
        var bounds = new Rect(Tour.RenderSize);
        if (bounds.Width < TourCard.ActualWidth + 28 || bounds.Height < TourCard.ActualHeight + 28) { return; }
        var area = target.TransformToVisual(Tour).TransformBounds(new Rect(target.RenderSize));
        area.Inflate(3, 3);
        area.Intersect(bounds);
        if (area.IsEmpty) { return; }
        if (target == PreviewArea) { area.Intersect(Workspace.TransformToVisual(Tour).TransformBounds(new Rect(Workspace.RenderSize))); }
        var outline = new RectangleGeometry(area, 6, 6);
        TourOutline.Data = outline;
        TourShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds), outline);

        const double gap = 18, margin = 14;
        var width = TourCard.ActualWidth;
        var height = TourCard.ActualHeight;
        var cx = area.Left + area.Width / 2;
        var cy = area.Top + area.Height / 2;
        double x, y;
        Point tip, a, b;
        var topMenu = target == OptionsMenu || target == MainMenu;
        if (!topMenu && Math.Max(area.Left, bounds.Width - area.Right) >= width + gap + margin)
        {
            var right = cx < bounds.Width / 2;
            x = right ? area.Right + gap : area.Left - gap - width;
            y = Math.Clamp(cy - height / 2, margin, bounds.Height - height - margin);
            var edge = right ? x : x + width;
            var middle = Math.Clamp(cy, y + 20, y + height - 20);
            tip = new(edge + (right ? -13 : 13), middle);
            a = new(edge, middle - 9);
            b = new(edge, middle + 9);
        }
        else
        {
            // A wide preview can span the whole workspace. Point into its centre.
            x = Math.Clamp(cx - width / 2, margin, bounds.Width - width - margin);
            var below = topMenu || cy < bounds.Height / 2;
            y = below ? Math.Min(area.Bottom + gap, bounds.Height - height - margin)
                      : Math.Max(area.Top - gap - height, margin);
            var edge = below ? y : y + height;
            var middle = Math.Clamp(cx, x + 20, x + width - 20);
            tip = new(middle, edge + (below ? -13 : 13));
            a = new(middle - 9, edge);
            b = new(middle + 9, edge);
        }
        Canvas.SetLeft(TourCard, x);
        Canvas.SetTop(TourCard, y);
        TourPointer.Points = new PointCollection { a, tip, b };
    }
}
