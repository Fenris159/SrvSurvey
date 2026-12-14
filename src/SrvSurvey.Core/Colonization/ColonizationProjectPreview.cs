using System.Globalization;
using System.Text.Json;

namespace SrvSurvey.Core.Colonization;

/// <summary>One public Raven response set; absent optional sections represent unknown data rather than zero cargo.</summary>
public sealed record ColonizationProjectPreviewData(
    ColonizationProject Project,
    Dictionary<string, Dictionary<string, int>>? CarrierCargo,
    ColonizationProjectStatistics? Statistics
);

/// <summary>Raven's delivery totals and hourly commander contributions.</summary>
public sealed record ColonizationProjectStatistics
{
    public long TotalCargo { get; init; }
    public long TotalDeliveries { get; init; }
    public DateTimeOffset? Start { get; init; }
    public DateTimeOffset? End { get; init; }
    public Dictionary<string, long> Cmdrs { get; init; } = [];
    public List<ColonizationDeliveryBucket> Stats { get; init; } = [];
}

/// <summary>Contributions grouped into the hourly buckets returned by Raven.</summary>
public sealed record ColonizationDeliveryBucket
{
    public DateTimeOffset Time { get; init; }
    public Dictionary<string, long> Cmdrs { get; init; } = [];
    public long Total => Cmdrs.Values.Sum(value => Math.Max(0, value));
}

/// <summary>Static build effects from Raven's reference catalog, including tier points and prerequisites.</summary>
public sealed record ColonizationBuildEffects
{
    public string Name { get; init; } = string.Empty;
    public string[] Layouts { get; init; } = [];
    public int? Score { get; init; }
    public string Pads { get; init; } = string.Empty;
    public Dictionary<string, int[]> LandingPads { get; init; } = [];
    public string Economy { get; init; } = string.Empty;
    public Dictionary<string, int> Effects { get; init; } = [];
    public int NeedsTier { get; init; }
    public int NeedsCount { get; init; }
    public int GivesTier { get; init; }
    public int GivesCount { get; init; }
    public string Prerequisite { get; init; } = string.Empty;
    public string[] Unlocks { get; init; } = [];
    public double AverageHaul { get; init; }
}

/// <summary>A linked carrier and its normalized, nonduplicated public cargo.</summary>
public sealed record ColonizationPreviewCarrier(
    long MarketId,
    string Name,
    string DisplayName,
    IReadOnlyDictionary<string, int>? Cargo
)
{
    public string Label => $"{DisplayName} ({Name})";
    public long? TotalCargo => Cargo?.Values.Sum(value => (long)value);
}

/// <summary>A Raven commodity table row with signed carrier surplus or shortage.</summary>
public sealed record ColonizationPreviewCommodity(
    string Key,
    string Name,
    string Category,
    long Need,
    IReadOnlyList<int?> CarrierQuantities
)
{
    public long? CarrierDifference =>
        CarrierQuantities.Any(value => value is null)
            ? null
            : CarrierQuantities.Sum(value => (long)value!.Value) - Need;
}

/// <summary>Calculates independent build report snapshots without applying primary or Show selection filters.</summary>
public sealed partial class ColonizationProjectPreview
{
    public const int LargeShipCapacity = 794;
    public const int MediumShipCapacity = 400;
    private static readonly IReadOnlyDictionary<string, ColonizationCommodityMetadata> CommodityNames =
        ColonizationCommodityNames.Entries;
    private static readonly Dictionary<string, ColonizationBuildEffects> BuildEffectsByLayout =
        LoadBuildEffectsByLayout();
    private static readonly ColonizationBuildCatalog BuildCatalog = ColonizationBuildCatalog.LoadEmbedded();

    private IReadOnlyDictionary<string, HashSet<string>>? commanders;

    /// <summary>Copies carrier cargo and calculates per-commodity coverage without double counting Raven's spaced aliases.</summary>
    public ColonizationProjectPreview(ColonizationProjectPreviewData data, DateTimeOffset fetchedAt)
    {
        ArgumentNullException.ThrowIfNull(data);
        Project = data.Project;
        Projects = [Project];
        MaximumRequired = Math.Max(0, Project.MaximumRequired);
        Statistics = data.Statistics;
        FetchedAt = fetchedAt;
        Effects = ResolveEffects(Project);
        Carriers = Project
            .LinkedFleetCarriers.DistinctBy(carrier => carrier.MarketId)
            .Select(carrier => new ColonizationPreviewCarrier(
                carrier.MarketId,
                carrier.Name,
                carrier.DisplayName,
                data.CarrierCargo?.GetValueOrDefault(carrier.MarketId.ToString(CultureInfo.InvariantCulture))
                    is { } cargo
                    ? Normalize(cargo)
                    : null
            ))
            .ToArray();
        var needs = Normalize(Project.Commodities).ToDictionary(pair => pair.Key, pair => (long)pair.Value);
        Rows = CreateRows(needs, Carriers);
        Remaining = Rows.Sum(row => row.Need);
        CarrierDeficit = CalculateDeficit(Rows, Carriers);
        Delivered = Math.Clamp(MaximumRequired - Remaining, 0, MaximumRequired);
    }

