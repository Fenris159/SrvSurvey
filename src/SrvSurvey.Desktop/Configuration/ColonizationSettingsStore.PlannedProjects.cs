using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Desktop.Configuration;

public sealed partial class ColonizationSettingsStore
{
    private readonly UiSettingsDocumentStore planningDocumentStore;

    internal IReadOnlyList<ColonizationSystemRecord> LoadPlannedSystems(string commander) =>
        planningDocumentStore.Read<IReadOnlyList<ColonizationSystemRecord>>(root =>
        {
            try
            {
                return root[commander.ToUpperInvariant()]
                        ?.Deserialize<ColonizationSystemRecord[]>()
                        ?.OfType<ColonizationSystemRecord>()
                        .Where(system => !string.IsNullOrWhiteSpace(system.Name) && system.Sites is not null)
                        .ToArray()
                    ?? [];
            }
            catch (Exception exception)
                when (exception is JsonException or InvalidOperationException or FormatException)
            {
                return [];
            }
        });

    internal void SavePlannedSystems(string commander, IEnumerable<ColonizationSystemRecord> systems)
    {
        planningDocumentStore.Update(root =>
            root[commander.ToUpperInvariant()] = JsonSerializer.SerializeToNode(systems.ToArray())
        );
    }

    internal IReadOnlyList<string> LoadHiddenPlannedProjects(string commander) =>
        documentStore.Read<IReadOnlyList<string>>(root =>
            UiSettingsJson
                .GetSection(UiSettingsJson.GetSection(root, ColonizationSectionKey), "HiddenPlannedProjects")
                ?[commander.ToUpperInvariant()]
                is JsonArray ids
                ? ids.OfType<JsonValue>()
                    .Select(value => value.TryGetValue<string>(out string? id) ? id : null)
                    .OfType<string>()
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .ToArray()
                : []
        );

    internal void SaveHiddenPlannedProjects(string commander, IEnumerable<string> ids)
    {
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            JsonObject choices = UiSettingsJson.GetOrCreateSection(section, "HiddenPlannedProjects");
            choices[commander.ToUpperInvariant()] = new JsonArray(
                ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()
            );
        });
    }
}
