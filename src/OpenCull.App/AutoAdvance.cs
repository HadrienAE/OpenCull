using OpenCull.Core;
namespace OpenCull.App;

public enum AutoAdvance { Off, Category, Rating, Both }

public static class AdvanceOptions
{
    public static string Help => UiText.Get("Passe à la photo suivante après l’attribution d’une catégorie ou d’une note. « Les deux » attend que la photo ait une catégorie et une note.");
    internal static readonly (AutoAdvance Mode, string Label)[] Choices =
    [
        (AutoAdvance.Off, UiText.Get("Désactivée")),
        (AutoAdvance.Category, UiText.Get("Catégorie")),
        (AutoAdvance.Rating, UiText.Get("Note")),
        (AutoAdvance.Both, UiText.Get("Les deux"))
    ];
}
