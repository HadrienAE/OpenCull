using System.Runtime.InteropServices;

namespace OpenCull.Core;

public interface IValidationJournal
{
    Task SaveBatchAsync(ValidationBatch batch);
    Task SaveFileAsync(string batchId, PlannedFile file);
    Task CommitResultsAsync(ValidationBatch batch);
}

public interface IPhotoRemoval
{
    /// <summary>Returns a removal description, or throws without silently choosing permanent deletion.</summary>
    Task<string> RemoveAsync(PlannedFile file, CancellationToken cancellationToken);
}

public sealed record ValidationExecutionProgress(PlannedFile File, int Completed, int Total);

/// <summary>Verifies copies, journals direct moves, then processes source removals.</summary>
public sealed class ValidationExecutor(IValidationJournal journal, IPhotoRemoval removal)
{
    public Task<ValidationBatch> ExecuteAsync(ValidationBatch batch, SessionDocument current,
        bool confirmed, IProgress<string>? progress = null, CancellationToken cancellationToken = default,
        IProgress<ValidationExecutionProgress>? executionProgress = null) =>
        Task.Run(() => ExecuteCoreAsync(batch, current, confirmed, progress, cancellationToken, executionProgress), cancellationToken);

    private async Task<ValidationBatch> ExecuteCoreAsync(ValidationBatch batch, SessionDocument current,
        bool confirmed, IProgress<string>? progress, CancellationToken cancellationToken, IProgress<ValidationExecutionProgress>? executionProgress)
    {
        if (!confirmed) { throw new InvalidOperationException(UiText.Get("La confirmation explicite est requise.")); }
        if (batch.Finalized) { return batch; }
        if (batch.Issues.Any(issue => issue.Blocking) || !batch.HasChanges)
        {
            throw new InvalidOperationException(UiText.Get("Le plan contient des erreurs bloquantes ou aucune opération."));
        }

        if (batch.InventorySignature != ValidationPaths.Signature(current, batch.Categories is not null)
            || !string.Equals(Path.GetFullPath(current.RootFolder), batch.RootFolder, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(UiText.Get("Le classement a changé : refaites la prévisualisation."));
        }

        ValidateStructure(batch, current);
        var volumes = await ExportSpace.CheckAsync(batch.Files, DiskCapacity.Read, cancellationToken).ConfigureAwait(false);
        if (volumes.FirstOrDefault(volume => volume.Blocked) is { } blocked)
        {
            var message = blocked.Capacity is null ? UiText.Get("Disque inaccessible") : UiText.Get("Espace insuffisant");
            throw new IOException($"{blocked.Root} · {message}");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var categoryPhotos = batch.CategoryPhotos?.ToDictionary(photo => photo.JpegPath, StringComparer.OrdinalIgnoreCase);
        var steps = batch.Files.ToArray();
        var completed = steps.Count(step => step.State == FileActionState.Completed);
        batch = batch with { Authorized = true, Error = null, Files = steps };
        await journal.SaveBatchAsync(batch).ConfigureAwait(false);
        async Task Set(int index, PlannedFile step)
        {
            await journal.SaveFileAsync(batch.Id, step).ConfigureAwait(false);
            steps[index] = step;
            if (step.State == FileActionState.Completed) { completed++; }
            executionProgress?.Report(new(step, completed, steps.Length));
        }

        try
        {
            // Finish all writes that require additional space before moving any source.
            for (var index = 0; index < steps.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = steps[index];
                if (step.Kind == FileActionKind.Recycle || step.DirectMove) { continue; }
                if (step.State == FileActionState.Completed)
                {
                    await CheckDestinationAsync(step, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                progress?.Report(UiText.Get("Copie / vérification : ") + step.Source);
                var destination = step.Destination!;
                ValidationPaths.CheckNoLinks(destination);
                var partial = destination + $".culling-{batch.Id}-{step.Id}.partial";
                if (step.State < FileActionState.CopyReady)
                {
                    if (!step.Generated) { await CheckSourceAsync(step, cancellationToken).ConfigureAwait(false); }
                    else if (File.Exists(step.Source)) { throw new IOException(UiText.Get("Un XMP est apparu depuis la prévisualisation.")); }
                    if (File.Exists(destination) || Directory.Exists(destination)) { throw new IOException(UiText.Get("Collision apparue : ") + destination); }
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    ValidationPaths.CheckNoLinks(destination);
                    if (File.Exists(partial))
                    {
                        ValidationPaths.CheckNoLinks(partial);
                        if (step.State != FileActionState.Copying) { throw new IOException(UiText.Get("Fichier temporaire inattendu : ") + partial); }
                        // Preserve interrupted partial data rather than truncating any existing file.
                        File.Move(partial, partial + ".interrupted-" + Guid.NewGuid().ToString("N"), false);
                    }

                    step = step with { State = FileActionState.Copying };
                    await Set(index, step).ConfigureAwait(false);
                    await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        1024 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
                    {
                        if (step.Rating > 0)
                        {
                            var bytes = await RatingTransfer.RenderAsync(step, cancellationToken).ConfigureAwait(false);
                            await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            await using var input = new FileStream(step.Source, FileMode.Open, FileAccess.Read, FileShare.Read,
                                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                        }
                        output.Flush(flushToDisk: true);
                    }

                    if (await ValidationPaths.HashAsync(partial, cancellationToken).ConfigureAwait(false) != (step.OutputHash ?? step.Sha256))
                    {
                        throw new IOException(UiText.Get("La copie ne correspond pas à la source prévue."));
                    }

                    File.SetLastWriteTimeUtc(partial, new DateTime(step.ModifiedTicks, DateTimeKind.Utc));
                    step = step with { State = FileActionState.CopyReady };
                    await Set(index, step).ConfigureAwait(false);
                }

                if (step.State == FileActionState.CopyReady)
                {
                    if (!File.Exists(destination))
                    {
                        if (await ValidationPaths.HashAsync(partial, cancellationToken).ConfigureAwait(false) != (step.OutputHash ?? step.Sha256))
                        {
                            throw new IOException(UiText.Get("Copie temporaire modifiée depuis l'interruption."));
                        }

                        File.Move(partial, destination, overwrite: false);
                    }

                    // A crash after publication but before the next journal commit is recoverable by hash.
                    await CheckDestinationAsync(step, cancellationToken).ConfigureAwait(false);
                    step = step with { State = FileActionState.Verified };
                    await Set(index, step).ConfigureAwait(false);
                }
            }

            for (var index = 0; index < steps.Length; index++)
            {
                var step = steps[index];
                if (!step.DirectMove) { continue; }
                cancellationToken.ThrowIfCancellationRequested();
                if (batch.Categories is not null)
                {
                    CategoryExportRules.CheckLiveCompanions(categoryPhotos![step.PhotoPath], current.Options);
                }
                else if (ValidationPaths.HasSidecar(step.Source))
                {
                    throw new IOException(UiText.Get("Un sidecar XMP est apparu ; source conservée."));
                }
                progress?.Report(UiText.Get("Déplacer") + " · " + step.Source);
                await MoveDirectAsync(step, updated => Set(index, updated), cancellationToken).ConfigureAwait(false);
            }

            for (var index = 0; index < steps.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = steps[index];
                if (step.State == FileActionState.Completed) { continue; }
                if (step.Kind == FileActionKind.Copy)
                {
                    await CheckDestinationAsync(step, cancellationToken).ConfigureAwait(false);
                    await Set(index, step with { State = FileActionState.Completed }).ConfigureAwait(false);
                    continue;
                }
                progress?.Report(UiText.Get("Retrait de la source : ") + step.Source);
                if (batch.Categories is null)
                {
                    if (ValidationPaths.HasSidecar(step.Source)) { throw new IOException(UiText.Get("Un sidecar XMP est apparu ; source conservée.")); }
                }
                else
                {
                    CategoryExportRules.CheckLiveCompanions(categoryPhotos![step.PhotoPath], current.Options);
                }
                if (step.Kind == FileActionKind.Move) { await CheckDestinationAsync(step, cancellationToken).ConfigureAwait(false); }
                if (!File.Exists(step.Source))
                {
                    if (step.State != FileActionState.Removing) { throw new IOException(UiText.Get("Source disparue sans retrait journalisé.")); }
                    await Set(index, step with { State = FileActionState.Completed, RemovalResult = "Absent after an interrupted removal" }).ConfigureAwait(false);
                    continue;
                }

                await CheckSourceAsync(step, cancellationToken).ConfigureAwait(false);
                step = step with { State = FileActionState.Removing };
                await Set(index, step).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                string outcome;
                if (step.Kind == FileActionKind.Move)
                {
                    // The preview explicitly authorizes a move; verified destination bytes remain available.
                    File.Delete(step.Source);
                    outcome = "Source removed after verified copy";
                }
                else { outcome = await removal.RemoveAsync(step, cancellationToken).ConfigureAwait(false); }
                if (File.Exists(step.Source)) { throw new IOException(UiText.Get("Le retrait n'a pas été effectué : ") + step.Source); }
                await Set(index, step with { State = FileActionState.Completed, RemovalResult = outcome }).ConfigureAwait(false);
            }

            // The catalog update is committed before marking the journal finalized; replay is idempotent.
            await journal.CommitResultsAsync(batch).ConfigureAwait(false);
            batch = batch with { Finalized = true, Error = null };
            await journal.SaveBatchAsync(batch).ConfigureAwait(false);
            return batch;
        }
        catch (Exception exception)
        {
            batch = batch with { Error = exception is OperationCanceledException ? "Cancelled; resume is available." : exception.Message };
            await journal.SaveBatchAsync(batch).ConfigureAwait(false);
            throw;
        }
    }

    // No COPY_ALLOWED or REPLACE_EXISTING flags. A changed volume or a collision
    // must stop the operation instead of implicitly copying or replacing a file.
    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool RenameFile(string source, string destination, uint flags);

    private static async Task MoveDirectAsync(PlannedFile step, Func<PlannedFile, Task> save, CancellationToken token)
    {
        var destination = step.Destination!;
        ValidationPaths.CheckNoLinks(step.Source);
        ValidationPaths.CheckNoLinks(destination);
        if (step.State == FileActionState.Completed)
        {
            await CheckDestinationAsync(step, token).ConfigureAwait(false);
            return;
        }

        // Only a durable intent allows recovery after a rename but before the final journal write.
        if (step.State == FileActionState.Pending || File.Exists(step.Source))
        {
            if (File.Exists(destination) || Directory.Exists(destination))
            {
                throw new IOException(UiText.Get("Collision apparue : ") + destination);
            }
            await CheckSourceAsync(step, token).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            ValidationPaths.CheckNoLinks(destination);
            if (step.State == FileActionState.Pending)
            {
                step = step with { State = FileActionState.Moving };
                await save(step).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if (!RenameFile(step.Source, destination, 0))
            {
                var error = new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                throw new IOException($"{destination} · {error.Message}", error);
            }
        }
        await CheckDestinationAsync(step, token).ConfigureAwait(false);
        await save(step with { State = FileActionState.Completed, RemovalResult = "Verified direct move" }).ConfigureAwait(false);
    }

    private static async Task CheckSourceAsync(PlannedFile step, CancellationToken token)
    {
        ValidationPaths.CheckNoLinks(step.Source);
        var info = new FileInfo(step.Source);
        if (info.Length != step.Length || info.LastWriteTimeUtc.Ticks != step.ModifiedTicks
            || await ValidationPaths.HashAsync(step.Source, token).ConfigureAwait(false) != step.Sha256)
        {
            throw new IOException(UiText.Get("La source a changé depuis la prévisualisation : ") + step.Source);
        }
    }

    private static async Task CheckDestinationAsync(PlannedFile step, CancellationToken token)
    {
        if (step.Destination is null || await ValidationPaths.HashAsync(step.Destination, token).ConfigureAwait(false) != (step.OutputHash ?? step.Sha256))
        {
            throw new IOException(UiText.Get("La destination n'est plus une copie vérifiée : ") + step.Destination);
        }
    }

    private static void ValidateStructure(ValidationBatch batch, SessionDocument current)
    {
        if (!Guid.TryParseExact(batch.Id, "N", out _)) { throw new InvalidDataException(UiText.Get("Identifiant de validation invalide.")); }
        if (!batch.Authorized && batch.Files.Any(step => step.State != FileActionState.Pending))
        {
            throw new InvalidDataException(UiText.Get("Un plan neuf ne peut pas contenir d'opérations déjà commencées."));
        }
        if ((batch.Categories is null && (batch.KeepOriginals || batch.HiddenPhotos.Count > 0))
            || batch.Files.Any(file => file.DirectMove
                ? batch.KeepOriginals || !file.CanMoveDirectly() || file.State is not (FileActionState.Pending or FileActionState.Moving or FileActionState.Completed)
                : file.State == FileActionState.Moving)
            || batch.Files.Any(file => !file.Generated && (file.Kind == FileActionKind.Copy) != batch.KeepOriginals)
            || batch.Categories is null && batch.Files.Any(file => file.Generated || file.OutputHash != null || file.Rating != 0))
        { throw new InvalidDataException(UiText.Get("Opération incompatible avec le mode de conservation des originaux.")); }
        if (batch.Categories is not null) { CategoryExportRules.Validate(batch, current); return; }
        var photos = current.Entries.Where(entry => entry.Photo is not null)
            .ToDictionary(entry => entry.Photo!.JpegPath, entry => entry.Photo!, StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in batch.Files)
        {
            if (ValidationPaths.HasSidecar(step.Source))
            {
                throw new IOException(UiText.Get("Un sidecar XMP est apparu : refaites la prévisualisation."));
            }
            if (!Guid.TryParseExact(step.Id, "N", out _) || !ids.Add(step.Id) || step.Length < 0
                || step.Sha256.Length != 64 || !step.Sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException(UiText.Get("Empreinte ou identifiant d'opération invalide."));
            }
            if (!photos.TryGetValue(step.PhotoPath, out var photo) || photo.RawPath is null
                || photo.Category != step.Category || photo.Category == PhotoCategory.Unclassified
                || !new[] { photo.JpegPath, photo.RawPath }.Contains(step.Source, StringComparer.OrdinalIgnoreCase)
                || current.SourceFor(step.Source) is not { } sourceFolder || !sourceFolder.Contains(step.PhotoPath) || !sources.Add(step.Source))
            {
                throw new InvalidDataException(UiText.Get("Le plan ne correspond pas au catalogue."));
            }

            var expectedKind = photo.Category == PhotoCategory.Rejected
                || photo.Category == PhotoCategory.JpegOnly && step.Source.Equals(photo.RawPath, StringComparison.OrdinalIgnoreCase)
                    ? FileActionKind.Recycle : FileActionKind.Move;
            if (step.Kind != expectedKind) { throw new InvalidDataException(UiText.Get("Type d'opération incohérent.")); }
            if (step.Kind == FileActionKind.Move)
            {
                var folder = step.Category switch { PhotoCategory.JpegOnly => batch.Destinations.A, PhotoCategory.GoodToEdit => batch.Destinations.B, _ => batch.Destinations.C };
                var expected = ValidationPaths.Destination(sourceFolder.Folder, folder, step.Source, batch.Destinations.PreserveSubfolders);
                if (!string.Equals(expected, step.Destination, StringComparison.OrdinalIgnoreCase) || !targets.Add(expected))
                {
                    throw new InvalidDataException(UiText.Get("Destination modifiée ou dupliquée."));
                }
            }
        }

        foreach (var photoGroup in batch.Files.GroupBy(step => step.PhotoPath, StringComparer.OrdinalIgnoreCase))
        {
            if (photoGroup.Count() != 2) { throw new InvalidDataException(UiText.Get("Une paire ne peut pas être traitée partiellement.")); }
            if (photoGroup.All(step => step.State == FileActionState.Pending))
            {
                ValidationPlanner.CheckPair(photos[photoGroup.Key], current.Options);
            }
        }
    }
}
