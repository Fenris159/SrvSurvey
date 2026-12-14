using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class HumanSiteSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public HumanSiteSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public HumanSitePreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "HumanSite");
            HumanSitePreferences defaults = HumanSitePreferences.Default;
            return new HumanSitePreferences(
                UiSettingsJson.GetBool(settings, "AutoShow", defaults.AutoShow),
                UiSettingsJson.GetInt(settings, "Width", defaults.Width, 320, 1600),
                UiSettingsJson.GetInt(settings, "Height", defaults.Height, 320, 1400),
                UiSettingsJson.GetDouble(settings, "ShipZoom", defaults.ShipZoom, 0.2, 15),
                UiSettingsJson.GetDouble(settings, "SrvZoom", defaults.SrvZoom, 0.2, 15),
                UiSettingsJson.GetDouble(settings, "FootZoom", defaults.FootZoom, 0.2, 15),
                UiSettingsJson.GetBool(settings, "AutoZoomInside", defaults.AutoZoomInside),
                UiSettingsJson.GetDouble(settings, "InsideZoom", defaults.InsideZoom, 0.2, 15),
                UiSettingsJson.GetBool(settings, "AutoZoomTool", defaults.AutoZoomTool),
                UiSettingsJson.GetDouble(settings, "ToolZoom", defaults.ToolZoom, 0.2, 15),
                UiSettingsJson.GetBool(settings, "ShowMedkits", defaults.ShowMedkits),
                UiSettingsJson.GetBool(settings, "ShowBatteries", defaults.ShowBatteries),
                UiSettingsJson.GetBool(settings, "ShowDataTerminals", defaults.ShowDataTerminals),
                UiSettingsJson.GetBool(settings, "ShowCollectedMaterials", defaults.ShowCollectedMaterials),
                UiSettingsJson.GetBool(settings, "TrackMaterialCollection", defaults.TrackMaterialCollection),
                UiSettingsJson.GetBool(
                    settings,
                    "SuppressForActiveBuildProjects",
                    defaults.SuppressForActiveBuildProjects
                )
            );
        });

    public void Save(HumanSitePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "HumanSite");
            settings["AutoShow"] = preferences.AutoShow;
            settings["Width"] = preferences.Width;
            settings["Height"] = preferences.Height;
            settings["ShipZoom"] = preferences.ShipZoom;
            settings["SrvZoom"] = preferences.SrvZoom;
            settings["FootZoom"] = preferences.FootZoom;
            settings["AutoZoomInside"] = preferences.AutoZoomInside;
            settings["InsideZoom"] = preferences.InsideZoom;
            settings["AutoZoomTool"] = preferences.AutoZoomTool;
            settings["ToolZoom"] = preferences.ToolZoom;
            settings["ShowMedkits"] = preferences.ShowMedkits;
            settings["ShowBatteries"] = preferences.ShowBatteries;
            settings["ShowDataTerminals"] = preferences.ShowDataTerminals;
            settings["ShowCollectedMaterials"] = preferences.ShowCollectedMaterials;
            settings["TrackMaterialCollection"] = preferences.TrackMaterialCollection;
            settings["SuppressForActiveBuildProjects"] = preferences.SuppressForActiveBuildProjects;
        });
    }
}

public sealed record HumanSitePreferences(
    bool AutoShow,
    int Width,
    int Height,
    double ShipZoom,
    double SrvZoom,
    double FootZoom,
    bool AutoZoomInside,
    double InsideZoom,
    bool AutoZoomTool,
    double ToolZoom,
    bool ShowMedkits,
    bool ShowBatteries,
    bool ShowDataTerminals,
    bool ShowCollectedMaterials,
    bool TrackMaterialCollection,
    bool SuppressForActiveBuildProjects
)
{
    public static HumanSitePreferences Default { get; } =
        new(
            AutoShow: true,
            Width: 500,
            Height: 600,
            ShipZoom: 1,
            SrvZoom: 1.5,
            FootZoom: 2,
            AutoZoomInside: true,
            InsideZoom: 4,
            AutoZoomTool: true,
            ToolZoom: 6,
            ShowMedkits: true,
            ShowBatteries: true,
            ShowDataTerminals: true,
            ShowCollectedMaterials: true,
            TrackMaterialCollection: false,
            SuppressForActiveBuildProjects: true
        );
}
