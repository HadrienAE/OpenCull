namespace OpenCull.Core;

public enum ImportMode { Pairs, Jpeg, Raw, Mixed }

public sealed record FormatSummary(int Pairs, int Jpegs, int Raws, int Ambiguous)
{
    public ImportMode? Automatic => Ambiguous > 0 ? null
        : Pairs > 0 && Jpegs + Raws == 0 ? ImportMode.Pairs
        : Pairs > 0 || Jpegs > 0 && Raws > 0 ? null
        : Raws > 0 ? ImportMode.Raw : Jpegs > 0 ? ImportMode.Jpeg : ImportMode.Mixed;

    public static FormatSummary Count(IEnumerable<string> paths)
    {
        int pairs = 0, jpeg = 0, raw = 0, ambiguous = 0;
        foreach (var group in InventoryService.GroupCandidates(paths))
        {
            var j = group.Count(RecyclePaths.IsJpeg);
            var r = group.Count() - j;
            if (j > 1 || r > 1) { ambiguous++; }
            else if (j == 0) { raw++; }
            else if (r == 0) { jpeg++; }
            else { pairs++; }
        }
        return new(pairs, jpeg, raw, ambiguous);
    }
}

public static class ImportFormats
{
    public static PhotoFiles Available(this IEnumerable<ImportFolder> folders)
    {
        var formats = PhotoFiles.None;
        foreach (var folder in folders)
        {
            formats |= folder.Mode switch
            {
                ImportMode.Jpeg => PhotoFiles.Jpeg,
                ImportMode.Raw => PhotoFiles.Raw,
                _ => PhotoFiles.Pair
            };
        }
        return formats == PhotoFiles.None ? PhotoFiles.Pair : formats;
    }

    public static bool Includes(this ImportMode mode, string path) => mode switch
    {
        ImportMode.Jpeg => RecyclePaths.IsJpeg(path),
        ImportMode.Raw => !RecyclePaths.IsJpeg(path),
        _ => true
    };
}