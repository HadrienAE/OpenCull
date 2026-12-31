using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    public static readonly DependencyProperty CanClassifyProperty = DependencyProperty.Register(nameof(CanClassify),
        typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public bool CanClassify { get => (bool)GetValue(CanClassifyProperty); private set => SetValue(CanClassifyProperty, value); }


    private async void ThumbnailRating_Requested(object sender, RatingRequestedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: InventoryEntry entry } element)
        {
            await ApplySelectionDecisionAsync(ClassificationTargets(entry, IsLibraryEditor(element)), null, e.Rating);
        }
        e.Handled = true;
    }

    private async void ThumbnailCategory_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Stop the selector event before the first await so it cannot reset the library selection.
        e.Handled = true;
        if (sender is ComboBox { SelectedIndex: >= 0 } box
            && (box.IsKeyboardFocusWithin || box.IsDropDownOpen)
            && box.DataContext is InventoryEntry { Photo: { } photo } && box.SelectedIndex != (int)photo.Category)
        {
            await ApplyDecisionAsync((PhotoCategory)box.SelectedIndex, photo.Rating, photo);
            box.GetBindingExpression(ComboBox.SelectedIndexProperty)?.UpdateTarget();
        }
        e.Handled = true;
    }
}
