using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LimpadorTurbo;

/// <summary>
/// Lixeira do Windows via IFileOperation (COM, thread STA) com
/// FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOF_NO_UI. Sucesso só com S_OK
/// no PostDeleteItem E item criado na Lixeira (psiNewlyCreated != null);
/// qualquer outra coisa é SKIP, nunca exclusão permanente silenciosa.
/// </summary>
public sealed class WindowsRecycleBin : IRecycleBinWithReference
{
    private const uint FofAllowUndo = 0x0040;
    private const uint FofNoUi = 0x0004 | 0x0010 | 0x0400 | 0x0800; // SILENT|NOCONFIRMATION|NOERRORUI|NOCOPYSECURITYATTRIBS
    private const uint FofxRecycleOnDelete = 0x00080000;

    public bool TryRecycle(string fullPath, out string error) =>
        TryRecycle(fullPath, out _, out error);

    public bool TryRecycle(string fullPath, out string? recycleReference, out string error)
    {
        recycleReference = null;
        error = "";
        if (!OperatingSystem.IsWindows())
        {
            error = "Lixeira via IFileOperation só existe no Windows";
            return false;
        }

        bool ok = false;
        string capturedError = "";
        string? capturedReference = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    ok = RecycleOnStaThread(fullPath, out capturedReference, out capturedError);
            }
            catch (Exception ex) { capturedError = ex.Message; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error = capturedError;
        recycleReference = capturedReference;
        return ok;
    }

    [SupportedOSPlatform("windows")]
    private static bool RecycleOnStaThread(string fullPath, out string? recycleReference, out string error)
    {
        recycleReference = null;
        error = "";
        var sink = new ProgressSink();
        IFileOperation? operation = null;
        IShellItem? item = null;
        uint cookie = 0;
        try
        {
            var clsid = new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"); // FileOperation coclass
            var iid = new Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8");   // IFileOperation
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1 /*CLSCTX_INPROC_SERVER*/, ref iid, out object obj);
            if (hr < 0) { error = $"CoCreateInstance falhou (0x{hr:X8})"; return false; }
            operation = (IFileOperation)obj;

            hr = operation.SetOperationFlags(FofAllowUndo | FofxRecycleOnDelete | FofNoUi);
            if (hr < 0) { error = $"SetOperationFlags falhou (0x{hr:X8})"; return false; }

            hr = operation.Advise(sink, out cookie);
            if (hr < 0) { error = $"Advise falhou (0x{hr:X8})"; return false; }

            var shellItemIid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"); // IShellItem
            hr = SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ref shellItemIid, out item);
            if (hr < 0 || item is null) { error = $"SHCreateItemFromParsingName falhou (0x{hr:X8})"; return false; }

            hr = operation.DeleteItem(item, IntPtr.Zero);
            if (hr < 0) { error = $"DeleteItem falhou (0x{hr:X8})"; return false; }

            hr = operation.PerformOperations();
            if (hr < 0) { error = $"PerformOperations falhou (0x{hr:X8})"; return false; }

            if (operation.GetAnyOperationsAborted(out bool aborted) == 0 && aborted)
            { error = "operação abortada"; return false; }

            if (!sink.PostDeleteCalled) { error = "callback PostDeleteItem não foi chamado"; return false; }
            if (sink.DeleteHResult < 0) { error = $"exclusão falhou (0x{sink.DeleteHResult:X8})"; return false; }
            if (!sink.CreatedInRecycleBin)
            { error = "item não foi criado na Lixeira (exclusão permanente recusada)"; return false; }

