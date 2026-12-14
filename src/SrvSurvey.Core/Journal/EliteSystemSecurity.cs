namespace SrvSurvey.Core.Journal;

public static class EliteSystemSecurity
{
    public const string High = "High";
    public const string Medium = "Medium";
    public const string Low = "Low";
    public const string UnPoliced = "Un-Policed";
    public const string LowCriminal = "Low Criminal";
    public const string MediumCriminal = "Medium Criminal";
    public const string HighCriminal = "High Criminal";
    public const string CriminalGovernment = "Criminal";

    private const string AnyOption = "Any";
    private const string LegacyAnarchy = "Anarchy";
    private const string Lawless = "Lawless";
    private const string LowCriminalToken = "$GALAXY_MAP_SECURITY_low_criminal;";
    private const string MediumCriminalToken = "$GALAXY_MAP_SECURITY_medium_criminal;";
    private const string HighCriminalToken = "$GALAXY_MAP_SECURITY_high_criminal;";
    private const string AnarchyGovernmentToken = "$government_Anarchy;";

    private static readonly Dictionary<string, string> SecurityDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["$SYSTEM_SECURITY_high;"] = High,
        [High] = High,
        ["High Security"] = High,
        ["$SYSTEM_SECURITY_medium;"] = Medium,
        [Medium] = Medium,
        ["Medium Security"] = Medium,
        ["$SYSTEM_SECURITY_low;"] = Low,
        [Low] = Low,
        ["Low Security"] = Low,
        ["$GAlAXY_MAP_INFO_state_anarchy;"] = UnPoliced,
        ["$GALAXY_MAP_INFO_state_lawless;"] = UnPoliced,
        [UnPoliced] = UnPoliced,
        ["Unpoliced"] = UnPoliced,
        [LegacyAnarchy] = UnPoliced,
        [Lawless] = UnPoliced,
        ["None"] = UnPoliced,
        [LowCriminalToken] = LowCriminal,
        [LowCriminal] = LowCriminal,
        [MediumCriminalToken] = MediumCriminal,
        [MediumCriminal] = MediumCriminal,
        [HighCriminalToken] = HighCriminal,
        [HighCriminal] = HighCriminal,
    };

    private static readonly Dictionary<string, IReadOnlyList<string>> SpanshSecurityFilters = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [High] = [High],
        [Medium] = [Medium],
        [Low] = [Low],
        [UnPoliced] = [LegacyAnarchy, UnPoliced, Lawless],
        [LowCriminal] = [LowCriminal, LowCriminalToken],
        [MediumCriminal] = [MediumCriminal, MediumCriminalToken],
        [HighCriminal] = [HighCriminal, HighCriminalToken],
    };

    private static readonly HashSet<string> CriminalGovernmentAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        AnarchyGovernmentToken,
        LegacyAnarchy,
        CriminalGovernment,
    };

    private static readonly IReadOnlyList<string> CriminalGovernmentFilters = [LegacyAnarchy, CriminalGovernment];

    public static IReadOnlyList<string> DisplayNames { get; } =
    [High, Medium, Low, UnPoliced, LowCriminal, MediumCriminal, HighCriminal];

    public static IReadOnlyList<string> FilterOptions { get; } =
    [AnyOption, High, Medium, Low, UnPoliced, LowCriminal, MediumCriminal, HighCriminal];

    public static string NormalizeDisplay(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        string trimmed = value.Trim();
        return SecurityDisplayNames.TryGetValue(trimmed, out string? normalized) ? normalized : trimmed;
    }

    public static bool Matches(string? expected, string? actual) =>
        NormalizeDisplay(expected).Equals(NormalizeDisplay(actual), StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> GetSpanshFilterValues(string? value)
    {
        string normalized = NormalizeDisplay(value);
        if (normalized.Length == 0 || normalized.Equals(AnyOption, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        return SpanshSecurityFilters.TryGetValue(normalized, out IReadOnlyList<string>? values) ? values : [normalized];
    }

    public static bool IsCriminalGovernment(string? value) =>
        !string.IsNullOrWhiteSpace(value) && CriminalGovernmentAliases.Contains(value.Trim());

    public static string NormalizeGovernmentDisplay(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        string trimmed = value.Trim();
        return CriminalGovernmentAliases.Contains(trimmed) ? CriminalGovernment : trimmed;
    }

    public static bool MatchesGovernment(string? expected, string? actual) =>
        NormalizeGovernmentDisplay(expected)
            .Equals(NormalizeGovernmentDisplay(actual), StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> GetSpanshGovernmentFilterValues(string? value)
    {
        string normalized = NormalizeGovernmentDisplay(value);
        if (normalized.Length == 0 || normalized.Equals(AnyOption, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        return normalized.Equals(CriminalGovernment, StringComparison.OrdinalIgnoreCase)
            ? CriminalGovernmentFilters
            : [normalized];
    }
}
