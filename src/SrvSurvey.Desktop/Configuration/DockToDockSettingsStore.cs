using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class DockToDockSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public DockToDockSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public bool LoadEnabled() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(UiSettingsJson.GetSection(root, "Travel"), "LogDockToDockTimes", fallback: false)
        );

    public void SaveEnabled(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "Travel");
            settings["LogDockToDockTimes"] = enabled;
        });
    }
}
