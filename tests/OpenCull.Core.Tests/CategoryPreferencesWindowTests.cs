using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class CategoryPreferencesWindowTests
{
    [Fact]
    public Task GeneralSettingsResetLanguageAndRatingExportTogether() =>
        UiTestHost.RunAsync(() =>
        {
            var window = new PreferencesWindow(CategoryDefinitions.Defaults, (_, _) => Task.CompletedTask,
                true, exportRatings: false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000,
                ShowActivated = false, ShowInTaskbar = false
            };
            try
            {
                window.Show();
                var tabs = Descendants(window).OfType<TabControl>().Single();
                Assert.Equal(0, tabs.SelectedIndex);
                Assert.Equal("Général", Assert.IsType<TabItem>(tabs.SelectedItem).Header);
                window.UpdateLayout();
                var language = Descendants(tabs).OfType<ComboBox>().Single();
                var ratings = Descendants(tabs).OfType<CheckBox>().Single();
                Assert.False(ratings.IsChecked);
                language.SelectedValue = LanguageSettings.Choices.Keys.First(code => code != LanguageSettings.SystemLanguage);
                Descendants(window).OfType<Button>().Single(button => Equals(button.Content, "Réinitialiser"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(ratings.IsChecked);
                Assert.Equal(LanguageSettings.SystemLanguage, language.SelectedValue);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });

    [Fact]
    public async Task EditorSupportsStableReorderingLimitsValidationAndDisabledOverlaps()
    {
        await PhotoBrowserTests.OnDispatcherAsync(async () =>
        {
            IReadOnlyList<CategoryDefinition>? saved = null;
            var window = new PreferencesWindow(CategoryDefinitions.Defaults, (definitions, _) => { saved = definitions; return Task.CompletedTask; }, false)
            { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
            var closed = false; window.Closed += (_, _) => closed = true;
            try
            {
                window.Show(); window.UpdateLayout();
                var tabs = Descendants(window).OfType<TabControl>().Single();
                tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, "Catégories"));
                window.UpdateLayout();
                WorkflowWindowTests.Capture(window, "category-preferences");
                var list = Descendants(window).OfType<ListBox>().Single();
                var first = (ListBoxItem)list.Items[0];
                var selectors = Descendants(first).OfType<ComboBox>().ToArray();
                Assert.Equal(2, selectors.Length);
                void Choose(ComboBox box, PhotoFiles files) => box.SelectedItem = box.Items.Cast<ComboBoxItem>().Single(item => (PhotoFiles)item.Tag == files);
                Choose(selectors[1], PhotoFiles.None); Choose(selectors[0], PhotoFiles.Raw);
                Assert.False(selectors[1].Items.Cast<ComboBoxItem>().Single(item => (PhotoFiles)item.Tag == PhotoFiles.Raw).IsEnabled);
                Assert.True(selectors[1].Items.Cast<ComboBoxItem>().Single(item => (PhotoFiles)item.Tag == PhotoFiles.Jpeg).IsEnabled);
                Choose(selectors[0], PhotoFiles.Pair);
                Assert.False(selectors[1].IsEnabled);
                var firstId = window.Definitions[0].Id;
                window.MoveRow(0, 1);
                Assert.Equal(firstId, window.Definitions[1].Id);
                window.RemoveRow(1);
                window.ResetCategories();
                Assert.Equal(CategoryDefinitions.Defaults, window.Definitions);
                Assert.Equal(3, list.Items.Count);
                var add = Descendants(window).OfType<Button>().Single(button => button.Content is string text && text.StartsWith("+"));
                while (window.Definitions.Count < 9) { add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                Assert.False(add.IsEnabled);
                window.UpdateLayout();
                var name = Descendants((ListBoxItem)list.Items[0]).OfType<TextBox>().Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "Nom de catégorie");
                name.Text = " ";
                Assert.False(await window.SaveAsync()); Assert.Null(saved);
                name.Text = "Renamed category";
                var destination = Descendants((ListBoxItem)list.Items[1]).OfType<TextBox>().Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "Dossier de destination");
                destination.Text = "./Retouches/Selection";
                Assert.True(await window.SaveAsync());
                Assert.True(closed); Assert.Equal(9, saved!.Count); Assert.Equal("Renamed category", saved[0].Name);
                Assert.Equal("./Retouches/Selection", saved[1].Destination);
            }
            finally { if (!closed) { window.Close(); } }
        }).WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task ValidationPreviewUsesConfiguredRulesAndIncludesXmpWithoutWritingSources()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullCategoryPreview-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var jpeg = Path.Combine(folder, "photo.jpg"); var raw = Path.Combine(folder, "photo.nef");
                PhotoBrowserTests.CreateJpeg(jpeg, 24, 12); File.WriteAllText(raw, "opaque RAW");
                File.WriteAllText(Path.ChangeExtension(jpeg, ".xmp"), "existing edits");
                var definition = new CategoryDefinition(Guid.NewGuid().ToString("N"), "Archive", PhotoFiles.Pair, PhotoFiles.None, Path.Combine(folder, "output"));
                var photo = new LogicalPhoto(jpeg, raw); photo.AssignCategory(PhotoCategory.Rejected, definition.Id);
                using var store = await SqliteSessionStore.CreateAsync(Path.Combine(folder, "preview.ocproj"),
                    new(folder, new(false, [".nef"]), [new("photo", "Paire complète", jpeg, raw, "", photo)], 3, jpeg, false));
                var window = new ValidationWindow(store, [definition])
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show(); await window.InitializeAsync(); await window.PreviewAsync();
                    Assert.Equal(Visibility.Collapsed, ((Expander)window.FindName("DestinationOptions")).Visibility);
                    Assert.Equal(3, ((DataGrid)window.FindName("OperationsGrid")).Items.Count);
                    var row = Assert.Single(window.RulesGrid.Items.Cast<object>());
                    Assert.Equal("Archive", row.GetType().GetProperty("Name")!.GetValue(row));
                    Assert.True(((Button)window.FindName("ExecuteButton")).IsEnabled);
                    Assert.Null(window.FindName("PlanConfirmed"));
                    Assert.Null(await store.ReadValidationAsync());
                    Assert.True(File.Exists(jpeg)); Assert.True(File.Exists(raw)); Assert.False(Directory.Exists(definition.Destination));
                    window.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    WorkflowWindowTests.Capture(window, "category-validation");
                }
                finally
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult(); window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }).WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task RatingAnUnknownCategoryDoesNotEraseItsStableIdentity()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullUnknownCategory-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var jpeg = Path.Combine(folder, "photo.jpg"); PhotoBrowserTests.CreateJpeg(jpeg, 24, 12);
                var definition = new CategoryDefinition(Guid.NewGuid().ToString("N"), "Imported category", PhotoFiles.None, PhotoFiles.None);
                var photo = new LogicalPhoto(jpeg); photo.AssignCategory(PhotoCategory.Custom9, definition.Id);
                var project = Path.Combine(folder, "imported.ocproj");
                using (var store = await SqliteSessionStore.CreateAsync(project, new(folder, new(false, []), [new("photo", "JPEG isolé", jpeg, "", "", photo)], 1, jpeg, false))) { }
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
                { WindowStartupLocation = WindowStartupLocation.Manual, WindowState = WindowState.Normal, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show(); await window.OpenProjectAsync(project);
                    var grid = (ListBox)window.FindName("PhotoGrid");
                    var selected = ((InventoryEntry)grid.SelectedItem).Photo!;
                    Assert.Equal(PhotoCategory.Unclassified, selected.Category); Assert.Equal(definition.Id, selected.CategoryId);
                    UiTestHost.Stars(window).ChooseRating(3);
                    Assert.True(await window.FlushSavesAsync());
                    Assert.Equal(definition.Id, selected.CategoryId);
                    await window.ApplyCategoryPreferencesAsync([definition], false);
                    selected = ((InventoryEntry)grid.Items[0]).Photo!;
                    Assert.Equal(PhotoCategory.Rejected, selected.Category); Assert.Equal(definition.Id, selected.CategoryId); Assert.Equal(3, selected.Rating);
                }
                finally
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult(); window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }).WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task OpenProjectReconcilesGlobalCategoryChangesAndPreservesRatingsAndGroups()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullCategoryUi-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                PhotoBrowserTests.CreateJpeg(Path.Combine(folder, "one.jpg"), 32, 16);
                var preferences = new CategoryPreferences();
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, preferences)
                { WindowStartupLocation = WindowStartupLocation.Manual, WindowState = WindowState.Normal, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show();
                    var path = Path.Combine(folder, "session.ocproj");
                    await window.CreateProjectAsync(folder, path);
                    await window.ApplyDecisionAsync(PhotoCategory.Rejected, 5);
                    var reordered = preferences.Categories.Reverse().ToArray();
                    void Sql(string sql)
                    {
                        using var connection = new SqliteConnection($"Data Source={path};Pooling=False"); connection.Open();
                        using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
                    }
                    Sql("CREATE TRIGGER fail_categories BEFORE UPDATE ON inventory BEGIN SELECT RAISE(ABORT,'injected category sync failure'); END;");
                    await Assert.ThrowsAsync<SqliteException>(() => window.ApplyCategoryPreferencesAsync(reordered, false));
                    Assert.False(UiTestHost.Category(window).IsEnabled);
                    Sql("DROP TRIGGER fail_categories;");
                    ((Button)window.FindName("RetrySaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await PhotoBrowserTests.WaitUntilAsync(() => UiTestHost.Category(window).IsEnabled);
                    var grid = (ListBox)window.FindName("PhotoGrid");
                    var photo = ((InventoryEntry)grid.Items[0]).Photo!;
                    Assert.Equal((PhotoCategory)reordered.Length, photo.Category);
                    Assert.Equal(CategoryDefinitions.LegacyId(PhotoCategory.Rejected), photo.CategoryId);
                    Assert.Equal(5, photo.Rating);
                    var edited = reordered.Where(category => category.Id != photo.CategoryId).ToArray();
                    await window.ApplyCategoryPreferencesAsync(edited, false);
                    photo = ((InventoryEntry)grid.Items[0]).Photo!;
                    Assert.Equal(PhotoCategory.Unclassified, photo.Category); Assert.Equal(5, photo.Rating);
                    Assert.Equal(edited.Length + 1, UiTestHost.Category(window).Items.Count);
                    var custom = Enumerable.Range(0, 9).Select(index => new CategoryDefinition(Guid.NewGuid().ToString("N"), "Category " + index, PhotoFiles.None, PhotoFiles.None)).ToArray();
                    await window.ApplyCategoryPreferencesAsync(custom, false);
                    await window.ApplyDecisionAsync(PhotoCategory.Custom9, 4);
                    Assert.True(await window.FlushSavesAsync());
                    Assert.Equal(10, UiTestHost.Category(window).Items.Count);
                    await window.CloseProjectAsync(); await window.OpenProjectAsync(path);
                    photo = ((InventoryEntry)((ListBox)window.FindName("PhotoGrid")).Items[0]).Photo!;
                    Assert.Equal(custom[8].Id, photo.CategoryId); Assert.Equal(PhotoCategory.Custom9, photo.Category); Assert.Equal(4, photo.Rating);
                }
                finally
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult(); window.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
            }).WaitAsync(TimeSpan.FromSeconds(40));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index); yield return child;
            foreach (var descendant in Descendants(child)) { yield return descendant; }
        }
    }
}
