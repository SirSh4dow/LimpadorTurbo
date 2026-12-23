using Xunit;

namespace LimpadorTurbo.Tests;

public sealed class PathGuardTests
{
    [Fact]
    public void OldFileInsideTemp_IsAccepted()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.TempDir, "velho.tmp", ageDays: 10);
        Assert.NotNull(sandbox.Guard.ValidateEligible(file, DateTime.UtcNow, out _));
    }

    [Fact]
    public void RecentFile_IsRejectedByAge()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.TempDir, "novo.tmp", ageDays: 1);
        Assert.Null(sandbox.Guard.ValidateEligible(file, DateTime.UtcNow, out string reason));
        Assert.Contains("7 dias", reason);
    }

    [Fact]
    public void FutureDatedFile_IsRejectedByAge()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.TempDir, "futuro.tmp", ageDays: -30);
        Assert.Null(sandbox.Guard.ValidateEligible(file, DateTime.UtcNow, out _));
    }

    [Fact]
    public void FileOutsideRoots_IsRejected()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.OutsideDir, "importante.txt", ageDays: 30);
        Assert.Null(sandbox.Guard.Validate(file, out string reason));
        Assert.Contains("fora das raízes", reason);
    }

    [Fact]
    public void RootItself_IsRejected()
    {
        using var sandbox = new Sandbox();
        Assert.Null(sandbox.Guard.Validate(sandbox.TempDir, out _));
    }

    // Grok #1: junction/symlink dentro de Temp apontando pra fora.
    [Fact]
    public void SymlinkFilePointingOutside_IsRejected()
    {
        using var sandbox = new Sandbox();
        string outside = sandbox.CreateFile(sandbox.OutsideDir, "segredo.txt", ageDays: 30);
        string link = Path.Combine(sandbox.TempDir, "atalho.tmp");
        if (!Sandbox.TryCreateSymlink(link, outside, isDirectory: false)) return;
        Assert.Null(sandbox.Guard.Validate(link, out _));
    }

    [Fact]
    public void FileUnderSymlinkedDirectory_IsRejected()
    {
        using var sandbox = new Sandbox();
        sandbox.CreateFile(sandbox.OutsideDir, "segredo.txt", ageDays: 30);
        string linkDir = Path.Combine(sandbox.TempDir, "pasta-link");
        if (!Sandbox.TryCreateSymlink(linkDir, sandbox.OutsideDir, isDirectory: true)) return;
        string through = Path.Combine(linkDir, "segredo.txt");
        Assert.Null(sandbox.Guard.Validate(through, out _));
    }

    // Grok #3: hardlink de arquivo importante pra dentro do Temp.
    [Fact]
    public void HardLinkedFile_IsRejected()
    {
        using var sandbox = new Sandbox();
        string outside = sandbox.CreateFile(sandbox.OutsideDir, "importante.txt", ageDays: 30);
        string link = Path.Combine(sandbox.TempDir, "copia.tmp");
        if (!Sandbox.TryCreateHardLink(link, outside)) return;
        Assert.Null(sandbox.Guard.Validate(link, out string reason));
        Assert.Contains("hardlink", reason);
    }

    [Theory]
    [InlineData(@"\\servidor\share\arquivo.tmp")]      // UNC
    [InlineData(@"\\?\C:\Temp\arquivo.tmp")]           // prefixo não resolvido
    public void AmbiguousPaths_AreRejected(string candidate)
    {
        using var sandbox = new Sandbox();
        Assert.Null(sandbox.Guard.Validate(candidate, out _));
    }

    [Fact]
    public void TraversalAdsShortNameAndTrailingDot_AreRejected()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.TempDir, "velho.tmp", ageDays: 10);
        Assert.Null(sandbox.Guard.Validate(
            Path.Combine(sandbox.TempDir, "sub", "..", "velho.tmp"), out _));
        Assert.Null(sandbox.Guard.Validate(file + ":stream", out _));
        Assert.Null(sandbox.Guard.Validate(
            Path.Combine(sandbox.TempDir, "VELHO~1.TMP"), out _));
        Assert.Null(sandbox.Guard.Validate(file + ".", out _));
        Assert.Null(sandbox.Guard.Validate(file + " ", out _));
        Assert.Null(sandbox.Guard.Validate("relativo.tmp", out _));
        Assert.Null(sandbox.Guard.Validate("", out _));
        Assert.Null(sandbox.Guard.Validate(null, out _));
    }

    // Grok #4: raiz adulterada (raiz é junction) recusa tudo abaixo dela.
    [Fact]
    public void SymlinkedRoot_RejectsEverythingUnderIt()
    {
        using var sandbox = new Sandbox();
        string realTemp = Path.Combine(sandbox.BaseDir, "TempReal");
        Directory.CreateDirectory(realTemp);
        string file = sandbox.CreateFile(realTemp, "velho.tmp", ageDays: 10);
        string linkRoot = Path.Combine(sandbox.BaseDir, "TempLink");
        if (!Sandbox.TryCreateSymlink(linkRoot, realTemp, isDirectory: true)) return;

        var guard = new PathGuard(new[] { new TargetRoot("Temp", linkRoot) });
        Assert.Null(guard.Validate(Path.Combine(linkRoot, "velho.tmp"), out _));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void NoValidRoots_RejectsEverything()
    {
        var guard = new PathGuard(Array.Empty<TargetRoot>());
        Assert.Null(guard.Validate(Path.GetTempFileName(), out _));
    }
}