            recycleReference = sink.NewlyCreatedPath;
            return true;
        }
        finally
        {
            if (operation is not null && cookie != 0) operation.Unadvise(cookie);
            if (item is not null) Marshal.ReleaseComObject(item);
            if (operation is not null) Marshal.ReleaseComObject(operation);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint clsContext,
        ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext,
        ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid iid, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink progressSink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr dialog);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int SetOwnerWindow(IntPtr hwnd);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
        [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        [PreserveSig] int MoveItems(IntPtr items, IShellItem destination);
        [PreserveSig] int CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        [PreserveSig] int CopyItems(IntPtr items, IShellItem destination);
        [PreserveSig] int DeleteItem(IShellItem item, IntPtr sink);
        [PreserveSig] int DeleteItems(IntPtr items);
        [PreserveSig] int NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? templateName, IntPtr sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296183e0bb8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, int hrRename, IShellItem? newlyCreated);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hrMove, IShellItem? newlyCreated);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hrCopy, IShellItem? newlyCreated);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int hrDelete, IShellItem? newlyCreated);
        [PreserveSig] int PreNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? templateName);
        [PreserveSig] int PostNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? templateName, uint attributes, int hrNew, IShellItem? newlyCreated);
        [PreserveSig] int UpdateProgress(uint workTotal, uint workSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class ProgressSink : IFileOperationProgressSink
    {
        public bool PostDeleteCalled { get; private set; }
        public int DeleteHResult { get; private set; } = -1;
        public bool CreatedInRecycleBin { get; private set; }
        public string? NewlyCreatedPath { get; private set; }

        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint flags, IShellItem item, string newName) => 0;
        public int PostRenameItem(uint flags, IShellItem item, string newName, int hrRename, IShellItem? newlyCreated) => 0;
        public int PreMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName) => 0;
        public int PostMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName, int hrMove, IShellItem? newlyCreated) => 0;
        public int PreCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName) => 0;
        public int PostCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName, int hrCopy, IShellItem? newlyCreated) => 0;
        public int PreDeleteItem(uint flags, IShellItem item) =>
            // Sem TSF_DELETE_RECYCLE_IF_POSSIBLE (0x80) seria exclusão permanente: aborta ANTES.
            (flags & 0x80) != 0 ? 0 : unchecked((int)0x80004004); // E_ABORT

        public int PostDeleteItem(uint flags, IShellItem item, int hrDelete, IShellItem? newlyCreated)
        {
            PostDeleteCalled = true;
            DeleteHResult = hrDelete;
            CreatedInRecycleBin = newlyCreated is not null;
            if (newlyCreated is not null)
            {
                // Referência pro manifesto/restauração: caminho do item dentro da Lixeira.
                // Falhar aqui não invalida a reciclagem, só deixa a referência nula.
                try
                {
                    const uint sigdnFileSysPath = 0x80058000;
                    if (newlyCreated.GetDisplayName(sigdnFileSysPath, out IntPtr namePtr) == 0 &&
                        namePtr != IntPtr.Zero)
                    {
                        NewlyCreatedPath = Marshal.PtrToStringUni(namePtr);
                        Marshal.FreeCoTaskMem(namePtr);
                    }
                }
                catch { NewlyCreatedPath = null; }
            }
            return 0;
        }

        public int PreNewItem(uint flags, IShellItem destination, string name, string? templateName) => 0;
        public int PostNewItem(uint flags, IShellItem destination, string name, string? templateName, uint attributes, int hrNew, IShellItem? newlyCreated) => 0;
        public int UpdateProgress(uint workTotal, uint workSoFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}

/// <summary>
/// Anti-exclusão-permanente: só unidade fixa local; pula se a Lixeira do volume
/// estiver desativada (NukeOnDelete) ou o arquivo for maior/igual à cota (MaxCapacity MB),
/// lidos de HKCU\...\Explorer\BitBucket\Volume\{GUID}. Chave ausente = padrão do Windows
/// (Lixeira ativa); a rede de segurança final é o psiNewlyCreated do IFileOperation.
/// </summary>
public sealed class WindowsRecyclePolicy : IRecyclePolicy
{
    public bool CanRecycle(string fullPath, long sizeBytes, out string reason)
    {
        reason = "";
        if (!OperatingSystem.IsWindows())
        {
            reason = "política de Lixeira só existe no Windows";
            return false;
        }

        string? root = Path.GetPathRoot(Path.GetFullPath(fullPath));
        if (string.IsNullOrEmpty(root)) { reason = "sem unidade"; return false; }

        try
        {
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed)
            { reason = $"unidade não fixa local ({drive.DriveType})"; return false; }
        }
        catch (Exception ex) { reason = $"unidade ilegível: {ex.Message}"; return false; }

