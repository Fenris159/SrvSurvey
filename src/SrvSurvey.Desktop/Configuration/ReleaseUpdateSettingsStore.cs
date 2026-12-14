using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class ReleaseUpdateSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public ReleaseUpdateSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public bool LoadUseDevelopmentReleases() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(
                UiSettingsJson.GetSection(root, "ReleaseUpdates"),
                "UseDevelopmentReleases",
                fallback: true
            )
        );

    public void SaveUseDevelopmentReleases(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "ReleaseUpdates");
            settings["UseDevelopmentReleases"] = enabled;
        });
    }
}
