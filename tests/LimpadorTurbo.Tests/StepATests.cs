using Xunit;

namespace LimpadorTurbo.Tests;

/// <summary>Passo A da v0.2: opções de verificação, cancelamento e manifesto.</summary>
public sealed class StepATests
{
    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(31)]
    public void ScanOptions_RejectsInvalidMinimumAge(int days) =>
        Assert.Throws<ArgumentException>(() =>
            new ScanOptions(ScanTargetSelection.Temp, minimumAgeDays: days));

    [Theory]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(30)]
    public void ScanOptions_AcceptsOnlyApprovedAges(int days)
    {
        var options = new ScanOptions(ScanTargetSelection.Temp, minimumAgeDays: days);
        Assert.Equal(days, options.MinimumAgeDays);
        Assert.True(options.Validate(out _));
    }

    [Fact]
    public void Scanner_OptionsFilterTargetsAndAge()
    {
        using var sandbox = new Sandbox();
        sandbox.CreateFile(sandbox.TempDir, "velho.tmp", ageDays: 20);
        sandbox.CreateFile(sandbox.CrashDir, "dump.dmp", ageDays: 20);
        var scanner = new Scanner(sandbox.Guard);

        ScanResult onlyTemp = scanner.Scan(DateTime.UtcNow,
            new ScanOptions(ScanTargetSelection.Temp, minimumAgeDays: 7));
        Assert.Single(onlyTemp.Candidates);
        Assert.Equal("Temp", onlyTemp.Candidates[0].TargetName);

        ScanResult age30 = scanner.Scan(DateTime.UtcNow,
            new ScanOptions(ScanTargetSelection.All, minimumAgeDays: 30));
        Assert.Empty(age30.Candidates);
    }

    [Fact]
    public void Scanner_CancellationDoesNotReturnPartialResult()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.TempDir, "cancel.tmp", ageDays: 20);
        var scanner = new Scanner(sandbox.Guard);
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress<ScanProgress>(_ => cancellation.Cancel());

        Assert.ThrowsAny<OperationCanceledException>(() =>
            scanner.Scan(DateTime.UtcNow, new ScanOptions(), progress, cancellation.Token));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Manifest_AppendsAndIgnoresTruncatedLastLine()
    {
        using var sandbox = new Sandbox();
        var manifest = new DeletionManifest(Path.Combine(sandbox.BaseDir, "deletions.jsonl"));
        string original = Path.Combine(sandbox.TempDir, "old.tmp");
        string id = manifest.RecordDeletion(original, 1024, DateTime.UtcNow, "ref-001");
        File.AppendAllText(manifest.FilePath, "{\"eventType\":\"Deleted\",\"id\":\"trunc");

        DeletionManifestEntry item = Assert.Single(manifest.GetActiveItems());
        Assert.Equal(id, item.Id);
        Assert.Equal(original, item.OriginalPath);
        Assert.Equal("ref-001", item.RecycleReference);
    }

    [Fact]
    public void Manifest_RestoredItemDisappearsFromActiveList()
    {
        using var sandbox = new Sandbox();
        var manifest = new DeletionManifest(Path.Combine(sandbox.BaseDir, "deletions.jsonl"));
        string id = manifest.RecordDeletion(
            Path.Combine(sandbox.TempDir, "restored.tmp"), 512, DateTime.UtcNow);
        Assert.Single(manifest.GetActiveItems());

        manifest.MarkRestored(id, DateTime.UtcNow.AddSeconds(1));
        Assert.Empty(manifest.GetActiveItems());
        Assert.Contains("Restored", File.ReadAllText(manifest.FilePath));
    }

    [Fact]
    public void Deleter_UnwritableManifestDoesNotRecycleAnything()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.TempDir, "must-survive.tmp", ageDays: 20);
        // Caminho do manifesto é um diretório existente: escrita deve falhar.
        var manifest = new DeletionManifest(sandbox.BaseDir);
        var recycle = new CountingRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(),
            isAdmin: () => false, manifest: manifest);
        var info = new FileInfo(file);
        var displayed = new[] { new ScanCandidate(file, "Temp", info.Length, info.LastWriteTimeUtc) };

        ApplyResult result = deleter.Apply(displayed,
            Path.Combine(sandbox.BaseDir, "app.log"), DateTime.UtcNow);

        Assert.True(result.Refused);
        Assert.False(recycle.WasCalled);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Deleter_RecordsManifestOnRecycle()
    {
        using var sandbox = new Sandbox();
        string file = sandbox.CreateFile(sandbox.TempDir, "gone.tmp", ageDays: 20);
        var manifest = new DeletionManifest(Path.Combine(sandbox.BaseDir, "deletions.jsonl"));
        var recycle = new CountingRecycleBin();
        var deleter = new Deleter(sandbox.Guard, recycle, new AllowAllPolicy(),
            isAdmin: () => false, manifest: manifest);
        var info = new FileInfo(file);
        var displayed = new[] { new ScanCandidate(file, "Temp", info.Length, info.LastWriteTimeUtc) };

        ApplyResult result = deleter.Apply(displayed,
            Path.Combine(sandbox.BaseDir, "app.log"), DateTime.UtcNow);

        Assert.False(result.Refused);
        DeletionManifestEntry item = Assert.Single(manifest.GetActiveItems());
        Assert.Equal(file, item.OriginalPath);
    }

    private sealed class CountingRecycleBin : IRecycleBin
    {
        public bool WasCalled { get; private set; }
        public bool TryRecycle(string fullPath, out string error)
        {
            WasCalled = true;
            error = "";
            return true;
        }
    }

    private sealed class InlineProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}
