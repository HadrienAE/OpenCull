using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class WorkflowWindowTests
{
    [Fact]
    public async Task RenameDialogConfirmsCompanionNamesBeforeExecution()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullRenameUi-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var jpeg = Path.Combine(folder, "photo.jpg");
        var raw = Path.Combine(folder, "photo.nef");
        File.WriteAllText(jpeg, "synthetic JPEG bytes");
        File.WriteAllText(raw, "opaque RAW bytes");
        File.WriteAllText(Path.ChangeExtension(jpeg, ".xmp"), "existing adjustments");
        try
        {
            using var store = await SqliteSessionStore.CreateAsync(Path.Combine(folder, "rename.ocproj"),
                new(folder, new(false, [".nef"]), [new("photo", "Paire complète", jpeg, raw, "", new(jpeg, raw))], 3, jpeg, false));
            var document = await store.ReadAsync();
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var window = new RenameWindow(store, document, jpeg)
                {
                    Left = -30000,
                    Top = -30000,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    WindowState = WindowState.Normal,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                try
                {
                    window.Show();
                    var name = Descendants(window).OfType<TextBox>().Single(box => !box.IsReadOnly);
                    var execute = Descendants(window).OfType<Button>().Single(button => Equals(button.Content, "Renommer"));
                    name.Text = "Renamed";
                    var confirmed = false;
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                    timer.Tick += (_, _) =>
                    {
                        var dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault();
                        if (dialog is null) { return; }
                        Assert.True(File.Exists(jpeg));
                        Assert.Contains(Descendants(dialog).OfType<TextBlock>(), text => text.Text.Contains("Renamed.xmp"));
                        confirmed = true; timer.Stop();
                        Descendants(dialog).OfType<Button>().Single(button => Equals(button.Content, "Confirmer")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    };
                    timer.Start();
                    try { execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.PendingWork; }
                    finally { timer.Stop(); }
                    Assert.True(confirmed);
                    Assert.True((await store.ReadRenameAsync())!.Finalized);
                    Assert.True(File.Exists(Path.Combine(folder, "Renamed.xmp")));
                    window.UpdateLayout();
                    Capture(window, "workflow-rename");
                }
                finally { await CloseAsync(window); }
            });
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) { yield return descendant; }
        }
    }

    [Fact]
    public async Task GroupCorrectionsAndValidationPreviewWorkThroughTheirControls()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"OpenCullWorkflow-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        var entries = new List<InventoryEntry>();
        for (var index = 0; index < 2; index++)
        {
            var jpeg = Path.Combine(folder, $"{index}.jpg");
            var raw = Path.Combine(folder, $"{index}.nef");
            PhotoBrowserTests.CreateJpeg(jpeg, index == 0 ? 64 : 32, 48);
            File.WriteAllText(raw, "opaque companion");
            entries.Add(new(jpeg, "Paire complète", jpeg, raw, "", new(jpeg, raw) { Rating = index + 2 }));
        }

        try
        {
            using var store = await SqliteSessionStore.CreateAsync(Path.Combine(folder, "workflow.ocproj"),
                new(folder, new(false, [".nef"]), entries, 4, entries[0].Photo!.JpegPath, false));
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var groups = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    WindowState = WindowState.Normal,
                    Left = -30000,
                    Top = -30000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                // Release the fixture store so the main window acquires its normal project lease.
                store.Dispose();
                try
                {
                    groups.Show();
                    await groups.OpenProjectAsync(Path.Combine(folder, "workflow.ocproj"));
                    var list = (ListBox)groups.FindName("PhotoGrid");
                    Assert.Equal(2, list.Items.Count);
                    // Import supplies singleton groups; this fixture predates them, so reopen a fresh import.
                    await groups.CreateProjectAsync(folder, Path.Combine(folder, "embedded.ocproj"));
                    list.SelectedItems.Add(list.Items[1]);
                    await groups.MergeSelectedGroupsAsync();
                    Assert.Single(list.Items.Cast<object>());
                    list.SelectedIndex = -1;
                    list.SelectedIndex = 0;
                    var members = (ListBox)groups.FindName("MembersList");
                    var keep = (Button)groups.FindName("KeepOnlyButton");
                    Assert.Equal(2, members.Items.Count);
                    Assert.True(keep.IsEnabled);
                    members.SelectedIndex = 0;
                    await groups.ApplyDecisionAsync(PhotoCategory.BestToEdit, 2);
                    await groups.KeepOnlySelectedAsync();
                    Assert.Equal(PhotoCategory.BestToEdit, ((InventoryEntry)members.Items[0]).Photo!.Category);
                    Assert.Equal(PhotoCategory.Rejected, ((InventoryEntry)members.Items[1]).Photo!.Category);
                    Assert.Equal(2, ((InventoryEntry)members.Items[0]).Photo!.Rating);
                    groups.UpdateLayout();
                    Capture(groups, "workflow-groups");
                    groups.Width = 1100;
                    groups.Height = 720;
                    groups.UpdateLayout();
                    Assert.True(((PhotoViewer)groups.FindName("PhotoSurface")).ActualWidth >= 250);
                    Capture(groups, "workflow-groups-1100");
                }
                finally { await CloseAsync(groups); }

                using var validationStore = await SqliteSessionStore.OpenAsync(Path.Combine(folder, "embedded.ocproj"));
                var validation = new ValidationWindow(validationStore, RegressionData.Categories.Select(category => category with { Destination = Path.Combine(folder, "export") }).ToArray())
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
                    validation.Show();
                    await validation.InitializeAsync();
                    await validation.PreviewAsync();
                    Assert.Equal(4, ((DataGrid)validation.FindName("OperationsGrid")).Items.Count);
                    var execute = (Button)validation.FindName("ExecuteButton");
                    Assert.True(execute.IsEnabled);
                    Assert.Equal(Visibility.Collapsed, validation.DestinationOptions.Visibility);
                    Assert.Equal(4, validation.RulesGrid.Items.Count);
                    Assert.Null(validation.FindName("PlanConfirmed"));
                    await validation.PreviewAsync();
                    Assert.Null(await validationStore.ReadValidationAsync());
                    Assert.All(entries, entry => Assert.True(File.Exists(entry.Photo!.JpegPath)));
                    Assert.False(Directory.Exists(Path.Combine(folder, "export")));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    validation.UpdateLayout();
                    Capture(validation, "workflow-validation");
                }
                finally { await CloseAsync(validation); }
            });
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static async Task CloseAsync(Window window)
    {
        if (PresentationSource.FromVisual(window) is null) { window.Close(); return; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => completion.TrySetResult();
        window.Close();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    internal static void Capture(Window window, string name)
    {
        var content = (FrameworkElement)window.Content;
        var target = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        target.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        var directory = Path.Combine(AppContext.BaseDirectory, "Previews");
        Directory.CreateDirectory(directory);
        using var output = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(output);
    }
}
