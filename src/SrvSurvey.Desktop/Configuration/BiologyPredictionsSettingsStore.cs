using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class BiologyPredictionsSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public BiologyPredictionsSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public BiologyPredictionsPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "BiologyPredictions");
            BiologyPredictionsPreferences defaults = BiologyPredictionsPreferences.Default;
            return new BiologyPredictionsPreferences(
                UiSettingsJson.GetBool(settings, "CurrentBodyOnly", defaults.CurrentBodyOnly),
                UiSettingsJson.GetInt(settings, "RowSize", defaults.RowSize, 1, 3)
            );
        });

    public void Save(BiologyPredictionsPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "BiologyPredictions");
            settings["CurrentBodyOnly"] = preferences.CurrentBodyOnly;
            settings["RowSize"] = Math.Clamp(preferences.RowSize, 1, 3);
        });
    }
}

public sealed record BiologyPredictionsPreferences(bool CurrentBodyOnly, int RowSize)
{
    public static BiologyPredictionsPreferences Default { get; } = new(CurrentBodyOnly: false, RowSize: 2);
}
