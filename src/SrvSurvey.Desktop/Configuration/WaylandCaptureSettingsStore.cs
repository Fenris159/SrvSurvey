using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class WaylandCaptureSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public WaylandCaptureSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public WaylandCapturePreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "WaylandCapture");
            return new WaylandCapturePreferences(
                UiSettingsJson.GetBool(settings, "Enabled", fallback: false),
                UiSettingsJson.GetBool(settings, "FssTuningEnabled", fallback: false),
                UiSettingsJson.GetBool(settings, "FirstFootfallEnabled", fallback: false),
                UiSettingsJson.GetBool(settings, "SurfaceMiningRigEnabled", fallback: false)
            );
        });

    public void Save(WaylandCapturePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "WaylandCapture");
            settings["Enabled"] = preferences.Enabled;
            settings["FssTuningEnabled"] = preferences.FssTuningEnabled;
            settings["FirstFootfallEnabled"] = preferences.FirstFootfallEnabled;
            settings["SurfaceMiningRigEnabled"] = preferences.SurfaceMiningRigEnabled;
        });
    }
}

public sealed record WaylandCapturePreferences(
    bool Enabled,
    bool FssTuningEnabled = false,
    bool FirstFootfallEnabled = false,
    bool SurfaceMiningRigEnabled = false
);
