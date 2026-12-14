using System.Globalization;
using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed partial class ColonizationSettingsStore
{
    internal long LoadPlanningCarrier(string commander) =>
        documentStore.Read(root =>
        {
            JsonObject? choices = UiSettingsJson.GetSection(
                UiSettingsJson.GetSection(root, ColonizationSectionKey),
                "PlanningCarriers"
            );
            return
                choices?[commander.ToUpperInvariant()] is JsonValue value
                && value.TryGetValue<long>(out long id)
                && id >= 0
                ? id
                : 0;
        });

    /// <summary>Restores checked identities; null keeps the legacy preference and an empty list selects no carriers.</summary>
    internal IReadOnlyList<long>? LoadPlanningCarrierIds(string commander) =>
        documentStore.Read<IReadOnlyList<long>?>(root =>
        {
            JsonObject? choices = UiSettingsJson.GetSection(
                UiSettingsJson.GetSection(root, ColonizationSectionKey),
                "PlanningCarrierSelections"
            );
            return choices?[commander.ToUpperInvariant()] is JsonArray ids
                ? ids.OfType<JsonValue>()
                    .Select(value => value.TryGetValue<long>(out long id) ? id : 0)
                    .Where(id => id > 0)
                    .Distinct()
                    .ToArray()
                : null;
        });

    internal void SavePlanningCarrier(string commander, long marketId) =>
        SavePlanningCarrier(commander, marketId, null);

    /// <summary>Saves the legacy preference, checked identities and shared revision in one UI-settings transaction.</summary>
    internal void SavePlanningCarrier(
        string commander,
        long marketId,
        IReadOnlyList<long>? selectedIds,
        long revision = 0
    )
    {
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            JsonObject choices = UiSettingsJson.GetOrCreateSection(section, "PlanningCarriers");
            choices[commander.ToUpperInvariant()] = marketId;
            JsonObject selections = UiSettingsJson.GetOrCreateSection(section, "PlanningCarrierSelections");
            selections[commander.ToUpperInvariant()] = selectedIds is null
                ? null
                : new JsonArray(selectedIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
            JsonObject revisions = UiSettingsJson.GetOrCreateSection(section, "PlanningCarrierSelectionRevisions");
            revisions[commander.ToUpperInvariant()] = revision;
        });
    }

    /// <summary>Orders successful carrier-selection writes across the planning and shopping files.</summary>
    internal long LoadPlanningCarrierRevision(string commander) =>
        documentStore.Read(root =>
        {
            JsonObject? revisions = UiSettingsJson.GetSection(
                UiSettingsJson.GetSection(root, ColonizationSectionKey),
                "PlanningCarrierSelectionRevisions"
            );
            return
                revisions?[commander.ToUpperInvariant()] is JsonValue value
                && value.TryGetValue<long>(out long revision)
                && revision >= 0
                ? revision
                : 0;
        });

    internal DateTimeOffset? LoadCarrierRefreshAttempt(long marketId) =>
        documentStore.Read<DateTimeOffset?>(root =>
        {
            JsonObject? attempts = UiSettingsJson.GetSection(
                UiSettingsJson.GetSection(root, ColonizationSectionKey),
                "CarrierRefreshAttempts"
            );
            return
                attempts?[marketId.ToString(CultureInfo.InvariantCulture)] is JsonValue value
                && value.TryGetValue<DateTimeOffset>(out DateTimeOffset attempt)
                ? attempt
                : null;
        });

    internal void SaveCarrierRefreshAttempt(long marketId, DateTimeOffset attempt)
    {
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            JsonObject attempts = UiSettingsJson.GetOrCreateSection(section, "CarrierRefreshAttempts");
            attempts[marketId.ToString(CultureInfo.InvariantCulture)] = JsonValue.Create(attempt);
        });
    }
}
