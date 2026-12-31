using OpenCull.Core;
using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace OpenCull.App;

[Flags]
public enum ShortcutContext { Library = 1, Viewer = 2, Comparison = 4, Stack = 8, All = 15 }

public sealed record ShortcutGesture(Key Key, ModifierKeys Modifiers = ModifierKeys.None)
{
    public override string ToString()
    {
        var modifiers = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) { modifiers.Add("Ctrl"); }
        if (Modifiers.HasFlag(ModifierKeys.Alt)) { modifiers.Add("Alt"); }
        if (Modifiers.HasFlag(ModifierKeys.Shift)) { modifiers.Add(UiText.Get("Maj")); }
        modifiers.Add(Key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)Key - (int)Key.D0).ToString(),
            Key.Left => "←",
            Key.Right => "→",
            Key.Up => "↑",
            Key.Down => "↓",
            Key.Space => UiText.Get("Espace"),
            Key.Home => UiText.Get("Début"),
            Key.End => UiText.Get("Fin"),
            Key.Escape => UiText.Get("Échap"),
            Key.Add => UiText.Get("+ (pavé num.)"),
            Key.Subtract => UiText.Get("− (pavé num.)"),
            Key.OemPlus => "+",
            Key.OemMinus => "−",
            _ => new KeyConverter().ConvertToString(Key) ?? Key.ToString()
        });
        return string.Join("+", modifiers);
    }
}

public sealed record ShortcutAction(string Id, string Section, string Label, ShortcutContext Context, params ShortcutGesture[] Defaults);

/// <summary>Application gestures share identifiers across capture, validation and contextual dispatch.</summary>
public sealed class KeyboardShortcuts
{
    public static KeyboardShortcuts Current { get; private set; } = new();
    public static IReadOnlyList<ShortcutAction> Actions { get; } = CreateActions();
    private Dictionary<string, ShortcutGesture?[]> _overrides = new(StringComparer.Ordinal);
    private readonly string? _path;
    private string? _loadedContent;

    public KeyboardShortcuts(string? path = null)
    {
        _path = path;
        if (path is not null && File.Exists(path))
        {
            _loadedContent = File.ReadAllText(path);
            _overrides = JsonSerializer.Deserialize<Dictionary<string, ShortcutGesture?[]>>(_loadedContent)
                ?? throw new InvalidDataException(UiText.Get("Raccourcis illisibles."));
            // F1 now opens help. Keep the other slot and all unrelated assignments.
            foreach (var slots in _overrides.Values)
            {
                if (slots is null) { continue; }
                for (int i = 0; i < slots.Length; i++)
                {
                    if (slots[i] is { Key: Key.F1, Modifiers: ModifierKeys.None }) { slots[i] = null; }
                }
            }
            // A saved custom binding takes precedence over a newly introduced rating default.
            foreach (var action in Actions.Where(item => item.Id.StartsWith("rating", StringComparison.Ordinal)))
            {
                if (!_overrides.ContainsKey(action.Id) && _overrides.Values.Any(slots => slots?.Contains(action.Defaults[0]) == true))
                { _overrides[action.Id] = []; }
            }
            Validate(_overrides);
        }
    }

    public static void Initialize(string path) => Current = new KeyboardShortcuts(path);
    public Dictionary<string, ShortcutGesture?[]> Snapshot() => _overrides.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    public IReadOnlyList<ShortcutGesture> Gestures(string id) => GetSlots(id, _overrides).OfType<ShortcutGesture>().ToArray();
    public string Hint(string id) => string.Join(" / ", Gestures(id).Select(gesture => gesture.ToString()));

    internal string Describe(string id, string description) =>
        Hint(id) is { Length: > 0 } keys ? $"{keys} - {description}" : description;

    internal static int ToggleRating(int requested, IEnumerable<int> ratings) =>
        requested == 0 || ratings.All(rating => rating == requested) ? 0 : requested;

