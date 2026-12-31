namespace OpenCull.Core;

public sealed record SourceRelocation(SessionDocument Document, IReadOnlyList<PhotoGroup> Groups,
    int Found, IReadOnlyList<string> Missing)
{
    public static SourceRelocation Prepare(SessionDocument previous, IReadOnlyList<PhotoGroup> groups,
        string source, string destination, CancellationToken token = default)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var old = previous.Folders.Single(folder => comparer.Equals(folder.Folder, source));
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (comparer.Equals(Path.TrimEndingDirectorySeparator(source), target))
        { throw new InvalidDataException(UiText.Get("Choisissez un autre dossier.")); }
        if (!Directory.Exists(target)) { throw new DirectoryNotFoundException(target); }
        ValidationPaths.CheckNoLinks(target);
        var folders = previous.Folders.Select(folder => folder == old ? old with { Folder = target } : folder).ToArray();
        ImportFolder.Validate(folders);
        var moved = new Dictionary<string, string>(comparer);
        var missing = new HashSet<string>(comparer);
        var occupied = previous.Entries.Where(entry => !comparer.Equals(entry.SourceFolder ?? previous.RootFolder, source))
            .SelectMany(RecyclePaths.EntryPaths).ToHashSet(comparer);

        string Map(string path)
        {
            if (!Path.IsPathFullyQualified(path) || !ValidationPaths.IsWithin(source, path)) { return path; }
            return Path.GetFullPath(Path.GetRelativePath(source, path), target);
        }

        string Paths(string list) => string.Join(" | ", list.Split(" | ", StringSplitOptions.RemoveEmptyEntries).Select(Map));
        var entries = new List<InventoryEntry>(previous.Entries.Count);
        foreach (var entry in previous.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!comparer.Equals(entry.SourceFolder ?? previous.RootFolder, source)) { entries.Add(entry); continue; }
            var absent = new List<string>();
            foreach (var path in RecyclePaths.EntryPaths(entry))
            {
                var mapped = Map(path);
                if (comparer.Equals(mapped, path)) { continue; } // Already exported outside the source.
                if (occupied.Contains(mapped)) { throw new InvalidDataException(UiText.Get("Fichier déjà référencé : ") + mapped); }
                ValidationPaths.CheckNoLinks(mapped);
                moved[path] = mapped;
                if (!File.Exists(mapped)) { missing.Add(mapped); absent.Add(mapped); }
            }

            var status = entry.Status;
            var details = entry.Details;
            LogicalPhoto? photo = null;
            if (entry.Photo is { } original)
            {
                photo = new LogicalPhoto(Map(original.JpegPath), original.RawPath is null ? null : Map(original.RawPath))
                    { Rating = original.Rating };
                photo.AssignCategory(original.Category, original.CategoryId);
                if (status is "Fichier manquant" or "Absent ou illisible")
                {
                    status = photo.RawPath != null ? "Paire complète" : photo.IsRawOnly ? "RAW seul" : old.Mode == ImportMode.Pairs ? "JPEG isolé" : "JPEG seul";
                    details = "";
                }
            }
            else if (status == "Fichier manquant")
            {
                status = entry.JpegPaths.Length == 0 ? "RAW isolé" : "À vérifier";
                details = UiText.Get("Actualisez les dossiers pour vérifier le fichier.");
            }
            if (absent.Count > 0)
            {
                status = "Fichier manquant";
                details = string.Join(" · ", absent.Select(Path.GetFileName));
            }
            entries.Add(entry with { SourceFolder = target, Name = Map(entry.Name), Photo = photo,
                JpegPaths = Paths(entry.JpegPaths), RawPaths = Paths(entry.RawPaths), Status = status, Details = details });
        }
        string Reference(string path) => moved.GetValueOrDefault(path, path);
        var document = previous with
        {
            RootFolder = comparer.Equals(previous.RootFolder, source) ? target : previous.RootFolder,
            Entries = entries, Folders = folders,
            SelectedJpegPath = previous.SelectedJpegPath is { } selected ? Reference(selected) : null,
            ValidatedPhotos = previous.ValidatedPhotos.Select(Reference).ToArray()
        };
        var updated = groups.Select(group => group with { Members = group.Members.Select(Reference).ToArray() }).ToArray();
        return new(document, updated, moved.Count - missing.Count, missing.ToArray());
    }
}
