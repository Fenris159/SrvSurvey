using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class OverlayVehicleSettingsStore(string path)
{
    private const string SettingsKey = "OverlayVehicleAllowLists";
    private const string CopperheadMigration = "_copperheadMigrated";
    private const string CopperheadId = "mediumsmuggler01";

    private const string FiregroupsMigration = "FiregroupsOverlayExceptionsMigrated";
    private readonly UiSettingsDocumentStore document = new(path);

    public void MigrateFiregroupsCategory()
    {
        JsonObject stored = document.Load();
        if (IsFiregroupsMigrated(stored))
        {
            return;
        }

        document.Update(root =>
        {
            if (
                root[SettingsKey] is JsonObject lists
                && lists[nameof(OverlaySettingsCategory.Firegroups)] is null
                && lists[nameof(OverlaySettingsCategory.Global)] is JsonArray original
            )
            {
                lists[nameof(OverlaySettingsCategory.Firegroups)] = original.DeepClone();
            }

            root[FiregroupsMigration] = true;
        });
    }

    public IReadOnlySet<string>? Load(OverlaySettingsCategory category)
    {
        JsonObject root = document.Load();
        var lists = root[SettingsKey] as JsonObject;
        if (lists is not null)
        {
            MigrateCopperhead(lists);
        }
        var values = lists?[category.ToString()] as JsonArray;
        if (values is null && category == OverlaySettingsCategory.Firegroups && !IsFiregroupsMigrated(root))
        {
            values = lists?[nameof(OverlaySettingsCategory.Global)] as JsonArray;
        }

        return values
            ?.OfType<JsonValue>()
            .Select(v => v.TryGetValue<string>(out string? id) ? id : null)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsFiregroupsMigrated(JsonObject root) =>
        root[FiregroupsMigration] is JsonValue value && value.TryGetValue<bool>(out bool migrated) && migrated;

    public void Save(OverlaySettingsCategory category, IEnumerable<string> allowed)
    {
        var values = new JsonArray(allowed.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        MarkCopperheadMigrated(values);
        document.Update(root =>
        {
            if (root[SettingsKey] is not JsonObject lists)
            {
                lists = [];
                root[SettingsKey] = lists;
            }
            MigrateCopperhead(lists);
            lists[category.ToString()] = values;
        });
    }

    private static void MigrateCopperhead(JsonObject lists)
    {
        // The old document-wide flag can arrive separately from a synced array.
        // Keep each array's migration state inside that atomic sync value instead.
        lists.Remove(CopperheadMigration);
        foreach (
            JsonArray allowed in lists
                .Select(entry => entry.Value)
                .OfType<JsonArray>()
                .Where(allowed => !IsCopperheadMigrated(allowed))
        )
        {
            if (ContainsVehicle(allowed, "unknown") && !ContainsVehicle(allowed, CopperheadId))
            {
                allowed.Add(CopperheadId);
            }
            MarkCopperheadMigrated(allowed);
        }
    }

    private static bool IsCopperheadMigrated(JsonArray allowed) =>
        allowed
            .OfType<JsonObject>()
            .Any(marker =>
                marker[CopperheadMigration] is JsonValue flag && flag.TryGetValue<bool>(out bool migrated) && migrated
            );

    private static void MarkCopperheadMigrated(JsonArray allowed) =>
        allowed.Add(new JsonObject { [CopperheadMigration] = true });

    private static bool ContainsVehicle(JsonArray allowed, string id) =>
        allowed
            .OfType<JsonValue>()
            .Any(value =>
                value.TryGetValue<string>(out string? valueId)
                && string.Equals(valueId, id, StringComparison.OrdinalIgnoreCase)
            );
}
