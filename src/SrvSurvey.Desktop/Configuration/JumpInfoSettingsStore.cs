using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class JumpInfoSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public JumpInfoSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public JumpInfoPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? jumpInfo = UiSettingsJson.GetSection(root, "JumpInfo");
            JumpInfoPreferences defaults = JumpInfoPreferences.Default;
            return new JumpInfoPreferences(
                UiSettingsJson.GetBool(jumpInfo, "AutoShow", defaults.AutoShow),
                UiSettingsJson.GetBool(jumpInfo, "Minimal", defaults.Minimal),
                UiSettingsJson.GetBool(jumpInfo, "ShowWhenNextHopSelected", defaults.ShowWhenNextHopSelected),
                UiSettingsJson.GetBool(jumpInfo, "UseSpanshLastUpdated", defaults.UseSpanshLastUpdated)
            );
        });

    public void Save(JumpInfoPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject jumpInfo = UiSettingsJson.GetOrCreateVersionedSection(root, "JumpInfo");
            jumpInfo["AutoShow"] = preferences.AutoShow;
            jumpInfo["Minimal"] = preferences.Minimal;
            jumpInfo["ShowWhenNextHopSelected"] = preferences.ShowWhenNextHopSelected;
            jumpInfo["UseSpanshLastUpdated"] = preferences.UseSpanshLastUpdated;
        });
    }
}

public sealed record JumpInfoPreferences(
    bool AutoShow,
    bool Minimal,
    bool ShowWhenNextHopSelected,
    bool UseSpanshLastUpdated = false
)
{
    public static JumpInfoPreferences Default { get; } =
        new(AutoShow: true, Minimal: false, ShowWhenNextHopSelected: false, UseSpanshLastUpdated: false);
}
