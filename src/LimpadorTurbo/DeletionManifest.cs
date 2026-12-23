using System.Text;
using System.Text.Json;

namespace LimpadorTurbo;

public sealed record DeletionManifestEntry(
    string Id,
    string OriginalPath,
    long SizeBytes,
    DateTime DeletedAtUtc,
    string? RecycleReference);

/// <summary>
/// Histórico do que o app excluiu, em JSON Lines append-only.
/// Eventos: Pending (intenção, gravado ANTES de reciclar), Deleted (confirmado),
/// DeleteFailed, Restored. Lista ativa = Deleted ainda não restaurado.
/// Última linha sem \n é tratada como truncada por crash e ignorada;
/// linha completa inválida é erro, nunca descarte silencioso.
/// </summary>
public sealed class DeletionManifest
{
    private static readonly object FileLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    public string FilePath => _filePath;

    public DeletionManifest(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("O caminho do manifesto é obrigatório.", nameof(filePath));
        _filePath = Path.GetFullPath(filePath);
        string? directory = Path.GetDirectoryName(_filePath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("O manifesto precisa de um diretório pai válido.", nameof(filePath));
        Directory.CreateDirectory(directory);
    }

    /// <summary>Caminho padrão: %LOCALAPPDATA%\LimpadorTurbo\deletions.jsonl.</summary>
    public static DeletionManifest CreateDefault()
    {
        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("LocalApplicationData indisponível.");
        return new DeletionManifest(Path.Combine(localAppData, "LimpadorTurbo", "deletions.jsonl"));
    }

    /// <summary>Testa escrita sem adicionar evento artificial. Fail-closed: chamou, falhou, não apaga.</summary>
    public void EnsureWritable()
    {
        lock (FileLock)
        {
            using var stream = new FileStream(_filePath, FileMode.OpenOrCreate,
                FileAccess.Write, FileShare.Read, bufferSize: 1, options: FileOptions.WriteThrough);
            stream.Flush(flushToDisk: true);
        }
    }

    /// <summary>Registra a intenção antes de chamar a Lixeira. Se falhar, o chamador não exclui.</summary>
    public string BeginDeletion(string originalPath, long sizeBytes, DateTime deletedAtUtc)
    {
        ValidateDeletionData(originalPath, sizeBytes, deletedAtUtc);
        string id = Guid.NewGuid().ToString("N");
        AppendEvent(new ManifestEvent
        {
            EventType = "Pending", Id = id, OriginalPath = originalPath,
            SizeBytes = sizeBytes, DeletedAtUtc = deletedAtUtc, EventAtUtc = DateTime.UtcNow,
        });
        return id;
    }

    public void CommitDeletion(string id, string? recycleReference)
    {
        ValidateId(id);
        AppendEvent(new ManifestEvent
        {
            EventType = "Deleted", Id = id,
            RecycleReference = recycleReference, EventAtUtc = DateTime.UtcNow,
        });
    }

    public void MarkDeletionFailed(string id)
    {
        ValidateId(id);
        AppendEvent(new ManifestEvent { EventType = "DeleteFailed", Id = id, EventAtUtc = DateTime.UtcNow });
    }

    /// <summary>Exclusão confirmada em uma linha. O Deleter prefere Begin+Commit; isto é pra testes/importação.</summary>
    public string RecordDeletion(string originalPath, long sizeBytes, DateTime deletedAtUtc,
        string? recycleReference = null)
    {
        ValidateDeletionData(originalPath, sizeBytes, deletedAtUtc);
        string id = Guid.NewGuid().ToString("N");
        AppendEvent(new ManifestEvent
        {
            EventType = "Deleted", Id = id, OriginalPath = originalPath, SizeBytes = sizeBytes,
            DeletedAtUtc = deletedAtUtc, RecycleReference = recycleReference, EventAtUtc = DateTime.UtcNow,
        });
        return id;
    }

    public void MarkRestored(string id, DateTime restoredAtUtc)
    {
        ValidateId(id);
        if (restoredAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("A data precisa estar em UTC.", nameof(restoredAtUtc));
        lock (FileLock)
        {
            if (!ReadActiveItemsUnsafe().Any(item => item.Id == id))
                throw new InvalidOperationException("O item não existe na lista ativa do manifesto.");
            AppendEventUnsafe(new ManifestEvent { EventType = "Restored", Id = id, EventAtUtc = restoredAtUtc });
        }
    }

    public IReadOnlyList<DeletionManifestEntry> GetActiveItems()
    {
        lock (FileLock)
            return ReadActiveItemsUnsafe().OrderBy(item => item.DeletedAtUtc).ToArray();
    }

    private IReadOnlyList<DeletionManifestEntry> ReadActiveItemsUnsafe()
    {
        if (!File.Exists(_filePath))
            return Array.Empty<DeletionManifestEntry>();

        byte[] bytes = File.ReadAllBytes(_filePath);
        int lastNewline = Array.LastIndexOf(bytes, (byte)'\n');
        if (lastNewline < 0)
            return Array.Empty<DeletionManifestEntry>();

        string completeText = Encoding.UTF8.GetString(bytes, 0, lastNewline + 1);
        var pending = new Dictionary<string, DeletionManifestEntry>(StringComparer.Ordinal);
        var active = new Dictionary<string, DeletionManifestEntry>(StringComparer.Ordinal);

        int lineNumber = 0;
        foreach (string rawLine in completeText.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.TrimEnd('\r');
            if (lineNumber == 1) line = line.TrimStart('\uFEFF');
            if (line.Length == 0) continue;

            ManifestEvent? ev;
            try { ev = JsonSerializer.Deserialize<ManifestEvent>(line, JsonOptions); }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Linha {lineNumber} do manifesto contém JSON inválido.", ex);
            }
            if (ev is null || string.IsNullOrWhiteSpace(ev.EventType) || string.IsNullOrWhiteSpace(ev.Id))
                throw new InvalidDataException($"Linha {lineNumber} do manifesto está inválida.");

            switch (ev.EventType)
            {
                case "Pending":
                    pending[ev.Id] = ValidateEntry(ev, lineNumber);
                    break;
                case "Deleted":
                    if (ev.OriginalPath is not null && ev.SizeBytes.HasValue && ev.DeletedAtUtc.HasValue)
                        active[ev.Id] = ValidateEntry(ev, lineNumber);
                    else if (pending.TryGetValue(ev.Id, out DeletionManifestEntry? p))
                        active[ev.Id] = p with { RecycleReference = ev.RecycleReference };
                    else
                        throw new InvalidDataException($"Evento Deleted sem Pending correspondente: {ev.Id}.");
                    pending.Remove(ev.Id);
                    break;
                case "DeleteFailed":
                case "Restored":
                    pending.Remove(ev.Id);
                    active.Remove(ev.Id);
                    break;
                default:
                    throw new InvalidDataException(
                        $"Tipo de evento desconhecido na linha {lineNumber}: {ev.EventType}.");
            }
        }
        return active.Values.ToArray();
    }

    private static DeletionManifestEntry ValidateEntry(ManifestEvent ev, int lineNumber)
    {
        if (string.IsNullOrWhiteSpace(ev.OriginalPath) || !ev.SizeBytes.HasValue ||
            ev.SizeBytes.Value < 0 || !ev.DeletedAtUtc.HasValue ||
            ev.DeletedAtUtc.Value.Kind != DateTimeKind.Utc)
            throw new InvalidDataException($"Evento inválido na linha {lineNumber}.");
        return new DeletionManifestEntry(ev.Id!, ev.OriginalPath, ev.SizeBytes.Value,
            ev.DeletedAtUtc.Value, ev.RecycleReference);
    }

    private void AppendEvent(ManifestEvent ev)
    {
        lock (FileLock) AppendEventUnsafe(ev);
    }

    private void AppendEventUnsafe(ManifestEvent ev)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(ev, JsonOptions);
        byte[] line = new byte[json.Length + 1];
        Buffer.BlockCopy(json, 0, line, 0, json.Length);
        line[^1] = (byte)'\n';

        using var stream = new FileStream(_filePath, FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.Read, bufferSize: 4096, options: FileOptions.WriteThrough);

        // Fragmento final sem \n = escrita interrompida por crash. Descarta o
        // fragmento antes de anexar, senão ele cola no evento novo e corrompe a linha.
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
            {
                byte[] existing = new byte[stream.Length];
                stream.Seek(0, SeekOrigin.Begin);
                stream.ReadExactly(existing);
                int lastNewline = Array.LastIndexOf(existing, (byte)'\n');
                stream.SetLength(lastNewline + 1);
            }
        }
        stream.Seek(0, SeekOrigin.End);
        stream.Write(line, 0, line.Length);
        stream.Flush(flushToDisk: true);
    }

    private static void ValidateDeletionData(string originalPath, long sizeBytes, DateTime deletedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(originalPath) || !Path.IsPathRooted(originalPath))
            throw new ArgumentException("O caminho original precisa ser absoluto.", nameof(originalPath));
        if (sizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes));
        if (deletedAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("A data precisa estar em UTC.", nameof(deletedAtUtc));
    }

    private static void ValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("O ID do manifesto é obrigatório.", nameof(id));
    }

    private sealed class ManifestEvent
    {
        public string EventType { get; set; } = "";
        public string? Id { get; set; }
        public string? OriginalPath { get; set; }
        public long? SizeBytes { get; set; }
        public DateTime? DeletedAtUtc { get; set; }
        public string? RecycleReference { get; set; }
        public DateTime? EventAtUtc { get; set; }
    }
}
