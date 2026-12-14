using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class CarrierNextJumpSettingsStore(string path, bool squadron = false)
{
    private readonly UiSettingsDocumentStore store = new(path);
    private readonly string section = squadron ? "SquadronCarrierNextJump" : "CarrierNextJump";

    public bool Load() =>
        store.Read(root => UiSettingsJson.GetBool(UiSettingsJson.GetSection(root, section), "ShowInformation", true));

    public void Save(bool enabled) =>
        store.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateSection(root, section);
            settings["ShowInformation"] = enabled;
        });
}