    public string? Resolve(Key key, ModifierKeys modifiers, ShortcutContext context)
    {
        if ((context & ShortcutContext.All) == 0) { return null; }
        var gesture = new ShortcutGesture(key, modifiers);
        var match = Actions.FirstOrDefault(action => (action.Context & context) != 0 && (_overrides.TryGetValue(action.Id, out var saved) ? saved : action.Defaults).Contains(gesture));
        if (match is not null) { return match.Id; }

        // Physical equivalents do not occupy the optional second shortcut.
        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            var number = (int)key - (int)Key.NumPad0;
            var id = modifiers switch
            {
                ModifierKeys.None => $"category{number}",
                ModifierKeys.Control when number <= 5 => $"rating{number}",
                _ => null
            };
            if (id is not null && GetSlots(id, _overrides).Contains(new ShortcutGesture((Key)((int)Key.D0 + number), modifiers)))
            { return id; }
        }
        if (modifiers is ModifierKeys.None or ModifierKeys.Shift && key is Key.OemPlus or Key.OemMinus)
        {
            var zoom = key == Key.OemPlus ? "zoomIn" : "zoomOut";
            if (GetSlots(zoom, _overrides).Contains(new ShortcutGesture(key == Key.OemPlus ? Key.Add : Key.Subtract))) { return zoom; }
        }
        return null;
    }

    public static IReadOnlyList<ShortcutGesture?> GetSlots(string id, IReadOnlyDictionary<string, ShortcutGesture?[]> overrides) =>
        overrides.TryGetValue(id, out var gestures) ? gestures : Actions.Single(action => action.Id == id).Defaults;

    public static Dictionary<string, ShortcutGesture?[]> EditSlot(IReadOnlyDictionary<string, ShortcutGesture?[]> draft,
        string id, int index, ShortcutGesture? gesture)
    {
        if (index is < 0 or > 1) { throw new ArgumentOutOfRangeException(nameof(index)); }
        var slots = GetSlots(id, draft);
        ShortcutGesture?[] updated = [slots.ElementAtOrDefault(0), slots.ElementAtOrDefault(1)];
        updated[index] = gesture;
        var result = new Dictionary<string, ShortcutGesture?[]>(draft, StringComparer.Ordinal);
        result[id] = updated[1] is not null ? updated : updated[0] is not null ? [updated[0]] : [];
        Validate(result);
        return result;
    }

    public static bool IsReserved(ShortcutGesture gesture) => gesture.Key is Key.Tab or Key.F4 or Key.System
        || gesture is { Key: Key.F1, Modifiers: ModifierKeys.None }
        || gesture.Modifiers.HasFlag(ModifierKeys.Windows)
        || (gesture.Modifiers.HasFlag(ModifierKeys.Control)
            && gesture.Key is Key.S or Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.A or Key.O or Key.N or Key.F4)
        || gesture.Key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    public static void Validate(IReadOnlyDictionary<string, ShortcutGesture?[]> overrides)
    {
        foreach (var pair in overrides)
        {
            if (!Actions.Any(action => action.Id == pair.Key) || pair.Value is null || pair.Value.Length > 2)
            { throw new InvalidDataException(UiText.Get("Action de raccourci inconnue.")); }
        }
        var assigned = new List<(ShortcutAction Action, ShortcutGesture Gesture)>();
        foreach (var action in Actions)
        {
            foreach (var gesture in GetSlots(action.Id, overrides).OfType<ShortcutGesture>())
            {
                if (!Enum.IsDefined(gesture.Key) || (gesture.Modifiers & ~(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)) != 0
                    || IsReserved(gesture))
                { throw new InvalidDataException(UiText.Format($"Raccourci réservé ou non pris en charge : {action.Label}.")); }
                var conflict = assigned.FirstOrDefault(item => item.Gesture == gesture
                    && (item.Action.Context & action.Context) != 0);
                if (conflict.Action == action) { throw new InvalidDataException(UiText.Get("Ce raccourci est déjà attribué à cette action.")); }
                if (conflict.Action is not null)
                { throw new InvalidDataException(UiText.Format($"Conflit : {action.Label} et {conflict.Action.Label} ({gesture}).")); }
                assigned.Add((action, gesture));
            }
        }
    }

    public void Save(IReadOnlyDictionary<string, ShortcutGesture?[]> overrides)
    {
        Validate(overrides);
        var snapshot = overrides.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
        if (_path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            using var lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            if ((File.Exists(_path) ? File.ReadAllText(_path) : null) != _loadedContent)
            { throw new IOException(UiText.Get("Les raccourcis ont changé dans une autre instance. Redémarrez l'application.")); }
            var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(output, leaveOpen: true))
                { writer.Write(json); writer.Flush(); output.Flush(true); }
                if (File.Exists(_path)) { File.Replace(temporary, _path, _path + ".backup"); }
                else { File.Move(temporary, _path); }
            }
            finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
            _loadedContent = json;
        }
        _overrides = snapshot;
    }

    private static IReadOnlyList<ShortcutAction> CreateActions()
    {
        var actions = new List<ShortcutAction>
        {
            new("previous", UiText.Get("Navigation"), UiText.Get("Photo précédente"), ShortcutContext.Library, new ShortcutGesture(Key.Left)),
            new("next", UiText.Get("Navigation"), UiText.Get("Photo suivante"), ShortcutContext.Library, new ShortcutGesture(Key.Right)),
            new("rowPrevious", UiText.Get("Navigation"), UiText.Get("Ligne précédente"), ShortcutContext.Library, new ShortcutGesture(Key.Up)),
            new("rowNext", UiText.Get("Navigation"), UiText.Get("Ligne suivante"), ShortcutContext.Library, new ShortcutGesture(Key.Down)),
            new("fullScreen", UiText.Get("Visualisation"), UiText.Get("Plein écran"), ShortcutContext.All, new ShortcutGesture(Key.F11)),
            new("fit", UiText.Get("Visualisation"), UiText.Get("Ajuster et centrer"), ShortcutContext.All, new ShortcutGesture(Key.Space)),
            new("native", UiText.Get("Visualisation"), UiText.Get("Taille réelle"), ShortcutContext.All, new ShortcutGesture(Key.End)),
            new("zoomIn", UiText.Get("Visualisation"), UiText.Get("Zoomer"), ShortcutContext.All, new ShortcutGesture(Key.Add)),
            new("zoomOut", UiText.Get("Visualisation"), UiText.Get("Dézoomer"), ShortcutContext.All, new ShortcutGesture(Key.Subtract)),
            new("panLeft", UiText.Get("Visualisation"), UiText.Get("Déplacer la vue à gauche"), ShortcutContext.Viewer | ShortcutContext.Comparison, new ShortcutGesture(Key.Left)),
            new("panRight", UiText.Get("Visualisation"), UiText.Get("Déplacer la vue à droite"), ShortcutContext.Viewer | ShortcutContext.Comparison, new ShortcutGesture(Key.Right)),
            new("panUp", UiText.Get("Visualisation"), UiText.Get("Déplacer la vue vers le haut"), ShortcutContext.Viewer | ShortcutContext.Comparison | ShortcutContext.Stack, new ShortcutGesture(Key.Up)),
            new("panDown", UiText.Get("Visualisation"), UiText.Get("Déplacer la vue vers le bas"), ShortcutContext.Viewer | ShortcutContext.Comparison | ShortcutContext.Stack, new ShortcutGesture(Key.Down)),
            new("toggle", UiText.Get("Comparaison"), UiText.Get("Alterner A et B"), ShortcutContext.Comparison | ShortcutContext.Stack, new ShortcutGesture(Key.T)),
            new("exitComparison", UiText.Get("Comparaison"), UiText.Get("Quitter la comparaison"), ShortcutContext.Comparison | ShortcutContext.Stack, new ShortcutGesture(Key.Escape)),
            new("stackPrevious", UiText.Get("Comparaison de groupe"), UiText.Get("Candidate précédente"), ShortcutContext.Stack, new ShortcutGesture(Key.Left)),
            new("stackNext", UiText.Get("Comparaison de groupe"), UiText.Get("Candidate suivante"), ShortcutContext.Stack, new ShortcutGesture(Key.Right)),
            new("stackPromote", UiText.Get("Comparaison de groupe"), UiText.Get("Remplacer A par B et rejeter A"), ShortcutContext.Stack, new ShortcutGesture(Key.Enter)),
            new("stackKeep", UiText.Get("Comparaison de groupe"), UiText.Get("Conserver uniquement la référence"), ShortcutContext.Stack),
            new("markA", UiText.Get("Comparaison"), UiText.Get("Définir ou retirer la référence (A)"), ShortcutContext.Library | ShortcutContext.Viewer, new ShortcutGesture(Key.A)),
            new("markB", UiText.Get("Comparaison"), UiText.Get("Définir ou retirer la candidate (B)"), ShortcutContext.Library | ShortcutContext.Viewer, new ShortcutGesture(Key.B)),
            new("compare", UiText.Get("Comparaison"), UiText.Get("Comparer la sélection ou A et B"), ShortcutContext.Library | ShortcutContext.Viewer, new ShortcutGesture(Key.C)),
            new("mosaic", UiText.Get("Photothèque"), UiText.Get("Vue mosaïque"), ShortcutContext.Library),
            new("list", UiText.Get("Photothèque"), UiText.Get("Vue liste"), ShortcutContext.Library),
        };
        for (var value = 0; value <= 9; value++)
        {
            actions.Add(new($"category{value}", UiText.Get("Classement"), value == 0 ? UiText.Get("Sans catégorie") : UiText.Format($"Catégorie {value}"), ShortcutContext.All,
                new ShortcutGesture((Key)((int)Key.D0 + value))));
        }
        for (var value = 0; value <= 5; value++)
        {
            actions.Add(new($"rating{value}", UiText.Get("Notes"), value switch { 0 => UiText.Get("Retirer la note"), 1 => UiText.Get("1 étoile"), _ => UiText.Format($"{value} étoiles") },
                ShortcutContext.All, new ShortcutGesture((Key)((int)Key.D0 + value), ModifierKeys.Control)));
        }
        return actions;
    }
}
