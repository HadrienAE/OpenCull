using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

public sealed record StackDecision(int? Category, int? Rating, int Count, int Hidden);

/// <summary>Displays a single decision or an aggregate of the entire group.</summary>
public sealed class PhotoDecisionEditor : Grid
{
    public static readonly DependencyProperty PhotoProperty = DependencyProperty.Register(nameof(Photo), typeof(LogicalPhoto), typeof(PhotoDecisionEditor), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty ChoicesProperty = DependencyProperty.Register(nameof(Choices), typeof(IReadOnlyList<string>), typeof(PhotoDecisionEditor), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty SummariesProperty = DependencyProperty.Register(nameof(Summaries), typeof(IReadOnlyDictionary<string, StackDecision>), typeof(PhotoDecisionEditor), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty ScopeProperty = DependencyProperty.Register(nameof(Scope), typeof(string), typeof(PhotoDecisionEditor), new PropertyMetadata(null, Changed));
    public static readonly RoutedEvent CategoryRequestedEvent = EventManager.RegisterRoutedEvent(nameof(CategoryRequested), RoutingStrategy.Bubble, typeof(EventHandler<CategoryRequestedEventArgs>), typeof(PhotoDecisionEditor));
    private readonly ComboBox _category = new() { MinHeight = 22, FontSize = 11, Padding = new Thickness(4, 1, 3, 1), Margin = new Thickness(0, 0, 3, 0) };
    private readonly StarRating _rating = new() { ShowClear = false };
    private readonly TextBlock _mixed = new() { Text = UiText.Get("Divers"), FontSize = 11, Margin = new Thickness(6, 0, 18, 0),
        IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private bool _refreshing;

    public PhotoDecisionEditor()
    {
        ColumnDefinitions.Add(new ColumnDefinition()); ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _category.SetResourceReference(StyleProperty, "CategorySelector");
        Children.Add(_category); Children.Add(_rating); Children.Add(_mixed); SetColumn(_rating, 1);
        _rating.HorizontalAlignment = HorizontalAlignment.Center;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SizeChanged += (_, _) =>
        {
            var narrow = ActualWidth < 175;
            SetColumnSpan(_category, narrow ? 2 : 1);
            SetColumnSpan(_mixed, narrow ? 2 : 1);
            SetColumn(_rating, narrow ? 0 : 1);
            SetColumnSpan(_rating, narrow ? 2 : 1);
            SetRow(_rating, narrow ? 1 : 0);
        };
        _category.SelectionChanged += (_, e) =>
        {
            e.Handled = true;
            if (!_refreshing && _category.IsEnabled && (_category.IsDropDownOpen || _category.IsKeyboardFocusWithin)
                && _category.SelectedIndex >= 0 && _category.SelectedIndex < (Choices?.Count ?? 0))
            { RaiseEvent(new CategoryRequestedEventArgs((PhotoCategory)_category.SelectedIndex)); }
        };
        Loaded += (_, _) => Refresh();
    }

    public LogicalPhoto? Photo { get => (LogicalPhoto?)GetValue(PhotoProperty); set => SetValue(PhotoProperty, value); }
    public IReadOnlyList<string>? Choices { get => (IReadOnlyList<string>?)GetValue(ChoicesProperty); set => SetValue(ChoicesProperty, value); }
    public IReadOnlyDictionary<string, StackDecision>? Summaries { get => (IReadOnlyDictionary<string, StackDecision>?)GetValue(SummariesProperty); set => SetValue(SummariesProperty, value); }
    public string? Scope { get => (string?)GetValue(ScopeProperty); set => SetValue(ScopeProperty, value); }
    public event EventHandler<CategoryRequestedEventArgs> CategoryRequested { add => AddHandler(CategoryRequestedEvent, value); remove => RemoveHandler(CategoryRequestedEvent, value); }
    private static void Changed(DependencyObject owner, DependencyPropertyChangedEventArgs e) => ((PhotoDecisionEditor)owner).Refresh();

    private void Refresh()
    {
        if (Photo is not { } photo || Choices is not { } choices) { return; }
        var summary = Scope == "PhotoGrid" ? Summaries?.GetValueOrDefault(photo.JpegPath) : null;
        var category = summary is null ? (int?)photo.Category : summary.Category;
        var rating = summary is null ? (int?)photo.Rating : summary.Rating;
        _refreshing = true;
        try
        {
            _category.ItemsSource = choices;
            _category.SelectedIndex = category ?? -1;
            _mixed.Visibility = category is null ? Visibility.Visible : Visibility.Collapsed;
            var scope = summary is { Count: > 1 } ? UiText.Format($"Appliquer aux {summary.Count} photos du groupe") : null;
            if (summary is { Hidden: > 0 }) { scope += UiText.Format($" · {summary.Hidden} hors filtre"); }
            _category.ToolTip = scope ?? _category.SelectedItem;
            System.Windows.Automation.AutomationProperties.SetName(_category, category is null ? UiText.Get("Catégories diverses") : UiText.Get("Catégorie"));
            _rating.Rating = rating ?? 0;
            _rating.SetContext(rating is null, scope);
        }
        finally { _refreshing = false; }
    }
}

public sealed class CategoryRequestedEventArgs(PhotoCategory category) : RoutedEventArgs(PhotoDecisionEditor.CategoryRequestedEvent)
{
    public PhotoCategory Category { get; } = category;
}
