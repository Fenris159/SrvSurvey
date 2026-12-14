using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class CombatSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public CombatSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public CombatPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "Combat");
            CombatPreferences defaults = CombatPreferences.Default;
            return new CombatPreferences(
                UiSettingsJson.GetBool(settings, "AutoShowFootCombat", defaults.AutoShowFootCombat),
                UiSettingsJson.GetBool(settings, "AutoShowMassacreMissions", defaults.AutoShowMassacreMissions),
                UiSettingsJson.GetBool(
                    settings,
                    "SuppressForActiveBuildProjects",
                    defaults.SuppressForActiveBuildProjects
                )
            );
        });

    public void Save(CombatPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "Combat");
            settings["AutoShowFootCombat"] = preferences.AutoShowFootCombat;
            settings["AutoShowMassacreMissions"] = preferences.AutoShowMassacreMissions;
            settings["SuppressForActiveBuildProjects"] = preferences.SuppressForActiveBuildProjects;
        });
    }
}

public sealed record CombatPreferences(
    bool AutoShowFootCombat,
    bool AutoShowMassacreMissions,
    bool SuppressForActiveBuildProjects
)
{
    public static CombatPreferences Default { get; } =
        new(AutoShowFootCombat: false, AutoShowMassacreMissions: false, SuppressForActiveBuildProjects: false);
}
