using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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
public sealed class DisplayCompatibilityTests
{
    [Fact]
    public async Task AuditLogicalWorkAreasWithoutChangingWindowsDisplaySettings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenCullDisplay-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var reports = new List<object>();
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var main = new MainWindow(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance, RegressionData.Preferences());
                Prepare(main);
                try
                {
                    for (var index = 0; index < 3; index++)
                    {
                        PhotoBrowserTests.CreateJpeg(Path.Combine(folder, $"{index}.jpg"), index == 1 ? 16 : 32, 24);
                    }
                    main.Show();
                    var project = Path.Combine(folder, "display.ocproj");
                    await main.CreateProjectAsync(folder, project);
                    var grid = (ListBox)main.FindName("PhotoGrid");
                    grid.SelectedItems.Add(grid.Items[1]);
                    await main.MergeSelectedGroupsAsync();
                    grid.SelectedIndex = 0;
                    await main.FlushSavesAsync();

                    // These are logical-work-area simulations, not changes to monitor DPI or resolution.
                    foreach (var resolution in new[] { (1366, 768), (1920, 1080), (2560, 1440), (3840, 2160) })
                    {
                        foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
                        {
                            var width = resolution.Item1 / scale;
                            var height = resolution.Item2 / scale - 48; // Explicit taskbar allowance in DIPs.
                            main.Width = width;
                            main.Height = height;
                            main.UpdateLayout();
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            var fits = main.ActualWidth <= width + 1 && main.ActualHeight <= height + 1;
                            Assert.Equal(width >= main.MinWidth && height >= main.MinHeight, fits);
                            var outside = Outside(main, ["ValidationButton", "MainMenu", "ToggleGallery", "ToggleDetails", "FitButton", "NativeButton", "PhotoSurface", "KeepOnlyButton"]);
                            if (fits) { Assert.Empty(outside); }
                            reports.Add(new
                            {
                                Resolution = $"{resolution.Item1}x{resolution.Item2}",
                                ScalePercent = scale * 100,
                                AvailableWidthDip = width,
                                AvailableHeightDip = height,
                                ActualWidthDip = main.ActualWidth,
                                ActualHeightDip = main.ActualHeight,
                                FitsWorkArea = fits,
                                ControlsOutsideContent = outside,
                            });
                            if (resolution == (1920, 1080) && scale == 1.5) { WorkflowWindowTests.Capture(main, "display-1080p-150-logical"); }
                        }
                    }

                    await main.CloseProjectAsync();
                    using var store = await SqliteSessionStore.OpenAsync(project);
                    var validation = new ValidationWindow(store);
                    Prepare(validation);
                    try
                    {
                        validation.Show();
                        await validation.InitializeAsync();
                        validation.Width = 1280;
                        validation.Height = 672;
                        validation.UpdateLayout();
                        reports.Add(new
                        {
                            Dialog = "Validation",
                            AvailableWidthDip = 1280,
                            AvailableHeightDip = 672,
                            ActualWidthDip = validation.ActualWidth,
                            ActualHeightDip = validation.ActualHeight,
                            FitsWorkArea = validation.ActualHeight <= 672,
                            ControlsOutsideContent = Outside(validation, ["ExecuteButton", "WorkProgress", "FinishButton"]),
                            OperationsHeightDip = ((DataGrid)validation.FindName("OperationsGrid")).ActualHeight,
                        });
                    }
                    finally { await CloseAsync(validation); }
                    var document = await store.ReadAsync();
                    var rename = new RenameWindow(store, document, document.Entries.First(entry => entry.Photo is not null).Photo!.JpegPath);
                    Prepare(rename);
                    try
                    {
                        rename.Width = 640;
                        rename.Height = 400;
                        rename.Show();
                        rename.UpdateLayout();
                        reports.Add(new { Dialog = "Rename", ActualWidthDip = rename.ActualWidth, ActualHeightDip = rename.ActualHeight });
                    }
                    finally { await CloseAsync(rename); }
                }
                finally { await CloseAsync(main); }
            }).WaitAsync(TimeSpan.FromSeconds(45));

            var directory = Path.Combine(AppContext.BaseDirectory, "Compatibility");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "display-audit.json"), JsonSerializer.Serialize(new
            {
                Method = "WPF logical-work-area layout audit; monitor settings unchanged; not native DPI qualification",
                TaskbarAllowanceDip = 48,
                NativeMonitors = Native.Monitors(),
                ApplicationManifest = Native.Manifest(Path.Combine(AppContext.BaseDirectory, "..", "..", "OpenCull.App", "release", "OpenCull.exe")),
                Cases = reports,
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static string[] Outside(Window window, string[] names)
    {
        var root = (FrameworkElement)window.Content;
        return names.Where(name =>
        {
            var element = (FrameworkElement)window.FindName(name);
            if (!element.IsVisible) { return false; }
            var point = element.TranslatePoint(new Point(), root);
            return point.X < -1 || point.Y < -1 || point.X + element.ActualWidth > root.ActualWidth + 1 || point.Y + element.ActualHeight > root.ActualHeight + 1;
        }).ToArray();
    }

    private static void Prepare(Window window)
    {
        window.WindowState = WindowState.Normal;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -30000;
        window.ShowActivated = window.ShowInTaskbar = false;
    }

    private static async Task CloseAsync(Window window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public Rect Bounds, Work; public int Flags; }
        private delegate bool Callback(nint monitor, nint hdc, nint rect, nint data);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, Callback callback, nint data);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadLibraryEx(string path, nint file, uint flags);
        [DllImport("kernel32.dll")] private static extern nint FindResource(nint module, nint name, nint type);
        [DllImport("kernel32.dll")] private static extern nint LoadResource(nint module, nint resource);
        [DllImport("kernel32.dll")] private static extern nint LockResource(nint resource);
        [DllImport("kernel32.dll")] private static extern uint SizeofResource(nint module, nint resource);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(nint module);

        internal static string[] Monitors()
        {
            var output = new List<string>();
            var previous = SetThreadDpiAwarenessContext(-4);
            try
            {
                EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
                {
                    var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                    if (!GetMonitorInfo(monitor, ref info)) { throw new InvalidOperationException("Cannot inspect monitor"); }
                    var result = GetDpiForMonitor(monitor, 0, out var x, out var y);
                    output.Add($"Bounds={info.Bounds.Left},{info.Bounds.Top},{info.Bounds.Right},{info.Bounds.Bottom}; Work={info.Work.Left},{info.Work.Top},{info.Work.Right},{info.Work.Bottom}; DPI={x},{y}; HRESULT={result}");
                    return true;
                }, 0);
            }
            finally { if (previous != 0) { SetThreadDpiAwarenessContext(previous); } }
            return output.ToArray();
        }

        internal static string Manifest(string path)
        {
            var module = LoadLibraryEx(path, 0, 2);
            if (module == 0) { return "Application executable unavailable"; }
            try
            {
                var resource = FindResource(module, 1, 24);
                if (resource == 0) { return "No manifest resource 1"; }
                var bytes = new byte[SizeofResource(module, resource)];
                Marshal.Copy(LockResource(LoadResource(module, resource)), bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally { FreeLibrary(module); }
        }
    }
}
