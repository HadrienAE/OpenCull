using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenCull.Core;

public enum FileActionKind { Move, Recycle, Copy }
public enum FileActionState { Pending, Copying, CopyReady, Verified, Removing, Completed, Moving }

public sealed record ValidationDestinations(string A, string B, string C, bool PreserveSubfolders);
public sealed record ValidationIssue(string Path, string Message, bool Blocking);
public sealed record PlannedFile(
    string Id, string PhotoPath, PhotoCategory Category, FileActionKind Kind, string Source, string? Destination,
    long Length, long ModifiedTicks, string Sha256, FileActionState State = FileActionState.Pending,
    string? RemovalResult = null)
{
    public int Rating { get; init; }
    public bool Generated { get; init; }
    public string? OutputHash { get; init; }
    public long? OutputLength { get; init; }
    // Persist the strategy so existing journals continue their original copy workflow.
    public bool DirectMove { get; init; }

    internal bool CanMoveDirectly() =>
        Kind == FileActionKind.Move && Rating == 0 && !Generated && OutputHash is null
        && Destination is not null && OperatingSystem.IsWindows()
        && string.Equals(Path.GetPathRoot(Source), Path.GetPathRoot(Destination), StringComparison.OrdinalIgnoreCase);
}
public sealed record ValidationBatch(
    string Id, DateTime CreatedUtc, string RootFolder, ValidationDestinations Destinations,
    string InventorySignature, IReadOnlyList<PlannedFile> Files, IReadOnlyList<ValidationIssue> Issues,
    bool Authorized = false, bool Finalized = false, string? Error = null)
{
    public bool ExportRatings { get; init; }
    public bool KeepOriginals { get; init; }
    public IReadOnlyList<string> HiddenPhotos { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasChanges => Files.Count > 0 || HiddenPhotos.Count > 0;
    public IReadOnlyList<CategoryDefinition>? Categories { get; init; }
    public IReadOnlyList<CategoryExportPhoto>? CategoryPhotos { get; init; }
}

public static class ValidationPaths
{
    public static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static void CheckNoLinks(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if (!File.Exists(current) && !Directory.Exists(current)) { continue; }
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
            {
                throw new IOException(UiText.Get("Lien, jonction ou fichier hors ligne non pris en charge : ") + current);
            }
        }
    }

    public static bool HasSidecar(string path) =>
        File.Exists(Path.ChangeExtension(path, ".xmp")) || File.Exists(path + ".xmp");

    public static bool IsDestination(string folder)
    {
        if (Path.IsPathFullyQualified(folder))
        {
            try
            {
                var full = Path.GetFullPath(folder);
                var root = Path.GetPathRoot(full)!;
                return full[root.Length..].Split('/', '\\').All(part =>
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !part.EndsWith('.') && !part.EndsWith(' '));
            }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
            { return false; }
        }
        if (!folder.StartsWith("./", StringComparison.Ordinal) && !folder.StartsWith(@".\", StringComparison.Ordinal))
        { return false; }
        var invalid = Path.GetInvalidFileNameChars();
        var parts = folder[2..].TrimEnd('/', '\\').Split('/', '\\');
        return parts.All(part => !string.IsNullOrWhiteSpace(part) && !part.EndsWith('.')
            && !part.EndsWith(' ') && part.IndexOfAny(invalid) < 0);
    }

    public static string Destination(string root, string folder, string source, bool preserve)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!IsDestination(folder)) { throw new IOException(UiText.Get("Indiquez un chemin complet ou un sous-dossier comme ./Export.")); }
        var absolute = Path.IsPathFullyQualified(folder);
        var destinationRoot = absolute ? Path.GetFullPath(folder)
            : Path.GetFullPath(folder[2..].Replace('\\', Path.DirectorySeparatorChar), Path.GetFullPath(root));
        if (!absolute && !IsWithin(root, destinationRoot)) { throw new IOException(UiText.Get("Destination hors du dossier importé.")); }

        var relative = preserve ? Path.GetRelativePath(root, source) : Path.GetFileName(source);
        var destination = Path.GetFullPath(Path.Combine(destinationRoot, relative));
        if (!IsWithin(destinationRoot, destination)) { throw new IOException(UiText.Get("Destination hors du dossier choisi.")); }
        CheckNoLinks(destination);
        for (var parent = Path.GetDirectoryName(destination); parent is not null && !Directory.Exists(parent); parent = Path.GetDirectoryName(parent))
        {
            if (File.Exists(parent)) { throw new IOException(UiText.Get("Un fichier occupe un dossier de destination : ") + parent); }
        }
        var volumeRoot = Path.GetPathRoot(destination)!;
        if (!Directory.Exists(volumeRoot)) { throw new DirectoryNotFoundException(UiText.Get("Disque de destination indisponible : ") + volumeRoot); }
        return destination;
    }

    public static string Signature(SessionDocument document, bool includeCategoryIds = false)
    {
        if (includeCategoryIds)
        {
            var identified = document.Entries.Where(entry => entry.Photo is not null).Select(entry =>
                new { entry.Photo!.JpegPath, entry.Photo.RawPath, entry.Photo.CategoryId, entry.Photo.Rating });
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Photos = identified, document.ValidatedPhotos }))));
        }
        var values = document.Entries.Where(entry => entry.Photo is not null).Select(entry =>
            new { entry.Photo!.JpegPath, entry.Photo.RawPath, entry.Photo.Category, entry.Photo.Rating });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { Photos = values, document.ValidatedPhotos }))));
    }

    public static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        CheckNoLinks(path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false));
    }
}

