namespace OpenCull.Core;

public sealed record CategoryExportPhoto(string JpegPath, string? RawPath, string CategoryId, IReadOnlyList<string> Sidecars, string RootFolder, bool PreserveSubfolders, ImportMode Mode = ImportMode.Pairs);
public sealed record CategoryFileAction(string Source, FileActionKind Kind, string? Destination)
{
    public int Rating { get; init; }
    public bool Generated { get; init; }
}

public static class CategoryExportRules
{
    public static Task<ValidationBatch> PlanAsync(SessionDocument document, IReadOnlyList<CategoryDefinition> categories,
        IProgress<string>? progress, CancellationToken token, bool preserveSubfolders = false, bool keepOriginals = false, bool exportRatings = false) => Task.Run(async () =>
    {
        CategoryDefinitions.Validate(categories, checkDestinations: false);
        // Never journal an invalid destination. Exclude the entire logical photo
        // before scheduling any action, including recycling its other companion.
        var snapshot = categories.Select(category => category.Destination is { } folder
            && !ValidationPaths.IsDestination(folder) ? category with { Destination = null } : category).ToArray();
        var definitions = snapshot.ToDictionary(category => category.Id, StringComparer.Ordinal);
        var files = new List<PlannedFile>();
        var hidden = new List<string>();
        var manifests = new List<CategoryExportPhoto>();
        var issues = new List<ValidationIssue>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var catalogPaths = document.Entries.SelectMany(RecyclePaths.EntryPaths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var validated = document.ValidatedPhotos.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Photo is not { } photo) { issues.Add(new(entry.Name, "Anomalie d'inventaire : fichiers laissés intacts.", false)); continue; }
            if (photo.CategoryId is null || !definitions.TryGetValue(photo.CategoryId, out var category)) { continue; }
            if (validated.Contains(photo.JpegPath)) { issues.Add(new(photo.JpegPath, "Photo déjà validée : laissée intacte.", false)); continue; }
            try
            {
                if ((category.Move | category.Delete) == PhotoFiles.None) { continue; }
                if (!Compatible(document, photo, category))
                { throw new ExcludedException(ExplainIncompatibility(document, photo, category, keepOriginals)); }
                if (category.Move != PhotoFiles.None && string.IsNullOrWhiteSpace(category.Destination))
                { throw new ExcludedException(UiText.Format($"Destination manquante ou incorrecte pour « {category.DisplayName} ». Corrigez-la dans les préférences.")); }
                entry.CheckCompanion();
                if (category.Move == PhotoFiles.None && keepOriginals)
                {
                    await CheckJpegAsync(entry, token).ConfigureAwait(false);
                    hidden.Add(photo.JpegPath);
                    continue;
                }

                // Pair integrity remains mandatory even when the chosen action concerns one component.
                if (photo.RawPath != null)
                {
                    try { ValidationPlanner.CheckPair(photo, document.Options); }
                    catch (IOException exception) { throw new ExcludedException(exception.Message); }
                }
                var sourceFolder = document.SourceFor(photo.JpegPath) ?? throw new IOException(UiText.Get("Photo hors des dossiers du projet."));
                var manifest = new CategoryExportPhoto(photo.JpegPath, photo.RawPath, category.Id, FindSidecars(photo.JpegPath, photo.RawPath), sourceFolder.Folder, preserveSubfolders, sourceFolder.Mode);
                CheckLiveCompanions(manifest, document.Options);
                var actions = RatingTransfer.Prepare(Actions(manifest, category, keepOriginals), manifest, exportRatings ? photo.Rating : 0);
                if (!actions.Any(action => action.Source == photo.JpegPath))
                { await CheckJpegAsync(entry, token).ConfigureAwait(false); }
                var planned = new List<PlannedFile>();
                foreach (var action in actions)
                {
                    progress?.Report(UiText.Get("Vérification : ") + action.Source);
                    if (!Path.IsPathFullyQualified(action.Source) || !sourceFolder.Contains(action.Source))
                    { throw new IOException(UiText.Get("Source hors du dossier du projet.")); }
                    if (action.Destination is { } destination && (File.Exists(destination) || Directory.Exists(destination) || catalogPaths.Contains(destination) || targets.Contains(destination)))
                    { throw new IOException(UiText.Get("Collision : aucun fichier ne sera écrasé. ") + destination); }
                    ValidationPaths.CheckNoLinks(action.Source);
                    if (action.Generated)
                    {
                        if (File.Exists(action.Source) || Directory.Exists(action.Source))
                        { throw new IOException(UiText.Get("Un XMP non prévu existe déjà.")); }
                        var generated = new PlannedFile(Guid.NewGuid().ToString("N"), photo.JpegPath, photo.Category,
                            action.Kind, action.Source, action.Destination, 0, DateTime.UtcNow.Ticks, RatingTransfer.Hash([]))
                            { Generated = true, Rating = action.Rating };
                        var sidecar = XmpRating.Update(null, action.Rating);
                        planned.Add(generated with { OutputHash = RatingTransfer.Hash(sidecar), OutputLength = sidecar.LongLength });
                        continue;
                    }
                    var info = new FileInfo(action.Source);
                    var length = info.Length; var modified = info.LastWriteTimeUtc.Ticks;
                    var hash = await ValidationPaths.HashAsync(action.Source, token).ConfigureAwait(false);
                    if (action.Source == photo.JpegPath) { CheckJpegHash(entry, hash); }
                    info.Refresh();
                    if (length != info.Length || modified != info.LastWriteTimeUtc.Ticks) { throw new IOException(UiText.Get("Source modifiée pendant la prévisualisation.")); }
                    var step = new PlannedFile(Guid.NewGuid().ToString("N"), photo.JpegPath, photo.Category,
                        action.Kind, action.Source, action.Destination, length, modified, hash) { Rating = action.Rating };
                    if (step.Rating > 0)
                    {
                        var output = await RatingTransfer.RenderAsync(step, token).ConfigureAwait(false);
                        step = step with { OutputHash = RatingTransfer.Hash(output), OutputLength = output.LongLength };
                    }
                    planned.Add(step with { DirectMove = step.CanMoveDirectly() });
                }
                entry.CheckCompanion();
                foreach (var file in planned.Where(file => file.Destination is not null))
                { if (!targets.Add(file.Destination!)) { throw new IOException(UiText.Get("Deux fichiers ciblent la même destination.")); } }
                files.AddRange(planned); manifests.Add(manifest);
            }
            catch (ExcludedException exception) { issues.Add(new(photo.JpegPath, exception.Message, false)); }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            { issues.Add(new(photo.JpegPath, exception.Message, true)); }
        }
        return new ValidationBatch(Guid.NewGuid().ToString("N"), DateTime.UtcNow, Path.GetFullPath(document.RootFolder),
            new("", "", "", preserveSubfolders), ValidationPaths.Signature(document, true), files, issues)
        { ExportRatings = exportRatings, Categories = snapshot, CategoryPhotos = manifests, KeepOriginals = keepOriginals, HiddenPhotos = hidden };
    }, token);

    private static string ExplainIncompatibility(SessionDocument document, LogicalPhoto photo, CategoryDefinition rule, bool keep)
    {
        static string Format(PhotoFiles files) => files switch
        {
            PhotoFiles.Jpeg => UiText.Get("le JPEG"), PhotoFiles.Raw => UiText.Get("le RAW"), _ => UiText.Get("le JPEG et le RAW")
        };
        var actions = new List<string>();
        if (rule.Move != PhotoFiles.None)
        { actions.Add($"{(keep ? UiText.Get("Copier") : UiText.Get("Déplacer"))} {Format(rule.Move)}"); }
        if (rule.Delete != PhotoFiles.None && (!keep || rule.Move == PhotoFiles.None))
        { actions.Add(keep ? UiText.Format($"Retirer {Format(rule.Delete)} de la photothèque") : UiText.Format($"Supprimer {Format(rule.Delete)}")); }
        var reason = document.SourceFor(photo.JpegPath)?.Mode == ImportMode.Pairs
            ? UiText.Format($"Ce dossier exige une paire JPEG + RAW. Il manque {Format(PhotoFiles.Pair & ~photo.Components)}.")
            : UiText.Format($"Seul {Format(photo.Components)} est disponible.");
        return $"« {rule.DisplayName} » · {string.Join(" + ", actions)}. {reason}";
    }

    private static bool Compatible(SessionDocument document, LogicalPhoto photo, CategoryDefinition rule)
    {
        if (photo.RawPath != null) { return true; }
        var mode = document.SourceFor(photo.JpegPath)?.Mode;
        if (mode is null or ImportMode.Pairs || !mode.Value.Includes(photo.JpegPath)) { return false; }
        // Never discard the only component to retain a missing counterpart.
        return ((rule.Move == PhotoFiles.None ? rule.Delete : rule.Move) & photo.Components) != 0;
    }

    public static IReadOnlyList<CategoryFileAction> Actions(CategoryExportPhoto photo, CategoryDefinition category, bool keepOriginals = false)
    {
        var result = new List<CategoryFileAction>();
        FileActionKind? Kind(PhotoFiles component) => (category.Move & component) == component
            ? (keepOriginals ? FileActionKind.Copy : FileActionKind.Move)
            : !keepOriginals && (category.Delete & component) == component ? FileActionKind.Recycle : null;
        void Add(string source, FileActionKind? kind)
        {
            if (kind is null) { return; }
            string? destination = null;
            if (kind is FileActionKind.Move or FileActionKind.Copy)
            {
                if (string.IsNullOrWhiteSpace(category.Destination))
                { throw new IOException(UiText.Get("Choisissez le dossier de destination de « ") + category.DisplayName + UiText.Get(" » dans les préférences.")); }
                destination = ValidationPaths.Destination(photo.RootFolder, category.Destination, source, photo.PreserveSubfolders);
            }
            result.Add(new(source, kind.Value, destination));
        }
        var jpeg = Kind(PhotoFiles.Jpeg); var raw = Kind(PhotoFiles.Raw);
        if (photo.RawPath == null)
        {
            var action = RecyclePaths.IsJpeg(photo.JpegPath) ? jpeg : raw;
            Add(photo.JpegPath, action);
            foreach (var path in photo.Sidecars)
            {
                if (!PhotoRenamePlanner.IsAssociatedXmp(path, photo.JpegPath, photo.JpegPath))
                { throw new IOException(UiText.Get("Fichier XMP sans lien avec la photo.")); }
                Add(path, action);
            }
            return result;
        }
        Add(photo.JpegPath, jpeg); Add(photo.RawPath, raw);
        var shared = Path.ChangeExtension(photo.JpegPath, ".xmp");
        foreach (var sidecar in photo.Sidecars)
        {
            if (sidecar.Equals(photo.JpegPath + ".xmp", StringComparison.OrdinalIgnoreCase)) { Add(sidecar, jpeg); }
            else if (sidecar.Equals(photo.RawPath + ".xmp", StringComparison.OrdinalIgnoreCase)) { Add(sidecar, raw); }
            else if (sidecar.Equals(shared, StringComparison.OrdinalIgnoreCase) && jpeg == raw) { Add(sidecar, jpeg); }
            else { throw new ExcludedException(UiText.Get("Association XMP ambiguë pour ce traitement partiel : ensemble laissé intact.")); }
        }
        return result;
    }

    private static async Task CheckJpegAsync(InventoryEntry entry, CancellationToken token)
    {
        if (entry.JpegHash is not null)
        { CheckJpegHash(entry, await ValidationPaths.HashAsync(entry.Photo!.JpegPath, token).ConfigureAwait(false)); }
    }

    internal static void CheckJpegHash(InventoryEntry entry, string hash)
    {
        if (entry.JpegHash is not null && entry.JpegHash != hash)
        { throw new IOException(UiText.Get("Le fichier a changé depuis l’import. Actualisez les dossiers de photos avant d’exporter.")); }
    }

    public static string[] FindSidecars(string jpeg, string? raw) =>
        Directory.EnumerateFiles(Path.GetDirectoryName(jpeg)!)
            .Where(path => Path.GetExtension(path).Equals(".xmp", StringComparison.OrdinalIgnoreCase)
                && PhotoRenamePlanner.IsAssociatedXmp(path, jpeg, raw ?? jpeg)).ToArray();

    public static void CheckLiveCompanions(CategoryExportPhoto photo, InventoryOptions options)
    {
        var expected = photo.Sidecars.Append(photo.JpegPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (photo.RawPath != null) { expected.Add(photo.RawPath); }
        var stem = RecyclePaths.Stem(photo.JpegPath, options);
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(photo.JpegPath)!))
        {
            if (!Path.GetExtension(path).Equals(".xmp", StringComparison.OrdinalIgnoreCase)
                && !photo.Mode.Includes(path) && RecyclePaths.Supported(path, options)
                && RecyclePaths.Stem(path, options).Equals(stem, StringComparison.OrdinalIgnoreCase))
            {
                if (expected.Contains(Path.ChangeExtension(photo.JpegPath, ".xmp")))
                { throw new IOException(UiText.Get("XMP partagé avec un format exclu.")); }
                continue;
            }
            var companion = Path.GetExtension(path).Equals(".xmp", StringComparison.OrdinalIgnoreCase)
                ? PhotoRenamePlanner.IsAssociatedXmp(path, photo.JpegPath, photo.RawPath ?? photo.JpegPath)
                : RecyclePaths.Supported(path, options) && RecyclePaths.Stem(path, options).Equals(stem, StringComparison.OrdinalIgnoreCase);
            if (companion && !expected.Contains(path))
            { throw new IOException(UiText.Get("Un compagnon non confirmé est apparu ; refaites la prévisualisation.")); }
        }
    }

    public static void Validate(ValidationBatch batch, SessionDocument current)
    {
        CategoryDefinitions.Validate(batch.Categories!);
        if (batch.CategoryPhotos is null) { throw new InvalidDataException(UiText.Get("Manifeste des compagnons absent.")); }
        var definitions = batch.Categories!.ToDictionary(category => category.Id, StringComparer.Ordinal);
        var photos = current.Entries.Where(entry => entry.Photo is not null).ToDictionary(entry => entry.Photo!.JpegPath, entry => entry.Photo!, StringComparer.OrdinalIgnoreCase);
        var expected = new Dictionary<string, (CategoryFileAction Action, string PhotoPath)>(StringComparer.OrdinalIgnoreCase);
        var manifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validated = current.ValidatedPhotos.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hidden = batch.KeepOriginals ? photos.Values.Where(photo => !validated.Contains(photo.JpegPath)
            && photo.CategoryId != null && definitions.TryGetValue(photo.CategoryId, out var rule)
            && Compatible(current, photo, rule) && rule.Move == PhotoFiles.None && rule.Delete != PhotoFiles.None).Select(photo => photo.JpegPath) : [];
        if (!hidden.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(batch.HiddenPhotos))
        { throw new InvalidDataException(UiText.Get("La liste des photos à retirer de la photothèque a changé.")); }
        var filesByPhoto = batch.Files.GroupBy(file => file.PhotoPath, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in batch.CategoryPhotos)
        {
            if (!manifestPaths.Add(manifest.JpegPath) || !manifest.RootFolder.Equals(current.SourceFor(manifest.JpegPath)?.Folder, StringComparison.OrdinalIgnoreCase)
                || manifest.PreserveSubfolders != batch.Destinations.PreserveSubfolders || !photos.TryGetValue(manifest.JpegPath, out var photo)
                || photo.RawPath != manifest.RawPath || photo.CategoryId != manifest.CategoryId || !definitions.TryGetValue(manifest.CategoryId, out var category)
                || manifest.Mode != current.SourceFor(manifest.JpegPath)?.Mode || !Compatible(current, photo, category) || validated.Contains(photo.JpegPath))
            { throw new InvalidDataException(UiText.Get("La catégorie ou la paire a changé.")); }
            if (manifest.Sidecars.Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.Sidecars.Count) { throw new InvalidDataException(UiText.Get("XMP dupliqué.")); }
            foreach (var action in RatingTransfer.Prepare(Actions(manifest, category, batch.KeepOriginals), manifest, batch.ExportRatings ? photo.Rating : 0))
            { if (!expected.TryAdd(action.Source, (action, photo.JpegPath))) { throw new InvalidDataException(UiText.Get("Source dupliquée.")); } }
            CheckLiveCompanions(manifest, current.Options);
            if (photo.RawPath != null && filesByPhoto.TryGetValue(photo.JpegPath, out var steps) && steps.All(file => file.State == FileActionState.Pending))
            { ValidationPlanner.CheckPair(photo, current.Options); }
        }
        var ids = new HashSet<string>(); var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in batch.Files)
        {
            if (!expected.Remove(file.Source, out var item) || item.PhotoPath != file.PhotoPath || item.Action.Kind != file.Kind
                || item.Action.Rating != file.Rating || item.Action.Generated != file.Generated
                || (file.Rating == 0 ? file.OutputHash != null : file.OutputHash?.Length != 64)
                || !string.Equals(item.Action.Destination, file.Destination, StringComparison.OrdinalIgnoreCase)
                || current.SourceFor(file.Source) is not { } source || !source.Contains(file.PhotoPath) || !Path.IsPathFullyQualified(file.Source)
                || !Guid.TryParseExact(file.Id, "N", out _) || !ids.Add(file.Id) || file.Length < 0 || file.Sha256.Length != 64
                || !file.Sha256.All(Uri.IsHexDigit) || !Enum.IsDefined(file.State)
                || file.Destination is not null && !destinations.Add(file.Destination))
            { throw new InvalidDataException(UiText.Get("Opération non conforme aux catégories confirmées.")); }
        }
        if (expected.Count != 0) { throw new InvalidDataException(UiText.Get("Le plan omet des fichiers de l'ensemble confirmé.")); }
    }

    private sealed class ExcludedException(string message) : IOException(message);
}
