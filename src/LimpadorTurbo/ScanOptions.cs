namespace LimpadorTurbo;

[Flags]
public enum ScanTargetSelection
{
    None = 0,
    Temp = 1,
    CrashDumps = 2,
    All = Temp | CrashDumps,
}

/// <summary>
/// Opções de verificação da v0.2: quais alvos, idade mínima (7/14/30 dias,
/// nunca abaixo de 7) e unidade selecionada como filtro das raízes existentes.
/// Não cria alvo novo: nome de raiz desconhecido nunca é incluído.
/// </summary>
public sealed record ScanOptions
{
    public ScanTargetSelection Targets { get; }
    public int MinimumAgeDays { get; }
    public TimeSpan MinimumAge => TimeSpan.FromDays(MinimumAgeDays);

    /// <summary>Unidade no formato canônico "C:\". Null = não filtrar por unidade.</summary>
    public string? SelectedUnit { get; }

    public ScanOptions(
        ScanTargetSelection targets = ScanTargetSelection.All,
        int minimumAgeDays = 7,
        string? selectedUnit = null)
    {
        Targets = targets;
        MinimumAgeDays = minimumAgeDays;
        SelectedUnit = NormalizeUnit(selectedUnit);
        if (!Validate(out string reason))
            throw new ArgumentException(reason);
    }

    public bool Validate(out string reason)
    {
        if (Targets == ScanTargetSelection.None || (Targets & ~ScanTargetSelection.All) != 0)
        {
            reason = "Seleção de alvos inválida.";
            return false;
        }
        if (MinimumAgeDays is not (7 or 14 or 30))
        {
            reason = "A idade mínima deve ser 7, 14 ou 30 dias.";
            return false;
        }
        if (SelectedUnit is not null && !IsCanonicalDriveRoot(SelectedUnit))
        {
            reason = @"A unidade selecionada deve estar no formato C:\.";
            return false;
        }
        reason = "";
        return true;
    }

    internal bool Includes(TargetRoot root)
    {
        ScanTargetSelection target = root.Name switch
        {
            "Temp" => ScanTargetSelection.Temp,
            "CrashDumps" => ScanTargetSelection.CrashDumps,
            _ => ScanTargetSelection.None,
        };
        if (target == ScanTargetSelection.None || (Targets & target) == 0)
            return false;
        if (SelectedUnit is null)
            return true;
        string? rootDrive = GetDriveRoot(root.FullPath);
        return rootDrive is not null &&
               string.Equals(rootDrive, SelectedUnit, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeUnit(string? unit)
    {
        if (unit is null) return null;
        if (!IsCanonicalDriveRoot(unit))
            throw new ArgumentException(@"A unidade deve estar no formato C:\.", nameof(unit));
        return char.ToUpperInvariant(unit[0]) + @":\";
    }

    private static bool IsCanonicalDriveRoot(string value) =>
        value.Length == 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\';

    private static string? GetDriveRoot(string fullPath)
    {
        if (fullPath.Length < 3 || !char.IsAsciiLetter(fullPath[0]) ||
            fullPath[1] != ':' || fullPath[2] is not ('\\' or '/'))
            return null;
        return char.ToUpperInvariant(fullPath[0]) + @":\";
    }
}

public sealed record ScanProgress(long FilesExamined, long EligibleFiles, long EligibleBytes);
