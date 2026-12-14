using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class SystemSurveySettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public SystemSurveySettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public SystemSurveyPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "SystemSurvey");
            SystemSurveyPreferences defaults = SystemSurveyPreferences.Default;
            return new SystemSurveyPreferences(
                UiSettingsJson.GetBool(settings, "AutoShowBodyInfo", defaults.AutoShowBodyInfo),
                UiSettingsJson.GetBool(settings, "ShowBodyInfoInSystemMap", defaults.ShowBodyInfoInSystemMap),
                UiSettingsJson.GetInt(
                    settings,
                    "BodyInformationPreviewExtensionSeconds",
                    defaults.BodyInformationPreviewExtensionSeconds,
                    0,
                    600
                ),
                UiSettingsJson.GetInt(
                    settings,
                    "BodyPredictionPreviewExtensionSeconds",
                    defaults.BodyPredictionPreviewExtensionSeconds,
                    0,
                    600
                ),
                UiSettingsJson.GetBool(settings, "ShowBodyInfoInOrbit", defaults.ShowBodyInfoInOrbit),
                UiSettingsJson.GetBool(settings, "ShowBodyInfoAtSurface", defaults.ShowBodyInfoAtSurface),
                UiSettingsJson.GetBool(settings, "HideBodyInfoInBubble", defaults.HideBodyInfoInBubble),
                UiSettingsJson.GetInt(settings, "BodyInfoBubbleSizeLy", defaults.BodyInfoBubbleSizeLy, 0),
                UiSettingsJson.GetBool(settings, "HideBodyInfoMaterials", defaults.HideBodyInfoMaterials),
                UiSettingsJson.GetBool(settings, "AutoShowFlightWarnings", defaults.AutoShowFlightWarnings),
                UiSettingsJson.GetDouble(settings, "HighGravityWarningLevel", defaults.HighGravityWarningLevel, 0, 50),
                UiSettingsJson.GetBool(settings, "UseExternalData", defaults.UseExternalData),
                UiSettingsJson.GetBool(settings, "UseExternalBioData", defaults.UseExternalBioData),
                UiSettingsJson.GetBool(settings, "AutoShowBioSystem", defaults.AutoShowBioSystem),
                UiSettingsJson.GetBool(settings, "AutoShowBioStatus", defaults.AutoShowBioStatus),
                UiSettingsJson.GetBool(settings, "AutoHideBioPlotOnRepeat", defaults.AutoHideBioPlotOnRepeat),
                UiSettingsJson.GetBool(
                    settings,
                    "KeepBioPlottersVisibleAfterDss",
                    defaults.KeepBioPlottersVisibleAfterDss
                ),
                UiSettingsJson.GetInt(
                    settings,
                    "BioPlotterDssDurationSeconds",
                    defaults.BioPlotterDssDurationSeconds,
                    0,
                    600
                ),
                UiSettingsJson.GetBool(settings, "AutoShowPriorScans", defaults.AutoShowPriorScans),
                UiSettingsJson.GetBool(settings, "SkipPriorScansLowValue", defaults.SkipPriorScansLowValue),
                UiSettingsJson.GetInt(settings, "PriorScanMinimumValue", defaults.PriorScanMinimumValue, 0),
                UiSettingsJson.GetBool(settings, "HideOwnCanonnSignals", defaults.HideOwnCanonnSignals),
                UiSettingsJson.GetBool(settings, "ShowCanonnSignalsOnRadar", defaults.ShowCanonnSignalsOnRadar),
                UiSettingsJson.GetBool(settings, "UseSmallCanonnRadarCircles", defaults.UseSmallCanonnRadarCircles),
                UiSettingsJson.GetBool(settings, "AutoShowSurfaceRadar", defaults.AutoShowSurfaceRadar),
                UiSettingsJson.GetBool(settings, "AutoShowMiniTrack", defaults.AutoShowMiniTrack),
                UiSettingsJson.GetInt(settings, "SurfaceRadarSize", defaults.SurfaceRadarSize, 0, 4),
                UiSettingsJson.GetBool(
                    settings,
                    "AutoHideSurfaceRadarWithoutLandingGear",
                    defaults.AutoHideSurfaceRadarWithoutLandingGear
                ),
                UiSettingsJson.GetBool(settings, "AutoRemoveTrackerOnSampling", defaults.AutoRemoveTrackerOnSampling),
                UiSettingsJson.GetBool(
                    settings,
                    "AutoRemoveTrackerOnFinalSample",
                    defaults.AutoRemoveTrackerOnFinalSample
                ),
                UiSettingsJson.GetBool(settings, "AutoTrackCompositionScans", defaults.AutoTrackCompositionScans),
                UiSettingsJson.GetBool(settings, "SkipAnalyzedCompositionScans", defaults.SkipAnalyzedCompositionScans),
                UiSettingsJson.GetBool(settings, "DrawBodyBiosOnlyWhenNear", defaults.DrawBodyBiosOnlyWhenNear),
                UiSettingsJson.GetBool(settings, "HighlightRegionalFirsts", defaults.HighlightRegionalFirsts),
                UiSettingsJson.GetBool(settings, "DimAnalyzedOrganisms", defaults.DimAnalyzedOrganisms),
                UiSettingsJson.GetBool(settings, "HideGeoCountInBioSystem", defaults.HideGeoCountInBioSystem),
                UiSettingsJson.GetBool(settings, "DisableBioPredictions", defaults.DisableBioPredictions),
                UiSettingsJson.GetBool(settings, "ShowTemperatureRangeDebug", defaults.ShowTemperatureRangeDebug),
                UiSettingsJson.GetBool(settings, "AutoShowLastFssBody", defaults.AutoShowLastFssBody),
                UiSettingsJson.GetBool(settings, "AutoShowFssInfo", defaults.AutoShowFssInfo),
                UiSettingsJson.GetBool(settings, "ShowFssInfoInSystemMap", defaults.ShowFssInfoInSystemMap),
                UiSettingsJson.GetInt(settings, "FssBodiesBeforeScrolling", defaults.FssBodiesBeforeScrolling, 1, 20),
                UiSettingsJson.GetBool(settings, "ShowFssInfoInNavigationPanel", defaults.ShowFssInfoInNavigationPanel),
                UiSettingsJson.GetBool(settings, "AutoShowSystemStatus", defaults.AutoShowSystemStatus),
                UiSettingsJson.GetBool(settings, "HideGeoCount", defaults.HideGeoCount),
                UiSettingsJson.GetInt(settings, "FssBodyValueFloor", defaults.FssBodyValueFloor, 0),
                UiSettingsJson.GetBool(settings, "HighlightDssCandidates", defaults.HighlightDssCandidates),
                UiSettingsJson.GetInt(settings, "DssValueFloor", defaults.DssValueFloor, 0),
                UiSettingsJson.GetBool(settings, "SkipDistantDssCandidates", defaults.SkipDistantDssCandidates),
                UiSettingsJson.GetInt(settings, "DssDistanceLimitLs", defaults.DssDistanceLimitLs, 0),
                UiSettingsJson.GetBool(settings, "SkipGasGiantsForDss", defaults.SkipGasGiantsForDss),
                UiSettingsJson.GetBool(settings, "SkipRingsForDss", defaults.SkipRingsForDss),
                UiSettingsJson.GetBool(settings, "ShowNonBodySignals", defaults.ShowNonBodySignals),
                GetFssTuningDetectorSettings(
                    UiSettingsJson.GetSection(settings, "FssTuningDetector"),
                    defaults.FssTuningDetector
                ),
                UiSettingsJson.GetBool(
                    settings,
                    "SuppressForActiveBuildProjects",
                    defaults.SuppressForActiveBuildProjects
                ),
                UiSettingsJson.GetBool(
                    settings,
                    "ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn",
                    defaults.ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn
                )
            );
        });

    public void Save(SystemSurveyPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "SystemSurvey");
            settings["AutoShowBodyInfo"] = preferences.AutoShowBodyInfo;
            settings["ShowBodyInfoInSystemMap"] = preferences.ShowBodyInfoInSystemMap;
            settings["BodyInformationPreviewExtensionSeconds"] = preferences.BodyInformationPreviewExtensionSeconds;
            settings["BodyPredictionPreviewExtensionSeconds"] = preferences.BodyPredictionPreviewExtensionSeconds;
            settings["ShowBodyInfoInOrbit"] = preferences.ShowBodyInfoInOrbit;
            settings["ShowBodyInfoAtSurface"] = preferences.ShowBodyInfoAtSurface;
            settings["HideBodyInfoInBubble"] = preferences.HideBodyInfoInBubble;
            settings["BodyInfoBubbleSizeLy"] = preferences.BodyInfoBubbleSizeLy;
            settings["HideBodyInfoMaterials"] = preferences.HideBodyInfoMaterials;
            settings["AutoShowFlightWarnings"] = preferences.AutoShowFlightWarnings;
            settings["HighGravityWarningLevel"] = preferences.HighGravityWarningLevel;
            settings["UseExternalData"] = preferences.UseExternalData;
            settings["UseExternalBioData"] = preferences.UseExternalBioData;
            settings["AutoShowBioSystem"] = preferences.AutoShowBioSystem;
            settings["AutoShowBioStatus"] = preferences.AutoShowBioStatus;
            settings["AutoHideBioPlotOnRepeat"] = preferences.AutoHideBioPlotOnRepeat;
            settings["KeepBioPlottersVisibleAfterDss"] = preferences.KeepBioPlottersVisibleAfterDss;
            settings["BioPlotterDssDurationSeconds"] = preferences.BioPlotterDssDurationSeconds;
            settings["AutoShowPriorScans"] = preferences.AutoShowPriorScans;
            settings["SkipPriorScansLowValue"] = preferences.SkipPriorScansLowValue;
            settings["PriorScanMinimumValue"] = preferences.PriorScanMinimumValue;
            settings["HideOwnCanonnSignals"] = preferences.HideOwnCanonnSignals;
            settings["ShowCanonnSignalsOnRadar"] = preferences.ShowCanonnSignalsOnRadar;
            settings["UseSmallCanonnRadarCircles"] = preferences.UseSmallCanonnRadarCircles;
            settings["AutoShowSurfaceRadar"] = preferences.AutoShowSurfaceRadar;
            settings["AutoShowMiniTrack"] = preferences.AutoShowMiniTrack;
            settings["SurfaceRadarSize"] = preferences.SurfaceRadarSize;
            settings["AutoHideSurfaceRadarWithoutLandingGear"] = preferences.AutoHideSurfaceRadarWithoutLandingGear;
            settings["AutoRemoveTrackerOnSampling"] = preferences.AutoRemoveTrackerOnSampling;
            settings["AutoRemoveTrackerOnFinalSample"] = preferences.AutoRemoveTrackerOnFinalSample;
            settings["AutoTrackCompositionScans"] = preferences.AutoTrackCompositionScans;
            settings["SkipAnalyzedCompositionScans"] = preferences.SkipAnalyzedCompositionScans;
            settings["DrawBodyBiosOnlyWhenNear"] = preferences.DrawBodyBiosOnlyWhenNear;
            settings["HighlightRegionalFirsts"] = preferences.HighlightRegionalFirsts;
            settings["DimAnalyzedOrganisms"] = preferences.DimAnalyzedOrganisms;
            settings["HideGeoCountInBioSystem"] = preferences.HideGeoCountInBioSystem;
            settings["DisableBioPredictions"] = preferences.DisableBioPredictions;
            settings["ShowTemperatureRangeDebug"] = preferences.ShowTemperatureRangeDebug;
            settings["AutoShowLastFssBody"] = preferences.AutoShowLastFssBody;
            settings["AutoShowFssInfo"] = preferences.AutoShowFssInfo;
            settings["ShowFssInfoInSystemMap"] = preferences.ShowFssInfoInSystemMap;
            settings["FssBodiesBeforeScrolling"] = preferences.FssBodiesBeforeScrolling;
            settings["ShowFssInfoInNavigationPanel"] = preferences.ShowFssInfoInNavigationPanel;
            settings["AutoShowSystemStatus"] = preferences.AutoShowSystemStatus;
            settings["HideGeoCount"] = preferences.HideGeoCount;
            settings["FssBodyValueFloor"] = preferences.FssBodyValueFloor;
            settings["HighlightDssCandidates"] = preferences.HighlightDssCandidates;
            settings["DssValueFloor"] = preferences.DssValueFloor;
            settings["SkipDistantDssCandidates"] = preferences.SkipDistantDssCandidates;
            settings["DssDistanceLimitLs"] = preferences.DssDistanceLimitLs;
            settings["SkipGasGiantsForDss"] = preferences.SkipGasGiantsForDss;
            settings["SkipRingsForDss"] = preferences.SkipRingsForDss;
            settings["ShowNonBodySignals"] = preferences.ShowNonBodySignals;
            settings["SuppressForActiveBuildProjects"] = preferences.SuppressForActiveBuildProjects;
            settings["ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn"] =
                preferences.ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn;
            WriteFssTuningDetectorSettings(settings, preferences.FssTuningDetector);
        });
    }

    private static FssTuningDetectorSettings GetFssTuningDetectorSettings(
        JsonObject? source,
        FssTuningDetectorSettings fallback
    )
    {
        return new FssTuningDetectorSettings(
            UiSettingsJson.GetBool(source, "Enabled", fallback.Enabled),
            UiSettingsJson.GetBool(source, "SaveDiagnosticImages", fallback.SaveDiagnosticImages),
            GetFssPixelColor(UiSettingsJson.GetSection(source, "YellowBar"), fallback.YellowBar),
            UiSettingsJson.GetInt(source, "YellowHorizontalTolerance", fallback.YellowHorizontalTolerance, 0, 255),
            GetFssPixelColor(UiSettingsJson.GetSection(source, "BlackArea"), fallback.BlackArea),
            GetFssPixelColor(UiSettingsJson.GetSection(source, "WhiteText"), fallback.WhiteText),
            GetFssPixelColor(UiSettingsJson.GetSection(source, "YellowText"), fallback.YellowText)
        );
    }

    private static FssPixelColor GetFssPixelColor(JsonObject? source, FssPixelColor fallback)
    {
        return new FssPixelColor(
            UiSettingsJson.GetInt(source, "Red", fallback.Red, 0, 255),
            UiSettingsJson.GetInt(source, "Green", fallback.Green, 0, 255),
            UiSettingsJson.GetInt(source, "Blue", fallback.Blue, 0, 255),
            UiSettingsJson.GetInt(source, "Tolerance", fallback.Tolerance, 0, 255)
        );
    }

    private static void WriteFssTuningDetectorSettings(JsonObject settings, FssTuningDetectorSettings preferences)
    {
        JsonObject detector = UiSettingsJson.GetOrCreateSection(settings, "FssTuningDetector");
        detector["Enabled"] = preferences.Enabled;
        detector["SaveDiagnosticImages"] = preferences.SaveDiagnosticImages;
        detector["YellowHorizontalTolerance"] = preferences.YellowHorizontalTolerance;
        WriteFssPixelColor(detector, "YellowBar", preferences.YellowBar);
        WriteFssPixelColor(detector, "BlackArea", preferences.BlackArea);
        WriteFssPixelColor(detector, "WhiteText", preferences.WhiteText);
        WriteFssPixelColor(detector, "YellowText", preferences.YellowText);
    }

    private static void WriteFssPixelColor(JsonObject detector, string propertyName, FssPixelColor color)
    {
        JsonObject target = UiSettingsJson.GetOrCreateSection(detector, propertyName);
        target["Red"] = color.Red;
        target["Green"] = color.Green;
        target["Blue"] = color.Blue;
        target["Tolerance"] = color.Tolerance;
    }
}

