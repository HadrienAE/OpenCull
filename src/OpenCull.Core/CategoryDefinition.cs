namespace OpenCull.Core;

[Flags]
public enum PhotoFiles { None = 0, Jpeg = 1, Raw = 2, Pair = Jpeg | Raw }

public sealed record CategoryDefinition(string Id, string Name, PhotoFiles Move, PhotoFiles Delete, string? Destination = null)
{
    // Do not translate arbitrary names supplied by a photographer.
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => CategoryDefinitions.Defaults.Any(item => item.Id == Id && item.Name == Name)
        ? UiText.Get(Name) : Name;
}

public static class CategoryDefinitions
{
    public const int Maximum = 9;
    public static string LegacyId(PhotoCategory category) => $"0000000000000000000000000000000{(int)category}";
    public static IReadOnlyList<CategoryDefinition> Defaults =>
    [
        new(LegacyId(PhotoCategory.Rejected), "Supprimer", PhotoFiles.None, PhotoFiles.Pair),
        new(LegacyId(PhotoCategory.JpegOnly), "Conserver JPEG", PhotoFiles.Jpeg, PhotoFiles.Raw),
        new(LegacyId(PhotoCategory.GoodToEdit), "À retoucher", PhotoFiles.Raw, PhotoFiles.Jpeg),
    ];

    public static void Validate(IReadOnlyList<CategoryDefinition> categories, bool checkDestinations = true)
    {
        ArgumentNullException.ThrowIfNull(categories);
        if (categories.Count > Maximum) { throw new ArgumentException(UiText.Get("Neuf catégories au maximum.")); }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var category in categories)
        {
            if (!Guid.TryParseExact(category.Id, "N", out _) || !ids.Add(category.Id) || string.IsNullOrWhiteSpace(category.Name))
            { throw new ArgumentException(UiText.Get("Chaque catégorie doit avoir un identifiant unique et un nom non vide.")); }
            if ((int)category.Move is < 0 or > 3 || (int)category.Delete is < 0 or > 3 || (category.Move & category.Delete) != 0)
            { throw new ArgumentException(UiText.Get("Un même fichier ne peut pas être déplacé et supprimé.")); }
            if (!checkDestinations || string.IsNullOrWhiteSpace(category.Destination)) { continue; }
            if (!ValidationPaths.IsDestination(category.Destination))
            { throw new ArgumentException(UiText.Format($"« {category.DisplayName} » — indiquez un chemin complet ou un sous-dossier comme ./Export.")); }
            if (Path.IsPathFullyQualified(category.Destination)) { _ = Path.GetFullPath(category.Destination); }
        }
    }

    public static void Reconcile(SessionDocument document, IReadOnlyList<CategoryDefinition> categories, IReadOnlySet<string>? removedIds = null)
    {
        var indices = categories.Select((category, index) => (category.Id, Code: (PhotoCategory)(index + 1)))
            .ToDictionary(item => item.Id, item => item.Code, StringComparer.Ordinal);
        foreach (var entry in document.Entries)
        {
            if (entry.Photo is not { } photo) { continue; }
            var code = photo.CategoryId is { } id ? indices.GetValueOrDefault(id) : PhotoCategory.Unclassified;
            var idToKeep = code == PhotoCategory.Unclassified && (removedIds is null || photo.CategoryId is { } previous && removedIds.Contains(previous)) ? null : photo.CategoryId;
            photo.AssignCategory(code, idToKeep);
        }
    }
}

public sealed record PhotoDecision(string Path, PhotoCategory Category, int Rating, string? CategoryId);
