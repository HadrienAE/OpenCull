using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.Core.Tests;

/// <summary>Explicit custom categories keep four-slot regression scenarios independent of product defaults.</summary>
internal static class RegressionData
{
    internal static IReadOnlyList<CategoryDefinition> Categories =>
    [
        new(CategoryDefinitions.LegacyId(PhotoCategory.Rejected), "Rejetée", PhotoFiles.None, PhotoFiles.Pair),
        new(CategoryDefinitions.LegacyId(PhotoCategory.JpegOnly), "JPEG seul", PhotoFiles.Jpeg, PhotoFiles.Raw),
        new(CategoryDefinitions.LegacyId(PhotoCategory.GoodToEdit), "Bien à retoucher", PhotoFiles.Pair, PhotoFiles.None),
        new(CategoryDefinitions.LegacyId(PhotoCategory.BestToEdit), "Meilleures à retoucher", PhotoFiles.Pair, PhotoFiles.None),
    ];

    internal static CategoryPreferences Preferences()
    {
        var preferences = new CategoryPreferences();
        preferences.SaveAsync(Categories, false).GetAwaiter().GetResult();
        return preferences;
    }
}
