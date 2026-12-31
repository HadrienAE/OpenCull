using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class LibraryLoadingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OpenCullLoading-" + Guid.NewGuid());
    private string Photos => Path.Combine(_folder, "photos");
    private string Project => Path.Combine(_folder, "session.ocproj");

    public LibraryLoadingTests()
    {
        Directory.CreateDirectory(Photos);
        PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "a.jpg"), 20, 10);
        PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "b.jpg"), 20, 10);
        File.WriteAllText(Path.Combine(Photos, "a.nef"), "opaque RAW");
    }

    [Fact]
    public async Task HiddenThumbnailsDoNotDecodeUntilVisible()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            var loader = new JpegDisplayService();
            var thumbnail = new ThumbnailView { Loader = loader, JpegPath = Path.Combine(Photos, "a.jpg"), Visibility = Visibility.Hidden };
            var window = new Window
            {
                Content = thumbnail,
                Width = 240,
                Height = 200,
                Left = -30000,
                Top = -30000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(0, loader.CachedCount);
                thumbnail.Visibility = Visibility.Visible;
                await PhotoBrowserTests.WaitUntilAsync(() => loader.CachedCount == 1);
            }
            finally { window.Close(); }
        }).WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task ImportReportsRealPhasesAndReopeningUsesPersistedAutomaticGroups()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            using var inspector = new PausingInspector();
            var window = Window(inspector);
            var phases = new List<string>();
            var phase = (TextBlock)window.FindName("LibraryLoadingPhase");
            var descriptor = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            EventHandler changed = (_, _) => phases.Add(phase.Text);
            descriptor.AddValueChanged(phase, changed);
            Task? import = null;
            try
            {
                window.Show();
                import = window.CreateProjectAsync(Photos, Project);
                await inspector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(Visibility.Visible, ((Border)window.FindName("LibraryLoadingPanel")).Visibility);
                Assert.Contains("Étape 2/5", phase.Text);
                Assert.Contains("0 / 2", ((TextBlock)window.FindName("LibraryLoadingDetail")).Text);
                Assert.False(((ProgressBar)window.FindName("LibraryLoadingBar")).IsIndeterminate);
                Assert.True(((Button)window.FindName("LibraryLoadingCancel")).IsEnabled);
                window.UpdateLayout();
                WorkflowWindowTests.Capture(window, "library-loading");
                inspector.Release();
                await import;
                Assert.Contains(phases, item => item.Contains("Étape 3/5"));
                Assert.Contains(phases, item => item.Contains("Étape 4/5"));
                Assert.Contains(phases, item => item.Contains("Étape 5/5"));
                Assert.Equal(Visibility.Collapsed, ((Border)window.FindName("LibraryLoadingPanel")).Visibility);
                Assert.Equal(1, inspector.Calls);
            }
            finally
            {
                descriptor.RemoveValueChanged(phase, changed);
                inspector.Release();
                if (import is not null) { await import; }
                await CloseAsync(window);
            }

            // An automatic group with undated members would split if grouping were run again.
            var paths = Directory.GetFiles(Photos, "*.jpg");
            using (var store = await SqliteSessionStore.OpenAsync(Project))
            {
                await store.SaveGroupsAsync([new("persisted-auto", paths, false)]);
            }
            PhotoBrowserTests.CreateJpeg(Path.Combine(Photos, "new.jpg"), 20, 10);
            var reopened = Window(inspector);
            try
            {
                reopened.Show();
                await reopened.OpenProjectAsync(Project);
                var grid = (ListBox)reopened.FindName("PhotoGrid");
                Assert.Single(grid.Items.Cast<object>());
                Assert.Equal(2, ((ListBox)reopened.FindName("MembersList")).Items.Count);
                Assert.Equal(1, inspector.Calls);
                Assert.Equal("", ((TextBlock)reopened.FindName("LibraryLoadingPhase")).Text);
                Assert.Equal(Visibility.Collapsed, ((Border)reopened.FindName("LibraryLoadingPanel")).Visibility);
                grid.SelectedIndex = -1;
                grid.SelectedIndex = 0;
                Assert.Equal(1, inspector.Calls);
                Assert.Equal(Visibility.Collapsed, ((Border)reopened.FindName("LibraryLoadingPanel")).Visibility);
            }
            finally { await CloseAsync(reopened); }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task CancellingImportHidesProgressAndDoesNotPublishPartialGroups()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            using var inspector = new PausingInspector();
            var window = Window(inspector);
            Task? import = null;
            try
            {
                window.Show();
                import = window.CreateProjectAsync(Photos, Project);
                await inspector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                ((Button)window.FindName("LibraryLoadingCancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await import;
                Assert.False(File.Exists(Project));
                Assert.Equal(Visibility.Collapsed, ((Border)window.FindName("LibraryLoadingPanel")).Visibility);
                Assert.True(window.NewProjectMenu.IsEnabled);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(Visibility.Collapsed, ((Border)window.FindName("LibraryLoadingPanel")).Visibility);
            }
            finally
            {
                inspector.Release();
                if (import is not null) { await import; }
                await CloseAsync(window);
            }
        }).WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static MainWindow Window(IJpegInspector inspector) => new(new InventoryService(inspector), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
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

    private sealed class PausingInspector : IJpegInspector, IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }
        public JpegInfo Inspect(string path, CancellationToken cancellationToken = default)
        {
            Calls++;
            Entered.TrySetResult();
            _release.Wait(cancellationToken);
            return new WpfJpegInspector().Inspect(path, cancellationToken);
        }
        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
