using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class PhotoPipelineBenchmarkTests
{
    [Fact]
    [Trait("Category", "PhotoBenchmark")]
    public async Task GeneratedJpegPipelineMeasuresImportComparisonAndVerifiedMoves()
    {
        const int count = 64;
        var root = Path.Combine(Path.GetTempPath(), "OpenCullPipeline-" + Guid.NewGuid());
        var source = Path.Combine(root, "photos"); Directory.CreateDirectory(source);
        var project = Path.Combine(root, "benchmark.ocproj");
        var timings = new Dictionary<string, double>();
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                for (var index = 0; index < count; index++)
                {
                    var pixels = new byte[800 * 600 * 3];
                    for (var pixel = 0; pixel < pixels.Length; pixel++) { pixels[pixel] = (byte)(pixel * 31 + index * 17); }
                    var metadata = new BitmapMetadata("jpg");
                    metadata.SetQuery("/app1/ifd/exif/{ushort=36867}", new DateTime(2026, 1, 1).AddSeconds(index).ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture));
                    var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                    encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(800, 600, 96, 96, PixelFormats.Rgb24, null, pixels, 800 * 3), null, metadata, null));
                    using (var file = File.Create(Path.Combine(source, index + ".jpg"))) { encoder.Save(file); }
                    File.WriteAllBytes(Path.Combine(source, index + ".nef"), new byte[4096]);
                }
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                { WindowState = WindowState.Normal, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false };
                try
                {
                    window.Show();
                    var watch = Stopwatch.StartNew();
                    await window.CreateProjectAsync(source, project);
                    timings["import_group_store_64_ms"] = watch.Elapsed.TotalMilliseconds;
                    var entries = UiTestHost.Inventory(window).Where(entry => entry.Photo is not null).ToArray();
                    Assert.Equal(count, entries.Length);
                    var loader = new JpegDisplayService();
                    var comparison = new ComparisonView(loader, entries[0].Photo!.JpegPath, entries[1].Photo!.JpegPath);
                    var host = new Window { Content = comparison, Width = 900, Height = 700, Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false };
                    try
                    {
                        watch.Restart(); host.Show(); await comparison.InitializeAsync();
                        timings["comparison_cold_ms"] = watch.Elapsed.TotalMilliseconds;
                        var original = ((PhotoViewer)comparison.FindName("ViewerA")).Source;
                        watch.Restart();
                        for (var index = 0; index < 1000; index++) { comparison.ToggleImage(); }
                        timings["comparison_1000_state_switches_ms"] = watch.Elapsed.TotalMilliseconds;
                        Assert.Same(original, ((PhotoViewer)comparison.FindName("ViewerA")).Source);
                        var warm = new ComparisonView(loader, entries[0].Photo!.JpegPath, entries[1].Photo!.JpegPath);
                        watch.Restart(); await warm.InitializeAsync();
                        timings["comparison_warm_ms"] = watch.Elapsed.TotalMilliseconds;
                        await warm.StopAsync();
                    }
                    finally { await comparison.StopAsync(); host.Close(); }
                    watch.Restart();
                    await window.ApplySelectionDecisionAsync(entries.Select(entry => entry.Photo!).ToArray(), PhotoCategory.GoodToEdit, 4);
                    Assert.True(await window.FlushSavesAsync());
                    timings["classify_64_ms"] = watch.Elapsed.TotalMilliseconds;
                }
                finally
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult(); window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }).WaitAsync(TimeSpan.FromSeconds(60));
            using var store = await SqliteSessionStore.OpenAsync(project);
            var document = await store.ReadAsync();
            var categories = RegressionData.Categories.Select(category => category with { Destination = Path.Combine(root, "export", category.Id) }).ToArray();
            var timer = Stopwatch.StartNew();
            var batch = await new ValidationPlanner().PlanCategoriesAsync(document, categories);
            timings["validation_preview_128_files_ms"] = timer.Elapsed.TotalMilliseconds;
            Assert.Empty(batch.Issues); Assert.Equal(count * 2, batch.Files.Count);
            timer.Restart();
            var result = await new ValidationExecutor(store, new RejectRemoval()).ExecuteAsync(batch, document, true);
            timings["verified_move_128_files_ms"] = timer.Elapsed.TotalMilliseconds;
            Assert.True(result.Finalized);
            Assert.All(result.Files, file => Assert.True(File.Exists(file.Destination)));
            using var process = Process.GetCurrentProcess(); process.Refresh();
            var report = new
            {
                Photos = count,
                Width = 800,
                Height = 600,
                RawFixtureBytes = 4096,
                Timings = timings,
                PeakTestHostWorkingSetBytes = process.PeakWorkingSet64,
                FinalPrivateBytes = process.PrivateMemorySize64,
                OS = Environment.OSVersion.ToString(),
                Runtime = Environment.Version.ToString(),
                CpuCount = Environment.ProcessorCount,
                Limits = "Generated JPEGs and opaque synthetic RAW; state-switch timing is not display FPS; OS cache not flushed."
            };
            Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Performance"));
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "Performance", "photo-pipeline.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class RejectRemoval : IPhotoRemoval
    {
        public Task<string> RemoveAsync(PlannedFile file, CancellationToken cancellationToken) => throw new InvalidOperationException("This benchmark only authorizes verified moves of generated fixtures.");
    }
}
