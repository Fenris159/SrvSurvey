using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class SystemSurveyViewModel : INotifyPropertyChanged
{
    private const int BodyInformationPreviewBaseSeconds = 3;
    private const double FssBodyRowExtent = 37;
    private const string NoticeableGravityNote = "Need more care with vertical thrust";
    private const string ChallengingGravityNote = "Easy to bounce or flip if you tap down-thrust";
    private const string HighRiskGravityNote = "Requires proper technique; hard impacts common";
    private const string ExtremeGravityNote = "Very unforgiving; small mistakes = hull damage or death";
    private const string OrganicCodexCategory = "$Codex_SubCategory_Organic_Structures;";
    private static readonly StringComparer FssBodyNameComparer = StringComparer.Create(
        CultureInfo.InvariantCulture,
        CompareOptions.IgnoreCase | CompareOptions.NumericOrdering
    );
    private static readonly GalacticCoordinate Sol = new(0, 0, 0);
    private static readonly IReadOnlyDictionary<
        int,
        IReadOnlyList<CanonnSurfaceBiologySignal>
    > EmptyCanonnBiologySignals = new Dictionary<int, IReadOnlyList<CanonnSurfaceBiologySignal>>();
    private static readonly FlightWarningLevel NoticeableFlightWarning = CreateFlightWarningLevel(
        "#FFD700",
        NoticeableGravityNote
    );
    private static readonly FlightWarningLevel ChallengingFlightWarning = CreateFlightWarningLevel(
        "#FFA500",
        ChallengingGravityNote
    );
    private static readonly FlightWarningLevel HighRiskFlightWarning = CreateFlightWarningLevel(
        "#FF4500",
        HighRiskGravityNote
    );
    private static readonly FlightWarningLevel ExtremeFlightWarning = CreateFlightWarningLevel(
        "#DC143C",
        ExtremeGravityNote,
        true
    );

    private readonly SystemSurveySettingsStore settingsStore;
    private readonly SystemScanState state;
    private readonly ExobiologyReferenceCatalog biologyCatalog;
    private readonly BiologyCriteriaCatalog biologyCriteria;
    private readonly BiologyPredictionEvaluator biologyPredictionEvaluator;
    private readonly RegionalCodexCandidateCatalog regionalCodexCandidates;
    private readonly Func<DateTimeOffset> utcNow;
    private EliteStatus? status;
    private string? activeSrvType;
    private string? parkedSrvType;
    private string? musicTrack;
    private ExobiologySnapshot exobiology = ExobiologySnapshot.Empty;
    private BiologyDiscoveryContext biologyDiscoveryContext = BiologyDiscoveryContext.Unavailable;
    private SystemScanSnapshot snapshot = SystemScanSnapshot.Empty;
    private IReadOnlyList<FssBodyRowViewModel> fssBodies = [];
    private IReadOnlyList<SurveyBodyReferenceViewModel> dssBodies = [];
    private IReadOnlyList<SurveyBodyReferenceViewModel> biologicalBodies = [];
    private HashSet<int> canonnBiologyBodyIds = [];
    private Dictionary<int, IReadOnlyList<CanonnSurfaceBiologySignal>> canonnBiologySignalsByBodyId = [];
    private bool hasCanonnSystemData;
    private BodyInformationViewModel? bodyInformation;
    private BiologySurveyViewModel? biologySurvey;
    private BiologyStatusViewModel? biologyStatus;
    private BiologyCodexNotificationViewModel? biologyCodexNotification;
    private long? latestBiologyEntryId;
    private bool autoShowBodyInfo;
    private bool showBodyInfoInSystemMap;
    private int bodyInformationPreviewExtensionSeconds;
    private int bodyPredictionPreviewExtensionSeconds;
    private bool showBodyInfoInOrbit;
    private bool showBodyInfoAtSurface;
    private bool hideBodyInfoInBubble;
    private int bodyInfoBubbleSizeLy;
    private bool hideBodyInfoMaterials;
    private bool autoShowFlightWarnings;
    private double highGravityWarningLevel;
    private bool useExternalData;
    private bool useExternalBioData;
    private bool autoShowBioSystem;
    private bool autoShowBioStatus;
    private bool autoHideBioPlotOnRepeat;
    private bool keepBioPlottersVisibleAfterDss;
    private int bioPlotterDssDurationSeconds;
    private bool autoShowPriorScans;
    private bool skipPriorScansLowValue;
    private int priorScanMinimumValue;
    private bool hideOwnCanonnSignals;
    private bool showCanonnSignalsOnRadar;
    private bool useSmallCanonnRadarCircles;
    private bool autoShowSurfaceRadar;
    private bool autoShowMiniTrack;
    private bool showSurfaceRadarOnlyWhenGeneticSamplerDrawn;
    private int surfaceRadarSize;
    private bool autoHideSurfaceRadarWithoutLandingGear;
    private bool autoRemoveTrackerOnSampling;
    private bool autoRemoveTrackerOnFinalSample;
    private bool autoTrackCompositionScans;
    private bool skipAnalyzedCompositionScans;
    private bool drawBodyBiosOnlyWhenNear;
    private bool highlightRegionalFirsts;
    private bool dimAnalyzedOrganisms;
    private bool hideGeoCountInBioSystem;
    private bool disableBioPredictions;
    private bool showTemperatureRangeDebug;
    private bool autoShowLastFssBody;
    private bool autoShowFssInfo;
    private bool showFssInfoInSystemMap;
    private int fssBodiesBeforeScrolling;
    private bool showFssInfoInNavigationPanel;
    private bool autoShowSystemStatus;
    private bool hideGeoCount;
    private int fssBodyValueFloor;
    private bool highlightDssCandidates;
    private int dssValueFloor;
    private bool skipDistantDssCandidates;
    private int dssDistanceLimitLs;
    private bool skipGasGiantsForDss;
    private bool skipRingsForDss;
    private bool showNonBodySignals;
    private bool suppressForActiveBuildProjects;
    private bool hasActiveBuildProjects;
    private FssTuningDetectorSettings fssTuningDetector = FssTuningDetectorSettings.Default;
    private BiologyRewardThresholds biologyRewardThresholds;
    private bool forceShowFssInfo;
    private bool manuallyHideFssInfo;
    private bool forceShowBodyInfo;
    private bool manuallyHideBodyInfo;
    private bool suppressBiologyOverlaysForRepeatVisit;
    private bool fsdJumping;
    private int? bodyInformationMapSelectionBodyId;
    private int? timedBodyInformationBodyId;
    private DateTimeOffset timedBodyInformationExpiresAt;
    private int? timedBiologyBodyId;
    private DateTimeOffset timedBiologyStartedAt;
    private DateTimeOffset timedBiologyExpiresAt;
    private DateTimeOffset lastDssCompletedAt;
    private bool dssVisibilityWindowWasActive;
    private string settingsStatus = string.Empty;
    private FssTuningDetectionState fssTuningState;
    private DateTimeOffset lastFssTuningScanAt;
    private long fssTuningRevision;
    private string fssTuningDetectorStatus = string.Empty;
    private IReadOnlyList<BiologySignalRewardBandViewModel>? editorLastFssRewardBands;
    private string? editorLastFssRewardText;
    private string? editorFlightWarningText;
    private double? editorFlightWarningGravity;

    public SystemSurveyViewModel(
        SystemSurveySettingsStore settingsStore,
        SystemScanState? state = null,
        ExobiologyReferenceCatalog? biologyCatalog = null,
        Func<DateTimeOffset>? utcNow = null,
        BiologyRewardThresholds? biologyRewardThresholds = null,
        BiologyCriteriaCatalog? biologyCriteria = null,
        RegionalCodexCandidateCatalog? regionalCodexCandidates = null
    )
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.state = state ?? new SystemScanState();
        this.biologyCatalog = biologyCatalog ?? ExobiologyReferenceCatalog.LoadEmbedded();
        this.biologyCriteria = biologyCriteria ?? BiologyCriteriaCatalog.LoadEmbedded();
        biologyPredictionEvaluator = new BiologyPredictionEvaluator(this.biologyCriteria);
        this.regionalCodexCandidates = regionalCodexCandidates ?? RegionalCodexCandidateCatalog.Empty;
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        this.biologyRewardThresholds = biologyRewardThresholds ?? BiologyRewardThresholds.Default;
        SystemSurveyPreferences preferences = settingsStore.Load();
        autoShowBodyInfo = preferences.AutoShowBodyInfo;
        showBodyInfoInSystemMap = preferences.ShowBodyInfoInSystemMap;
        bodyInformationPreviewExtensionSeconds = preferences.BodyInformationPreviewExtensionSeconds;
        bodyPredictionPreviewExtensionSeconds = preferences.BodyPredictionPreviewExtensionSeconds;
        showBodyInfoInOrbit = preferences.ShowBodyInfoInOrbit;
        showBodyInfoAtSurface = preferences.ShowBodyInfoAtSurface;
        hideBodyInfoInBubble = preferences.HideBodyInfoInBubble;
        bodyInfoBubbleSizeLy = preferences.BodyInfoBubbleSizeLy;
        hideBodyInfoMaterials = preferences.HideBodyInfoMaterials;
        autoShowFlightWarnings = preferences.AutoShowFlightWarnings;
        highGravityWarningLevel = preferences.HighGravityWarningLevel;
        useExternalData = preferences.UseExternalData;
        useExternalBioData = preferences.UseExternalBioData;
        autoShowBioSystem = preferences.AutoShowBioSystem;
        autoShowBioStatus = preferences.AutoShowBioStatus;
        autoHideBioPlotOnRepeat = preferences.AutoHideBioPlotOnRepeat;
        keepBioPlottersVisibleAfterDss = preferences.KeepBioPlottersVisibleAfterDss;
        bioPlotterDssDurationSeconds = preferences.BioPlotterDssDurationSeconds;
        autoShowPriorScans = preferences.AutoShowPriorScans;
        skipPriorScansLowValue = preferences.SkipPriorScansLowValue;
        priorScanMinimumValue = preferences.PriorScanMinimumValue;
        hideOwnCanonnSignals = preferences.HideOwnCanonnSignals;
        showCanonnSignalsOnRadar = preferences.ShowCanonnSignalsOnRadar;
        useSmallCanonnRadarCircles = preferences.UseSmallCanonnRadarCircles;
        autoShowSurfaceRadar = preferences.AutoShowSurfaceRadar;
        autoShowMiniTrack = preferences.AutoShowMiniTrack;
        showSurfaceRadarOnlyWhenGeneticSamplerDrawn = preferences.ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn;
        surfaceRadarSize = preferences.SurfaceRadarSize;
        autoHideSurfaceRadarWithoutLandingGear = preferences.AutoHideSurfaceRadarWithoutLandingGear;
        autoRemoveTrackerOnSampling = preferences.AutoRemoveTrackerOnSampling;
        autoRemoveTrackerOnFinalSample = preferences.AutoRemoveTrackerOnFinalSample;
        autoTrackCompositionScans = preferences.AutoTrackCompositionScans;
        skipAnalyzedCompositionScans = preferences.SkipAnalyzedCompositionScans;
        drawBodyBiosOnlyWhenNear = preferences.DrawBodyBiosOnlyWhenNear;
        highlightRegionalFirsts = preferences.HighlightRegionalFirsts;
        dimAnalyzedOrganisms = preferences.DimAnalyzedOrganisms;
        hideGeoCountInBioSystem = preferences.HideGeoCountInBioSystem;
        disableBioPredictions = preferences.DisableBioPredictions;
        showTemperatureRangeDebug = preferences.ShowTemperatureRangeDebug;
        autoShowLastFssBody = preferences.AutoShowLastFssBody;
        autoShowFssInfo = preferences.AutoShowFssInfo;
        showFssInfoInSystemMap = preferences.ShowFssInfoInSystemMap;
        fssBodiesBeforeScrolling = preferences.FssBodiesBeforeScrolling;
        showFssInfoInNavigationPanel = preferences.ShowFssInfoInNavigationPanel;
        autoShowSystemStatus = preferences.AutoShowSystemStatus;
        hideGeoCount = preferences.HideGeoCount;
        fssBodyValueFloor = preferences.FssBodyValueFloor;
        highlightDssCandidates = preferences.HighlightDssCandidates;
        dssValueFloor = preferences.DssValueFloor;
        skipDistantDssCandidates = preferences.SkipDistantDssCandidates;
        dssDistanceLimitLs = preferences.DssDistanceLimitLs;
        skipGasGiantsForDss = preferences.SkipGasGiantsForDss;
        skipRingsForDss = preferences.SkipRingsForDss;
        showNonBodySignals = preferences.ShowNonBodySignals;
        fssTuningDetector = preferences.FssTuningDetector;
        suppressForActiveBuildProjects = preferences.SuppressForActiveBuildProjects;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ExobiologyReferenceCatalog BiologyReferenceCatalog => biologyCatalog;

    public IReadOnlyDictionary<int, IReadOnlyList<CanonnSurfaceBiologySignal>> ConfirmedExternalBiologySignals =>
        UseExternalData && AutoShowPriorScans ? canonnBiologySignalsByBodyId : EmptyCanonnBiologySignals;

    public BiologyCriteriaCatalog BiologyCriteriaCatalog => biologyCriteria;

    public BiologyPredictionEvaluator BiologyPredictionEvaluator => biologyPredictionEvaluator;

    public BiologyRewardThresholds BiologyRewardThresholds => biologyRewardThresholds;

    public void UpdateBiologyRewardThresholds(BiologyRewardThresholds value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (biologyRewardThresholds == value)
        {
            return;
        }

        biologyRewardThresholds = value;
        OnPropertyChanged(nameof(BiologyRewardThresholds));
        RefreshDisplay();
    }

    public bool AutoShowBodyInfo
    {
        get => autoShowBodyInfo;
        set => SetPreference(ref autoShowBodyInfo, value);
    }

    public bool ShowBodyInfoInSystemMap
    {
        get => showBodyInfoInSystemMap;
        set => SetPreference(ref showBodyInfoInSystemMap, value);
    }

    public int BodyInformationPreviewExtensionSeconds
    {
        get => bodyInformationPreviewExtensionSeconds;
        set => SetPreference(ref bodyInformationPreviewExtensionSeconds, Math.Clamp(value, 0, 600));
    }

    public int BodyPredictionPreviewExtensionSeconds
    {
        get => bodyPredictionPreviewExtensionSeconds;
        set => SetPreference(ref bodyPredictionPreviewExtensionSeconds, Math.Clamp(value, 0, 600));
    }

    public bool ShowBodyInfoInOrbit
    {
        get => showBodyInfoInOrbit;
        set => SetPreference(ref showBodyInfoInOrbit, value);
    }

    public bool ShowBodyInfoAtSurface
    {
        get => showBodyInfoAtSurface;
        set => SetPreference(ref showBodyInfoAtSurface, value);
    }

    public bool HideBodyInfoInBubble
    {
        get => hideBodyInfoInBubble;
        set => SetPreference(ref hideBodyInfoInBubble, value);
    }

    public int BodyInfoBubbleSizeLy
    {
        get => bodyInfoBubbleSizeLy;
        set => SetPreference(ref bodyInfoBubbleSizeLy, Math.Max(0, value));
    }

    public bool HideBodyInfoMaterials
    {
        get => hideBodyInfoMaterials;
        set
        {
            if (SetPreference(ref hideBodyInfoMaterials, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool AutoShowFlightWarnings
    {
        get => autoShowFlightWarnings;
        set => SetPreference(ref autoShowFlightWarnings, value);
    }

    public double HighGravityWarningLevel
    {
        get => highGravityWarningLevel;
        set
        {
            if (SetPreference(ref highGravityWarningLevel, double.IsFinite(value) ? Math.Clamp(value, 0, 50) : 1))
            {
                RefreshDisplay();
            }
        }
    }

    public bool UseExternalData
    {
        get => useExternalData;
        set
        {
            if (SetPreference(ref useExternalData, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool UseExternalBioData
    {
        get => useExternalBioData;
        set => SetPreference(ref useExternalBioData, value);
    }

    public bool AutoShowBioSystem
    {
        get => autoShowBioSystem;
        set => SetPreference(ref autoShowBioSystem, value);
    }

    public bool AutoShowBioStatus
    {
        get => autoShowBioStatus;
        set => SetPreference(ref autoShowBioStatus, value);
    }

    public bool SuppressForActiveBuildProjects
    {
        get => suppressForActiveBuildProjects;
        set => SetPreference(ref suppressForActiveBuildProjects, value);
    }

    public bool ShouldSuppressForActiveBuildProjects => SuppressForActiveBuildProjects && hasActiveBuildProjects;

    public void SetActiveBuildProjects(bool value)
    {
        if (hasActiveBuildProjects == value)
        {
            return;
        }

        hasActiveBuildProjects = value;
        OnPropertyChanged(nameof(ShouldSuppressForActiveBuildProjects));
        RaiseVisibilityProperties();
    }

    public bool AutoHideBioPlotOnRepeat
    {
        get => autoHideBioPlotOnRepeat;
        set => SetPreference(ref autoHideBioPlotOnRepeat, value);
    }

    public bool KeepBioPlottersVisibleAfterDss
    {
        get => keepBioPlottersVisibleAfterDss;
        set
        {
            if (SetPreference(ref keepBioPlottersVisibleAfterDss, value))
            {
                dssVisibilityWindowWasActive = IsWithinPostDssBiologyWindow;
                OnPropertyChanged(nameof(IsWithinPostDssBiologyWindow));
                RefreshDisplay();
                RaiseVisibilityProperties();
            }
        }
    }

    public int BioPlotterDssDurationSeconds
    {
        get => bioPlotterDssDurationSeconds;
        set
        {
            if (SetPreference(ref bioPlotterDssDurationSeconds, Math.Clamp(value, 0, 600)))
            {
                dssVisibilityWindowWasActive = IsWithinPostDssBiologyWindow;
                OnPropertyChanged(nameof(IsWithinPostDssBiologyWindow));
                RefreshDisplay();
                RaiseVisibilityProperties();
            }
        }
    }

    public bool IsWithinPostDssBiologyWindow =>
        KeepBioPlottersVisibleAfterDss
        && BioPlotterDssDurationSeconds > 0
        && lastDssCompletedAt != default
        && (utcNow() - lastDssCompletedAt).TotalSeconds < BioPlotterDssDurationSeconds;

    public bool AreBiologyOverlaysSuppressedForRepeatVisit =>
        AutoHideBioPlotOnRepeat && suppressBiologyOverlaysForRepeatVisit;

    public bool AutoShowPriorScans
    {
        get => autoShowPriorScans;
        set
        {
            if (SetPreference(ref autoShowPriorScans, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool SkipPriorScansLowValue
    {
        get => skipPriorScansLowValue;
        set => SetPreference(ref skipPriorScansLowValue, value);
    }

    public int PriorScanMinimumValue
    {
        get => priorScanMinimumValue;
        set => SetPreference(ref priorScanMinimumValue, Math.Max(0, value));
    }

    public bool HideOwnCanonnSignals
    {
        get => hideOwnCanonnSignals;
        set => SetPreference(ref hideOwnCanonnSignals, value);
    }

    /// <summary>Controls Prior Scans panel availability; a visible panel always includes its radar.</summary>
    public bool ShowCanonnSignalsOnRadar
    {
        get => showCanonnSignalsOnRadar;
        set => SetPreference(ref showCanonnSignalsOnRadar, value);
    }

    public bool UseSmallCanonnRadarCircles
    {
        get => useSmallCanonnRadarCircles;
        set
        {
            if (SetPreference(ref useSmallCanonnRadarCircles, value))
            {
                OnPropertyChanged(nameof(UseBioSignalRadius));
            }
        }
    }

    /// <summary>
    /// Upstream radio option opposite of useSmallCirclesWithCanonn.
    /// </summary>
    public bool UseBioSignalRadius
    {
        get => !UseSmallCanonnRadarCircles;
        set
        {
            if (value)
            {
                UseSmallCanonnRadarCircles = false;
            }
        }
    }

    public bool AutoShowSurfaceRadar
    {
        get => autoShowSurfaceRadar;
        set => SetPreference(ref autoShowSurfaceRadar, value);
    }

    public bool AutoShowMiniTrack
    {
        get => autoShowMiniTrack;
        set => SetPreference(ref autoShowMiniTrack, value);
    }

    public bool ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn
    {
        get => showSurfaceRadarOnlyWhenGeneticSamplerDrawn;
        set => SetPreference(ref showSurfaceRadarOnlyWhenGeneticSamplerDrawn, value);
    }

    public bool IsGeneticSamplerDrawn => CurrentStatus?.IsGeneticSamplerDrawn == true;

    public int SurfaceRadarSize
    {
        get => surfaceRadarSize;
        set => SetPreference(ref surfaceRadarSize, Math.Clamp(value, 0, 4));
    }

    public bool AutoHideSurfaceRadarWithoutLandingGear
    {
        get => autoHideSurfaceRadarWithoutLandingGear;
        set => SetPreference(ref autoHideSurfaceRadarWithoutLandingGear, value);
    }

    public bool AutoRemoveTrackerOnSampling
    {
        get => autoRemoveTrackerOnSampling;
        set => SetPreference(ref autoRemoveTrackerOnSampling, value);
    }

    public bool AutoRemoveTrackerOnFinalSample
    {
        get => autoRemoveTrackerOnFinalSample;
        set => SetPreference(ref autoRemoveTrackerOnFinalSample, value);
    }

    public bool AutoTrackCompositionScans
    {
        get => autoTrackCompositionScans;
        set => SetPreference(ref autoTrackCompositionScans, value);
    }

    public bool SkipAnalyzedCompositionScans
    {
        get => skipAnalyzedCompositionScans;
        set => SetPreference(ref skipAnalyzedCompositionScans, value);
    }

    public bool DrawBodyBiosOnlyWhenNear
    {
        get => drawBodyBiosOnlyWhenNear;
        set
        {
            if (SetPreference(ref drawBodyBiosOnlyWhenNear, value))
            {
                RefreshDisplay();
                RaiseVisibilityProperties();
            }
        }
    }

    public bool HighlightRegionalFirsts
    {
        get => highlightRegionalFirsts;
        set
        {
            if (SetPreference(ref highlightRegionalFirsts, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool DimAnalyzedOrganisms
    {
        get => dimAnalyzedOrganisms;
        set
        {
            if (SetPreference(ref dimAnalyzedOrganisms, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool HideGeoCountInBioSystem
    {
        get => hideGeoCountInBioSystem;
        set
        {
            if (SetPreference(ref hideGeoCountInBioSystem, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool DisableBioPredictions
    {
        get => disableBioPredictions;
        set
        {
            if (SetPreference(ref disableBioPredictions, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool ShowTemperatureRangeDebug
    {
        get => showTemperatureRangeDebug;
        set
        {
            if (SetPreference(ref showTemperatureRangeDebug, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool AutoShowLastFssBody
    {
        get => autoShowLastFssBody;
        set => SetPreference(ref autoShowLastFssBody, value);
    }

    public bool AutoShowFssInfo
    {
        get => autoShowFssInfo;
        set => SetPreference(ref autoShowFssInfo, value);
    }

    public bool ShowFssInfoInSystemMap
    {
        get => showFssInfoInSystemMap;
        set => SetPreference(ref showFssInfoInSystemMap, value);
    }

    public int FssBodiesBeforeScrolling
    {
        get => fssBodiesBeforeScrolling;
        set
        {
            int normalized = Math.Clamp(value, 1, 20);
            if (SetPreference(ref fssBodiesBeforeScrolling, normalized))
            {
                OnPropertyChanged(nameof(FssBodyListMaxHeight));
            }
        }
    }

    public double FssBodyListMaxHeight => FssBodiesBeforeScrolling * FssBodyRowExtent;

    public bool ShowFssInfoInNavigationPanel
    {
        get => showFssInfoInNavigationPanel;
        set => SetPreference(ref showFssInfoInNavigationPanel, value);
    }

    public bool AutoShowSystemStatus
    {
        get => autoShowSystemStatus;
        set => SetPreference(ref autoShowSystemStatus, value);
    }

    public bool HideGeoCount
    {
        get => hideGeoCount;
        set
        {
            if (SetPreference(ref hideGeoCount, value))
            {
                RefreshDisplay();
            }
        }
    }

    public int FssBodyValueFloor
    {
        get => fssBodyValueFloor;
        set
        {
            int normalized = Math.Max(0, value);
            if (SetPreference(ref fssBodyValueFloor, normalized))
            {
                RefreshDisplay();
            }
        }
    }

    public bool HighlightDssCandidates
    {
        get => highlightDssCandidates;
        set
        {
            if (SetPreference(ref highlightDssCandidates, value))
            {
                RefreshDisplay();
            }
        }
    }

    public int DssValueFloor
    {
        get => dssValueFloor;
        set
        {
            int normalized = Math.Max(0, value);
            if (SetPreference(ref dssValueFloor, normalized))
            {
                RefreshDisplay();
            }
        }
    }

    public bool SkipDistantDssCandidates
    {
        get => skipDistantDssCandidates;
        set
        {
            if (SetPreference(ref skipDistantDssCandidates, value))
            {
                RefreshDisplay();
            }
        }
    }

    public int DssDistanceLimitLs
    {
        get => dssDistanceLimitLs;
        set
        {
            int normalized = Math.Max(0, value);
            if (SetPreference(ref dssDistanceLimitLs, normalized))
            {
                RefreshDisplay();
            }
        }
    }

    public bool SkipGasGiantsForDss
    {
        get => skipGasGiantsForDss;
        set
        {
            if (SetPreference(ref skipGasGiantsForDss, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool SkipRingsForDss
    {
        get => skipRingsForDss;
        set
        {
            if (SetPreference(ref skipRingsForDss, value))
            {
                RefreshDisplay();
            }
        }
    }

    public bool ShowNonBodySignals
    {
        get => showNonBodySignals;
        set
        {
            if (SetPreference(ref showNonBodySignals, value))
            {
                OnPropertyChanged(nameof(HasNonBodySignals));
                OnPropertyChanged(nameof(NonBodySignalsText));
            }
        }
    }

    public FssTuningDetectorSettings FssTuningDetector => fssTuningDetector;

    public bool FssTuningDetectorEnabled
    {
        get => FssTuningDetector.Enabled;
        set => SetFssTuningDetectorPreference(FssTuningDetector with { Enabled = value });
    }

    public bool SaveFssTuningDiagnosticImages
    {
        get => FssTuningDetector.SaveDiagnosticImages;
        set => SetFssTuningDetectorPreference(FssTuningDetector with { SaveDiagnosticImages = value });
    }

    public FssTuningDetectionState FssTuningState => fssTuningState;

    private long? nhoeTunedAt;
    internal bool UseNhoeFss
    {
        get;
        set
        {
            field = value;
            ResetFssTuningDetection();
            UpdateFssTuningDetectorStatus(null);
        }
    }

    internal void OnNhoeTuned(long timestamp)
    {
        if (!UseNhoeFss || status?.GuiFocus != GuiFocus.Fss)
        {
            return;
        }
        if (IsFssTuningDetectionPending && Math.Abs(timestamp - lastFssTuningScanAt.ToUnixTimeMilliseconds()) <= 3000)
        {
            fssTuningState = FssTuningDetectionState.Yellow;
            RaiseFssTuningProperties();
        }
        else
        {
            nhoeTunedAt = timestamp;
        }
    }

    public bool IsFssTuningDetectionPending =>
        (UseNhoeFss || FssTuningDetectorEnabled)
        && FssTuningState is FssTuningDetectionState.Waiting or FssTuningDetectionState.Skipped;

    public string FssTuningIndicator
    {
        get
        {
            if (!UseNhoeFss && !FssTuningDetectorEnabled)
            {
                return string.Empty;
            }

            TimeSpan elapsed = utcNow() - lastFssTuningScanAt;
            if (
                FssTuningState == FssTuningDetectionState.Waiting
                || lastFssTuningScanAt != default && elapsed.TotalMilliseconds < 250
            )
            {
                return "⏳";
            }

            return FssTuningState switch
            {
                FssTuningDetectionState.Skipped => "✋",
                FssTuningDetectionState.Yellow => "📡",
                _ => string.Empty,
            };
        }
    }

    public bool HasFssTuningIndicator => !string.IsNullOrEmpty(FssTuningIndicator);

    public string FssTuningDetectorStatus
    {
        get => fssTuningDetectorStatus;
        private set
        {
            if (SetField(ref fssTuningDetectorStatus, value))
            {
                OnPropertyChanged(nameof(HasFssTuningDetectorStatus));
            }
        }
    }

    public bool HasFssTuningDetectorStatus =>
        FssTuningDetectorEnabled && !string.IsNullOrWhiteSpace(FssTuningDetectorStatus);

    public string SettingsStatus
    {
        get => settingsStatus;
        private set
        {
            if (SetField(ref settingsStatus, value))
            {
                OnPropertyChanged(nameof(HasSettingsStatus));
            }
        }
    }

    public bool HasSettingsStatus => !string.IsNullOrWhiteSpace(SettingsStatus);

    public SystemScanSnapshot Snapshot => snapshot;

    public bool IsFsdJumping => fsdJumping;

    public EliteStatus? CurrentStatus => status;

    public bool IsRhinoActive => status?.InSrv == true && EliteSrvTypes.IsRhino(activeSrvType);

    public bool IsRhinoSurfaceContext =>
        IsRhinoActive || status?.OnFoot == true && EliteSrvTypes.IsRhino(parkedSrvType);

    internal OverlayGameMode CurrentOverlayGameMode => ResolveGameMode();

    public ExobiologySnapshot CurrentExobiology => exobiology;

    public BiologyDiscoveryContext CurrentBiologyDiscoveryContext => biologyDiscoveryContext;

    public BodyInformationViewModel? BodyInformation
    {
        get => bodyInformation;
        private set
        {
            if (value is not null)
            {
                value = value with
                {
                    Materials = OverlayListRetention.Keep(bodyInformation?.Materials, value.Materials),
                    AtmosphereComposition = OverlayListRetention.Keep(
                        bodyInformation?.AtmosphereComposition,
                        value.AtmosphereComposition
                    ),
                    Rings = OverlayListRetention.Keep(bodyInformation?.Rings, value.Rings),
                };
            }
            if (SetField(ref bodyInformation, value))
            {
                OnPropertyChanged(nameof(HasBodyInformation));
                OnPropertyChanged(nameof(BodyInformationDisplay));
            }
        }
    }

    public bool HasBodyInformation => BodyInformation is not null;

    public BodyInformationViewModel BodyInformationDisplay => BodyInformation ?? BodyInformationViewModel.Empty;

    public BiologySurveyViewModel? BiologySurvey
    {
        get => biologySurvey;
        private set
        {
            value = value?.RetainUnchangedRows(biologySurvey);
            if (SetField(ref biologySurvey, value))
            {
                OnPropertyChanged(nameof(HasBiologySurvey));
                OnPropertyChanged(nameof(BiologySurveyDisplay));
            }
        }
    }

    public bool HasBiologySurvey => BiologySurvey is not null;

    public BiologySurveyViewModel BiologySurveyDisplay => BiologySurvey ?? BiologySurveyViewModel.Empty;

    public bool HasCanonnBiologyHint
    {
        get
        {
            int? selectedBodyId = BiologySurvey?.SelectedBodyId;
            int? currentBodyId = !string.IsNullOrWhiteSpace(status?.BodyName)
                ? snapshot
                    .Bodies.FirstOrDefault(body =>
                        string.Equals(body.Name, status.BodyName, StringComparison.OrdinalIgnoreCase)
                    )
                    ?.BodyId
                : snapshot.CurrentBodyId;
            return UseExternalData
                && AutoShowPriorScans
                && selectedBodyId is not null
                && selectedBodyId != currentBodyId
                && canonnBiologyBodyIds.Contains(selectedBodyId.Value);
        }
    }

    public string CanonnBiologyHint { get; } = "Canonn has known biological signals for this body.";

    public bool HasTimedBiologySelection => timedBiologyBodyId is not null;

    public double TimedBiologySelectionProgressPercent
    {
        get
        {
            if (timedBiologyBodyId is null || timedBiologyExpiresAt <= timedBiologyStartedAt)
            {
                return 0;
            }

            TimeSpan remaining = timedBiologyExpiresAt - utcNow();
            TimeSpan total = timedBiologyExpiresAt - timedBiologyStartedAt;
            return Math.Clamp(remaining.TotalMilliseconds / total.TotalMilliseconds * 100d, 0d, 100d);
        }
    }

    public BiologyStatusViewModel? BiologyStatus
    {
        get => biologyStatus;
        private set
        {
            if (value is not null)
            {
                value = value with { Signals = OverlayListRetention.Keep(biologyStatus?.Signals, value.Signals) };
            }
            if (SetField(ref biologyStatus, value))
            {
                OnPropertyChanged(nameof(HasBiologyStatus));
            }
        }
    }

    public bool HasBiologyStatus => BiologyStatus is not null;

    internal bool ShouldSuppressSurfaceNavigationForLandingGear
    {
        get
        {
            if (
                !AutoHideSurfaceRadarWithoutLandingGear
                || status is not { LandingGearDown: false, Landed: false, Docked: false, GlideMode: false }
                || status.Flags.HasFlag(StatusFlags.Supercruise)
            )
            {
                return false;
            }

            return status.InMainShip || (status.InSrv && EliteSrvTypes.IsNomad(activeSrvType));
        }
    }

    public long? LatestBiologyEntryId => latestBiologyEntryId;

    public bool IsBodyInfoForced => forceShowBodyInfo;

    public bool IsWithinBodyInfoBubble =>
        snapshot.StarPosition is { } position && position.DistanceTo(Sol) < BodyInfoBubbleSizeLy;

    public string SystemTitle
    {
        get
        {
            if (string.IsNullOrWhiteSpace(snapshot.SystemName))
            {
                return "WAITING FOR SYSTEM";
            }

            SystemScanBodySnapshot? mainStar = snapshot.Bodies.FirstOrDefault(body =>
                body.Kind == SystemBodyKind.Star
                && (body.BodyId == 0 || body.Name.EndsWith(" A", StringComparison.Ordinal))
            );
            string prefix = mainStar?.WasDiscovered == false ? "⚑ " : string.Empty;
            string suffix = snapshot.AllBodiesFound ? "  ✓" : string.Empty;
            return prefix + snapshot.SystemName + suffix;
        }
    }

    public string ScanSummary
    {
        get
        {
            int scannedCount = snapshot.Bodies.Count(body => body.IsScanned && body.CountsTowardFss);
            string prefix = snapshot.AllBodiesFound
                ? $"Scanned all {scannedCount:N0} bodies"
                : $"Scanned {scannedCount:N0} bodies";
            return $"{LocalizationCatalog.TranslateLabel(prefix)} · {FormatCredits(snapshot.CurrentScanValue)}";
        }
    }

    public string FssFilterDescription =>
        $"Showing bodies worth at least {FormatCredits(FssBodyValueFloor)}, "
        + "plus terraformable and signal-bearing bodies.";

    public IReadOnlyList<FssBodyRowViewModel> FssBodies
    {
        get => fssBodies;
        private set
        {
            if (SetField(ref fssBodies, OverlayListRetention.Keep(fssBodies, value)))
            {
                OnPropertyChanged(nameof(HasFssBodies));
            }
        }
    }

    public bool HasFssBodies => FssBodies.Count > 0;

    public string FssEmptyText { get; } = "Scan a body in the FSS to populate this list.";

    public SystemScanBodySnapshot? LastFssBody =>
        snapshot.LastDetailedBodyId is { } id ? snapshot.Bodies.FirstOrDefault(body => body.BodyId == id) : null;

    public bool HasLastFssBody => LastFssBody is not null;

    public string LastFssBodyName =>
        LastFssBody is { } body
            ? (
                (body.WasDiscovered) switch
                {
                    true => string.Empty,
                    false => "⚑ ",
                }
            ) + body.Name
            : "Waiting for a detailed body scan";

    public string LastFssBodyClass =>
        LastFssBody is { } body ? body.PlanetClass ?? "Unknown body" : "Tune the FSS to a planet";

    public string LastFssBodyDistance => LastFssBody is { } body ? $"{body.DistanceFromArrivalLs:N0} LS" : string.Empty;

    public string LastFssScanValue => LastFssBody is { } body ? FormatCredits(body.ScanValue) : "—";

    public string LastFssMappedValue => LastFssBody is { } body ? FormatCredits(body.EstimatedMappedValue) : "—";

    public string LastFssMarkers
    {
        get
        {
            if (LastFssBody is not { } body)
            {
                return string.Empty;
            }

            var markers = new List<string>();
            if (body.IsTerraformable || body.IsEarthLike)
            {
                markers.Add("TERRAFORMABLE");
            }

            if (body.IsLandable)
            {
                markers.Add("LANDABLE");
            }

            return string.Join(" · ", markers);
        }
    }

    public bool HasLastFssMarkers => !string.IsNullOrWhiteSpace(LastFssMarkers);

    public string LastFssSignalsText =>
        LastFssBody is { BiologicalSignalCount: > 0 } body
            ? (body.BiologicalSignalCount == 1) switch
            {
                true => "1 biological signal",
                false => $"{body.BiologicalSignalCount:N0} biological signals",
            }
            : string.Empty;

    public bool HasLastFssSignals => !string.IsNullOrWhiteSpace(LastFssSignalsText);

    private IReadOnlyList<BiologySignalRewardBandViewModel> lastFssRewardBands = [];

    public IReadOnlyList<BiologySignalRewardBandViewModel> LastFssBiologyRewardBands =>
        lastFssRewardBands = OverlayListRetention.Keep(lastFssRewardBands, ReadLastFssBiologyRewardBands());

    private IReadOnlyList<BiologySignalRewardBandViewModel> ReadLastFssBiologyRewardBands() =>
        editorLastFssRewardBands
        ?? (
            LastFssBody is { } body
                ? BiologySurveyViewModel.CreateRewardBandsForBody(
                    snapshot,
                    body,
                    new BiologySurveyRewardBandOptions(DisableBioPredictions)
                    {
                        RewardThresholds = BiologyRewardThresholds,
                        HighlightRegionalFirsts = HighlightRegionalFirsts,
                        DiscoveryContext = biologyDiscoveryContext,
                    }
                )
                : []
        );

    public string LastFssBiologyRewardText =>
        editorLastFssRewardText
        ?? (
            LastFssBody is { } body && body.BiologicalSignalCount > 0
                ? BiologySurveyViewModel
                    .CreateBodyDetail(
                        snapshot,
                        body.BodyId,
                        exobiology,
                        new BiologySurveyBodyDetailOptions(
                            HighlightRegionalFirsts,
                            DimAnalyzedOrganisms,
                            HideGeoCountInBioSystem,
                            DisableBioPredictions
                        )
                        {
                            DiscoveryContext = biologyDiscoveryContext,
                            RewardThresholds = BiologyRewardThresholds,
                            PredictionEvaluator = biologyPredictionEvaluator,
                            ReferenceCatalog = biologyCatalog,
                        }
                    )
                    ?.RewardSummary
                    ?? string.Empty
                : string.Empty
        );

    public bool HasLastFssBiologyRewards => LastFssBiologyRewardBands.Count > 0;

    public string SystemStatusText
    {
        get
        {
            if (!snapshot.HasDiscoveryScan)
            {
                return "FSS not started";
            }

            if (snapshot.IsFssComplete)
            {
                return DssBodies.Count == 0 ? "DSS survey: None" : "DSS survey";
            }

            int percent =
                snapshot.ExpectedBodyCount <= 0
                    ? 0
                    : Math.Clamp((int)(100d * snapshot.FssBodyCount / snapshot.ExpectedBodyCount), 0, 100);
            return DssBodies.Count == 0 ? $"FSS {percent:N0}% complete" : $"FSS {percent:N0}%";
        }
    }

    public IReadOnlyList<SurveyBodyReferenceViewModel> DssBodies
    {
        get => dssBodies;
        private set
        {
            if (SetField(ref dssBodies, OverlayListRetention.Keep(dssBodies, value)))
            {
                OnPropertyChanged(nameof(HasDssBodies));
                OnPropertyChanged(nameof(DssHeading));
            }
        }
    }

    public bool HasDssBodies => DssBodies.Count > 0;

    public string DssHeading => DssBodies.Count == 1 ? "1 body remaining" : $"{DssBodies.Count:N0} bodies remaining";

    public IReadOnlyList<SurveyBodyReferenceViewModel> BiologicalBodies
    {
        get => biologicalBodies;
        private set
        {
            if (SetField(ref biologicalBodies, OverlayListRetention.Keep(biologicalBodies, value)))
            {
                OnPropertyChanged(nameof(HasBiologicalBodies));
                OnPropertyChanged(nameof(BiologicalHeading));
            }
        }
    }

    public bool HasBiologicalBodies => BiologicalBodies.Count > 0;

    public string BiologicalHeading =>
        snapshot.BiologicalSignalsRemaining == 1
            ? "1 biological signal remaining"
            : $"{snapshot.BiologicalSignalsRemaining:N0} biological signals remaining";

    public bool HasNonBodySignals => ShowNonBodySignals && snapshot.NonBodySignalCount > 0;

    public string NonBodySignalsText =>
        snapshot.NonBodySignalCount == 1 ? "1 non-body signal" : $"{snapshot.NonBodySignalCount:N0} non-body signals";

    public bool IsFssInfoForced => forceShowFssInfo;

    public bool ShouldShowFssInfo
    {
        get
        {
            if (!AutoShowFssInfo || snapshot.SystemAddress is null || manuallyHideFssInfo)
            {
                return false;
            }

            OverlayGameMode mode = ResolveGameMode();
            bool automatic =
                mode == OverlayGameMode.Fss
                || ShowFssInfoInSystemMap && mode == OverlayGameMode.SystemMap
                || ShowFssInfoInNavigationPanel && mode == OverlayGameMode.ExternalPanel;
            bool forced = forceShowFssInfo && !fsdJumping;
            return automatic || forced;
        }
    }

    public bool ShouldShowLastFssBody =>
        AutoShowLastFssBody && snapshot.SystemAddress is not null && ResolveGameMode() == OverlayGameMode.Fss;

    public bool ShouldShowBodyInfo
    {
        get
        {
            if (
                !AutoShowBodyInfo
                || BodyInformation is null
                || manuallyHideBodyInfo
                || fsdJumping
                || ShouldSuppressForActiveBuildProjects
                || HideBodyInfoInBubble && IsWithinBodyInfoBubble
            )
            {
                return false;
            }

            if (forceShowBodyInfo)
            {
                return true;
            }

            if (status is null)
            {
                return false;
            }

            OverlayGameMode mode = ResolveGameMode();
            bool inSystemMap = mode is OverlayGameMode.SystemMap or OverlayGameMode.Orrery;
            bool inNavigationPanel = mode == OverlayGameMode.ExternalPanel;
            bool inOrbit =
                status.HasLatitudeLongitude && mode is OverlayGameMode.SuperCruising or OverlayGameMode.GlideMode;
            bool atSurface =
                status.HasLatitudeLongitude
                && status.HudInAnalysisMode
                && mode is OverlayGameMode.Flying or OverlayGameMode.Landed or OverlayGameMode.InSrv;
            return mode == OverlayGameMode.Saa
                || inSystemMap && ShowBodyInfoInSystemMap
                || inNavigationPanel
                || inOrbit && ShowBodyInfoInOrbit
                || atSurface && ShowBodyInfoAtSurface;
        }
    }

    public bool ShouldShowSystemStatus
    {
        get
        {
            if (
                !AutoShowSystemStatus
                || status is null
                || status.InTaxi
                || snapshot.SystemAddress is null
                || !snapshot.HasDiscoveryScan && !hasCanonnSystemData
            )
            {
                return false;
            }

            OverlayGameMode mode = ResolveGameMode();
            return mode
                is OverlayGameMode.SuperCruising
                    or OverlayGameMode.Saa
                    or OverlayGameMode.Fss
                    or OverlayGameMode.ExternalPanel
                    or OverlayGameMode.Orrery
                    or OverlayGameMode.SystemMap;
        }
    }

    public bool ShouldShowFlightWarning
    {
        get
        {
            SystemScanBodySnapshot? body = ResolveNearbyLocalBody();
            if (
                !AutoShowFlightWarnings
                || status is null
                || status.OnFoot
                || (status.InSrv && !EliteSrvTypes.IsNomad(activeSrvType))
                || body?.IsLandable != true
                || body.SurfaceGravity / 10d < HighGravityWarningLevel
            )
            {
                return false;
            }

            OverlayGameMode mode = ResolveGameMode();
            return mode
                is OverlayGameMode.Landed
                    or OverlayGameMode.SuperCruising
                    or OverlayGameMode.GlideMode
                    or OverlayGameMode.Flying
                    or OverlayGameMode.InSrv
                    or OverlayGameMode.InFighter;
        }
    }

    public string FlightWarningText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(editorFlightWarningText))
            {
                return editorFlightWarningText;
            }

            SystemScanBodySnapshot? body = ResolveNearbyLocalBody();
            return body is null ? "HIGH-GRAVITY BODY" : $"WARNING: SURFACE GRAVITY {body.SurfaceGravity / 10d:N2} g";
        }
    }

    public IBrush FlightWarningBrush => ResolveFlightWarningLevel().Brush;

    public IBrush FlightWarningDimBrush => ResolveFlightWarningLevel().DimBrush;

    public string FlightWarningNote => ResolveFlightWarningLevel().Note;

    public bool IsExtremeFlightWarning => ResolveFlightWarningLevel().IsExtreme;

    /// <summary>
    /// Installs representative display state for the overlay position editor
    /// so shared presentation templates render without live journal data.
    /// </summary>
    internal void InstallEditorPreview(SystemSurveyEditorPreviewState preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        snapshot = preview.Snapshot;
        showNonBodySignals = preview.ShowNonBodySignals;
        BiologySurvey = preview.BiologySurvey;
        BiologyStatus = preview.BiologyStatus;
        BodyInformation = preview.BodyInformation;
        FssBodies = preview
            .FssBodies.OrderBy(body => body.IsSurfaceScanned)
            .ThenBy(body => body.Name, FssBodyNameComparer)
            .ToArray();
        DssBodies = preview.DssBodies;
        BiologicalBodies = preview.BiologicalBodies;
        editorLastFssRewardBands = preview.LastFssRewardBands;
        editorLastFssRewardText = preview.LastFssRewardText;
        editorFlightWarningGravity = preview.FlightWarningGravity > 0 ? preview.FlightWarningGravity : null;
        editorFlightWarningText =
            preview.FlightWarningGravity > 0
                ? $"WARNING: SURFACE GRAVITY {preview.FlightWarningGravity:N2} g"
                : $"HIGH-GRAVITY BODY · {preview.FlightWarningBodyName}";

        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(SystemTitle));
        OnPropertyChanged(nameof(ScanSummary));
        OnPropertyChanged(nameof(FssFilterDescription));
        OnPropertyChanged(nameof(LastFssBody));
        OnPropertyChanged(nameof(HasLastFssBody));
        OnPropertyChanged(nameof(LastFssBodyName));
        OnPropertyChanged(nameof(LastFssBodyClass));
        OnPropertyChanged(nameof(LastFssBodyDistance));
        OnPropertyChanged(nameof(LastFssScanValue));
        OnPropertyChanged(nameof(LastFssMappedValue));
        OnPropertyChanged(nameof(LastFssMarkers));
        OnPropertyChanged(nameof(HasLastFssMarkers));
        OnPropertyChanged(nameof(LastFssSignalsText));
        OnPropertyChanged(nameof(HasLastFssSignals));
        OnPropertyChanged(nameof(LastFssBiologyRewardBands));
        OnPropertyChanged(nameof(LastFssBiologyRewardText));
        OnPropertyChanged(nameof(HasLastFssBiologyRewards));
        OnPropertyChanged(nameof(SystemStatusText));
        OnPropertyChanged(nameof(BiologicalHeading));
        OnPropertyChanged(nameof(HasNonBodySignals));
        OnPropertyChanged(nameof(NonBodySignalsText));
        OnPropertyChanged(nameof(FlightWarningText));
        RaiseFlightWarningPresentationProperties();
        OnPropertyChanged(nameof(ShouldShowFlightWarning));
        OnPropertyChanged(nameof(HasCanonnBiologyHint));
    }

    public bool ShouldShowBioSystem
    {
        get
        {
            if (
                !AutoShowBioSystem
                || AreBiologyOverlaysSuppressedForRepeatVisit
                || ShouldSuppressForActiveBuildProjects
                || BiologySurvey is null
                || status is null
                || status.InTaxi
                || status.Flags.HasFlag(StatusFlags.FsdJump)
                || fsdJumping
            )
            {
                return false;
            }

            OverlayGameMode mode = ResolveGameMode();
            bool overviewMode =
                mode
                is OverlayGameMode.SuperCruising
                    or OverlayGameMode.Saa
                    or OverlayGameMode.Fss
                    or OverlayGameMode.ExternalPanel
                    or OverlayGameMode.Orrery
                    or OverlayGameMode.SystemMap;
            bool localBodyMode =
                BiologySurvey.IsBodyDetail
                && mode
                    is OverlayGameMode.GlideMode
                        or OverlayGameMode.Flying
                        or OverlayGameMode.Landed
                        or OverlayGameMode.InSrv
                        or OverlayGameMode.OnFoot
                        or OverlayGameMode.CommsPanel
                        or OverlayGameMode.RolePanel
                        or OverlayGameMode.Codex;
            return overviewMode || localBodyMode;
        }
    }

    public bool ShouldShowBioStatus
    {
        get
        {
            if (
                (!AutoShowBioStatus && !IsWithinPostDssBiologyWindow)
                || BiologyStatus is null
                || ShouldSuppressForActiveBuildProjects
                || status is null
                || status.Docked
                || status.InTaxi
                || status.Flags.HasFlag(StatusFlags.Supercruise)
                || status.Flags.HasFlag(StatusFlags.FsdJump)
                || status.FsdChargingJump
                || fsdJumping
            )
            {
                return false;
            }

            OverlayGameMode mode = ResolveGameMode();
            return mode
                is OverlayGameMode.Flying
                    or OverlayGameMode.Landed
                    or OverlayGameMode.InSrv
                    or OverlayGameMode.OnFoot
                    or OverlayGameMode.GlideMode
                    or OverlayGameMode.CommsPanel
                    or OverlayGameMode.Saa
                    or OverlayGameMode.Codex;
        }
    }

    public bool ShouldLoadPriorScans
    {
        get
        {
            if (
                !UseExternalData
                || !AutoShowPriorScans
                || AreBiologyOverlaysSuppressedForRepeatVisit
                || ShouldSuppressForActiveBuildProjects
                || status is null
                || !status.HasLatitudeLongitude
                || status.PlanetRadius <= 0
                || string.IsNullOrWhiteSpace(status.BodyName)
                || string.IsNullOrWhiteSpace(snapshot.SystemName)
                || status.Docked
                || status.InTaxi
                || status.FsdChargingJump
                || ShouldSuppressSurfaceNavigationForLandingGear
                || fsdJumping
            )
            {
                return false;
            }

            OverlayGameMode mode = ResolveGameMode();
            return mode
                is OverlayGameMode.SuperCruising
                    or OverlayGameMode.Flying
                    or OverlayGameMode.Landed
                    or OverlayGameMode.InSrv
                    or OverlayGameMode.OnFoot
                    or OverlayGameMode.GlideMode
                    or OverlayGameMode.InFighter
                    or OverlayGameMode.CommsPanel
                    or OverlayGameMode.Saa
                    or OverlayGameMode.Codex;
        }
    }

    public void ApplyUpdate(
        IReadOnlyList<JournalEventEnvelope> journalEvents,
        EliteStatus? nextStatus,
        ExobiologySnapshot? nextExobiology = null,
        string? nextActiveSrvType = null,
        string? nextParkedSrvType = null
    )
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        if (
            journalEvents.Count == 0
            && nextStatus is null
            && (nextExobiology is null || HasSameExobiology(exobiology, nextExobiology))
        )
        {
            return;
        }

        long? previousAddress = snapshot.SystemAddress;
        EliteStatus? previousStatus = status;
        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            ApplyJournalEvent(journalEvent);
        }

        if (nextStatus is not null || journalEvents.Count > 0)
        {
            activeSrvType = nextActiveSrvType;
            parkedSrvType = nextParkedSrvType;
        }

        ApplyStatusUpdate(nextStatus, previousStatus);
        if (nextExobiology is not null)
        {
            exobiology = nextExobiology;
        }

        snapshot = state.CreateSnapshot();
        if (snapshot.SystemAddress != previousAddress)
        {
            ResetStateForSystemChange();
        }

        UpdateTimedBodyInformationSelection(nextStatus);
        UpdateTimedBiologySelection(previousStatus, nextStatus);

        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            ApplyBiologyCodexCue(journalEvent);
        }

        RefreshDisplay();

        // Raise status/exobiology after Snapshot and RefreshDisplay so
        // listeners that also read Snapshot observe a consistent state.
        OnPropertyChanged(nameof(IsRhinoActive));
        OnPropertyChanged(nameof(IsRhinoSurfaceContext));
        if (nextStatus is not null)
        {
            OnPropertyChanged(nameof(CurrentStatus));
            OnPropertyChanged(nameof(IsGeneticSamplerDrawn));
        }

        if (nextExobiology is not null)
        {
            OnPropertyChanged(nameof(CurrentExobiology));
        }

        RaiseVisibilityProperties();
    }

    private void ApplyStatusUpdate(EliteStatus? nextStatus, EliteStatus? previousStatus)
    {
        if (nextStatus is null)
        {
            return;
        }

        if (status is not null && status.GuiFocus != nextStatus.GuiFocus)
        {
            manuallyHideFssInfo = false;
            manuallyHideBodyInfo = false;
        }

        if (status is not null && HasBodyOrDestinationChanged(status, nextStatus))
        {
            manuallyHideBodyInfo = false;
        }

        status = nextStatus;
        if (previousStatus?.GuiFocus == GuiFocus.Fss && nextStatus.GuiFocus != GuiFocus.Fss)
        {
            ResetFssTuningDetection();
        }
    }

    private static bool HasBodyOrDestinationChanged(EliteStatus current, EliteStatus next) =>
        !string.Equals(current.BodyName, next.BodyName, StringComparison.OrdinalIgnoreCase)
        || current.Destination?.System != next.Destination?.System
        || current.Destination?.Body != next.Destination?.Body;

    private void ResetStateForSystemChange()
    {
        suppressBiologyOverlaysForRepeatVisit = false;
        bodyInformationMapSelectionBodyId = null;
        ClearTimedBodyInformationSelection(refreshDisplay: false);
        ClearTimedBiologySelection(refreshDisplay: false);
        biologyDiscoveryContext = BiologyDiscoveryContext.Unavailable;
        canonnBiologyBodyIds = [];
        canonnBiologySignalsByBodyId = [];
        hasCanonnSystemData = false;
        biologyCodexNotification = null;
        forceShowFssInfo = false;
        manuallyHideFssInfo = false;
        forceShowBodyInfo = false;
        manuallyHideBodyInfo = false;
        ResetFssTuningDetection();
        OnPropertyChanged(nameof(IsBodyInfoForced));
        OnPropertyChanged(nameof(AreBiologyOverlaysSuppressedForRepeatVisit));
    }

    private static bool HasSameExobiology(ExobiologySnapshot current, ExobiologySnapshot candidate)
    {
        return current.LastOrganicScan == candidate.LastOrganicScan
            && Equals(current.ScanOne, candidate.ScanOne)
            && Equals(current.ScanTwo, candidate.ScanTwo)
            && current.OrganicRewards == candidate.OrganicRewards
            && current.CountRadicoidaUnica == candidate.CountRadicoidaUnica
            && current.ScannedBioEntryIds.SequenceEqual(candidate.ScannedBioEntryIds, StringComparer.Ordinal);
    }

    public void UpdateCommanderCodexContext(
        CommanderCodexData? global,
        CommanderCodexData? regional,
        int? regionId = null
    )
    {
        biologyDiscoveryContext = snapshot.SystemAddress is { } systemAddress
            ? new BiologyDiscoveryContext(systemAddress, global, regional, regionId, regionalCodexCandidates)
            : BiologyDiscoveryContext.Unavailable;
        OnPropertyChanged(nameof(CurrentBiologyDiscoveryContext));
        RefreshDisplay();
    }

    public bool MergeKnownSystemData(SystemScanSnapshot known, bool includeBiologicalData = true)
    {
        if (!state.MergeKnownData(known, includeBiologicalData))
        {
            return false;
        }

        snapshot = state.CreateSnapshot();
        RefreshDisplay();
        RaiseVisibilityProperties();
        return true;
    }

    public bool SetCurrentBodyFirstFootfall(bool value)
    {
        if (!state.SetCurrentBodyFirstFootfall(value))
        {
            return false;
        }

        snapshot = state.CreateSnapshot();
        RefreshDisplay();
        RaiseVisibilityProperties();
        return true;
    }

    public bool SetBodyFirstFootfall(int bodyId, bool value)
    {
        if (!state.SetBodyFirstFootfall(bodyId, value))
        {
            return false;
        }

        snapshot = state.CreateSnapshot();
        RefreshDisplay();
        RaiseVisibilityProperties();
        return true;
    }

    public void SetRepeatVisitBiologySuppression(bool suppress)
    {
        if (
            !SetField(
                ref suppressBiologyOverlaysForRepeatVisit,
                suppress,
                nameof(AreBiologyOverlaysSuppressedForRepeatVisit)
            )
        )
        {
            return;
        }

        RaiseVisibilityProperties();
    }

    public void UpdateCanonnSystemPoi(CanonnSystemPoiResult? result)
    {
        if (
            result is null
            || string.IsNullOrWhiteSpace(snapshot.SystemName)
            || !string.Equals(result.SystemName, snapshot.SystemName, StringComparison.OrdinalIgnoreCase)
        )
        {
            canonnBiologyBodyIds = [];
            canonnBiologySignalsByBodyId = [];
            hasCanonnSystemData = false;
        }
        else
        {
            hasCanonnSystemData = true;
            canonnBiologySignalsByBodyId = MatchCanonnBiologySignals(snapshot.Bodies, result.Signals);
            canonnBiologyBodyIds = canonnBiologySignalsByBodyId.Keys.ToHashSet();
        }

        RefreshDisplay();
        RaiseVisibilityProperties();
    }

    public bool RefreshTransientState()
    {
        bool changed = false;
        if (dssVisibilityWindowWasActive && !IsWithinPostDssBiologyWindow)
        {
            dssVisibilityWindowWasActive = false;
            OnPropertyChanged(nameof(IsWithinPostDssBiologyWindow));
            RefreshDisplay();
            RaiseVisibilityProperties();
            changed = true;
        }

        if (timedBiologyBodyId is not null)
        {
            if (!IsBiologyMapMode(status) || utcNow() >= timedBiologyExpiresAt)
            {
                ClearTimedBiologySelection(refreshDisplay: true);
                RaiseVisibilityProperties();
                changed = true;
            }
            else
            {
                OnPropertyChanged(nameof(TimedBiologySelectionProgressPercent));
            }
        }

        if (
            timedBodyInformationBodyId is not null
            && (!IsBodyInformationTimedMapMode(status) || utcNow() >= timedBodyInformationExpiresAt)
        )
        {
            ClearTimedBodyInformationSelection(refreshDisplay: true);
            RaiseVisibilityProperties();
            changed = true;
        }

        if (UseNhoeFss && IsFssTuningDetectionPending && (utcNow() - lastFssTuningScanAt).TotalSeconds > 3)
        {
            ResetFssTuningDetection(keepCue: true);
            changed = true;
        }
        if (FssTuningState != FssTuningDetectionState.None)
        {
            OnPropertyChanged(nameof(FssTuningIndicator));
            OnPropertyChanged(nameof(HasFssTuningIndicator));
        }

        return changed;
    }

    public FssTuningCaptureRequest? CreateFssTuningCaptureRequest()
    {
        if (
            UseNhoeFss
            || !IsFssTuningDetectionPending
            || !ShouldShowLastFssBody
            || !snapshot.HasDiscoveryScan && snapshot.IsFssComplete
        )
        {
            return null;
        }

        return new FssTuningCaptureRequest(fssTuningRevision, FssTuningState, FssTuningDetector);
    }

    public void ApplyFssTuningAnalysis(long revision, FssTuningAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        if (UseNhoeFss || revision != fssTuningRevision || !IsFssTuningDetectionPending)
        {
            return;
        }

        if (fssTuningState != analysis.State)
        {
            fssTuningState = analysis.State;
            RaiseFssTuningProperties();
        }
    }

    public void UpdateFssTuningDetectorStatus(string? value)
    {
        FssTuningDetectorStatus = value?.Trim() ?? string.Empty;
    }

    public bool ToggleFssInfoVisibility()
    {
        if (snapshot.SystemAddress is null || !AutoShowFssInfo)
        {
            return false;
        }

        if (!ShouldShowFssInfo)
        {
            manuallyHideFssInfo = false;
            forceShowFssInfo = true;
        }
        else if (forceShowFssInfo)
        {
            forceShowFssInfo = false;
            manuallyHideFssInfo = true;
        }
        else
        {
            manuallyHideFssInfo = true;
        }

        OnPropertyChanged(nameof(IsFssInfoForced));
        RaiseVisibilityProperties();
        return true;
    }

    public bool ToggleBodyInfoVisibility()
    {
        if (!AutoShowBodyInfo || ResolveTargetBody() is null)
        {
            forceShowBodyInfo = false;
            manuallyHideBodyInfo = false;
            OnPropertyChanged(nameof(IsBodyInfoForced));
            RaiseVisibilityProperties();
            return false;
        }

        if (!ShouldShowBodyInfo)
        {
            manuallyHideBodyInfo = false;
            forceShowBodyInfo = true;
        }
        else if (forceShowBodyInfo)
        {
            forceShowBodyInfo = false;
            manuallyHideBodyInfo = true;
        }
        else
        {
            manuallyHideBodyInfo = true;
        }

        RefreshDisplay();
        OnPropertyChanged(nameof(IsBodyInfoForced));
        RaiseVisibilityProperties();
        return true;
    }

    private void RefreshDisplay()
    {
        bool allowRetainedBiologyBody = status?.HasLatitudeLongitude == true || IsWithinPostDssBiologyWindow;
        bool restrictBodyBiologyToNearbyTarget = DrawBodyBiosOnlyWhenNear && ResolveGameMode() != OverlayGameMode.Saa;
        HashSet<int>? externalBiologyBodyIds = UseExternalData && AutoShowPriorScans ? canonnBiologyBodyIds : null;
        IReadOnlyDictionary<int, IReadOnlyList<CanonnSurfaceBiologySignal>>? externalBiologySignals =
            UseExternalData && AutoShowPriorScans ? canonnBiologySignalsByBodyId : null;
        BiologySurvey =
            timedBiologyBodyId is { } selectedBodyId && IsBiologyMapMode(status) && utcNow() < timedBiologyExpiresAt
                ? BiologySurveyViewModel.CreateBodyDetail(
                    snapshot,
                    selectedBodyId,
                    exobiology,
                    new BiologySurveyBodyDetailOptions(
                        HighlightRegionalFirsts,
                        DimAnalyzedOrganisms,
                        HideGeoCountInBioSystem,
                        DisableBioPredictions
                    )
                    {
                        DiscoveryContext = biologyDiscoveryContext,
                        RewardThresholds = BiologyRewardThresholds,
                        PredictionEvaluator = biologyPredictionEvaluator,
                        ReferenceCatalog = biologyCatalog,
                        ConfirmedExternalBiologySignals = externalBiologySignals,
                    }
                )
                : BiologySurveyViewModel.Create(
                    snapshot,
                    status,
                    exobiology,
                    new BiologySurveyCreateOptions(
                        restrictBodyBiologyToNearbyTarget,
                        HighlightRegionalFirsts,
                        DimAnalyzedOrganisms,
                        HideGeoCountInBioSystem,
                        DisableBioPredictions,
                        biologyDiscoveryContext,
                        BiologyRewardThresholds
                    )
                    {
                        PredictionEvaluator = biologyPredictionEvaluator,
                        ReferenceCatalog = biologyCatalog,
                        CanonnBiologyBodyIds = externalBiologyBodyIds,
                        ConfirmedExternalBiologySignals = externalBiologySignals,
                        AllowRetainedCurrentBody = allowRetainedBiologyBody,
                        ForceSystemOverview = IsBiologyMapMode(status),
                    }
                );
        BiologyStatus = BiologyStatusViewModel.Create(
            snapshot,
            status,
            exobiology,
            new BiologyStatusCreateOptions(
                HideGeoCountInBioSystem,
                biologyCodexNotification,
                ShowTemperatureRangeDebug,
                biologyPredictionEvaluator,
                allowRetainedBiologyBody
            )
        );
        BodyInformation = CreateBodyInformation(ResolveBodyInfoTarget());
        FssBodies = snapshot
            .Bodies.Where(IsInterestingFssBody)
            .OrderBy(body => body.IsDssComplete)
            .ThenBy(body => body.ShortName, FssBodyNameComparer)
            .ThenBy(body => body.BodyId)
            .Select(CreateFssBodyRow)
            .ToArray();

        string? destination = GetDestinationShortName();
        DssBodies = CreateDssCandidates(destination).ToArray();
        BiologicalBodies = snapshot
            .Bodies.Where(body => body.AnalyzedBiologicalSignalCount < body.BiologicalSignalCount)
            .OrderBy(body => body.BodyId)
            .Select(body => CreateBodyReference(body.ShortName, destination, body.BodyId))
            .ToArray();

        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(LatestBiologyEntryId));
        OnPropertyChanged(nameof(SystemTitle));
        OnPropertyChanged(nameof(ScanSummary));
        OnPropertyChanged(nameof(FssFilterDescription));
        OnPropertyChanged(nameof(FssEmptyText));
        OnPropertyChanged(nameof(LastFssBody));
        OnPropertyChanged(nameof(HasLastFssBody));
        OnPropertyChanged(nameof(LastFssBodyName));
        OnPropertyChanged(nameof(LastFssBodyClass));
        OnPropertyChanged(nameof(LastFssBodyDistance));
        OnPropertyChanged(nameof(LastFssScanValue));
        OnPropertyChanged(nameof(LastFssMappedValue));
        OnPropertyChanged(nameof(LastFssMarkers));
        OnPropertyChanged(nameof(HasLastFssMarkers));
        OnPropertyChanged(nameof(LastFssSignalsText));
        OnPropertyChanged(nameof(HasLastFssSignals));
        OnPropertyChanged(nameof(LastFssBiologyRewardBands));
        OnPropertyChanged(nameof(LastFssBiologyRewardText));
        OnPropertyChanged(nameof(HasLastFssBiologyRewards));
        OnPropertyChanged(nameof(SystemStatusText));
        OnPropertyChanged(nameof(BiologicalHeading));
        OnPropertyChanged(nameof(HasNonBodySignals));
        OnPropertyChanged(nameof(NonBodySignalsText));
        OnPropertyChanged(nameof(IsWithinBodyInfoBubble));
        OnPropertyChanged(nameof(ShouldShowFlightWarning));
        OnPropertyChanged(nameof(FlightWarningText));
        RaiseFlightWarningPresentationProperties();
        OnPropertyChanged(nameof(HasTimedBiologySelection));
        OnPropertyChanged(nameof(TimedBiologySelectionProgressPercent));
        OnPropertyChanged(nameof(HasCanonnBiologyHint));
        OnPropertyChanged(nameof(CanonnBiologyHint));
    }

    private static Dictionary<int, IReadOnlyList<CanonnSurfaceBiologySignal>> MatchCanonnBiologySignals(
        IReadOnlyList<SystemScanBodySnapshot> bodies,
        IReadOnlyList<CanonnSurfaceBiologySignal> signals
    )
    {
        var matches = new Dictionary<int, List<CanonnSurfaceBiologySignal>>();
        foreach (CanonnSurfaceBiologySignal signal in signals)
        {
            SystemScanBodySnapshot? body = ResolveCanonnBody(bodies, signal.BodyName);
            if (body is null)
            {
                continue;
            }

            if (!matches.TryGetValue(body.BodyId, out List<CanonnSurfaceBiologySignal>? bodySignals))
            {
                bodySignals = [];
                matches.Add(body.BodyId, bodySignals);
            }
            bodySignals.Add(signal);
        }

        return matches.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<CanonnSurfaceBiologySignal>)pair.Value);
    }

    private static SystemScanBodySnapshot? ResolveCanonnBody(
        IReadOnlyList<SystemScanBodySnapshot> bodies,
        string bodyName
    )
    {
        string normalized = bodyName.Trim();
        if (normalized.Length == 0)
        {
            return null;
        }

        SystemScanBodySnapshot[] exactMatches = bodies
            .Where(body =>
                string.Equals(body.ShortName, normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(body.Name, normalized, StringComparison.OrdinalIgnoreCase)
            )
            .Take(2)
            .ToArray();
        if (exactMatches.Length > 0)
        {
            return exactMatches.Length == 1 ? exactMatches[0] : null;
        }

        SystemScanBodySnapshot[] suffixMatches = bodies
            .Where(body => body.Name.EndsWith(" " + normalized, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return suffixMatches.Length == 1 ? suffixMatches[0] : null;
    }

    private void UpdateTimedBodyInformationSelection(EliteStatus? nextStatus)
    {
        // Journal-only updates retain the current preview. Only entry into the
        // map or a changed map selection starts the bounded display window.
        if (nextStatus is null)
        {
            return;
        }

        if (!IsBodyInformationTimedMapMode(nextStatus))
        {
            bodyInformationMapSelectionBodyId = null;
            ClearTimedBodyInformationSelection(refreshDisplay: false);
            return;
        }

        StatusDestination? destination = nextStatus.Destination;
        SystemScanBodySnapshot? body =
            destination is not null && destination.System == snapshot.SystemAddress
                ? snapshot.Bodies.FirstOrDefault(candidate =>
                    candidate.BodyId == destination.Body
                    && candidate.IsDssComplete
                    && string.Equals(candidate.Name, destination.Name, StringComparison.Ordinal)
                )
                : null;
        if (body is null)
        {
            bodyInformationMapSelectionBodyId = null;
            ClearTimedBodyInformationSelection(refreshDisplay: false);
            return;
        }

        if (bodyInformationMapSelectionBodyId == body.BodyId)
        {
            return;
        }

        bodyInformationMapSelectionBodyId = body.BodyId;
        timedBodyInformationBodyId = body.BodyId;
        timedBodyInformationExpiresAt =
            utcNow() + TimeSpan.FromSeconds(BodyInformationPreviewBaseSeconds + BodyInformationPreviewExtensionSeconds);
    }

    private void ClearTimedBodyInformationSelection(bool refreshDisplay)
    {
        if (timedBodyInformationBodyId is null)
        {
            return;
        }

        timedBodyInformationBodyId = null;
        timedBodyInformationExpiresAt = default;
        if (refreshDisplay)
        {
            RefreshDisplay();
        }
    }

    private bool IsBodyInformationTimedMapMode(EliteStatus? value)
    {
        OverlayGameMode mode = OverlayGameModeResolver.Resolve(value, fsdJumping, musicTrack);
        return mode is OverlayGameMode.SystemMap or OverlayGameMode.Orrery;
    }

    private void UpdateTimedBiologySelection(EliteStatus? previousStatus, EliteStatus? nextStatus)
    {
        // Journal-only updates retain the last status snapshot. They must not
        // cancel a temporary body preview that was started from a map target.
        if (nextStatus is null)
        {
            return;
        }

        if (!IsBiologyMapMode(nextStatus))
        {
            ClearTimedBiologySelection(refreshDisplay: false);
            return;
        }

        if (
            previousStatus is null
            || string.Equals(previousStatus.Destination?.Name, nextStatus.Destination?.Name, StringComparison.Ordinal)
        )
        {
            return;
        }

        StatusDestination? destination = nextStatus.Destination;
        SystemScanBodySnapshot? body =
            destination is not null && destination.System == snapshot.SystemAddress
                ? snapshot.Bodies.FirstOrDefault(candidate =>
                    candidate.BodyId == destination.Body && candidate.BiologicalSignalCount > 0
                )
                : null;
        if (body is null)
        {
            ClearTimedBiologySelection(refreshDisplay: false);
            return;
        }

        var details = BiologySurveyViewModel.CreateBodyDetail(
            snapshot,
            body.BodyId,
            exobiology,
            new BiologySurveyBodyDetailOptions(
                HighlightRegionalFirsts,
                DimAnalyzedOrganisms,
                HideGeoCountInBioSystem,
                DisableBioPredictions
            )
            {
                DiscoveryContext = biologyDiscoveryContext,
                RewardThresholds = BiologyRewardThresholds,
                PredictionEvaluator = biologyPredictionEvaluator,
                ReferenceCatalog = biologyCatalog,
            }
        );
        int signalCount = Math.Max(1, details?.Organisms.Count ?? body.BiologicalSignalCount);
        timedBiologyBodyId = body.BodyId;
        timedBiologyStartedAt = utcNow();
        timedBiologyExpiresAt =
            timedBiologyStartedAt + TimeSpan.FromSeconds(2 * signalCount + BodyPredictionPreviewExtensionSeconds);
    }

    private void ClearTimedBiologySelection(bool refreshDisplay)
    {
        if (timedBiologyBodyId is null)
        {
            return;
        }

        timedBiologyBodyId = null;
        timedBiologyStartedAt = default;
        timedBiologyExpiresAt = default;
        if (refreshDisplay)
        {
            RefreshDisplay();
        }
        else
        {
            OnPropertyChanged(nameof(HasTimedBiologySelection));
            OnPropertyChanged(nameof(TimedBiologySelectionProgressPercent));
        }
    }

    private bool IsBiologyMapMode(EliteStatus? value)
    {
        OverlayGameMode mode = OverlayGameModeResolver.Resolve(value, fsdJumping, musicTrack);
        return mode is OverlayGameMode.ExternalPanel or OverlayGameMode.SystemMap or OverlayGameMode.Orrery;
    }

    private void ApplyBiologyCodexCue(JournalEventEnvelope journalEvent)
    {
        JsonElement root = journalEvent.Payload;
        if (journalEvent.EventName == "ScanOrganic")
        {
            biologyCodexNotification = null;
            if (biologyCatalog.FindByVariant(GetString(root, "Variant")) is { IsBiology: true } scanned)
            {
                latestBiologyEntryId = scanned.EntryId;
            }

            return;
        }

        if (
            journalEvent.EventName != "CodexEntry"
            || !string.Equals(GetString(root, "SubCategory"), OrganicCodexCategory, StringComparison.Ordinal)
            || GetInt64(root, "EntryID") is not { } entryId
            || biologyCatalog.FindByEntryId(entryId) is not { IsBiology: true } reference
        )
        {
            return;
        }

        latestBiologyEntryId = reference.EntryId;
        if (status?.HasLatitudeLongitude != true)
        {
            return;
        }

        int? bodyId =
            GetInt64(root, "BodyID") is { } parsedBodyId && parsedBodyId is >= int.MinValue and <= int.MaxValue
                ? (int)parsedBodyId
                : snapshot.CurrentBodyId;
        if (bodyId is null)
        {
            return;
        }

        SystemScanBodySnapshot? body = snapshot.Bodies.FirstOrDefault(candidate => candidate.BodyId == bodyId);
        bool isFirstFootfall = body?.IsFirstFootfall == true;
        long reward = isFirstFootfall ? reference.Reward * 5 : reference.Reward;
        biologyCodexNotification = new BiologyCodexNotificationViewModel(
            reference.EntryId,
            bodyId.Value,
            GetString(root, "Name_Localised") ?? reference.DisplayName ?? reference.VariantName,
            reward,
            isFirstFootfall,
            !string.IsNullOrWhiteSpace(reference.ImageUrl)
        );
    }

    private BodyInformationViewModel? CreateBodyInformation(BodyInfoTarget? target)
    {
        if (target is null)
        {
            return null;
        }

        SystemScanBodySnapshot? body = target.Body;
        if (body is null || body.Kind is SystemBodyKind.Unknown or SystemBodyKind.Barycentre)
        {
            return BodyInformationViewModel.ScanRequired(target.BodyId, target.Name);
        }

        bool planetish =
            body.Kind is not SystemBodyKind.Star and not SystemBodyKind.Asteroid and not SystemBodyKind.Ring;
        double gravity = body.SurfaceGravity / 10d;
        return new BodyInformationViewModel(
            body.BodyId,
            body.WasDiscovered ? body.Name : "⚑ " + body.Name,
            FormatBodyClassLabel(body),
            $"{body.DistanceFromArrivalLs:N0} LS",
            string.Join(" · ", CreateBodyInfoMarkers(body)),
            FormatBodyScanValue(body),
            FormatBodyMappedValue(body, planetish),
            $"{body.SurfaceTemperature:N0} K",
            $"{gravity:N3} g",
            gravity >= HighGravityWarningLevel,
            IsBodyDssHighlight(body, planetish),
            FormatBodyPressure(body),
            planetish,
            FormatBiologicalSignals(body.BiologicalSignalCount),
            FormatBodyBiologyReward(body),
            FormatGeologicalSignals(body.GeologicalSignalCount),
            FormatBodyVolcanism(body, planetish),
            FormatAtmosphere(body),
            CreateAtmosphereCompositionRows(body),
            CreateMaterialRows(body),
            CreateRingRows(body),
            false
        );
    }

    private static string FormatBodyClassLabel(SystemScanBodySnapshot body) =>
        body.Kind == SystemBodyKind.Star
            ? LocalizationCatalog.TranslateTemplate(
                "{0} star",
                body.StarClass ?? LocalizationCatalog.TranslateLabel("Unknown")
            )
            : body.PlanetClass ?? "Unknown body";

    private static string FormatBodyScanValue(SystemScanBodySnapshot body) =>
        body.IsDssComplete ? "✓ " + FormatCredits(body.CurrentScanValue) : FormatCredits(body.ScanValue);

    private static string FormatBodyMappedValue(SystemScanBodySnapshot body, bool planetish) =>
        !body.IsDssComplete && planetish ? FormatCredits(body.EstimatedMappedValue) : string.Empty;

    private bool IsBodyDssHighlight(SystemScanBodySnapshot body, bool planetish)
    {
        if (!HighlightDssCandidates)
        {
            return false;
        }

        long value;
        if (body.IsDssComplete)
        {
            value = body.CurrentScanValue;
        }
        else if (planetish)
        {
            value = body.EstimatedMappedValue;
        }
        else
        {
            value = body.ScanValue;
        }

        return value > DssValueFloor;
    }

    private static string FormatBodyPressure(SystemScanBodySnapshot body) =>
        body.SurfacePressure <= 0 ? "None" : $"{body.SurfacePressure / 100_000d:N4} bar";

    private string FormatBodyBiologyReward(SystemScanBodySnapshot body)
    {
        if (body.BiologicalSignalCount <= 0)
        {
            return string.Empty;
        }

        return BiologySurveyViewModel
                .CreateBodyDetail(
                    snapshot,
                    body.BodyId,
                    exobiology,
                    new BiologySurveyBodyDetailOptions(
                        HighlightRegionalFirsts,
                        DimAnalyzedOrganisms,
                        HideGeoCountInBioSystem,
                        DisableBioPredictions
                    )
                    {
                        DiscoveryContext = biologyDiscoveryContext,
                        RewardThresholds = BiologyRewardThresholds,
                        PredictionEvaluator = biologyPredictionEvaluator,
                        ReferenceCatalog = biologyCatalog,
                    }
                )
                ?.RewardSummary
            ?? string.Empty;
    }

    private static string FormatBodyVolcanism(SystemScanBodySnapshot body, bool planetish) =>
        planetish && body.Kind != SystemBodyKind.GasGiant ? FormatVolcanism(body.Volcanism) : string.Empty;

    private static BodyCompositionRowViewModel[] CreateAtmosphereCompositionRows(SystemScanBodySnapshot body) =>
        body
            .AtmosphereComposition.OrderByDescending(entry => entry.Value)
            .Select(entry => new BodyCompositionRowViewModel(FormatIdentifier(entry.Key), $"{entry.Value:N2}%", false))
            .ToArray();

    private BodyCompositionRowViewModel[] CreateMaterialRows(SystemScanBodySnapshot body) =>
        HideBodyInfoMaterials
            ? []
            : body
                .Materials.OrderByDescending(entry => entry.Value)
                .Select(entry => new BodyCompositionRowViewModel(
                    FormatIdentifier(entry.Key),
                    $"{entry.Value:N2}%",
                    IsRareMaterial(entry.Key)
                ))
                .ToArray();

    private static BodyRingRowViewModel[] CreateRingRows(SystemScanBodySnapshot body) =>
        body
            .Rings.Select(ring => new BodyRingRowViewModel(
                GetRingName(body.Name, ring.Name),
                FormatRingClass(ring.RingClass)
            ))
            .ToArray();

    private BodyInfoTarget? ResolveBodyInfoTarget()
    {
        if (snapshot.SystemAddress is null)
        {
            return null;
        }

        OverlayGameMode mode = ResolveGameMode();
        bool requiresSelectedTarget =
            mode is OverlayGameMode.SystemMap or OverlayGameMode.Orrery or OverlayGameMode.ExternalPanel;
        SystemScanBodySnapshot? targetBody = ResolveTargetBody(requiresSelectedTarget);
        if (targetBody is null)
        {
            return null;
        }

        if (forceShowBodyInfo)
        {
            return new BodyInfoTarget(targetBody.BodyId, targetBody.Name, targetBody);
        }

        if (
            (mode is OverlayGameMode.SystemMap or OverlayGameMode.Orrery)
            && (timedBodyInformationBodyId != targetBody.BodyId || utcNow() >= timedBodyInformationExpiresAt)
        )
        {
            return null;
        }

        if (
            mode
            is OverlayGameMode.SystemMap
                or OverlayGameMode.Orrery
                or OverlayGameMode.ExternalPanel
                or OverlayGameMode.Saa
        )
        {
            return targetBody.IsDssComplete ? new BodyInfoTarget(targetBody.BodyId, targetBody.Name, targetBody) : null;
        }

        SystemScanBodySnapshot? currentBody = status?.HasLatitudeLongitude == true ? ResolveRetainedLocalBody() : null;
        return currentBody is null ? null : new BodyInfoTarget(currentBody.BodyId, currentBody.Name, currentBody);
    }

    private SystemScanBodySnapshot? ResolveTargetBody(bool requireDestination = false)
    {
        if (snapshot.SystemAddress is null || status is null)
        {
            return null;
        }

        if (status.Destination is { } destination)
        {
            if (destination.System != snapshot.SystemAddress)
            {
                return null;
            }

            if (destination.Body >= 0)
            {
                SystemScanBodySnapshot? selected = snapshot.Bodies.FirstOrDefault(candidate =>
                    candidate.BodyId == destination.Body
                );
                if (selected is not null && string.Equals(selected.Name, destination.Name, StringComparison.Ordinal))
                {
                    return selected;
                }
            }
        }

        if (requireDestination)
        {
            return null;
        }

        return status.HasLatitudeLongitude || IsWithinPostDssBiologyWindow ? ResolveRetainedLocalBody() : null;
    }

    private SystemScanBodySnapshot? ResolveRetainedLocalBody()
    {
        return ResolveLocalBody(status?.HasLatitudeLongitude == true || IsWithinPostDssBiologyWindow);
    }

    private SystemScanBodySnapshot? ResolveNearbyLocalBody()
    {
        return ResolveLocalBody(status?.HasLatitudeLongitude == true);
    }

    private FlightWarningLevel ResolveFlightWarningLevel()
    {
        double gravity = editorFlightWarningGravity ?? ResolveNearbyLocalBody()?.SurfaceGravity / 10d ?? 0;
        return gravity switch
        {
            >= 8 => ExtremeFlightWarning,
            >= 4 => HighRiskFlightWarning,
            >= 2 => ChallengingFlightWarning,
            _ => NoticeableFlightWarning,
        };
    }

    private static FlightWarningLevel CreateFlightWarningLevel(string color, string note, bool isExtreme = false)
    {
        var parsed = Color.Parse(color);
        return new FlightWarningLevel(
            note,
            new ImmutableSolidColorBrush(parsed),
            new ImmutableSolidColorBrush(Color.FromArgb(76, parsed.R, parsed.G, parsed.B)),
            isExtreme
        );
    }

    private void RaiseFlightWarningPresentationProperties()
    {
        OnPropertyChanged(nameof(FlightWarningBrush));
        OnPropertyChanged(nameof(FlightWarningDimBrush));
        OnPropertyChanged(nameof(FlightWarningNote));
        OnPropertyChanged(nameof(IsExtremeFlightWarning));
    }

    private SystemScanBodySnapshot? ResolveLocalBody(bool isAvailable)
    {
        if (!isAvailable)
        {
            return null;
        }

        SystemScanBodySnapshot? body = !string.IsNullOrWhiteSpace(status?.BodyName)
            ? snapshot.Bodies.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, status.BodyName, StringComparison.OrdinalIgnoreCase)
            )
            : null;
        return body
            ?? (
                snapshot.CurrentBodyId is { } currentBodyId
                    ? snapshot.Bodies.FirstOrDefault(candidate => candidate.BodyId == currentBodyId)
                    : null
            );
    }

    private static string FormatAtmosphere(SystemScanBodySnapshot body)
    {
        if (string.Equals(body.AtmosphereType, "EarthLike", StringComparison.OrdinalIgnoreCase))
        {
            return "Earth-like";
        }

        if (
            string.IsNullOrWhiteSpace(body.Atmosphere)
            || string.Equals(body.Atmosphere, "No atmosphere", StringComparison.OrdinalIgnoreCase)
        )
        {
            return body.IsLandable ? "None" : string.Empty;
        }

        return FormatIdentifier(
            body.Atmosphere.Replace(" atmosphere", string.Empty, StringComparison.OrdinalIgnoreCase)
        );
    }

    private static string FormatVolcanism(string? volcanism)
    {
        return
            string.IsNullOrWhiteSpace(volcanism)
            || string.Equals(volcanism, "No volcanism", StringComparison.OrdinalIgnoreCase)
            ? "None"
            : FormatIdentifier(volcanism.Replace(" volcanism", string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    private static string FormatIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string normalized = value.Replace('_', ' ').Trim();
        var output = new System.Text.StringBuilder(normalized.Length + 8);
        for (int index = 0; index < normalized.Length; index++)
        {
            char character = normalized[index];
            if (index > 0 && char.IsUpper(character) && char.IsLower(normalized[index - 1]))
            {
                output.Append(' ');
            }

            output.Append(character);
        }

        string result = output.ToString();
        return char.ToUpperInvariant(result[0]) + result[1..];
    }

    private static string FormatBiologicalSignals(int count) =>
        count switch
        {
            <= 0 => string.Empty,
            1 => "1 biological signal",
            _ => $"{count:N0} biological signals",
        };

    private static string FormatGeologicalSignals(int count) =>
        count switch
        {
            <= 0 => string.Empty,
            1 => "1 geological signal",
            _ => $"{count:N0} geological signals",
        };

    private static string GetRingName(string bodyName, string ringName)
    {
        string suffix = ringName.StartsWith(bodyName, StringComparison.OrdinalIgnoreCase)
            ? ringName[bodyName.Length..].Trim()
            : ringName;
        return string.IsNullOrWhiteSpace(suffix) ? "Ring" : suffix.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
    }

    private static string FormatRingClass(string? ringClass)
    {
        if (string.IsNullOrWhiteSpace(ringClass))
        {
            return "Unknown";
        }

        return FormatIdentifier(ringClass.Replace("eRingClass_", string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRareMaterial(string name)
    {
        return name.ToLowerInvariant()
            is "antimony"
                or "cadmium"
                or "mercury"
                or "molybdenum"
                or "niobium"
                or "polonium"
                or "ruthenium"
                or "technetium"
                or "tellurium"
                or "tin"
                or "tungsten"
                or "yttrium";
    }

    private bool IsInterestingFssBody(SystemScanBodySnapshot body)
    {
        if (
            !body.IsScanned
            || body.Kind
                is SystemBodyKind.Asteroid
                    or SystemBodyKind.Ring
                    or SystemBodyKind.Barycentre
                    or SystemBodyKind.Unknown
        )
        {
            return false;
        }

        bool valuableClass =
            body.IsTerraformable
            || body.PlanetClass?.StartsWith("Water ", StringComparison.Ordinal) == true
            || body.PlanetClass?.StartsWith("Ammonia ", StringComparison.Ordinal) == true
            || body.IsEarthLike;
        return valuableClass
            || body.BiologicalSignalCount > 0
            || !HideGeoCount && body.GeologicalSignalCount > 0
            || Math.Max(body.ScanValue, body.EstimatedMappedValue) >= FssBodyValueFloor;
    }

    private FssBodyRowViewModel CreateFssBodyRow(SystemScanBodySnapshot body)
    {
        bool dssWorthy =
            HighlightDssCandidates
            && body.EstimatedMappedValue > DssValueFloor
            && !(SkipDistantDssCandidates && body.DistanceFromArrivalLs > DssDistanceLimitLs)
            && !(SkipGasGiantsForDss && body.Kind == SystemBodyKind.GasGiant)
            && body.Kind != SystemBodyKind.Star;
        string className =
            body.Kind == SystemBodyKind.Star
                ? LocalizationCatalog.TranslateTemplate(
                    "{0} star",
                    body.StarClass ?? LocalizationCatalog.TranslateLabel("Unknown")
                )
                : (body.PlanetClass ?? "Unknown body").Replace("Sudarsky class", "Class", StringComparison.Ordinal);
        var markers = new List<string>();
        if (body.IsTerraformable || body.IsEarthLike)
        {
            markers.Add("TERRAFORMABLE");
        }

        if (body.IsFirstFootfall)
        {
            markers.Add("FIRST FOOTFALL");
        }

        return new FssBodyRowViewModel(
            body.WasDiscovered ? body.ShortName : "⚑ " + body.ShortName,
            className,
            string.Join(" · ", markers),
            body.IsDssComplete ? $"✓ {FormatCredits(body.CurrentScanValue)}" : FormatCredits(body.ScanValue),
            body.Kind != SystemBodyKind.Star && !body.IsDssComplete
                ? FormatCredits(body.EstimatedMappedValue)
                : string.Empty,
            body.BiologicalSignalCount,
            body.AnalyzedBiologicalSignalCount,
            HideGeoCount ? 0 : body.GeologicalSignalCount,
            HideGeoCount ? 0 : body.AnalyzedGeologicalSignalCount,
            dssWorthy || body.BiologicalSignalCount > 0,
            dssWorthy,
            body.IsDssComplete,
            body.IsLandable
        );
    }

    /// <summary>Groups each body's remaining DSS work and unscanned rings into one candidate with destination highlighting.</summary>
    private IEnumerable<SurveyBodyReferenceViewModel> CreateDssCandidates(string? destination)
    {
        var completedBodyNames = snapshot
            .Bodies.Where(body => body.IsDssComplete)
            .Select(body => body.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach (SystemScanBodySnapshot? body in snapshot.Bodies.OrderBy(body => body.BodyId))
        {
            if (!body.IsMappable)
            {
                continue;
            }

            SurveyBodyReferenceViewModel candidate = CreateBodyReference(body.ShortName, destination, body.BodyId) with
            {
                HasUnscannedRingA = IsRingUnscanned(body, completedBodyNames, 0),
                HasUnscannedRingB = IsRingUnscanned(body, completedBodyNames, 1),
                HasUnscannedRingC = IsRingUnscanned(body, completedBodyNames, 2),
            };
            if (candidate.HasUnscannedRings || !body.IsDssComplete && !ShouldSkipBodyDssCandidate(body))
            {
                yield return candidate;
            }
        }
    }

    /// <summary>Keeps a ring outstanding until its DSS record exists, respecting the Skip rings preference.</summary>
    private bool IsRingUnscanned(SystemScanBodySnapshot body, HashSet<string> completedBodyNames, int index)
    {
        if (SkipRingsForDss || index >= body.Rings.Count)
        {
            return false;
        }

        return !completedBodyNames.Contains(body.Rings[index].Name);
    }

    private bool ShouldSkipBodyDssCandidate(SystemScanBodySnapshot body) =>
        SkipGasGiantsForDss && body.Kind == SystemBodyKind.GasGiant
        || HighlightDssCandidates && body.EstimatedMappedValue < DssValueFloor
        || SkipDistantDssCandidates && body.DistanceFromArrivalLs > DssDistanceLimitLs;

    private List<string> CreateBodyInfoMarkers(SystemScanBodySnapshot body)
    {
        var markers = new List<string>();
        if (body.IsTerraformable || body.IsEarthLike)
        {
            markers.Add("TERRAFORMABLE");
        }

        if (!body.WasDiscovered && !body.WasMapped)
        {
            markers.Add("UNDISCOVERED");
        }
        else if (!body.WasMapped && body.IsDssComplete)
        {
            markers.Add("FIRST MAPPED");
        }
        else if (!body.WasMapped && !IsWithinBodyInfoBubble)
        {
            markers.Add("UNMAPPED");
        }

        return markers;
    }

    private string? GetDestinationShortName()
    {
        string? name = status?.Destination?.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string shortName =
            !string.IsNullOrWhiteSpace(snapshot.SystemName)
            && name.StartsWith(snapshot.SystemName, StringComparison.Ordinal)
                ? name[snapshot.SystemName.Length..]
                : name;
        return string.IsNullOrWhiteSpace(shortName)
            ? name
            : shortName.Replace(" ", string.Empty, StringComparison.Ordinal);
    }

    private SurveyBodyReferenceViewModel CreateBodyReference(string name, string? destination, int? bodyId)
    {
        bool isDestination =
            bodyId is { } id && status?.Destination is { System: > 0 } selected
                ? selected.System == snapshot.SystemAddress && selected.Body == id
                : string.Equals(name, destination, StringComparison.Ordinal);
        return new SurveyBodyReferenceViewModel(
            name,
            isDestination,
            string.IsNullOrWhiteSpace(destination)
                || name.Length > 0 && destination.Length > 0 && name[0] == destination[0]
        );
    }

    private bool SetPreference<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (!SetField(ref field, value, propertyName))
        {
            return false;
        }

        SavePreferences();
        RaiseVisibilityProperties();
        return true;
    }

    private void SavePreferences()
    {
        try
        {
            settingsStore.Save(
                new SystemSurveyPreferences(
                    AutoShowBodyInfo,
                    ShowBodyInfoInSystemMap,
                    BodyInformationPreviewExtensionSeconds,
                    BodyPredictionPreviewExtensionSeconds,
                    ShowBodyInfoInOrbit,
                    ShowBodyInfoAtSurface,
                    HideBodyInfoInBubble,
                    BodyInfoBubbleSizeLy,
                    HideBodyInfoMaterials,
                    AutoShowFlightWarnings,
                    HighGravityWarningLevel,
                    UseExternalData,
                    UseExternalBioData,
                    AutoShowBioSystem,
                    AutoShowBioStatus,
                    AutoHideBioPlotOnRepeat,
                    KeepBioPlottersVisibleAfterDss,
                    BioPlotterDssDurationSeconds,
                    AutoShowPriorScans,
                    SkipPriorScansLowValue,
                    PriorScanMinimumValue,
                    HideOwnCanonnSignals,
                    ShowCanonnSignalsOnRadar,
                    UseSmallCanonnRadarCircles,
                    AutoShowSurfaceRadar,
                    AutoShowMiniTrack,
                    SurfaceRadarSize,
                    AutoHideSurfaceRadarWithoutLandingGear,
                    AutoRemoveTrackerOnSampling,
                    AutoRemoveTrackerOnFinalSample,
                    AutoTrackCompositionScans,
                    SkipAnalyzedCompositionScans,
                    DrawBodyBiosOnlyWhenNear,
                    HighlightRegionalFirsts,
                    DimAnalyzedOrganisms,
                    HideGeoCountInBioSystem,
                    DisableBioPredictions,
                    ShowTemperatureRangeDebug,
                    AutoShowLastFssBody,
                    AutoShowFssInfo,
                    ShowFssInfoInSystemMap,
                    FssBodiesBeforeScrolling,
                    ShowFssInfoInNavigationPanel,
                    AutoShowSystemStatus,
                    HideGeoCount,
                    FssBodyValueFloor,
                    HighlightDssCandidates,
                    DssValueFloor,
                    SkipDistantDssCandidates,
                    DssDistanceLimitLs,
                    SkipGasGiantsForDss,
                    SkipRingsForDss,
                    ShowNonBodySignals,
                    FssTuningDetector,
                    SuppressForActiveBuildProjects,
                    ShowSurfaceRadarOnlyWhenGeneticSamplerDrawn
                )
            );
            SettingsStatus = string.Empty;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SettingsStatus =
                "The system-survey preference changed for this "
                + "session but could not be saved: "
                + exception.Message;
        }
    }

    private void SetFssTuningDetectorPreference(FssTuningDetectorSettings value)
    {
        if (fssTuningDetector == value)
        {
            return;
        }

        fssTuningDetector = value;
        OnPropertyChanged(nameof(FssTuningDetector));
        OnPropertyChanged(nameof(FssTuningDetectorEnabled));
        OnPropertyChanged(nameof(SaveFssTuningDiagnosticImages));
        OnPropertyChanged(nameof(HasFssTuningDetectorStatus));
        if (!value.Enabled)
        {
            ResetFssTuningDetection();
        }

        SavePreferences();
        RaiseVisibilityProperties();
    }

    /// <summary>Projects survey events and updates session, hyperspace, and biology timing state.</summary>
    private void ApplyJournalEvent(JournalEventEnvelope journalEvent)
    {
        if (
            status?.GuiFocus == GuiFocus.Fss
            && (UseNhoeFss || FssTuningDetectorEnabled)
            && journalEvent.EventName == "Scan"
            && !HasRingParent(journalEvent.Payload)
        )
        {
            ApplyFssTuningScan();
        }

        state.Apply(journalEvent);
        switch (journalEvent.EventName)
        {
            case "Fileheader":
            case "LoadGame":
                musicTrack = null;
                fsdJumping = false;
                break;

            case "StartJump" when GetString(journalEvent.Payload, "JumpType") == "Hyperspace":
                fsdJumping = true;
                break;

            case "Location":
            case "FSDJump":
            case "CarrierJump":
            case "Died":
            case "Resurrect":
                fsdJumping = false;
                break;

            case "Music":
                musicTrack = GetString(journalEvent.Payload, "MusicTrack");
                if (string.Equals(musicTrack, "MainMenu", StringComparison.Ordinal))
                {
                    fsdJumping = false;
                }

                break;

            case "SAAScanComplete":
                lastDssCompletedAt = journalEvent.Timestamp ?? utcNow();
                dssVisibilityWindowWasActive = IsWithinPostDssBiologyWindow;
                OnPropertyChanged(nameof(IsWithinPostDssBiologyWindow));
                break;
        }
    }

    private void ApplyFssTuningScan()
    {
        lastFssTuningScanAt = utcNow();
        bool tuned = lastFssTuningScanAt.ToUnixTimeMilliseconds() - nhoeTunedAt is >= -250 and <= 3000;
        nhoeTunedAt = null;
        fssTuningState = tuned
            ? FssTuningDetectionState.Yellow
            : FssTuningState switch
            {
                FssTuningDetectionState.Waiting => FssTuningDetectionState.Skipped,
                FssTuningDetectionState.Skipped => FssTuningDetectionState.Skipped,
                _ => FssTuningDetectionState.Waiting,
            };
        fssTuningRevision++;
        RaiseFssTuningProperties();
    }

    private void ResetFssTuningDetection(bool keepCue = false)
    {
        if (!keepCue)
        {
            nhoeTunedAt = null;
        }
        if (fssTuningState == FssTuningDetectionState.None && lastFssTuningScanAt == default)
        {
            return;
        }

        fssTuningState = FssTuningDetectionState.None;
        lastFssTuningScanAt = default;
        fssTuningRevision++;
        RaiseFssTuningProperties();
    }

    private void RaiseFssTuningProperties()
    {
        OnPropertyChanged(nameof(FssTuningState));
        OnPropertyChanged(nameof(IsFssTuningDetectionPending));
        OnPropertyChanged(nameof(FssTuningIndicator));
        OnPropertyChanged(nameof(HasFssTuningIndicator));
    }

    private void RaiseVisibilityProperties()
    {
        OnPropertyChanged(nameof(ShouldShowFssInfo));
        OnPropertyChanged(nameof(ShouldShowLastFssBody));
        OnPropertyChanged(nameof(ShouldShowBodyInfo));
        OnPropertyChanged(nameof(ShouldShowBioSystem));
        OnPropertyChanged(nameof(ShouldShowBioStatus));
        OnPropertyChanged(nameof(ShouldLoadPriorScans));
        OnPropertyChanged(nameof(ShouldShowSystemStatus));
        OnPropertyChanged(nameof(ShouldShowFlightWarning));
    }

    private OverlayGameMode ResolveGameMode()
    {
        return OverlayGameModeResolver.Resolve(status, fsdJumping, musicTrack);
    }

    private static string FormatCredits(long value)
    {
        return value switch
        {
            >= 1_000_000 => $"{value / 1_000_000d:N2} M CR",
            >= 1_000 => $"{value / 1_000d:N1} K CR",
            _ => $"{value:N0} CR",
        };
    }

    private static string? GetString(System.Text.Json.JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool HasRingParent(System.Text.Json.JsonElement root)
    {
        if (
            !root.TryGetProperty("Parents", out JsonElement parents)
            || parents.ValueKind != System.Text.Json.JsonValueKind.Array
        )
        {
            return false;
        }

        return parents
            .EnumerateArray()
            .Where(parent => parent.ValueKind == System.Text.Json.JsonValueKind.Object)
            .SelectMany(parent => parent.EnumerateObject())
            .Any(property => string.Equals(property.Name, "Ring", StringComparison.OrdinalIgnoreCase));
    }

    private static long? GetInt64(System.Text.Json.JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt64(out long number))
        {
            return number;
        }

        return value.ValueKind == System.Text.Json.JsonValueKind.String && long.TryParse(value.GetString(), out number)
            ? number
            : null;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed record FssTuningCaptureRequest(
    long Revision,
    FssTuningDetectionState State,
    FssTuningDetectorSettings Settings
);

public sealed record BodyInformationViewModel(
    int BodyId,
    string Name,
    string BodyClass,
    string Distance,
    string Markers,
    string ScanValue,
    string MappedValue,
    string Temperature,
    string Gravity,
    bool IsHighGravity,
    bool IsHighValue,
    string Pressure,
    bool IsPlanet,
    string BiologicalSignals,
    string BiologicalReward,
    string GeologicalSignals,
    string Volcanism,
    string Atmosphere,
    IReadOnlyList<BodyCompositionRowViewModel> AtmosphereComposition,
    IReadOnlyList<BodyCompositionRowViewModel> Materials,
    IReadOnlyList<BodyRingRowViewModel> Rings,
    bool IsScanRequired
)
{
    public static BodyInformationViewModel Empty { get; } =
        new(
            0,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            false,
            false,
            string.Empty,
            false,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            [],
            [],
            [],
            false
        );

    public bool HasMarkers => !string.IsNullOrWhiteSpace(Markers);

    public bool HasMappedValue => !string.IsNullOrWhiteSpace(MappedValue);

    public bool HasBiologicalSignals => !string.IsNullOrWhiteSpace(BiologicalSignals);

    public bool HasBiologicalReward => !string.IsNullOrWhiteSpace(BiologicalReward);

    public bool HasGeologicalSignals => !string.IsNullOrWhiteSpace(GeologicalSignals);

    public bool HasVolcanism => !string.IsNullOrWhiteSpace(Volcanism);

    public bool HasAtmosphere => !string.IsNullOrWhiteSpace(Atmosphere);

    public bool HasAtmosphereComposition => AtmosphereComposition.Count > 0;

    public bool HasMaterials => Materials.Count > 0;

    public bool HasRings => Rings.Count > 0;

    public static BodyInformationViewModel ScanRequired(int bodyId, string name)
    {
        return new BodyInformationViewModel(
            bodyId,
            name,
            "Detailed scan required",
            string.Empty,
            string.Empty,
            "—",
            string.Empty,
            string.Empty,
            string.Empty,
            false,
            false,
            string.Empty,
            false,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            [],
            [],
            [],
            true
        );
    }
}

public sealed record BodyCompositionRowViewModel(string Name, string Value, bool IsRare);

public sealed record BodyRingRowViewModel(string Name, string RingClass)
{
    public string DisplayText => $"{Name} · {LocalizationCatalog.TranslateLabel(RingClass)}";
}

internal sealed record BodyInfoTarget(int BodyId, string Name, SystemScanBodySnapshot? Body);

internal sealed record FlightWarningLevel(string Note, IBrush Brush, IBrush DimBrush, bool IsExtreme);

public sealed record FssBodyRowViewModel(
    string Name,
    string BodyClass,
    string Markers,
    string ScanValue,
    string DssValue,
    int BiologicalSignalCount,
    int AnalyzedBiologicalSignalCount,
    int GeologicalSignalCount,
    int AnalyzedGeologicalSignalCount,
    bool IsHighlighted,
    bool IsDssCandidate,
    bool IsSurfaceScanned,
    bool IsLandable = false
)
{
    public bool HasMarkers => !string.IsNullOrWhiteSpace(Markers);

    public bool HasDssValue => !string.IsNullOrWhiteSpace(DssValue);

    public bool HasBiologicalSignals => BiologicalSignalCount > 0;

    public bool HasGeologicalSignals => GeologicalSignalCount > 0;

    public bool AreBiologicalSignalsComplete =>
        BiologicalSignalCount > 0 && AnalyzedBiologicalSignalCount >= BiologicalSignalCount;

    public bool AreGeologicalSignalsComplete =>
        GeologicalSignalCount > 0 && AnalyzedGeologicalSignalCount >= GeologicalSignalCount;

    public bool ShowSeparatorBeforeGeologicalSignals => HasMarkers && HasGeologicalSignals;

    public bool ShowSeparatorBeforeBiologicalSignals => HasBiologicalSignals && (HasMarkers || HasGeologicalSignals);

    public string BiologicalSignalsText =>
        BiologicalSignalCount == 1 ? "1 GENUS" : $"{BiologicalSignalCount:N0} GENERA";

    public string GeologicalSignalsText => GeologicalSignalCount == 1 ? "1 GEO" : $"{GeologicalSignalCount:N0} GEO";
}

public sealed record SurveyBodyReferenceViewModel(string Name, bool IsDestination, bool IsLocalGroup)
{
    public bool HasUnscannedRingA { get; init; }

    public bool HasUnscannedRingB { get; init; }

    public bool HasUnscannedRingC { get; init; }

    public bool HasUnscannedRings => HasUnscannedRingA || HasUnscannedRingB || HasUnscannedRingC;
}
