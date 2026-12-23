using Xunit;

namespace LimpadorTurbo.Tests;

public sealed class ScannerAndDeleterTests
{
    [Fact]
    public void Scan_ListsOnlyOldFiles_AndChangesNothing()
    {
        using var sandbox = new Sandbox();
        string oldTemp = sandbox.CreateFile(sandbox.TempDir, "velho.tmp", 10, "12345");
        string oldCrash = sandbox.CreateFile(sandbox.CrashDir, "crash.dmp", 20, "1234567890");
        string recent = sandbox.CreateFile(sandbox.TempDir, "novo.tmp", 1);
        string outside = sandbox.CreateFile(sandbox.OutsideDir, "importante.txt", 30);
        string nested = sandbox.CreateFile(Path.Combine(sandbox.TempDir, "sub"), "aninhado.tmp", 9, "12");

        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);

        Assert.Equal(3, scan.Candidates.Count);
        Assert.Equal(5 + 10 + 2, scan.TotalBytes);
        Assert.Contains(scan.Candidates, c => c.FullPath == oldTemp);
        Assert.Contains(scan.Candidates, c => c.FullPath == oldCrash);
        Assert.Contains(scan.Candidates, c => c.FullPath == nested);
        Assert.DoesNotContain(scan.Candidates, c => c.FullPath == recent);
        Assert.DoesNotContain(scan.Candidates, c => c.FullPath == outside);
        // Dry-run não muda nada no disco.
        Assert.True(File.Exists(oldTemp) && File.Exists(recent) && File.Exists(outside));
    }

    [Fact]
    public void Scan_DoesNotFollowSymlinkedDirectory()
    {
        using var sandbox = new Sandbox();
        string outside = sandbox.CreateFile(sandbox.OutsideDir, "segredo.txt", 30);
        string linkDir = Path.Combine(sandbox.TempDir, "link");
        if (!Sandbox.TryCreateSymlink(linkDir, sandbox.OutsideDir, isDirectory: true)) return;

        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);
        Assert.Empty(scan.Candidates);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Apply_RecyclesOnlyListedFiles_AndLogs()
    {
        using var sandbox = new Sandbox();
        string old1 = sandbox.CreateFile(sandbox.TempDir, "a.tmp", 10);
        string old2 = sandbox.CreateFile(sandbox.CrashDir, "b.dmp", 10);
        string recent = sandbox.CreateFile(sandbox.TempDir, "novo.tmp", 1);
        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);

        var recycle = new FakeRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(), isAdmin: () => false);
        string logPath = Path.Combine(sandbox.BaseDir, "logs", "apply.log");
        ApplyResult result = deleter.Apply(scan.Candidates, logPath, DateTime.UtcNow);

        Assert.False(result.Refused);
        Assert.Equal(2, result.RecycledCount);
        Assert.False(File.Exists(old1));
        Assert.False(File.Exists(old2));
        Assert.True(File.Exists(recent));
        string log = File.ReadAllText(logPath);
        Assert.Contains("LIXEIRA", log);
        Assert.Contains(old1, log);
    }

    // Grok #2: TOCTOU — arquivo listado trocado por symlink/hardlink antes do apply.
    [Fact]
    public void Apply_RejectsFileSwappedForSymlinkAfterScan()
    {
        using var sandbox = new Sandbox();
        string listed = sandbox.CreateFile(sandbox.TempDir, "alvo.tmp", 10);
        string outside = sandbox.CreateFile(sandbox.OutsideDir, "importante.txt", 30);
        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);
        Assert.Single(scan.Candidates);

        File.Delete(listed);
        if (!Sandbox.TryCreateSymlink(listed, outside, isDirectory: false)) return;

        var recycle = new FakeRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(), isAdmin: () => false);
        ApplyResult result = deleter.Apply(scan.Candidates,
            Path.Combine(sandbox.BaseDir, "apply.log"), DateTime.UtcNow);

        Assert.Equal(0, result.RecycledCount);
        Assert.Empty(recycle.Recycled);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Apply_RejectsFileSwappedForHardLinkAfterScan()
    {
        using var sandbox = new Sandbox();
        string listed = sandbox.CreateFile(sandbox.TempDir, "alvo.tmp", 10);
        string outside = sandbox.CreateFile(sandbox.OutsideDir, "importante.txt", 30);
        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);

        File.Delete(listed);
        if (!Sandbox.TryCreateHardLink(listed, outside)) return;

        var recycle = new FakeRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(), isAdmin: () => false);
        ApplyResult result = deleter.Apply(scan.Candidates,
            Path.Combine(sandbox.BaseDir, "apply.log"), DateTime.UtcNow);

        Assert.Equal(0, result.RecycledCount);
        Assert.True(File.Exists(outside));
    }

    // Grok #5: fail-closed — log não gravável = nada apagado.
    [Fact]
    public void Apply_RefusesWhenLogCannotBeWritten()
    {
        using var sandbox = new Sandbox();
        string old = sandbox.CreateFile(sandbox.TempDir, "a.tmp", 10);
        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);

        string logAsDirectory = Path.Combine(sandbox.BaseDir, "logdir");
        Directory.CreateDirectory(logAsDirectory);

        var recycle = new FakeRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(), isAdmin: () => false);
        ApplyResult result = deleter.Apply(scan.Candidates, logAsDirectory, DateTime.UtcNow);

        Assert.True(result.Refused);
        Assert.Empty(recycle.Recycled);
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Apply_RefusesAsAdmin()
    {
        using var sandbox = new Sandbox();
        string old = sandbox.CreateFile(sandbox.TempDir, "a.tmp", 10);
        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);

        var recycle = new FakeRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(), isAdmin: () => true);
        ApplyResult result = deleter.Apply(scan.Candidates,
            Path.Combine(sandbox.BaseDir, "apply.log"), DateTime.UtcNow);

        Assert.True(result.Refused);
        Assert.True(File.Exists(old));
    }

    // Grok #5: Lixeira desativada/cota = skip, nunca exclusão permanente.
    [Fact]
    public void Apply_SkipsWhenRecyclePolicyDenies()
    {
        using var sandbox = new Sandbox();
        string old = sandbox.CreateFile(sandbox.TempDir, "grande.tmp", 10);
        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);

        var recycle = new FakeRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle,
            new DenyPolicy("Lixeira desativada neste volume (NukeOnDelete)"), isAdmin: () => false);
        ApplyResult result = deleter.Apply(scan.Candidates,
            Path.Combine(sandbox.BaseDir, "apply.log"), DateTime.UtcNow);

        Assert.Equal(0, result.RecycledCount);
        Assert.True(File.Exists(old));
        Assert.Contains("NukeOnDelete", result.Outcomes[0].Detail);
    }

    [Fact]
    public void Apply_RecycleFailureSkipsWithoutAbortingBatch()
    {
        using var sandbox = new Sandbox();
        string bad = sandbox.CreateFile(sandbox.TempDir, "ruim.tmp", 10);
        string good = sandbox.CreateFile(sandbox.TempDir, "bom.tmp", 10);
        ScanResult scan = new Scanner(sandbox.Guard).Scan(DateTime.UtcNow);

        var recycle = new FakeRecycleBin();
        recycle.FailFor.Add("ruim.tmp");
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(), isAdmin: () => false);
        ApplyResult result = deleter.Apply(scan.Candidates,
            Path.Combine(sandbox.BaseDir, "apply.log"), DateTime.UtcNow);

        Assert.Equal(1, result.RecycledCount);
        Assert.True(File.Exists(bad));
        Assert.False(File.Exists(good));
    }
}
