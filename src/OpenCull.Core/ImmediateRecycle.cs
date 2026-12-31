namespace OpenCull.Core;

public static class RecyclePaths
{
    public static IEnumerable<string> EntryPaths(InventoryEntry entry) => new[] { entry.JpegPaths, entry.RawPaths }
        .SelectMany(value => value.Split(" | ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .Concat(new[] { entry.Photo?.JpegPath, entry.Photo?.RawPath }.Where(path => path is not null).Select(path => path!)).Distinct(StringComparer.OrdinalIgnoreCase);

    public static string Stem(string path, InventoryOptions options)
    {
        var basePath = Path.ChangeExtension(path, null);
        if (Path.GetExtension(path).Equals(".xmp", StringComparison.OrdinalIgnoreCase)
            && (IsJpeg(basePath) || options.RawExtensions.Contains(Path.GetExtension(basePath), StringComparer.OrdinalIgnoreCase)))
        { return Path.ChangeExtension(basePath, null); }
        return basePath;
    }
    public static bool IsConfirmedAbsent(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (FileNotFoundException)
        {
            // Missing file is meaningful only while its containing folder can still be read.
            _ = File.GetAttributes(Path.GetDirectoryName(Path.GetFullPath(path))!);
            return true;
        }
    }
    public static bool IsJpeg(string path) => Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    public static bool Supported(string path, InventoryOptions options) => IsJpeg(path) || options.RawExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".xmp", StringComparison.OrdinalIgnoreCase);
    public static bool BelongsToCatalog(string path, SessionDocument document)
    {
        var stem = Stem(path, document.Options);
        return Supported(path, document.Options) && document.Entries.SelectMany(EntryPaths)
            .Any(known => string.Equals(Stem(known, document.Options), stem, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class ImmediateRecycleService(IFileMutationJournal journal, IPhotoRemoval removal)
{
    public Task<FileMutationBatch> PlanAsync(SessionDocument document, IReadOnlyList<InventoryEntry> selected, CancellationToken token = default) => Task.Run(async () =>
    {
        var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var catalogEntries = document.Entries.Select(entry => (entry.Name, entry.JpegPaths, entry.RawPaths)).ToHashSet();
        foreach (var entry in selected)
        {
            if (!catalogEntries.Contains((entry.Name, entry.JpegPaths, entry.RawPaths)))
            { throw new IOException(UiText.Get("Sélection périmée ; rafraîchissez le projet.")); }
            entry.CheckCompanion();
            foreach (var path in RecyclePaths.EntryPaths(entry)) { stems.Add(RecyclePaths.Stem(path, document.Options)); }
        }
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directoryGroup in stems.GroupBy(stem => Path.GetDirectoryName(stem)!, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            ValidationPaths.CheckNoLinks(directoryGroup.Key);
            var requested = directoryGroup.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var candidates = Directory.EnumerateFiles(directoryGroup.Key)
                .Where(path => RecyclePaths.Supported(path, document.Options) && requested.Contains(RecyclePaths.Stem(path, document.Options)))
                .GroupBy(path => RecyclePaths.Stem(path, document.Options), StringComparer.OrdinalIgnoreCase);
            foreach (var group in candidates)
            {
                token.ThrowIfCancellationRequested();
                var paths = group.ToArray();
                if (paths.Count(RecyclePaths.IsJpeg) > 1 || paths.Count(path => document.Options.RawExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) > 1)
                { throw new IOException(UiText.Get("Appairage ambigu : résolvez les fichiers avant suppression.")); }
                foreach (var path in paths.Where(path => Included(document, path))) { sources.Add(path); }
            }
        }
        var files = new List<MutationFile>();
        foreach (var source in sources.Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested(); ValidationPaths.CheckNoLinks(source);
            files.Add(new(source, await ValidationPaths.HashAsync(source, token).ConfigureAwait(false), null, null, null));
        }
        if (files.Count == 0) { throw new IOException(UiText.Get("Aucun fichier présent à envoyer à la Corbeille. Rafraîchissez le dossier.")); }
        var plan = new FileMutationBatch(Guid.NewGuid().ToString("N"), MutationKind.Recycle, ValidationPaths.Signature(document), null, files);
        FileMutationRules.Validate(plan, document); return plan;
    }, token);

    public Task ExecuteAsync(FileMutationBatch plan, SessionDocument document, bool confirmed, bool resume = false, CancellationToken token = default) => Task.Run(async () =>
    {
        if (!confirmed) { throw new InvalidOperationException(UiText.Get("Confirmez les fichiers avant envoi à la Corbeille.")); }
        FileMutationRules.Validate(plan, document);
        if (plan.Kind != MutationKind.Recycle) { throw new IOException(UiText.Get("Plan de Corbeille requis.")); }
        if (!resume)
        {
            if (plan.Files.Any(file => file.State != MutationState.Pending)) { throw new IOException(UiText.Get("Plan déjà commencé.")); }
            await journal.BeginMutationAsync(plan).ConfigureAwait(false);
        }
        var files = plan.Files.ToArray(); var current = plan with { Files = files, Error = null };
        try
        {
            CheckUnexpectedCompanions(plan, document);
            for (var index = 0; index < files.Length; index++)
            {
                token.ThrowIfCancellationRequested(); var file = files[index];
                ValidationPaths.CheckNoLinks(file.Source);
                if (file.State == MutationState.Completed)
                {
                    if (!RecyclePaths.IsConfirmedAbsent(file.Source)) { throw new IOException(UiText.Get("Un fichier a été recréé à son ancien emplacement.")); }
                    continue;
                }
                if (RecyclePaths.IsConfirmedAbsent(file.Source))
                {
                    if (file.State != MutationState.Started) { throw new IOException(UiText.Get("Fichier absent avant le début de l'opération.")); }
                }
                else
                {
                    if (await ValidationPaths.HashAsync(file.Source, token).ConfigureAwait(false) != file.BeforeHash) { throw new IOException(UiText.Get("Source modifiée depuis la confirmation.")); }
                    files[index] = file = file with { State = MutationState.Started };
                    await journal.SaveMutationAsync(current).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested(); CheckUnexpectedCompanions(plan, document);
                    var info = new FileInfo(file.Source);
                    await removal.RemoveAsync(new(Guid.NewGuid().ToString("N"), file.Source, PhotoCategory.Rejected, FileActionKind.Recycle,
                        file.Source, null, info.Length, info.LastWriteTimeUtc.Ticks, file.BeforeHash), token).ConfigureAwait(false);
                    if (!RecyclePaths.IsConfirmedAbsent(file.Source)) { throw new IOException(UiText.Get("Le fichier n'a pas quitté son emplacement.")); }
                }
                files[index] = file with { State = MutationState.Completed }; await journal.SaveMutationAsync(current).ConfigureAwait(false);
            }
            CheckUnexpectedCompanions(plan, document);
            await journal.CommitMutationAsync(current).ConfigureAwait(false);
        }
        catch (Exception exception) { await journal.SaveMutationAsync(current with { Error = exception.Message }).ConfigureAwait(false); throw; }
    }, token);

    internal static bool Included(SessionDocument document, string path)
    {
        var mode = document.SourceFor(path)?.Mode;
        if (mode is not (ImportMode.Jpeg or ImportMode.Raw)) { return true; }
        if (!Path.GetExtension(path).Equals(".xmp", StringComparison.OrdinalIgnoreCase)) { return mode.Value.Includes(path); }
        var owner = Path.ChangeExtension(path, null);
        return RecyclePaths.Supported(owner, document.Options) && mode.Value.Includes(owner);
    }

    private static void CheckUnexpectedCompanions(FileMutationBatch plan, SessionDocument document)
    {
        var planned = plan.Files.Select(file => file.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var directoryGroup in planned.Select(path => RecyclePaths.Stem(path, document.Options))
            .GroupBy(stem => Path.GetDirectoryName(stem)!, StringComparer.OrdinalIgnoreCase))
        {
            ValidationPaths.CheckNoLinks(directoryGroup.Key);
            var stems = directoryGroup.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in Directory.EnumerateFiles(directoryGroup.Key))
            {
                if (RecyclePaths.Supported(candidate, document.Options) && stems.Contains(RecyclePaths.Stem(candidate, document.Options))
                    && Included(document, candidate) && !planned.Contains(candidate)) { throw new IOException(UiText.Get("Un nouveau compagnon est apparu ; il n'était pas confirmé.")); }
            }
        }
    }
}
