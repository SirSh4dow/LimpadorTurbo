namespace LimpadorTurbo;

public sealed record RecycleCatalogItem(
    string RecycleReference,
    string OriginalPath,
    long SizeBytes,
    DateTime DeletedAtUtc);

/// <summary>Catálogo da Lixeira sem COM na interface: testável com fake fora do Windows.</summary>
public interface IRecycleBinCatalog
{
    IReadOnlyList<RecycleCatalogItem> ListItems();
    bool TryMove(RecycleCatalogItem item, string destinationPath, out string? error);
}

public sealed record RestorableItem(DeletionManifestEntry Entry, bool IsAvailable, string Detail);

public enum RestoreStatus
{
    Restored,
    Unavailable,
    DestinationExists,
    Refused,
    Failed,
    NotFound,
    ManifestUpdateFailed,
}

public sealed record RestoreOutcome(string Id, string OriginalPath, RestoreStatus Status, string Detail);

/// <summary>
/// Restaura só o que o app excluiu (manifesto ativo cruzado com a Lixeira real).
/// Destino revalidado no PathGuard na hora, nunca sobrescreve, pastas recriadas
/// um nível por vez dentro da raiz, MarkRestored só depois do sucesso confirmado.
/// Correspondência ambígua ou metadados divergentes = indisponível, nunca chute.
/// </summary>
public sealed class Restorer
{
    private static readonly TimeSpan DateTolerance = TimeSpan.FromMinutes(2);

    private readonly DeletionManifest _manifest;
    private readonly PathGuard _guard;
    private readonly IRecycleBinCatalog _catalog;

    public Restorer(DeletionManifest manifest, PathGuard guard, IRecycleBinCatalog catalog)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public IReadOnlyList<RestorableItem> ListRestorableItems()
    {
        IReadOnlyList<DeletionManifestEntry> active = _manifest.GetActiveItems();
        if (active.Count == 0) return Array.Empty<RestorableItem>();

        IReadOnlyList<RecycleCatalogItem> recycleItems;
        try { recycleItems = _catalog.ListItems(); }
        catch (Exception ex)
        {
            return active.Select(e => new RestorableItem(e, false,
                $"Não foi possível consultar a Lixeira: {ex.Message}")).ToArray();
        }

        return active.Select(entry =>
        {
            RecycleCatalogItem? match = FindMatch(entry, recycleItems, out string reason);
            return new RestorableItem(entry, match is not null,
                match is null ? reason : "Item localizado na Lixeira.");
        }).ToArray();
    }