/// <summary>Produces a read-only plan. Every classified pair is either fully planned or untouched.</summary>
public sealed class ValidationPlanner
{
    public Task<ValidationBatch> PlanCategoriesAsync(SessionDocument document, IReadOnlyList<CategoryDefinition> categories,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default, bool preserveSubfolders = false, bool keepOriginals = false, bool exportRatings = false)
        => CategoryExportRules.PlanAsync(document, categories, progress, cancellationToken, preserveSubfolders, keepOriginals, exportRatings);
    public Task<ValidationBatch> PlanAsync(SessionDocument document, ValidationDestinations destinations,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var root = Path.GetFullPath(document.RootFolder);
        var files = new List<PlannedFile>();
        var issues = new List<ValidationIssue>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validatedPaths = document.ValidatedPhotos.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var catalogPaths = document.Entries.Where(entry => entry.Photo is not null)
            .SelectMany(entry => new[] { entry.Photo!.JpegPath, entry.Photo.RawPath }).Where(path => path is not null)
            .Select(path => Path.GetFullPath(path!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Photo is not { } photo)
            {
                issues.Add(new(entry.Name, "Anomalie d'inventaire : fichiers laissés intacts.", false));
                continue;
            }

            if (validatedPaths.Contains(photo.JpegPath))
            {
                issues.Add(new(photo.JpegPath, "Photo déjà validée : laissée intacte.", false));
                continue;
            }

            if (photo.Category == PhotoCategory.Unclassified) { continue; }
            var pair = new List<PlannedFile>();
            try
            {
                if (photo.RawPath is null) { throw new IneligiblePairException(UiText.Get("JPEG sans RAW : laissé intact.")); }
                var sourceFolder = document.SourceFor(photo.JpegPath);
                if (!Path.IsPathFullyQualified(photo.JpegPath) || !Path.IsPathFullyQualified(photo.RawPath)
                    || sourceFolder is null || !sourceFolder.Contains(photo.RawPath))
                {
                    throw new IOException(UiText.Get("Chemin source hors du dossier du projet."));
                }

                entry.CheckCompanion();
                CheckPair(photo, document.Options);
                if (ValidationPaths.HasSidecar(photo.JpegPath) || ValidationPaths.HasSidecar(photo.RawPath))
                {
                    throw new IneligiblePairException(UiText.Get("Sidecar XMP présent : paire laissée intacte jusqu'à l'étape Lightroom."));
                }

                foreach (var source in new[] { photo.JpegPath, photo.RawPath })
                {
                    progress?.Report(UiText.Get("Vérification : ") + source);
                    var kind = photo.Category == PhotoCategory.Rejected
                        || photo.Category == PhotoCategory.JpegOnly && source == photo.RawPath ? FileActionKind.Recycle : FileActionKind.Move;
                    var folder = photo.Category switch
                    {
                        PhotoCategory.JpegOnly => destinations.A,
                        PhotoCategory.GoodToEdit => destinations.B,
                        PhotoCategory.BestToEdit => destinations.C,
                        _ => "",
                    };
                    var destination = kind == FileActionKind.Move
                        ? ValidationPaths.Destination(sourceFolder.Folder, folder, source, destinations.PreserveSubfolders) : null;
                    if (destination is not null && (File.Exists(destination) || Directory.Exists(destination) || catalogPaths.Contains(destination)))
                    {
                        throw new IOException(UiText.Get("Collision : aucun fichier ne sera écrasé. ") + destination);
                    }

                    ValidationPaths.CheckNoLinks(source);
                    var info = new FileInfo(source);
                    var length = info.Length;
                    var modified = info.LastWriteTimeUtc.Ticks;
                    var hash = await ValidationPaths.HashAsync(source, cancellationToken).ConfigureAwait(false);
                    if (source == photo.JpegPath) { CategoryExportRules.CheckJpegHash(entry, hash); }
                    info.Refresh();
                    if (length != info.Length || modified != info.LastWriteTimeUtc.Ticks)
                    {
                        throw new IOException(UiText.Get("Le fichier a changé pendant la prévisualisation."));
                    }

                    var step = new PlannedFile(Guid.NewGuid().ToString("N"), photo.JpegPath, photo.Category, kind, source,
                        destination, length, modified, hash);
                    pair.Add(step with { DirectMove = step.CanMoveDirectly() });
                }

                foreach (var step in pair.Where(step => step.Destination is not null))
                {
                    if (!targets.Add(step.Destination!)) { throw new IOException(UiText.Get("Deux sources ciblent le même fichier : ") + step.Destination); }
                }

                files.AddRange(pair);
            }
            catch (IneligiblePairException exception) { issues.Add(new(photo.JpegPath, exception.Message, false)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                issues.Add(new(photo.JpegPath, exception.Message, true));
            }
        }

        return new ValidationBatch(Guid.NewGuid().ToString("N"), DateTime.UtcNow, root, destinations,
            ValidationPaths.Signature(document), files, issues);
    }, cancellationToken);

