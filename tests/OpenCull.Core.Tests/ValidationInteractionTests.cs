using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
                var preview = new ValidationWindow(store, [category], keepOriginals: true)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000,
                    ShowActivated = false, ShowInTaskbar = false, Width = 900, Height = 560
                };
                try
                {
                    preview.ReadCapacity = _ => new DiskCapacity(8000, 10000);
                    preview.Show();
                    await preview.InitializeAsync();
                    var required = new FileInfo(photos[1].JpegPath).Length + new FileInfo(photos[1].RawPath!).Length;
                    foreach (var (available, name) in new[] { (required + 7000, "normal"), (required + 400, "low"), (1L, "blocked") })
                    {
                        preview.ReadCapacity = _ => new DiskCapacity(available, 10000);
                        await preview.PreviewAsync();
                        preview.UpdateLayout();
                        Assert.Equal(Visibility.Visible, ((DockPanel)preview.FindName("SpacePanel")).Visibility);
                        Assert.Equal(available >= required, ((Button)preview.FindName("ExecuteButton")).IsEnabled);
                        WorkflowWindowTests.Capture(preview, "space-" + name);
                    }
                    var drives = (ItemsControl)preview.FindName("SpaceRows");
                    var row = drives.Items[0];
                    drives.ItemsSource = new[] { row, row, row };
                    preview.CategoryRulesPanel.IsExpanded = true;
                    preview.UpdateLayout();
                    Assert.True(preview.OperationsGrid.ActualHeight >= 55);
                    Assert.True(preview.IssuesList.ActualHeight >= 26);
                    preview.CategoryRulesPanel.IsExpanded = false;
                    preview.Height = 720;
                    var collision = Path.Combine(category.Destination!, "1.jpg");
                    File.WriteAllText(collision, "existing file");
                    await preview.PreviewAsync();
                    preview.UpdateLayout();
                    Assert.True(preview.ErrorsButton.IsVisible);
                    Assert.InRange(preview.WarningsRow.ActualHeight / preview.OperationsGrid.ActualHeight, 1.47, 1.53);
                    File.Delete(collision);
                }
                finally { await CloseWindow(preview); }
                var second = CreateWindow();
                try
                {
                    second.Show(); await second.InitializeAsync();
                    Assert.Equal(Visibility.Collapsed, ((DockPanel)second.FindName("SpacePanel")).Visibility);
                    Assert.Equal(2, ((DataGrid)second.FindName("OperationsGrid")).Items.Count);
                    Assert.True(((Button)second.FindName("ExecuteButton")).IsEnabled);
                    second.ReadCapacity = _ => throw new IOException();
                    await second.ExecuteAsync(confirmIncomplete: (_, _) => Task.FromResult(true));
                    Assert.False(((Button)second.FindName("ExecuteButton")).IsEnabled);
                    Assert.Equal(Visibility.Visible, ((DockPanel)second.FindName("SpacePanel")).Visibility);
                    Assert.True(File.Exists(photos[1].JpegPath));
                    Assert.False(File.Exists(Path.Combine(category.Destination!, "1.jpg")));
                    second.ReadCapacity = DiskCapacity.Read;
                    await second.PreviewAsync();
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
                    Assert.Equal(Visibility.Collapsed, ((DockPanel)window.FindName("SpacePanel")).Visibility);
                    Assert.Null(window.FindName("PlanConfirmed")); Assert.Null(window.FindName("PreviewButton"));
                    var list = (ListBox)window.FindName("IssuesList");
                    var unpaired = list.Items.Cast<ValidationWindow.IssueRow>().ToArray();
                    Assert.Equal(2, unpaired.Length);
                    Assert.Null(window.FindName("UnpairedList"));
                    Assert.Contains(unpaired, row => row.PreviewPath == lone && row.Name == "lone.jpg");
                    Assert.Contains(unpaired, row => row.FullPath == loneRaw);
                    list.ItemsSource = Enumerable.Range(1, 10).Select(index =>
                        new ValidationWindow.IssueRow(lone, false, ["Unpaired JPEG", $"Missing RAW companion {index}"])).ToArray();
                    window.UpdateLayout();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var panel = (Expander)window.FindName("IssuesPanel");
                    Assert.True(panel.IsExpanded && panel.IsVisible);
                    var splitter = (GridSplitter)window.FindName("ReviewSplitter");
                    Assert.True(splitter.IsVisible);
                    void ResetSplit()
                    {
                        splitter.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                            { RoutedEvent = Control.MouseDoubleClickEvent });
                        window.UpdateLayout();
                    }
                    ResetSplit();
                    var automatic = list.ActualHeight;
                    var tableHeight = grid.ActualHeight;
                    Assert.InRange(window.WarningsRow.ActualHeight / tableHeight, 0.52, 0.56);
                    splitter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Up)
                        { RoutedEvent = Keyboard.KeyDownEvent });
                    window.UpdateLayout();
                    Assert.True(list.ActualHeight > automatic);
                    Assert.True(grid.ActualHeight < tableHeight);
                    ResetSplit();
                    Assert.Equal(automatic, list.ActualHeight, 1);
                    WorkflowWindowTests.Capture(window, "warnings-expanded");
                    list.ItemsSource = Enumerable.Repeat(unpaired[0], 11).ToArray();
                    ResetSplit();
                    Assert.InRange(window.WarningsRow.ActualHeight / grid.ActualHeight, 0.98, 1.02);
                    Assert.False(window.CategoryRulesPanel.IsExpanded);
                    Assert.True(window.OperationsPanel.IsExpanded);
                    window.OperationsPanel.IsExpanded = false;
                    window.UpdateLayout();
                    Assert.False(grid.IsVisible);
                    Assert.False(splitter.IsVisible);
                    Assert.True(list.ActualHeight > automatic);
                    Assert.True(window.ValidationStatus.IsVisible);
                    panel.IsExpanded = false;
                    window.UpdateLayout();
                    Assert.False(list.IsVisible);
                    Assert.True(window.ExecuteButton.IsVisible);
                    window.OperationsPanel.IsExpanded = true;
                    panel.IsExpanded = false;
                    window.UpdateLayout();
                    Assert.False(splitter.IsVisible);
                    Assert.True(grid.ActualHeight > tableHeight);
                    list.ItemsSource = unpaired;
                    panel.IsExpanded = true;
                    window.UpdateLayout();
                    Assert.True(list.ActualHeight < automatic);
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
