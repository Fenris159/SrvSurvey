using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Core.Search;

internal static class BoxelTargetJson
{
    public const string PropertyName = "targets";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
    };

    public static BoxelTargetSnapshot[] Read(JsonObject root)
    {
        try
        {
            return root[PropertyName].Deserialize<BoxelTargetSnapshot[]>(Options) ?? [];
        }
        catch (JsonException)
        {
            // Predictions are rebuilt by the next refresh, so a damaged list must not block the search.
            return [];
        }
    }

    public static JsonNode? Write(IReadOnlyList<BoxelTargetSnapshot> targets)
    {
        return JsonSerializer.SerializeToNode(targets, Options);
    }
}
