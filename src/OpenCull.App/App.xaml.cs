using System.Windows;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace OpenCull.App;

public partial class App : Application
{
    private ServiceProvider? _services;

    // Load the language before InitializeComponent resolves shared XAML resources.
    public App() => UiText.Initialize(LanguageSettings.Read());

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settingsFolder = UserDataPaths.SettingsDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        SettingsRecovery.Shortcuts(Path.Combine(settingsFolder, "shortcuts.json"));
        var categories = SettingsRecovery.Categories(Path.Combine(settingsFolder, "settings.json"));
        _services = new ServiceCollection()
            .AddLogging(builder => builder.AddDebug().SetMinimumLevel(LogLevel.Information))
            .AddSingleton<IJpegInspector, WpfJpegInspector>()
            .AddSingleton<InventoryService>()
            .AddSingleton(_ => new JpegDisplayService())
            .AddSingleton(categories)
            .AddSingleton<MainWindow>()
            .BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });

        _services.GetRequiredService<ILogger<App>>().LogInformation("OpenCull starting");
        MainWindow = _services.GetRequiredService<MainWindow>();
        var smokeTest = e.Args.SequenceEqual(["--smoke-test"], StringComparer.Ordinal);
        if (smokeTest)
        {
            _ = RuntimeDiagnostics.SqliteVersion();
            MainWindow.ShowActivated = false;
            MainWindow.ShowInTaskbar = false;
            MainWindow.WindowState = WindowState.Minimized;
        }
        MainWindow.Show();
        if (smokeTest)
        {
            // Exercise published WPF resources and native dependency loading without opening a project.
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => Shutdown(0));
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.GetRequiredService<ILogger<App>>().LogInformation("OpenCull stopping");
        _services?.Dispose();
        base.OnExit(e);
    }
}
