using System.Text;
using Xunit;

namespace LimpadorTurbo.Tests;

/// <summary>Passo B da v0.2: restauração com catálogo fake, sem COM.</summary>
public sealed class RestorerTests
{
    [Fact]
    public void RestoreSelected_RestoresOriginalPathAndMarksManifest()
    {
        using var sandbox = new Sandbox();
        var manifest = CreateManifest(sandbox);
        string originalPath = Path.Combine(sandbox.TempDir, "nested", "original.txt");
        const string content = "arquivo restaurado";
        DateTime deletedAtUtc = DateTime.UtcNow.AddMinutes(-1);
        string id = AddActiveEntry(manifest, originalPath,
            Encoding.UTF8.GetByteCount(content), deletedAtUtc, "ref-001");
        var catalog = new FakeCatalog();
        catalog.Add(new RecycleCatalogItem("ref-001", originalPath,
            Encoding.UTF8.GetByteCount(content), deletedAtUtc), content);
        var restorer = new Restorer(manifest, sandbox.Guard, catalog);

        RestoreOutcome outcome = Assert.Single(
            restorer.RestoreSelected(new[] { id }, DateTime.UtcNow));

        Assert.Equal(RestoreStatus.Restored, outcome.Status);
        Assert.Equal(content, File.ReadAllText(originalPath));
        Assert.Empty(manifest.GetActiveItems());
        Assert.False(catalog.Contains("ref-001"));
    }

    [Fact]
    public void RestoreSelected_ExistingDestinationDoesNotOverwrite()
    {
        using var sandbox = new Sandbox();
        var manifest = CreateManifest(sandbox);
        string originalPath = Path.Combine(sandbox.TempDir, "existing.txt");
        File.WriteAllText(originalPath, "existente");
        DateTime deletedAtUtc = DateTime.UtcNow.AddMinutes(-1);
        string id = AddActiveEntry(manifest, originalPath, 10, deletedAtUtc, "ref-002");
        var catalog = new FakeCatalog();
        catalog.Add(new RecycleCatalogItem("ref-002", originalPath, 10, deletedAtUtc), "lixeira");
        var restorer = new Restorer(manifest, sandbox.Guard, catalog);

        RestoreOutcome outcome = Assert.Single(
            restorer.RestoreSelected(new[] { id }, DateTime.UtcNow));

        Assert.Equal(RestoreStatus.DestinationExists, outcome.Status);
        Assert.Equal("existente", File.ReadAllText(originalPath));
        Assert.False(catalog.MoveCalled);
        Assert.Single(manifest.GetActiveItems());
    }

    [Fact]
    public void RestoreSelected_RejectsDestinationOutsideAllowedRoots()
    {
        using var sandbox = new Sandbox();
        var manifest = CreateManifest(sandbox);
        string outsidePath = Path.Combine(sandbox.OutsideDir, "outside.txt");
        DateTime deletedAtUtc = DateTime.UtcNow.AddMinutes(-1);
        string id = AddActiveEntry(manifest, outsidePath, 10, deletedAtUtc, "ref-003");
        var catalog = new FakeCatalog();
        catalog.Add(new RecycleCatalogItem("ref-003", outsidePath, 10, deletedAtUtc), "x");
        var restorer = new Restorer(manifest, sandbox.Guard, catalog);

        RestoreOutcome outcome = Assert.Single(
            restorer.RestoreSelected(new[] { id }, DateTime.UtcNow));

        Assert.Equal(RestoreStatus.Refused, outcome.Status);
        Assert.False(catalog.MoveCalled);
        Assert.False(File.Exists(outsidePath));
        Assert.Single(manifest.GetActiveItems());
    }

    [Fact]
    public void ListRestorableItems_MissingRecycleItemIsUnavailable()
    {
        using var sandbox = new Sandbox();
        var manifest = CreateManifest(sandbox);
        string id = AddActiveEntry(manifest,
            Path.Combine(sandbox.TempDir, "missing.txt"), 100,
            DateTime.UtcNow.AddMinutes(-1), "ref-004");
        var restorer = new Restorer(manifest, sandbox.Guard, new FakeCatalog());

        RestorableItem item = Assert.Single(restorer.ListRestorableItems());

        Assert.Equal(id, item.Entry.Id);
        Assert.False(item.IsAvailable);
        Assert.Single(manifest.GetActiveItems());
    }

    [Fact]
    public void RestoreSelected_FailedMoveDoesNotMarkManifestRestored()
    {
        using var sandbox = new Sandbox();
        var manifest = CreateManifest(sandbox);
        string originalPath = Path.Combine(sandbox.TempDir, "failed.txt");
        DateTime deletedAtUtc = DateTime.UtcNow.AddMinutes(-1);
        string id = AddActiveEntry(manifest, originalPath, 8, deletedAtUtc, "ref-005");
        var catalog = new FakeCatalog { MoveSucceeds = false };
        catalog.Add(new RecycleCatalogItem("ref-005", originalPath, 8, deletedAtUtc), "conteudo");
        var restorer = new Restorer(manifest, sandbox.Guard, catalog);

        RestoreOutcome outcome = Assert.Single(
            restorer.RestoreSelected(new[] { id }, DateTime.UtcNow));

        Assert.Equal(RestoreStatus.Failed, outcome.Status);
        Assert.True(catalog.MoveCalled);
        Assert.False(File.Exists(originalPath));
        Assert.Single(manifest.GetActiveItems());
    }

    private static DeletionManifest CreateManifest(Sandbox sandbox) =>
        new(Path.Combine(sandbox.BaseDir, "deletions.jsonl"));

    private static string AddActiveEntry(DeletionManifest manifest, string originalPath,
        long sizeBytes, DateTime deletedAtUtc, string reference)
    {
        string id = manifest.BeginDeletion(originalPath, sizeBytes, deletedAtUtc);
        manifest.CommitDeletion(id, reference);
        return id;
    }

    private sealed class FakeCatalog : IRecycleBinCatalog
    {
        private readonly List<RecycleCatalogItem> _items = new();
        private readonly Dictionary<string, string> _contents = new(StringComparer.OrdinalIgnoreCase);
        public bool MoveSucceeds { get; set; } = true;
        public bool MoveCalled { get; private set; }

        public void Add(RecycleCatalogItem item, string content)
        {
            _items.Add(item);
            _contents[item.RecycleReference] = content;
        }

        public bool Contains(string reference) => _items.Any(i =>
            string.Equals(i.RecycleReference, reference, StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<RecycleCatalogItem> ListItems() => _items.ToArray();

        public bool TryMove(RecycleCatalogItem item, string destinationPath, out string? error)
        {
            MoveCalled = true;
            if (!MoveSucceeds) { error = "Falha simulada."; return false; }
            if (File.Exists(destinationPath) || Directory.Exists(destinationPath))
            { error = "Destino já existe."; return false; }
            if (!_contents.TryGetValue(item.RecycleReference, out string? content))
            { error = "Item não encontrado no fake."; return false; }
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            File.WriteAllText(destinationPath, content);
            _items.RemoveAll(i => string.Equals(i.RecycleReference,
                item.RecycleReference, StringComparison.OrdinalIgnoreCase));
            _contents.Remove(item.RecycleReference);
            error = null;
            return true;
        }
    }
}
