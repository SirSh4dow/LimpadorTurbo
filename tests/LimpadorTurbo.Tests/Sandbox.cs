using System.Runtime.InteropServices;

namespace LimpadorTurbo.Tests;

/// <summary>Sandbox descartável: Temp/CrashDumps falsos + pasta "fora" que nunca pode ser tocada.</summary>
public sealed class Sandbox : IDisposable
{
    public string BaseDir { get; }
    public string TempDir { get; }
    public string CrashDir { get; }
    public string OutsideDir { get; }
    public PathGuard Guard { get; }

    public Sandbox()
    {
        BaseDir = Path.Combine(Path.GetTempPath(), "LimpadorTurboTests", Guid.NewGuid().ToString("N"));
        TempDir = Path.Combine(BaseDir, "Temp");
        CrashDir = Path.Combine(BaseDir, "CrashDumps");
        OutsideDir = Path.Combine(BaseDir, "Fora");
        Directory.CreateDirectory(TempDir);
        Directory.CreateDirectory(CrashDir);
        Directory.CreateDirectory(OutsideDir);
        Guard = new PathGuard(new[]
        {
            new TargetRoot("Temp", TempDir),
            new TargetRoot("CrashDumps", CrashDir),
        });
    }

    /// <summary>Cria arquivo com criação/modificação deslocadas de <paramref name="ageDays"/> dias atrás.</summary>
    public string CreateFile(string directory, string name, double ageDays, string content = "x")
    {
        string path = Path.Combine(directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        DateTime when = DateTime.UtcNow.AddDays(-ageDays);
        File.SetCreationTimeUtc(path, when);
        File.SetLastWriteTimeUtc(path, when);
        return path;
    }

    public static bool TryCreateSymlink(string linkPath, string target, bool isDirectory)
    {
        try
        {
            if (isDirectory) Directory.CreateSymbolicLink(linkPath, target);
            else File.CreateSymbolicLink(linkPath, target);
            return true;
        }
        catch { return false; } // sem privilégio (Windows sem Developer Mode): teste se abstém
    }

    public static bool TryCreateHardLink(string linkPath, string existingPath)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? CreateHardLinkW(linkPath, existingPath, IntPtr.Zero)
                : LinkUnix(existingPath, linkPath) == 0;
        }
        catch { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

    [DllImport("libc", EntryPoint = "link", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int LinkUnix(string oldPath, string newPath);

    public void Dispose()
    {
        try { Directory.Delete(BaseDir, recursive: true); } catch { /* sandbox */ }
    }
}

/// <summary>Lixeira falsa: move pra uma pasta, registrando o que recebeu. Nunca apaga de verdade.</summary>
public sealed class FakeRecycleBin : IRecycleBin
{
    public List<string> Recycled { get; } = new();
    public HashSet<string> FailFor { get; } = new();

    public bool TryRecycle(string fullPath, out string error)
    {
        if (FailFor.Contains(Path.GetFileName(fullPath)))
        {
            error = "falha simulada";
            return false;
        }
        Recycled.Add(fullPath);
        File.Delete(fullPath); // sandbox: simula sair do lugar pra Lixeira
        error = "";
        return true;
    }
}

public sealed class AllowAllPolicy : IRecyclePolicy
{
    public bool CanRecycle(string fullPath, long sizeBytes, out string reason)
    {
        reason = "";
        return true;
    }
}

public sealed class DenyPolicy : IRecyclePolicy
{
    private readonly string _reason;
    public DenyPolicy(string reason) => _reason = reason;
    public bool CanRecycle(string fullPath, long sizeBytes, out string reason)
    {
        reason = _reason;
        return false;
    }
}
