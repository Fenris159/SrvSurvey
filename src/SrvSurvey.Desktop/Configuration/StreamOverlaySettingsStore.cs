using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class StreamOverlaySettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public StreamOverlaySettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public bool LoadEnabled() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(
                UiSettingsJson.GetSection(root, "Streaming"),
                "JoinedOverlayEnabled",
                fallback: false
            )
        );

    public void SaveEnabled(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "Streaming");
            settings["JoinedOverlayEnabled"] = enabled;
        });
    }
}
