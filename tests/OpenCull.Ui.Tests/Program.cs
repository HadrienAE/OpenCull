using System.Windows.Automation;
using System.IO;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCull.App;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SetActiveWindow(nint window);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--check-raf", var folder]) { CheckRafAsync(folder).GetAwaiter().GetResult(); return 0; }
        if (args is ["--benchmark-import"]) { BenchmarkImport().GetAwaiter().GetResult(); return 0; }
        if (args is ["--interrupt-test", var directory])
        {
            // Leave an unfinished SQLite transaction in a new private copy, never the source.
            var draft = Path.Combine(directory, "Draft.ocproj");
            File.Copy(Path.Combine(directory, "fixture.ocproj"), draft);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = draft }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA cache_size=2; BEGIN IMMEDIATE; UPDATE inventory SET rating=1; CREATE TABLE pending AS SELECT randomblob(131072);";
            command.ExecuteNonQuery();
            Environment.Exit(23);
        }
        if (args is ["--viewer-gestures"])
        {
            var viewer = new PhotoViewer();
            viewer.Measure(new Size(400, 300));
            viewer.Arrange(new Rect(0, 0, 400, 300));
            viewer.SetImage(BitmapSource.Create(320, 240, 96, 96, PixelFormats.Bgr24, null,
                new byte[320 * 240 * 3], 960), 320, 240, false);
            ExerciseViewerGestures(viewer);
            return 0;
        }
        // A single measure must realize cells even without a subsequent scroll or arrange.
        var library = new ListBox { ItemsSource = Enumerable.Range(0, 80).ToArray() };
        library.Template = new ControlTemplate(typeof(ListBox)) { VisualTree = new FrameworkElementFactory(typeof(ItemsPresenter)) };
        var viewport = new Size(360, 500);
        library.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingThumbnailPanel)));
        library.Measure(viewport);
        Check(Descendants<VirtualizingThumbnailPanel>(library).Single().Children.Count > 0,
            "A new grid realizes tiles on the first measure");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenCull;component/Themes/Studio.xaml", UriKind.Relative) });
        app.DispatcherUnhandledException += (_, e) => { Console.Error.WriteLine(e.Exception); e.Handled = true; app.Shutdown(1); };
        app.Startup += async (_, _) =>
        {
            var temp = Directory.CreateTempSubdirectory("OpenCull-UI-");
            try
            {
                if (args is ["--check-folders", .. var folders]) { await CheckFolderPreviews(folders); }
                else { await Exercise(temp); }
                Console.WriteLine("UI checks passed");
                app.Shutdown();
            }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
            finally { try { temp.Delete(true); } catch (IOException) { } }
        };
        return app.Run();
    }

    private static void ExerciseViewerGestures(PhotoViewer viewer)
    {
        var center = new Point(viewer.ActualWidth / 2, viewer.ActualHeight / 2);
        viewer.BeginGesture(center);
        viewer.EndGesture(center);
        Check(Math.Abs(viewer.Viewport.RelativeZoom - 2) < 0.00001, "Single click zooms a small photo to 200%");
        var previousX = viewer.Viewport.CenterX;
        var movedPointer = center + new Vector(25, 0);
        viewer.BeginGesture(center);
        viewer.MoveGesture(movedPointer);
        viewer.EndGesture(movedPointer);
        Check(viewer.Viewport.CenterX < previousX && viewer.Viewport.RelativeZoom > 1, "Drag pans without toggling zoom");
        viewer.BeginGesture(center);
        viewer.EndGesture(center);
        Check(viewer.Viewport.IsFitMode, "Second click restores fit");
        viewer.BeginGesture(center);
        viewer.MoveGesture(movedPointer);
        viewer.EndGesture(center);
        Check(viewer.Viewport.IsFitMode, "Returning to the press point after dragging does not zoom");
        var largeViewer = new PhotoViewer();
        largeViewer.Measure(new Size(400, 300));
        largeViewer.Arrange(new Rect(0, 0, 400, 300));
        largeViewer.SetImage(viewer.Source!, 4000, 3000, false);
        var detail = new Point(300, 150);
        var zoomInCursor = largeViewer.Cursor;
        largeViewer.BeginGesture(detail);
        largeViewer.EndGesture(detail);
        var zoomed = largeViewer.Viewport;
        Check(largeViewer.Cursor != zoomInCursor, "Zoom changes the magnifier");
        Check(Math.Abs(zoomed.RelativeZoom - 2) < 0.00001 && Math.Abs((detail.X - zoomed.Bounds.X) / zoomed.Bounds.Width - 0.75) < 0.001,
            "Click zooms a large photo to 200% at the pointer");
        largeViewer.BeginGesture(detail);
        largeViewer.EndGesture(detail);
        Check(zoomed.IsFitMode && zoomed.RelativeZoom == 1, "Second click restores 100% on a large photo");
        largeViewer.ZoomTo(1.5);
        largeViewer.BeginGesture(detail);
        largeViewer.EndGesture(detail);
        Check(zoomed.IsFitMode, "Click also resets manual zoom");
        Check(largeViewer.Cursor == zoomInCursor, "Fit restores the zoom-in cursor");
        largeViewer.BeginGesture(new Point(300, 225));
        largeViewer.MoveGesture(new Point(100, 75));
        largeViewer.EndGesture(new Point(100, 75));
        Check(Math.Abs(zoomed.RelativeZoom - 2) < 0.001, "Reverse drag enlarges the selected region");
        largeViewer.BeginGesture(new Point(100, 75), shift: true);
        largeViewer.MoveGesture(new Point(300, 225));
        largeViewer.EndGesture(new Point(300, 225));
        Check(Math.Abs(zoomed.RelativeZoom - 4) < 0.001, "Shift drag zooms into an enlarged photo");
        var rgb = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr24, null, new byte[] { 0, 0, 255, 255, 0, 0 }, 6);
        var bins = PhotoHistogram.Count(rgb, default);
        Check(bins[0][255] == 1 && bins[1][0] == 2 && bins[2][255] == 1 &&
            bins[3][54] == 1 && bins[3][19] == 1, "JPEG histogram separates RGB and luminance");
        var histogram = new PhotoHistogram();
        var pixels = new byte[10 * 5 * 3];
        for (int row = 0; row < 5; row++) { Array.Fill(pixels, (byte)255, row * 30 + 15, 15); }
        largeViewer.SetImage(BitmapSource.Create(10, 5, 96, 96, PixelFormats.Bgr24, null, pixels, 30), 1000, 500, false);
        histogram.Track(largeViewer, new Point(202, 150));
        Check(histogram.Marker == 153, "Five-pixel square averages three white and two black columns");
        histogram.Track(largeViewer, new Point(399, 249));
        Check(histogram.Marker == 255, "Edge samples exclude the canvas");
        histogram.Track(largeViewer, new Point(200, 30));
        Check(histogram.Marker is null, "Letterbox margins hide the histogram marker");
        largeViewer.ZoomRelativeTo(2);
        largeViewer.PanBy(new Vector(200, 0));
        histogram.Track(largeViewer, new Point(202, 150));
        Check(histogram.Marker == 0, "Hover maps through zoom and pan to decoded pixels");
        histogram.Track(largeViewer, null);
        Check(histogram.Marker is null, "Leaving the photo clears the marker");
    }

    private static void Check(bool success, string message)
    {
        if (!success) { throw new InvalidOperationException(message); }
        Console.WriteLine(message);
    }

    private static async Task Until(Func<bool> done, string message)
    {
        for (int i = 0; i < 150 && !done(); i++) { await Task.Delay(100); }
        Check(done(), message);
    }

    private static bool HasThemedCaption(Window window)
    {
        var buttons = Descendants<CaptionButtons>(window).Single();
        return System.Windows.Shell.WindowChrome.GetWindowChrome(window) is { CaptionHeight: > 0 }
            && window.Template.FindName("TitleBar", window) is Border bar && bar.Background == window.FindResource("Panel")
            && buttons.CloseButton.IsVisible && buttons.MaximizeButton.IsVisible == (window.ResizeMode == ResizeMode.CanResize)
            && buttons.MinimizeButton.IsVisible == (window.ResizeMode != ResizeMode.NoResize);
    }

    private static void Snapshot(FrameworkElement element, string name)
    {
        if (Environment.GetEnvironmentVariable("OPENCULL_UI_PREVIEWS") is not { } dir) { return; }
        Directory.CreateDirectory(dir);
        var image = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(dir, name + ".png"));
        png.Save(output);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) { yield return match; }
            foreach (var nested in Descendants<T>(child)) { yield return nested; }
        }
    }

    private static async Task ConfirmFormats(MainWindow owner)
    {
        ThemedWindow? Dialog() => owner.OwnedWindows.OfType<ThemedWindow>().FirstOrDefault(d => d.Title == "Formats à importer");
        await Until(() => Dialog() != null, "Mixed imports require a format choice");
        var dialog = Dialog()!;
        Check(Descendants<ComboBox>(dialog).Single().Items.Count == 4, "Four format choices");
        Snapshot(dialog, "formats");
        Descendants<Button>(dialog).Single(b => b.Content as string == "Confirmer").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class NoRemoval : IPhotoRemoval
    {
        public Task<string> RemoveAsync(PlannedFile file, CancellationToken token) => throw new InvalidOperationException();
    }

    // Minimal uncompressed 16-bit RGGB DNG, without any embedded JPEG.
    private static void WriteDng(string path, int width = 256, int height = 192, int seed = 0)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(0x002a4949); writer.Write(8);
        writer.Write((ushort)18);
        void Tag(ushort id, ushort type, int count, int value)
        { writer.Write(id); writer.Write(type); writer.Write(count); writer.Write(value); }
        Tag(254,4,1,0); Tag(256,4,1,width); Tag(257,4,1,height); Tag(258,3,1,16);
        Tag(259,3,1,1); Tag(262,3,1,32803); Tag(273,4,1,512); Tag(277,3,1,1);
        Tag(278,4,1,height); Tag(279,4,1,width*height*2); Tag(284,3,1,1);
        Tag(33421,3,2,0x00020002); Tag(33422,1,4,0x02010100);
        Tag(50706,1,4,0x401); Tag(50708,2,9,240); Tag(50717,4,1,65535);
        Tag(50721,10,9,256); Tag(50778,3,1,21);
        writer.Write(0);
        writer.BaseStream.Position = 240; writer.Write("OpenCull\0"u8);
        writer.BaseStream.Position = 256;
        for (var i = 0; i < 9; i++) { writer.Write(i % 4 == 0 ? 1 : 0); writer.Write(1); }
        writer.BaseStream.Position = 512;
        for (var i = 0; i < width * height; i++) { writer.Write((ushort)((i % 256) * 240 + seed)); }
    }

    private static async Task CheckFolderPreviews(string[] folders)
    {
        var editor = new FolderEditor([], true, new JpegDisplayService(), InventoryOptions.DefaultRawExtensions);
        var host = new Window { Content = editor, Width = 1260, Height = 700, ShowActivated = false };
        host.Show();
        try
        {
            foreach (var folder in folders)
            {
                var clock = Stopwatch.StartNew();
                editor.AddFolders([folder]);
                await Until(() => editor.PreviewList.Items.Count > 0, "Files detected");
                await Until(() =>
                {
                    var cells = Descendants<ThumbnailView>(editor.PreviewList).Where(c => c.IsVisible).ToArray();
                    return cells.Length > 0 && cells.All(c => Descendants<Image>(c).Any(image => image.Source != null));
                }, "All visible import thumbnails have pixels");
                Console.WriteLine($"{editor.PreviewStatus.Text}: {clock.ElapsedMilliseconds} ms");
            }
        }
        finally { host.Close(); }
    }

    // Read-only diagnostic for real camera files. Never create a project or write into the source.
    private static async Task CheckRafAsync(string folder)
    {
        var paths = Directory.GetFiles(folder, "*.raf");
        var loader = new JpegDisplayService();
        var clock = Stopwatch.StartNew();
        var images = await Task.WhenAll(paths.Select(path => loader.LoadAsync(path, 192)));
        Check(images.Length > 0 && images.All(image => image.Bitmap.PixelWidth > 0 && image.Bitmap.PixelHeight > 0),
            $"{images.Length} RAF thumbnails in {clock.ElapsedMilliseconds} ms");
        clock.Restart();
        var inventory = new InventoryService(new WpfJpegInspector());
        var scan = await inventory.ScanAsync(folder, new(false, [".raf"]), mode: ImportMode.Raw);
        Check(scan.Entries.Count == paths.Length && scan.Entries.All(e => e.Feature != null && e.Photo?.IsRawOnly == true),
            $"Inventory and grouping features in {clock.ElapsedMilliseconds} ms");
        var full = await loader.LoadAsync(paths[0], 0);
        Console.WriteLine($"Native preview: {full.Bitmap.PixelWidth} x {full.Bitmap.PixelHeight}");
    }

    private static async Task BenchmarkImport()
    {
        var root = Directory.CreateTempSubdirectory("OpenCull-speed-");
        try
        {
            var jpeg = root.CreateSubdirectory("JPEG");
            var raw = root.CreateSubdirectory("RAW");
            const int width = 4000, height = 3000;
            var pixels = new byte[width * height * 3];
            for (var index = 0; index < 24; index++)
            {
                if (index % 6 == 0) { new Random(index).NextBytes(pixels); }
                pixels.AsSpan(index * 30000, 30000).Fill(64);
                var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
                encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96,
                    PixelFormats.Bgr24, null, pixels, width * 3)));
                using var output = File.Create(Path.Combine(jpeg.FullName, $"{index:D2}.jpg"));
                encoder.Save(output);
            }
            for (var index = 0; index < 4; index++)
            { WriteDng(Path.Combine(raw.FullName, $"{index:D2}.dng"), 2048, 1536, index); }

            foreach (var dir in new[] { jpeg, raw })
            {
                var inventory = new InventoryService(new WpfJpegInspector());
                var loader = new JpegDisplayService();
                var reader = new GroupingFeatureReader(loader);
                var timer = Stopwatch.StartNew();
                var scan = await inventory.ScanAsync(dir.FullName, new(false, InventoryOptions.DefaultRawExtensions),
                    mode: dir == jpeg ? ImportMode.Jpeg : ImportMode.Raw);
                var inventoryMs = timer.ElapsedMilliseconds;
                var paths = scan.Entries.Select(e => e.Photo!.JpegPath).ToArray();
                var features = await reader.ReadEntriesAsync(scan.Entries);
                var readMs = timer.ElapsedMilliseconds;
                var groups = new PhotoGrouping().Analyze(features.Features, level: GroupingLevel.VeryHigh);
                var groupMs = timer.ElapsedMilliseconds;
                loader.Clear();
                var repeat = await reader.ReadEntriesAsync(scan.Entries);
                var repeatMs = timer.ElapsedMilliseconds;
                var refresh = await inventory.ScanAsync(dir.FullName, new(false, InventoryOptions.DefaultRawExtensions),
                    mode: dir == jpeg ? ImportMode.Jpeg : ImportMode.Raw);
                var refreshMs = timer.ElapsedMilliseconds - repeatMs;
                Check(refresh.Entries.All(entry => entry.Feature?.Path == entry.Photo!.JpegPath), "Refresh preserves feature identity");
                var reference = await reader.ReadManyAsync(paths);
                for (var i = 0; i < paths.Length; i++)
                {
                    var a = features.Features[i];
                    var b = reference.Features[i];
                    if (a.Path != b.Path || a.CapturedAt != b.CapturedAt || a.DifferenceHash != b.DifferenceHash
                        || a.AspectRatio != b.AspectRatio || !a.Histogram.SequenceEqual(b.Histogram) || !a.Spatial.SequenceEqual(b.Spatial))
                    { throw new InvalidOperationException($"Changed feature at {i}"); }
                }
                Check(features.Warnings == 0 && repeat.Warnings == 0 && paths.Length == (dir == jpeg ? 24 : 4), "Benchmark input");
                Console.WriteLine($"{dir.Name}: inventory {inventoryMs}, features {readMs-inventoryMs}, grouping {groupMs-readMs}, total {groupMs}, repeat {repeatMs-groupMs}, refresh {refreshMs} ms. Groups {string.Join(",", groups.Select(g => g.Members.Count))}");
            }
        }
        finally { root.Delete(true); }
    }

    private sealed class PausedInspector : IJpegInspector
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public JpegInfo Inspect(string path, CancellationToken token = default)
        {
            Started.TrySetResult();
            try
            {
                Release.Task.Wait(TimeSpan.FromSeconds(10));
                return new JpegInfo(320, 240);
            }
            finally { Finished.TrySetResult(); }
        }
    }

    private static async Task CheckCancellation(DirectoryInfo temp, string folder)
    {
        var inspector = new PausedInspector();
        var window = new MainWindow(new InventoryService(inspector), new JpegDisplayService(), NullLogger<MainWindow>.Instance)
            { ShowActivated = false, WindowState = WindowState.Normal };
        window.Show();
        try
        {
            var target = Path.Combine(temp.FullName, "cancelled.ocproj");
            var creation = window.CreateProjectAsync(folder, target);
            await inspector.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(window.LibraryLoadingCancel.IsEnabled, "Cancel is enabled during inspection");
            window.LibraryLoadingCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await creation.WaitAsync(TimeSpan.FromSeconds(2));
            Check(!File.Exists(target) && !inspector.Finished.Task.IsCompleted, "Cancel returns before native decoding and creates no project");
        }
        finally
        {
            inspector.Release.TrySetResult();
            window.Close();
        }
        await inspector.Finished.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private static async Task ExerciseFormats(DirectoryInfo temp, string sample)
    {
        var folder = temp.CreateSubdirectory("Formats").FullName;
        var jpeg = Path.Combine(folder, "One.jpg");
        var raw = Path.Combine(folder, "Two.dng");
        File.Copy(sample, jpeg);
        WriteDng(raw);
        Check(FormatSummary.Count([jpeg]).Automatic == ImportMode.Jpeg && FormatSummary.Count([raw]).Automatic == ImportMode.Raw
            && FormatSummary.Count([jpeg, raw]).Automatic == null
            && FormatSummary.Count([jpeg, Path.ChangeExtension(jpeg, ".raf")]).Automatic == ImportMode.Pairs, "Format detection verifies stems");
        var loader = new JpegDisplayService();
        foreach (var file in new[] { jpeg, raw })
        {
            var single = temp.CreateSubdirectory("Only" + Path.GetExtension(file)).FullName;
            File.Copy(file, Path.Combine(single, Path.GetFileName(file)));
            var editor = new FolderEditor([], true, loader, InventoryOptions.DefaultRawExtensions);
            var host = new Window { Content = editor, Width = 820, Height = 480 };
            host.Show();
            editor.AddFolders([single]);
            await Until(() => editor.PreviewList.Items.Count == 1, "Single-format preview");
            Check(await editor.ResolveFormatsAsync() && editor.Folders.Single().Mode == (file == jpeg ? ImportMode.Jpeg : ImportMode.Raw),
                "Single-format folder needs no confirmation");
            host.Close();
        }
        var rafFolder = temp.CreateSubdirectory("Fujifilm").FullName;
        var raf = Path.Combine(rafFolder, "Preview.raf");
        var jpegBytes = File.ReadAllBytes(jpeg);
        var header = new byte[148];
        "FUJIFILMCCD-RAW "u8.CopyTo(header);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(84), header.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(88), jpegBytes.Length);
        File.WriteAllBytes(raf, [.. header, .. jpegBytes, 0, 0]);
        var thumbnail = await loader.LoadAsync(raf, 192);
        var rafScan = await new InventoryService(new WpfJpegInspector()).ScanAsync(rafFolder,
            new(false, [".raf"]), mode: ImportMode.Raw);
        Check(thumbnail.Bitmap.PixelWidth == 192 && rafScan.Entries.Single().Feature != null,
            "RAF thumbnails and inventory use the embedded JPEG without a sensor payload");
        var rawLoader = new JpegDisplayService();
        var preview = await rawLoader.LoadAsync(raw, 96);
        var beforeZoom = rawLoader.CachedBytes;
        var native = await rawLoader.LoadAsync(raw, 0);
        Check(rawLoader.CachedBytes - beforeZoom == native.Bitmap.PixelWidth * native.Bitmap.PixelHeight * 8L,
            "Native zoom reuses the developed RAW within the bitmap cache budget");
        rawLoader.Clear();
        Check(rawLoader.CachedBytes == 0 && rawLoader.CachedCount == 0, "Clearing previews releases the RAW cache");
        Check(preview.Bitmap.PixelWidth == 96 && preview.Bitmap.PixelHeight == 72, "Standalone DNG preview decoded by LibRaw");
        var inventory = new InventoryService(new WpfJpegInspector());
        var empty = new SessionDocument(folder, new(false, InventoryOptions.DefaultRawExtensions), [], 0, null, false) { Folders = [] };
        foreach (var mode in new[] { ImportMode.Raw, ImportMode.Jpeg, ImportMode.Mixed })
        {
            var doc = await FolderInventory.UpdateAsync(inventory, empty, [new(folder, false, Mode: mode)], false, default);
            Check(doc.Entries.Count == (mode == ImportMode.Mixed ? 2 : 1) && doc.Entries.All(e => e.Photo != null && e.Status is "RAW seul" or "JPEG seul"),
                $"Standalone inventory {mode}: {string.Join(", ", doc.Entries.Select(e => e.Details))}");
            var analysisLoader = new JpegDisplayService();
            var reader = new GroupingFeatureReader(analysisLoader, inventory);
            var analysis = await reader.ReadEntriesAsync(doc.Entries);
            Check(analysis.Warnings == 0 && analysisLoader.CachedCount == 0
                && analysis.Features.All(f => f.Histogram.Length == 24), "Import already provides grouping measurements");
            var editor = new CategoryEditor(CategoryDefinitions.Defaults, true, true, doc.Folders.Available());
            Check(editor.Definitions.All(c => ((c.Move | c.Delete) & ~doc.Folders.Available()) == 0),
                "Category actions only target available formats");
            var target = Path.Combine(temp.FullName, "Output" + mode);
            var categories = CategoryDefinitions.Defaults.Select(c => c with { Destination = target }).ToArray();
            using var store = await SqliteSessionStore.CreateAsync(Path.Combine(temp.FullName, mode + ".ocproj"), doc);
            foreach (var entry in doc.Entries) { await store.SaveDecisionAsync(entry.Photo!.JpegPath, entry.Photo.IsRawOnly ? PhotoCategory.GoodToEdit : PhotoCategory.JpegOnly, 4); }
            doc = await store.ReadAsync();
            Check(doc.Folders.Single().Mode == mode, "Format persisted");
            var batch = await new ValidationPlanner().PlanCategoriesAsync(doc, categories, keepOriginals: true);
            Check(batch.Files.Count == doc.Entries.Count, "Standalone copy plan " + string.Join(", ", batch.Issues));
            await new ValidationExecutor(store, new NoRemoval()).ExecuteAsync(batch, doc, true);
            Check(File.Exists(raw) && File.Exists(jpeg) && (await store.ReadAsync()).Entries.All(e =>
                e.Photo?.Rating == 4 && Path.GetDirectoryName(e.Photo.JpegPath) == target && File.Exists(e.Photo.JpegPath)), "Standalone export keeps originals and relinks catalog");
        }
    }

    private static async Task ExerciseExport(DirectoryInfo temp, string sample)
    {
        var folder = temp.CreateSubdirectory("ExportSources").FullName;
        var target = Path.Combine(folder, "Export");
        foreach (var stem in new[] { "IMG23", "IMG24" })
        {
            File.Copy(sample, Path.Combine(folder, stem + ".jpg"));
            File.WriteAllText(Path.Combine(folder, stem + ".raf"), "raw");
        }
        var doc = new SessionDocument(folder, new(false, InventoryOptions.DefaultRawExtensions), [], 0, null, false) { Folders = [] };
        doc = await FolderInventory.UpdateAsync(new InventoryService(new WpfJpegInspector()), doc, [new(folder, false)], false, default);
        var categories = CategoryDefinitions.Defaults.Select(c => c.Name == "À retoucher"
            ? c with { Move = PhotoFiles.Pair, Delete = PhotoFiles.None, Destination = target }
            : c with { Destination = target }).ToArray();
        using var store = await SqliteSessionStore.CreateAsync(Path.Combine(temp.FullName, "export.ocproj"), doc);
        var first = Path.Combine(folder, "IMG23.jpg");
        var second = Path.Combine(folder, "IMG24.jpg");
        await store.SaveDecisionAsync(first, PhotoCategory.GoodToEdit, 4);
        await store.SaveDecisionAsync(second, PhotoCategory.Unclassified, 3);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task<ValidationWindow> Preview(bool keep)
        {
            var dialog = new ValidationWindow(store, categories, keep) { Width = 900, Height = 600, ShowActivated = false };
            dialog.Show();
            await dialog.InitializeAsync();
            await Task.Delay(150);
            return dialog;
        }
        var collision = Path.Combine(target, "IMG23.jpg");
        Directory.CreateDirectory(target);
        File.WriteAllText(collision, "existing");
        var blocked = await Preview(true);
        Check(blocked.IssuesList.Items.Cast<ValidationWindow.IssueRow>().Any(item => item.Blocking &&
            (item.FullPath == collision || item.Details.Contains(collision) || item.Reason.Contains(collision))),
            "Collision lists the exact destination");
        Check(blocked.ErrorsButton.IsVisible && !blocked.ExecuteButton.IsEnabled, "Blocking errors replace validation with error details");
        await blocked.ExecuteAsync();
        Check(!blocked.Confirmation.IsVisible && await store.ReadValidationAsync() == null, "Blocked export cannot start");
        Check(File.ReadAllText(collision) == "existing", "Preview preserves the existing file");
        blocked.Close();
        File.Delete(collision);
        var window = await Preview(false);
        Check(!window.CategoryRulesPanel.IsExpanded && window.ModeTitle.Text.Contains("NON CONSERVÉS"), "Export mode and collapsed rules");
        Check(window.StateColumn.Visibility == Visibility.Collapsed, "Progress column hidden before export");
        bool PathVisible(string text) => Descendants<TextBlock>(window.OperationsGrid).Any(cell => cell.Text == text);
        var compact = Path.Combine("ExportSources", "Export", "IMG23.jpg");
        Check(window.FullPaths.IsChecked == false && PathVisible("IMG23.jpg") && PathVisible(compact),
            "Compact paths by default");
        foreach (var name in new[] { "IMG23.jpg", "IMG23.raf" })
        {
            var source = Descendants<ContentPresenter>(window.OperationsGrid).Single(p =>
                p.Content is ValidationWindow.FileLabel label && label.FullPath == Path.Combine(folder, name));
            var tip = (ToolTip)source.ToolTip;
            tip.PlacementTarget = source;
            tip.IsOpen = true;
            await Until(() => Descendants<ThumbnailView>(tip).Any(view => view.JpegPath == first &&
                Descendants<Image>(view).Any(image => image.Source != null)) &&
                Descendants<TextBlock>(tip).Any(text => text.Text == Path.Combine(folder, name)),
                $"Source tooltip displays the associated photo and full path for {name}");
            tip.IsOpen = false;
        }
        const string src = @"C:\Photos\Session\A.jpg", dest = @"C:\Photos\Session\Export\A.jpg";
        const string other = @"D:\Livraison\A.jpg";
        var paths = new ValidationWindow.ExportPaths([(src, dest), (@"C:\Photos\Session\B.jpg", @"C:\Photos\Session\Best\B.jpg"), (src, other)]);
        static string Display(ValidationWindow.FileLabel label) => label.Stem + label.Extension;
        Check(Display(paths.Labels(src, dest).Destination) == @"Session\Export\A.jpg", "Keep final common folder across destinations");
        Check(Display(paths.Labels(src, other).Source) == src && Display(paths.Labels(src, other).Destination) == other,
            "Cross-drive rows keep absolute paths");
        var siblings = new ValidationWindow.ExportPaths([(src, dest), (@"C:\Photos\Session-2\C.jpg", null)]);
        Check(Display(siblings.Labels(src, dest).Destination) == @"Photos\Session\Export\A.jpg", "Common folder uses whole segments and all photos");
        var planRow = window.OperationsGrid.Items[0];
        window.FullPaths.IsChecked = true;
        await Until(() => PathVisible(first) && PathVisible(collision), "Full source and destination paths");
        window.FullPaths.IsChecked = false;
        await Until(() => PathVisible(compact), "Compact paths restored");
        Check(ReferenceEquals(planRow, window.OperationsGrid.Items[0]), "Display toggle preserves export plan");
        window.CategoryRulesPanel.IsExpanded = true;
        await Task.Delay(100);
        Snapshot((FrameworkElement)window.Content, "export-rules");
        window.CategoryRulesPanel.IsExpanded = false;
        async Task Confirm(string title, bool accept)
        {
            var work = window.ExecuteAsync();
            await Until(() => window.Confirmation.IsVisible && window.ConfirmationTitle.Text == title, title);
            window.UpdateLayout();
            Snapshot((FrameworkElement)window.Content, "export-" + title);
            Click(accept ? window.ConfirmButton : window.DismissButton);
            await work;
        }
        await Confirm("Classement incomplet", false);
        Check(!Directory.EnumerateFiles(target).Any() && await store.ReadValidationAsync() == null, "Cancel leaves files and journal untouched");
        window.Close();
        await store.SaveDecisionAsync(second, PhotoCategory.Rejected, 3);
        window = await Preview(true);
        Check(window.OperationsGrid.Items.Count == 3 && PathVisible("IMG24.jpg") && PathVisible("Retirer de la photothèque")
            && window.ValidationStatus.Text.Contains("2 fichiers à copier"), "Preview names catalogue removals without counting them as copies");
        window.FullPaths.IsChecked = true;
        await Until(() => PathVisible(second), "Full path for catalogue removals");
        Snapshot(window, "export-hidden");
        await Confirm("Prêt à exporter", false);
        Check(window.ConfirmationSummary.Text.Contains("1 photo à retirer de la photothèque"), "Confirmation describes catalogue removal");
        Check(File.Exists(second) && !Directory.EnumerateFiles(target).Any(), "Cancelled catalogue removal leaves files intact");
        window.Close();
        await store.SaveDecisionAsync(second, PhotoCategory.GoodToEdit, 0);
        window = await Preview(true);
        await Confirm("Notes manquantes", false);
        Check(!window.ConfirmationMessage.Text.Contains("catégorie"), "Only missing ratings are mentioned");
        await store.SaveDecisionAsync(second, PhotoCategory.GoodToEdit, 3);
        await window.PreviewAsync();
        await Confirm("Prêt à exporter", true);
        Check(File.Exists(first) && Directory.GetFiles(target).Length == 4 && window.FinishButton.IsVisible, "Confirmed export copies both pairs");
        window.Close();
    }

    private static async Task Exercise(DirectoryInfo temp)
    {
        MainWindow.ProfileDirectory = temp.FullName;
        var folder = temp.CreateSubdirectory("Photos").FullName;
        var file = Path.Combine(temp.FullName, "Essai.ocproj");
        var jpeg = new JpegBitmapEncoder();
        jpeg.Frames.Add(BitmapFrame.Create(BitmapSource.Create(320, 240, 96, 96, PixelFormats.Bgr24, null,
            Enumerable.Repeat((byte)130, 320 * 240 * 3).ToArray(), 960)));
        using (var stream = File.Create(Path.Combine(folder, "A.jpg"))) { jpeg.Save(stream); }
        File.WriteAllText(Path.Combine(folder, "A.raf"), "raw");
        File.WriteAllText(Path.Combine(folder, "B.raf"), "raw");
        await CheckCancellation(temp, folder);
        await ExerciseFormats(temp, Path.Combine(folder, "A.jpg"));
        await ExerciseExport(temp, Path.Combine(folder, "A.jpg"));
        var changed = new[] { "A.jpg", "B.jpg" }.Select(name => new ReplacedPhoto(new LogicalPhoto(name),
            new PhotoDecision(name, PhotoCategory.Rejected, 2, CategoryDefinitions.LegacyId(PhotoCategory.Rejected)))).ToArray();
        var review = new ReplacementWindow(changed, CategoryDefinitions.Defaults);
        review.ContentRendered += (_, _) =>
        {
            CheckBox[] Choices() => Descendants<CheckBox>(review.Photos).ToArray();
            void Press(string title)
            {
                Descendants<Button>(review).Single(button => button.Content as string == title)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                review.UpdateLayout();
            }
            Check(Choices().Length == 2 && Choices().All(box => box.IsChecked == false), "Replacement choices default to reset");
            Press("Tout sélectionner");
            Check(Choices().All(box => box.IsChecked == true), "Keep all decisions");
            Press("Tout désélectionner");
            Check(Choices().All(box => box.IsChecked == false), "Reset all decisions");
            Choices()[0].SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
            Snapshot(review, "changed-photos");
            Press("Confirmer");
        };
        Check(review.ShowDialog() == true && changed[0].Current.Rating == 2 && changed[0].Current.Category == PhotoCategory.Rejected
            && changed[1].Current.Rating == 0 && changed[1].Current.CategoryId == null, "Keep only explicitly selected decisions");
        MainWindow Create() => new(new InventoryService(new WpfJpegInspector()), new JpegDisplayService(), NullLogger<MainWindow>.Instance,
            new CategoryPreferences(new UserCategorySettingsStore(Path.Combine(temp.FullName, "categories.json"))))
        { WindowState = WindowState.Normal, Width = 900, Height = 600, ShowActivated = false };
        var w = Create();
        w.Show();
        await Task.Delay(300);
        void Menu(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MenuItem Theme(AppTheme theme) => w.ThemeMenu.Items.Cast<MenuItem>().Single(item => (AppTheme)item.Tag == theme);
        MenuItem AdvanceMode(AutoAdvance mode) => w.AdvanceMenu.Items.Cast<MenuItem>().Single(item => (AutoAdvance)item.Tag == mode);
        Check(AdvanceMode(AutoAdvance.Off).IsChecked, "Auto-advance defaults to off");
        var helpKey = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(w)!, 0, System.Windows.Input.Key.F1)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        bool helpOpened = false;
        _ = w.Dispatcher.InvokeAsync(() =>
        {
            var help = w.OwnedWindows.OfType<ShortcutHelpWindow>().Single();
            try
            {
                Snapshot(help, "shortcuts-help");
                help.Search.Text = "Ctrl+S";
                Check(Descendants<TextBlock>(help).Any(t => t.Text == "Enregistrer le projet"), "Find a shortcut by key");
                help.Search.Text = "photo suivante";
                Check(Descendants<TextBlock>(help).Any(t => t.Text == "Photo suivante"), "Find a shortcut by command");
                help.Search.Text = "xyz123";
                helpOpened = help.NoMatches.IsVisible;
            }
            finally { help.Close(); }
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        w.RaiseEvent(helpKey);
        Check(helpKey.Handled && helpOpened, "F1 opens searchable help from home");
        Check(w.PreviewArea.Background == w.FindResource("PhotoCanvas"), "Preview defaults to the original dark canvas");
        Check(w.ThemeMenu.Items.Count == 5 && Theme(AppTheme.Argent).IsChecked, "Argent is the default theme");
        Check(w.TitleLogo.Source != null && w.TitleLogo.TranslatePoint(new Point(w.TitleLogo.ActualWidth, 0), w.MainMenu).X <= 0,
            "OpenCull logo precedes the menus");
        Check(!w.ValidationButton.IsVisible && !w.GroupInfo.IsVisible, "Project actions stay hidden on the home screen");
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(w);
        Check(chrome is { CaptionHeight: > 0 } && System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(w.MainMenu)
            && !System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(w.ProjectCaption), "Title bar separates menus from the draggable caption");
        Click(w.WindowButtons.MaximizeButton);
        await Until(() => w.WindowState == WindowState.Maximized && w.WindowButtons.MaximizeButton.Content as string == "Restaurer", "Maximize from the title bar");
        w.UpdateLayout();
        Snapshot(w.Shell, "maximized");
        Check(w.WindowSurface.Margin.Top > 0 && Math.Abs(w.Shell.ActualWidth - SystemParameters.WorkArea.Width) < 2,
            $"Maximized title bar fits the work area ({w.Shell.ActualWidth} / {SystemParameters.WorkArea.Width})");
        Click(w.WindowButtons.MaximizeButton);
        await Until(() => w.WindowState == WindowState.Normal && w.WindowButtons.MaximizeButton.Content as string == "Agrandir", "Restore from the title bar");
        Check(w.WindowSurface.Margin == new Thickness(0), "Restoring removes the maximized frame inset");
        Click(w.WindowButtons.MinimizeButton);
        await Until(() => w.WindowState == WindowState.Minimized, "Minimize from the title bar");
        w.WindowState = WindowState.Normal;
        Menu(w.NewProjectMenu);
        await Task.Delay(400);
        var editor = (FolderEditor)w.FoldersPage.Content;
        Check(w.WizardTitle.Text == "Dossiers d’importation des photos", "Import step uses the plural heading");
        var drop = new DataObject(DataFormats.FileDrop, new[] { folder, folder, Path.Combine(folder, "A.jpg") });
        var dropped = FolderEditor.DroppedFolders(drop);
        Check(dropped.Length == 2, "File drop accepts directories only");
        editor.AddFolders(dropped);
        await Until(() => editor.PreviewList.Items.Count == 2, "Preview shows one pair and the standalone RAW");
        Check(editor.Folders.Count == 1 && editor.PreviewStatus.Text.Contains("1 avec RAW"), "Pair detected and duplicate folder ignored");
        await Task.Delay(350);
        Snapshot(w.Wizard, "folders");
        var firstMode = ConfirmFormats(w);
        Click(w.Advance);
        await Task.Delay(300);
        await firstMode;
        await Until(() => w.CategoriesPage.IsVisible, "Categories follow import");
        await Task.Delay(350);
        var fields = Descendants<TextBox>(w.EditorHost).Where(c => c.IsVisible && AutomationProperties.GetName(c) == "Dossier de destination").ToArray();
        var destination = fields[0];
        Click(w.Advance);
        await Task.Delay(150);
        Check(fields.Length == 2 && fields.All(field => AutomationProperties.GetHelpText(field).Contains("manquant"))
            && w.WizardError.Text.Contains("Emplacement de sauvegarde manquant") && !File.Exists(file), "Missing destinations block creation and highlight all moving categories");
        Snapshot(w.Wizard, "missing-destinations");
        var exportTarget = Path.Combine(Path.GetDirectoryName(file)!, "Export");
        destination.Text = "Export";
        Click(w.Advance);
        Check(w.WizardError.Text.Contains("chemin complet"), "Bare destination without ./ refused");
        destination.Text = "./Export";
        Check(w.WizardError.Text.Contains("À retoucher"), "Explicit relative destination accepted");
        destination.Text = exportTarget;
        Check(w.WizardError.Text.Contains("À retoucher"), "Error follows first incomplete category");
        fields[1].Text = Path.Combine(exportTarget, "Good");
        Check(w.WizardError.Text.Length == 0, "Destination error clears after correction");
        Click(w.Previous);
        Click(w.Advance);
        await Task.Delay(300);
        Check(destination.Text == exportTarget, "Absolute destination preserved");
        var protection = Descendants<CheckBox>(w.EditorHost).Single(c => c.Content as string == "Conserver les originaux");
        Check(protection.IsVisible && protection.IsChecked == true, "Keep originals enabled by default");
        Check(protection.TranslatePoint(new Point(), destination).Y < 0, "Originals option precedes category destinations");
        Snapshot(w.Wizard, "categories");
        bool HeaderVisible(string text) => Descendants<TextBlock>(w.EditorHost).Any(label => label.IsVisible && label.Text == text);
        Check(HeaderVisible("Copier") && HeaderVisible("Retirer de la photothèque"), "Copy mode category headers");
        protection.IsChecked = false;
        Check(HeaderVisible("Déplacer") && HeaderVisible("Supprimer"), "Move mode category headers");
        Click(w.Advance);
        await Task.Delay(300);
        Check(w.GroupingPage.IsVisible && w.GroupingPage.Level == GroupingLevel.High, "Grouping follows categories at high similarity");
        Snapshot(w.Wizard, "grouping");
        var choices = Descendants<RadioButton>(w.GroupingPage).ToArray();
        Check(choices.Length == 3 && !Descendants<Slider>(w.GroupingPage).Any(), "Grouping offers three choices without a slider");
        choices[0].IsChecked = true;
        Check(choices.Count(choice => choice.IsChecked == true) == 1, "Grouping choices are mutually exclusive");
        Click(w.Previous);
        Check(w.CategoriesPage.IsVisible, "Back returns to categories");
        Click(w.Advance);
        Check(w.GroupingPage.Level == GroupingLevel.Moderate, "Back preserves the grouping level");
        Click(w.Advance);
        await Task.Delay(300);
        Check(w.SavePage.IsVisible, "Save location comes last");
        Snapshot(w.Wizard, "save");
        w.ProjectFile.Text = Path.Combine(folder, "A.jpg");
        Click(w.Advance);
        Check(w.WizardError.Text.Length > 0, "Existing file refused");
        w.ProjectFile.Text = file;
        var progressInWizard = false;
        w.LibraryLoadingBar.IsVisibleChanged += (_, _) =>
        {
            if (w.LibraryLoadingBar.IsVisible && w.Wizard.IsVisible)
            {
                progressInWizard = w.WizardLoadingHost.IsAncestorOf(w.LibraryLoadingBar)
                    && !w.LibraryLoadingPanel.IsVisible && w.LibraryLoadingCancel.IsEnabled;
            }
        };
        Click(w.Advance);
        await Until(() => !w.Wizard.IsVisible && File.Exists(file), "Project created");
        Check(progressInWizard && w.LibraryLoadingPanel.IsAncestorOf(w.LibraryLoadingBar)
            && !w.LibraryLoadingPanel.IsVisible, "Inventory progress inside wizard, restored after creation");
        await Task.Delay(400);
        Check(w.Tour.IsVisible && !w.Shell.IsHitTestVisible && !w.TourBack.IsEnabled, "Guided tour blocks the workspace");
        var blockedTab = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(w)!, 0, System.Windows.Input.Key.Tab)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        w.TourNext.RaiseEvent(blockedTab);
        Check(w.GalleryPanel.IsVisible && w.DetailsArea.IsVisible, "Tab cannot hide panels during a tour");
        for (var index = 1; index <= 12; index++)
        {
            w.UpdateLayout();
            Check(w.TourProgress.Text == $"Étape {index} sur 12" && w.TourOutline.Data.Bounds.Width > 0,
                $"Tour step {index} has a target");
            Check(!w.TourOutline.Data.Bounds.IntersectsWith(w.TourCard.TransformToVisual(w.Tour)
                .TransformBounds(new Rect(w.TourCard.RenderSize))), $"Tour step {index} leaves its target visible");
            if (index is 11 or 12)
            {
                var pointer = w.TourPointer.Points;
                Check(Canvas.GetTop(w.TourCard) > w.TitleBar.ActualHeight && pointer[1].Y < pointer[0].Y &&
                    pointer[1].X >= w.TourOutline.Data.Bounds.Left && pointer[1].X <= w.TourOutline.Data.Bounds.Right,
                    $"Tour step {index} points up to its menu");
            }
            if (index is 1 or 2 or 6 or 10 or 11 or 12) { Snapshot(w.WindowSurface, $"tour-{index}"); }
            if (index == 6)
            {
                Check(w.TourOutline.Data.Bounds.Bottom <= w.ProjectFooter.TranslatePoint(new Point(), w.Tour).Y + 4,
                    "Disk size is scrolled into view");
            }
            Click(w.TourNext);
        }
        Check(!w.Tour.IsVisible && w.Shell.IsHitTestVisible, "Completing the tour unlocks the workspace");
        Click(w.ToggleDetails);
        w.HistogramPanel.IsExpanded = false;
        Menu(w.ReplayTour);
        Click(w.TourNext);
        Click(w.TourBack);
        Check(w.TourTitle.Text == "Photothèque", "Tour goes back to library");
        for (var i = 0; i < 3; i++) { Click(w.TourNext); }
        Check(w.HistogramPanel.IsExpanded && w.DetailsArea.IsVisible, "Tour reveals hidden histogram");
        Click(w.TourClose);
        Check(!w.Tour.IsVisible && !w.DetailsArea.IsVisible && !w.HistogramPanel.IsExpanded, "Early dismissal restores panels");
        Click(w.ToggleDetails);
        w.HistogramPanel.IsExpanded = true;
        w.UpdateLayout();
        Snapshot(w.Shell, "library");
        Check(w.CurrentGroupingLevel == GroupingLevel.Moderate, "Creation uses the selected grouping level");
        Check(System.Windows.Shell.WindowChrome.GetWindowChrome(w) == chrome && w.ProjectCaption.Text.StartsWith("Essai")
            && w.ProjectCaption.ActualWidth > 60 && w.WindowButtons.CloseButton.IsVisible, "Project caption fits after wizard at minimum width");
        var tile = (ListBoxItem)w.PhotoGrid.ItemContainerGenerator.ContainerFromItem(w.PhotoGrid.SelectedItem);
        var tileCard = (Border)tile.Template.FindName("Card", tile);
        var tileContent = (ContentPresenter)tile.Template.FindName("CardContent", tile);
        var contentBounds = tileContent.RenderSize;
        w.Activate();
        tile.Focus();
        await Until(() => tile.IsKeyboardFocused, "Selected thumbnail receives keyboard focus");
        w.PhotoGrid.UpdateLayout();
        Check(tile.IsSelected && tile.FocusVisualStyle == null, "Focus has no separate outer frame");
        Check(tileCard.BorderBrush == w.FindResource("Accent") && tileCard.BorderThickness == new Thickness(2),
            "Focused selection uses one accent border");
        Check(tileContent.RenderSize == contentBounds, "Focus does not resize the thumbnail");
        w.ValidationButton.Focus();
        w.PhotoGrid.UpdateLayout();
        Check(tile.IsSelected && tileCard.BorderThickness == new Thickness(1) && tileContent.RenderSize == contentBounds,
            "Selection retains its normal border after focus leaves");
        var tilePhoto = ((InventoryEntry)w.PhotoGrid.SelectedItem).Photo!;
        await w.ApplyDecisionAsync(PhotoCategory.JpegOnly, 0, tilePhoto);
        bool AdvanceControlsFit() =>
            w.AdvanceMenu.TranslatePoint(new Point(), w.AdvanceLabel).X - w.AdvanceLabel.ActualWidth is >= 0 and <= 8
            && w.AdvanceHelp.TranslatePoint(new Point(), w.AdvanceMenu).X - w.AdvanceMenu.ActualWidth is >= 0 and <= 8
            && w.AdvanceHelp.TranslatePoint(new Point(w.AdvanceHelp.ActualWidth, 0), w.MosaicModeButton).X <= -3;
        Check(w.AdvanceHelp.IsVisible && w.AdvanceHelp.ToolTip is string help && help.Contains("photo suivante")
            && AdvanceControlsFit(),
            "Auto-advance help fits beside the mode selector");
        Menu(AdvanceMode(AutoAdvance.Both));
        w.UpdateLayout();
        Check(Math.Abs(w.ListModeButton.TranslatePoint(new Point(), w.AdvanceMenu).Y) < 6
            && AdvanceControlsFit(),
            "Longest advance mode and view buttons share one row");
        Menu(AdvanceMode(AutoAdvance.Off));
        double CenterY(FrameworkElement element) => element.TranslatePoint(new Point(0, element.ActualHeight / 2), w.ProjectFooter).Y;
        Check(w.ProjectFooter.IsAncestorOf(w.ValidationButton) && w.ProjectFooter.IsAncestorOf(w.ProjectProgressPanel)
            && w.GroupInfo.TranslatePoint(new Point(), w.PhotoGrid).Y >= w.PhotoGrid.ActualHeight
            && Math.Abs(CenterY(w.GroupInfo) - CenterY(w.ValidationButton)) <= 1
            && Math.Abs(CenterY(w.ProjectProgressPanel) - CenterY(w.ValidationButton)) <= 1
            && w.ProjectProgressPanel.TranslatePoint(new Point(w.ProjectProgressPanel.ActualWidth, 0), w.ValidationButton).X < 0
            && w.SaveText.Text != "Enregistré", "Counts, progress and export share the footer at minimum window width");
        Check(w.ProjectProgressPanel.IsVisible && w.ClassifiedProgress.Value == 1 && w.ClassifiedProgress.Maximum == 1
            && w.RatedProgress.Value == 0 && w.RatedProgress.Maximum == 1, "Separate classification and rating progress");
        foreach (var (theme, color) in new[] { (AppTheme.Argent, "#DCDCDC"), (AppTheme.Iris, "#B5ABFF"), (AppTheme.Jade, "#76D6B6"),
            (AppTheme.Cuivre, "#F1A677"), (AppTheme.Porcelaine, "#076877"), (AppTheme.Iris, "#B5ABFF") })
        {
            Menu(Theme(theme));
            await Task.Delay(150);
            var category = Descendants<ComboBox>(w.PhotoGrid).First(c => c.IsVisible);
            Check(Theme(theme).IsChecked && w.ThemeMenu.Items.Cast<MenuItem>().Count(item => item.IsChecked) == 1
                && w.TitleBar.Background == w.FindResource("Panel") && w.WindowButtons.CloseButton.Foreground == w.FindResource("Ink")
                && ((SolidColorBrush)w.FindResource("Accent")).Color == (Color)ColorConverter.ConvertFromString(color),
                theme + " active");
            Check(category.SelectedIndex == (int)PhotoCategory.JpegOnly && w.PhotoGrid.SelectedItem != null
                && w.PreviewArea.Background == w.FindResource("PhotoCanvas")
                && category.Background == w.FindResource("CategoryField") && category.BorderBrush == w.FindResource("CategoryEdge")
                && category.Background.ToString() != w.FindResource("AccentDim").ToString()
                && category.BorderBrush.ToString() != w.FindResource("AccentDim").ToString(), theme + " selected category stays distinct");
            Snapshot(w.Shell, "theme-" + theme);
        }
        await w.ApplyDecisionAsync(PhotoCategory.Unclassified, 0, tilePhoto);
        Check(w.SelectedPairStatus.Visibility == Visibility.Collapsed && w.JpegDiskSize.Text.StartsWith("JPEG (")
            && w.RawDiskSize.Text.StartsWith("RAW (") && w.PhotoStatus.Text == "", "Compact file details without a counter");
        Check(w.MetadataPanel.IsExpanded && w.AdvanceLabel.Text == "Avance auto. :", "Compact controls and expanded metadata");
        Check(w.Histogram.ActualHeight >= 90 &&
            w.DiskSizePanel.TranslatePoint(new Point(0, w.DiskSizePanel.ActualHeight), w.DetailsArea).Y <= w.DetailsArea.ActualHeight,
            "Compact inspector fits disk size below histogram");
        foreach (var (panel, content) in new (Expander, FrameworkElement)[] {
            (w.NavigationPanel, w.Overview), (w.HistogramPanel, w.Histogram), (w.DiskSizePanel, w.JpegDiskSize) })
        {
            Check(panel.IsExpanded && content.IsVisible, $"{panel.Header} is initially expanded");
            panel.IsExpanded = false;
            w.UpdateLayout();
            Check(!content.IsVisible && w.MetadataPanel.IsExpanded, $"{panel.Header} collapses independently");
            panel.IsExpanded = true;
            w.UpdateLayout();
        }
        var longLens = new string('W', 90);
        w.ShowExif(new PhotoExif(640, 480, 1, "Camera", longLens, "2024:07:03 10:11:12", "1/30 s", "5.6", "160", "55 mm", null));
        w.UpdateLayout();
        var lines = w.ExifText.Children.OfType<TextBlock>().ToArray();
        Check(w.ShotSettings.Children.OfType<TextBlock>().Select(t => t.Text).SequenceEqual(["ISO 160", "55 mm", "f/5,6", "1/30 s"])
            && w.ShotSettings.Children.OfType<TextBlock>().All(t => t.ToolTip != null), "Exposure settings in camera order with labels");
        Check(lines.Length == 4 && lines[0].ToolTip as string == "Date : 2024/07/03 10:11:12" &&
            lines.All(line => line.TextTrimming == TextTrimming.CharacterEllipsis && line.TextWrapping == TextWrapping.NoWrap)
            && lines.Any(line => line.ToolTip is string hint && hint.Contains(longLens)),
            "Compact metadata retains full values");
        w.MetadataPanel.IsExpanded = false;
        w.UpdateLayout();
        Check(!w.ExifText.IsVisible && w.JpegDiskSize.IsVisible, "Metadata collapses independently");
        w.MetadataPanel.IsExpanded = true;
        Check(w.FitButton.ToolTip as string == KeyboardShortcuts.Current.Describe("fit", "Ajuster et recentrer") &&
            Descendants<Button>(w).Where(b => b.IsVisible).All(b => b.ToolTip is string { Length: > 0 }),
            "Visible buttons have tooltips with configured shortcuts");
        Check(w.SinglePreviewFooter.ActualHeight <= 38 && w.ValidationButton.IsVisible, "Single-row toolbar");
        Check(w.DetailsColumn.ActualWidth == 208 && !Descendants<ComboBox>(w.DetailsArea).Any()
            && !Descendants<StarRating>(w.DetailsArea).Any(), "Inspector does not duplicate library editors");
        w.Width = 1280;
        await Until(() => w.DetailsColumn.ActualWidth == 232, "Standard inspector gives more room to the preview");
        w.Width = 900;
        await Until(() => w.DetailsColumn.ActualWidth == 208, "Inspector adapts when the window shrinks");
        ExerciseViewerGestures(w.PhotoSurface);
        w.PhotoSurface.ZoomRelativeTo(120);
        Check(Math.Abs(w.ZoomSlider.Maximum - w.ZoomSlider.Value) < 0.00001 &&
            Math.Abs(w.PhotoSurface.Viewport.RelativeZoom - 50) < 0.00001, "Zoom ceiling");
        w.ZoomSlider.Value = 0;
        Check(w.ZoomText.Text == "100 %", "Slider zero represents the fitted image");
        w.ZoomSlider.Value += 1;
        Check(w.ZoomText.Text == "200 %", "Equal slider steps double magnification");
        await Until(() => w.Overview.IsVisible && w.Overview.ViewFrame.Width > 0, "Zoom overview shows the visible area");
        var oldFrame = w.Overview.ViewFrame;
        w.PhotoSurface.PanBy(new Vector(30, 0));
        await Until(() => w.Overview.ViewFrame.X < oldFrame.X, "Navigator follows panning");
        var navigatorSize = w.Overview.RenderSize;
        var grab = w.Overview.ViewFrame.TopLeft + new Vector(5, 5);
        var previousCenter = w.PhotoSurface.Viewport.CenterX;
        Check(w.Overview.BeginPan(grab), "Grab the red frame away from its center");
        w.Overview.MoveFrame(grab + new Vector(15, 0));
        Check(w.PhotoSurface.Viewport.CenterX > previousCenter, "Dragging the navigator moves the photo viewport");
        var examples = new BitmapImage(new Uri("pack://application:,,,/OpenCull;component/Assets/GroupingExamples.png"));
        var samplePhoto = new CroppedBitmap(examples, new Int32Rect(0, 0, examples.PixelWidth / 3, examples.PixelHeight / 2));
        samplePhoto.Freeze();
        var original = w.PhotoSurface.Source!;
        w.PhotoSurface.ReplaceBitmap(samplePhoto);
        await w.Histogram.ShowAsync(samplePhoto, default);
        await Task.Delay(200);
        Check(w.Overview.TranslatePoint(new Point(), w.DetailsArea).Y < w.Histogram.TranslatePoint(new Point(), w.DetailsArea).Y
            && w.Histogram.TranslatePoint(new Point(), w.DetailsArea).Y < w.MetadataPanel.TranslatePoint(new Point(), w.DetailsArea).Y
            && w.SelectedFilename.TranslatePoint(new Point(), w.DetailsArea).Y < w.NavigationPanel.TranslatePoint(new Point(), w.DetailsArea).Y,
            "Filename precedes navigation, histogram and metadata");
        w.Histogram.Track(w.PhotoSurface, new Point(w.PhotoSurface.ActualWidth / 2, w.PhotoSurface.ActualHeight / 2));
        w.UpdateLayout();
        Snapshot(w.Shell, "overview");
        w.PhotoSurface.ReplaceBitmap(original);
        await w.Histogram.ShowAsync(original, default);
        Click(w.FitButton);
        w.UpdateLayout();
        Check(w.Overview.IsVisible && w.Overview.RenderSize == navigatorSize, "Fit keeps the navigator at a fixed size");
        Click(w.ZoomInButton);
        Check(w.ZoomText.Text == "125 %", "Zoom in uses a round preset");
        Click(w.ZoomOutButton);
        Check(w.PhotoSurface.Viewport.IsFitMode && w.ZoomText.Text == "100 %", "Zoom out returns to fit");
        Check(!w.ZoomOutButton.IsEnabled && w.ZoomSlider.Value == w.ZoomSlider.Minimum, "Fit is the lower limit");
        Click(w.NativeButton);
        Check(Math.Abs(w.PhotoSurface.Viewport.Zoom - 1) < 0.00001, "Native zoom preserves pixel scale");
        w.PhotoSurface.Fit();
        var scroll = new System.Windows.Controls.Primitives.ScrollBar { Orientation = Orientation.Vertical };
        scroll.Style = (Style)w.FindResource(typeof(System.Windows.Controls.Primitives.ScrollBar));
        scroll.Measure(new Size(100, 240));
        Check(scroll.DesiredSize.Width == 4 && scroll.MaxWidth == 4, "Fixed scrollbar track");
        void InspectDialog(MenuItem menu, string title)
        {
            var opened = false;
            _ = w.Dispatcher.InvokeAsync(() =>
            {
                var dialog = w.OwnedWindows.Cast<Window>().Single();
                opened = dialog.Title.Contains(title) && w.DialogBackdrop.IsVisible
                    && dialog.Height <= Math.Max(dialog.MinHeight, w.ActualHeight - 64) + 1;
                dialog.Width = 900;
                dialog.Height = 600;
                dialog.UpdateLayout();
                opened &= HasThemedCaption(dialog);
                if (dialog.Content is FolderEditor manager)
                {
                    opened &= manager.RefreshAll.IsEnabled && manager.RefreshAll.IsVisible &&
                        Descendants<Button>(manager.Sources).Count(b => b.Content as string == "Relocaliser…" &&
                            b.IsEnabled && b.IsVisible) == manager.Folders.Count;
                }
                Snapshot(dialog, title);
                dialog.Close();
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Menu(menu);
            Check(opened && !w.DialogBackdrop.IsVisible, title);
        }
        InspectDialog(w.InventoryMenu, "Inventaire");
        InspectDialog(w.PreferencesMenu, "Préférences");
        InspectDialog(w.ImportMenu, "Dossiers de photos");
        foreach (var choice in new[] { MessageBoxResult.Cancel, MessageBoxResult.No, MessageBoxResult.Yes })
        {
            _ = w.Dispatcher.InvokeAsync(() =>
            {
                var dialog = w.OwnedWindows.Cast<Window>().Single();
                Check(HasThemedCaption(dialog), "Confirmation uses the shared window frame");
                if (choice == MessageBoxResult.Cancel)
                {
                    Click(Descendants<CaptionButtons>(dialog).Single().CloseButton);
                    return;
                }
                var label = choice == MessageBoxResult.Yes ? "Reprendre" : "Abandonner le plan";
                Click(Descendants<Button>(dialog).Single(button => button.Content as string == label));
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(ThemedWindow.Confirm(w, "Essai", "Confirmation", "Reprendre", false, "Abandonner le plan") == choice,
                "Confirmation result " + choice);
        }
        var stats = false;
        _ = w.Dispatcher.InvokeAsync(() =>
        {
            var dialog = w.OwnedWindows.Cast<Window>().Single();
            stats = dialog.Title.Contains("Statistiques") && HasThemedCaption(dialog);
            dialog.Close();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Menu(w.StatisticsMenu);
        Check(stats, "Statistics opened");
        Menu(w.FullScreenMenu);
        await Task.Delay(300);
        Snapshot(w.Shell, "full");
        Check(w.LeaveFull.IsVisible && w.WindowStyle == WindowStyle.None && !w.TitleBar.IsVisible, "Full screen");
        Click(w.LeaveFull);
        Check(w.TitleBar.IsVisible && System.Windows.Shell.WindowChrome.GetWindowChrome(w) == chrome, "Restore title bar after full screen");
        Menu(w.LargeTiles);
        Check(w.TileSize == 256, "Large tiles");
        Menu(w.SmallTiles);
        Check(w.TileSize == 144, "Small tiles");
        Menu(w.MediumTiles);
        Check(w.TileSize == 192 && w.WindowState == WindowState.Normal, "Layout restored");
        w.SwitchLibraryView(true);
        Menu(Theme(AppTheme.Porcelaine));
        var previewPhoto = ((InventoryEntry)w.PhotoGrid.SelectedItem!).Photo!;
        await w.ApplyDecisionAsync(PhotoCategory.Unclassified, 3, previewPhoto);
        Check(w.UndoMenu.IsEnabled, "History available before export preview");
        var exportOpened = false;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            if (w.OwnedWindows.OfType<ValidationWindow>().FirstOrDefault() is { } dialog)
            {
                if (dialog.ValidationStatus.Text.Contains("Préparation")) { return; }
                timer.Stop();
                exportOpened = !dialog.ExecuteButton.IsEnabled && !dialog.WorkProgressText.Text.Contains("cliquez")
                    && dialog.ValidationStatus.Text == "Aucune opération prévue.";
                exportOpened &= HasThemedCaption(dialog) && w.DialogBackdrop.IsVisible;
                Snapshot(dialog, "export");
                dialog.Close();
            }
        };
        timer.Start();
        Click(w.ValidationButton);
        await Until(() => exportOpened && !w.DialogBackdrop.IsVisible && w.OwnedWindows.Count == 0, "Export preview closed without execution");
        await Task.Delay(350);
        Menu(w.UndoMenu);
        await Until(() => w.RedoMenu.IsEnabled && previewPhoto.Rating == 0, "Undo survives closing export preview");
        _ = w.Dispatcher.InvokeAsync(async () =>
        {
            var preferences = w.OwnedWindows.OfType<PreferencesWindow>().Single();
            var tabs = Descendants<TabControl>(preferences).First();
            tabs.SelectedIndex = 1;
            preferences.UpdateLayout();
            var saving = preferences.SaveAsync();
            if (!saving.IsCompleted)
            {
                Check(tabs.IsEnabled && !tabs.IsHitTestVisible, "Saving locks input without applying disabled system colors");
                Snapshot(preferences, "category-saving");
            }
            Check(await saving, "Save unchanged categories");
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Menu(w.PreferencesMenu);
        Menu(w.RedoMenu);
        await Until(() => w.UndoMenu.IsEnabled && previewPhoto.Rating == 3, "Redo survives saving preferences");
        Menu(w.UndoMenu);
        await Until(() => previewPhoto.Rating == 0, "Restore initial rating");
        var cache = Path.Combine(temp.FullName, "Covers");
        await Until(() => Directory.Exists(cache) && Directory.GetFiles(cache, "*.jpg").Length == 1, "Cover cached");
        Menu(AdvanceMode(AutoAdvance.Rating));
        await w.CloseProjectAsync();
        Check(w.ProjectCaption.Text == "OpenCull", "Home caption no longer shows the project name");
        Click(w.WindowButtons.CloseButton);
        await Until(() => !w.IsVisible, "Window closed");
        var layoutFile = Path.Combine(temp.FullName, "recent.layout.json");
        var layout = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(layoutFile))!.AsObject();
        layout.Remove("UseDefaultTheme");
        layout["Theme"] = "Iris";
        File.WriteAllText(layoutFile, layout.ToJsonString());
        w = Create();
        w.Show();
        Check(Theme(AppTheme.Argent).IsChecked, "Old default switches to Argent");
        Menu(Theme(AppTheme.Iris));
        w.Close();
        await Until(() => !w.IsVisible, "Explicit Iris preference saved");
        File.Move(Path.Combine(folder, "A.jpg"), Path.Combine(folder, "offline.jpg"));
        w = Create();
        w.Show();
        await Task.Delay(550);
        Snapshot(w.Shell, "recent");
        Check(w.TileSize == 192 && w.RecentGrid.Items.Count == 1 && w.RecentGrid.Items[0].ToString()!.Contains(cache), "Offline cover and layout restored");
        Check(w.IsListView && Theme(AppTheme.Iris).IsChecked, "List and explicit Iris choice restored");
        Check(AdvanceMode(AutoAdvance.Rating).IsChecked, "Auto-advance restored");
        Menu(AdvanceMode(AutoAdvance.Off));
        var moved = Path.Combine(temp.FullName, "Moved.ocproj");
        File.Move(file, moved);
        File.Move(Path.Combine(folder, "offline.jpg"), Path.Combine(folder, "A.jpg"));
        await w.RelocateProjectAsync(file, moved);
        Check(!w.Home.IsVisible, "Moved project reopened");
        Check(w.CurrentGroupingLevel == GroupingLevel.Moderate, "Saved grouping level restored");
        var selected = ((InventoryEntry)w.PhotoGrid.Items[0]).Photo!;
        await w.ApplyDecisionAsync(PhotoCategory.GoodToEdit, 4, selected);
        Check(selected.Rating == 4 && w.UndoMenu.IsEnabled, "Classification recorded");
        Menu(w.UndoMenu);
        await Until(() => w.RedoMenu.IsEnabled && selected.Rating == 0, "Undo persisted");
        Menu(w.RedoMenu);
        await Until(() => w.UndoMenu.IsEnabled && selected.Rating == 4, "Redo persisted");
        await w.ReplayAsync(true);
        await w.ApplyDecisionAsync(PhotoCategory.GoodToEdit, 3, selected);
        Check(!w.RedoMenu.IsEnabled, "New edit invalidates redo");
        var originalBytes = File.ReadAllBytes(selected.JpegPath);
        File.WriteAllBytes(selected.JpegPath, [.. originalBytes, 0]);
        var cancelledReview = false;
        var reviewTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        reviewTimer.Tick += (_, _) =>
        {
            if (w.OwnedWindows.OfType<ReplacementWindow>().FirstOrDefault() is not { } prompt) { return; }
            cancelledReview = true;
            prompt.Close();
        };
        reviewTimer.Start();
        try { await w.RefreshSourceAsync(); }
        finally { reviewTimer.Stop(); File.WriteAllBytes(selected.JpegPath, originalBytes); }
        Check(cancelledReview && w.UndoMenu.IsEnabled && selected.Rating == 3 &&
            ReferenceEquals(selected, ((InventoryEntry)w.PhotoGrid.Items[0]).Photo), "Cancelled replacement keeps the catalogue and history");
        var target = temp.CreateSubdirectory("Replacement").FullName;
        var targetJpeg = Path.Combine(target, "A.jpg");
        File.Copy(selected.JpegPath, targetJpeg);
        await w.RelocateSourceAsync(folder, target, _ => false);
        Check(w.UndoMenu.IsEnabled && File.Exists(selected.JpegPath), "Cancelled relocation keeps history");
        await w.RelocateSourceAsync(folder, target, plan => plan.Missing.Count == 2);
        var relocated = (InventoryEntry)w.PhotoGrid.Items[0];
        Check(relocated.Photo?.JpegPath == targetJpeg && relocated.Photo.Rating == 3 && !w.UndoMenu.IsEnabled
            && relocated.Status == "Fichier manquant", "Partial relocation preserves decisions and flags files");
        await w.CloseProjectAsync();
        await Until(() => w.RecentGrid.Items.Count == 1 && w.RecentGrid.Items[0].ToString()!.Contains(moved)
            && Directory.GetFiles(cache, "*.jpg").Length == 1, "History replaced after relocation");
        await Task.Delay(350);
        var container = (ContentPresenter)w.RecentGrid.ItemContainerGenerator.ContainerFromIndex(0);
        var card = (Button)VisualTreeHelper.GetChild(container, 0);
        card.ContextMenu.PlacementTarget = card;
        card.ContextMenu.IsOpen = true;
        await Task.Delay(150);
        Menu((MenuItem)card.ContextMenu.Items[1]);
        card.ContextMenu.IsOpen = false;
        Check(w.RecentGrid.Items.Count == 0 && File.Exists(moved) && Directory.GetFiles(cache, "*.jpg").Length == 0, "Forget removes cover, keeps project");
        var abandoned = temp.CreateSubdirectory(Path.Combine("Drafts", Guid.NewGuid().ToString("N"))).FullName;
        var draft = Path.Combine(abandoned, "Draft.ocproj");
        File.Copy(moved, Path.Combine(abandoned, "fixture.ocproj"));
        using (var child = Process.Start(new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { typeof(Program).Assembly.Location, "--interrupt-test", abandoned }
        })!)
        {
            await child.WaitForExitAsync();
            Check(child.ExitCode == 23 && File.Exists(draft + "-journal"), "Test process interrupted during SQLite write");
        }
        Check(MainWindow.FindDrafts().Length == 1, "Rollback journal recovered");
        File.Delete(Path.Combine(abandoned, "fixture.ocproj"));
        using (var locked = await SqliteSessionStore.OpenAsync(draft))
        {
            Check(MainWindow.FindDrafts().Length == 0, "Active draft excluded");
        }
        await w.OpenProjectAsync(moved);
        Check(!w.Tour.IsVisible, "Reopening a project does not repeat the tour");
        await w.CloseProjectAsync();
        await Until(() => w.DraftList.Items.Count == 1, "Interrupted draft listed");
        await Task.Delay(250);
        Snapshot(w.Shell, "recovery");
        var draftContainer = (ContentPresenter)w.DraftList.ItemContainerGenerator.ContainerFromIndex(0);
        var draftCard = (Border)VisualTreeHelper.GetChild(draftContainer, 0);
        var actions = (Panel)((StackPanel)draftCard.Child).Children[2];
        Click((Button)actions.Children[0]);
        await Until(() => w.IsDraftProject && w.PhotoGrid.Items.Count > 0 && w.PhotoGrid.IsEnabled, "Resume draft from home");
        Check(w.IsDraftProject && ((InventoryEntry)w.PhotoGrid.Items[0]).Photo!.Rating == 3, "Recovered rating");
        var published = Path.Combine(temp.FullName, "Recovered.ocproj");
        Check(await w.SaveProjectAsync(published) && !File.Exists(draft) && File.Exists(published), "Publish recovered project");
        await w.CloseProjectAsync();
        Directory.CreateDirectory(abandoned);
        File.Copy(moved, draft);
        MainWindow.DiscardRecovery(MainWindow.FindDrafts().Single());
        Check(!File.Exists(draft) && File.Exists(targetJpeg), "Discard recovery leaves originals");
        var portrait = new JpegBitmapEncoder();
        portrait.Frames.Add(BitmapFrame.Create(BitmapSource.Create(120, 300, 96, 96, PixelFormats.Bgr24, null,
            new byte[120 * 300 * 3], 360)));
        using (var stream = File.Create(Path.Combine(folder, "C.jpg"))) { portrait.Save(stream); }
        w.SwitchLibraryView(false);
        Menu(w.NewProjectMenu);
        ((FolderEditor)w.FoldersPage.Content).AddFolders([folder]);
        await Until(() => ((FolderEditor)w.FoldersPage.Content).PreviewList.Items.Count == 3, "Mixed folder preview");
        var draftMode = ConfirmFormats(w);
        Click(w.Advance);
        await Task.Delay(350);
        await draftMode;
        var draftField = Descendants<TextBox>(w.EditorHost).First(c => c.IsVisible && AutomationProperties.GetName(c) == "Dossier de destination");
        Check(Descendants<CheckBox>(w.EditorHost).Single(c => c.Content as string == "Conserver les originaux").IsChecked == false,
            "Draft remembers last export mode");
        Check(draftField.IsEnabled && draftField.Text == exportTarget, "Draft inherits absolute destination");
        draftField.Text = "   ";
        Click(w.Advance);
        Check(w.WizardError.Text.Contains("manquant") && !w.IsDraftProject, "Draft also requires destinations");
        draftField.Text = exportTarget;
        Click(w.Advance);
        Check(w.GroupingPage.IsVisible && w.GroupingPage.Level == GroupingLevel.High, "Another project resets grouping to the center");
        Click(w.Advance);
        w.Temporary.IsChecked = true;
        Click(w.Advance);
        await Until(() => w.IsDraftProject && !w.Wizard.IsVisible, "Temporary project");
        var photos = w.PhotoGrid.Items.Cast<InventoryEntry>().Select(item => item.Photo!).ToArray();
        Check(photos.Length == 2, "Two photos for batch");
        w.PhotoGrid.SelectedIndex = 0;
        await w.ApplySelectionDecisionAsync([photos[0]], null, 1);
        Check(w.ClassifiedProgress.Value == 0 && w.RatedProgress.Value == 1 && w.RatedProgress.Maximum == 2,
            "Rating progress can advance independently");
        Check(AdvanceMode(AutoAdvance.Off).IsChecked && w.PhotoGrid.SelectedIndex == 0, "Default mode keeps selection");
        Menu(AdvanceMode(AutoAdvance.Category));
        await w.ApplySelectionDecisionAsync([photos[0]], null, 2);
        Check(w.PhotoGrid.SelectedIndex == 0, "Category mode ignores ratings");
        await w.ApplySelectionDecisionAsync([photos[0]], PhotoCategory.GoodToEdit, null);
        Check(w.PhotoGrid.SelectedIndex == 1, "Category advances once");
        await w.ReplayAsync(true);
        Check(w.PhotoGrid.SelectedIndex == 0, "Undo returns to edited photo");
        Check(w.ClassifiedProgress.Value == 0 && w.RatedProgress.Value == 1, "Undo restores each progress indicator");
        Menu(AdvanceMode(AutoAdvance.Rating));
        await w.ApplySelectionDecisionAsync([photos[0]], PhotoCategory.GoodToEdit, null);
        await w.ApplySelectionDecisionAsync([photos[0]], null, 0);
        Check(w.PhotoGrid.SelectedIndex == 0, "Rating mode ignores categories and clearing ratings");
        w.SetRatingFilter(0, true);
        await w.ApplySelectionDecisionAsync([photos[0]], null, 3);
        Check(w.PhotoGrid.Items.Count == 1 && ((InventoryEntry)w.PhotoGrid.SelectedItem).Photo == photos[1], "Advance survives filter removal");
        await w.ReplayAsync(true);
        Check(w.PhotoGrid.Items.Count == 2 && w.PhotoGrid.SelectedIndex == 0, "Undo restores filtered photo");
        w.SetRatingFilter(0, false);
        Menu(AdvanceMode(AutoAdvance.Both));
        await w.ApplySelectionDecisionAsync([photos[0]], PhotoCategory.Unclassified, null);
        Check(w.PhotoGrid.SelectedIndex == 0, "Clearing category keeps selection");
        await w.ApplySelectionDecisionAsync([photos[0]], null, 2);
        Check(w.PhotoGrid.SelectedIndex == 0, "Both waits for a category");
        await w.ApplySelectionDecisionAsync([photos[0]], PhotoCategory.GoodToEdit, null);
        Check(w.PhotoGrid.SelectedIndex == 1, "Both advances when category completes the decision");
        await w.ApplySelectionDecisionAsync([photos[1]], PhotoCategory.GoodToEdit, null);
        Check(w.PhotoGrid.SelectedIndex == 1, "Last photo stays selected");
        await w.ReplayAsync(true);
        await w.ReplayAsync(true);
        await w.ApplySelectionDecisionAsync([photos[0]], null, 0);
        await w.ApplySelectionDecisionAsync([photos[0]], PhotoCategory.GoodToEdit, null);
        Check(w.PhotoGrid.SelectedIndex == 0, "Both waits for a rating");
        await w.ApplySelectionDecisionAsync([photos[0]], null, 2);
        Check(w.PhotoGrid.SelectedIndex == 1, "Both advances when rating completes the decision");
        await w.ReplayAsync(true);
        Menu(AdvanceMode(AutoAdvance.Off));
        await w.ApplyDecisionAsync(PhotoCategory.Unclassified, 2, photos[0]);
        await w.ApplySelectionDecisionAsync(photos, PhotoCategory.GoodToEdit, 5);
        await w.ReplayAsync(true);
        Check(photos[0].Rating == 2 && photos[1].Rating == 0 && photos.All(photo => photo.Category == PhotoCategory.Unclassified), "Batch undo restores individual values");
        await w.ReplayAsync(false);
        Check(photos.All(photo => photo.Rating == 5 && photo.Category == PhotoCategory.GoodToEdit), "Batch redo");
        w.UnsavedProjectPrompt = () => MessageBoxResult.No;
        await w.CloseProjectAsync();
        Check(!w.IsDraftProject && w.Home.IsVisible, "Discard draft");
        var many = temp.CreateSubdirectory("Many").FullName;
        for (var n = 0; n < 80; n++)
        {
            File.Copy(Path.Combine(folder, "A.jpg"), Path.Combine(many, $"Frame{n:000}.jpg"));
        }
        await w.CreateProjectAsync(many, Path.Combine(temp.FullName, "many.ocproj"));
        foreach (var index in new[] { 0, 40, 79 })
        {
            Click(w.ListModeButton);
            w.PhotoGrid.SelectedIndex = index;
            w.PhotoGrid.ScrollIntoView(w.PhotoGrid.SelectedItem);
            await Task.Delay(180);
            Descendants<ScrollViewer>(w.PhotoGrid).First().ScrollToRightEnd();
            await Task.Delay(80);
            Click(w.MosaicModeButton);
            if (index == 0)
            {
                Check(w.PhotoGrid.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem,
                    "Grid creates its first cell during the initial layout");
            }
            await Task.Delay(350);
            Snapshot(w.Shell, $"grid-{index}");
            bool LoadedGrid()
            {
                var views = Descendants<ThumbnailView>(w.PhotoGrid).Where(v => v.IsVisible).ToArray();
                return views.Length > 0 && views.All(v => Descendants<Image>(v).Any(image => image.Source != null))
                    && w.PhotoGrid.SelectedIndex == index && w.PhotoGrid.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem;
            }
            await Until(LoadedGrid, $"Grid restores all visible photos at {index}");
        }
        await w.CloseProjectAsync();
        var workflow = Path.Combine(temp.FullName, "workflow.ocproj");
        await w.CreateProjectAsync(folder, workflow);
        await w.CloseProjectAsync();
        File.Delete(Path.Combine(temp.FullName, "tour.seen"));
        await w.OpenProjectAsync(workflow);
        Check(w.Tour.IsVisible, "Opening an existing project starts the tour for a fresh profile");
        Click(w.TourClose);
        await w.CloseProjectAsync();
        await w.OpenProjectAsync(workflow);
        Check(!w.Tour.IsVisible, "Dismissing the tour also counts as seen");
        await Until(() => Descendants<Image>(w.PhotoGrid).Count(image => image.Source != null) == 2,
            "Portrait and landscape thumbnails loaded on reopen without scrolling");
        var beforeSwitch = w.PhotoGrid.SelectedItem;
        var rated = ((InventoryEntry)beforeSwitch!).Photo!;
        var tileRating = Descendants<StarRating>(w.PhotoGrid).First(r => r.DataContext == beforeSwitch);
        {
            var star = (Button)tileRating.Children[2];
            star.Focus();
            Click(star);
            await Until(() => rated.Rating == 3 && w.UndoMenu.IsEnabled, "Clicking a star records the rating");
            var categoryKey = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(w)!, 0, System.Windows.Input.Key.D3)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            star.RaiseEvent(categoryKey);
            Check(categoryKey.Handled, "Star focus permits category shortcuts");
            await Until(() => rated.Category == (PhotoCategory)3 && rated.Rating == 3, "Category shortcut preserves the rating");
            await w.ReplayAsync(true);
            await w.ReplayAsync(true);
        }
        for (var pass = 0; pass < 3; pass++)
        {
            Click(w.ListModeButton);
            if (pass == 0) { await Task.Delay(200); }
            Click(w.MosaicModeButton);
            await Until(() => Descendants<Image>(w.PhotoGrid).Count(image => image.Source != null) == 2 &&
                w.PhotoGrid.SelectedItem == beforeSwitch, "Grid restores all thumbnails after list view without scrolling");
        }
        var thumbnailImage = Descendants<Image>(w.PhotoGrid).First(image => image.Source != null);
        w.WindowState = WindowState.Minimized;
        await Task.Delay(150);
        thumbnailImage.Source = null;
        w.WindowState = WindowState.Normal;
        w.Activate();
        await Until(() => Descendants<Image>(w.PhotoGrid).Count(image => image.Source != null) == 2
            && w.PhotoGrid.SelectedItem == beforeSwitch, "Restore missing thumbnails without changing selection after window switch");
        async Task SwitchAway(DependencyObject panel)
        {
            var other = new Window { Width = 160, Height = 100, ShowInTaskbar = false, Owner = w };
            other.Show();
            await Until(() => !w.IsActive && other.IsActive, "Switch away without minimizing the photo library");
            Descendants<Image>(panel).First(image => image.Source != null).Source = null;
            other.Close();
            // Activate within the test UI thread without asking Windows to steal foreground focus.
            SetActiveWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle);
            await Until(() => w.IsActive, "Main window regains focus");
        }
        await SwitchAway(w.PhotoGrid);
        await Until(() => Descendants<Image>(w.PhotoGrid).Count(image => image.Source != null) == 2,
            "Reactivation repairs missing thumbnails without scrolling");
        Check(w.PhotoGrid.SelectedItem == beforeSwitch, "Reactivation preserves selection");
        MenuItem Command(ItemsControl parent, string name) =>
            parent.Items.OfType<MenuItem>().Single(item => item.Header.ToString() == name);
        MenuItem Comparison() => Command(w.BuildPhotoContextMenu(), "Comparer");
        w.PhotoGrid.SelectedIndex = 0;
        void ComparisonKey(System.Windows.Input.Key key)
        {
            var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(w)!, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            w.PhotoGrid.RaiseEvent(args);
            Check(args.Handled, $"Comparison shortcut {key}");
        }
        ComparisonKey(System.Windows.Input.Key.A);
        Check(w.ComparisonAPath != null, "A marks the reference");
        ComparisonKey(System.Windows.Input.Key.A);
        Check(w.ComparisonAPath == null, "A toggles off");
        Menu(Command(Comparison(), "Définir comme référence (A)"));
        w.PhotoGrid.SelectedIndex = 1;
        Menu(Command(Comparison(), "Définir comme candidate (B)"));
        ComparisonKey(System.Windows.Input.Key.B);
        Check(w.ComparisonBPath == null && w.ComparisonAPath != null, "B toggles independently");
        ComparisonKey(System.Windows.Input.Key.B);
        Check(!Comparison().Items.OfType<MenuItem>().Any(item => item.Header.ToString()!.StartsWith("Retirer ")),
            "Paired marks have only a joint clear command");
        ComparisonKey(System.Windows.Input.Key.C);
        await w.ComparisonLoading;
        Check(w.ActiveComparison is not null && w.ComparisonAPath != w.ComparisonBPath, "Reference and candidate");
        Menu(Command(Comparison(), "Effacer A et B"));
        Check(w.ActiveComparison is null && w.ComparisonAPath == null && w.ComparisonBPath == null, "Clear both comparison marks");
        w.PhotoGrid.SelectAll();
        var compareChoices = Comparison();
        Check(compareChoices.Items.OfType<MenuItem>().Count(item => item.Header.ToString()!.StartsWith("Comparer")) == 1,
            "Only one compare action");
        Menu(Command(compareChoices, "Comparer les deux photos sélectionnées"));
        await w.ComparisonLoading;
        Check(w.ActiveComparison != null, "Direct selection comparison");
        Menu(Command(Comparison(), "Effacer A et B"));
        Menu(Command(w.BuildPhotoContextMenu(), "Grouper les photos"));
        await w.ContextAction;
        w.PhotoGrid.SelectedIndex = 0;
        await Until(() => w.MembersList.Items.Count == 2 && Descendants<Image>(w.MembersList).Count(image => image.Source != null) == 2, "Group members loaded");
        Snapshot(w.Shell, "group");
        Point ToggleCenter(Button button) => button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), w.LibraryArea);
        bool CanClick(Button button) => w.LibraryArea.InputHitTest(ToggleCenter(button)) is DependencyObject hit &&
            (hit == button || button.IsAncestorOf(hit));
        Check(CanClick(w.ToggleGallery) && CanClick(w.ToggleDetails)
            && w.ToggleGallery.TranslatePoint(new Point(w.ToggleGallery.ActualWidth, 0), w.PreviewArea).X <= 0
            && w.ToggleDetails.TranslatePoint(new Point(), w.PreviewArea).X >= w.PreviewArea.ActualWidth
            && w.ToggleGallery.RenderSize == w.ToggleDetails.RenderSize
            && ToggleCenter(w.ToggleGallery).Y == ToggleCenter(w.ToggleDetails).Y
            && Math.Abs(ToggleCenter(w.ToggleGallery).X - w.GalleryColumn.ActualWidth - w.GalleryHandleColumn.ActualWidth / 2) <= 1
            && Math.Abs(ToggleCenter(w.ToggleDetails).X + w.ToggleDetails.ActualWidth / 2 - w.DetailsArea.TranslatePoint(new Point(), w.LibraryArea).X) <= 1,
            "Panel buttons sit on the separators and accept clicks");
        var originalGallery = w.GalleryColumn.ActualWidth;
        var originalDetails = w.DetailsColumn.ActualWidth;
        void TogglePanels()
        {
            var tab = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(w)!, 0, System.Windows.Input.Key.Tab)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            w.RaiseEvent(tab);
            w.UpdateLayout();
            Check(tab.Handled, "Tab handled in the library");
        }
        TogglePanels();
        Snapshot(w.Shell, "focus-group");
        Check(w.GroupHeading.TranslatePoint(new Point(), w.LibraryArea).X >= w.ToggleGallery.ActualWidth,
            "The gallery restore button clears the group heading");
        Check(CanClick(w.ToggleGallery) && CanClick(w.ToggleDetails)
            && w.ToggleGallery.TranslatePoint(new Point(w.ToggleGallery.ActualWidth, 0), w.PreviewArea).X <= 0
            && w.ToggleDetails.TranslatePoint(new Point(), w.PreviewArea).X >= w.PreviewArea.ActualWidth && w.GalleryDirection.ScaleX < 0 && w.DetailsDirection.ScaleX > 0,
            "Both edge controls stay accessible and reverse direction");
        Check(w.GalleryColumn.ActualWidth < 1 && w.DetailsColumn.ActualWidth < 1 &&
            w.GroupPanel.IsVisible && w.PreviewColumn.ActualWidth >= w.LibraryArea.ActualWidth - w.MembersColumn.ActualWidth - 2,
            $"Tab expands preview without hiding group ({w.GalleryColumn.ActualWidth}, {w.DetailsColumn.ActualWidth}, {w.GroupPanel.IsVisible}, {w.PreviewColumn.ActualWidth})");
        await SwitchAway(w.MembersList);
        await Until(() => w.IsActive && Descendants<Image>(w.MembersList).Count(image => image.Source != null) == 2,
            "Group thumbnails recover independently of hidden library");
        TogglePanels();
        Check(Math.Abs(w.GalleryColumn.ActualWidth - originalGallery) <= 1 &&
            Math.Abs(w.DetailsColumn.ActualWidth - originalDetails) <= 1, "Tab restores pane widths");
        Click(w.ToggleGallery);
        TogglePanels();
        TogglePanels();
        Check(!w.GalleryPanel.IsVisible && w.DetailsArea.IsVisible, "Tab restores one visible panel");
        Click(w.ToggleGallery);
        Click(w.ToggleDetails);
        TogglePanels();
        TogglePanels();
        Check(w.GalleryPanel.IsVisible && !w.DetailsArea.IsVisible, "Tab restores gallery only");
        Click(w.ToggleDetails);
        w.UpdateLayout();
        _ = w.Dispatcher.InvokeAsync(async () =>
        {
            var preferences = w.OwnedWindows.OfType<PreferencesWindow>().Single();
            var tabs = Descendants<TabControl>(preferences).First();
            Check((tabs.SelectedItem as TabItem)?.Header as string == "Général", "General preferences open first");
            Check(tabs.Items.Cast<TabItem>().Select(tab => tab.Header as string)
                .SequenceEqual(["Général", "Catégories", "Groupement", "Raccourcis"]), "Preference tab order");
            tabs.SelectedIndex = 1;
            preferences.UpdateLayout();
            Snapshot(preferences, "category-settings");
            tabs.SelectedIndex = 2;
            preferences.Grouping.Level = GroupingLevel.VeryHigh;
            await Task.Delay(200);
            Snapshot(preferences, "grouping-settings");
            var saving = preferences.SaveAsync();
            if (!saving.IsCompleted) { Snapshot(preferences, "grouping-saving"); }
            Check(await saving, "Save grouping preference");
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Menu(w.PreferencesMenu);
        await Until(() => w.CanClassify && w.CurrentGroupingLevel == GroupingLevel.VeryHigh, "Changing preferences reanalyzes the project");
        Click(w.PreviewBackgroundButton);
        Check(w.PreviewArea.Background == Brushes.White && w.PhotoSurface.FindResource("PhotoCanvas") == Brushes.White,
            "White background applies to the viewer and surrounding margins");
        Click(w.PreviewBackgroundButton);
        Check(w.PreviewArea.Background == w.FindResource("PhotoCanvas"), "Preview button restores dark background");
        Click(w.PreviewBackgroundButton);
        w.UpdateLayout();
        Check(w.ZoomSlider.ActualWidth <= 160 && w.PreviewBackgroundButton.IsVisible, "Preview controls fit a narrow pane");
        w.PhotoGrid.SelectedIndex = 0;
        w.UpdateLayout();
        Check(w.MembersList.Items.Count == 2, "Regrouping preserves the manual group");
        Check(new[] { w.GallerySplitter, w.MembersSplitter, w.DetailsSplitter }.All(handle =>
            Descendants<System.Windows.Shapes.Ellipse>(handle).Count() == 3), "All resize handles show three dots");
        var heights = Descendants<ThumbnailView>(w.MembersList).Where(tile => tile.IsVisible).Select(tile => tile.ActualHeight).ToArray();
        Check(heights.Length == 2 && Math.Abs(heights[0] - heights[1]) < 1, "Group frames have matching heights");
        w.Width = 1280;
        await Until(() => w.MembersColumn.ActualWidth >= 209 && w.MembersSplitter.IsVisible, "Group resize handle is available");
        var galleryWidth = w.GalleryColumn.ActualWidth;
        var groupWidth = w.MembersColumn.ActualWidth;
        var detailsWidth = w.DetailsColumn.ActualWidth;
        w.DetailsSplitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(-40, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
        w.UpdateLayout();
        Check(w.DetailsColumn.ActualWidth >= detailsWidth + 39 && Math.Abs(w.GalleryColumn.ActualWidth - galleryWidth) <= 1
            && w.MembersColumn.ActualWidth == groupWidth, "Dragging left expands only the inspector into the preview");
        TogglePanels();
        Check(!w.DetailsSplitter.IsVisible, "Hidden inspector has no resize handle");
        TogglePanels();
        Check(w.DetailsSplitter.IsVisible && w.DetailsColumn.ActualWidth >= detailsWidth + 39, "Tab restores resized inspector");
        Snapshot(w.Shell, "resized-inspector");
        w.MembersSplitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(60, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
        w.UpdateLayout();
        Check(Math.Abs(w.GalleryColumn.ActualWidth - galleryWidth) <= 1 && w.MembersColumn.ActualWidth >= groupWidth + 59,
            "Dragging the group handle expands the group independently");
        w.Width = 900;
        await Until(() => w.MembersColumn.ActualWidth < groupWidth && w.PreviewColumn.ActualWidth >= 179,
            "Group panel shrinks to preserve the preview on small screens");
        Check(w.FolderText.Text == $"Dossier importé : {new DirectoryInfo(folder).Name}", "Single import folder has a label");
        Check(w.AdvanceMenu.TranslatePoint(new Point(0, w.AdvanceMenu.ActualHeight), w.LibraryCommandBar).Y < 0,
            "Auto-advance sits above the filter bar");
        var members = w.MembersList.Items.Cast<InventoryEntry>().Select(item => item.Photo!).ToArray();
        await w.ApplyDecisionAsync(PhotoCategory.GoodToEdit, 1, members[0]);
        PhotoDecisionEditor GroupEditor() => Descendants<PhotoDecisionEditor>(w.PhotoGrid).Single(editor => editor.IsVisible);
        StarRating GroupStars() => Descendants<StarRating>(GroupEditor()).Single();
        Check(GroupStars().IsMixed && GroupStars().IsEnabled && Descendants<TextBlock>(GroupEditor())
            .Any(text => text.IsVisible && text.Text == "Divers"), "Mixed group shows editable stars and category placeholder");
        w.SetRatingFilter(0, true);
        w.PhotoGrid.SelectedIndex = 0;
        w.PhotoGrid.UpdateLayout();
        var categoryPicker = Descendants<ComboBox>(GroupEditor()).Single();
        Check(categoryPicker.IsEnabled && categoryPicker.SelectedIndex == -1 && GroupStars().IsMixed
            && w.MembersList.Items.Count == 1 && categoryPicker.ToolTip.ToString()!.Contains("1 hors filtre"),
            "Mixed decisions include the hidden group member");
        await Until(() => categoryPicker.IsLoaded, "Group editor loaded after filtering");
        categoryPicker.IsDropDownOpen = true;
        await Until(() => categoryPicker.IsDropDownOpen, "Mixed category list opens");
        categoryPicker.SelectedIndex = (int)PhotoCategory.Rejected;
        categoryPicker.IsDropDownOpen = false;
        await Until(() => w.CanClassify && members.All(photo => photo.Category == PhotoCategory.Rejected),
            "Changing a mixed category affects the entire group");
        Check(members[0].Rating == 1 && members[1].Rating == 0, "Group category preserves individual ratings");
        GroupStars().ChooseRating(4);
        await Until(() => w.CanClassify && members.All(photo => photo.Rating == 4) && w.PhotoGrid.Items.Count == 0,
            "Mixed rating applies even to the hidden member");
        await w.ReplayAsync(true);
        await w.ReplayAsync(true);
        Check(members[0].Category == PhotoCategory.GoodToEdit && members[1].Category == PhotoCategory.Unclassified
            && members[0].Rating == 1 && members[1].Rating == 0, "Undo restores mixed decisions");
        w.SetRatingFilter(0, false);
        w.PhotoGrid.SelectedIndex = 0;
        w.PhotoGrid.UpdateLayout();
        Descendants<StarRating>(w.MembersList).Last().ChooseRating(3);
        await Until(() => w.CanClassify && members.Count(photo => photo.Rating == 3) == 1, "Member rating edits only one photo");
        Menu(Command(w.BuildPhotoContextMenu(), "Dégrouper les photos"));
        await w.ContextAction;
        Check(w.PhotoGrid.Items.Count == 2, "Ungroup restores individual photos");
        w.PhotoGrid.SelectedItem = w.PhotoGrid.Items.Cast<InventoryEntry>().Single(item => item.Photo!.RawPath != null);
        File.WriteAllText(Path.Combine(folder, "A.xmp"), "sidecar");
        var step = 0;
        var renameTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        renameTimer.Tick += (_, _) =>
        {
            var rename = w.OwnedWindows.OfType<RenameWindow>().SingleOrDefault();
            if (rename is null) { return; }
            if (rename.OwnedWindows.Cast<Window>().FirstOrDefault() is { } confirmation)
            {
                if (step is not (1 or 3)) { return; }
                Check(HasThemedCaption(confirmation) && HasThemedCaption(rename) && w.DialogBackdrop.IsVisible
                    && rename.Template.FindName("DialogBackdrop", rename) is Border { IsVisible: true },
                    "Nested rename confirmation dims both owners");
                Check(Descendants<TextBlock>(confirmation).Any(text => text.Text.Contains("3 fichiers")), "Rename counts JPEG, RAW and XMP");
                var confirm = step == 3;
                step++;
                if (confirm) { renameTimer.Stop(); }
                Click(Descendants<Button>(confirmation).Single(button => button.Content as string == (confirm ? "Confirmer" : "Annuler")));
            }
            else if ((step == 0 || step == 2) && ((UIElement)rename.Content).IsEnabled)
            {
                Check(File.Exists(Path.Combine(folder, "A.jpg")), "No changes before rename confirmation");
                step++;
                Descendants<TextBox>(rename).Single().Text = "Essai";
                _ = rename.Dispatcher.InvokeAsync(() => Click(Descendants<Button>(rename).Single(button => button.Content as string == "Renommer")));
            }
        };
        renameTimer.Start();
        Menu(Command(w.BuildPhotoContextMenu(), "Renommer…"));
        await w.ContextAction;
        Check(step == 4 && new[] { ".jpg", ".raf", ".xmp" }.All(ext => File.Exists(Path.Combine(folder, "Essai" + ext))), "Rename complete");
        w.Width = 1250;
        w.GalleryColumn.Width = new GridLength(550);
        w.UpdateLayout();
        Check(w.GalleryColumn.ActualWidth >= 500 && w.RatingFilters.ActualWidth is > 0 and <= 186,
            "Rating filters remain compact in a wide library");
        Snapshot(w.Shell, "wide-filters");
        Check(w.ZoomSlider.ActualWidth is > 0 and <= 160 &&
            Math.Abs(w.ZoomText.TranslatePoint(new Point(w.ZoomText.ActualWidth, 0), w.SingleActions).X - w.SingleActions.ActualWidth) < 2,
            "Zoom stays compact and right-aligned");
        w.Close();
        await Until(() => !w.IsVisible, "Closed");
        var reopened = Create();
        Check(reopened.PreviewArea.Background == Brushes.White, "White preview survives restart");
        reopened.Close();
    }
}
