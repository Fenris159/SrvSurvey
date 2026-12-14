using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class VrOverlaySettingsStore
{
    private const string DefaultProfileId = "steamvr";
    private const string CustomProfileId = "custom-openvr";
    private readonly UiSettingsDocumentStore documentStore;

    public VrOverlaySettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public VrOverlayPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "VirtualReality");
            string runtimeProcessName = UiSettingsJson.GetString(settings, "RuntimeProcessName", "vrserver");
            return new VrOverlayPreferences(
                UiSettingsJson.GetBool(settings, "Enabled", false),
                UiSettingsJson.GetString(
                    settings,
                    "RuntimeProfileId",
                    string.Equals(runtimeProcessName, "vrserver", StringComparison.OrdinalIgnoreCase)
                        ? DefaultProfileId
                        : CustomProfileId
                ),
                runtimeProcessName,
                UiSettingsJson.GetBool(settings, "EdvrControllerInput", false)
            );
        });

    public void Save(VrOverlayPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "VirtualReality");
            settings["Enabled"] = preferences.Enabled;
            settings["RuntimeProfileId"] = preferences.RuntimeProfileId;
            settings["RuntimeProcessName"] = preferences.RuntimeProcessName;
            settings["EdvrControllerInput"] = preferences.EdvrControllerInput;
        });
    }
}

public sealed record VrOverlayPreferences(
    bool Enabled,
    string RuntimeProfileId,
    string RuntimeProcessName,
    bool EdvrControllerInput = false
);
