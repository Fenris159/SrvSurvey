using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class NetworkPrivacySettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public NetworkPrivacySettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
        UploadPrivacyPath = path + ".stealth-docking.json";
    }

    internal string UploadPrivacyPath { get; }

    /// <summary>Restores explicit sharing consent with disabled defaults for absent or invalid values.</summary>
    public NetworkPrivacyPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "NetworkPrivacy");
            NetworkPrivacyPreferences defaults = NetworkPrivacyPreferences.Default;
            return new NetworkPrivacyPreferences(
                UiSettingsJson.GetBool(settings, "EddnUploadEnabled", defaults.EddnUploadEnabled),
                UiSettingsJson.GetBool(
                    settings,
                    "UploadGreenGasGiantCandidates",
                    defaults.UploadGreenGasGiantCandidates
                ),
                UiSettingsJson.GetBool(
                    settings,
                    "UploadHumanSettlementGeometry",
                    defaults.UploadHumanSettlementGeometry
                ),
                UiSettingsJson.GetBool(settings, "EdAstroUploadEnabled", defaults.EdAstroUploadEnabled),
                UiSettingsJson.GetBool(settings, "StealthModeEnabled", defaults.StealthModeEnabled)
            );
        });

    /// <summary>Saves sharing preferences while preserving unrelated settings and removing obsolete EDDN schema choices.</summary>
    public void Save(NetworkPrivacyPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "NetworkPrivacy");
            settings["EddnUploadEnabled"] = preferences.EddnUploadEnabled;
            settings["EdAstroUploadEnabled"] = preferences.EdAstroUploadEnabled;
            settings["StealthModeEnabled"] = preferences.StealthModeEnabled;
            settings.Remove("EddnUseTestSchemas");
            settings.Remove("EddnEnvironment");
            settings["UploadGreenGasGiantCandidates"] = preferences.UploadGreenGasGiantCandidates;
            settings["UploadHumanSettlementGeometry"] = preferences.UploadHumanSettlementGeometry;
        });
    }
}

public sealed record NetworkPrivacyPreferences(
    bool EddnUploadEnabled,
    bool UploadGreenGasGiantCandidates,
    bool UploadHumanSettlementGeometry = false,
    bool EdAstroUploadEnabled = false,
    bool StealthModeEnabled = false
)
{
    public static NetworkPrivacyPreferences Default { get; } =
        new(EddnUploadEnabled: false, UploadGreenGasGiantCandidates: false, UploadHumanSettlementGeometry: false);
}
