using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class PulseOverlaySettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public PulseOverlaySettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public PulseOverlayPreferences Load() =>
        documentStore.Read(root => new PulseOverlayPreferences(
            UiSettingsJson.GetBool(UiSettingsJson.GetSection(root, "PulseOverlay"), "Enabled", true)
        ));

    public void Save(PulseOverlayPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "PulseOverlay");
            settings["Enabled"] = preferences.Enabled;
        });
    }
}

public sealed record PulseOverlayPreferences(bool Enabled);
