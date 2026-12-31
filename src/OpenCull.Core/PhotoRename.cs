namespace OpenCull.Core;

public enum RenameState { Pending, Moving, Completed }
public sealed record RenameFile(string Source, string Destination, long Length, long ModifiedTicks, string Sha256,
    RenameState State = RenameState.Pending);
public sealed record RenamePlan(string Id, string JpegPath, string? RawPath, string NewStem,
    string InventorySignature, IReadOnlyList<RenameFile> Files, bool Finalized = false, string? Error = null);

public interface IPhotoRenameJournal
{
    Task BeginRenameAsync(RenamePlan plan);
    Task SaveRenameAsync(RenamePlan plan);
    Task CommitRenameAsync(RenamePlan plan);
}

/// <summary>Plans in-place companion renames without changing bytes or following filesystem links.</summary>
public sealed class PhotoRenamePlanner
{
    public Task<RenamePlan> PlanAsync(SessionDocument document, string jpegPath, string newStem,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        ValidateStem(newStem);
        var selected = document.Entries.Single(entry => string.Equals(entry.Photo?.JpegPath, jpegPath, StringComparison.OrdinalIgnoreCase));
        selected.CheckCompanion();
        var photo = selected.Photo!;
        var mode = document.SourceFor(jpegPath)?.Mode ?? ImportMode.Pairs;
        if (photo.RawPath is null && mode == ImportMode.Pairs || document.ValidatedPhotos.Contains(jpegPath, StringComparer.OrdinalIgnoreCase))
        {
            throw new IOException(UiText.Get("Photo déjà exportée ou paire incomplète."));
        }
        var directory = Path.GetDirectoryName(Path.GetFullPath(jpegPath))!;
        var stem = Path.GetFileNameWithoutExtension(jpegPath);
        if (!string.Equals(directory, Path.GetDirectoryName(Path.GetFullPath(photo.RawPath ?? jpegPath)), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(stem, Path.GetFileNameWithoutExtension(photo.RawPath ?? jpegPath), StringComparison.OrdinalIgnoreCase)
            || string.Equals(stem, newStem, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(UiText.Get("Choisissez un nouveau nom distinct pour une paire du même dossier. Les changements de casse seuls ne sont pas pris en charge."));
        }
        ValidationPaths.CheckNoLinks(directory);
        var siblings = Directory.GetFiles(directory);
        var candidates = siblings.Where(path => string.Equals(Path.GetFileNameWithoutExtension(path), stem, StringComparison.OrdinalIgnoreCase)).ToArray();
        var jpegs = candidates.Where(path => Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)).ToArray();
        var raws = candidates.Where(path => document.Options.RawExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).ToArray();
        if (photo.RawPath == null
            ? !File.Exists(jpegPath) || jpegs.Concat(raws).Count(path => mode.Includes(path)) != 1
                || jpegs.Length + raws.Length > 1 && File.Exists(Path.ChangeExtension(jpegPath, ".xmp"))
            : jpegs.Length != 1 || raws.Length != 1 || !string.Equals(raws[0], photo.RawPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(UiText.Get("Paire absente ou ambiguë : aucun fichier renommé."));
        }
        if (siblings.Any(path => string.Equals(Path.GetFileNameWithoutExtension(path), newStem, StringComparison.OrdinalIgnoreCase)
            && (Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(path).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || document.Options.RawExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))))
        { throw new IOException(UiText.Get("Une autre paire utilise déjà ce nom.")); }
        var sources = new[] { jpegPath, photo.RawPath ?? jpegPath }.Concat(siblings.Where(path => IsAssociatedXmp(path, jpegPath, photo.RawPath)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var catalog = document.Entries.Where(entry => entry.Photo is not null).SelectMany(entry =>
            new[] { entry.Photo!.JpegPath, entry.Photo.RawPath }).Where(path => path is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new List<RenameFile>();
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.SourceFor(source) is null) { throw new IOException(UiText.Get("Source hors du projet.")); }
            ValidationPaths.CheckNoLinks(source);
            var destination = Path.Combine(directory, newStem + Path.GetFileName(source)[stem.Length..]);
            if (File.Exists(destination) || Directory.Exists(destination) || catalog.Contains(destination)) { throw new IOException(UiText.Get("Collision : ") + destination); }
            var info = new FileInfo(source);
            var length = info.Length;
            var ticks = info.LastWriteTimeUtc.Ticks;
            var hash = await ValidationPaths.HashAsync(source, cancellationToken).ConfigureAwait(false);
            info.Refresh();
            if (length != info.Length || ticks != info.LastWriteTimeUtc.Ticks) { throw new IOException(UiText.Get("Source modifiée pendant la prévisualisation.")); }
            files.Add(new(source, destination, length, ticks, hash));
        }
        return new RenamePlan(Guid.NewGuid().ToString("N"), jpegPath, photo.RawPath, newStem, ValidationPaths.Signature(document), files);
    }, cancellationToken);

    internal static bool IsAssociatedXmp(string path, string jpeg, string? raw) =>
        new[] { Path.ChangeExtension(jpeg, ".xmp"), jpeg + ".xmp", (raw ?? jpeg) + ".xmp" }
            .Contains(path, StringComparer.OrdinalIgnoreCase);

    public static void ValidateStem(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem) || stem.Length > 180 || stem.EndsWith('.') || stem.EndsWith(' ')
            || stem.Any(character => character < 32 || "<>:\"/\\|?*".Contains(character)) || stem is "." or "..")
        { throw new ArgumentException(UiText.Get("Choisissez un nom simple sans extension, séparateur ni caractère interdit.")); }
        var first = stem.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (first is "CON" or "PRN" or "AUX" or "NUL" || first.Length == 4
            && (first.StartsWith("COM", StringComparison.Ordinal) || first.StartsWith("LPT", StringComparison.Ordinal))
            && "123456789¹²³".Contains(first[3]))
        { throw new ArgumentException(UiText.Get("Ce nom est réservé par Windows.")); }
    }

    public static void ValidateStructure(RenamePlan plan, SessionDocument document)
    {
        ValidateStem(plan.NewStem);
        if (!Guid.TryParseExact(plan.Id, "N", out _) || plan.Finalized || plan.InventorySignature != ValidationPaths.Signature(document))
        { throw new InvalidOperationException(UiText.Get("Le projet a changé ou le plan est invalide. Recréez la prévisualisation.")); }
        var photo = document.Entries.Single(entry => string.Equals(entry.Photo?.JpegPath, plan.JpegPath, StringComparison.OrdinalIgnoreCase)).Photo!;
        if (photo.RawPath is null && document.SourceFor(plan.JpegPath)?.Mode is null or ImportMode.Pairs || !string.Equals(photo.RawPath, plan.RawPath, StringComparison.OrdinalIgnoreCase)
            || document.ValidatedPhotos.Contains(plan.JpegPath, StringComparer.OrdinalIgnoreCase)) { throw new IOException(UiText.Get("Paire non modifiable.")); }
        var stem = Path.GetFileNameWithoutExtension(photo.JpegPath);
        var directory = Path.GetDirectoryName(photo.JpegPath)!;
        if (!string.Equals(directory, Path.GetDirectoryName(plan.RawPath ?? plan.JpegPath), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(stem, Path.GetFileNameWithoutExtension(plan.RawPath ?? plan.JpegPath), StringComparison.OrdinalIgnoreCase)
            || string.Equals(stem, plan.NewStem, StringComparison.OrdinalIgnoreCase)) { throw new IOException(UiText.Get("Noms de paire invalides.")); }
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in plan.Files)
        {
            if (!sources.Add(file.Source) || !targets.Add(file.Destination) || !Enum.IsDefined(file.State)
                || file.Length < 0 || file.Sha256.Length != 64 || file.Sha256.Any(character => !Uri.IsHexDigit(character))
                || document.SourceFor(file.Source) is null
                || !(string.Equals(file.Source, photo.JpegPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(file.Source, photo.RawPath, StringComparison.OrdinalIgnoreCase) || IsAssociatedXmp(file.Source, photo.JpegPath, photo.RawPath))
                || !string.Equals(file.Destination, Path.Combine(directory, plan.NewStem + Path.GetFileName(file.Source)[stem.Length..]), StringComparison.Ordinal))
            { throw new IOException(UiText.Get("Plan de renommage incohérent.")); }
        }
        if (!sources.Contains(plan.JpegPath) || plan.RawPath != null && !sources.Contains(plan.RawPath)) { throw new IOException(UiText.Get("Paire incomplète dans le plan.")); }
    }
}

