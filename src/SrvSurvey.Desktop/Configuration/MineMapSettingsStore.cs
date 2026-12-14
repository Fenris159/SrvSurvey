using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class MineMapSettingsStore(string path)
{
    private const string SettingsKey = "MineMap";
    private readonly UiSettingsDocumentStore document = new(path);

    public MineMapPreferences Load() =>
        document.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, SettingsKey);
            return new MineMapPreferences(
                OnlyShowWhileOnGround: UiSettingsJson.GetBool(settings, "OnlyShowWhileOnGround", fallback: false),
                MiningReferenceCommodities: settings?["MiningReferenceCommodities"] is JsonArray commodities
                    ? commodities
                        .Select(item => item?.GetValue<string>())
                        .Where(item => !string.IsNullOrWhiteSpace(item))
                        .Cast<string>()
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray()
                    : [],
                ShowMarkerLabelsInOverviewMap: UiSettingsJson.GetBool(
                    settings,
                    "ShowMarkerLabelsInOverviewMap",
                    fallback: true
                )
            );
        });

    public void Save(MineMapPreferences preferences) =>
        document.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateSection(root, SettingsKey);
            settings["OnlyShowWhileOnGround"] = preferences.OnlyShowWhileOnGround;
            settings["ShowMarkerLabelsInOverviewMap"] = preferences.ShowMarkerLabelsInOverviewMap;
            settings["MiningReferenceCommodities"] = new JsonArray(
                preferences
                    .EffectiveMiningReferenceCommodities.Select(item => (JsonNode?)JsonValue.Create(item))
                    .ToArray()
            );
        });
}

public sealed record MineMapPreferences(
    bool OnlyShowWhileOnGround,
    IReadOnlyList<string>? MiningReferenceCommodities = null,
    bool ShowMarkerLabelsInOverviewMap = true
)
{
    public IReadOnlyList<string> EffectiveMiningReferenceCommodities => MiningReferenceCommodities ?? [];
}