public sealed record SystemSurveyPreferences(
    bool AutoShowBodyInfo,
    bool ShowBodyInfoInSystemMap,
    int BodyInformationPreviewExtensionSeconds,
    int BodyPredictionPreviewExtensionSeconds,
    bool ShowBodyInfoInOrbit,
    bool ShowBodyInfoAtSurface,
    bool HideBodyInfoInBubble,
    int BodyInfoBubbleSizeLy,
    bool HideBodyInfoMaterials,
    bool AutoShowFlightWarnings,
    double HighGravityWarningLevel,
    bool UseExternalData,
    bool UseExternalBioData,
    bool AutoShowBioSystem,
    bool AutoShowBioStatus,
    bool AutoHideBioPlotOnRepeat,
    bool KeepBioPlottersVisibleAfterDss,
    int BioPlotterDssDurationSeconds,
    bool AutoShowPriorScans,
    bool SkipPriorScansLowValue,
    int PriorScanMinimumValue,
    bool HideOwnCanonnSignals,
    bool ShowCanonnSignalsOnRadar,
    bool UseSmallCanonnRadarCircles,
    bool AutoShowSurfaceRadar,
    bool AutoShowMiniTrack,
    int SurfaceRadarSize,
    bool AutoHideSurfaceRadarWithoutLandingGear,
    bool AutoRemoveTrackerOnSampling,
    bool AutoRemoveTrackerOnFinalSample,
    bool AutoTrackCompositionScans,
    bool SkipAnalyzedCompositionScans,
    bool DrawBodyBiosOnlyWhenNear,
    bool HighlightRegionalFirsts,
    bool DimAnalyzedOrganisms,
    bool HideGeoCountInBioSystem,
    bool DisableBioPredictions,
    bool ShowTemperatureRangeDebug,
    bool AutoShowLastFssBody,
    bool AutoShowFssInfo,
    bool ShowFssInfoInSystemMap,
    int FssBodiesBeforeScrolling,
    bool ShowFssInfoInNavigationPanel,
    bool AutoShowSystemStatus,
    bool HideGeoCount,
    int FssBodyValueFloor,
    bool HighlightDssCandidates,
    int DssValueFloor,
    bool SkipDistantDssCandidates,
    int DssDistanceLimitLs,
    bool SkipGasGiantsForDss,
    bool SkipRingsForDss,
    bool ShowNonBodySignals,
    FssTuningDetectorSettings FssTuningDetector,
    bool SuppressForActiveBuildProjects = false,
    bool ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn = false
)
{
    public static SystemSurveyPreferences Default { get; } =
        new(
            AutoShowBodyInfo: true,
            ShowBodyInfoInSystemMap: true,
            BodyInformationPreviewExtensionSeconds: 0,
            BodyPredictionPreviewExtensionSeconds: 0,
            ShowBodyInfoInOrbit: true,
            ShowBodyInfoAtSurface: false,
            HideBodyInfoInBubble: true,
            BodyInfoBubbleSizeLy: 200,
            HideBodyInfoMaterials: false,
            AutoShowFlightWarnings: true,
            HighGravityWarningLevel: 1,
            UseExternalData: true,
            UseExternalBioData: false,
            AutoShowBioSystem: true,
            AutoShowBioStatus: true,
            AutoHideBioPlotOnRepeat: true,
            KeepBioPlottersVisibleAfterDss: true,
            BioPlotterDssDurationSeconds: 120,
            AutoShowPriorScans: true,
            SkipPriorScansLowValue: false,
            PriorScanMinimumValue: 1_000_000,
            HideOwnCanonnSignals: true,
            ShowCanonnSignalsOnRadar: true,
            UseSmallCanonnRadarCircles: true,
            AutoShowSurfaceRadar: true,
            AutoShowMiniTrack: false,
            SurfaceRadarSize: 3,
            AutoHideSurfaceRadarWithoutLandingGear: false,
            AutoRemoveTrackerOnSampling: true,
            AutoRemoveTrackerOnFinalSample: false,
            AutoTrackCompositionScans: true,
            SkipAnalyzedCompositionScans: true,
            DrawBodyBiosOnlyWhenNear: true,
            HighlightRegionalFirsts: false,
            DimAnalyzedOrganisms: true,
            HideGeoCountInBioSystem: false,
            DisableBioPredictions: false,
            ShowTemperatureRangeDebug: false,
            AutoShowLastFssBody: true,
            AutoShowFssInfo: true,
            ShowFssInfoInSystemMap: false,
            FssBodiesBeforeScrolling: 4,
            ShowFssInfoInNavigationPanel: false,
            AutoShowSystemStatus: true,
            HideGeoCount: false,
            FssBodyValueFloor: 10_000,
            HighlightDssCandidates: true,
            DssValueFloor: 1_000_000,
            SkipDistantDssCandidates: false,
            DssDistanceLimitLs: 100_000,
            SkipGasGiantsForDss: true,
            SkipRingsForDss: true,
            ShowNonBodySignals: false,
            FssTuningDetector: FssTuningDetectorSettings.Default,
            SuppressForActiveBuildProjects: false,
            ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn: false
        );
}

public sealed record FssTuningDetectorSettings(
    bool Enabled,
    bool SaveDiagnosticImages,
    FssPixelColor YellowBar,
    int YellowHorizontalTolerance,
    FssPixelColor BlackArea,
    FssPixelColor WhiteText,
    FssPixelColor YellowText
)
{
    public static FssTuningDetectorSettings Default { get; } =
        new(
            Enabled: true,
            SaveDiagnosticImages: false,
            YellowBar: new FssPixelColor(193, 156, 65, 60),
            YellowHorizontalTolerance: 100,
            BlackArea: new FssPixelColor(0, 0, 0, 30),
            WhiteText: new FssPixelColor(255, 255, 255, 50),
            YellowText: new FssPixelColor(233, 197, 24, 50)
        );
}

public sealed record FssPixelColor(int Red, int Green, int Blue, int Tolerance);
