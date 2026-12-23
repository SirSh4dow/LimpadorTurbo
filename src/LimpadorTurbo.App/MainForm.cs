using System.Diagnostics;

namespace LimpadorTurbo.App;

/// <summary>
/// Interface do LimpadorTurbo. Mesmas regras da CLI: analisar é dry-run,
/// enviar pra Lixeira exige confirmação, log fail-closed e nada de admin.
/// </summary>
public sealed class MainForm : Form
{
    private readonly Button _analyzeButton = new() { Text = "🔍 Analisar", AutoSize = true };
    private readonly Button _applyButton = new() { Text = "🗑 Enviar pra Lixeira", AutoSize = true, Enabled = false };
    private readonly Button _logsButton = new() { Text = "📄 Abrir logs", AutoSize = true };
    private readonly Label _summaryLabel = new() { AutoSize = true, Text = "Clique em Analisar pra listar o que pode ser limpo. Nada é alterado na análise." };
    private readonly Label _statusLabel = new() { AutoSize = true, Text = "" };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };

    private ScanResult? _lastScan;

    public MainForm()
    {
        Text = "LimpadorTurbo v0.1";
        Width = 980;
        Height = 620;
        MinimumSize = new Size(720, 440);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10f);

        var title = new Label
        {
            Text = "🧹 LimpadorTurbo",
            Font = new Font("Segoe UI", 18f, FontStyle.Bold),
            AutoSize = true,
        };
        var subtitle = new Label
        {
            Text = @"Limpa só %LOCALAPPDATA%\Temp e CrashDumps, arquivos com mais de 7 dias, sempre pra Lixeira — nunca exclusão permanente.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
        };

        _grid.Columns.Add("size", "Tamanho");
        _grid.Columns.Add("date", "Última atividade");
        _grid.Columns.Add("path", "Arquivo");
        _grid.Columns["size"]!.FillWeight = 14;
        _grid.Columns["date"]!.FillWeight = 16;
        _grid.Columns["path"]!.FillWeight = 70;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 8, 0, 8),
        };
        _analyzeButton.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        _applyButton.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        buttons.Controls.Add(_analyzeButton);
        buttons.Controls.Add(_applyButton);
        buttons.Controls.Add(_logsButton);

        var header = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(12, 12, 12, 0),
        };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Controls.Add(buttons);
        header.Controls.Add(_summaryLabel);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(12, 4, 12, 4) };
        footer.Controls.Add(_statusLabel);

        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 4) };
        gridHost.Controls.Add(_grid);

        Controls.Add(gridHost);
        Controls.Add(footer);
        Controls.Add(header);

        _analyzeButton.Click += async (_, _) => await AnalyzeAsync();
        _applyButton.Click += async (_, _) => await ApplyAsync();
        _logsButton.Click += (_, _) => OpenLogs();
    }

    private async Task AnalyzeAsync()
    {
        SetBusy(true, "Analisando...");
        try
        {
            _lastScan = await Task.Run(Scan);
            ShowScan(_lastScan);
            _statusLabel.Text = "Análise concluída. Nada foi alterado.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Erro na análise: {ex.Message}";
        }
        finally
        {
            SetBusy(false, _statusLabel.Text);
        }
    }

    private async Task ApplyAsync()
    {
        // Reanalisa na hora: a lista confirmada é a lista atual, não uma velha.
        SetBusy(true, "Reanalisando antes de enviar...");
        ScanResult scan;
        try
        {
            scan = await Task.Run(Scan);
        }
        catch (Exception ex)
        {
            SetBusy(false, $"Erro na análise: {ex.Message}");
            return;
        }
        _lastScan = scan;
        ShowScan(scan);
        SetBusy(false, "");

        if (scan.Candidates.Count == 0)
        {
            MessageBox.Show(this, "Nada elegível pra enviar pra Lixeira.", "LimpadorTurbo",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (Deleter.IsRunningAsAdmin())
        {
            MessageBox.Show(this,
                "O LimpadorTurbo se recusa a limpar como administrador.\nFeche e abra normalmente, sem \"Executar como administrador\".",
                "LimpadorTurbo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        DialogResult confirm = MessageBox.Show(this,
            $"Enviar {scan.Candidates.Count} arquivo(s) ({FormatBytes(scan.TotalBytes)}) pra Lixeira?\n\n" +
            "Eles vão pra Lixeira do Windows, não é exclusão permanente.\n" +
            "O espaço só é liberado ao esvaziar a Lixeira.",
            "Confirmar limpeza",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes)
        {
            _statusLabel.Text = "Cancelado. Nada foi alterado.";
            return;
        }

        string logPath = Path.Combine(LogDirectory(), $"limpador-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        SetBusy(true, "Enviando pra Lixeira...");
        try
        {
            ApplyResult result = await Task.Run(() =>
            {
                var guard = new PathGuard(Targets.GetDefaultRoots());
                var deleter = new Deleter(guard, new WindowsRecycleBin(), new WindowsRecyclePolicy(), manifest: DeletionManifest.CreateDefault());
                return deleter.Apply(scan.Candidates, logPath, DateTime.UtcNow);
            });

            if (result.Refused)
            {
                MessageBox.Show(this, result.RefusalReason, "LimpadorTurbo",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _statusLabel.Text = "Recusado. Nada foi alterado.";
                return;
            }

            int skipped = result.Outcomes.Count(o => !o.Recycled);
            _statusLabel.Text =
                $"Enviados pra Lixeira: {result.RecycledCount} arquivo(s), {FormatBytes(result.RecycledBytes)}" +
                (skipped > 0 ? $" · pulados: {skipped} (detalhes no log)" : "") +
                $" · Log: {logPath}";
            _applyButton.Enabled = false;
            await AnalyzeAsync();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Erro ao enviar pra Lixeira: {ex.Message}";
        }
        finally
        {
            SetBusy(false, _statusLabel.Text);
        }
    }

    private static ScanResult Scan()
    {
        IReadOnlyList<TargetRoot> roots = Targets.GetDefaultRoots();
        if (roots.Count == 0)
            throw new InvalidOperationException("não foi possível resolver LocalApplicationData; recusando tudo.");
        return new Scanner(new PathGuard(roots)).Scan(DateTime.UtcNow);
    }

    private void ShowScan(ScanResult scan)
    {
        _grid.Rows.Clear();
        foreach (ScanCandidate candidate in scan.Candidates.OrderByDescending(c => c.SizeBytes))
        {
            _grid.Rows.Add(
                FormatBytes(candidate.SizeBytes),
                candidate.MostRecentUtc.ToLocalTime().ToString("yyyy-MM-dd"),
                candidate.FullPath);
        }

        string groups = string.Join(" · ", scan.Candidates
            .GroupBy(c => c.TargetName).OrderBy(g => g.Key)
            .Select(g => $"{g.Key}: {g.Count()} arquivo(s), {FormatBytes(g.Sum(c => c.SizeBytes))}"));
        _summaryLabel.Text = scan.Candidates.Count == 0
            ? "Nada elegível: nenhum arquivo com mais de 7 dias nos alvos."
            : $"Elegível: {scan.Candidates.Count} arquivo(s), {FormatBytes(scan.TotalBytes)}" +
              (groups.Length > 0 ? $"  ({groups})" : "") +
              (scan.Skipped.Count > 0 ? $"  ·  pulados por segurança: {scan.Skipped.Count}" : "");
        _applyButton.Enabled = scan.Candidates.Count > 0;
    }

    private void SetBusy(bool busy, string status)
    {
        _analyzeButton.Enabled = !busy;
        _logsButton.Enabled = !busy;
        _applyButton.Enabled = !busy && _lastScan is { Candidates.Count: > 0 };
        UseWaitCursor = busy;
        if (status.Length > 0)
            _statusLabel.Text = status;
    }

    private static string LogDirectory()
    {
        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return Path.Combine(localAppData, "LimpadorTurbo", "logs");
    }

    private void OpenLogs()
    {
        string dir = LogDirectory();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
    }
}
