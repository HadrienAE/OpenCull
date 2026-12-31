using OpenCull.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenCull.App;

/// <summary>Five accessible buttons; requests never change the committed rating themselves.</summary>
public sealed class StarRating : StackPanel
{
    public static readonly DependencyProperty RatingProperty = DependencyProperty.Register(nameof(Rating),
        typeof(int), typeof(StarRating), new FrameworkPropertyMetadata(0, (_, _) => { }, CoerceRating));
    public static readonly DependencyProperty ShowClearProperty = DependencyProperty.Register(nameof(ShowClear),
        typeof(bool), typeof(StarRating), new PropertyMetadata(true));
    public static readonly RoutedEvent RatingRequestedEvent = EventManager.RegisterRoutedEvent(nameof(RatingRequested),
        RoutingStrategy.Bubble, typeof(EventHandler<RatingRequestedEventArgs>), typeof(StarRating));
    private readonly Button[] _stars;
    private readonly Button _clear;
    private string? _scope;
    internal bool IsMixed { get; private set; }

    internal void SetContext(bool mixed, string? scope)
    {
        if (mixed == IsMixed && scope == _scope) { return; }
        IsMixed = mixed;
        _scope = scope;
        for (var index = 0; index < _stars.Length; index++)
        {
            var hint = RatingHint(index + 1);
            if (mixed) { hint = UiText.Get("Notes diverses · ") + hint; }
            if (scope is not null) { hint += "\n" + scope; }
            AutomationProperties.SetName(_stars[index], hint);
        }
        Refresh();
    }
    private int? _hoverRating;

    public StarRating()
    {
        Orientation = Orientation.Horizontal;
        _stars = Enumerable.Range(1, 5).Select(value => CreateButton("☆", UiText.Format($"Attribuer {value} étoile(s)"), () => ChooseRating(value))).ToArray();
        for (var index = 0; index < _stars.Length; index++)
        {
            var value = index + 1;
            _stars[index].MouseEnter += (_, _) => PreviewRating(value);
            Children.Add(_stars[index]);
        }
        _clear = CreateButton("×", UiText.Get("Supprimer la note"), () => ChooseRating(0));
        RefreshHints();
        ToolTipOpening += (_, _) => RefreshHints();
        _clear.Opacity = 0.6;
        Children.Add(_clear);
        _clear.MouseEnter += (_, _) => PreviewRating(0);
        MouseLeave += (_, _) => { _hoverRating = null; Refresh(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) { _hoverRating = null; Refresh(); } };
        Refresh();
    }

    private static string RatingHint(int value) => value == 1
        ? UiText.Get("Attribuer 1 étoile") : UiText.Format($"Attribuer {value} étoiles");

    private void RefreshHints()
    {
        var keys = KeyboardShortcuts.Current;
        for (var index = 0; index < _stars.Length; index++)
        {
            var value = index + 1;
            _stars[index].ToolTip = keys.Describe($"rating{value}", RatingHint(value));
        }
        _clear.ToolTip = keys.Describe("rating0", UiText.Get("Retirer la note"));
    }

    public int Rating { get => (int)GetValue(RatingProperty); set => SetValue(RatingProperty, value); }
    public bool ShowClear { get => (bool)GetValue(ShowClearProperty); set => SetValue(ShowClearProperty, value); }
    public event EventHandler<RatingRequestedEventArgs> RatingRequested
    {
        add => AddHandler(RatingRequestedEvent, value);
        remove => RemoveHandler(RatingRequestedEvent, value);
    }

    public void ChooseRating(int value)
    {
        if (value is < 0 or > 5) { throw new ArgumentOutOfRangeException(nameof(value)); }
        if (IsEnabled) { RaiseEvent(new RatingRequestedEventArgs(value == Rating ? 0 : value)); }
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if ((e.Property == RatingProperty || e.Property == ShowClearProperty) && _stars is not null) { Refresh(); }
    }

    private static object CoerceRating(DependencyObject owner, object value) => Math.Clamp((int)value, 0, 5);
    private static Button CreateButton(string content, string name, Action action)
    {
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(1, 0, 1, 0),
            MinHeight = 22,
            MinWidth = 15,
            FontSize = 15,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ToolTip = name
        };
        button.SetResourceReference(Control.ForegroundProperty, "Stars");
        AutomationProperties.SetName(button, name);
        button.Click += (_, e) => { action(); e.Handled = true; };
        return button;
    }

    private void Refresh()
    {
        var displayed = _hoverRating ?? Rating;
        var mixed = IsMixed && _hoverRating is null;
        for (var index = 0; index < 5; index++)
        {
            _stars[index].Content = mixed || index < displayed ? "★" : "☆";
            _stars[index].SetResourceReference(Control.ForegroundProperty, mixed ? "Muted" : "Stars");
            _stars[index].Opacity = mixed ? 0.7 : 1;
        }
        _clear.Visibility = ShowClear ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PreviewRating(int value)
    {
        // Hover is presentation only: neither the model nor the save queue receives a request.
        if (!IsEnabled) { return; }
        _hoverRating = value;
        Refresh();
    }
}

public sealed class RatingRequestedEventArgs(int rating) : RoutedEventArgs(StarRating.RatingRequestedEvent)
{
    public int Rating { get; } = rating;
}
