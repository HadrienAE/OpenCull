using System.Windows;
using System.Windows.Media;

namespace OpenCull.App;

internal enum AppTheme { Argent, Iris, Jade, Cuivre, Porcelaine }

internal static class ThemePalette
{
    // Studio.xaml provides Iris and the shared status colors.
    private static readonly Dictionary<AppTheme, Dictionary<string, string>> Palettes = new()
        {
            [AppTheme.Argent] = new()
            {
                ["Frame"] = "#202020", ["Panel"] = "#2A2A2A", ["Raised"] = "#383838",
                ["Line"] = "#464646", ["Ink"] = "#F4F4F4", ["Muted"] = "#BCBCBC",
                ["Accent"] = "#DCDCDC", ["AccentDim"] = "#404040", ["AccentText"] = "#1B1B1B",
                ["CategoryField"] = "#171717", ["CategoryEdge"] = "#A0A0A0",
                ["Stars"] = "#E4C68E", ["Grip"] = "#828282"
            },
            [AppTheme.Iris] = new(),
            [AppTheme.Jade] = new()
            {
                ["Frame"] = "#181C1C", ["Panel"] = "#242A29", ["Raised"] = "#303938",
                ["Line"] = "#3B4544", ["Ink"] = "#F0F5F2", ["Muted"] = "#B3C5C0",
                ["Accent"] = "#76D6B6", ["AccentDim"] = "#2B4640", ["AccentText"] = "#102720",
                ["CategoryField"] = "#101918", ["CategoryEdge"] = "#829F96",
                ["Stars"] = "#E9BF72", ["Grip"] = "#728981", ["CompareB"] = "#AEB8FF"
            },
            [AppTheme.Cuivre] = new()
            {
                ["Frame"] = "#201D1C", ["Panel"] = "#302B29", ["Raised"] = "#403834",
                ["Line"] = "#4E4541", ["Ink"] = "#FAF3ED", ["Muted"] = "#CEBEB4",
                ["Accent"] = "#F1A677", ["AccentDim"] = "#50392E", ["AccentText"] = "#321E12",
                ["CategoryField"] = "#201917", ["CategoryEdge"] = "#B39382",
                ["Stars"] = "#F6CE87", ["Grip"] = "#9A8175", ["CompareB"] = "#8FCDE6"
            },
            [AppTheme.Porcelaine] = new()
            {
                ["Frame"] = "#E9EDEE", ["Panel"] = "#FAFBFC", ["Raised"] = "#DFE6E9",
                ["Line"] = "#CCD4D7", ["Ink"] = "#1B292D", ["Muted"] = "#4C6066",
                ["Accent"] = "#076877", ["AccentDim"] = "#CFE3E6", ["AccentText"] = "#FFFFFF",
                ["CategoryField"] = "#FFFFFF", ["CategoryEdge"] = "#5B7379",
                ["Success"] = "#127049", ["Warning"] = "#A04B00", ["Error"] = "#B42F3E",
                ["Stars"] = "#96600B", ["Grip"] = "#798D94", ["CompareB"] = "#5648A2",
                ["Preview"] = "#E5E5E5"
            }
        };

    private static ResourceDictionary? _active;

    internal static void Set(AppTheme theme)
    {
        var resources = Application.Current.Resources.MergedDictionaries;
        var palette = new ResourceDictionary();
        foreach (var (key, hex) in Palettes[theme])
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            palette.Add(key, brush);
        }
        var index = _active == null ? -1 : resources.IndexOf(_active);
        if (index >= 0) { resources[index] = palette; }
        else { resources.Add(palette); }
        _active = palette;
    }
}
