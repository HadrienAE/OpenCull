using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenCull.Imaging;

namespace OpenCull.App;

/// <summary>Decorates the representative photo with two back cards and a member count.</summary>
public sealed class PhotoStackBackdrop : Grid
{
    public static readonly DependencyProperty PhotoPathProperty = DependencyProperty.Register(nameof(PhotoPath), typeof(string), typeof(PhotoStackBackdrop), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty SizesProperty = DependencyProperty.Register(nameof(Sizes), typeof(IReadOnlyDictionary<string, int>), typeof(PhotoStackBackdrop), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty MembersProperty = DependencyProperty.Register(nameof(Members), typeof(IReadOnlyDictionary<string, IReadOnlyList<string>>), typeof(PhotoStackBackdrop), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty LoaderProperty = DependencyProperty.Register(nameof(Loader), typeof(JpegDisplayService), typeof(PhotoStackBackdrop), new PropertyMetadata(null, Changed));
    private static readonly DependencyPropertyKey FrontMarginPropertyKey = DependencyProperty.RegisterReadOnly(nameof(FrontMargin), typeof(Thickness), typeof(PhotoStackBackdrop), new PropertyMetadata(new Thickness(0)));
    public static readonly DependencyProperty FrontMarginProperty = FrontMarginPropertyKey.DependencyProperty;
    public Thickness FrontMargin => (Thickness)GetValue(FrontMarginProperty);
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Members { get => (IReadOnlyDictionary<string, IReadOnlyList<string>>?)GetValue(MembersProperty); set => SetValue(MembersProperty, value); }
    public JpegDisplayService? Loader { get => (JpegDisplayService?)GetValue(LoaderProperty); set => SetValue(LoaderProperty, value); }
    private static readonly DependencyPropertyKey IsStackPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsStack), typeof(bool), typeof(PhotoStackBackdrop), new PropertyMetadata(false));
    public static readonly DependencyProperty IsStackProperty = IsStackPropertyKey.DependencyProperty;
    private static readonly DependencyPropertyKey StackCountPropertyKey = DependencyProperty.RegisterReadOnly(nameof(StackCount), typeof(int), typeof(PhotoStackBackdrop), new PropertyMetadata(1));
    public static readonly DependencyProperty StackCountProperty = StackCountPropertyKey.DependencyProperty;
    public bool IsStack => (bool)GetValue(IsStackProperty);
    public int StackCount => (int)GetValue(StackCountProperty);
    public string? PhotoPath { get => (string?)GetValue(PhotoPathProperty); set => SetValue(PhotoPathProperty, value); }
    public IReadOnlyDictionary<string, int>? Sizes { get => (IReadOnlyDictionary<string, int>?)GetValue(SizesProperty); set => SetValue(SizesProperty, value); }
    private static void Changed(DependencyObject owner, DependencyPropertyChangedEventArgs e) => ((PhotoStackBackdrop)owner).Refresh();
    public PhotoStackBackdrop() { IsHitTestVisible = false; Loaded += (_, _) => Refresh(); Refresh(); }
    private void Refresh()
    {
        var count = PhotoPath is not null && Sizes?.TryGetValue(PhotoPath, out var found) == true ? found : 1;
        for (DependencyObject? parent = this; parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ListBox { Name: "MembersList" }) { count = 1; break; }
        }
        SetValue(IsStackPropertyKey, count > 1);
        SetValue(StackCountPropertyKey, count);
        Visibility = IsStack ? Visibility.Visible : Visibility.Collapsed;
        Children.Clear();
        var depth = Math.Clamp(count - 1, 0, 2);
        SetValue(FrontMarginPropertyKey, new Thickness(0, 0, depth * 8, depth * 8));
        var paths = PhotoPath is not null ? Members?.GetValueOrDefault(PhotoPath) : null;
        // Realized stacks load at most two extra JPEG thumbnails through the shared bounded cache.
        for (var index = depth; index >= 1; index--)
        {
            var card = new Border
            {
                Margin = new Thickness(index * 8, index * 8, (depth - index) * 8, (depth - index) * 8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                ClipToBounds = true,
            };
            card.SetResourceReference(Border.BackgroundProperty, "Preview");
            card.SetResourceReference(Border.BorderBrushProperty, "Line");
            if (paths is not null && index < paths.Count)
            { card.Child = new ThumbnailView { JpegPath = paths[index], Loader = Loader, Opacity = 0.85 }; }
            Children.Add(card);
        }
    }
}
