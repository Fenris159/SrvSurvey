using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class SurfaceMiningSettingsStore(string path)
{
    private const string SettingsKey = "SurfaceMining";

    private readonly UiSettingsDocumentStore documentStore = new(path);

    public MiningDetectionSettings LoadDetection() =>
        documentStore.Read(root =>
        {
            try
            {
                JsonObject? mining = UiSettingsJson.GetSection(root, SettingsKey);
                return (mining?["Detection"]?.Deserialize<MiningDetectionSettings>() ?? new()).Normalize();
            }
            catch (JsonException)
            {
                return new();
            }
        });

    public void SaveDetection(MiningDetectionSettings value) =>
        documentStore.Update(root =>
        {
            JsonObject mining = UiSettingsJson.GetOrCreateSection(root, SettingsKey);
            mining["Detection"] = JsonSerializer.SerializeToNode(value.Normalize());
        });

    public bool LoadAutoClearRigsOnShipBoarding() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(
                UiSettingsJson.GetSection(root, SettingsKey),
                "AutoClearRigsOnShipBoarding",
                fallback: true
            )
        );

    public void SaveAutoClearRigsOnShipBoarding(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, SettingsKey);
            settings["AutoClearRigsOnShipBoarding"] = enabled;
        });
    }
}
