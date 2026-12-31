using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class InteractionFixTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OpenCullInteractions-" + Guid.NewGuid());
    private string Project => Path.Combine(_folder, "test.ocproj");

    public InteractionFixTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task HoverPreviewsStarsWithoutSavingAndLeavingRestoresTheCommittedValue()
    {
        await PhotoBrowserTests.OnDispatcherAsync(() =>
        {
            var stars = new StarRating { Rating = 2 };
            var requests = new List<int>();
            stars.RatingRequested += (_, e) => requests.Add(e.Rating);
            ((Button)stars.Children[3]).RaiseEvent(MouseEvent(Mouse.MouseEnterEvent));
            Assert.Equal("★★★★☆", Contents(stars));
            Assert.Equal(2, stars.Rating);
            Assert.Empty(requests);
            stars.RaiseEvent(MouseEvent(Mouse.MouseLeaveEvent));
            Assert.Equal("★★☆☆☆", Contents(stars));
            ((Button)stars.Children[4]).RaiseEvent(MouseEvent(Mouse.MouseEnterEvent));
            ((Button)stars.Children[4]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(5, Assert.Single(requests));
            Assert.Equal(2, stars.Rating);
            stars.Rating = 5; // Simulate the host publishing a successful commit.
            stars.RaiseEvent(MouseEvent(Mouse.MouseLeaveEvent));
            Assert.Equal("★★★★★", Contents(stars));
            ((Button)stars.Children[0]).RaiseEvent(MouseEvent(Mouse.MouseEnterEvent));
            Assert.Equal("★☆☆☆☆", Contents(stars));
            stars.IsEnabled = false;
            Assert.Equal("★★★★★", Contents(stars));
            ((Button)stars.Children[2]).RaiseEvent(MouseEvent(Mouse.MouseEnterEvent));
            Assert.Equal("★★★★★", Contents(stars));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task AssignmentCommandsToggleAndKeepTwoDistinctComparisonPhotos()
    {
        await CreateProjectAsync(false);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = CreateWindow();
            try
            {
                window.Show(); await window.OpenProjectAsync(Project);
                var grid = window.PhotoGrid; grid.SelectedIndex = 0;
                window.CaptureComparison(true); Assert.NotNull(window.ComparisonAPath);
                window.CaptureComparison(true); Assert.Null(window.ComparisonAPath);
                window.CaptureComparison(false); Assert.NotNull(window.ComparisonBPath);
                window.CaptureComparison(true);
                Assert.NotNull(window.ComparisonAPath); Assert.Null(window.ComparisonBPath);
                grid.SelectedIndex = 1; window.CaptureComparison(false);
                var compare = UiTestHost.Compare(window); Assert.True(compare.IsEnabled);
                compare.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await window.ComparisonLoading; Assert.NotNull(window.ActiveComparison);
                window.CaptureComparison(false);
                Assert.Null(window.ComparisonBPath); Assert.NotNull(window.ComparisonAPath);
                Assert.False(UiTestHost.Compare(window).IsEnabled); Assert.Null(window.ActiveComparison);
                window.CaptureComparison(false); Assert.NotNull(window.ComparisonBPath);
            }
            finally { await CloseAsync(window); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NarrowingTheLibraryExpandsPreviewWithoutChangingMembersWidth(bool withGroup)
    {
        await CreateProjectAsync(withGroup);
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var window = CreateWindow();
            try
            {
                window.Show();
                await window.OpenProjectAsync(Project);
                var gallery = (ColumnDefinition)window.FindName("GalleryColumn");
                var preview = (ColumnDefinition)window.FindName("PreviewColumn");
                var members = (ColumnDefinition)window.FindName("MembersColumn");
                var separator = (Thumb)window.FindName("GallerySplitter");
                window.UpdateLayout();
                var overviewHeight = window.Overview.ActualHeight;
                var histogramHeight = window.Histogram.ActualHeight;
                window.DetailsSplitter.RaiseEvent(new DragDeltaEventArgs(-80, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                window.UpdateLayout();
                Assert.True(window.Overview.ActualHeight > overviewHeight);
                Assert.True(window.Histogram.ActualHeight > histogramHeight);
                var expandedWidth = window.DetailsColumn.ActualWidth;
                window.DetailsSplitter.RaiseEvent(new DragDeltaEventArgs(-500, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                window.UpdateLayout();
                Assert.Equal(250, window.Overview.ActualHeight, 1);
                Assert.Equal(200, window.Histogram.ActualHeight, 1);
                var restoreDelta = window.DetailsColumn.ActualWidth - expandedWidth + 80;
                window.DetailsSplitter.RaiseEvent(new DragDeltaEventArgs(restoreDelta, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                window.UpdateLayout();
                Assert.Equal(overviewHeight, window.Overview.ActualHeight, 1);
                Assert.Equal(histogramHeight, window.Histogram.ActualHeight, 1);
                gallery.Width = new GridLength(420);
                window.UpdateLayout();
                var beforePreview = preview.ActualWidth;
                var beforeMembers = members.ActualWidth;
                Assert.Equal(withGroup ? 210 : 0, beforeMembers, 1);
                separator.RaiseEvent(new DragDeltaEventArgs(-80, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                window.UpdateLayout();
                Assert.Equal(340, gallery.ActualWidth, 1);
                Assert.Equal(beforePreview + 80, preview.ActualWidth, 1);
                Assert.Equal(beforeMembers, members.ActualWidth, 1);
                separator.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(separator),
                    Environment.TickCount, Key.Left)
                { RoutedEvent = Keyboard.KeyDownEvent });
                window.UpdateLayout();
                Assert.Equal(330, gallery.ActualWidth, 1);
                Assert.Equal(beforePreview + 90, preview.ActualWidth, 1);
                separator.RaiseEvent(new DragDeltaEventArgs(-10000, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                window.UpdateLayout();
                Assert.Equal(gallery.MinWidth, gallery.ActualWidth, 1);
                separator.RaiseEvent(new DragDeltaEventArgs(10000, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                window.UpdateLayout();
                Assert.Equal(preview.MinWidth, preview.ActualWidth, 1);
                Assert.Equal(beforeMembers, members.ActualWidth, 1);
                window.Width = 1100;
                window.UpdateLayout();
                Assert.True(gallery.ActualWidth >= gallery.MinWidth);
                Assert.True(preview.ActualWidth >= preview.MinWidth);
                Assert.True(gallery.ActualWidth + preview.ActualWidth + members.ActualWidth + window.DetailsColumn.ActualWidth
                    <= ((FrameworkElement)window.Content).ActualWidth + 1);
                var stack = new PhotoStackBackdrop
                {
                    PhotoPath = "sample.jpg",
                    Sizes = new Dictionary<string, int> { ["sample.jpg"] = withGroup ? 2 : 1 },
                };
                Assert.Equal(withGroup, stack.IsStack);
                Assert.Equal(withGroup ? 2 : 1, stack.StackCount);
            }
            finally { await CloseAsync(window); }
        });
    }

    private async Task CreateProjectAsync(bool grouped)
    {
        var entries = new List<InventoryEntry>();
        for (var index = 0; index < 2; index++)
        {
            var jpeg = Path.Combine(_folder, $"{index}.jpg");
            var raw = Path.Combine(_folder, $"{index}.nef");
            PhotoBrowserTests.CreateJpeg(jpeg, 640, 480);
            File.WriteAllText(raw, "opaque RAW");
            entries.Add(new(jpeg, "Paire complète", jpeg, raw, "", new(jpeg, raw)));
        }
        using var store = await SqliteSessionStore.CreateAsync(Project,
            new(_folder, new(false, [".nef"]), entries, 4, entries[0].Photo!.JpegPath, false));
        if (grouped) { await store.SaveGroupsAsync([new("manual", entries.Select(entry => entry.Photo!.JpegPath).ToArray(), true)]); }
    }

    private static MouseEventArgs MouseEvent(RoutedEvent routedEvent) => new(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = routedEvent };
    private static string Contents(StarRating stars) => string.Concat(stars.Children.OfType<Button>().Take(5).Select(button => button.Content));
    private static MainWindow CreateWindow() => new(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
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
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
