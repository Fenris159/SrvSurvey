using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class StationInfoSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public StationInfoSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public StationInfoPreferences Load() =>
        documentStore.Read(root => new StationInfoPreferences(
            UiSettingsJson.GetBool(
                UiSettingsJson.GetSection(root, "StationInfo"),
                "AutoShow",
                StationInfoPreferences.Default.AutoShow
            )
        ));

    public void Save(StationInfoPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "StationInfo");
            settings["AutoShow"] = preferences.AutoShow;
        });
    }
}

public sealed record StationInfoPreferences(bool AutoShow)
{
    public static StationInfoPreferences Default { get; } = new(AutoShow: true);
}
