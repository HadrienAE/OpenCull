using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Input;
using OpenCull.App;
using OpenCull.Core;

namespace OpenCull.Core.Tests;

/// <summary>One STA application owns WPF resources; every scenario gets a disposable user profile.</summary>
internal static class UiTestHost
{
    private static readonly Lazy<Task<Dispatcher>> DispatcherTask = new(Start);

    private static Task<Dispatcher> Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenCull;component/Themes/Studio.xaml", UriKind.Relative) });
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                ready.SetResult(app.Dispatcher);
                app.Run();
            }
            catch (Exception exception) { ready.TrySetException(exception); }
        })
        { IsBackground = true, Name = "OpenCull regression UI" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    internal static async Task RunAsync(Func<Task> action)
    {
        var dispatcher = await DispatcherTask.Value;
        await (await dispatcher.InvokeAsync(async () =>
        {
            var profile = Directory.CreateTempSubdirectory("OpenCull-TestProfile-");
            var previous = MainWindow.ProfileDirectory;
            var bindings = KeyboardShortcuts.Current.Snapshot();
            try
            {
                MainWindow.ProfileDirectory = profile.FullName;
                File.WriteAllText(Path.Combine(profile.FullName, "tour.seen"), "1");
                await action();
            }
            finally
            {
                foreach (Window window in Application.Current.Windows.Cast<Window>().ToArray())
                {
                    if (window is MainWindow main)
                    {
                        main.UnsavedProjectPrompt = () => MessageBoxResult.No;
                        // Failure-injection scenarios may deliberately leave saving unavailable.
                        if (!await main.FlushSavesAsync())
                        {
                            (typeof(MainWindow).GetField("_project", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main) as IDisposable)?.Dispose();
                            typeof(MainWindow).GetField("_closeApproved", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(main, true);
                        }
                    }
                    window.Close();
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                KeyboardShortcuts.Current.Save(bindings);
                MainWindow.ProfileDirectory = previous;
                ThemePalette.Set(AppTheme.Argent);
                if (!profile.FullName.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
                { throw new InvalidOperationException("Test profile escaped the temporary directory."); }
                profile.Delete(true);
            }
        }));
    }

    internal static Task CreateDraftAsync(MainWindow window, string folder)
    {
        // Exercise the current draft workflow without automating native folder/save dialogs.
        var method = typeof(MainWindow).GetMethod("CreateDraftProjectAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (Task)method.Invoke(window, [new ImportFolder[] { new(Path.GetFullPath(folder), false) },
            RegressionData.Categories, false, GroupingLevel.High])!;
    }

    internal static void SetTheme(MainWindow window, AppTheme theme) =>
        window.ThemeMenu.Items.Cast<MenuItem>().Single(item => Equals(item.Tag, theme))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    internal static IReadOnlyList<InventoryEntry> Inventory(MainWindow window) =>
        Document(window).Entries;

    internal static SessionDocument Document(MainWindow window) =>
        (SessionDocument)typeof(MainWindow).GetField("_lastDocument", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;

    internal static T[] Descendants<T>(DependencyObject root) where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root)).SelectMany(index =>
        {
            var child = VisualTreeHelper.GetChild(root, index);
            return (child is T match ? new[] { match } : []).Concat(Descendants<T>(child));
        }).ToArray();

    internal static PhotoDecisionEditor Editor(MainWindow window)
    {
        var members = window.MembersList;
        var list = members.SelectedItem is not null ? members : window.PhotoGrid;
        list.ScrollIntoView(list.SelectedItem); window.UpdateLayout();
        var container = (DependencyObject)list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem);
        return Descendants<PhotoDecisionEditor>(container).Single();
    }

    internal static StarRating Stars(MainWindow window) => Descendants<StarRating>(Editor(window)).Single();
    internal static ComboBox Category(MainWindow window)
    {
        var box = Descendants<ComboBox>(Editor(window)).Single();
        return box;
    }

    internal static TextBox InputField(MainWindow window)
    {
        var field = new TextBox { Width = 100, Height = 24 };
        window.Shell.Children.Add(field);
        return field;
    }

    internal static MenuItem Compare(MainWindow window) => ((MenuItem)window.BuildPhotoContextMenu().Items
        .Cast<object>().OfType<MenuItem>().Single(item => Equals(item.Header, "Comparer"))).Items.OfType<MenuItem>().First();

    internal static void Next(MainWindow window) => window.PhotoGrid.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
        PresentationSource.FromVisual(window), Environment.TickCount, Key.Right)
    { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    internal static void ForceClose(MainWindow window)
    {
        (typeof(MainWindow).GetField("_project", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window) as IDisposable)?.Dispose();
        typeof(MainWindow).GetField("_closeApproved", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, true);
        window.Close();
    }
}
