using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class BoxelSurveyStatsSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public BoxelSurveyStatsSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public BoxelSurveyStatsPreferences Load() =>
        documentStore.Read(root =>
        {
            BoxelSurveyStatsPreferences defaults = BoxelSurveyStatsPreferences.Default;
            JsonObject? settings = UiSettingsJson.GetSection(root, "BoxelSurveyStats");
            return new BoxelSurveyStatsPreferences(
                UiSettingsJson.GetInt(settings, "MinSystemsForAverages", defaults.MinSystemsForAverages, 1, 1000),
                UiSettingsJson.GetInt(settings, "MinSystemsForExport", defaults.MinSystemsForExport, 1, 1000),
                UiSettingsJson.GetBool(settings, "TreatNavBeaconAsFullyScanned", defaults.TreatNavBeaconAsFullyScanned)
            );
        });

    public void Save(BoxelSurveyStatsPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "BoxelSurveyStats");
            settings["MinSystemsForAverages"] = Clamp(preferences.MinSystemsForAverages);
            settings["MinSystemsForExport"] = Clamp(preferences.MinSystemsForExport);
            settings["TreatNavBeaconAsFullyScanned"] = preferences.TreatNavBeaconAsFullyScanned;
        });
    }

    private static int Clamp(int value) => Math.Clamp(value, 1, 1000);
}

public sealed record BoxelSurveyStatsPreferences(
    int MinSystemsForAverages,
    int MinSystemsForExport,
    bool TreatNavBeaconAsFullyScanned
)
{
    public static BoxelSurveyStatsPreferences Default { get; } =
        new(MinSystemsForAverages: 10, MinSystemsForExport: 5, TreatNavBeaconAsFullyScanned: false);
}
