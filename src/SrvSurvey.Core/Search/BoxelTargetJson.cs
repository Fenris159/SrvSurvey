using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Core.Search;

/// <summary>
/// Reads and writes what a survey knows from predictions. The next refresh or
/// audit rebuilds most of it, so damaged entries are skipped one at a time.
/// </summary>
internal static class BoxelTargetJson
{
    private const string TargetsProperty = "targets";
    private const string CompletedRangesProperty = "completedRanges";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
    };

    public static BoxelSearchSnapshot Read(JsonObject node, BoxelSearchSnapshot search)
    {
        return search with { Targets = ReadTargets(node), CompletedRanges = ReadCompletedRanges(node) };
    }

    public static void Write(JsonObject node, BoxelSearchSnapshot search)
    {
        node[TargetsProperty] = JsonSerializer.SerializeToNode(search.Targets, Options);
        node[CompletedRangesProperty] = JsonSerializer.SerializeToNode(search.CompletedRanges, Options);
    }

    private static BoxelTargetSnapshot[] ReadTargets(JsonObject node)
    {
        return node[TargetsProperty] is JsonArray entries
            ? entries.Select(ReadTarget).OfType<BoxelTargetSnapshot>().ToArray()
            : [];
    }

    private static BoxelTargetSnapshot? ReadTarget(JsonNode? entry)
    {
        try
        {
            return entry.Deserialize<BoxelTargetSnapshot>(Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, int> ReadCompletedRanges(JsonObject node)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (node[CompletedRangesProperty] is JsonObject entries)
        {
            foreach (KeyValuePair<string, JsonNode?> entry in entries)
            {
                if (entry.Value is JsonValue value && value.TryGetValue(out int systemCount))
                {
                    result[entry.Key] = systemCount;
                }
            }
        }
        return result;
    }
}
