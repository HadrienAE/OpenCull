using OpenCull.Core;
using System.Windows;
using System.Windows.Controls;

namespace OpenCull.App;

/// <summary>Recycled thumbnail overlay whose bindings track the current A/B assignments.</summary>
public sealed class ComparisonMarker : Border
{
    public static readonly DependencyProperty PhotoPathProperty = DependencyProperty.Register(nameof(PhotoPath), typeof(string), typeof(ComparisonMarker), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty APathProperty = DependencyProperty.Register(nameof(APath), typeof(string), typeof(ComparisonMarker), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty BPathProperty = DependencyProperty.Register(nameof(BPath), typeof(string), typeof(ComparisonMarker), new PropertyMetadata(null, Changed));
    public string? PhotoPath { get => (string?)GetValue(PhotoPathProperty); set => SetValue(PhotoPathProperty, value); }
    public string? APath { get => (string?)GetValue(APathProperty); set => SetValue(APathProperty, value); }
    public string? BPath { get => (string?)GetValue(BPathProperty); set => SetValue(BPathProperty, value); }
    public static readonly DependencyProperty ReferenceLabelProperty = DependencyProperty.Register(nameof(ReferenceLabel),
        typeof(bool), typeof(ComparisonMarker), new PropertyMetadata(false, Changed));
    public bool ReferenceLabel { get => (bool)GetValue(ReferenceLabelProperty); set => SetValue(ReferenceLabelProperty, value); }
    private static void Changed(DependencyObject owner, DependencyPropertyChangedEventArgs e) => ((ComparisonMarker)owner).Refresh();

    public ComparisonMarker()
    {
        IsHitTestVisible = false;
        CornerRadius = new CornerRadius(3);
        Refresh();
    }

    private void Refresh()
    {
        var a = PhotoPath is not null && string.Equals(PhotoPath, APath, StringComparison.OrdinalIgnoreCase);
        var b = PhotoPath is not null && string.Equals(PhotoPath, BPath, StringComparison.OrdinalIgnoreCase);
        Visibility = a || b ? Visibility.Visible : Visibility.Collapsed;
        BorderThickness = new Thickness(a ? 3 : 2);
        var color = a ? "Stars" : "CompareB";
        SetResourceReference(BorderBrushProperty, color);
        var label = new TextBlock { Text = a && b ? "A/B" : a ? "A" : "B", FontWeight = FontWeights.SemiBold };
        if (a)
        {
            label.FontSize = 11;
            label.FontWeight = FontWeights.Bold;
            if (ReferenceLabel && !b)
            {
                label.Text = UiText.Get("A · Référence");
            }
        }
        label.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(6, 1, 6, 1),
            Child = label
        };
        badge.SetResourceReference(BackgroundProperty, color);
        Child = badge;
    }
}
