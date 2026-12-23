using System.Security.Principal;

namespace LimpadorTurbo;

/// <summary>Envia um arquivo pra Lixeira. Sucesso só se o item foi realmente criado na Lixeira.</summary>
public interface IRecycleBin
{
    bool TryRecycle(string fullPath, out string error);
}

/// <summary>Extensão opcional: devolve a referência do item criado na Lixeira (pro manifesto/restauração).</summary>
public interface IRecycleBinWithReference : IRecycleBin
{
    bool TryRecycle(string fullPath, out string? recycleReference, out string error);
}

/// <summary>Checagens anti-exclusão-permanente (unidade fixa, Lixeira ativa, cota).</summary>
public interface IRecyclePolicy
{
    bool CanRecycle(string fullPath, long sizeBytes, out string reason);

    /// <summary>Lote inteiro: não estourar a cota da Lixeira (o que apagaria itens antigos de vez).</summary>
    bool CanRecycleBatch(string anyFullPath, long totalBytes, out string reason)
    {
        reason = "";
        return true;
    }
}

public sealed record DeleteOutcome(string FullPath, long SizeBytes, bool Recycled, string Detail);

public sealed record ApplyResult(
    bool Refused,
    string RefusalReason,
    IReadOnlyList<DeleteOutcome> Outcomes)
{
    public int RecycledCount => Outcomes.Count(o => o.Recycled);
    public long RecycledBytes => Outcomes.Where(o => o.Recycled).Sum(o => o.SizeBytes);
}

/// <summary>
/// Aplica a exclusão só sobre a lista exibida no dry-run, revalidando cada arquivo
/// imediatamente antes (anti-TOCTOU). Log é fail-closed: se não gravar, nada é apagado.
/// Qualquer erro por arquivo vira SKIP reportado, sem abortar o lote.
/// </summary>
public sealed class Deleter
{
    private readonly PathGuard _guard;
    private readonly IRecycleBin _recycleBin;
    private readonly IRecyclePolicy _policy;
    private readonly Func<bool> _isAdmin;
    private readonly DeletionManifest? _manifest;
    private string? _abortReason;

    /// <param name="manifest">
    /// Histórico do que o app excluiu. Quando presente, é fail-closed igual ao log:
    /// intenção gravada antes de reciclar; se não gravar, nada é apagado.
    /// Null mantém o comportamento da v0.1 (testes/compatibilidade).
    /// </param>
    public Deleter(PathGuard guard, IRecycleBin recycleBin, IRecyclePolicy policy,
        Func<bool>? isAdmin = null, DeletionManifest? manifest = null)
    {
        _guard = guard;
        _recycleBin = recycleBin;
        _policy = policy;
        _isAdmin = isAdmin ?? IsRunningAsAdmin;
        _manifest = manifest;
    }

