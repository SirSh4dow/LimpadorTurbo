namespace LimpadorTurbo;

public sealed record ScanCandidate(string FullPath, string TargetName, long SizeBytes, DateTime MostRecentUtc);
public sealed record ScanSkip(string FullPath, string Reason);

public sealed record ScanResult(
    IReadOnlyList<ScanCandidate> Candidates,
    IReadOnlyList<ScanSkip> Skipped)
{
    public long TotalBytes => Candidates.Sum(c => c.SizeBytes);
}

/// <summary>
/// Enumera as raízes sem seguir links/junctions; todo arquivo passa pelo PathGuard
/// já na enumeração. v0.2: opções de verificação, progresso e cancelamento —
/// cancelar lança OperationCanceledException, nunca devolve parcial como completo.
/// </summary>
public sealed class Scanner
{
    private readonly PathGuard _guard;

    public Scanner(PathGuard guard) => _guard = guard;

    public ScanResult Scan(DateTime nowUtc) =>
        Scan(nowUtc, new ScanOptions(), progress: null, CancellationToken.None);

    public ScanResult Scan(DateTime nowUtc, ScanOptions options,
        IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Validate(out string optionsError))
            throw new ArgumentException(optionsError, nameof(options));
        cancellationToken.ThrowIfCancellationRequested();

        var state = new ScanState(options, progress, cancellationToken);
        var candidates = new List<ScanCandidate>();
        var skipped = new List<ScanSkip>();

        foreach (TargetRoot root in _guard.Roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!options.Includes(root))
                continue;
            if (!Directory.Exists(root.FullPath))
            {
                skipped.Add(new ScanSkip(root.FullPath, "raiz não existe"));
                continue;
            }
            // Raiz que é reparse point: não enumera nada dela.
            try
            {
                if ((File.GetAttributes(root.FullPath) & FileAttributes.ReparsePoint) != 0)
                {
                    skipped.Add(new ScanSkip(root.FullPath, "raiz é reparse point"));
                    continue;
                }
            }
            catch (Exception ex)
            {
                skipped.Add(new ScanSkip(root.FullPath, $"raiz ilegível: {ex.Message}"));
                continue;
            }
            ScanDirectory(root, root.FullPath, nowUtc, candidates, skipped, state);
        }

        cancellationToken.ThrowIfCancellationRequested();
        candidates.Sort((a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase));
        return new ScanResult(candidates, skipped);
    }

    private sealed class ScanState(
        ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        public ScanOptions Options { get; } = options;
        public long FilesExamined;
        public long EligibleFiles;
        public long EligibleBytes;

        public void Publish()
        {
            progress?.Report(new ScanProgress(FilesExamined, EligibleFiles, EligibleBytes));
            // O callback de progresso pode ter pedido cancelamento.
            cancellationToken.ThrowIfCancellationRequested();
        }

        public void ThrowIfCancelled() => cancellationToken.ThrowIfCancellationRequested();
    }

    private void ScanDirectory(TargetRoot root, string directory, DateTime nowUtc,
        List<ScanCandidate> candidates, List<ScanSkip> skipped, ScanState state)
    {
        state.ThrowIfCancelled();
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(directory).ToList(); }
        catch (Exception ex)
        {
            skipped.Add(new ScanSkip(directory, $"pasta ilegível: {ex.Message}"));
            return;
        }

        foreach (string entry in entries)
        {
            state.ThrowIfCancelled();
            FileAttributes attrs;
            try { attrs = File.GetAttributes(entry); }
            catch (Exception ex)
            {
                skipped.Add(new ScanSkip(entry, $"ilegível: {ex.Message}"));
                continue;
            }

            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                skipped.Add(new ScanSkip(entry, "reparse point (link/junction)"));
                continue; // nunca segue
            }

            if ((attrs & FileAttributes.Directory) != 0)
            {
                ScanDirectory(root, entry, nowUtc, candidates, skipped, state);
                continue;
            }

            state.FilesExamined++;
            TargetRoot? owner = _guard.ValidateEligible(entry, nowUtc, out string reason);
            if (owner is null)
            {
                // Arquivo recente é o caso normal: só reporta recusas de segurança, não idade.
                if (reason != "arquivo com 7 dias ou menos")
                    skipped.Add(new ScanSkip(entry, reason));
                state.Publish();
                continue;
            }

            var info = new FileInfo(entry);
            DateTime mostRecent = info.CreationTimeUtc > info.LastWriteTimeUtc
                ? info.CreationTimeUtc : info.LastWriteTimeUtc;

            // Idade selecionada acima do piso de 7 dias do PathGuard: recente demais
            // pra opção escolhida também é caso normal, não vira skip reportado.
            if (mostRecent > nowUtc - state.Options.MinimumAge)
            {
                state.Publish();
                continue;
            }

            candidates.Add(new ScanCandidate(
                Path.GetFullPath(entry), owner.Name, info.Length, mostRecent));
            state.EligibleFiles++;
            state.EligibleBytes += info.Length;
            state.Publish();
        }
    }
}