    public IReadOnlyList<RestoreOutcome> RestoreSelected(IEnumerable<string> selectedIds, DateTime restoredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(selectedIds);
        if (restoredAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("A data de restauração precisa estar em UTC.", nameof(restoredAtUtc));

        string[] ids = selectedIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return ids.Select(id => RestoreOne(id, restoredAtUtc)).ToArray();
    }

    private RestoreOutcome RestoreOne(string id, DateTime restoredAtUtc)
    {
        DeletionManifestEntry? entry;
        try
        {
            entry = _manifest.GetActiveItems()
                .SingleOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        }
        catch (Exception ex)
        {
            return Result(id, "", RestoreStatus.Failed, $"Falha ao consultar o manifesto: {ex.Message}");
        }
        if (entry is null)
            return Result(id, "", RestoreStatus.NotFound, "O item não está mais ativo no manifesto.");

        IReadOnlyList<RecycleCatalogItem> recycleItems;
        try { recycleItems = _catalog.ListItems(); }
        catch (Exception ex)
        {
            return Result(id, entry.OriginalPath, RestoreStatus.Unavailable,
                $"Não foi possível consultar a Lixeira: {ex.Message}");
        }

        RecycleCatalogItem? recycleItem = FindMatch(entry, recycleItems, out string matchReason);
        if (recycleItem is null)
            return Result(id, entry.OriginalPath, RestoreStatus.Unavailable, matchReason);

        if (!Path.IsPathFullyQualified(entry.OriginalPath))
            return Result(id, entry.OriginalPath, RestoreStatus.Refused, "O caminho original não é absoluto.");
        string destinationPath = Path.GetFullPath(entry.OriginalPath);

        TargetRoot? expectedRoot = _guard.ValidateRestoreDestination(destinationPath, out string reason);
        if (expectedRoot is null)
            return Result(id, destinationPath, RestoreStatus.Refused, reason);

        if (PathExists(destinationPath))
            return Result(id, destinationPath, RestoreStatus.DestinationExists,
                "O destino já existe. Nenhum arquivo foi sobrescrito.");

        if (!EnsureDestinationParent(expectedRoot, destinationPath, out string directoryReason))
            return Result(id, destinationPath, RestoreStatus.Refused, directoryReason);

        // Revalidação depois de recriar pastas (junction inserido no meio é recusado).
        if (_guard.ValidateRestoreDestination(destinationPath, out reason) is null)
            return Result(id, destinationPath, RestoreStatus.Refused, reason);
        if (PathExists(destinationPath))
            return Result(id, destinationPath, RestoreStatus.DestinationExists,
                "O destino passou a existir durante a operação. Nenhum arquivo foi sobrescrito.");

        bool moved;
        string? moveError;
        try { moved = _catalog.TryMove(recycleItem, destinationPath, out moveError); }
        catch (Exception ex)
        {
            return Result(id, destinationPath, RestoreStatus.Failed,
                $"Falha durante a movimentação: {ex.Message}");
        }
        if (!moved)
            return Result(id, destinationPath, RestoreStatus.Failed,
                moveError ?? "A Lixeira não confirmou a movimentação.");
        if (!PathExists(destinationPath))
            return Result(id, destinationPath, RestoreStatus.Failed,
                "O catálogo informou sucesso, mas o destino não foi encontrado.");

        try { _manifest.MarkRestored(id, restoredAtUtc); }
        catch (Exception ex)
        {
            return Result(id, destinationPath, RestoreStatus.ManifestUpdateFailed,
                $"O arquivo foi restaurado, mas o manifesto não pôde ser atualizado. Erro: {ex.Message}");
        }
        return Result(id, destinationPath, RestoreStatus.Restored, "Restaurado no caminho original.");
    }

    private bool EnsureDestinationParent(TargetRoot expectedRoot, string destinationPath, out string reason)
    {
        reason = "";
        string rootPath = Path.GetFullPath(expectedRoot.FullPath);
        string? parentPath = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(parentPath)) { reason = "Diretório pai inválido."; return false; }
        if (!Directory.Exists(rootPath)) { reason = "A raiz de destino não existe."; return false; }
        if (_guard.ValidateRestoreDestination(rootPath, out reason) is null) return false;

        string relativeParent = Path.GetRelativePath(rootPath, parentPath);
        if (relativeParent == ".") return true;
        if (Path.IsPathRooted(relativeParent) || relativeParent.StartsWith("..", StringComparison.Ordinal))
        { reason = "O diretório pai está fora da raiz permitida."; return false; }

        string current = rootPath;
        foreach (string component in relativeParent.Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (!Directory.Exists(current))
            {
                if (PathExists(current))
                { reason = $"Um arquivo ocupa o caminho de diretório: {current}"; return false; }
                try { Directory.CreateDirectory(current); }
                catch (Exception ex)
                { reason = $"Não foi possível recriar a pasta {current}: {ex.Message}"; return false; }
            }
            // Valida cada nível, existente ou recém-criado.
            if (_guard.ValidateRestoreDestination(current, out reason) is null) return false;
        }
        return _guard.ValidateRestoreDestination(parentPath, out reason) is not null;
    }

    private static RecycleCatalogItem? FindMatch(
        DeletionManifestEntry entry, IReadOnlyList<RecycleCatalogItem> recycleItems, out string reason)
    {
        if (!string.IsNullOrWhiteSpace(entry.RecycleReference))
        {
            List<RecycleCatalogItem> referenceMatches = recycleItems
                .Where(item => string.Equals(item.RecycleReference.Trim(),
                    entry.RecycleReference.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (referenceMatches.Count == 1)
            {
                if (MatchesMetadata(entry, referenceMatches[0])) { reason = ""; return referenceMatches[0]; }
                reason = "A referência da Lixeira existe, mas os metadados não correspondem ao manifesto.";
                return null;
            }
            if (referenceMatches.Count > 1)
            {
                reason = "A referência da Lixeira corresponde a mais de um item.";
                return null;
            }
        }

        List<RecycleCatalogItem> metadataMatches = recycleItems
            .Where(item => MatchesMetadata(entry, item)).ToList();
        if (metadataMatches.Count == 1) { reason = ""; return metadataMatches[0]; }
        reason = metadataMatches.Count == 0
            ? "O item não foi encontrado na Lixeira. Ele permanece no histórico como indisponível."
            : "Mais de um item corresponde aos metadados. Restauração recusada por ambiguidade.";
        return null;
    }

    private static bool MatchesMetadata(DeletionManifestEntry manifest, RecycleCatalogItem recycle) =>
        manifest.SizeBytes == recycle.SizeBytes &&
        PathsEqual(manifest.OriginalPath, recycle.OriginalPath) &&
        manifest.DeletedAtUtc.Kind == DateTimeKind.Utc &&
        recycle.DeletedAtUtc.Kind == DateTimeKind.Utc &&
        (manifest.DeletedAtUtc - recycle.DeletedAtUtc).Duration() <= DateTolerance;

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool PathExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch { return true; } // estado desconhecido = ocupado
    }

    private static RestoreOutcome Result(string id, string path, RestoreStatus status, string detail) =>
        new(id, path, status, detail);
}
