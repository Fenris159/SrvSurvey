using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class SystemNicknameSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public SystemNicknameSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public bool LoadEnabled() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(UiSettingsJson.GetSection(root, "SystemNicknames"), "Enabled", fallback: false)
        );

    public void SaveEnabled(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "SystemNicknames");
            settings["Enabled"] = enabled;
        });
    }
}
