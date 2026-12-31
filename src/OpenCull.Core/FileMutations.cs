using System.Security.Cryptography;

namespace OpenCull.Core;

public enum MutationKind { Transform, Recycle }
public enum MutationState { Pending, Started, Completed }
public sealed record MutationFile(string Source, string BeforeHash, string? AfterHash, string? Temporary, string? Backup, MutationState State = MutationState.Pending);
public sealed record FileMutationBatch(string Id, MutationKind Kind, string InventorySignature, PhotoTransform? Transform,
    IReadOnlyList<MutationFile> Files, bool Finalized = false, string? Error = null);
public interface IFileMutationJournal
{
    Task BeginMutationAsync(FileMutationBatch plan);
    Task SaveMutationAsync(FileMutationBatch plan);
    Task CommitMutationAsync(FileMutationBatch plan);
}

public static class FileMutationRules
{
    public static void Validate(FileMutationBatch plan, SessionDocument document)
    {
        if (!Guid.TryParseExact(plan.Id, "N", out _) || plan.Finalized || plan.Files.Count == 0 || plan.InventorySignature != ValidationPaths.Signature(document)
            || !Enum.IsDefined(plan.Kind) || plan.Files.Select(file => file.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Files.Count)
        { throw new IOException(UiText.Get("Plan périmé ou incohérent.")); }
        var photos = plan.Kind == MutationKind.Transform
            ? document.Entries.Where(entry => entry.Photo is not null).ToDictionary(entry => entry.Photo!.JpegPath, StringComparer.OrdinalIgnoreCase)
            : [];
        var validated = plan.Kind == MutationKind.Transform ? document.ValidatedPhotos.ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var catalogStems = plan.Kind == MutationKind.Recycle
            ? document.Entries.SelectMany(RecyclePaths.EntryPaths).Select(path => RecyclePaths.Stem(path, document.Options)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        foreach (var file in plan.Files)
        {
            if (!Path.IsPathFullyQualified(file.Source) || document.SourceFor(file.Source) is null || file.BeforeHash.Length != 64
                || file.BeforeHash.Any(character => !Uri.IsHexDigit(character)) || !Enum.IsDefined(file.State)) { throw new IOException(UiText.Get("Source invalide dans le plan.")); }
            if (plan.Kind == MutationKind.Transform)
            {
                if (!RecyclePaths.IsJpeg(file.Source) || plan.Transform is null || !Enum.IsDefined(plan.Transform.Value) || !photos.ContainsKey(file.Source)
                    || validated.Contains(file.Source)
                    || file.Temporary != file.Source + ".culling-" + plan.Id + ".tmp" || file.Backup != file.Source + ".culling-" + plan.Id + ".bak"
                    || file.AfterHash?.Length != 64 || file.AfterHash.Any(character => !Uri.IsHexDigit(character)))
                { throw new IOException(UiText.Get("Plan de transformation incohérent.")); }
            }
            else if (plan.Transform is not null || file.AfterHash is not null || file.Temporary is not null || file.Backup is not null
                || !ImmediateRecycleService.Included(document, file.Source) || !RecyclePaths.Supported(file.Source, document.Options) || !catalogStems.Contains(RecyclePaths.Stem(file.Source, document.Options)))
            { throw new IOException(UiText.Get("Plan de Corbeille incohérent.")); }
        }
    }
}

public sealed class PhotoTransformService(IFileMutationJournal journal)
{
    public Task<FileMutationBatch> PlanAsync(SessionDocument document, IEnumerable<string> selected, PhotoTransform transform,
        CancellationToken token = default) => Task.Run(async () =>
    {
        var id = Guid.NewGuid().ToString("N");
        var files = new List<MutationFile>();
        foreach (var path in selected.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested(); CheckSidecars(document, path);
            ValidationPaths.CheckNoLinks(path);
            var info = new FileInfo(path);
            if (info.Length > 256L * 1024 * 1024) { throw new IOException(UiText.Get("JPEG trop volumineux pour cette transformation.")); }
            var before = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            var after = JpegOrientation.Transform(before, transform);
            files.Add(new(path, Hash(before), Hash(after), path + ".culling-" + id + ".tmp", path + ".culling-" + id + ".bak"));
        }
        var plan = new FileMutationBatch(id, MutationKind.Transform, ValidationPaths.Signature(document), transform, files);
        FileMutationRules.Validate(plan, document); return plan;
    }, token);

    public Task ExecuteAsync(FileMutationBatch plan, SessionDocument document, bool confirmed, bool resume = false, CancellationToken token = default) => Task.Run(async () =>
    {
        if (!confirmed) { throw new InvalidOperationException(UiText.Get("Confirmez la transformation des JPEG.")); }
        FileMutationRules.Validate(plan, document);
        if (!resume)
        {
            if (plan.Files.Any(file => file.State != MutationState.Pending)) { throw new IOException(UiText.Get("Plan initial déjà commencé.")); }
            await journal.BeginMutationAsync(plan).ConfigureAwait(false);
        }
        var files = plan.Files.ToArray(); var current = plan with { Files = files, Error = null };
        try
        {
            for (var index = 0; index < files.Length; index++)
            {
                token.ThrowIfCancellationRequested(); var file = files[index];
                CheckSidecars(document, file.Source);
                ValidationPaths.CheckNoLinks(file.Source); ValidationPaths.CheckNoLinks(file.Temporary!); ValidationPaths.CheckNoLinks(file.Backup!);
                var hash = await ValidationPaths.HashAsync(file.Source, token).ConfigureAwait(false);
                if (hash == file.AfterHash && file.State != MutationState.Pending)
                {
                    if (await ValidationPaths.HashAsync(file.Backup!, token).ConfigureAwait(false) != file.BeforeHash) { throw new IOException(UiText.Get("Sauvegarde originale modifiée.")); }
                }
                else
                {
                    if (hash != file.BeforeHash || file.State == MutationState.Completed) { throw new IOException(UiText.Get("Le JPEG a changé depuis la prévisualisation.")); }
                    if (File.Exists(file.Backup) || Directory.Exists(file.Backup)) { throw new IOException(UiText.Get("Collision avec la sauvegarde originale.")); }
                    files[index] = file = file with { State = MutationState.Started };
                    await journal.SaveMutationAsync(current).ConfigureAwait(false);
                    var before = await File.ReadAllBytesAsync(file.Source, token).ConfigureAwait(false);
                    if (Hash(before) != file.BeforeHash) { throw new IOException(UiText.Get("JPEG modifié avant écriture.")); }
                    var after = JpegOrientation.Transform(before, plan.Transform!.Value);
                    if (Hash(after) != file.AfterHash) { throw new IOException(UiText.Get("Transformation inattendue.")); }
                    if (File.Exists(file.Temporary))
                    {
                        if (await ValidationPaths.HashAsync(file.Temporary!, token).ConfigureAwait(false) != file.AfterHash)
                        { File.Move(file.Temporary!, file.Temporary + ".interrupted-" + Guid.NewGuid().ToString("N"), false); }
                    }
                    if (!File.Exists(file.Temporary))
                    {
                        await using var output = new FileStream(file.Temporary!, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
                        await output.WriteAsync(after, token).ConfigureAwait(false); await output.FlushAsync(token).ConfigureAwait(false); output.Flush(true);
                    }
                    token.ThrowIfCancellationRequested();
                    if (await ValidationPaths.HashAsync(file.Source, token).ConfigureAwait(false) != file.BeforeHash) { throw new IOException(UiText.Get("JPEG modifié avant remplacement.")); }
                    File.Replace(file.Temporary!, file.Source, file.Backup!, false);
                    if (await ValidationPaths.HashAsync(file.Source, token).ConfigureAwait(false) != file.AfterHash
                        || await ValidationPaths.HashAsync(file.Backup!, token).ConfigureAwait(false) != file.BeforeHash) { throw new IOException(UiText.Get("Vérification après remplacement impossible.")); }
                }
                files[index] = file with { State = MutationState.Completed }; await journal.SaveMutationAsync(current).ConfigureAwait(false);
            }
            await journal.CommitMutationAsync(current).ConfigureAwait(false);
        }
        catch (Exception exception) { await journal.SaveMutationAsync(current with { Error = exception.Message }).ConfigureAwait(false); throw; }
    }, token);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static void CheckSidecars(SessionDocument document, string path)
    {
        var photo = document.Entries.Single(entry => string.Equals(entry.Photo?.JpegPath, path, StringComparison.OrdinalIgnoreCase)).Photo!;
        if (ValidationPaths.HasSidecar(path) || photo.RawPath is { } raw && ValidationPaths.HasSidecar(raw))
        { throw new IOException(UiText.Get("XMP associé présent : JPEG laissé intact pour préserver les retouches.")); }
    }
}
