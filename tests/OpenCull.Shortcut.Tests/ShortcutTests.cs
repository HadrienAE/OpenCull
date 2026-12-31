using System.IO;
using System.Windows.Input;
using OpenCull.App;
using Xunit;

namespace OpenCull.Shortcut.Tests;

public sealed class ShortcutTests
{
    [Fact]
    public void DefaultsLeaveSecondaryFreeAndAcceptNumpad()
    {
        var keys = new KeyboardShortcuts();
        Assert.True(KeyboardShortcuts.IsReserved(new ShortcutGesture(Key.F1)));
        Assert.False(KeyboardShortcuts.IsReserved(new ShortcutGesture(Key.F1, ModifierKeys.Control)));
        KeyboardShortcuts.Validate(keys.Snapshot());
        Assert.All(KeyboardShortcuts.Actions, action => Assert.True(action.Defaults.Length <= 1));
        for (var i = 0; i <= 5; i++)
        {
            foreach (var key in new[] { Key.D0 + i, Key.NumPad0 + i })
            {
                Assert.Equal($"category{i}", keys.Resolve(key, ModifierKeys.None, ShortcutContext.Library));
                Assert.Equal($"rating{i}", keys.Resolve(key, ModifierKeys.Control, ShortcutContext.Viewer));
            }
        }
        Assert.Equal("fullScreen", keys.Resolve(Key.F11, ModifierKeys.None, ShortcutContext.Library));
        Assert.Equal("zoomIn", keys.Resolve(Key.OemPlus, ModifierKeys.Shift, ShortcutContext.Library));
    }

    [Fact]
    public void RatingTogglesOnlyForUniformSelection()
    {
        Assert.Equal(0, KeyboardShortcuts.ToggleRating(3, [3]));
        Assert.Equal(3, KeyboardShortcuts.ToggleRating(3, [0]));
        Assert.Equal(0, KeyboardShortcuts.ToggleRating(3, [3, 3]));
        Assert.Equal(3, KeyboardShortcuts.ToggleRating(3, [3, 2]));
        Assert.Equal(0, KeyboardShortcuts.ToggleRating(0, [3, 2]));
    }

    [Fact]
    public void SecondarySurvivesPrimaryRemovalAndReload()
    {
        var dir = Directory.CreateTempSubdirectory("OpenCull-keys-");
        try
        {
            var path = Path.Combine(dir.FullName, "shortcuts.json");
            var keys = new KeyboardShortcuts(path);
            var draft = KeyboardShortcuts.EditSlot(keys.Snapshot(), "rating3", 1, new(Key.F8));
            keys.Save(draft);
            Assert.Equal("rating3", keys.Resolve(Key.D3, ModifierKeys.Control, ShortcutContext.Library));
            Assert.Equal("rating3", keys.Resolve(Key.F8, ModifierKeys.None, ShortcutContext.Library));
            keys.Save(KeyboardShortcuts.EditSlot(draft, "rating3", 0, null));
            keys = new KeyboardShortcuts(path);
            Assert.Null(keys.Resolve(Key.D3, ModifierKeys.Control, ShortcutContext.Library));
            Assert.Null(KeyboardShortcuts.GetSlots("rating3", keys.Snapshot())[0]);
            Assert.Equal("rating3", keys.Resolve(Key.F8, ModifierKeys.None, ShortcutContext.Library));
            Assert.Throws<InvalidDataException>(() => KeyboardShortcuts.EditSlot(keys.Snapshot(), "next", 1, new(Key.F8)));
            Assert.Throws<InvalidDataException>(() => KeyboardShortcuts.EditSlot(keys.Snapshot(), "rating3", 0, new(Key.F8)));
            Assert.Throws<InvalidDataException>(() => KeyboardShortcuts.EditSlot(keys.Snapshot(), "rating3", 0, new(Key.S, ModifierKeys.Control)));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExistingCustomCtrlDigitHasPriority()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { next = new[] { new ShortcutGesture(Key.D2, ModifierKeys.Control) } }));
            var keys = new KeyboardShortcuts(path);
            Assert.Equal("next", keys.Resolve(Key.D2, ModifierKeys.Control, ShortcutContext.Library));
            Assert.Empty(keys.Gestures("rating2"));
        }
        finally { File.Delete(path); }
    }
}
