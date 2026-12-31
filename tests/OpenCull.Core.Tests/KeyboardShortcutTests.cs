using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenCull.App;
using OpenCull.Imaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class KeyboardShortcutTests
{
    [Fact]
    public void DefaultsPreserveContextAndNumericAliases()
    {
        KeyboardShortcuts.Validate(new Dictionary<string, ShortcutGesture?[]>());
        var shortcuts = new KeyboardShortcuts();
        Assert.Equal("next", shortcuts.Resolve(Key.Right, ModifierKeys.None, ShortcutContext.Library));
        Assert.Equal("panRight", shortcuts.Resolve(Key.Right, ModifierKeys.None, ShortcutContext.Viewer));
        Assert.Equal("toggle", shortcuts.Resolve(Key.T, ModifierKeys.None, ShortcutContext.Comparison));
        Assert.Null(shortcuts.Resolve(Key.T, ModifierKeys.None, ShortcutContext.Library));
        Assert.Equal("category9", shortcuts.Resolve(Key.NumPad9, ModifierKeys.None, ShortcutContext.Library));
        Assert.Equal("fit", shortcuts.Resolve(Key.Space, ModifierKeys.None, ShortcutContext.Comparison));
        Assert.Equal("zoomIn", shortcuts.Resolve(Key.OemPlus, ModifierKeys.Shift, ShortcutContext.Viewer));
        Assert.Null(shortcuts.Resolve(Key.S, ModifierKeys.Control, ShortcutContext.Library));
        Assert.All(KeyboardShortcuts.Actions, action => Assert.NotNull(shortcuts.Hint(action.Id)));
    }

    [Fact]
    public void OverridesPersistClearResetAndDetectConcurrentWrites()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullShortcuts-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "shortcuts.json");
            var first = new KeyboardShortcuts(path);
            var stale = new KeyboardShortcuts(path);
            var draft = first.Snapshot();
            draft["next"] = [new(Key.F8, ModifierKeys.Control | ModifierKeys.Alt)];
            draft["category2"] = [];
            first.Save(draft);
            var restored = new KeyboardShortcuts(path);
            Assert.Equal("next", restored.Resolve(Key.F8, ModifierKeys.Control | ModifierKeys.Alt, ShortcutContext.Library));
            Assert.Null(restored.Resolve(Key.Right, ModifierKeys.None, ShortcutContext.Library));
            Assert.Empty(restored.Gestures("category2"));
            Assert.Throws<IOException>(() => stale.Save(new Dictionary<string, ShortcutGesture?[]>()));
            restored.Save(new Dictionary<string, ShortcutGesture?[]>());
            Assert.Equal("next", new KeyboardShortcuts(path).Resolve(Key.Right, ModifierKeys.None, ShortcutContext.Library));
            Assert.True(File.Exists(path + ".backup"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(Key.S, ModifierKeys.Control)]
    [InlineData(Key.V, ModifierKeys.Control)]
    [InlineData(Key.Tab, ModifierKeys.None)]
    [InlineData(Key.F4, ModifierKeys.Alt)]
    [InlineData(Key.LeftCtrl, ModifierKeys.None)]
    public void ReservedGesturesCannotBeAssigned(Key key, ModifierKeys modifiers)
    {
        Assert.Throws<InvalidDataException>(() => KeyboardShortcuts.Validate(new Dictionary<string, ShortcutGesture?[]>
        { ["next"] = [new(key, modifiers)] }));
    }

    [Fact]
    public void ConflictsInOverlappingContextsAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => KeyboardShortcuts.Validate(new Dictionary<string, ShortcutGesture?[]>
        { ["next"] = [new(Key.Left)] }));
        Assert.Throws<InvalidDataException>(() => KeyboardShortcuts.Validate(new Dictionary<string, ShortcutGesture?[]>
        { ["rating5"] = [new(Key.D2)] }));
    }

    [Fact]
    public async Task PreferencesCaptureKeyboardOnlyAndCancelDoesNotApplyDraft()
    {
        await PhotoBrowserTests.OnDispatcherAsync(() =>
        {
            var shortcuts = new KeyboardShortcuts();
            var window = new PreferencesWindow(CategoryDefinitions.Defaults, (_, _) => Task.CompletedTask, true, shortcuts)
            { Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                window.Show();
                var tabs = Descendants(window).OfType<TabControl>().Single();
                tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, "Catégories"));
                window.UpdateLayout();
                Descendants(tabs).OfType<TextBox>().First(box => box.Text == CategoryDefinitions.Defaults[0].Name).Text = "Test catégorie";
                tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, "Raccourcis")); window.UpdateLayout();
                Assert.Contains(Descendants(tabs).OfType<TextBlock>(), block => block.Text == "Catégorie 1 — Test catégorie");
                var capture = Descendants(tabs).OfType<Button>().First(button => button.Content is TextBlock { Text: "←" });
                capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("Appuyez sur une touche…", capture.Content);
                Assert.Equal("previous", shortcuts.Resolve(Key.Left, ModifierKeys.None, ShortcutContext.Library));
                capture.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.F8)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Assert.Equal("F8", ((TextBlock)capture.Content).Text);
                Assert.Equal("previous", shortcuts.Resolve(Key.Left, ModifierKeys.None, ShortcutContext.Library));
                Assert.False(window.ResetShortcuts(() => false));
                Assert.Equal("F8", ((TextBlock)capture.Content).Text);
                Assert.True(window.ResetShortcuts(() => true));
                window.UpdateLayout();
                Assert.Contains(Descendants(tabs).OfType<Button>(), button => button.Content is TextBlock { Text: "←" });
                WorkflowWindowTests.Capture(window, "shortcut-preferences");
            }
            finally { window.Close(); }
            Assert.Equal("previous", shortcuts.Resolve(Key.Left, ModifierKeys.None, ShortcutContext.Library));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ReboundFitWorksInPreviewButDoesNotInterceptTextEntry()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullShortcutRouting-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            PhotoBrowserTests.CreateJpeg(Path.Combine(folder, "photo.jpg"), 1200, 900);
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var shortcuts = KeyboardShortcuts.Current;
                var original = shortcuts.Snapshot();
                var draft = shortcuts.Snapshot();
                draft["fit"] = [new(Key.F8)];
                shortcuts.Save(draft);
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                { WindowState = WindowState.Normal, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show();
                    await window.LoadFolderAsync(folder);
                    await window.ShowSelectionAsync();
                    var viewer = (PhotoViewer)window.FindName("PhotoSurface");
                    viewer.ZoomTo(2.5);
                    var text = UiTestHost.InputField(window);
                    var typing = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.F8)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    text.RaiseEvent(typing);
                    Assert.False(typing.Handled);
                    Assert.Equal(2.5, viewer.Viewport.Zoom);
                    var fitting = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.F8)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    viewer.RaiseEvent(fitting);
                    Assert.True(fitting.Handled);
                    Assert.NotEqual(2.5, viewer.Viewport.Zoom);
                }
                finally { window.Close(); shortcuts.Save(original); }
            });
        }
        finally { Directory.Delete(folder, true); }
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
}
