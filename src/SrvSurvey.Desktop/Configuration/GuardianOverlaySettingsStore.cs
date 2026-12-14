using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class GuardianOverlaySettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public GuardianOverlaySettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public GuardianOverlayPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "GuardianOverlays");
            GuardianOverlayPreferences defaults = GuardianOverlayPreferences.Default;
            return new GuardianOverlayPreferences(
                UiSettingsJson.GetBool(settings, "EnableGuardianSites", defaults.EnableGuardianSites),
                UiSettingsJson.GetBool(settings, "AutoShowGuardianSummary", defaults.AutoShowGuardianSummary),
                UiSettingsJson.GetBool(settings, "AutoShowRamTah", defaults.AutoShowRamTah),
                UiSettingsJson.GetBool(
                    settings,
                    "SuppressForActiveBuildProjects",
                    defaults.SuppressForActiveBuildProjects
                ),
                UiSettingsJson.GetBool(settings, "AutoZoomNearObelisks", defaults.AutoZoomNearObelisks),
                UiSettingsJson.GetBool(settings, "AutoZoomInSrvTurret", defaults.AutoZoomInSrvTurret),
                UiSettingsJson.GetBool(settings, "ShowComponentMaterials", defaults.ShowComponentMaterials),
                UiSettingsJson.GetInt(settings, "OverlaySizeIndex", defaults.OverlaySizeIndex, 0, 4),
                UiSettingsJson.GetBool(settings, "DisableRuinsMeasurementGrid", defaults.DisableRuinsMeasurementGrid),
                UiSettingsJson.GetBool(settings, "DisableAerialAlignmentGrid", defaults.DisableAerialAlignmentGrid),
                UiSettingsJson.GetBool(settings, "ShowMapNotes", defaults.ShowMapNotes),
                UiSettingsJson.GetBool(settings, "ShowMapLegend", defaults.ShowMapLegend),
                UiSettingsJson.GetBool(
                    settings,
                    "AutoSelectNearestIncompleteMarker",
                    defaults.AutoSelectNearestIncompleteMarker
                )
            );
        });

    public void Save(GuardianOverlayPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "GuardianOverlays");
            settings["EnableGuardianSites"] = preferences.EnableGuardianSites;
            settings["AutoShowGuardianSummary"] = preferences.AutoShowGuardianSummary;
            settings["AutoShowRamTah"] = preferences.AutoShowRamTah;
            settings["SuppressForActiveBuildProjects"] = preferences.SuppressForActiveBuildProjects;
            settings["AutoZoomNearObelisks"] = preferences.AutoZoomNearObelisks;
            settings["AutoZoomInSrvTurret"] = preferences.AutoZoomInSrvTurret;
            settings["ShowComponentMaterials"] = preferences.ShowComponentMaterials;
            settings["OverlaySizeIndex"] = Math.Clamp(preferences.OverlaySizeIndex, 0, 4);
            settings["DisableRuinsMeasurementGrid"] = preferences.DisableRuinsMeasurementGrid;
            settings["DisableAerialAlignmentGrid"] = preferences.DisableAerialAlignmentGrid;
            settings["ShowMapNotes"] = preferences.ShowMapNotes;
            settings["ShowMapLegend"] = preferences.ShowMapLegend;
            settings["AutoSelectNearestIncompleteMarker"] = preferences.AutoSelectNearestIncompleteMarker;
        });
    }
}

public sealed record GuardianOverlayPreferences(
    bool EnableGuardianSites,
    bool AutoShowGuardianSummary,
    bool AutoShowRamTah,
    bool SuppressForActiveBuildProjects,
    bool AutoZoomNearObelisks,
    bool AutoZoomInSrvTurret,
    bool ShowComponentMaterials,
    int OverlaySizeIndex,
    bool DisableRuinsMeasurementGrid,
    bool DisableAerialAlignmentGrid,
    bool ShowMapNotes = true,
    bool ShowMapLegend = true,
    bool AutoSelectNearestIncompleteMarker = false
)
{
    public static GuardianOverlayPreferences Default { get; } =
        new(
            EnableGuardianSites: true,
            AutoShowGuardianSummary: true,
            AutoShowRamTah: true,
            SuppressForActiveBuildProjects: false,
            AutoZoomNearObelisks: true,
            AutoZoomInSrvTurret: false,
            ShowComponentMaterials: false,
            OverlaySizeIndex: 0,
            DisableRuinsMeasurementGrid: false,
            DisableAerialAlignmentGrid: false,
            ShowMapNotes: true,
            ShowMapLegend: true,
            AutoSelectNearestIncompleteMarker: false
        );
}
