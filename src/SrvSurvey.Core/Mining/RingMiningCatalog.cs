namespace SrvSurvey.Core.Mining;

public enum RingMiningMethod
{
    Laser,
    Core,
}

public sealed record RingMiningCommodity(string Name, int AverageSellPrice);

public sealed record RingMiningComposition(
    string RingType,
    IReadOnlyList<RingMiningCommodity> Laser,
    IReadOnlyList<RingMiningCommodity> Core
);

/// <summary>Shared ring composition reference for extraction filters and the mining guide.</summary>
public static class RingMiningCatalog
{
    private static readonly CatalogData Data = Load();
    private static readonly Dictionary<string, RingMiningComposition> RingsByKey = BuildRingIndex(Data.Rings);
    private static readonly Lazy<Dictionary<string, RingMineralIndex>> RingMineralsByKey = new(BuildMineralIndex);

    public static IReadOnlyList<RingMiningComposition> All => Data.Rings;

    internal static IReadOnlyDictionary<string, string> LocalizedCommodityNames => Data.LegacyNames;

    private static CatalogData Load()
    {
        using Stream stream =
            typeof(RingMiningCatalog).Assembly.GetManifestResourceStream(
                "SrvSurvey.Core.Resources.ring-mining-compositions.json"
            ) ?? throw new InvalidOperationException("The ring-mining reference resource is missing.");
        return System.Text.Json.JsonSerializer.Deserialize<CatalogData>(stream)
            ?? throw new InvalidOperationException("The ring-mining reference resource is empty.");
    }

    private static Dictionary<string, RingMiningComposition> BuildRingIndex(IReadOnlyList<RingMiningComposition> rings)
    {
        var index = new Dictionary<string, RingMiningComposition>(rings.Count, StringComparer.Ordinal);
        for (int i = 0; i < rings.Count; i++)
        {
            RingMiningComposition ring = rings[i];
            index.TryAdd(NormalizeRing(ring.RingType), ring);
        }

        return index;
    }

    private static Dictionary<string, RingMineralIndex> BuildMineralIndex()
    {
        var index = new Dictionary<string, RingMineralIndex>(Data.Rings.Count, StringComparer.Ordinal);
        for (int i = 0; i < Data.Rings.Count; i++)
        {
            RingMiningComposition ring = Data.Rings[i];
            index.TryAdd(
                NormalizeRing(ring.RingType),
                new RingMineralIndex(BuildMineralSet(ring.Laser), BuildMineralSet(ring.Core))
            );
        }

        return index;
    }

    private static HashSet<string> BuildMineralSet(IReadOnlyList<RingMiningCommodity> commodities)
    {
        var set = new HashSet<string>(commodities.Count, StringComparer.Ordinal);
        for (int i = 0; i < commodities.Count; i++)
        {
            set.Add(MiningCommodityName.Key(commodities[i].Name));
        }

        return set;
    }

    public static RingMiningComposition? Find(string ringType)
    {
        return RingsByKey.GetValueOrDefault(NormalizeRing(ringType));
    }

    public static bool Supports(string ringType, string mineral, RingMiningMethod method)
    {
        return TryGetMineralSet(ringType, method, out HashSet<string>? minerals)
            && minerals.Contains(MiningCommodityName.Key(mineral));
    }

    public static bool SupportsAny(
        string ringType,
        IEnumerable<string> observedMinerals,
        RingMiningMethod method,
        IReadOnlyList<string> selectedMinerals
    )
    {
        if (!TryGetMineralSet(ringType, method, out HashSet<string>? minerals))
        {
            return false;
        }

        HashSet<string>? selectedKeys = null;
        if (selectedMinerals.Count > 0)
        {
            selectedKeys = new HashSet<string>(selectedMinerals.Count, StringComparer.Ordinal);
            for (int i = 0; i < selectedMinerals.Count; i++)
            {
                selectedKeys.Add(MiningCommodityName.Key(selectedMinerals[i]));
            }
        }

        foreach (string name in observedMinerals)
        {
            string key = MiningCommodityName.Key(name);
            if ((selectedKeys is null || selectedKeys.Contains(key)) && minerals.Contains(key))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetMineralSet(string ringType, RingMiningMethod method, out HashSet<string> minerals)
    {
        if (!RingMineralsByKey.Value.TryGetValue(NormalizeRing(ringType), out RingMineralIndex? ring))
        {
            minerals = null!;
            return false;
        }

        minerals = method == RingMiningMethod.Core ? ring.Core : ring.Laser;
        return true;
    }

    private static string NormalizeRing(string value)
    {
        const string prefix = "eRingClass_";
        ReadOnlySpan<char> source = value.AsSpan();
        Span<char> buffer = source.Length <= 64 ? stackalloc char[source.Length] : new char[source.Length];
        int written = 0;
        int index = 0;
        while (index < source.Length)
        {
            if (
                index <= source.Length - prefix.Length
                && source.Slice(index, prefix.Length).Equals(prefix, StringComparison.OrdinalIgnoreCase)
            )
            {
                index += prefix.Length;
                continue;
            }

            char ch = source[index++];
            if (char.IsLetterOrDigit(ch))
            {
                buffer[written++] = char.ToLowerInvariant(ch);
            }
        }

        return new string(buffer[..written]);
    }

    private sealed record RingMineralIndex(HashSet<string> Laser, HashSet<string> Core);

    private sealed record CatalogData(
        IReadOnlyList<RingMiningComposition> Rings,
        IReadOnlyDictionary<string, string> LegacyNames
    );
}
