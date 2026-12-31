using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class ValidationInteractionTests
{
    [Fact]
    public async Task ReopeningAfterCompletionPreparesNewlyClassifiedPairs()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullValidationReopen-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var category = new CategoryDefinition(Guid.NewGuid().ToString("N"), "Archive", PhotoFiles.Pair, PhotoFiles.None, Path.Combine(folder, "output"));
                var photos = Enumerable.Range(0, 2).Select(index => new LogicalPhoto(Path.Combine(folder, index + ".jpg"), Path.Combine(folder, index + ".nef")) { Rating = 3 }).ToArray();
                foreach (var photo in photos) { PhotoBrowserTests.CreateJpeg(photo.JpegPath, 24, 16); File.WriteAllText(photo.RawPath!, "synthetic RAW"); }
                photos[0].AssignCategory(PhotoCategory.Rejected, category.Id);
                using var store = await SqliteSessionStore.CreateAsync(Path.Combine(folder, "project.ocproj"), new(folder, new(false, [".nef"]),
                    photos.Select(photo => new InventoryEntry("pair", "Paire complète", photo.JpegPath, photo.RawPath!, "", photo)).ToArray(), 4, photos[0].JpegPath, false));
                ValidationWindow CreateWindow() => new(store, [category])
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                async Task CloseWindow(ValidationWindow window)
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult(); window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
                var first = CreateWindow();
                try
                {
                    first.Show(); await first.InitializeAsync();
                    await first.ExecuteAsync(confirmIncomplete: (_, _) => Task.FromResult(true));
                    Assert.True((await store.ReadValidationAsync())!.Finalized);
                    Assert.True(File.Exists(Path.Combine(category.Destination!, "0.jpg")));
                }
                finally { await CloseWindow(first); }
                await store.SaveDecisionAsync(photos[1].JpegPath, PhotoCategory.Rejected, 3, category.Id);
                var second = CreateWindow();
                try
                {
                    second.Show(); await second.InitializeAsync();
                    Assert.Equal(2, ((DataGrid)second.FindName("OperationsGrid")).Items.Count);
                    Assert.True(((Button)second.FindName("ExecuteButton")).IsEnabled);
                    await second.ExecuteAsync(confirmIncomplete: (unclassified, unrated) => { Assert.Equal(0, unclassified); Assert.Equal(0, unrated); return Task.FromResult(true); });
                    Assert.True((await store.ReadValidationAsync())!.Finalized);
                    Assert.True(File.Exists(Path.Combine(category.Destination!, "1.jpg")));
                }
                finally { await CloseWindow(second); }
            }).WaitAsync(TimeSpan.FromSeconds(40));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task AutomaticPreviewWarnsThenShowsDurableProgressAndResumesAfterCancellation()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullValidationInteraction-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var jpeg = Path.Combine(folder, "pair.jpg"); var raw = Path.Combine(folder, "pair.nef");
                var lone = Path.Combine(folder, "lone.jpg"); var loneRaw = Path.Combine(folder, "alone.nef");
                PhotoBrowserTests.CreateJpeg(jpeg, 24, 16); PhotoBrowserTests.CreateJpeg(lone, 24, 16);
                File.WriteAllText(raw, "synthetic opaque RAW"); File.WriteAllText(loneRaw, "unpaired synthetic RAW");
                var photo = new LogicalPhoto(jpeg, raw) { Category = PhotoCategory.Rejected };
                var entries = new InventoryEntry[] { new("pair", "Paire complète", jpeg, raw, "", photo),
                    new("lone", "JPEG isolé", lone, "", "", new LogicalPhoto(lone)), new("alone", "RAW isolé", "", loneRaw, "", null) };
                using var store = await SqliteSessionStore.CreateAsync(Path.Combine(folder, "project.ocproj"), new(folder, new(false, [".nef"]), entries, 4, jpeg, false));
                var window = new ValidationWindow(store, CategoryDefinitions.Defaults)
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show(); await window.InitializeAsync();
                    var grid = (DataGrid)window.FindName("OperationsGrid");
                    var execute = (Button)window.FindName("ExecuteButton");
                    Assert.Equal(2, grid.Items.Count); Assert.True(execute.IsEnabled);
                    Assert.Null(window.FindName("PlanConfirmed")); Assert.Null(window.FindName("PreviewButton"));
                    var unpaired = ((ListBox)window.FindName("IssuesList")).Items.Cast<string>().ToArray();
                    Assert.Equal(2, unpaired.Length);
                    Assert.Null(window.FindName("UnpairedList"));
                    Assert.Contains(unpaired, text => text.Contains(lone)); Assert.Contains(unpaired, text => text.Contains(loneRaw));
                    Assert.Null(await store.ReadValidationAsync()); Assert.True(File.Exists(jpeg));
                    var removal = new PausingRemoval();
                    await window.ExecuteAsync(removal, (unclassified, unrated) =>
                    { Assert.Equal(1, unclassified); Assert.Equal(2, unrated); return Task.FromResult(false); });
                    Assert.Null(await store.ReadValidationAsync()); Assert.Equal(0, removal.Calls);
                    var work = window.ExecuteAsync(removal, (_, _) => Task.FromResult(true));
                    await removal.SecondEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.Single(grid.Items.Cast<object>());
                    Assert.Equal(Visibility.Visible, ((Button)window.FindName("CancelWorkButton")).Visibility);
                    Assert.Equal(Visibility.Collapsed, execute.Visibility);
                    var progress = (ProgressBar)window.FindName("WorkProgress");
                    Assert.False(progress.IsIndeterminate); Assert.Equal(1, progress.Value); Assert.Equal(2, progress.Maximum);
                    Assert.Single((await store.ReadValidationAsync())!.Files, file => file.State == FileActionState.Completed);
                    window.UpdateLayout(); WorkflowWindowTests.Capture(window, "validation-progress");
                    ((Button)window.FindName("CancelWorkButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await work;
                    Assert.False((await store.ReadValidationAsync())!.Finalized); Assert.True(execute.IsEnabled);
                    Assert.Contains("Reprendre", execute.Content.ToString()); Assert.Single(grid.Items.Cast<object>());
                    removal.Pause = false;
                    await window.ExecuteAsync(removal, (_, _) => Task.FromResult(true));
                    Assert.True((await store.ReadValidationAsync())!.Finalized); Assert.Empty(grid.Items.Cast<object>());
                    Assert.Equal(progress.Maximum, progress.Value);
                    Assert.Equal(Visibility.Visible, ((Button)window.FindName("FinishButton")).Visibility);
                    Assert.True(File.Exists(lone)); Assert.True(File.Exists(loneRaw));
                    window.UpdateLayout(); WorkflowWindowTests.Capture(window, "validation-finished");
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

    private sealed class PausingRemoval : IPhotoRemoval
    {
        public int Calls { get; private set; }
        public bool Pause { get; set; } = true;
        public TaskCompletionSource SecondEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<string> RemoveAsync(PlannedFile file, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls >= 2 && Pause)
            {
                SecondEntered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(file.Source);
            return "Synthetic test removal";
        }
    }
}
