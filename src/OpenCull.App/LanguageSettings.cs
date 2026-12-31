using System.Globalization;
using System.IO;

namespace OpenCull.App;

internal static class LanguageSettings
{
    internal static readonly IReadOnlyDictionary<string, string> Choices = new Dictionary<string, string>
    {
        ["fr"] = "Français",
        ["en"] = "English",
        ["zh-Hans"] = "简体中文"
    };

    private static string FilePath => Path.Combine(MainWindow.ProfileDirectory, "language.txt");

    // Capture the Windows display language before the application applies an override.
    internal static string SystemLanguage { get; } = DetectLanguage(CultureInfo.CurrentUICulture);

    public static string Read()
    {
        try
        {
            var code = File.ReadAllText(FilePath).Trim();
            if (Choices.ContainsKey(code)) { return code; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable preference should not prevent startup.
        }

        return SystemLanguage;
    }

    internal static string DetectLanguage(CultureInfo displayCulture)
    {
        for (var culture = displayCulture; culture.Name.Length > 0; culture = culture.Parent)
        {
            if (Choices.ContainsKey(culture.Name)) { return culture.Name; }
        }

        return "en";
    }

    public static void Save(string code)
    {
        if (!Choices.ContainsKey(code)) { throw new ArgumentOutOfRangeException(nameof(code)); }
        Directory.CreateDirectory(MainWindow.ProfileDirectory);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, code);
        File.Move(temp, FilePath, overwrite: true);
    }
}
