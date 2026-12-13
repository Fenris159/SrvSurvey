using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SrvSurvey.Core.Colonization;

public sealed class ColonizationBuildCatalog
{
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new() { PropertyNameCaseInsensitive = true };

    private const string ResourceName = "SrvSurvey.Core.Resources.colonization-costs2.json";
    private const string TellusAlias = "tellus";
    private const string TellusExplorationKey = "tellus_e";
    private const string TellusIndustrialKey = "tellus_i";

    private static readonly string[] ExtraOrbitalSiteBuildTypes = ["coriolis", "installation", "orbis", "outpost"];

    private readonly ColonizationBuildCost[] builds;
    private readonly FrozenDictionary<string, ColonizationBuildCost> byBuildType;
    private readonly FrozenDictionary<string, ColonizationBuildCost[]> byLayout;
    private readonly FrozenDictionary<string, ColonizationBuildCost> byNormalizedLayout;
    private readonly FrozenDictionary<string, ColonizationBuildCost> byNormalizedBuildType;
    private readonly FrozenDictionary<string, ColonizationBuildCost> byAlternate;

    public ColonizationBuildCatalog(IEnumerable<ColonizationBuildCost> builds)
    {
        ArgumentNullException.ThrowIfNull(builds);
        this.builds = builds.ToArray();
        Validate(this.builds);
        byBuildType = this.builds.ToFrozenDictionary(build => build.BuildType, StringComparer.OrdinalIgnoreCase);
        byLayout = this
            .builds.SelectMany(build => build.Layouts.Select(layout => (layout, build)))
            .GroupBy(item => item.layout, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(
                group => group.Key,
                group => group.Select(item => item.build).ToArray(),
                StringComparer.OrdinalIgnoreCase
            );
        byNormalizedLayout = this
            .builds.SelectMany(build =>
                build
                    .Layouts.Select(NormalizeSiteBuildTypeKey)
                    .Where(key => key.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(key => (Key: key, Build: build))
            )
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(group => group.Key, group => group.First().Build, StringComparer.OrdinalIgnoreCase);
        byNormalizedBuildType = this
            .builds.Select(build => (Key: NormalizeSiteBuildTypeKey(build.BuildType), Build: build))
            .Where(item => item.Key.Length > 0)
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(group => group.Key, group => group.First().Build, StringComparer.OrdinalIgnoreCase);
        byAlternate = this
            .builds.SelectMany(build =>
                build
                    .Alternates.Select(NormalizeSiteBuildTypeKey)
                    .Where(key => key.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(key => (Key: key, Build: build))
            )
            .ToFrozenDictionary(entry => entry.Key, entry => entry.Build, StringComparer.OrdinalIgnoreCase);
        SiteBuildTypes = this
            .builds.SelectMany(build => build.Layouts.Concat([build.BuildType]))
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlyList<ColonizationBuildCost> Builds => builds;

    public IReadOnlyList<string> SiteBuildTypes { get; }

    public int Count => builds.Length;

    public ColonizationBuildCost? FindByBuildType(string? buildType)
    {
        return string.IsNullOrWhiteSpace(buildType) ? null : byBuildType.GetValueOrDefault(buildType);
    }

    public bool IsOrbitalSiteBuildType(string? buildType)
    {
        return TryResolveSiteBuildType(buildType, out ColonizationBuildCost? build, out string key)
            ? build.Location == ColonizationBuildLocation.Orbital
            : ExtraOrbitalSiteBuildTypes.Contains(key, StringComparer.OrdinalIgnoreCase);
    }

    public bool TryResolveSiteBuildType(string? buildType, out ColonizationBuildCost? build)
    {
        return TryResolveSiteBuildType(buildType, out build, out _);
    }

    /// <summary>Resolves a site type and returns its normalized key, replacing a recognized alternate with its canonical layout.</summary>
    public bool TryResolveSiteBuildType(
        string? buildType,
        [NotNullWhen(true)] out ColonizationBuildCost? build,
        out string canonicalBuildType
    )
    {
        canonicalBuildType = NormalizeSiteBuildTypeKey(buildType);
        build =
            byLayout.GetValueOrDefault(canonicalBuildType)?[0]
            ?? FindByBuildType(canonicalBuildType)
            ?? byNormalizedLayout.GetValueOrDefault(canonicalBuildType)
            ?? byNormalizedBuildType.GetValueOrDefault(canonicalBuildType);
        if (build is null && byAlternate.TryGetValue(canonicalBuildType, out build))
        {
            // Raven's unsuffixed Tellus identifies the Industrial Hub's Tellus variant.
            canonicalBuildType =
                string.Equals(canonicalBuildType, TellusAlias, StringComparison.OrdinalIgnoreCase)
                && build.Layouts.Contains(TellusIndustrialKey, StringComparer.OrdinalIgnoreCase)
                    ? TellusIndustrialKey
                    : NormalizeSiteBuildTypeKey(build.BuildType);
        }

        return build is not null;
    }

    /// <summary>
    /// Resolves a site type using optional commodity requirements and maximum cargo so legacy pre-split
    /// Exploration Hub records (<c>tellus</c>) retain Exploration Hub identity while Raven Industrial aliases
    /// (<c>tellus</c>) resolve to <c>tellus_i</c>.
    /// </summary>
    public bool TryResolveSiteBuildType(
        string? buildType,
        IReadOnlyDictionary<string, int>? commodities,
        long maximumRequired,
        [NotNullWhen(true)] out ColonizationBuildCost? build,
        out string canonicalBuildType
    )
    {
        string normalized = NormalizeSiteBuildTypeKey(buildType);
        if (
            string.Equals(normalized, TellusAlias, StringComparison.OrdinalIgnoreCase)
            && TryDisambiguateLegacyTellus(commodities, maximumRequired, out build, out canonicalBuildType)
        )
        {
            return true;
        }

        return TryResolveSiteBuildType(buildType, out build, out canonicalBuildType);
    }

    public bool TryResolveProjectBuildType(
        ColonizationProject project,
        [NotNullWhen(true)] out ColonizationBuildCost? build,
        out string canonicalBuildType
    )
    {
        ArgumentNullException.ThrowIfNull(project);
        return TryResolveSiteBuildType(
            project.BuildType,
            project.Commodities,
            project.MaximumRequired,
            out build,
            out canonicalBuildType
        );
    }

    public bool TryResolveProjectBuildType(
        ColonizationProject project,
        [NotNullWhen(true)] out ColonizationBuildCost? build
    ) => TryResolveProjectBuildType(project, out build, out _);

    internal bool TryClassifyLegacyTellusCommodities(
        IReadOnlyDictionary<string, int>? commodities,
        out string canonicalBuildType
    )
    {
        canonicalBuildType = string.Empty;
        if (!TryGetLegacyTellusVariants(out ColonizationBuildCost? exploration, out ColonizationBuildCost? industrial))
        {
            return false;
        }

        if (ClassifyTellusCommodities(commodities, exploration, industrial) is { } isExploration)
        {
            canonicalBuildType = isExploration ? TellusExplorationKey : TellusIndustrialKey;
            return true;
        }

        return false;
    }

    private bool TryDisambiguateLegacyTellus(
        IReadOnlyDictionary<string, int>? commodities,
        long maximumRequired,
        [NotNullWhen(true)] out ColonizationBuildCost? build,
        out string canonicalBuildType
    )
    {
        build = null;
        canonicalBuildType = string.Empty;
        if (!TryGetLegacyTellusVariants(out ColonizationBuildCost? exploration, out ColonizationBuildCost? industrial))
        {
            return false;
        }

        if (ClassifyTellusCommodities(commodities, exploration, industrial) is { } isExploration)
        {
            build = isExploration ? exploration : industrial;
            canonicalBuildType = isExploration ? TellusExplorationKey : TellusIndustrialKey;
            return true;
        }

        if (maximumRequired == exploration.TotalCargo && maximumRequired != industrial.TotalCargo)
        {
            build = exploration;
            canonicalBuildType = TellusExplorationKey;
            return true;
        }

        return false;
    }

    private bool TryGetLegacyTellusVariants(
        [NotNullWhen(true)] out ColonizationBuildCost? exploration,
        [NotNullWhen(true)] out ColonizationBuildCost? industrial
    )
    {
        exploration = null;
        industrial = null;
        if (
            byLayout.ContainsKey(TellusAlias)
            || byBuildType.ContainsKey(TellusAlias)
            || !byAlternate.TryGetValue(TellusAlias, out industrial)
            || !industrial.Layouts.Contains(TellusIndustrialKey, StringComparer.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        exploration = byLayout.GetValueOrDefault(TellusExplorationKey)?[0] ?? FindByBuildType(TellusExplorationKey);
        return exploration is not null && !ReferenceEquals(exploration, industrial);
    }

    private static bool? ClassifyTellusCommodities(
        IReadOnlyDictionary<string, int>? commodities,
        ColonizationBuildCost exploration,
        ColonizationBuildCost industrial
    )
    {
        Dictionary<string, int> normalized = NormalizeTellusCommodities(commodities);
        if (normalized.Count == 0)
        {
            return null;
        }

        Dictionary<string, int> explorationCosts = NormalizeTellusCommodities(exploration.CommodityCosts);
        Dictionary<string, int> industrialCosts = NormalizeTellusCommodities(industrial.CommodityCosts);
        string[] explorationOnly = explorationCosts.Keys.Where(key => !industrialCosts.ContainsKey(key)).ToArray();
        string[] industrialOnly = industrialCosts.Keys.Where(key => !explorationCosts.ContainsKey(key)).ToArray();

        bool positiveExplorationOnly = explorationOnly.Any(normalized.ContainsKey);
        bool positiveIndustrialOnly = industrialOnly.Any(normalized.ContainsKey);
        if (positiveExplorationOnly != positiveIndustrialOnly)
        {
            return positiveExplorationOnly;
        }

        return ClassifyTellusSharedAmounts(normalized, explorationCosts, industrialCosts);
    }

    private static bool? ClassifyTellusSharedAmounts(
        Dictionary<string, int> normalized,
        Dictionary<string, int> explorationCosts,
        Dictionary<string, int> industrialCosts
    )
    {
        bool exceedsIndustrialOnly = false;
        bool exceedsExplorationOnly = false;
        foreach (KeyValuePair<string, int> entry in normalized)
        {
            if (
                !explorationCosts.TryGetValue(entry.Key, out int explorationCost)
                || !industrialCosts.TryGetValue(entry.Key, out int industrialCost)
            )
            {
                continue;
            }

            if (entry.Value > industrialCost * 1.25 && entry.Value <= explorationCost * 1.25)
            {
                exceedsIndustrialOnly = true;
            }

            if (entry.Value > explorationCost * 1.25 && entry.Value <= industrialCost * 1.25)
            {
                exceedsExplorationOnly = true;
            }
        }

        return exceedsIndustrialOnly != exceedsExplorationOnly ? exceedsIndustrialOnly : null;
    }

    private static Dictionary<string, int> NormalizeTellusCommodities(IReadOnlyDictionary<string, int>? commodities)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (commodities is null)
        {
            return result;
        }

        foreach (KeyValuePair<string, int> pair in commodities.Where(pair => pair.Value > 0))
        {
            string key = ColonizationCarrierInventory.CommodityKey(pair.Key);
            if (key.Length == 0)
            {
                continue;
            }

            result[key] = result.TryGetValue(key, out int existing) ? Math.Max(existing, pair.Value) : pair.Value;
        }

        return result;
    }

    public static string NormalizeSiteBuildTypeKey(string? buildType)
    {
        if (string.IsNullOrWhiteSpace(buildType))
        {
            return string.Empty;
        }

        string key = buildType.Replace(" (primary)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        key = key.TrimEnd('?').Trim();
        return key.Length == 0 ? string.Empty : key.Replace(' ', '_');
    }

    public static bool IsProvisionalSiteBuildType(string? buildType)
    {
        if (string.IsNullOrWhiteSpace(buildType))
        {
            return false;
        }

        string trimmed = buildType.Trim();
        return trimmed.EndsWith('?') || trimmed.EndsWith(" (primary)", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<ColonizationBuildCost> FindByLayout(string? layout)
    {
        return string.IsNullOrWhiteSpace(layout) ? [] : byLayout.GetValueOrDefault(layout) ?? [];
    }

    public IReadOnlyList<ColonizationBuildCost> ForLocation(ColonizationBuildLocation location)
    {
        return builds
            .Where(build => build.Location == location)
            .OrderBy(build => build.Tier)
            .ThenBy(build => build.DisplayName)
            .ToArray();
    }

    private static readonly Lazy<ColonizationBuildCatalog> EmbeddedCatalog = new(LoadEmbeddedUncached);

    public static ColonizationBuildCatalog LoadEmbedded() => EmbeddedCatalog.Value;

    private static ColonizationBuildCatalog LoadEmbeddedUncached()
    {
        Assembly assembly = typeof(ColonizationBuildCatalog).Assembly;
        using Stream stream =
            assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");
        return Load(stream);
    }

    public static ColonizationBuildCatalog Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            BuildCostRow[] rows =
                JsonSerializer.Deserialize<BuildCostRow[]>(stream, CaseInsensitiveJson)
                ?? throw new InvalidDataException("The colonisation build catalog is empty.");
            return new ColonizationBuildCatalog(rows.Select(ToBuildCost));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The colonisation build catalog is not valid JSON.", exception);
        }
    }

    private static ColonizationBuildCost ToBuildCost(BuildCostRow row)
    {
        if (
            !Enum.TryParse<ColonizationBuildLocation>(
                row.Location,
                ignoreCase: true,
                out ColonizationBuildLocation location
            )
        )
        {
            throw new InvalidDataException($"Unknown colonisation build location '{row.Location}'.");
        }

        return new ColonizationBuildCost(
            row.BuildType ?? string.Empty,
            row.Category ?? string.Empty,
            row.Tier,
            location,
            row.DisplayName ?? string.Empty,
            row.Layouts ?? [],
            row.Cargo ?? []
        )
        {
            Alternates = row.Alternates ?? [],
        };
    }

    private static void Validate(ColonizationBuildCost[] candidateBuilds)
    {
        if (candidateBuilds.Length == 0)
        {
            throw new InvalidDataException("The colonisation build catalog has no entries.");
        }

        IGrouping<string, ColonizationBuildCost>? duplicateBuildType = candidateBuilds
            .GroupBy(build => build.BuildType, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateBuildType is not null)
        {
            throw new InvalidDataException($"Duplicate colonisation build type '{duplicateBuildType.Key}'.");
        }

        IGrouping<string, ColonizationBuildCost>? duplicateAlternate = candidateBuilds
            .SelectMany(build =>
                build
                    .Alternates.Select(NormalizeSiteBuildTypeKey)
                    .Where(key => key.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(key => (Key: key, Build: build))
            )
            .GroupBy(entry => entry.Key, entry => entry.Build, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateAlternate is not null)
        {
            throw new InvalidDataException($"Duplicate colonisation build alternate '{duplicateAlternate.Key}'.");
        }

        foreach (ColonizationBuildCost build in candidateBuilds)
        {
            if (
                string.IsNullOrWhiteSpace(build.BuildType)
                || string.IsNullOrWhiteSpace(build.Category)
                || string.IsNullOrWhiteSpace(build.DisplayName)
                || build.Tier <= 0
                || build.Layouts.Count == 0
                || build.Layouts.Any(string.IsNullOrWhiteSpace)
                || build.CommodityCosts.Count == 0
                || build.CommodityCosts.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value < 0)
            )
            {
                throw new InvalidDataException($"Colonisation build type '{build.BuildType}' is incomplete.");
            }
        }
    }

    private sealed record BuildCostRow(
        [property: JsonPropertyName("buildType")] string? BuildType,
        [property: JsonPropertyName("category")] string? Category,
        [property: JsonPropertyName("tier")] int Tier,
        [property: JsonPropertyName("location")] string? Location,
        [property: JsonPropertyName("displayName")] string? DisplayName,
        [property: JsonPropertyName("layouts")] string[]? Layouts,
        [property: JsonPropertyName("cargo")] Dictionary<string, int>? Cargo,
        [property: JsonPropertyName("alternates")] string[]? Alternates
    );
}

public sealed record ColonizationBuildCost(
    string BuildType,
    string Category,
    int Tier,
    ColonizationBuildLocation Location,
    string DisplayName,
    IReadOnlyList<string> Layouts,
    IReadOnlyDictionary<string, int> CommodityCosts
)
{
    public IReadOnlyList<string> Alternates { get; init; } = [];

    public long TotalCargo => CommodityCosts.Values.Sum(value => (long)value);
}

public enum ColonizationBuildLocation
{
    Orbital,
    Surface,
}
