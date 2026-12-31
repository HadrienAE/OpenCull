using System.Windows;
using OpenCull.Core;

namespace OpenCull.App;

public partial class ReplacementWindow : ThemedWindow
{
    private sealed record Choice(ReplacedPhoto Replacement, string Summary)
    {
        public string Path => Replacement.Current.JpegPath;
        public bool Keep { get; set; }
    }

    private readonly Choice[] _choices;

    internal ReplacementWindow(IReadOnlyList<ReplacedPhoto> replacements, IReadOnlyList<CategoryDefinition> categories)
    {
        InitializeComponent();
        Heading.Text = replacements.Count == 1 ? UiText.Get("Une photo a changé") : UiText.Format($"{replacements.Count:N0} photos ont changé");
        _choices = replacements.Select(item =>
        {
            var old = item.Previous;
            var category = categories.FirstOrDefault(c => c.Id == old.CategoryId)?.Name ?? UiText.Get("Non catégorisée");
            var rating = old.Rating == 0 ? UiText.Get("Sans note") : new string('★', old.Rating);
            return new Choice(item, $"{System.IO.Path.GetFileName(old.Path)}  ·  {category}  ·  {rating}");
        }).ToArray();
        Photos.ItemsSource = _choices;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetAll(true);
    private void Clear_Click(object sender, RoutedEventArgs e) => SetAll(false);

    private void SetAll(bool keep)
    {
        foreach (var choice in _choices) { choice.Keep = keep; }
        Photos.Items.Refresh();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        foreach (var choice in _choices.Where(choice => choice.Keep)) { choice.Replacement.RestoreDecision(); }
        DialogResult = true;
    }
}
