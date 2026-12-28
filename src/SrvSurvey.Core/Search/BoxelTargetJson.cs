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

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
    };

    public static BoxelSearchSnapshot Read(JsonObject node, BoxelSearchSnapshot search)
    {
        return search with { Targets = ReadTargets(node) };
    }

    public static void Write(JsonObject node, BoxelSearchSnapshot search)
    {
        node[TargetsProperty] = JsonSerializer.SerializeToNode(search.Targets, Options);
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
}
