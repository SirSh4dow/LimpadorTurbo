using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LimpadorTurbo;

/// <summary>
/// Único juiz do que pode ser apagado. Fail-closed: qualquer ambiguidade, erro ou
/// verificação impossível resulta em recusa. Usado na enumeração e revalidado
/// imediatamente antes de cada exclusão (anti-TOCTOU), com a mesma normalização.
/// </summary>
public sealed class PathGuard
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Nome curto 8.3 não resolvido, ex.: PROGRA~1, ARQUIV~2.TXT
    private static readonly Regex ShortNamePattern = new(@"~[0-9]+(\.|$)", RegexOptions.Compiled);

    private readonly IReadOnlyList<TargetRoot> _roots;

    public PathGuard(IReadOnlyList<TargetRoot> roots)
    {
        // Normaliza as raízes uma vez; raiz inválida é descartada (recusa tudo que dependeria dela).
        _roots = roots
            .Where(r => !string.IsNullOrWhiteSpace(r.FullPath) && Path.IsPathFullyQualified(r.FullPath))
            .Select(r => new TargetRoot(r.Name, TrimTrailingSeparators(Path.GetFullPath(r.FullPath))))
            .ToList();
    }

    public IReadOnlyList<TargetRoot> Roots => _roots;

    /// <summary>Retorna o alvo ao qual o caminho pertence, ou null se recusado (motivo em <paramref name="reason"/>).</summary>
    public TargetRoot? Validate(string? candidate, out string reason)
    {
        reason = "";
        if (_roots.Count == 0) { reason = "nenhuma raiz válida"; return null; }
        if (string.IsNullOrWhiteSpace(candidate)) { reason = "caminho vazio"; return null; }

        // Ambiguidade no caminho bruto: UNC, prefixo \\?\, ADS, traversal, ponto/espaço final, 8.3.
        if (candidate.StartsWith(@"\\", StringComparison.Ordinal)) { reason = "caminho UNC/prefixo não resolvido"; return null; }
        if (!Path.IsPathFullyQualified(candidate)) { reason = "caminho não absoluto"; return null; }

        string[] segments = candidate.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        foreach (string segment in segments)
        {
            if (segment is "." or "..") { reason = "segmento de traversal"; return null; }
            if (segment.EndsWith('.') || segment.EndsWith(' ')) { reason = "ponto/espaço no fim do nome"; return null; }
            if (ShortNamePattern.IsMatch(segment)) { reason = "nome 8.3 não resolvido"; return null; }
            // ADS: ':' só é legítimo no designador de unidade (ex.: C:), nunca num segmento de nome.
            int colon = segment.IndexOf(':');
            if (colon >= 0 && !(segment.Length == 2 && colon == 1 && char.IsLetter(segment[0])))
            { reason = "alternate data stream (ADS)"; return null; }
        }

        string fullPath;
        try { fullPath = TrimTrailingSeparators(Path.GetFullPath(candidate)); }
        catch (Exception ex) { reason = $"caminho inválido: {ex.Message}"; return null; }

        TargetRoot? owner = _roots.FirstOrDefault(r => IsStrictlyUnder(fullPath, r.FullPath));
        if (owner is null) { reason = "fora das raízes permitidas"; return null; }

        // Nunca o próprio executável/DLLs do app, mesmo via caminho dentro da raiz.
        string? processPath = Environment.ProcessPath;
        if (processPath is not null && string.Equals(fullPath, Path.GetFullPath(processPath), PathComparison))
        { reason = "é o próprio executável"; return null; }

        // Reparse point (junction/symlink/mount point) em qualquer nível, da raiz do volume ao arquivo.
        string? reparse = FindReparsePoint(fullPath);
        if (reparse is not null) { reason = $"reparse point em '{reparse}'"; return null; }

        var info = new FileInfo(fullPath);
        if (!info.Exists) { reason = "arquivo não existe (ou é pasta)"; return null; }
        if ((info.Attributes & FileAttributes.Directory) != 0) { reason = "é uma pasta"; return null; }
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { reason = "arquivo é reparse point"; return null; }

        // Hardlink com mais de um link é suspeito: pula e reporta.
        uint? links = GetHardLinkCount(fullPath);
        if (links is null) { reason = "não foi possível verificar hardlinks"; return null; }
        if (links.Value > 1) { reason = $"hardlink com {links.Value} links"; return null; }

        // Windows: o caminho final resolvido pelo SO tem de ser exatamente o candidato dentro da raiz.
        if (OperatingSystem.IsWindows())
        {
            string? finalPath = GetFinalPath(fullPath);
            if (finalPath is null) { reason = "não foi possível resolver o caminho final"; return null; }
            if (!string.Equals(finalPath, fullPath, PathComparison) || !IsStrictlyUnder(finalPath, owner.FullPath))
            { reason = "caminho final diverge do candidato"; return null; }
        }

        return owner;
    }

    /// <summary>
    /// Valida destino de restauração: caminho dentro de uma raiz permitida
    /// (ou a própria raiz), com a folha podendo ainda não existir. Mesmas
    /// recusas lexicais do Validate; todo componente existente da raiz até
    /// o destino precisa ser diretório sem reparse point. Fail-closed.
    /// </summary>
    public TargetRoot? ValidateRestoreDestination(string? candidate, out string reason)
    {
        reason = "";
        if (_roots.Count == 0) { reason = "nenhuma raiz válida"; return null; }
        if (string.IsNullOrWhiteSpace(candidate)) { reason = "caminho vazio"; return null; }
        if (candidate.StartsWith(@"\\", StringComparison.Ordinal)) { reason = "caminho UNC/prefixo não resolvido"; return null; }
        if (!Path.IsPathFullyQualified(candidate)) { reason = "caminho não absoluto"; return null; }

        string[] segments = candidate.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            if (segment is "." or "..") { reason = "segmento de traversal"; return null; }
            if (segment.EndsWith('.') || segment.EndsWith(' ')) { reason = "ponto/espaço no fim do nome"; return null; }
            if (ShortNamePattern.IsMatch(segment)) { reason = "nome 8.3 não resolvido"; return null; }
            int colon = segment.IndexOf(':');
            if (colon >= 0 && !(segment.Length == 2 && colon == 1 && char.IsLetter(segment[0])))
            { reason = "alternate data stream (ADS)"; return null; }
        }

        string fullPath;
        try { fullPath = TrimTrailingSeparators(Path.GetFullPath(candidate)); }
        catch (Exception ex) { reason = $"caminho inválido: {ex.Message}"; return null; }

        TargetRoot? owner = _roots.FirstOrDefault(r =>
            string.Equals(fullPath, r.FullPath, PathComparison) || IsStrictlyUnder(fullPath, r.FullPath));
        if (owner is null) { reason = "fora das raízes permitidas"; return null; }

        // Componentes existentes entre a raiz e o destino: diretório sem reparse.
        // A folha pode não existir (é o arquivo/pasta a restaurar ou recriar).
        string current = owner.FullPath;
        string relative = Path.GetRelativePath(owner.FullPath, fullPath);
        var components = relative == "."
            ? Array.Empty<string>()
            : relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
        for (int i = -1; i < components.Length; i++)
        {
            if (i >= 0) current = Path.Combine(current, components[i]);
            bool isLeaf = i == components.Length - 1;
            FileAttributes attrs;
            try { attrs = File.GetAttributes(current); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (i < 0) { reason = "raiz não existe"; return null; }
                break; // daqui pra baixo ainda não existe: folha/pastas a recriar
            }
            catch (Exception ex) { reason = $"componente ilegível '{current}': {ex.Message}"; return null; }
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            { reason = $"reparse point em '{current}'"; return null; }
            if (!isLeaf && (attrs & FileAttributes.Directory) == 0)
            { reason = $"arquivo ocupando caminho de pasta '{current}'"; return null; }
        }
        return owner;
    }

    /// <summary>Validação completa: PathGuard + idade mínima (&gt; 7 dias pela data mais recente).</summary>
    public TargetRoot? ValidateEligible(string? candidate, DateTime nowUtc, out string reason)
    {
        TargetRoot? owner = Validate(candidate, out reason);
        if (owner is null) return null;

        var info = new FileInfo(TrimTrailingSeparators(Path.GetFullPath(candidate!)));
        if (!Targets.IsOldEnough(info.CreationTimeUtc, info.LastWriteTimeUtc, nowUtc))
        { reason = "arquivo com 7 dias ou menos"; return null; }

        return owner;
    }

    internal static bool IsStrictlyUnder(string path, string root)
    {
        if (string.Equals(path, root, PathComparison)) return false;
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, PathComparison);
    }

    private static string TrimTrailingSeparators(string path)
    {
        string root = Path.GetPathRoot(path) ?? "";
        return path.Length > root.Length
            ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : path;
    }

    private static string? FindReparsePoint(string fullPath)
    {
        // Sobe do arquivo até a raiz do volume, checando cada nível existente.
        string? current = fullPath;
        while (current is not null)
        {
            try
            {
                FileAttributes attrs = File.GetAttributes(current);
                if ((attrs & FileAttributes.ReparsePoint) != 0) return current;
            }
            catch
            {
                return current; // fail-closed: nível ilegível = recusa
            }
            current = Path.GetDirectoryName(current);
        }
        return null;
    }

    // ---------- Hardlink count ----------

    private static uint? GetHardLinkCount(string path)
    {
        try
        {
            return OperatingSystem.IsWindows() ? GetHardLinkCountWindows(path) : GetHardLinkCountUnix(path);
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(IntPtr file, out ByHandleFileInformation info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr file, char[] buffer, uint bufferLength, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private static readonly IntPtr InvalidHandle = new(-1);

    private static IntPtr OpenForMetadata(string path) =>
        CreateFileW(path, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting,
            FileFlagOpenReparsePoint | FileFlagBackupSemantics, IntPtr.Zero);

    private static uint? GetHardLinkCountWindows(string path)
    {
        IntPtr handle = OpenForMetadata(path);
        if (handle == InvalidHandle) return null;
        try
        {
            return GetFileInformationByHandle(handle, out ByHandleFileInformation info)
                ? info.NumberOfLinks
                : null;
        }
        finally { CloseHandle(handle); }
    }

    private static string? GetFinalPath(string path)
    {
        IntPtr handle = OpenForMetadata(path);
        if (handle == InvalidHandle) return null;
        try
        {
            var buffer = new char[1024];
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length) return null;
            string result = new(buffer, 0, (int)length);
            if (result.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
            if (result.StartsWith(@"\\?\", StringComparison.Ordinal)) result = result[4..];
            return TrimTrailingSeparators(Path.GetFullPath(result));
        }
        finally { CloseHandle(handle); }
    }

    // Linux x86_64/aarch64: struct stat começa com st_dev (8), st_ino (8), st_nlink (8).
    // Usado só para verificação fora do Windows (harness/testes); no Windows vale a API acima.
    [DllImport("libc", EntryPoint = "stat", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int StatUnix(string path, byte[] buffer);

    private static uint? GetHardLinkCountUnix(string path)
    {
        var buffer = new byte[144];
        if (StatUnix(path, buffer) != 0) return null;
        ulong nlink = BitConverter.ToUInt64(buffer, 16);
        return nlink > uint.MaxValue ? uint.MaxValue : (uint)nlink;
    }
}
