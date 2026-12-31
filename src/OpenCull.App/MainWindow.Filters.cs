using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private readonly LibraryFilter _filter = new();
    private readonly ToggleButton[] _ratingButtons = new ToggleButton[6];
    private bool _filtersInitialized;

    private void LibraryCommandBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // At minimum library width reserve space for all six ratings and the sort icon.
        RatingFilters.Width = Math.Clamp(e.NewSize.Width - 128, 162, 186);
        SortLabel.Visibility = e.NewSize.Width >= 388 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InitializeFilters()
    {
        for (var index = 0; index < 6; index++)
        {
            var rating = index;
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock
            {
                Text = index.ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            var star = new System.Windows.Shapes.Path
            {
                Data = System.Windows.Media.Geometry.Parse("M6,0 L7.8,4 12,4.5 9,7.4 9.7,12 6,9.7 2.3,12 3,7.4 0,4.5 4.2,4 Z"),
                Width = 12, Height = 12, Margin = new Thickness(2, 0, 0, 0),
                Stretch = System.Windows.Media.Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                StrokeLineJoin = System.Windows.Media.PenLineJoin.Round
            };
            star.SetResourceReference(index == 0 ? System.Windows.Shapes.Shape.StrokeProperty
                : System.Windows.Shapes.Shape.FillProperty, "Stars");
            label.Children.Add(star);
            var button = new ToggleButton
            {
                Content = label,
                Style = (Style)FindResource("FilterToggle")
            };
            ToolTipService.SetInitialShowDelay(button, 200);
            button.Click += (_, _) => SetRatingFilter(rating, button.IsChecked == true);
            _ratingButtons[index] = button; RatingFilters.Children.Add(button);
        }
        _filtersInitialized = true; UpdateFilterCounts();
    }

    internal void SetRatingFilter(int rating, bool selected)
    {
        if (rating is < 0 or > 5) { throw new ArgumentOutOfRangeException(nameof(rating)); }
        if (selected) { _filter.Ratings.Add(rating); } else { _filter.Ratings.Remove(rating); }
        ApplyFilters();
    }
    internal void SetCategoryFilter(PhotoCategory category, bool selected)
    {
        if (selected) { _filter.Categories.Add(category); } else { _filter.Categories.Remove(category); }
        ApplyFilters();
    }
    private void ApplyFilters()
    {
        RebuildLibrary(); UpdateClassificationControls();
        if (SelectedEntry is null) { ClearPreview(); }
    }
    private void UpdateFilterCounts()
    {
        if (!_filtersInitialized) { return; }
        var counts = _querySubset is null ? _classificationSummary.RatingCounts(_filter.Categories)
            : _filter.RatingCounts(_querySubset.Select(entry => entry.Photo!));
        for (var index = 0; index < 6; index++)
        {
            var note = index switch { 0 => UiText.Get("Sans note"), 1 => UiText.Get("1 étoile"), _ => UiText.Format($"{index} étoiles") };
            var description = $"{note} · {counts[index]:N0} {(counts[index] > 1 ? UiText.Get("photos") : UiText.Get("photo"))}";
            var button = _ratingButtons[index];
            button.ToolTip = description;
            System.Windows.Automation.AutomationProperties.SetName(button, description);
            button.IsChecked = _filter.Ratings.Contains(index);
        }
        ResetRatingsButton.IsEnabled = _filter.Ratings.Count > 0;
        var total = _categoryPreferences.Categories.Count + 1;
        var restricted = _filter.Categories.Count != total;
        if (restricted) { CategoryFilterButton.SetResourceReference(BackgroundProperty, "AccentDim"); }
        else { CategoryFilterButton.ClearValue(BackgroundProperty); }
        CategoryFilterButton.SetResourceReference(ForegroundProperty, restricted ? "Accent" : "Ink");
        CategoryFilterButton.ToolTip = UiText.Format($"Filtrer par catégorie · {_filter.Categories.Count}/{total}");
    }
    private void Categories_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, VerticalOffset = 3 };
        static MenuItem Choice(string header) => new()
        {
            Header = header, StaysOpenOnClick = true, FontSize = 11, Padding = new Thickness(5, 4, 5, 4)
        };
        var all = Choice(UiText.Get("Sélectionner tout"));
        var none = Choice(UiText.Get("Désélectionner tout"));
        var choices = new List<MenuItem>();
        all.Click += (_, _) => { _filter.Categories.UnionWith(AvailableCategories); foreach (var item in choices) { item.IsChecked = true; } ApplyFilters(); };
        none.Click += (_, _) => { _filter.Categories.Clear(); foreach (var item in choices) { item.IsChecked = false; } ApplyFilters(); };
        menu.Items.Add(all); menu.Items.Add(none); menu.Items.Add(new Separator());
        var labels = CategoryChoices;
        foreach (var category in AvailableCategories)
        {
            var item = Choice(labels[(int)category]);
            item.IsCheckable = true;
            item.IsChecked = _filter.Categories.Contains(category);
            item.Click += (_, _) => SetCategoryFilter(category, item.IsChecked);
            menu.Items.Add(item); choices.Add(item);
        }
        CategoryFilterButton.ContextMenu = menu;
        menu.PlacementTarget = CategoryFilterButton; menu.IsOpen = true;
    }
    private void ResetRatings_Click(object sender, RoutedEventArgs e) { _filter.Ratings.Clear(); ApplyFilters(); }
    partial void ResetLibraryViewOptions()
    {
        ResetQuery();
        _filter.Reset();
        _filter.Categories.Clear();
        _filter.Categories.UnionWith(AvailableCategories);
        SwitchLibraryView(false);
        ApplyFilters();
    }
}
