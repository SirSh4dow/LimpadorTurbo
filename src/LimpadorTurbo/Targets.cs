namespace LimpadorTurbo;

/// <summary>Raiz permitida de limpeza. Raízes injetáveis só existem para testes/harness; a CLI usa <see cref="Targets.GetDefaultRoots"/>.</summary>
public sealed record TargetRoot(string Name, string FullPath);

public static class Targets
{
    public static readonly TimeSpan MinAge = TimeSpan.FromDays(7);

    /// <summary>
    /// Monta as raízes a partir de LocalApplicationData na execução.
    /// Nunca usa a variável TEMP nem caminho pré-resolvido. Raiz vazia/inesperada = lista vazia (recusa tudo).
    /// </summary>
    public static IReadOnlyList<TargetRoot> GetDefaultRoots()
    {
        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        if (string.IsNullOrWhiteSpace(localAppData) || !Path.IsPathFullyQualified(localAppData))
            return Array.Empty<TargetRoot>();

        string basePath = Path.GetFullPath(localAppData);
        return new[]
        {
            new TargetRoot("Temp", Path.Combine(basePath, "Temp")),
            new TargetRoot("CrashDumps", Path.Combine(basePath, "CrashDumps")),
        };
    }

    /// <summary>Idade pela data mais recente entre criação e modificação; datas futuras nunca são elegíveis.</summary>
    public static bool IsOldEnough(DateTime creationTimeUtc, DateTime lastWriteTimeUtc, DateTime nowUtc)
    {
        DateTime mostRecent = creationTimeUtc > lastWriteTimeUtc ? creationTimeUtc : lastWriteTimeUtc;
        return mostRecent < nowUtc - MinAge;
    }
}
