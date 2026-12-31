using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class StackInteractionTests
{
    [Fact]
    public async Task NavigationCrossesStackBoundariesAndLibraryActionsClassifyEveryMember()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullStackInteraction-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var photos = Enumerable.Range(0, 4).Select(index => new LogicalPhoto(Path.Combine(folder, index + ".jpg"))).ToArray();
                foreach (var photo in photos) { PhotoBrowserTests.CreateJpeg(photo.JpegPath, 24, 16); }
                var project = Path.Combine(folder, "project.ocproj");
                using (var store = await SqliteSessionStore.CreateAsync(project, new(folder, new(false, []),
                    photos.Select(photo => new InventoryEntry("photo", "JPEG isolé", photo.JpegPath, "", "", photo)).ToArray(), 4, photos[0].JpegPath, false)))
                { await store.SaveGroupsAsync([new("stack", photos.Take(3).Select(photo => photo.JpegPath).ToArray(), true), new("single", [photos[3].JpegPath], false)]); }
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                { WindowState = WindowState.Normal, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false };
                try
                {
                    window.Show(); await window.OpenProjectAsync(project);
                    var grid = (ListBox)window.FindName("PhotoGrid"); var members = (ListBox)window.FindName("MembersList");
                    Assert.Equal(2, grid.Items.Count);
                    for (var index = 1; index < 4; index++)
                    {
                        window.Navigate(1);
                        Assert.Equal(photos[index].JpegPath, ((InventoryEntry)(members.SelectedItem ?? grid.SelectedItem)).Photo!.JpegPath);
                    }
                    window.Navigate(-1); Assert.Equal(photos[2].JpegPath, Assert.IsType<InventoryEntry>(members.SelectedItem).Photo!.JpegPath);
                    window.Navigate(-1); window.Navigate(-1);
                    window.UpdateLayout();
                    var tile = (ListBoxItem)grid.ItemContainerGenerator.ContainerFromIndex(0);
                    var editor = Descendants(tile).OfType<PhotoDecisionEditor>().Single();
                    var backdrop = Descendants(tile).OfType<PhotoStackBackdrop>().Single();
                    Assert.Equal(photos.Skip(1).Take(2).Select(photo => photo.JpegPath).Order(),
                        Descendants(backdrop).OfType<ThumbnailView>().Select(thumbnail => thumbnail.JpegPath!).Order());
                    Assert.Contains(Path.GetFileName(folder), window.FolderText.Text);
                    Assert.StartsWith("Comparer", UiTestHost.Compare(window).Header as string);
                    Descendants(editor).OfType<StarRating>().Single().ChooseRating(4);
                    Assert.True(await window.FlushSavesAsync());
                    Assert.All(members.Items.Cast<InventoryEntry>(), entry => Assert.Equal(4, entry.Photo!.Rating));
                    Assert.Equal(0, ((InventoryEntry)grid.Items[1]).Photo!.Rating);
                    var categories = (MenuItem)window.BuildPhotoContextMenu().Items[0];
                    ((MenuItem)categories.Items[3]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    await window.ContextAction;
                    Assert.All(members.Items.Cast<InventoryEntry>(), entry => Assert.Equal(PhotoCategory.GoodToEdit, entry.Photo!.Category));
                    members.SelectedIndex = 1; await window.ApplyDecisionAsync(PhotoCategory.BestToEdit, 2);
                    var summary = window.StackDecisions![photos[0].JpegPath];
                    Assert.Null(summary.Category); Assert.Null(summary.Rating); Assert.Equal(3, summary.Count);
                    Assert.True(Descendants(editor).OfType<ComboBox>().Single().IsEnabled);
                    Assert.Equal(-1, Descendants(editor).OfType<ComboBox>().Single().SelectedIndex);
                    Assert.Contains(Descendants(editor).OfType<TextBlock>(), text => text.Text == "Divers" && text.Visibility == Visibility.Visible);
                    // Clicking the already selected representative returns from member editing to the whole stack.
                    tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                    UiTestHost.Stars(window).ChooseRating(5);
                    Assert.True(await window.FlushSavesAsync());
                    Assert.All(members.Items.Cast<InventoryEntry>(), entry => Assert.Equal(5, entry.Photo!.Rating));
                    Assert.Null(members.SelectedItem);
                    var categoryBox = UiTestHost.Category(window);
                    categoryBox.IsDropDownOpen = true; categoryBox.SelectedIndex = 2; categoryBox.IsDropDownOpen = false;
                    Assert.True(await window.FlushSavesAsync());
                    Assert.All(members.Items.Cast<InventoryEntry>(), entry => Assert.Equal(PhotoCategory.JpegOnly, entry.Photo!.Category));
                    grid.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(grid), Environment.TickCount, Key.D4)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Assert.True(await window.FlushSavesAsync());
                    Assert.All(members.Items.Cast<InventoryEntry>(), entry => Assert.Equal(PhotoCategory.BestToEdit, entry.Photo!.Category));
                    Assert.All(members.Items.Cast<InventoryEntry>(), entry => Assert.Equal(5, entry.Photo!.Rating));
                    members.SelectedIndex = 1;
                    UiTestHost.Stars(window).ChooseRating(1);
                    Assert.True(await window.FlushSavesAsync());
                    Assert.Equal(1, ((InventoryEntry)members.Items[1]).Photo!.Rating);
                    Assert.Equal(5, ((InventoryEntry)members.Items[0]).Photo!.Rating);
                    tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                    Assert.Equal(0, UiTestHost.Stars(window).Rating);
                    UiTestHost.Stars(window).ChooseRating(5);
                    Assert.True(await window.FlushSavesAsync());
                    Assert.All(members.Items.Cast<InventoryEntry>(), entry => Assert.Equal(5, entry.Photo!.Rating));
                    await window.ShowSelectionAsync();
                    Assert.True(await window.FlushSavesAsync());
                    window.UpdateLayout();
                    WorkflowWindowTests.Capture(window, "stack-classification");
                    members.SelectedIndex = 1;
                    await window.ShowSelectionAsync(); Assert.True(await window.FlushSavesAsync());
                    await window.CloseProjectAsync(); await window.OpenProjectAsync(project);
                    Assert.Equal(photos[1].JpegPath, Assert.IsType<InventoryEntry>(members.SelectedItem).Photo!.JpegPath);
                    UiTestHost.Stars(window).ChooseRating(3);
                    Assert.True(await window.FlushSavesAsync());
                    Assert.Equal(3, ((InventoryEntry)members.Items[1]).Photo!.Rating);
                    Assert.Equal(5, ((InventoryEntry)members.Items[0]).Photo!.Rating);
                }
                finally
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult(); window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }).WaitAsync(TimeSpan.FromSeconds(40));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ExposureAndPairWarningsDistinguishNormalResultsFromAnomalies()
    {
        Assert.Equal("1/125 s", MetadataValueFormatter.Exposure((125UL << 32) | 1));
        Assert.Equal("1/0.5 s", MetadataValueFormatter.Exposure((1UL << 32) | 2));
        Assert.Equal("", MetadataValueFormatter.Exposure(0UL));
        var converter = new PairWarningConverter();
        Assert.Equal(Visibility.Collapsed, converter.Convert("Paire validée", typeof(Visibility), null!, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, converter.Convert("RAW isolé", typeof(Visibility), null!, CultureInfo.InvariantCulture));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index); yield return child;
            foreach (var descendant in Descendants(child)) { yield return descendant; }
        }
    }
}
