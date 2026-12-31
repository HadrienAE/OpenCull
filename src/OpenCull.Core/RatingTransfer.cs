using System.Security.Cryptography;
using System.Xml;

namespace OpenCull.Core;

internal static class RatingTransfer
{
    public static int Import(LogicalPhoto photo, int embeddedRating)
    {
        var jpeg = RecyclePaths.IsJpeg(photo.JpegPath);
        var raw = jpeg ? photo.RawPath : photo.JpegPath;
        if (raw != null)
        {
            var shared = Path.ChangeExtension(raw, ".xmp");
            var specific = raw + ".xmp";
            if (File.Exists(shared) && File.Exists(specific)) { return 0; }
            var sidecar = File.Exists(specific) ? specific : shared;
            if (File.Exists(sidecar))
            {
                var rating = TryRead(() =>
                {
                    ValidationPaths.CheckNoLinks(sidecar);
                    if (new FileInfo(sidecar).Length > 8 * 1024 * 1024) { return 0; }
                    return XmpRating.Read(File.ReadAllBytes(sidecar));
                });
                if (rating != 0) { return rating; }
            }
        }
        return embeddedRating;
    }

    public static int ReadJpeg(Stream header) => TryRead(() => JpegXmpRating.Read(header));

    private static int TryRead(Func<int> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
        {
            // Metadata errors must not make a decodable photograph disappear from the library.
            return 0;
        }
    }

    public static IReadOnlyList<CategoryFileAction> Prepare(IReadOnlyList<CategoryFileAction> actions,
        CategoryExportPhoto photo, int rating)
    {
        if (rating == 0) { return actions; }
        var result = actions.ToList();
        foreach (var action in actions.Where(item => item.Destination != null))
        {
            if (RecyclePaths.IsJpeg(action.Source))
            {
                result[result.IndexOf(action)] = action with { Rating = rating };
            }
            else if (action.Source == photo.RawPath || action.Source == photo.JpegPath)
            {
                var sidecar = Path.ChangeExtension(action.Source, ".xmp");
                var existing = actions.Where(item => item.Source.Equals(sidecar, StringComparison.OrdinalIgnoreCase)
                    || item.Source.Equals(action.Source + ".xmp", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (existing.Length > 1) { throw new IOException(UiText.Get("Plusieurs XMP pour le même RAW.")); }
                if (existing.Length == 1)
                {
                    var item = existing[0];
                    if (item.Destination == null) { throw new IOException(UiText.Get("Destination XMP ambiguë.")); }
                    result[result.IndexOf(item)] = item with { Rating = rating };
                }
                else
                {
                    result.Add(new(sidecar, FileActionKind.Copy, Path.ChangeExtension(action.Destination!, ".xmp"))
                        { Rating = rating, Generated = true });
                }
            }
        }
        return result;
    }

    public static async Task<byte[]> RenderAsync(PlannedFile step, CancellationToken token)
    {
        if (step.Generated) { return XmpRating.Update(null, step.Rating); }
        var jpeg = RecyclePaths.IsJpeg(step.Source);
        if (step.Length > (jpeg ? 256L : 8L) * 1024 * 1024)
        { throw new IOException(UiText.Get("Fichier trop volumineux pour écrire la note en toute sécurité.")); }
        var original = await File.ReadAllBytesAsync(step.Source, token).ConfigureAwait(false);
        if (Hash(original) != step.Sha256) { throw new IOException(UiText.Get("Source modifiée pendant la lecture de la note.")); }
        try
        {
            return jpeg ? JpegXmpRating.Update(original, step.Rating) : XmpRating.Update(original, step.Rating);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        { throw new IOException(UiText.Get("Note XMP non exportable : ") + ex.Message, ex); }
    }

    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