/// <summary>Durable intent precedes each same-directory move; interruption is explicit and resumable.</summary>
public sealed class PhotoRenamer(IPhotoRenameJournal journal)
{
    public Task ExecuteAsync(RenamePlan plan, SessionDocument document, bool confirmed, bool resume = false,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        if (!confirmed) { throw new InvalidOperationException(UiText.Get("Confirmez le plan avant de renommer.")); }
        PhotoRenamePlanner.ValidateStructure(plan, document);
        if (!resume)
        {
            if (plan.Files.Any(file => file.State != RenameState.Pending)) { throw new IOException(UiText.Get("Plan initial déjà commencé.")); }
            await journal.BeginRenameAsync(plan).ConfigureAwait(false);
        }
        var files = plan.Files.ToArray();
        var current = plan with { Files = files, Error = null };
        try
        {
            CheckNewCompanions(current, document);
            for (var index = 0; index < files.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = files[index];
                ValidationPaths.CheckNoLinks(file.Source);
                ValidationPaths.CheckNoLinks(file.Destination);
                if (Directory.Exists(file.Destination)) { throw new IOException(UiText.Get("Un dossier occupe la destination.")); }
                if (File.Exists(file.Source))
                {
                    if (file.State == RenameState.Completed || File.Exists(file.Destination)) { throw new IOException(UiText.Get("Collision ou source recréée : ") + file.Destination); }
                    await VerifyAsync(file.Source, file, cancellationToken).ConfigureAwait(false);
                    files[index] = file = file with { State = RenameState.Moving };
                    await journal.SaveRenameAsync(current).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(file.Source, file.Destination, false);
                }
                else if (file.State == RenameState.Pending) { throw new IOException(UiText.Get("Source absente avant le début de son renommage : ") + file.Source); }
                await VerifyAsync(file.Destination, file, cancellationToken).ConfigureAwait(false);
                files[index] = file with { State = RenameState.Completed };
                await journal.SaveRenameAsync(current).ConfigureAwait(false);
            }
            CheckNewCompanions(current, document);
            foreach (var file in files)
            {
                if (File.Exists(file.Source)) { throw new IOException(UiText.Get("Source recréée pendant le renommage : ") + file.Source); }
                await VerifyAsync(file.Destination, file, cancellationToken).ConfigureAwait(false);
            }
            await journal.CommitRenameAsync(current).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await journal.SaveRenameAsync(current with { Error = exception.Message }).ConfigureAwait(false);
            throw;
        }
    }, cancellationToken);

    private static void CheckNewCompanions(RenamePlan plan, SessionDocument document)
    {
        var sources = plan.Files.Select(file => file.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = plan.Files.Select(file => file.Destination).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var directory = Path.GetDirectoryName(plan.JpegPath)!;
        ValidationPaths.CheckNoLinks(directory);
        foreach (var sibling in Directory.EnumerateFiles(directory))
        {
            var oldStem = Path.GetFileNameWithoutExtension(plan.JpegPath);
            var isPair = string.Equals(Path.GetFileNameWithoutExtension(sibling), oldStem, StringComparison.OrdinalIgnoreCase)
                && (Path.GetExtension(sibling).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    || Path.GetExtension(sibling).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                    || document.Options.RawExtensions.Contains(Path.GetExtension(sibling), StringComparer.OrdinalIgnoreCase));
            if (isPair && document.SourceFor(plan.JpegPath) is { } folder && !folder.Mode.Includes(sibling)
                && !sources.Contains(Path.ChangeExtension(plan.JpegPath, ".xmp"))) { continue; }
            var destinationPair = string.Equals(Path.GetFileNameWithoutExtension(sibling), plan.NewStem, StringComparison.OrdinalIgnoreCase)
                && (Path.GetExtension(sibling).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    || Path.GetExtension(sibling).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                    || document.Options.RawExtensions.Contains(Path.GetExtension(sibling), StringComparer.OrdinalIgnoreCase));
            var destinationSidecar = new[] { Path.Combine(directory, plan.NewStem + ".xmp"),
                Path.Combine(directory, plan.NewStem + Path.GetExtension(plan.JpegPath) + ".xmp"),
                Path.Combine(directory, plan.NewStem + Path.GetExtension(plan.RawPath ?? plan.JpegPath) + ".xmp") }.Contains(sibling, StringComparer.OrdinalIgnoreCase);
            if ((isPair || PhotoRenamePlanner.IsAssociatedXmp(sibling, plan.JpegPath, plan.RawPath)) && !sources.Contains(sibling)
                || (destinationSidecar || destinationPair) && !targets.Contains(sibling)) { throw new IOException(UiText.Get("Fichier compagnon apparu après la prévisualisation : ") + sibling); }
        }
    }

    private static async Task VerifyAsync(string path, RenameFile expected, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != expected.Length || info.LastWriteTimeUtc.Ticks != expected.ModifiedTicks
            || await ValidationPaths.HashAsync(path, token).ConfigureAwait(false) != expected.Sha256)
        { throw new IOException(UiText.Get("Fichier absent ou modifié : ") + path); }
    }
}
