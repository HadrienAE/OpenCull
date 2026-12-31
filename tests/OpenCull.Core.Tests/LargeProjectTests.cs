using System.Diagnostics;
using System.IO;
using System.Text.Json;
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
public sealed class LargeProjectTests
{
    [Fact]
    [Trait("Category", "Scalability")]
    public async Task LargeCatalogRetainsAtomicWritesVirtualizationAndLatestNavigation()
    {
        const int count = 20000;
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullLarge-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var project = Path.Combine(folder, "large.ocproj");
        var timings = new Dictionary<string, double>();
        try
        {
            var entries = Enumerable.Range(0, count).Select(index =>
            {
                var path = Path.Combine(folder, $"{index:000000}.jpg");
                return new InventoryEntry(path, "JPEG isolé", path, "", "Synthetic catalog reference", new LogicalPhoto(path));
            }).ToArray();
            var document = new SessionDocument(folder, new(false, []), entries, count, entries[0].Photo!.JpegPath, false);
            var watch = Stopwatch.StartNew();
            using (var store = await SqliteSessionStore.CreateAsync(project, document))
            {
                timings["create_20000_ms"] = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                await store.SaveDecisionsAsync(entries.Select(entry => (entry.Photo!.JpegPath, PhotoCategory.GoodToEdit, 4)).ToArray());
                timings["classify_20000_ms"] = watch.Elapsed.TotalMilliseconds;
                var invalid = entries.Select(entry => (entry.Photo!.JpegPath, PhotoCategory.Rejected, 1)).ToArray();
                invalid[^1] = (Path.Combine(folder, "missing.jpg"), PhotoCategory.Rejected, 1);
                await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveDecisionsAsync(invalid));
                var restored = await store.ReadAsync();
                Assert.All(restored.Entries, entry => Assert.Equal(4, entry.Photo!.Rating));
                watch.Restart();
                await store.ReplaceInventoryAsync(document, [], ValidationPaths.Signature(restored));
                timings["refresh_20000_ms"] = watch.Elapsed.TotalMilliseconds;
            }

            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    WindowState = WindowState.Normal,
                    Left = -30000,
                    Top = -30000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                try
                {
                    window.Show();
                    watch.Restart();
                    await window.OpenProjectAsync(project);
                    window.UpdateLayout();
                    timings["open_20000_ms"] = watch.Elapsed.TotalMilliseconds;
                    var grid = (ListBox)window.FindName("PhotoGrid");
                    Assert.Equal(count, grid.Items.Count);
                    Assert.NotNull(grid.ItemContainerGenerator.ContainerFromIndex(0));
                    Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(count / 2));
                    using (var connection = new SqliteConnection($"Data Source={project};Pooling=False"))
                    {
                        connection.Open();
                        using var command = connection.CreateCommand();
                        command.CommandText = "CREATE TABLE navigation_writes (id INTEGER); CREATE TRIGGER count_navigation AFTER UPDATE ON session BEGIN INSERT INTO navigation_writes VALUES(1); END;";
                        command.ExecuteNonQuery();
                    }
                    watch.Restart();
                    for (var index = 0; index < 100; index++) { window.Navigate(1); }
                    Assert.True(await window.FlushSavesAsync());
                    timings["navigate_100_ms"] = watch.Elapsed.TotalMilliseconds;
                    using (var connection = new SqliteConnection($"Data Source={project};Pooling=False"))
                    {
                        connection.Open();
                        using var command = connection.CreateCommand();
                        command.CommandText = "SELECT COUNT(*) FROM navigation_writes;";
                        var writes = (long)command.ExecuteScalar()!;
                        Assert.InRange(writes, 1, 2);
                        timings["navigation_write_count"] = writes;
                    }
                    Assert.Equal(100, grid.SelectedIndex);
                    window.SetRatingFilter(0, true);
                    var view = grid.ItemsSource;
                    grid.SelectedItems.Add(grid.Items[101]);
                    watch.Restart();
                    for (var index = 0; index < 12; index++)
                    {
                        await window.ApplyDecisionAsync(index % 2 == 0 ? PhotoCategory.BestToEdit : PhotoCategory.GoodToEdit, 0);
                    }
                    timings["classify_filtered_12_ms"] = watch.Elapsed.TotalMilliseconds;
                    Assert.Same(view, grid.ItemsSource);
                    Assert.Equal(2, grid.SelectedItems.Count);
                    Assert.Equal(count, grid.Items.Count);
                    grid.ScrollIntoView(grid.Items[count - 1]);
                    window.UpdateLayout();
                    Assert.NotNull(grid.ItemContainerGenerator.ContainerFromIndex(count - 1));
                    Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(0));
                    window.SwitchLibraryView(true);
                    window.UpdateLayout();
                    Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(count / 2));
                    grid.ScrollIntoView(grid.Items[count - 1]);
                    window.UpdateLayout();
                    Assert.NotNull(grid.ItemContainerGenerator.ContainerFromIndex(count - 1));
                    Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(0));
                }
                finally
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult();
                    window.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }).WaitAsync(TimeSpan.FromSeconds(60));

            using (var store = await SqliteSessionStore.OpenAsync(project))
            {
                var saved = await store.ReadAsync();
                Assert.Equal(entries[100].Photo!.JpegPath, saved.SelectedJpegPath);
                Assert.Equal(count, saved.Entries.Count);
            }
            var jpeg = Path.Combine(folder, "inspection.jpg");
            PhotoBrowserTests.CreateJpeg(jpeg, 2400, 1600);
            watch.Restart();
            for (var index = 0; index < 8; index++) { new WpfJpegInspector().Inspect(jpeg); }
            timings["inspect_8x_2400x1600_ms"] = watch.Elapsed.TotalMilliseconds;
            var report = Path.Combine(AppContext.BaseDirectory, "Performance");
            Directory.CreateDirectory(report);
            File.WriteAllText(Path.Combine(report, "large-project.json"), JsonSerializer.Serialize(new
            {
                CatalogPhotos = count,
                OS = Environment.OSVersion.ToString(),
                Runtime = Environment.Version.ToString(),
                CpuCount = Environment.ProcessorCount,
                Timings = timings,
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
