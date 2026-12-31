using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class SessionWindowTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"OpenCullSessionUi-{Guid.NewGuid()}");
    private string Photos => Path.Combine(_folder, "photos");
    private string Project => Path.Combine(_folder, "session.ocproj");

    public SessionWindowTests()
    {
        Directory.CreateDirectory(Photos);
        PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "a.jpg"), 20, 10);
        PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "b.jpg"), 14, 22);
        File.WriteAllText(Path.Combine(Photos, "a.nef"), "opaque RAW");
    }

    [Fact]
    public async Task DraftPublishesClassificationsGroupsAndSelectionThenAutosaves()
    {
        var originals = Directory.GetFiles(Photos).ToDictionary(path => path, File.ReadAllBytes);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            window.UnsavedProjectPrompt = () => MessageBoxResult.No;
            try
            {
                window.Show();
                await UiTestHost.CreateDraftAsync(window, Photos);
                var draft = window.DraftProjectPath;
                Assert.NotNull(draft);
                Assert.True(File.Exists(draft));
                Assert.False(File.Exists(Project));
                Assert.Contains(" *", window.Title);
                var grid = (ListBox)window.FindName("PhotoGrid");
                await window.ApplyDecisionAsync(PhotoCategory.BestToEdit, 5);
                grid.SelectAll();
                await window.MergeSelectedGroupsAsync();
                window.Navigate(1);
                Assert.True(await window.FlushSavesAsync());
                Assert.Contains(" *", window.Title);
                WorkflowWindowTests.Capture(window, "project-draft");

                File.WriteAllText(Project, "existing project must survive");
                Assert.False(await window.SaveProjectAsync(Project));
                Assert.Equal("existing project must survive", File.ReadAllText(Project));
                Assert.True(window.IsDraftProject);
                File.Delete(Project);

                Assert.True(await window.SaveProjectAsync(Project));
                Assert.False(window.IsDraftProject);
                Assert.False(Directory.Exists(Path.GetDirectoryName(draft)));
                Assert.DoesNotContain(" *", window.Title);
                // Once published, editing uses the selected project directly again.
                await window.ApplyDecisionAsync(PhotoCategory.GoodToEdit, 3);
                Assert.True(await window.FlushSavesAsync());
                Assert.DoesNotContain(" *", window.Title);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));

        using var store = await SqliteSessionStore.OpenAsync(Project);
        var document = await store.ReadAsync();
        Assert.Contains(document.Entries, entry => entry.Photo?.Rating == 5);
        Assert.Contains(document.Entries, entry => entry.Photo?.Rating == 3);
        Assert.EndsWith("b.jpg", document.SelectedJpegPath);
        Assert.Single(await store.ReadGroupsAsync());
        foreach (var (path, bytes) in originals) { Assert.Equal(bytes, File.ReadAllBytes(path)); }
    }

    [Fact]
    public async Task DraftReplacementCanBeCancelledOrDiscardedAndSavedProjectNeedsNoPrompt()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            var prompts = 0;
            window.UnsavedProjectPrompt = () => { prompts++; return MessageBoxResult.Cancel; };
            try
            {
                window.Show();
                await UiTestHost.CreateDraftAsync(window, Photos);
                var draft = window.DraftProjectPath!;
                await window.CloseProjectAsync();
                Assert.Equal(1, prompts);
                Assert.Equal(draft, window.DraftProjectPath);
                Assert.True(File.Exists(draft));
                await UiTestHost.CreateDraftAsync(window, Photos);
                Assert.Equal(2, prompts);
                Assert.Equal(draft, window.DraftProjectPath);
                window.UnsavedProjectPrompt = () => { prompts++; return MessageBoxResult.No; };
                await window.CloseProjectAsync();
                Assert.Equal(3, prompts);
                Assert.False(window.IsDraftProject);
                Assert.False(Directory.Exists(Path.GetDirectoryName(draft)));
                Assert.DoesNotContain(" *", window.Title);
                await window.CreateProjectAsync(Photos, Project);
                await window.CloseProjectAsync();
                Assert.Equal(3, prompts);
            }
            finally
            {
                window.UnsavedProjectPrompt = () => MessageBoxResult.No;
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task DraftWindowCloseCanBeCancelledThenDiscarded()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            var prompts = 0;
            window.UnsavedProjectPrompt = () => { prompts++; return MessageBoxResult.Cancel; };
            var closed = false;
            window.Closed += (_, _) => closed = true;
            try
            {
                window.Show();
                await UiTestHost.CreateDraftAsync(window, Photos);
                var draft = window.DraftProjectPath!;
                window.Close();
                await PhotoBrowserTests.WaitUntilAsync(() => prompts == 1 && ((MenuItem)window.FindName("CloseProjectMenu")).IsEnabled);
                Assert.False(closed);
                Assert.True(File.Exists(draft));
                window.UnsavedProjectPrompt = () => MessageBoxResult.No;
                await CloseAsync(window);
                Assert.True(closed);
                Assert.False(Directory.Exists(Path.GetDirectoryName(draft)));
                Assert.False(File.Exists(Project));
            }
            finally
            {
                window.UnsavedProjectPrompt = () => MessageBoxResult.No;
                if (!closed) { await CloseAsync(window); }
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task AutosavesControlsAndDrainsWritesBeforeCloseThenRestoresSession()
    {
        var originals = Directory.GetFiles(Photos).ToDictionary(path => path, File.ReadAllBytes);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var first = Window();
            var firstClosed = false;
            first.Closed += (_, _) => firstClosed = true;
            try
            {
                first.Show();
                // This scenario uses a single non-recursive imported folder.
                await first.CreateProjectAsync(Photos, Project);
                var grid = (ListBox)first.FindName("PhotoGrid");
                var category = UiTestHost.Category(first);
                var rating = UiTestHost.Stars(first);
                Assert.True(category.IsEnabled);
                category.IsDropDownOpen = true; category.SelectedIndex = 3; category.IsDropDownOpen = false;
                Assert.True(await first.FlushSavesAsync());
                rating.ChooseRating(5);
                Assert.True(await first.FlushSavesAsync());
                var photo = ((InventoryEntry)grid.SelectedItem).Photo!;
                Assert.Equal(PhotoCategory.GoodToEdit, photo.Category);
                Assert.Equal(5, photo.Rating);
                first.Navigate(1);
                Assert.True(await first.FlushSavesAsync());
                ((Button)first.FindName("NativeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await first.FlushSavesAsync());
                // This write is intentionally still pending when Close is requested.
                UiTestHost.Stars(first).ChooseRating(4);
                await CloseAsync(first);
            }
            finally
            {
                if (!firstClosed)
                {
                    await CloseAsync(first);
                }
            }

            // A new source file must not silently alter the persisted session inventory.
            PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "new.jpg"), 8, 8);
            var second = Window();
            try
            {
                second.Show();
                await second.OpenProjectAsync(Project);
                var grid = (ListBox)second.FindName("PhotoGrid");
                Assert.Equal(2, grid.Items.Count);
                Assert.Equal(1, grid.SelectedIndex);
                Assert.Equal(4, UiTestHost.Stars(second).Rating);
                Assert.Equal(0, UiTestHost.Category(second).SelectedIndex);
                Assert.False(UiTestHost.Document(second).Options.Recursive);
                Assert.Equal(1, second.ClassifiedProgress.Value);
                Assert.Equal(2, second.ClassifiedProgress.Maximum);
                Assert.True(UiTestHost.Document(second).NativeSize);
                second.Navigate(-1);
                Assert.True(await second.FlushSavesAsync());
                Assert.Equal(3, UiTestHost.Category(second).SelectedIndex);
                Assert.Equal(5, UiTestHost.Stars(second).Rating);
            }
            finally
            {
                await CloseAsync(second);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));

        foreach (var (path, bytes) in originals)
        {
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public async Task FailedDecisionKeepsDurableValuesAndRetryTargetsOriginalPhoto()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                Execute("""
                    CREATE TRIGGER fail_decision AFTER UPDATE ON inventory
                    BEGIN SELECT RAISE(ABORT,'test write failure'); END;
                    """);
                await window.ApplyDecisionAsync(PhotoCategory.BestToEdit, 5);
                Assert.False(await window.FlushSavesAsync());
                var grid = (ListBox)window.FindName("PhotoGrid");
                var originalPhoto = ((InventoryEntry)grid.SelectedItem).Photo!;
                Assert.Equal(PhotoCategory.Unclassified, originalPhoto.Category);
                Assert.Equal(0, originalPhoto.Rating);
                Assert.False(UiTestHost.Category(window).IsEnabled);
                Assert.True(((Button)window.FindName("RetrySaveButton")).IsEnabled);
                window.Navigate(1);
                Execute("DROP TRIGGER fail_decision;");
                ((Button)window.FindName("RetrySaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await PhotoBrowserTests.WaitUntilAsync(() => originalPhoto.Category == PhotoCategory.BestToEdit);
                Assert.True(await window.FlushSavesAsync());
                Assert.Equal(5, originalPhoto.Rating);
                Assert.Equal(1, grid.SelectedIndex);
                Assert.Equal(0, UiTestHost.Category(window).SelectedIndex);
                Assert.Equal(0, UiTestHost.Stars(window).Rating);
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task FailedProgressPreventsSwitchAndCanBeRetried()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                Execute("""
                    CREATE TRIGGER fail_progress AFTER UPDATE ON session
                    BEGIN SELECT RAISE(ABORT,'test progress failure'); END;
                    """);
                window.Navigate(1);
                Assert.False(await window.FlushSavesAsync());
                var empty = Path.Combine(_folder, "empty");
                Directory.CreateDirectory(empty);
                await window.LoadFolderAsync(empty);
                Assert.Equal(2, ((ListBox)window.FindName("PhotoGrid")).Items.Count);
                Execute("DROP TRIGGER fail_progress;");
                ((Button)window.FindName("RetrySaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await PhotoBrowserTests.WaitUntilAsync(() =>
                    window.CanClassify && !window.RetrySaveButton.IsVisible);
                Assert.True(await window.FlushSavesAsync());
            }
            finally
            {
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task MultiSelectionMenuPreservesIndependentValuesAndRetriesAtomicFailure()
    {
        var originals = Directory.GetFiles(Photos).ToDictionary(path => path, File.ReadAllBytes);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                var grid = (ListBox)window.FindName("PhotoGrid");
                Assert.Equal(SelectionMode.Extended, grid.SelectionMode);
                await window.ApplyDecisionAsync(PhotoCategory.GoodToEdit, 2);
                grid.SelectedItems.Add(grid.Items[1]);
                var photos = grid.SelectedItems.Cast<InventoryEntry>().Select(entry => entry.Photo!).ToArray();
                var menu = window.BuildPhotoContextMenu();
                Assert.True(((MenuItem)((MenuItem)menu.Items[4]).Items[0]).IsEnabled);
                Assert.False(((MenuItem)menu.Items[3]).IsEnabled);
                ((MenuItem)((MenuItem)menu.Items[1]).Items[4]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await window.ContextAction;
                Assert.All(photos, photo => Assert.Equal(4, photo.Rating));
                Assert.Equal(PhotoCategory.GoodToEdit, photos[0].Category);
                Assert.Equal(PhotoCategory.Unclassified, photos[1].Category);
                Execute("""
                    CREATE TRIGGER fail_second BEFORE UPDATE OF category ON inventory
                    WHEN OLD.jpeg_path LIKE '%b.jpg'
                    BEGIN SELECT RAISE(ABORT,'test atomic batch failure'); END;
                    """);
                menu = window.BuildPhotoContextMenu();
                ((MenuItem)((MenuItem)menu.Items[0]).Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await window.ContextAction;
                Assert.False(await window.FlushSavesAsync());
                Assert.Equal(PhotoCategory.GoodToEdit, photos[0].Category);
                Assert.Equal(PhotoCategory.Unclassified, photos[1].Category);
                Execute("DROP TRIGGER fail_second;");
                grid.SelectedItems.Clear();
                grid.SelectedIndex = 1;
                Assert.False(UiTestHost.Compare(window).IsEnabled);
                ((Button)window.FindName("RetrySaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await PhotoBrowserTests.WaitUntilAsync(() => photos.All(photo => photo.Category == PhotoCategory.Rejected));
                Assert.True(await window.FlushSavesAsync());
                Assert.All(photos, photo => Assert.Equal(4, photo.Rating));
                grid.SelectedItems.Add(grid.Items[0]);
                menu = window.BuildPhotoContextMenu();
                ((MenuItem)((MenuItem)menu.Items[0]).Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await window.ContextAction;
                menu = window.BuildPhotoContextMenu();
                ((MenuItem)((MenuItem)menu.Items[1]).Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await window.ContextAction;
                Assert.All(photos, photo => { Assert.Equal(PhotoCategory.Unclassified, photo.Category); Assert.Equal(0, photo.Rating); });
                Assert.True(await window.FlushSavesAsync());
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
        using var store = await OpenCull.Persistence.SqliteSessionStore.OpenAsync(Project);
        Assert.All((await store.ReadAsync()).Entries.Where(entry => entry.Photo is not null), entry =>
        {
            Assert.Equal(PhotoCategory.Unclassified, entry.Photo!.Category);
            Assert.Equal(0, entry.Photo.Rating);
        });
        foreach (var (path, bytes) in originals) { Assert.Equal(bytes, File.ReadAllBytes(path)); }
    }
    [Fact]
    public async Task RightClickPreservesSelectionAndComparisonRequiresExactlyTwoPhotos()
    {
        PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "c.jpg"), 10, 10);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.LoadFolderAsync(Photos);
                var grid = (ListBox)window.FindName("PhotoGrid");
                grid.UpdateLayout();
                Assert.False(((MenuItem)window.BuildPhotoContextMenu().Items[0]).IsEnabled);
                grid.SelectedItems.Add(grid.Items[1]);
                Assert.True(UiTestHost.Compare(window).IsEnabled);
                var selected = (ListBoxItem)grid.ItemContainerGenerator.ContainerFromIndex(1);
                selected.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    0, System.Windows.Input.MouseButton.Right)
                { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
                Assert.Equal(2, grid.SelectedItems.Count);
                grid.SelectedItems.Add(grid.Items[2]);
                Assert.False(UiTestHost.Compare(window).IsEnabled);
                grid.SelectedItems.Remove(grid.Items[2]);
                var other = (ListBoxItem)grid.ItemContainerGenerator.ContainerFromIndex(2);
                other.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    0, System.Windows.Input.MouseButton.Right)
                { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
                Assert.Single(grid.SelectedItems.Cast<object>());
                Assert.Same(grid.Items[2], grid.SelectedItem);
                Assert.False(UiTestHost.Compare(window).IsEnabled);
                grid.SelectedItems.Clear();
                Assert.False(UiTestHost.Compare(window).IsEnabled);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }
    [Fact]
    public async Task InlineStarsToggleAndClearOnlyTheirOwnPhoto()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                var grid = (ListBox)window.FindName("PhotoGrid");
                grid.UpdateLayout();
                var tile = (ListBoxItem)grid.ItemContainerGenerator.ContainerFromIndex(1);
                var stars = Descendants(tile).OfType<StarRating>().Single();
                Assert.Equal(5, stars.Children.OfType<Button>().Count(button => button.Visibility == Visibility.Visible));
                ((Button)stars.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await window.FlushSavesAsync());
                var photo = ((InventoryEntry)grid.Items[1]).Photo!;
                Assert.Equal(3, photo.Rating);
                Assert.Equal(0, ((InventoryEntry)grid.Items[0]).Photo!.Rating);
                stars.ChooseRating(3);
                Assert.True(await window.FlushSavesAsync());
                Assert.Equal(0, photo.Rating);
                var inspector = UiTestHost.Stars(window);
                inspector.ChooseRating(5);
                Assert.True(await window.FlushSavesAsync());
                Assert.Equal(5, inspector.Rating);
                ((Button)inspector.Children[5]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await window.FlushSavesAsync());
                Assert.Equal(0, inspector.Rating);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) { yield return descendant; }
        }
    }

    [Fact]
    public async Task StackComparisonRejectsOnlyTheFormerReferenceUntilConfirmed()
    {
        PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "c.jpg"), 20, 10);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                window.PhotoGrid.SelectAll();
                await window.MergeSelectedGroupsAsync();
                window.PhotoGrid.SelectedIndex = 0;
                var menu = window.BuildPhotoContextMenu().Items.OfType<MenuItem>().ToArray();
                Assert.DoesNotContain(menu, item => Equals(item.Header, "Rejeter les autres"));
                var compare = menu.Single(item => Equals(item.Header, "Comparer"));
                Assert.Contains(compare.Items.OfType<MenuItem>(), item => Equals(item.Header, "Comparer le groupe"));
                window.CaptureComparison(false);
                var savedB = window.ComparisonBPath;
                var photos = window.MembersList.Items.Cast<InventoryEntry>().Select(item => item.Photo!).ToArray();
                Assert.Equal(3, photos.Length);
                window.MembersList.SelectedIndex = 2;
                window.KeepOnlyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(photos[0].JpegPath, window.ComparisonAPath);
                await window.ComparisonLoading;
                Assert.Equal(photos[1].JpegPath, window.ComparisonBPath);
                window.ActiveComparison!.ExecuteShortcut("exitComparison");
                var confirmed = false;
                window.StartStackComparison(photos.Select(photo => photo.JpegPath).ToArray(), (_, _) => confirmed);
                await window.ComparisonLoading;
                var view = Assert.IsType<ComparisonView>(window.ActiveComparison);
                await view.RunStackAsync("stackNext");
                Assert.Contains(Path.GetFileName(photos[2].JpegPath), view.LabelB.Text);
                Assert.Equal(photos[0].JpegPath, window.ComparisonAPath);
                Assert.Same(photos[2], ((InventoryEntry)window.MembersList.SelectedItem).Photo);
                Assert.Contains(window.BuildPhotoContextMenu(window.MembersList).Items.OfType<MenuItem>(),
                    item => Equals(item.Header, "Rejeter les autres") && item.IsEnabled);
                await view.RunStackAsync("stackPrevious");
                await view.RunStackAsync("stackPromote");
                Assert.Equal(photos[1].JpegPath, window.ComparisonAPath);
                Assert.Equal(photos[2].JpegPath, window.ComparisonBPath);
                Assert.Equal(PhotoCategory.Rejected, photos[0].Category);
                await view.RunStackAsync("stackKeep");
                Assert.Same(view, window.ActiveComparison);
                Assert.Equal(PhotoCategory.Unclassified, photos[2].Category);
                confirmed = true;
                await view.RunStackAsync("stackKeep");
                Assert.Null(window.ActiveComparison);
                Assert.Null(window.ComparisonAPath);
                Assert.Equal(savedB, window.ComparisonBPath);
                Assert.Equal(PhotoCategory.Unclassified, photos[1].Category);
                Assert.Equal(PhotoCategory.Rejected, photos[2].Category);
                Assert.Same(photos[1], ((InventoryEntry)window.MembersList.SelectedItem).Photo);
                await window.ReplayAsync(true);
                Assert.Equal(PhotoCategory.Unclassified, photos[2].Category);
            }
            finally { await CloseAsync(window); }
        });
    }

    [Fact]
    public async Task ComparisonUsesMainPreviewAndMarksBothAssignments()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.LoadFolderAsync(Photos);
                var grid = (ListBox)window.FindName("PhotoGrid");
                window.CaptureComparison(true);
                grid.SelectedIndex = 1;
                window.CaptureComparison(false);
                Assert.EndsWith("a.jpg", window.ComparisonAPath);
                Assert.EndsWith("b.jpg", window.ComparisonBPath);
                Assert.NotNull(window.ActiveComparison);
                await window.ComparisonLoading;
                window.UpdateLayout();
                var comparison = Assert.IsType<ComparisonView>(window.ActiveComparison);
                Assert.Empty(window.OwnedWindows.Cast<Window>());
                Assert.Equal(Visibility.Visible, ((Border)window.FindName("ComparisonHost")).Visibility);
                var viewerA = (PhotoViewer)comparison.FindName("ViewerA");
                var viewerB = (PhotoViewer)comparison.FindName("ViewerB");
                Assert.True(viewerA.IsVisible && viewerB.IsVisible);
                Assert.NotNull(viewerA.Source);
                var pinned = viewerB.Source;
                viewerA.ZoomRelativeTo(0.8);
                Assert.Equal(viewerA.Viewport.RelativeZoom, viewerB.Viewport.RelativeZoom, 6);
                comparison.ToggleImage();
                Assert.Same(pinned, viewerB.Source);
                window.UpdateLayout();
                WorkflowWindowTests.Capture(window, "workflow-comparison");
                var marker = new ComparisonMarker
                {
                    PhotoPath = window.ComparisonAPath,
                    APath = window.ComparisonAPath,
                    BPath = window.ComparisonBPath
                };
                Assert.Equal(Visibility.Visible, marker.Visibility);
                Assert.Equal("A", ((TextBlock)((Border)marker.Child).Child).Text);
                marker.PhotoPath = window.ComparisonBPath;
                Assert.Equal("B", ((TextBlock)((Border)marker.Child).Child).Text);
                grid.SelectedIndex = 0;
                await window.ShowSelectionAsync();
                Assert.Null(window.ActiveComparison);
                Assert.Equal(Visibility.Collapsed, ((Border)window.FindName("ComparisonHost")).Visibility);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task ImportDetectsStacksAndPreservesKeepCategoryAndManualCorrections()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            for (var index = 0; index < 2; index++)
            {
                var metadata = new System.Windows.Media.Imaging.BitmapMetadata("jpg");
                metadata.SetQuery("/app1/ifd/exif/{ushort=36867}", $"2026:11:03 10:00:0{index}");
                var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(24, 16, 96, 96,
                    System.Windows.Media.PixelFormats.Rgb24, null, new byte[24 * 16 * 3], 24 * 3);
                var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap, null, metadata, null));
                using var output = File.Create(Path.Combine(Photos, index == 0 ? "a.jpg" : "b.jpg"));
                encoder.Save(output);
            }
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                var grid = (ListBox)window.FindName("PhotoGrid");
                Assert.Single(grid.Items.Cast<object>());
                var members = (ListBox)window.FindName("MembersList");
                Assert.Equal(2, members.Items.Count);
                Assert.True(((Button)window.FindName("KeepOnlyButton")).IsEnabled);
                members.SelectedIndex = 0;
                await window.ApplyDecisionAsync(PhotoCategory.Unclassified, 3);
                await window.KeepOnlySelectedAsync();
                Assert.Equal(PhotoCategory.Unclassified, ((InventoryEntry)members.Items[0]).Photo!.Category);
                Assert.Equal(PhotoCategory.Rejected, ((InventoryEntry)members.Items[1]).Photo!.Category);
                Assert.Equal(3, ((InventoryEntry)members.Items[0]).Photo!.Rating);
                window.UpdateLayout();
                var memberTile = (ListBoxItem)members.ItemContainerGenerator.ContainerFromIndex(0);
                var category = Descendants(memberTile).OfType<ComboBox>().Single();
                Assert.Equal(0, category.SelectedIndex);
                category.IsDropDownOpen = true;
                category.IsDropDownOpen = true; category.SelectedIndex = 3; category.IsDropDownOpen = false;
                Assert.True(await window.FlushSavesAsync());
                category.IsDropDownOpen = false;
                Assert.Equal(PhotoCategory.GoodToEdit, ((InventoryEntry)members.Items[0]).Photo!.Category);
                Assert.Same(members.Items[0], members.SelectedItem);
                Assert.True(((Button)window.FindName("KeepOnlyButton")).IsEnabled);
                await window.SplitSelectedMembersAsync();
                Assert.Equal(2, grid.Items.Count);
                grid.SelectedItems.Add(grid.Items[0]);
                grid.SelectedItems.Add(grid.Items[1]);
                await window.MergeSelectedGroupsAsync();
                Assert.Single(grid.Items.Cast<object>());
                Assert.True(await window.FlushSavesAsync());
            }
            finally { await CloseAsync(window); }
            var reopened = Window();
            try
            {
                reopened.Show();
                await reopened.OpenProjectAsync(Project);
                Assert.Single(((ListBox)reopened.FindName("PhotoGrid")).Items.Cast<object>());
                Assert.Equal(2, ((ListBox)reopened.FindName("MembersList")).Items.Count);
            }
            finally { await CloseAsync(reopened); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task DefaultWindowIsMaximizedAndMetadataCanBeSelectedForCopy()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences());
            Assert.Equal(WindowState.Maximized, window.WindowState);
            window.WindowState = WindowState.Normal;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = -30000;
            window.ShowActivated = window.ShowInTaskbar = false;
            try
            {
                window.Show();
                await window.LoadFolderAsync(Photos);
                await window.ShowSelectionAsync();
                window.UpdateLayout();
                var metadata = window.ExifText;
                Assert.NotEmpty(metadata.Children.OfType<TextBlock>());
                Assert.Contains(metadata.ContextMenu.Items.OfType<MenuItem>(), item => item.Header is string label && label.StartsWith("Copier"));
                Assert.True(window.NewProjectMenu.IsEnabled);
                Assert.True(window.OpenProjectMenu.IsEnabled);
                Assert.True(window.MainMenu.ActualWidth > 0);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task MenusCloseProjectAndRestoreLayoutWithoutChangingSavedDecisions()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                await window.ApplyDecisionAsync(PhotoCategory.BestToEdit, 4);
                UiTestHost.SetTheme(window, AppTheme.Porcelaine);
                Assert.Equal(System.Windows.Media.Color.FromRgb(233, 237, 238), ((System.Windows.Media.SolidColorBrush)window.FindResource("Frame")).Color);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                WorkflowWindowTests.Capture(window, "theme-light");
                window.RestoreDefaultView();
                Assert.Equal(0.95, ((ColumnDefinition)window.FindName("GalleryColumn")).Width.Value);
                Assert.Null(window.FindName("OpenButton"));
                Assert.True(((MenuItem)window.FindName("CloseProjectMenu")).IsEnabled);
                await window.CloseProjectAsync();
                Assert.Empty(((ListBox)window.FindName("PhotoGrid")).Items.Cast<object>());
                Assert.False(window.CanClassify);
                await window.OpenProjectAsync(Project);
                Assert.Equal(4, UiTestHost.Stars(window).Rating);
                Assert.Equal(4, UiTestHost.Category(window).SelectedIndex);
            }
            finally { UiTestHost.SetTheme(window, AppTheme.Argent); await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task RefreshAddsPhotosRetainsMissingDecisionsAndReopensTheUpdatedInventory()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                await window.ApplyDecisionAsync(PhotoCategory.GoodToEdit, 5);
                File.Delete(Path.Combine(Photos, "a.jpg"));
                PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "new.jpg"), 30, 20);
                await window.RefreshSourceAsync();
                var entries = UiTestHost.Inventory(window).ToArray();
                var old = entries.Single(entry => entry.Photo?.JpegPath.EndsWith("a.jpg", StringComparison.Ordinal) == true);
                Assert.Equal(5, old.Photo!.Rating);
                Assert.Equal(PhotoCategory.GoodToEdit, old.Photo.Category);
                Assert.Equal("Absent ou illisible", old.Status);
                Assert.Equal(3, ((ListBox)window.FindName("PhotoGrid")).Items.Count);
                await window.CloseProjectAsync();
                await window.OpenProjectAsync(Project);
                Assert.Equal(3, ((ListBox)window.FindName("PhotoGrid")).Items.Count);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task SectionsKeepHeadersOutOfSelectionAndPreserveStacksAcrossViews()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            void Dated(string name, string date, int width, string camera)
            {
                var metadata = new System.Windows.Media.Imaging.BitmapMetadata("jpg");
                metadata.SetQuery("/app1/ifd/exif/{ushort=36867}", date);
                metadata.SetQuery("/app1/ifd/{ushort=272}", camera);
                var pixels = System.Windows.Media.Imaging.BitmapSource.Create(width, 20, 96, 96,
                    System.Windows.Media.PixelFormats.Rgb24, null, new byte[width * 60], width * 3);
                var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(pixels, null, metadata, null));
                using var output = File.Create(Path.Combine(Photos, name));
                encoder.Save(output);
            }
            Dated("a.jpg", "2026:03:01 11:52:11", 40, "Alpha");
            Dated("b.jpg", "2026:03:01 12:00:00", 10, "Beta");
            Dated("c.jpg", "2026:03:02 11:00:00", 40, "Beta");
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                var grid = window.PhotoGrid;
                IReadOnlyList<LibrarySection> Sections() => VirtualizingThumbnailPanel.GetSections(grid);
                await window.SetSectionsAsync(SectionMode.Hour);
                Assert.Equal(3, Sections().Count);
                await window.SetSectionsAsync(SectionMode.Camera);
                Assert.Equal(new[] { "Alpha", "Beta" }, Sections().Select(section => section.Label));
                await window.SetSectionsAsync(SectionMode.Folder);
                Assert.Single(Sections());
                await window.SetSectionsAsync(SectionMode.Day);
                window.UpdateLayout();
                Assert.Equal(new[] { 2, 1 }, Sections().Select(section => section.Photos));
                var panel = MainWindow.FindThumbnailPanel(grid)!;
                Assert.Same(panel, panel.InputHitTest(new Point(14, 14)));
                grid.SelectedIndex = 0;
                window.ToggleSection(Sections()[0].Key);
                Assert.Null(grid.SelectedItem);
                Assert.Single(grid.Items.Cast<InventoryEntry>());
                window.Navigate(1);
                Assert.EndsWith("c.jpg", Assert.IsType<InventoryEntry>(grid.SelectedItem).Photo!.JpegPath);
                window.SwitchLibraryView(true);
                window.ToggleSection(Sections()[1].Key);
                Assert.Empty(grid.Items.Cast<object>());
                panel = MainWindow.FindThumbnailPanel(grid)!;
                Assert.True(panel.ListMode);
                Assert.Equal(72, panel.ExtentHeight);
                Assert.Same(panel, panel.InputHitTest(new Point(14, 14)));
                window.ToggleSection(Sections()[0].Key);
                window.ToggleSection(Sections()[1].Key);
                grid.SelectedItems.Add(grid.Items[0]);
                grid.SelectedItems.Add(grid.Items[2]);
                await window.MergeSelectedGroupsAsync();
                Assert.Equal(2, grid.Items.Count);
                Assert.Equal(3, Assert.Single(Sections()).Photos);
                window.SwitchLibraryView(false);
                window.RestoreDefaultView();
                Assert.Empty(Sections());
                Assert.Equal(2, grid.Items.Count);
            }
            finally { await CloseAsync(window); }
        });
    }

    [Fact]
    public async Task ToolbarSortReadsCombinedSizesAndKeepsMissingExifVisible()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                var grid = (ListBox)window.FindName("PhotoGrid");
                var original = grid.Items.Cast<InventoryEntry>().ToArray();
                foreach (var width in new[] { 320, 550 })
                {
                    window.GalleryColumn.Width = new GridLength(width);
                    window.UpdateLayout();
                    Assert.Equal(width == 550, window.SortLabel.IsVisible);
                    Assert.Equal(window.CategoryFilterButton.ActualHeight, window.SortButton.ActualHeight);
                    Assert.Equal(window.CategoryFilterButton.ActualHeight, window.QueryButton.ActualHeight);
                    Assert.True(window.SortButton.ActualWidth >= 26);
                    Assert.True(window.RatingFilters.ActualWidth >= 162);
                    Assert.True(window.SortButton.TranslatePoint(new Point(window.SortButton.ActualWidth, 0), window.QueryButton).X <= 0);
                }
                window.SortButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = window.SortButton.ContextMenu!;
                Assert.True(menu.IsOpen);
                var criteria = menu.Items.Cast<object>().TakeWhile(item => item is MenuItem).Cast<MenuItem>();
                Assert.Equal(new[] { "Date de prise de vue", "Nom du fichier", "Note", "Catégorie",
                    "Taille JPEG + RAW", "Appareil", "Dossier" }, criteria.Select(item => (string)item.Header));
                menu.IsOpen = false;
                await window.SortLibraryAsync(LibraryOrder.Size, false);
                Assert.Equal(original.OrderBy(entry => new FileInfo(entry.Photo!.JpegPath).Length +
                    (entry.Photo.RawPath is { } raw ? new FileInfo(raw).Length : 0)), grid.Items.Cast<InventoryEntry>());
                await window.SortLibraryAsync(LibraryOrder.Capture, false);
                Assert.Equal(original, grid.Items.Cast<InventoryEntry>());
                Assert.Equal(Visibility.Collapsed, window.QueryIndicator.Visibility);
                window.QueryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var filters = Assert.IsType<LibraryFilters>(window.FilterPopup.Child);
                Assert.Equal(Visibility.Collapsed, filters.Folders.Visibility);
                Assert.Equal(Visibility.Collapsed, filters.Cameras.Visibility);
                filters.Filename.Text = @"^a\.nef$";
                await PhotoBrowserTests.WaitUntilAsync(() => grid.Items.Count == 1);
                Assert.Equal(Visibility.Visible, window.QueryIndicator.Visibility);
                Assert.Same(window.FindResource("AccentDim"), window.QueryButton.Background);
                filters.Filename.Text = "[";
                await PhotoBrowserTests.WaitUntilAsync(() => grid.Items.Count == 0);
                Assert.Equal(Visibility.Visible, window.QueryIndicator.Visibility);
                filters.Filename.Clear();
                window.FilterPopup.IsOpen = false;
                await PhotoBrowserTests.WaitUntilAsync(() => grid.Items.Count == 2);
                Assert.Equal(Visibility.Collapsed, window.QueryIndicator.Visibility);
                Assert.Same(window.FindResource("Panel"), window.QueryButton.Background);
            }
            finally { await CloseAsync(window); }
        });
    }

    [Fact]
    public async Task AdvancedQueryKeepsStackOrderAndCombinesWithStars()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show();
                await window.CreateProjectAsync(Photos, Project);
                var grid = (ListBox)window.FindName("PhotoGrid");
                var members = (ListBox)window.FindName("MembersList");
                var first = grid.Items[0];
                await window.ApplyDecisionAsync(PhotoCategory.BestToEdit, 4);
                window.ApplyQuery(new() { Order = LibraryOrder.Filename, Descending = true });
                Assert.Same(first, grid.Items[1]);
                window.Navigate(-1);
                Assert.Same(grid.Items[0], grid.SelectedItem);
                window.ApplyQuery(new() { Order = LibraryOrder.Rating, Descending = true });
                Assert.Same(first, grid.Items[0]);
                grid.SelectAll();
                await window.MergeSelectedGroupsAsync();
                grid.SelectedIndex = 0;
                var original = members.Items.Cast<InventoryEntry>().ToArray();
                Assert.Equal(2, original.Length);
                window.ApplyQuery(new() { Order = LibraryOrder.Filename, Descending = true, Stacked = true });
                Assert.Equal(original, members.Items.Cast<InventoryEntry>());
                window.ApplyQuery(new() { Name = "A.NEF", Stacked = true });
                Assert.Same(first, Assert.Single(grid.Items.Cast<object>()));
                window.SetRatingFilter(0, true);
                Assert.Empty(grid.Items.Cast<object>());
                window.RestoreDefaultView();
                Assert.Single(grid.Items.Cast<object>());
            }
            finally { await CloseAsync(window); }
        });
    }

    [Fact]
    public async Task RatingAndCategoryFiltersIntersectAndZeroMeansOnlyUnrated()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show(); await window.CreateProjectAsync(Photos, Project);
                await window.ApplyDecisionAsync(PhotoCategory.BestToEdit, 4);
                window.Navigate(1); await window.ApplyDecisionAsync(PhotoCategory.Rejected, 4);
                foreach (var category in Enum.GetValues<PhotoCategory>()) { window.SetCategoryFilter(category, category == PhotoCategory.BestToEdit); }
                window.SetRatingFilter(4, true);
                var grid = (ListBox)window.FindName("PhotoGrid");
                Assert.Single(grid.Items.Cast<object>());
                Assert.Equal(PhotoCategory.BestToEdit, ((InventoryEntry)grid.Items[0]).Photo!.Category);
                window.RestoreDefaultView();
                Assert.Equal(2, grid.Items.Count);
                window.SetRatingFilter(0, true);
                Assert.Empty(grid.Items.Cast<object>());
                window.SetRatingFilter(4, true);
                Assert.Equal(2, grid.Items.Count);
                window.SetCategoryFilter(PhotoCategory.BestToEdit, false);
                window.SetCategoryFilter(PhotoCategory.Rejected, false);
                Assert.Empty(grid.Items.Cast<object>());
                window.RestoreDefaultView(); Assert.Equal(2, grid.Items.Count);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task ListAndMosaicShareSelectionAndEditableRating()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = Window();
            try
            {
                window.Show(); await window.CreateProjectAsync(Photos, Project);
                var grid = (ListBox)window.FindName("PhotoGrid"); var selected = grid.SelectedItem;
                window.SwitchLibraryView(true);
                Assert.True(window.IsListView); Assert.Same(selected, grid.SelectedItem);
                grid.UpdateLayout();
                var tile = (ListBoxItem)grid.ItemContainerGenerator.ContainerFromIndex(0);
                var stars = Descendants(tile).OfType<StarRating>().Single();
                stars.ChooseRating(3); Assert.True(await window.FlushSavesAsync());
                Assert.Equal(3, ((InventoryEntry)selected).Photo!.Rating);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                WorkflowWindowTests.Capture(window, "library-list");
                window.SwitchLibraryView(false);
                Assert.False(window.IsListView); Assert.Same(selected, grid.SelectedItem);
                window.SwitchLibraryView(true); window.RestoreDefaultView(); Assert.False(window.IsListView);
            }
            finally { await CloseAsync(window); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static MainWindow Window() => new(
        new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
    {
        WindowStartupLocation = WindowStartupLocation.Manual,
        WindowState = WindowState.Normal,
        Left = -30000,
        Top = -30000,
        ShowActivated = false,
        ShowInTaskbar = false,
    };

    private static async Task CloseAsync(MainWindow window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        if (!await window.FlushSavesAsync()) { UiTestHost.ForceClose(window); }
        else { window.Close(); }
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Project,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
