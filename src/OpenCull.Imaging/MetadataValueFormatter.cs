using System.Collections;
using System.Globalization;

namespace OpenCull.Imaging;

/// <summary>Formats scalar and vector metadata as text rather than CLR type names.</summary>
public static class MetadataValueFormatter
{
    public static string Exposure(object? value)
    {
        if (value is not ulong packed) { return ""; }
        var numerator = (uint)packed;
        var denominator = (uint)(packed >> 32);
        if (numerator == 0 || denominator == 0) { return ""; }
        var reciprocal = (double)denominator / numerator;
        return "1/" + reciprocal.ToString(reciprocal >= 1 ? "0.##" : "0.######", CultureInfo.InvariantCulture) + " s";
    }

    public static string Format(object? value)
    {
        if (value is null) { return ""; }
        if (value is string text) { return text.Trim('\0', ' ', '\t', '\r', '\n'); }
        if (value is IEnumerable sequence)
        {
            return string.Join(" · ", sequence.Cast<object?>().Select(Format)
                .Where(item => item.Length > 0).Distinct(StringComparer.Ordinal));
        }
        return Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
    }
}