        string? volumeGuid = GetVolumeGuid(root);
        if (volumeGuid is null) { reason = "não foi possível identificar o volume"; return false; }

        string subKey = $@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volumeGuid}";
        uint? nuke = ReadRegistryDword(subKey, "NukeOnDelete");
        if (nuke == 1) { reason = "Lixeira desativada neste volume (NukeOnDelete)"; return false; }

        uint? maxCapacityMb = ReadRegistryDword(subKey, "MaxCapacity");
        if (maxCapacityMb is > 0 && sizeBytes >= (long)maxCapacityMb.Value * 1024 * 1024)
        { reason = $"arquivo maior/igual à cota da Lixeira ({maxCapacityMb} MB)"; return false; }

        return true;
    }

    public bool CanRecycleBatch(string anyFullPath, long totalBytes, out string reason)
    {
        reason = "";
        if (!OperatingSystem.IsWindows()) { reason = "política de Lixeira só existe no Windows"; return false; }
        string? root = Path.GetPathRoot(Path.GetFullPath(anyFullPath));
        if (string.IsNullOrEmpty(root)) { reason = "sem unidade"; return false; }
        string? volumeGuid = GetVolumeGuid(root);
        uint? maxCapacityMb = volumeGuid is null ? null : ReadRegistryDword(
            $@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volumeGuid}",
            "MaxCapacity");
        if (maxCapacityMb is null or 0)
        {
            // Cota desconhecida (padrão do Windows): lote limitado pra não expulsar itens antigos.
            const long unknownQuotaBatchLimit = 1024L * 1024 * 1024;
            if (totalBytes > unknownQuotaBatchLimit)
            {
                reason = $"lote de {totalBytes / (1024 * 1024)} MB acima do limite seguro de 1024 MB " +
                         "com cota da Lixeira desconhecida; limpe em partes";
                return false;
            }
            return true;
        }
        long quotaBytes = (long)maxCapacityMb.Value * 1024 * 1024;
        long currentUsage = RecycleBinUsageBytes(root);
        if (currentUsage >= 0 && currentUsage + totalBytes > quotaBytes)
        {
            reason = $"lote estouraria a cota da Lixeira ({maxCapacityMb} MB) e apagaria itens antigos de vez; " +
                     "esvazie a Lixeira ou limpe em partes";
            return false;
        }
        if (currentUsage < 0 && totalBytes > quotaBytes)
        {
            reason = $"lote maior que a cota da Lixeira ({maxCapacityMb} MB); limpe em partes";
            return false;
        }
        return true;
    }

    private static long RecycleBinUsageBytes(string root)
    {
        try
        {
            string bin = Path.Combine(root, "$Recycle.Bin");
            if (!Directory.Exists(bin)) return 0;
            long total = 0;
            foreach (string file in Directory.EnumerateFiles(bin, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { return -1; }
            }
            return total;
        }
        catch { return -1; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string volumeMountPoint, char[] volumeName, uint bufferLength);

    private static string? GetVolumeGuid(string root)
    {
        var buffer = new char[64];
        if (!GetVolumeNameForVolumeMountPointW(root, buffer, (uint)buffer.Length)) return null;
        string volumeName = new string(buffer).TrimEnd('\0'); // \\?\Volume{guid}\
        int open = volumeName.IndexOf('{');
        int close = volumeName.IndexOf('}');
        return open >= 0 && close > open ? volumeName[open..(close + 1)] : null;
    }

    private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));
    private const uint KeyRead = 0x20019;
    private const uint RegDword = 4;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(IntPtr key, string subKey, uint options, uint desiredAccess, out IntPtr result);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr key, string valueName, IntPtr reserved,
        out uint type, out uint data, ref uint dataLength);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr key);

    private static uint? ReadRegistryDword(string subKey, string valueName)
    {
        if (RegOpenKeyExW(HkeyCurrentUser, subKey, 0, KeyRead, out IntPtr key) != 0) return null;
        try
        {
            uint length = 4;
            return RegQueryValueExW(key, valueName, IntPtr.Zero, out uint type, out uint data, ref length) == 0
                   && type == RegDword
                ? data
                : null;
        }
        finally { RegCloseKey(key); }
    }
}
