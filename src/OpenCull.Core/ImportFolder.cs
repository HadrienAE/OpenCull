namespace OpenCull.Core;

public sealed record ImportFolder(string Folder, bool Recursive, int FilesExamined = 0, ImportMode Mode = ImportMode.Pairs)
{
    public bool Contains(string path) => Recursive ? ValidationPaths.IsWithin(Folder, path)
        : string.Equals(Path.TrimEndingDirectorySeparator(Folder), Path.GetDirectoryName(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase);

    public static void Validate(IReadOnlyList<ImportFolder> folders)
    {
        for (var i = 0; i < folders.Count; i++)
        {
            var current = folders[i];
            if (!Path.IsPathFullyQualified(current.Folder) || current.FilesExamined < 0 || !Enum.IsDefined(current.Mode))
            { throw new InvalidDataException(UiText.Get("Dossier d’import invalide.")); }
            for (var j = 0; j < i; j++)
            {
                var other = folders[j];
                if (Path.TrimEndingDirectorySeparator(current.Folder).Equals(Path.TrimEndingDirectorySeparator(other.Folder), StringComparison.OrdinalIgnoreCase)
                    || current.Recursive && ValidationPaths.IsWithin(current.Folder, other.Folder)
                    || other.Recursive && ValidationPaths.IsWithin(other.Folder, current.Folder))
                { throw new InvalidDataException(UiText.Format($"Dossiers en double ou déjà inclus par la récursivité : {current.Folder} et {other.Folder}")); }
            }
        }
    }
}

public static class FolderInventory
{
    // An edit only scans new or changed sources. A refresh explicitly rescans all sources.
    public static async Task<SessionDocument> UpdateAsync(InventoryService inventory, SessionDocument previous,
        IReadOnlyList<ImportFolder> requested, bool refresh, CancellationToken token, IProgress<InventoryProgress>? progress = null,
        ICollection<ReplacedPhoto>? replacements = null)
    {
        ImportFolder.Validate(requested);
        var comparer = StringComparer.OrdinalIgnoreCase;
        var old = previous.Folders.ToDictionary(item => item.Folder, comparer);
        var next = requested.ToDictionary(item => item.Folder, comparer);
        var entries = new List<InventoryEntry>();
        var folders = new List<ImportFolder>();
        var validated = previous.ValidatedPhotos.ToHashSet(comparer);
        // A recursive source can be split into several folders in one edit, or vice versa.
        // Keep decisions by JPEG path, even when the owning folder changes.
        string? Owner(InventoryEntry entry)
        {
            var origin = entry.SourceFolder ?? previous.RootFolder;
            if (entry.Photo is not { } photo) { return origin; }
            if (next.TryGetValue(origin, out var same) && (same.Contains(photo.JpegPath) || validated.Contains(photo.JpegPath)))
            { return origin; }
            return requested.FirstOrDefault(folder => folder.Contains(photo.JpegPath))?.Folder;
        }
        var byFolder = previous.Entries.ToLookup(Owner, comparer);
        var exportedElsewhere = previous.Entries.Where(entry => entry.Photo is { } photo && validated.Contains(photo.JpegPath)
                && next.TryGetValue(entry.SourceFolder ?? previous.RootFolder, out var source) && !source.Contains(photo.JpegPath))
            .Select(entry => entry.Photo!.JpegPath).ToHashSet(comparer);
        exportedElsewhere.UnionWith(previous.ExcludedOriginals);
        foreach (var source in requested)
        {
            token.ThrowIfCancellationRequested();
            var existing = byFolder[source.Folder];
            if (!refresh && old.TryGetValue(source.Folder, out var saved) && saved.Recursive == source.Recursive && saved.Mode == source.Mode)
            {
                folders.Add(saved);
                entries.AddRange(existing.Select(entry => comparer.Equals(entry.SourceFolder, source.Folder)
                    ? entry : entry with { SourceFolder = source.Folder }));
                continue;
            }

            var scan = await inventory.ScanAsync(source.Folder, previous.Options with { Recursive = source.Recursive },
                cancellationToken: token, detailedProgress: progress, mode: source.Mode).ConfigureAwait(false);
            if (scan.Entries.Any(entry => comparer.Equals(entry.Name, source.Folder)
                && entry.Status is "Erreur d'accès" or "Dossier ignoré"))
            { throw new IOException(UiText.Get("Dossier inaccessible ou lien non pris en charge : ") + source.Folder); }

            if (exportedElsewhere.Count > 0)
            {
                scan = scan with { Entries = scan.Entries.Where(entry => entry.Photo is null ||
                    !exportedElsewhere.Contains(entry.Photo.JpegPath)).ToArray() };
            }
            var changed = new List<ReplacedPhoto>();
            var merged = InventoryRefresh.Merge(previous with { Entries = existing.ToArray() }, scan, changed);
            foreach (var item in changed)
            {
                validated.Remove(item.Current.JpegPath);
                if (item.Previous.Rating != 0 || item.Previous.CategoryId is not null) { replacements?.Add(item); }
            }
            entries.AddRange(merged.Entries.Select(entry => entry with { SourceFolder = source.Folder }));
            folders.Add(source with { FilesExamined = scan.FilesExamined });
        }

        token.ThrowIfCancellationRequested();
        var paths = entries.Where(entry => entry.Photo is not null).Select(entry => entry.Photo!.JpegPath).ToHashSet(comparer);
        return previous with
        {
            RootFolder = folders.FirstOrDefault()?.Folder ?? previous.RootFolder,
            Options = previous.Options with { Recursive = folders.FirstOrDefault()?.Recursive ?? false },
            Folders = folders, Entries = entries, FilesExamined = folders.Sum(folder => folder.FilesExamined),
            SelectedJpegPath = previous.SelectedJpegPath is { } selected && paths.Contains(selected) ? selected : paths.FirstOrDefault(),
            ExcludedOriginals = previous.ExcludedOriginals.Where(path => requested.Any(folder => folder.Contains(path))).ToArray(),
            ValidatedPhotos = previous.ValidatedPhotos.Where(path => paths.Contains(path) && validated.Contains(path)).ToArray()
        };
    }
}