    /// <summary>Aligns normalized requirements and unique carrier stock into one consistent cargo table.</summary>
    private static ColonizationPreviewCommodity[] CreateRows(
        Dictionary<string, long> needs,
        IReadOnlyList<ColonizationPreviewCarrier> carriers
    )
    {
        IEnumerable<string> keys = needs
            .Keys.Concat(carriers.SelectMany(carrier => carrier.Cargo?.Keys ?? []).Where(CommodityNames.ContainsKey))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return keys.Select(key =>
            {
                ColonizationCommodityMetadata? metadata = CommodityNames.GetValueOrDefault(key);
                return new ColonizationPreviewCommodity(
                    key,
                    metadata?.Name ?? key,
                    metadata?.Category ?? "Other",
                    needs.GetValueOrDefault(key),
                    carriers.Select(carrier => carrier.Cargo?.GetValueOrDefault(key)).ToArray()
                );
            })
            .OrderBy(row => row.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Leaves deficits unknown if any linked carrier's stock is unavailable.</summary>
    private static long? CalculateDeficit(
        IReadOnlyList<ColonizationPreviewCommodity> rows,
        IReadOnlyList<ColonizationPreviewCarrier> carriers
    ) =>
        carriers.All(carrier => carrier.Cargo is not null)
            ? rows.Sum(row => Math.Max(0, -row.CarrierDifference!.Value))
            : null;

    public ColonizationProject Project { get; }
    public IReadOnlyList<ColonizationProject> Projects { get; }
    public bool IsCombined { get; }
    public long MaximumRequired { get; }
    public IReadOnlyDictionary<string, HashSet<string>> Commanders => commanders ??= BuildCommanders(Projects);
    public ColonizationProjectStatistics? Statistics { get; }
    public ColonizationBuildEffects? Effects { get; }
    public DateTimeOffset FetchedAt { get; }
    public IReadOnlyList<ColonizationPreviewCarrier> Carriers { get; }
    public IReadOnlyList<ColonizationPreviewCommodity> Rows { get; }
    public long Remaining { get; }
    public long Delivered { get; }
    public long? CarrierDeficit { get; }
    public long? ReadyOnCarriers => Remaining - CarrierDeficit;
    public double? Progress =>
        MaximumRequired > 0 && (nexusRequirementsKnown ?? Projects.All(project => project.MaximumRequired > 0))
            ? 100d * Delivered / MaximumRequired
            : null;

    /// <summary>Calculates rounded-up trips only when both the quantity and ship capacity are known.</summary>
    public static long? Trips(long? quantity, int capacity)
    {
        return quantity is null || capacity <= 0 ? null : (long)Math.Ceiling((double)quantity / capacity);
    }

    /// <summary>Combines Raven effects with layout-specific pad counts and the commodity catalog's current reference haul.</summary>
    internal static ColonizationBuildEffects? ResolveEffects(string buildType)
    {
        BuildCatalog.TryResolveSiteBuildType(buildType, out ColonizationBuildCost? cost, out string canonicalBuildType);
        return ResolveEffectsForResolvedBuild(cost, canonicalBuildType);
    }

    internal static ColonizationBuildEffects? ResolveEffects(ColonizationProject project) =>
        ResolveEffects(project, out _);

    internal static ColonizationBuildEffects? ResolveEffects(ColonizationProject project, out string canonicalBuildType)
    {
        ArgumentNullException.ThrowIfNull(project);
        BuildCatalog.TryResolveProjectBuildType(project, out ColonizationBuildCost? cost, out canonicalBuildType);
        return ResolveEffectsForResolvedBuild(cost, canonicalBuildType);
    }

    private static ColonizationBuildEffects? ResolveEffectsForResolvedBuild(
        ColonizationBuildCost? cost,
        string canonicalBuildType
    )
    {
        string layout = canonicalBuildType.ToLowerInvariant();
        if (!BuildEffectsByLayout.TryGetValue(layout, out ColonizationBuildEffects? effects))
        {
            return null;
        }
        return effects with
        {
            Pads = effects.LandingPads.GetValueOrDefault(layout) is { Length: 3 } pads
                ? $"Small: {pads[0]}, Medium: {pads[1]}, Large: {pads[2]}"
                : "No landing pads",
            AverageHaul = cost?.TotalCargo ?? effects.AverageHaul,
        };
    }

    private static Dictionary<string, HashSet<string>> BuildCommanders(IReadOnlyList<ColonizationProject> projects)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < projects.Count; i++)
        {
            foreach (KeyValuePair<string, HashSet<string>> pair in projects[i].Commanders)
            {
                if (!result.TryGetValue(pair.Key, out HashSet<string>? assignments))
                {
                    assignments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    result[pair.Key] = assignments;
                }

                assignments.UnionWith(pair.Value);
            }
        }

        return result;
    }

    private static Dictionary<string, ColonizationBuildEffects> LoadBuildEffectsByLayout()
    {
        ColonizationBuildEffects[] effects = LoadResource<ColonizationBuildEffects[]>("colonization-effects.json");
        var byLayout = new Dictionary<string, ColonizationBuildEffects>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < effects.Length; i++)
        {
            ColonizationBuildEffects effect = effects[i];
            for (int j = 0; j < effect.Layouts.Length; j++)
            {
                byLayout.TryAdd(effect.Layouts[j], effect);
            }
        }

        return byLayout;
    }

    /// <summary>
    /// Deduplicates report stock with the same identity and maximum-count policy used by editable manifests.
    /// </summary>
    private static Dictionary<string, int> Normalize(IReadOnlyDictionary<string, int> cargo) =>
        ColonizationCarrierInventory.NormalizeStock(cargo);

    /// <summary>Loads trusted bundled reference data, keeping public project requests independent of website markup changes.</summary>
    private static T LoadResource<T>(string name)
    {
        using Stream stream =
            typeof(ColonizationProjectPreview).Assembly.GetManifestResourceStream($"SrvSurvey.Core.Resources.{name}")
            ?? throw new InvalidOperationException($"Missing build preview reference data: {name}");
        return JsonSerializer.Deserialize<T>(stream)
            ?? throw new InvalidDataException($"Empty build preview reference data: {name}");
    }
}
