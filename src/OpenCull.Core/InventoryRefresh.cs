namespace OpenCull.Core;

public sealed record ReplacedPhoto(LogicalPhoto Current, PhotoDecision Previous)
{
    public void RestoreDecision()
    {
        Current.AssignCategory(Previous.Category, Previous.CategoryId);
        Current.Rating = Previous.Rating;
    }
}

public static class InventoryRefresh
{
    public static SessionDocument Merge(SessionDocument previous, InventoryResult scan,
        ICollection<ReplacedPhoto>? replacements = null)
    {
        var known = previous.Entries.Where(entry => entry.Photo is not null).ToDictionary(entry => entry.Photo!.JpegPath, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = scan.Entries.Select(entry =>
        {
            if (entry.Photo is not { } photo) { return entry; }
            seen.Add(photo.JpegPath);
            if (!known.TryGetValue(photo.JpegPath, out var old)) { return entry; }
            if ((old.JpegHash is not null && entry.JpegHash is not null && old.JpegHash != entry.JpegHash)
                || (old.CompanionStamp is not null && entry.CompanionStamp is not null && old.CompanionStamp != entry.CompanionStamp))
            {
                var prior = old.Photo!;
                replacements?.Add(new(photo, new(prior.JpegPath, prior.Category, prior.Rating, prior.CategoryId)));
                return entry;
            }
            return entry with { Photo = PreserveDecision(photo, old.Photo!) };
        }).ToList();
        entries.AddRange(known.Values.Where(entry => !seen.Contains(entry.Photo!.JpegPath)).Select(entry => entry with
        { Status = "Absent ou illisible", Details = "Référence conservée avec son classement après rafraîchissement." }));
        return previous with { Entries = entries, FilesExamined = scan.FilesExamined };
    }

    private static LogicalPhoto PreserveDecision(LogicalPhoto photo, LogicalPhoto previous)
    {
        var result = new LogicalPhoto(photo.JpegPath, photo.RawPath) { Rating = previous.Rating };
        result.AssignCategory(previous.Category, previous.CategoryId);
        return result;
    }
}
