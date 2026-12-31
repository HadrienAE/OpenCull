using System.Text.Json;
using OpenCull.Core;

namespace OpenCull.Persistence;

public sealed class UserCategorySettingsStore(string path)
{
    private string? _loadedContent;
    private bool _loaded;
    public bool ExportRatings { get; private set; } = true;
    public bool KeepOriginals { get; private set; } = true;
    public IReadOnlySet<string> RemovedIds { get; private set; } = new HashSet<string>();
    public IReadOnlyList<CategoryDefinition> Load(IReadOnlyList<CategoryDefinition>? fallback = null)
    {
        _loadedContent = File.Exists(path) ? File.ReadAllText(path) : null;
        var settings = _loadedContent is null ? new Settings(1, fallback ?? CategoryDefinitions.Defaults)
            : JsonSerializer.Deserialize<Settings>(_loadedContent) ?? throw new InvalidDataException(UiText.Get("Réglages illisibles."));
        if (settings.Version != 1) { throw new InvalidDataException(UiText.Get("Version de réglages non prise en charge.")); }
        if (settings.Categories is null || settings.Categories.Any(category => category is null))
        { throw new InvalidDataException(UiText.Get("Liste de catégories illisible.")); }
        // Older profiles resolved bare subfolders against the import root. Keep the
        // original JSON for concurrency checks until the user actually saves settings.
        if (_loadedContent is not null)
        {
            settings = settings with { Categories = settings.Categories.Select(UpgradeDestination).ToArray() };
        }
        CategoryDefinitions.Validate(settings.Categories, checkDestinations: false);
        ExportRatings = settings.ExportRatings;
        KeepOriginals = settings.KeepOriginals;
        RemovedIds = (settings.RemovedIds ?? []).ToHashSet(StringComparer.Ordinal);
        if (RemovedIds.Any(id => !Guid.TryParseExact(id, "N", out _) || settings.Categories.Any(category => category.Id == id)))
        { throw new InvalidDataException(UiText.Get("Liste de catégories supprimées incohérente.")); }
        _loaded = true;
        return settings.Categories;
    }

    private static CategoryDefinition UpgradeDestination(CategoryDefinition category)
    {
        var folder = category.Destination;
        if (string.IsNullOrWhiteSpace(folder) || Path.IsPathRooted(folder) || ValidationPaths.IsDestination(folder))
        { return category; }

        var relative = "./" + folder;
        return ValidationPaths.IsDestination(relative) ? category with { Destination = relative } : category;
    }

    public Task SaveAsync(IReadOnlyList<CategoryDefinition> categories, IReadOnlySet<string>? removedIds = null, bool keepOriginals = true, bool? exportRatings = null) => Task.Run(() =>
    {
        CategoryDefinitions.Validate(categories);
        if (!_loaded) { throw new InvalidOperationException(UiText.Get("Chargez les réglages avant de les enregistrer.")); }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = File.Exists(path) ? File.ReadAllText(path) : null;
        if (current != _loadedContent) { throw new IOException(UiText.Get("Les réglages ont changé dans une autre instance. Redémarrez l'application avant de les modifier à nouveau.")); }
        var removed = removedIds ?? RemovedIds;
        if (removed.Any(id => !Guid.TryParseExact(id, "N", out _) || categories.Any(category => category.Id == id)))
        { throw new ArgumentException(UiText.Get("Liste de catégories supprimées incohérente.")); }
        var json = JsonSerializer.Serialize(new Settings(1, categories, removed.ToArray(), keepOriginals, exportRatings ?? ExportRatings), new JsonSerializerOptions { WriteIndented = true });
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(output, leaveOpen: true))
        {
            writer.Write(json); writer.Flush(); output.Flush(true);
        }
        if (File.Exists(path)) { File.Replace(temporary, path, path + ".backup", ignoreMetadataErrors: false); }
        else { File.Move(temporary, path, overwrite: false); }
        _loadedContent = json;
        ExportRatings = exportRatings ?? ExportRatings;
        KeepOriginals = keepOriginals;
        RemovedIds = removed.ToHashSet(StringComparer.Ordinal);
    });

    private sealed record Settings(int Version, IReadOnlyList<CategoryDefinition> Categories, IReadOnlyList<string>? RemovedIds = null, bool KeepOriginals = true, bool ExportRatings = true);
}

public sealed class CategoryPreferences
{
    private readonly UserCategorySettingsStore? _store;
    public CategoryPreferences(UserCategorySettingsStore? store = null, IReadOnlyList<CategoryDefinition>? fallback = null)
    {
        _store = store;
        Categories = store?.Load(fallback) ?? fallback ?? CategoryDefinitions.Defaults;
        ExportRatings = store?.ExportRatings ?? true;
        KeepOriginals = store?.KeepOriginals ?? true;
        RemovedIds = store?.RemovedIds ?? new HashSet<string>();
    }
    public bool ExportRatings { get; private set; } = true;
    public IReadOnlyList<CategoryDefinition> Categories { get; private set; }
    public bool KeepOriginals { get; private set; } = true;
    public IReadOnlySet<string> RemovedIds { get; private set; }
    public async Task SaveAsync(IReadOnlyList<CategoryDefinition> categories, bool? keepOriginals = null, bool? exportRatings = null)
    {
        CategoryDefinitions.Validate(categories, checkDestinations: false);
        var snapshot = categories.ToArray();
        var ids = snapshot.Select(category => category.Id).ToHashSet(StringComparer.Ordinal);
        var removed = RemovedIds.Concat(Categories.Where(category => !ids.Contains(category.Id)).Select(category => category.Id)).ToHashSet(StringComparer.Ordinal);
        removed.ExceptWith(ids);
        if (_store is not null) { await _store.SaveAsync(snapshot, removed, keepOriginals ?? KeepOriginals, exportRatings); }
        ExportRatings = exportRatings ?? ExportRatings;
        KeepOriginals = keepOriginals ?? KeepOriginals;
        Categories = snapshot;
        RemovedIds = removed;
    }
}