    internal static void CheckPair(LogicalPhoto photo, InventoryOptions options)
    {
        if (photo.RawPath is null || !File.Exists(photo.JpegPath) || !File.Exists(photo.RawPath))
        {
            throw new IOException(UiText.Get("Paire source absente ou disque indisponible."));
        }

        if (!options.RawExtensions.Contains(Path.GetExtension(photo.RawPath), StringComparer.OrdinalIgnoreCase)
            || !new[] { ".jpg", ".jpeg" }.Contains(Path.GetExtension(photo.JpegPath), StringComparer.OrdinalIgnoreCase))
        {
            throw new IneligiblePairException(UiText.Get("Extensions de la paire non reconnues : fichiers laissés intacts."));
        }

        var directory = Path.GetDirectoryName(photo.JpegPath)!;
        var stem = Path.GetFileNameWithoutExtension(photo.JpegPath);
        var candidates = Directory.EnumerateFiles(directory).Where(path =>
            Path.GetFileNameWithoutExtension(path).Equals(stem, StringComparison.OrdinalIgnoreCase)).ToArray();
        var jpegs = candidates.Count(path => new[] { ".jpg", ".jpeg" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
        var raws = candidates.Count(path => options.RawExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
        if (jpegs != 1 || raws != 1 || !Path.GetDirectoryName(photo.RawPath)!.Equals(directory, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileNameWithoutExtension(photo.RawPath).Equals(stem, StringComparison.OrdinalIgnoreCase))
        {
            throw new IneligiblePairException(UiText.Get("Appairage devenu ambigu : fichiers laissés intacts."));
        }
    }

    private sealed class IneligiblePairException(string message) : IOException(message);
}
