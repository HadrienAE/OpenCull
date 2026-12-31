using System.Globalization;
using System.Text.Json;

namespace OpenCull.Core;

/// <summary>French source strings are stable keys. User input is formatted only after lookup.</summary>
public static class UiText
{
    private static IReadOnlyDictionary<string, string> _catalog = new Dictionary<string, string>();
    public static string Language { get; private set; } = "fr";
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("fr-FR");

    public static void Initialize(string language)
    {
        Language = language is "en" or "zh-Hans" ? language : "fr";
        Culture = CultureInfo.GetCultureInfo(Language switch
        {
            "en" => "en-US",
            "zh-Hans" => "zh-CN",
            _ => "fr-FR"
        });
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        _catalog = Load(Language);
    }

    public static IReadOnlyDictionary<string, string> Load(string language)
    {
        if (language == "fr") { return new Dictionary<string, string>(); }
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream($"OpenCull.Core.Languages.{language}.json")
            ?? throw new InvalidDataException(language);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    public static string Get(string source) => _catalog.GetValueOrDefault(source, source);
    public static string Format(FormattableString source) =>
        string.Format(Culture, Get(source.Format), source.GetArguments());
}
