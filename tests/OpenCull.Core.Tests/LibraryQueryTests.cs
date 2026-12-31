using System.Windows;
using System.Windows.Controls;
using OpenCull.App;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class LibraryQueryTests
{
    private static InventoryEntry Photo(string name) =>
        new(name, "Paire complète", "", "", "", new LogicalPhoto("Paris/" + name + ".jpg", "Paris/" + name + ".raf"));

    [Fact]
    public void CaptureBoundsIncludeSecondsAndRespectOrientation()
    {
        var entry = Photo("001");
        var query = new LibraryQuery
        {
            From = new(2026, 8, 1), Until = new(2026, 8, 3),
            StartTime = new(22, 30, 12), EndTime = new(6, 15, 23), Shape = PhotoShape.Portrait
        };
        bool Match(DateTime date, PhotoShape shape = PhotoShape.Portrait) =>
            query.Matches(entry, new(new(date, "", "", shape)), false);
        Assert.False(Match(new(2026, 8, 1, 22, 30, 11)));
        Assert.True(Match(new(2026, 8, 1, 22, 30, 12)));
        Assert.True(Match(new(2026, 8, 2, 12, 0, 0)));
        Assert.True(Match(new(2026, 8, 3, 6, 15, 23)));
        Assert.False(Match(new(2026, 8, 3, 6, 15, 24)));
        Assert.False(Match(new(2026, 8, 2, 12, 0, 0), PhotoShape.Landscape));
        query = query with { From = null, Until = null };
        Assert.True(Match(new(2026, 8, 2, 23, 0, 0)));
        Assert.False(Match(new(2026, 8, 2, 12, 0, 0)));
    }

    [Fact]
    public Task CalendarAndClockApplyAndClearTogether() => PhotoBrowserTests.OnDispatcherAsync(() =>
    {
        var query = new LibraryQuery();
        var filters = new LibraryFilters(() => query, value => query = value, []);
        filters.ShowMetadata([], [], new DateTime(2024, 2, 12));
        filters.From.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        filters.Days.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(new DateTime(2024, 2, 29), query.From);
        filters.Start.Text = "08:12:34";
        filters.End.Text = "19:04";
        filters.Shape.SelectedIndex = 2;
        Assert.Equal(new TimeOnly(8, 12, 34), query.StartTime);
        Assert.Equal(new TimeOnly(19, 4), query.EndTime);
        Assert.Equal(PhotoShape.Landscape, query.Shape);
        filters.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(query.HasFilters);
        return Task.CompletedTask;
    });

    [Fact]
    public void MetadataAndImportRootsUseExactSelectionsAndInclusiveDates()
    {
        var query = new LibraryQuery
        {
            Folders = new HashSet<string> { "Paris", "Rome" }, Name = @"^00[12]\.RAF$",
            Cameras = new HashSet<string> { "Fujifilm", "Canon" }, Lenses = new HashSet<string> { "56 mm" },
            Format = PhotoFiles.Pair, From = new(2026, 12, 1), Until = new(2026, 12, 31), Stacked = true
        };
        var facts = new LibraryFacts(new(new(2026, 12, 31, 23, 59, 59), "Fujifilm", "56 mm"));
        var entry = Photo("001") with { SourceFolder = "Paris" };
        Assert.True(query.Matches(entry, facts, true));
        Assert.False(query.Matches(entry with { SourceFolder = "Paris2" }, facts, true));
        Assert.False(query.Matches(entry, facts, false));
        Assert.False(query.Matches(entry, new(), true));
        Assert.False((query with { Name = "[" }).Matches(entry, facts, true));
        Assert.True((query with { Name = "001" }).Matches(entry, facts, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SizeSortKeepsTiesStableAndUnknownLast(bool descending)
    {
        var query = new LibraryQuery { Order = LibraryOrder.Size, Descending = descending };
        var sorted = query.Sort([Photo("unknown"), Photo("b"), Photo("a"), Photo("c")],
            item => new(Bytes: item.Name switch { "unknown" => null, "c" => 2, _ => 1 }));
        Assert.Equal(descending ? "cbau" : "bacu", string.Concat(sorted.Select(item => item.Name[0])));
    }

    [Fact]
    public Task MultipleSelectionsApplyImmediatelyAndResetPreservesSort() => PhotoBrowserTests.OnDispatcherAsync(() =>
    {
        var query = new LibraryQuery { Order = LibraryOrder.Size, Descending = true };
        var filters = new LibraryFilters(() => query, value => query = value, ["Paris", "Rome"]);
        filters.ShowMetadata(["Body A", "Body B"], ["Only lens"]);
        Assert.Equal(Visibility.Collapsed, filters.Lenses.Visibility);
        Assert.Equal(Visibility.Visible, filters.Folders.Visibility);
        Assert.Equal(Visibility.Visible, filters.Cameras.Visibility);
        static CheckBox Box(Expander section, int index) =>
            (CheckBox)((StackPanel)((ScrollViewer)section.Content).Content).Children[index];
        Box(filters.Folders, 0).IsChecked = true;
        Box(filters.Cameras, 0).IsChecked = true;
        Box(filters.Cameras, 1).IsChecked = true;
        Assert.Equal(2, query.Cameras!.Count);
        Assert.Equal("Paris", Assert.Single(query.Folders!));
        filters.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(query.HasFilters);
        Assert.Equal(LibraryOrder.Size, query.Order);
        Assert.True(query.Descending);
        return Task.CompletedTask;
    });
}
