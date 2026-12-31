using System.IO;
using System.Runtime.InteropServices;
using OpenCull.Core;

namespace OpenCull.App;

/// <summary>Delegates recycling to Windows; permanent deletion is never silently authorized.</summary>
internal sealed class WindowsPhotoRemoval(nint owner, Func<string, Task<bool>> confirmPermanent) : IPhotoRemoval
{
    public async Task<string> RemoveAsync(PlannedFile file, CancellationToken cancellationToken)
    {
        var path = file.Source;
        cancellationToken.ThrowIfCancellationRequested();
        if (await ValidationPaths.HashAsync(path, cancellationToken).ConfigureAwait(false) != file.Sha256)
        {
            throw new IOException(UiText.Get("La source a changé avant son retrait."));
        }
        try
        {
            await RecycleOnStaAsync(path, owner, cancellationToken).ConfigureAwait(false);
            return "Windows Shell removal; a permanent fallback requires a native warning confirmation";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is COMException or IOException or NotSupportedException)
        {
            if (RecyclePaths.IsConfirmedAbsent(path)) { return "Source absent after Windows Shell operation"; }
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsNetworkLocation(path)) { throw new IOException(UiText.Get("La Corbeille n'a pas terminé l'opération ; aucune suppression définitive automatique."), exception); }
            if (!await confirmPermanent(path).ConfigureAwait(false))
            {
                throw new OperationCanceledException(UiText.Get("Suppression définitive refusée."), exception, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (await ValidationPaths.HashAsync(path, cancellationToken).ConfigureAwait(false) != file.Sha256)
            {
                throw new IOException(UiText.Get("Le fichier a changé pendant la confirmation ; il est conservé."));
            }

            File.Delete(path);
            return "Permanent deletion explicitly confirmed for this file";
        }
    }

    private static bool IsNetworkLocation(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).DriveType == DriveType.Network; }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    private static Task RecycleOnStaAsync(string path, nint owner, CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            IFileOperation? operation = null;
            IShellItem? item = null;
            try
            {
                token.ThrowIfCancellationRequested();
                ValidationPaths.CheckNoLinks(path);
                var type = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!;
                operation = (IFileOperation)Activator.CreateInstance(type)!;
                var iid = typeof(IShellItem).GUID;
                SHCreateItemFromParsingName(Path.GetFullPath(path), 0, ref iid, out item);
                operation.SetOwnerWindow(owner);
                // Skip routine recycle confirmation. WANTNUKEWARNING overrides NOCONFIRMATION
                // for permanent removal; RECYCLEONDELETE requests recycling explicitly.
                operation.SetOperationFlags(0x00080000 | 0x20000000 | 0x4000 | 0x0400 | 0x00100000 | 0x2000 | 0x0010 | 0x0004);
                operation.DeleteItem(item, 0);
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out var aborted);
                if (aborted) { throw new OperationCanceledException(UiText.Get("Opération Windows annulée.")); }
                if (!RecyclePaths.IsConfirmedAbsent(path)) { throw new IOException(UiText.Get("La Corbeille n'a pas accepté le fichier.")); }
                completion.SetResult();
            }
            catch (COMException exception) when (exception.HResult is unchecked((int)0x800704C7)
                or unchecked((int)0x80004004) or unchecked((int)0x80270000))
            {
                completion.SetException(new OperationCanceledException(UiText.Get("Opération Windows annulée."), exception));
            }
            catch (Exception exception) { completion.SetException(exception); }
            finally
            {
                if (item is not null) { Marshal.FinalReleaseComObject(item); }
                if (operation is not null) { Marshal.FinalReleaseComObject(operation); }
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    // Method order follows shobjidl_core.h. Unused slots remain declared to preserve COM ABI.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        void MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        void CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
        void DeleteItem(IShellItem item, nint sink);
        void DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, nint sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