    public static bool IsRunningAsAdmin()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public ApplyResult Apply(IReadOnlyList<ScanCandidate> displayedList, string logPath, DateTime nowUtc)
    {
        if (_isAdmin())
            return new ApplyResult(true, "recusado: não rode o --apply como administrador", Array.Empty<DeleteOutcome>());

        // Fail-closed: abre e grava o cabeçalho do log antes de tocar em qualquer arquivo.
        StreamWriter log;
        try
        {
            string? logDir = Path.GetDirectoryName(Path.GetFullPath(logPath));
            if (!string.IsNullOrEmpty(logDir)) Directory.CreateDirectory(logDir);
            log = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read));
            log.WriteLine($"# LimpadorTurbo --apply {nowUtc:yyyy-MM-ddTHH:mm:ssZ} itens={displayedList.Count}");
            log.Flush();
        }
        catch (Exception ex)
        {
            return new ApplyResult(true, $"recusado: log não gravável ({ex.Message}); nada foi apagado",
                Array.Empty<DeleteOutcome>());
        }

        // Manifesto também é fail-closed antes de tocar em qualquer arquivo.
        if (_manifest is not null)
        {
            try { _manifest.EnsureWritable(); }
            catch (Exception ex)
            {
                log.Dispose();
                return new ApplyResult(true,
                    $"recusado: manifesto não gravável ({ex.Message}); nada foi apagado",
                    Array.Empty<DeleteOutcome>());
            }
        }
        _abortReason = null;

        // Lote que estoura a cota da Lixeira apagaria itens antigos de vez: bloqueia antes.
        long batchBytes = displayedList.Sum(c => c.SizeBytes);
        if (displayedList.Count > 0 &&
            !_policy.CanRecycleBatch(displayedList[0].FullPath, batchBytes, out string batchReason))
        {
            log.Dispose();
            return new ApplyResult(true, $"recusado: {batchReason}; nada foi apagado",
                Array.Empty<DeleteOutcome>());
        }

        var allowed = new HashSet<string>(
            displayedList.Select(c => Path.GetFullPath(c.FullPath)),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        var outcomes = new List<DeleteOutcome>();
        using (log)
        {
            foreach (ScanCandidate candidate in displayedList)
            {
                DeleteOutcome outcome = ProcessOne(candidate, allowed, nowUtc);
                outcomes.Add(outcome);
                try
                {
                    log.WriteLine($"{(outcome.Recycled ? "LIXEIRA" : "SKIP")}\t{outcome.SizeBytes}\t{outcome.FullPath}\t{outcome.Detail}");
                    log.Flush();
                }
                catch (Exception ex)
                {
                    // Log parou de gravar no meio: para o lote (fail-closed daqui em diante).
                    outcomes.Add(new DeleteOutcome(logPath, 0, false,
                        $"log falhou durante o lote ({ex.Message}); restante não processado"));
                    break;
                }
                if (_abortReason is not null)
                    break;
            }
        }
        return _abortReason is not null
            ? new ApplyResult(true, _abortReason, outcomes)
            : new ApplyResult(false, "", outcomes);
    }

    private DeleteOutcome ProcessOne(ScanCandidate candidate, HashSet<string> allowed, DateTime nowUtc)
    {
        string fullPath = Path.GetFullPath(candidate.FullPath);
        if (!allowed.Contains(fullPath))
            return new DeleteOutcome(fullPath, candidate.SizeBytes, false, "fora da lista exibida");

        // Revalidação imediata (mesma normalização do dry-run): troca por junction/hardlink é recusada aqui.
        if (_guard.ValidateEligible(fullPath, nowUtc, out string reason) is null)
            return new DeleteOutcome(fullPath, candidate.SizeBytes, false, $"revalidação recusou: {reason}");

        long size;
        try { size = new FileInfo(fullPath).Length; }
        catch (Exception ex) { return new DeleteOutcome(fullPath, candidate.SizeBytes, false, $"ilegível: {ex.Message}"); }

        if (!_policy.CanRecycle(fullPath, size, out string policyReason))
            return new DeleteOutcome(fullPath, size, false, policyReason);

        // Arquivo em uso: pula e reporta, sem abortar.
        try
        {
            using var probe = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        catch (IOException)
        {
            return new DeleteOutcome(fullPath, size, false, "arquivo em uso");
        }
        catch (UnauthorizedAccessException)
        {
            return new DeleteOutcome(fullPath, size, false, "sem permissão de leitura");
        }

        // Revalidação final, colada na exclusão, pra encolher a janela TOCTOU residual
        // (apontada pelo QA do Grok): entre o probe e o IFileOperation o caminho pode mudar.
        if (_guard.ValidateEligible(fullPath, nowUtc, out string finalReason) is null)
            return new DeleteOutcome(fullPath, size, false, $"revalidação final recusou: {finalReason}");

        // Intenção no manifesto ANTES de reciclar: se não gravar, arquivo fica.
        string? manifestId = null;
        if (_manifest is not null)
        {
            try { manifestId = _manifest.BeginDeletion(fullPath, size, DateTime.UtcNow); } // por item, não início do lote
            catch (Exception ex)
            {
                _abortReason =
                    $"manifesto falhou antes de reciclar ({ex.Message}); arquivo preservado e lote interrompido";
                return new DeleteOutcome(fullPath, size, false, "manifesto não gravável; preservado");
            }
        }

        bool ok;
        string error;
        string? recycleReference = null;
        if (_recycleBin is IRecycleBinWithReference extended)
            ok = extended.TryRecycle(fullPath, out recycleReference, out error);
        else
            ok = _recycleBin.TryRecycle(fullPath, out error);

        if (!ok)
        {
            if (_manifest is not null && manifestId is not null)
            {
                try { _manifest.MarkDeletionFailed(manifestId); }
                catch (Exception ex)
                {
                    _abortReason =
                        $"manifesto falhou após recusa da Lixeira ({ex.Message}); lote interrompido";
                }
            }
            return new DeleteOutcome(fullPath, size, false, $"Lixeira recusou: {error}");
        }

        if (_manifest is not null && manifestId is not null)
        {
            try { _manifest.CommitDeletion(manifestId, recycleReference); }
            catch (Exception ex)
            {
                // Já reciclou: não finge que preservou. Pending fica no histórico e o lote para.
                _abortReason =
                    $"reciclado, mas confirmação no manifesto falhou ({ex.Message}); lote interrompido";
                return new DeleteOutcome(fullPath, size, true,
                    "enviado pra Lixeira (confirmação no manifesto falhou; evento Pending preservado)");
            }
        }
        return new DeleteOutcome(fullPath, size, true, "enviado pra Lixeira");
    }
}
