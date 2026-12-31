using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class BrandingCompatibilityTests
{
    [Fact]
    public void ExistingSettingsRemainInPlaceAndNewProfilesUseOpenCull()
    {
        var root = Path.Combine(Path.GetTempPath(), "OpenCullBranding-" + Guid.NewGuid());
        var legacy = Path.Combine(root, "Culling");
        var current = Path.Combine(root, "OpenCull");
        Directory.CreateDirectory(legacy);
        try
        {
            Assert.Equal(current, UserDataPaths.SettingsDirectory(root));
            File.WriteAllText(Path.Combine(legacy, "settings.json"), "existing category definitions");
            File.WriteAllText(Path.Combine(legacy, "shortcuts.json"), "existing keyboard shortcuts");
            Assert.Equal(legacy, UserDataPaths.SettingsDirectory(root));
            Assert.False(Directory.Exists(current));
            Assert.Equal("existing category definitions", File.ReadAllText(Path.Combine(legacy, "settings.json")));
            Directory.CreateDirectory(current);
            File.WriteAllText(Path.Combine(current, "settings.json"), "new profile");
            Assert.Equal(current, UserDataPaths.SettingsDirectory(root));
            Assert.Equal("existing keyboard shortcuts", File.ReadAllText(Path.Combine(legacy, "shortcuts.json")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RenamedAssemblyLoadsIconsAndStudioResources()
    {
        await PhotoBrowserTests.OnDispatcherAsync(() =>
        {
            var window = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences())
            { WindowState = WindowState.Normal, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                window.Show(); window.UpdateLayout();
                Assert.Equal("OpenCull", typeof(MainWindow).Assembly.GetName().Name);
                Assert.Contains("OpenCull", window.Title);
                Assert.Equal("1.4.2", typeof(MainWindow).Assembly.GetName().Version?.ToString(3));
                Assert.NotNull(window.Icon);
                var icon = BitmapFrame.Create(new Uri("pack://application:,,,/OpenCull;component/Assets/OpenCull.ico"));
                Assert.True(icon.PixelWidth >= 16);
                var preferences = new PreferencesWindow(CategoryDefinitions.Defaults, (_, _) => Task.CompletedTask, true);
                Assert.NotNull(preferences.Icon);
                preferences.Close();
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });
    }
}
