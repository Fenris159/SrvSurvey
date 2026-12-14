using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class GalaxyMapSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public GalaxyMapSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public GalaxyMapPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "GalaxyMap");
            return new GalaxyMapPreferences(
                UiSettingsJson.GetBool(settings, "AutoShow", true),
                UiSettingsJson.GetBool(settings, "ShowFactions", true)
            );
        });

    public void Save(GalaxyMapPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "GalaxyMap");
            settings["AutoShow"] = preferences.AutoShow;
            settings["ShowFactions"] = preferences.ShowFactions;
        });
    }
}

public sealed record GalaxyMapPreferences(bool AutoShow, bool ShowFactions);
