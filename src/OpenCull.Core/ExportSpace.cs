using System.Runtime.InteropServices;

namespace OpenCull.Core;

public readonly record struct DiskCapacity(long Available, long Total)
{
    public static DiskCapacity Read(string root)
    {
        // DriveInfo on Windows only accepts drive letters. UNC shares also
        // need the quota available to the current user, not server-wide free space.
        if (OperatingSystem.IsWindows())
        {
            if (!GetDiskFreeSpaceEx(Path.EndsInDirectorySeparator(root) ? root : root + "\\",
                out var available, out var total, out _))
            {
                throw new IOException(root);
            }
            return new(available, total);
        }
        var drive = new DriveInfo(root);
        return new(drive.AvailableFreeSpace, drive.TotalSize);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out long available, out long total, out long free);
}

public sealed record ExportSpace(string Root, long Required, DiskCapacity? Capacity)
{
    public bool Blocked => Capacity is not { } disk || Required > disk.Available;
    public bool Low => !Blocked && Capacity is { } disk && disk.Available - Required < disk.Total / 20m;

    public static async Task<IReadOnlyList<ExportSpace>> CheckAsync(IEnumerable<PlannedFile> files,
        Func<string, DiskCapacity> readCapacity, CancellationToken token = default)
    {
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Kind == FileActionKind.Recycle || file.Destination is null) { continue; }
            var root = Path.GetPathRoot(file.Destination)!;
            var bytes = 0L;
            if (!file.DirectMove && file.State < FileActionState.CopyReady)
            {
                // Interrupted partial files are retained. The next attempt writes a fresh copy.
                // Older journals lack the size of the rendered JPEG or XMP.
                bytes = file.Rating == 0 ? file.Length : file.OutputLength
                    ?? (await RatingTransfer.RenderAsync(file, token).ConfigureAwait(false)).LongLength;
                if (bytes < 0) { throw new InvalidDataException(file.Destination); }
            }
            totals[root] = checked(totals.GetValueOrDefault(root) + bytes);
        }

        var results = new List<ExportSpace>();
        foreach (var (root, required) in totals)
        {
            token.ThrowIfCancellationRequested();
            DiskCapacity? capacity = null;
            try
            {
                var disk = readCapacity(root);
                if (disk.Total > 0 && disk.Available >= 0) { capacity = disk; }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Keep inaccessible destinations visible so the user can reconnect and retry.
            }
            if (required > 0 || capacity is null) { results.Add(new(root, required, capacity)); }
        }
        return results.OrderByDescending(row => row.Blocked).ThenByDescending(row => row.Low).ToArray();
    }
}
