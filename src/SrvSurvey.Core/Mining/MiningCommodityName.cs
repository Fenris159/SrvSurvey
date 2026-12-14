using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Mining;

public static class MiningCommodityName
{
    private static readonly Lazy<Dictionary<string, string>> CanonicalNames = new(BuildCanonicalNames);
    private static readonly Lazy<Dictionary<string, string>> LocalizedKeys = new(() =>
        RingMiningCatalog
            .LocalizedCommodityNames.DistinctBy(pair => CompactKey(pair.Key), StringComparer.Ordinal)
            .ToDictionary(pair => CompactKey(pair.Key), pair => CompactKey(pair.Value), StringComparer.Ordinal)
    );

    // Ardent, Spansh, journals, and the UI use different spellings for the same good.
    // Keep Diamond and Low Temperature Diamonds as separate identities.
    public static string Key(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        ReadOnlySpan<char> source = value.AsSpan();
        Span<char> buffer = source.Length <= 128 ? stackalloc char[source.Length] : new char[source.Length];
        ReadOnlySpan<char> compact = NormalizeCompactSpan(source, buffer);
        if (LocalizedKeys.Value.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(compact, out string? mapped))
        {
            return mapped;
        }

        return compact.Length == 0 ? string.Empty : new string(compact);
    }

    private static string CompactKey(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        ReadOnlySpan<char> source = value.AsSpan();
        Span<char> buffer = source.Length <= 128 ? stackalloc char[source.Length] : new char[source.Length];
        ReadOnlySpan<char> compact = NormalizeCompactSpan(source, buffer);
        return compact.Length == 0 ? string.Empty : new string(compact);
    }

    private static ReadOnlySpan<char> NormalizeCompactSpan(scoped ReadOnlySpan<char> source, Span<char> destination)
    {
        const string nameSuffix = "_name;";
        const string signalPrefix = "SAA_SignalType_";
        int written = 0;
        int index = 0;
        while (index < source.Length)
        {
            if (
                index <= source.Length - nameSuffix.Length
                && source.Slice(index, nameSuffix.Length).Equals(nameSuffix, StringComparison.OrdinalIgnoreCase)
            )
            {
                index += nameSuffix.Length;
                continue;
            }

            if (
                index <= source.Length - signalPrefix.Length
                && source.Slice(index, signalPrefix.Length).Equals(signalPrefix, StringComparison.OrdinalIgnoreCase)
            )
            {
                index += signalPrefix.Length;
                continue;
            }

            char ch = source[index++];
            if (char.IsLetterOrDigit(ch))
            {
                destination[written++] = char.ToLowerInvariant(ch);
            }
        }

        ReadOnlySpan<char> compact = destination[..written];
        if (compact.SequenceEqual("voidopals") || compact.SequenceEqual("voidopal"))
        {
            return "opal";
        }

        return compact.SequenceEqual("lowtemperaturediamonds") ? "lowtemperaturediamond" : compact;
    }

    public static string Normalize(string? value) => Key(value);

    public static bool Same(string? left, string? right) => Key(left) == Key(right);

    public static string Canonical(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        ReadOnlySpan<char> source = value.AsSpan();
        Span<char> buffer = source.Length <= 128 ? stackalloc char[source.Length] : new char[source.Length];
        ReadOnlySpan<char> compact = NormalizeCompactSpan(source, buffer);
        return CanonicalNames.Value.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(compact, out string? name)
            ? name
            : value;
    }

    private static Dictionary<string, string> BuildCanonicalNames()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (
            string name in PlanetaryMiningPlan.EdpmCommodityNames.Concat(
                SurfaceMiningCommodityCatalog.HuntReferences.Select(reference => reference.Material)
            )
        )
        {
            names.TryAdd(Key(name), name);
        }

        return names;
    }
}
