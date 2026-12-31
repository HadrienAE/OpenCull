using System.Globalization;
using System.Text;
using System.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class LocalizationTests
{
    [Theory]
    [InlineData("fr-CA", "fr")]
    [InlineData("en-GB", "en")]
    [InlineData("de-DE", "en")]
    [InlineData("", "en")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-TW", "en")]
    public void DetectsWindowsDisplayLanguage(string culture, string expected) =>
        Assert.Equal(expected, LanguageSettings.DetectLanguage(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void CatalogsKeepEveryMessageAndFormatArgument()
    {
        var english = UiText.Load("en");
        Assert.True(english.Count > 900);
        foreach (var language in LanguageSettings.Choices.Keys.Where(code => code != "fr"))
        {
            var catalog = UiText.Load(language);
            Assert.Equal(english.Keys.Order(), catalog.Keys.Order());
            foreach (var (key, value) in catalog)
            {
                Assert.False(string.IsNullOrWhiteSpace(value), key);
                Assert.Equal(CompositeFormat.Parse(key).MinimumArgumentCount, CompositeFormat.Parse(value).MinimumArgumentCount);
            }
        }
    }

    [Theory]
    [InlineData("en", "New project…", "Preferences", "Compare group", "Delete", "Keep JPEG", "To edit")]
    [InlineData("zh-Hans", "新建项目…", "偏好设置", "对比组内照片", "删除", "保留 JPEG", "待修")]
    public Task LocalizedWindowsAndProjectData(string language, string menu, string title, string group, string reject, string move, string edit) =>
        UiTestHost.RunAsync(() =>
        {
            var previous = CultureInfo.DefaultThreadCurrentUICulture;
            try
            {
                LanguageSettings.Save(language);
                UiText.Initialize(LanguageSettings.Read());
                Assert.Equal(language, UiText.Language);
                var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(),
                    NullLogger<MainWindow>.Instance)
                { WindowState = WindowState.Normal, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
                window.Show();
                window.UpdateLayout();
                Assert.Equal(menu, window.NewProjectMenu.Header);
                Assert.Equal(group, window.KeepOnlyButton.Content);
                var preferences = new PreferencesWindow(CategoryDefinitions.Defaults, (_, _) => Task.CompletedTask, true);
                Assert.Equal(title, preferences.Title);
                Assert.Equal(new[] { reject, move, edit }, CategoryDefinitions.Defaults.Select(category => category.DisplayName));
                Assert.Equal("Supprimer", CategoryDefinitions.Defaults[0].Name);
                var custom = CategoryDefinitions.Defaults[0] with { Name = "Fichier" };
                Assert.Equal("Fichier", custom.DisplayName);
                Assert.Contains("00:01:00", UiText.Format($"Temps écoulé : {TimeSpan.FromMinutes(1):hh\\:mm\\:ss}"));
                preferences.Close();
                window.Close();
            }
            finally
            {
                UiText.Initialize("fr");
                CultureInfo.DefaultThreadCurrentUICulture = previous;
            }
            return Task.CompletedTask;
        });
}
