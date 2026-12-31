using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCull.Core;

namespace OpenCull.App;

public sealed class GroupingSelector : ScrollViewer
{
    private static readonly (string Name, string Description)[] Choices =
    [
        (UiText.Get("Proximité moyenne"), UiText.Get("Même scène avec des variations de pose ou de cadrage, y compris entre portrait et paysage.")),
        (UiText.Get("Grande proximité"), UiText.Get("Cadrage stable et poses similaires. Un regard ou un geste peut changer.")),
        (UiText.Get("Très grande proximité"), UiText.Get("Images presque identiques, même à plusieurs heures d’écart. Idéal pour les rafales ou les vues sur trépied."))
    ];

    private readonly RadioButton[] _options = new RadioButton[Choices.Length];
    private readonly Border[] _cards = new Border[Choices.Length];
    internal GroupingLevel Level
    {
        get => (GroupingLevel)Array.FindIndex(_options, option => option.IsChecked == true);
        set => _options[(int)value].IsChecked = true;
    }

    private static string Hint => UiText.Get("OpenCull compare les photos dans l’ordre de prise de vue, sans limite de temps. Plus la proximité choisie est élevée, plus les photos doivent se ressembler.");

    public GroupingSelector()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var layout = new StackPanel { Margin = new Thickness(14, 8, 14, 12), MaxWidth = 940, VerticalAlignment = VerticalAlignment.Center };
        Content = layout;
        var hint = new TextBlock
        {
            Text = Hint,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.Normal, Margin = new Thickness(5, 0, 5, 12)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        layout.Children.Add(hint);
        var divider = new Border { Height = 1, Margin = new Thickness(5, 0, 5, 8), IsHitTestVisible = false };
        divider.SetResourceReference(BackgroundProperty, "Line");
        layout.Children.Add(divider);
        var group = Guid.NewGuid().ToString();
        var cards = new UniformGrid { Rows = 1, Columns = 3 };
        layout.Children.Add(cards);
        var sheet = new BitmapImage(new Uri("pack://application:,,,/OpenCull;component/Assets/GroupingExamples.png"));
        for (var index = 0; index < Choices.Length; index++)
        {
            var choice = Choices[index];
            var body = new StackPanel();
            var option = new RadioButton { GroupName = group, Content = choice.Name, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 14,
                Margin = new Thickness(0, 0, 0, 10) };
            option.SetResourceReference(ForegroundProperty, "Ink");
            AutomationProperties.SetHelpText(option, choice.Description);
            option.Checked += (_, _) => Highlight();
            _options[index] = option;
            body.Children.Add(option);
            var pair = new UniformGrid { Columns = 2, Rows = 1, Height = 108 };
            for (var row = 0; row < 2; row++)
            {
                var brush = new ImageBrush(sheet)
                {
                    Viewbox = new Rect(index / 3d, row / 2d, 1d / 3, 0.5),
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.UniformToFill
                };
                pair.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(4), Margin = new Thickness(2, 0, 2, 0) });
            }
            body.Children.Add(pair);
            var description = new TextBlock { Text = choice.Description, TextWrapping = TextWrapping.Wrap, LineHeight = 17,
                Margin = new Thickness(2, 9, 2, 0) };
            description.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            body.Children.Add(description);
            var card = new Border { Child = body, Margin = new Thickness(5), Padding = new Thickness(10),
                CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand };
            card.MouseLeftButtonUp += (_, _) => { option.IsChecked = true; option.Focus(); };
            _cards[index] = card;
            cards.Children.Add(card);
        }
        Level = GroupingLevel.High;
    }

    internal void ShowProjectNotice(bool available)
    {
        var row = new DockPanel();
        var info = new TextBlock { Text = "\uE946", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
            FontSize = 16, Margin = new Thickness(0, 2, 10, 0) };
        info.SetResourceReference(ForegroundProperty, "Accent");
        row.Children.Add(info);
        row.Children.Add(new TextBlock
        {
            Text = available
                ? UiText.Get("Si vous changez de niveau, OpenCull relancera l’analyse à l’enregistrement. Les groupes et les séparations créés à la main seront conservés.")
                : UiText.Get("Pour modifier le groupement, ouvrez un projet et attendez la fin des opérations en cours."),
            FontWeight = FontWeights.Normal, TextWrapping = TextWrapping.Wrap, LineHeight = 19
        });
        var notice = new Border { Child = row, Margin = new Thickness(5, 10, 5, 0), Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1) };
        notice.SetResourceReference(Border.BackgroundProperty, "Panel");
        notice.SetResourceReference(Border.BorderBrushProperty, "Line");
        ((StackPanel)Content).Children.Add(notice);
    }

    private void Highlight()
    {
        for (var i = 0; i < _cards.Length; i++)
        {
            var selected = _options[i].IsChecked == true;
            _cards[i].SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "Line");
            _cards[i].SetResourceReference(BackgroundProperty, selected ? "AccentDim" : "Frame");
        }
    }
}
