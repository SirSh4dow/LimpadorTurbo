using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LimpadorTurbo;

/// <summary>
/// Catálogo real da Lixeira do Windows: lista via Shell.Application
/// (namespace ssfBITBUCKET=10, System.Recycle.DeletedFrom/DateDeleted,
/// System.Size) e restaura via IFileOperation.MoveItem em thread STA,
/// confirmado por PostMoveItem. Sem verbo localizado, sem ler $Recycle.Bin.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRecycleCatalog : IRecycleBinCatalog
{
    private const int SsfBitBucket = 10;
    private const uint FofSilent = 0x0004;
    private const uint FofNoErrorUi = 0x0400;
    private const uint FofxEarlyFailure = 0x00100000;

    public IReadOnlyList<RecycleCatalogItem> ListItems()
    {
        EnsureWindows();
        return RunOnSta(ListItemsOnSta);
    }

    public bool TryMove(RecycleCatalogItem item, string destinationPath, out string? error)
    {
        ArgumentNullException.ThrowIfNull(item);
        error = null;
        if (string.IsNullOrWhiteSpace(destinationPath)) { error = "Destino inválido."; return false; }
        EnsureWindows();
        (bool success, string? moveError) = RunOnSta(() => TryMoveOnSta(item, destinationPath));
        error = moveError;
        return success;
    }

    private static IReadOnlyList<RecycleCatalogItem> ListItemsOnSta()
    {
        object? shellObject = null, folderObject = null, itemsObject = null;
        try
        {
            shellObject = CreateShellApplication();
            dynamic shell = shellObject;
            folderObject = shell.NameSpace(SsfBitBucket);
            if (folderObject is null) return Array.Empty<RecycleCatalogItem>();
            dynamic folder = folderObject;
            itemsObject = folder.Items();
            if (itemsObject is null) return Array.Empty<RecycleCatalogItem>();
            dynamic items = itemsObject;
            int count = Convert.ToInt32(items.Count, CultureInfo.InvariantCulture);
            var result = new List<RecycleCatalogItem>(count);
            for (int i = 0; i < count; i++)
            {
                object? itemObject = null;
                try
                {
                    itemObject = items.Item(i);
                    if (itemObject is not null && TryReadCatalogItem(itemObject, out RecycleCatalogItem? item))
                        result.Add(item!);
                }
                finally { ReleaseComObject(itemObject); }
            }
            return result.AsReadOnly();
        }
        finally
        {
            ReleaseComObject(itemsObject);
            ReleaseComObject(folderObject);
            ReleaseComObject(shellObject);
        }
    }

    private static (bool, string?) TryMoveOnSta(RecycleCatalogItem selectedItem, string destinationPath)
    {
        object? shellObject = null, folderObject = null, itemsObject = null, matchingObject = null;
        IShellItemNative? sourceItem = null, destinationFolder = null;
        IFileOperationNative? operation = null;
        try
        {
            if (PathExistsOrUnknown(destinationPath))
                return (false, "O destino já existe ou não foi possível determinar sua existência.");
            string? destinationDirectory = Path.GetDirectoryName(destinationPath);
            string? destinationName = Path.GetFileName(destinationPath);
            if (string.IsNullOrWhiteSpace(destinationDirectory) ||
                string.IsNullOrWhiteSpace(destinationName) ||
                !Directory.Exists(destinationDirectory))
                return (false, "O diretório de destino não existe.");

            shellObject = CreateShellApplication();
            dynamic shell = shellObject;
            folderObject = shell.NameSpace(SsfBitBucket);
            if (folderObject is null) return (false, "A Lixeira não está disponível.");
            dynamic folder = folderObject;
            itemsObject = folder.Items();
            if (itemsObject is null) return (false, "Não foi possível enumerar a Lixeira.");
            dynamic items = itemsObject;
            int count = Convert.ToInt32(items.Count, CultureInfo.InvariantCulture);

            // Reencontra o item: não confia numa referência que pode ter sumido.
            for (int i = 0; i < count; i++)
            {
                object? candidateObject = null;
                try
                {
                    candidateObject = items.Item(i);
                    if (candidateObject is null) continue;
                    if (!TryReadCatalogItem(candidateObject, out RecycleCatalogItem? candidate)) continue;
                    if (!string.Equals(candidate!.RecycleReference.Trim(),
                            selectedItem.RecycleReference.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!SameMetadata(candidate, selectedItem))
                        return (false, "O item da Lixeira mudou desde a última verificação.");
                    matchingObject = candidateObject;
                    candidateObject = null;
                    break;
                }
                finally { ReleaseComObject(candidateObject); }
            }
            if (matchingObject is null)
                return (false, "O item selecionado não está mais na Lixeira.");

            sourceItem = CreateShellItemFromShellObject(matchingObject);
            destinationFolder = CreateShellItemFromParsingName(destinationDirectory);

            var clsid = new Guid("3ad05575-8857-4850-9277-11b85bdb8e09");
            var iid = new Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8");
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out object operationObject);
            if (hr < 0) return (false, $"CoCreateInstance falhou (0x{hr:X8})");
            operation = (IFileOperationNative)operationObject;

            var sink = new MoveProgressSink();
            // Sem FOF_NOCONFIRMATION (aceitaria substituição) e sem
            // FOF_RENAMEONCOLLISION (restauraria com outro nome): colisão = falha.
            operation.SetOperationFlags(FofSilent | FofNoErrorUi | FofxEarlyFailure);
            operation.MoveItem(sourceItem, destinationFolder, destinationName, sink);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);

            bool confirmed = sink.MoveSucceeded && !aborted &&
                             (File.Exists(destinationPath) || Directory.Exists(destinationPath));
            return confirmed
                ? (true, null)
                : (false, sink.MoveResult == 0
                    ? "A operação foi cancelada ou não confirmou o destino."
                    : $"A movimentação falhou. HRESULT: 0x{sink.MoveResult:X8}");
        }
        catch (Exception ex)
        {
            return (false, $"Erro do Shell/IFileOperation: {ex.Message}");
        }
        finally
        {
            ReleaseComObject(operation);
            ReleaseComObject(destinationFolder);
            ReleaseComObject(sourceItem);
            ReleaseComObject(matchingObject);
            ReleaseComObject(itemsObject);
            ReleaseComObject(folderObject);
            ReleaseComObject(shellObject);
        }
    }

    private static bool TryReadCatalogItem(object shellItemObject, out RecycleCatalogItem? result)
    {
        result = null;
        try
        {
            dynamic shellItem = shellItemObject;
            string? reference = Convert.ToString(shellItem.Path, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(reference)) return false;

            string? deletedFrom = ReadExtendedString(shellItemObject, "System.Recycle.DeletedFrom");
            string? fileName = ReadExtendedString(shellItemObject, "System.FileName")
                               ?? ReadExtendedString(shellItemObject, "System.ItemName")
                               ?? Convert.ToString(shellItem.Name, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(deletedFrom) || string.IsNullOrWhiteSpace(fileName))
                return false;
            fileName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            string originalPath = Path.GetFullPath(Path.Combine(deletedFrom, fileName));
            object? rawSize = ReadExtendedProperty(shellItemObject, "System.Size") ?? shellItem.Size;
            long size = Convert.ToInt64(rawSize, CultureInfo.InvariantCulture);
            object? rawDate = ReadExtendedProperty(shellItemObject, "System.Recycle.DateDeleted");
            if (rawDate is null) return false;
            DateTime deletedAt = rawDate is DateTime date
                ? ToUtc(date)
                : ToUtc(Convert.ToDateTime(rawDate, CultureInfo.InvariantCulture));

            result = new RecycleCatalogItem(reference, originalPath, size, deletedAt);
            return true;
        }
        catch { return false; } // sem metadados suficientes = não associável com segurança
    }

    private static string? ReadExtendedString(object shellItem, string propertyName)
    {
        object? value = ReadExtendedProperty(shellItem, propertyName);
        string? text = value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static object? ReadExtendedProperty(object shellItem, string propertyName)
    {
        try { dynamic item = shellItem; return item.ExtendedProperty(propertyName); }
        catch { return null; }
    }

    private static IShellItemNative CreateShellItemFromShellObject(object shellObject)
    {
        IntPtr pidl = IntPtr.Zero;
        try
        {
            int hr = SHGetIDListFromObject(shellObject, out pidl);
            Marshal.ThrowExceptionForHR(hr);
            if (pidl == IntPtr.Zero) throw new COMException("O Shell não forneceu um PIDL válido.");
            var iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            hr = SHCreateItemFromIDList(pidl, ref iid, out IShellItemNative shellItem);
            Marshal.ThrowExceptionForHR(hr);
            return shellItem;
        }
        finally { if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl); }
    }

    private static IShellItemNative CreateShellItemFromParsingName(string path)
    {
        var iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IShellItemNative shellItem);
        Marshal.ThrowExceptionForHR(hr);
        return shellItem;
    }

    private static object CreateShellApplication()
    {
        Type type = Type.GetTypeFromProgID("Shell.Application")
                    ?? throw new COMException("Shell.Application não está registrado.");
        return Activator.CreateInstance(type)
               ?? throw new COMException("Não foi possível instanciar Shell.Application.");
    }

    private static bool SameMetadata(RecycleCatalogItem left, RecycleCatalogItem right) =>
        left.SizeBytes == right.SizeBytes &&
        string.Equals(Path.GetFullPath(left.OriginalPath), Path.GetFullPath(right.OriginalPath),
            StringComparison.OrdinalIgnoreCase) &&
        (left.DeletedAtUtc - right.DeletedAtUtc).Duration() <= TimeSpan.FromMinutes(2);

    private static DateTime ToUtc(DateTime date) => date.Kind switch
    {
        DateTimeKind.Utc => date,
        DateTimeKind.Local => date.ToUniversalTime(),
        _ => DateTime.SpecifyKind(date, DateTimeKind.Utc), // property system devolve FILETIME (UTC) sem Kind
    };

    private static bool PathExistsOrUnknown(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("WindowsRecycleCatalog só funciona no Windows.");
    }

    private static T RunOnSta<T>(Func<T> action)
    {
        T? result = default;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true, Name = "LimpadorTurbo-RecycleCatalog-STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return result!;
    }

    private static void ReleaseComObject(object? value)
    {
        try { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
        catch { /* liberação defensiva */ }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint clsContext,
        ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHGetIDListFromObject(
        [MarshalAs(UnmanagedType.IUnknown)] object punk, out IntPtr ppidl);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemNative ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr bindContext, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemNative ppv);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemNative
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid iid, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItemNative parent);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItemNative other, uint hint, out int order);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationNative
    {
        void Advise(IFileOperationProgressSinkNative sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IShellItemNative item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItemNative item, [MarshalAs(UnmanagedType.LPWStr)] string newName,
            IFileOperationProgressSinkNative? sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IShellItemNative item, IShellItemNative destinationFolder,
            [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSinkNative? sink);
        void MoveItems(IntPtr items, IShellItemNative destinationFolder);
        void CopyItem(IShellItemNative item, IShellItemNative destinationFolder,
            [MarshalAs(UnmanagedType.LPWStr)] string? copyName, IFileOperationProgressSinkNative? sink);
        void CopyItems(IntPtr items, IShellItemNative destinationFolder);
        void DeleteItem(IShellItemNative item, IFileOperationProgressSinkNative? sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItemNative destinationFolder, uint attributes,
            [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? templateName, IFileOperationProgressSinkNative? sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("04b0f1a7-9490-44bc-96e1-4296183e0bb8")]
    private interface IFileOperationProgressSinkNative
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint flags, IShellItemNative item,
            [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostRenameItem(uint flags, IShellItemNative item,
            [MarshalAs(UnmanagedType.LPWStr)] string newName, int hrRename, IShellItemNative? newlyCreated);
        [PreserveSig] int PreMoveItem(uint flags, IShellItemNative item, IShellItemNative destination,
            [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostMoveItem(uint flags, IShellItemNative item, IShellItemNative destination,
            [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hrMove, IShellItemNative? newlyCreated);
        [PreserveSig] int PreCopyItem(uint flags, IShellItemNative item, IShellItemNative destination,
            [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostCopyItem(uint flags, IShellItemNative item, IShellItemNative destination,
            [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hrCopy, IShellItemNative? newlyCreated);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItemNative item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItemNative item, int hrDelete,
            IShellItemNative? newlyCreated);
        [PreserveSig] int PreNewItem(uint flags, IShellItemNative destination,
            [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? templateName);
        [PreserveSig] int PostNewItem(uint flags, IShellItemNative destination,
            [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? templateName, uint attributes, int hrNew,
            IShellItemNative? newItem);
        [PreserveSig] int UpdateProgress(uint workTotal, uint workSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class MoveProgressSink : IFileOperationProgressSinkNative
    {
        public int MoveResult { get; private set; } = unchecked((int)0x80004005);
        public bool MoveSucceeded { get; private set; }

        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint flags, IShellItemNative item, string newName) => 0;
        public int PostRenameItem(uint flags, IShellItemNative item, string newName, int hrRename,
            IShellItemNative? newlyCreated) => 0;
        public int PreMoveItem(uint flags, IShellItemNative item, IShellItemNative destination,
            string? newName) => 0;

        public int PostMoveItem(uint flags, IShellItemNative item, IShellItemNative destination,
            string? newName, int hrMove, IShellItemNative? newlyCreated)
        {
            MoveResult = hrMove;
            MoveSucceeded = hrMove >= 0 && newlyCreated is not null;
            return 0;
        }

        public int PreCopyItem(uint flags, IShellItemNative item, IShellItemNative destination,
            string? newName) => 0;
        public int PostCopyItem(uint flags, IShellItemNative item, IShellItemNative destination,
            string? newName, int hrCopy, IShellItemNative? newlyCreated) => 0;
        public int PreDeleteItem(uint flags, IShellItemNative item) => 0;
        public int PostDeleteItem(uint flags, IShellItemNative item, int hrDelete,
            IShellItemNative? newlyCreated) => 0;
        public int PreNewItem(uint flags, IShellItemNative destination, string name, string? templateName) => 0;
        public int PostNewItem(uint flags, IShellItemNative destination, string name, string? templateName,
            uint attributes, int hrNew, IShellItemNative? newItem) => 0;
        public int UpdateProgress(uint workTotal, uint workSoFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
