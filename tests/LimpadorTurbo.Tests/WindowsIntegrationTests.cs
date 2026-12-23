using Xunit;

namespace LimpadorTurbo.Tests;

/// <summary>
/// Integração real no Windows (CI): criar canário em Temp, reciclar de verdade,
/// listar na Lixeira real, restaurar e comparar conteúdo. Fora do Windows, não roda.
/// O CI roda com fuso E. South America Standard Time pra pegar erro de UTC/local
/// no System.Recycle.DateDeleted.
/// </summary>
public sealed class WindowsIntegrationTests
{
    [Fact]
    public void RecycleListRestore_RealRecycleBin_RoundTripsContent()
    {
        if (!OperatingSystem.IsWindows())
            return; // integração só no Windows real (CI)

        IReadOnlyList<TargetRoot> roots = Targets.GetDefaultRoots();
        TargetRoot temp = roots.First(r => r.Name == "Temp");
        string dir = Path.Combine(temp.FullPath, "lt-ci-canario");
        Directory.CreateDirectory(dir);
        string canary = Path.Combine(dir, $"canario-{Guid.NewGuid():N}.txt");
        const string content = "conteudo-canario-limpadorturbo";
        File.WriteAllText(canary, content);
        DateTime old = DateTime.UtcNow.AddDays(-10);
        File.SetCreationTimeUtc(canary, old);
        File.SetLastWriteTimeUtc(canary, old);

        string manifestPath = Path.Combine(Path.GetTempPath(), $"lt-manifest-{Guid.NewGuid():N}.jsonl");
        string logPath = Path.Combine(Path.GetTempPath(), $"lt-log-{Guid.NewGuid():N}.log");
        try
        {
            var guard = new PathGuard(roots);
            var manifest = new DeletionManifest(manifestPath);
            var deleter = new Deleter(guard, new WindowsRecycleBin(), new WindowsRecyclePolicy(),
                isAdmin: () => false, manifest: manifest);
            var candidate = new ScanCandidate(canary, "Temp", content.Length, old);

            ApplyResult result = deleter.Apply(new[] { candidate }, logPath, DateTime.UtcNow);

            Assert.False(result.Refused, result.RefusalReason);
            Assert.Equal(1, result.RecycledCount);
            Assert.False(File.Exists(canary), "canário deveria ter ido pra Lixeira");

            var restorer = new Restorer(manifest, guard, new WindowsRecycleCatalog());
            IReadOnlyList<RestorableItem> items = restorer.ListRestorableItems();
            RestorableItem item = Assert.Single(items,
                i => string.Equals(i.Entry.OriginalPath, canary, StringComparison.OrdinalIgnoreCase));
            Assert.True(item.IsAvailable,
                $"item deveria estar disponível na Lixeira real (estado: {item.Detail})");

            IReadOnlyList<RestoreOutcome> outcomes =
                restorer.RestoreSelected(new[] { item.Entry.Id }, DateTime.UtcNow);
            RestoreOutcome outcome = Assert.Single(outcomes);
            Assert.Equal(RestoreStatus.Restored, outcome.Status);
            Assert.True(File.Exists(canary), "canário deveria ter voltado");
            Assert.Equal(content, File.ReadAllText(canary));
        }
        finally
        {
            try { if (File.Exists(canary)) File.Delete(canary); } catch { }
            try { if (File.Exists(manifestPath)) File.Delete(manifestPath); } catch { }
            try { if (File.Exists(logPath)) File.Delete(logPath); } catch { }
        }
    }
}
