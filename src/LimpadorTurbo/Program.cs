using LimpadorTurbo;

const string AppVersion = "0.2.0";

// Sem argumentos (ex.: duplo clique no .exe): roda o dry-run e pausa no fim,
// senão a janela abre e fecha num piscar sem dar tempo de ler.
bool launchedWithoutArgs = args.Length == 0;

if (args.Length == 1 && args[0] == "--help")
{
    ShowUsage();
    return 0;
}

if (args.Length == 1 && args[0] == "--version")
{
    Console.WriteLine($"LimpadorTurbo v{AppVersion}");
    return 0;
}

bool isClean = launchedWithoutArgs || (args.Length >= 1 && args[0] == "clean");
bool apply = args.Length == 2 && args[1] == "--apply";
if (!isClean || args.Length > 2 || (args.Length == 2 && !apply))
{
    Console.Error.WriteLine($"Erro: argumento desconhecido ou combinação inválida: {string.Join(" ", args)}");
    Console.Error.WriteLine("Use 'LimpadorTurbo --help' para consultar os comandos.");
    return 2;
}

IReadOnlyList<TargetRoot> roots = Targets.GetDefaultRoots();
if (roots.Count == 0)
{
    Console.Error.WriteLine("Erro: não foi possível resolver LocalApplicationData; recusando tudo.");
    return 1;
}

var guard = new PathGuard(roots);
var scanner = new Scanner(guard);
ScanResult scan = scanner.Scan(DateTime.UtcNow);
PrintReport(scan, apply);

if (!apply)
{
    Console.WriteLine();
    Console.WriteLine("Dry-run: nada foi alterado. Para enviar pra Lixeira: LimpadorTurbo clean --apply");
    if (launchedWithoutArgs)
        PauseBeforeClose();
    return 0;
}

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Erro: --apply só roda no Windows (Lixeira via IFileOperation). Nada foi alterado.");
    return 1;
}
if (Deleter.IsRunningAsAdmin())
{
    Console.Error.WriteLine("Erro: --apply se recusa a rodar como administrador. Nada foi alterado.");
    return 1;
}
if (scan.Candidates.Count == 0)
{
    Console.WriteLine("Nada elegível pra enviar pra Lixeira.");
    return 0;
}

Console.WriteLine();
Console.Write($"Digite SIM para enviar os {scan.Candidates.Count} arquivo(s) acima pra Lixeira: ");
string? confirmation = Console.ReadLine();
if (confirmation != "SIM")
{
    Console.WriteLine("Cancelado. Nada foi alterado.");
    return 0;
}

string localAppData = Environment.GetFolderPath(
    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
string logPath = Path.Combine(localAppData, "LimpadorTurbo", "logs",
    $"limpador-{DateTime.Now:yyyyMMdd-HHmmss}.log");

var deleter = new Deleter(guard, new WindowsRecycleBin(), new WindowsRecyclePolicy(), manifest: DeletionManifest.CreateDefault());
ApplyResult result = deleter.Apply(scan.Candidates, logPath, DateTime.UtcNow);

if (result.Refused)
{
    Console.Error.WriteLine($"Erro: {result.RefusalReason}");
    return 1;
}

foreach (DeleteOutcome outcome in result.Outcomes)
    Console.WriteLine($"{(outcome.Recycled ? "LIXEIRA" : "SKIP   ")} {FormatBytes(outcome.SizeBytes),10}  {outcome.FullPath}  ({outcome.Detail})");

Console.WriteLine();
Console.WriteLine($"Enviados pra Lixeira: {result.RecycledCount} arquivo(s), {FormatBytes(result.RecycledBytes)}.");
Console.WriteLine("O espaço só é liberado ao esvaziar a Lixeira.");
Console.WriteLine("Aviso: um lote maior que a capacidade da Lixeira pode expulsar itens antigos dela de vez.");
Console.WriteLine($"Log: {logPath}");
return 0;

static void PrintReport(ScanResult scan, bool apply)
{
    Console.WriteLine(apply ? "LimpadorTurbo clean --apply" : "LimpadorTurbo clean (dry-run)");
    Console.WriteLine(@"Alvos: %LOCALAPPDATA%\Temp e %LOCALAPPDATA%\CrashDumps, arquivos com mais de 7 dias.");
    Console.WriteLine();
    foreach (var group in scan.Candidates.GroupBy(c => c.TargetName).OrderBy(g => g.Key))
        Console.WriteLine($"{group.Key}: {group.Count()} arquivo(s), {FormatBytes(group.Sum(c => c.SizeBytes))}");
    Console.WriteLine($"Total elegível: {scan.Candidates.Count} arquivo(s), {FormatBytes(scan.TotalBytes)}");
    Console.WriteLine();
    foreach (ScanCandidate candidate in scan.Candidates)
        Console.WriteLine($"  {FormatBytes(candidate.SizeBytes),10}  {candidate.MostRecentUtc:yyyy-MM-dd}  {candidate.FullPath}");
    if (scan.Skipped.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine($"Pulados por segurança ({scan.Skipped.Count}):");
        foreach (ScanSkip skip in scan.Skipped)
            Console.WriteLine($"  SKIP {skip.FullPath} ({skip.Reason})");
    }
}

static string FormatBytes(long bytes)
{
    string[] units = { "B", "KB", "MB", "GB", "TB" };
    double value = bytes;
    int unit = 0;
    while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
    return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
}

static void PauseBeforeClose()
{
    if (Console.IsInputRedirected)
        return;
    Console.WriteLine();
    Console.Write("Pressione Enter para fechar...");
    Console.ReadLine();
}

static void ShowUsage()
{
    Console.WriteLine("""
    LimpadorTurbo v0.2.0

    Uso:
      LimpadorTurbo clean           Dry-run: lista o que seria enviado pra Lixeira (padrão, não altera nada)
      LimpadorTurbo clean --apply   Lista, pede confirmação digitando SIM e envia pra Lixeira com log
      LimpadorTurbo --version
      LimpadorTurbo --help

    Alvos: %LOCALAPPDATA%\Temp e %LOCALAPPDATA%\CrashDumps, só arquivos com mais de 7 dias.
    Exclusão só pra Lixeira, nunca permanente. Não rode o --apply como administrador.
    """);
}
