using System.Collections.Concurrent;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.EdAstro;
using SrvSurvey.Core.Edsm;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Inara;
using SrvSurvey.Core.Network;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Runtime;

namespace SrvSurvey.Desktop.ViewModels;

internal sealed class MainWindowViewModelTestBuilder
{
    private static readonly HttpClient OfflineNetwork = new(new OfflineNetworkHandler());
    private static readonly ConcurrentBag<string> IsolatedRoots = [];

    static MainWindowViewModelTestBuilder()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupIsolatedRoots();
    }

    private AppDataPaths? appDataPaths;
    private ApplicationLogService? applicationLogService;
    private IBoxelSystemResolver? boxelSystemResolver;
    private DesktopBehaviorSettingsStore? desktopBehaviorSettingsStore;
    private GlobalInputSettingsViewModel? inputSettings;
    private IEddnPublisher? eddnPublisher;
    private IEdAstroPublisher? edAstroPublisher;
    private HttpClient? externalNetworkClient;
    private IFirstFootfallInferenceService? firstFootfallInferenceService;
    private CommanderProfileViewModel? frontierProfile;
    private IGameWindowSwitcher? gameWindowSwitcher;
    private GreenGasGiantPublicationCoordinator? greenGasGiantPublicationCoordinator;
    private GuardianOverlaySettingsStore? guardianOverlaySettingsStore;
    private HumanSiteSettingsStore? humanSiteSettingsStore;
    private IInaraPublisher? inaraPublisher;
    private IEdsmPublisher? edsmPublisher;
    private OverlayThemeSettingsViewModel? overlayThemeSettings;
    private IScreenshotProcessingService? screenshotProcessingService;
    private TimeProvider? screenshotTimeProvider;
    private StationInfoSettingsStore? stationInfoSettingsStore;
    private ISystemBodyDataClient? systemBodyDataClient;
    private IExplorationPoiClient? explorationPoiClient;
    private IEliteGameProcessDetector? eliteGameProcessDetector;
    private TimeSpan? systemBodyDataRetryDelay;
    private string? targetFrontierId;
    private SrvSurvey.Core.Journal.JournalSwitchResume? commanderSwitchJournalResume;
    private bool allowAutomaticCommanderSwitch;
    private bool suppressInitialOtherCommanderSwitch;
    private IVoxStellarPublisher? voxStellarPublisher;
    private bool isDiagnosticReplay;
    private bool allowPlatformJournalDiscovery;
    private TimeSpan? idleHousekeepingInterval;
    private string? diagnosticReplayStatus;
    private Action<MainWindowViewModelConstructionCheckpoint>? checkpoint;

    public static MainWindowViewModel Create(string? configuredJournalDirectory) =>
        new MainWindowViewModelTestBuilder().Build(configuredJournalDirectory);

    public static MainWindowViewModel Create(
        string? configuredJournalDirectory,
        Action<MainWindowViewModelTestBuilder> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new MainWindowViewModelTestBuilder();
        configure(builder);
        return builder.Build(configuredJournalDirectory);
    }

    /// <summary>Provides build for the isolated test fixture.</summary>
    private MainWindowViewModel Build(string? configuredJournalDirectory)
    {
        return MainWindowViewModelFactory.CreateForTesting(
            configuredJournalDirectory,
            new MainWindowViewModelConstructionContext
            {
                Foundation = new MainWindowFoundationInputs
                {
                    AppDataPaths = appDataPaths ?? CreateIsolatedPaths(),
                    InputSettings = inputSettings,
                    ApplicationLogService = applicationLogService,
                    TargetFrontierId = targetFrontierId,
                    CommanderSwitchJournalResume = commanderSwitchJournalResume,
                    AllowAutomaticCommanderSwitch = allowAutomaticCommanderSwitch,
                    SuppressInitialOtherCommanderSwitch = suppressInitialOtherCommanderSwitch,
                    FrontierProfile = frontierProfile,
                    FrontierAccountServiceFactory = static _ => new DiagnosticReplayFrontierAccountService(),
                    ControllerDeviceProvider = OfflineControllerDeviceProvider.Instance,
                    IdleHousekeepingInterval = idleHousekeepingInterval,
                    ExternalNetworkClient = externalNetworkClient ?? OfflineNetwork,
                    IsDiagnosticReplay = isDiagnosticReplay,
                    AllowPlatformJournalDiscovery = allowPlatformJournalDiscovery,
                    DiagnosticReplayStatus = diagnosticReplayStatus,
                },
                Overlay = new MainWindowOverlayInputs
                {
                    OverlayThemeSettings = overlayThemeSettings,
                    ScreenshotProcessingService = screenshotProcessingService,
                    ScreenshotTimeProvider = screenshotTimeProvider,
                    GuardianOverlaySettingsStore = guardianOverlaySettingsStore,
                    DesktopBehaviorSettingsStore = desktopBehaviorSettingsStore,
                },
                Exploration = new MainWindowExplorationInputs
                {
                    BoxelSystemResolver = boxelSystemResolver,
                    FirstFootfallInferenceService = firstFootfallInferenceService,
                    SystemBodyDataClient = systemBodyDataClient,
                    ExplorationPoiClient = explorationPoiClient,
                    EliteGameProcessDetector = eliteGameProcessDetector ?? OfflineEliteGameProcessDetector.Instance,
                    SystemBodyDataRetryDelay = systemBodyDataRetryDelay,
                    HumanSiteSettingsStore = humanSiteSettingsStore,
                },
                Travel = new MainWindowTravelInputs
                {
                    GameWindowSwitcher = gameWindowSwitcher ?? new OfflineGameWindowSwitcher(),
                    StationInfoSettingsStore = stationInfoSettingsStore,
                },
                Online = new MainWindowOnlineInputs
                {
                    EddnPublisher = eddnPublisher,
                    EdAstroPublisher = edAstroPublisher,
                    VoxStellarPublisher = voxStellarPublisher,
                    InaraPublisher = inaraPublisher,
                    EdsmPublisher = edsmPublisher,
                    GreenGasGiantPublicationCoordinator = greenGasGiantPublicationCoordinator,
                },
                Checkpoint = checkpoint,
            }
        );
    }

    public MainWindowViewModelTestBuilder WithAppDataPaths(AppDataPaths value) => Set(ref appDataPaths, value);

    public MainWindowViewModelTestBuilder WithCommanderSwitchJournalResume(
        SrvSurvey.Core.Journal.JournalSwitchResume value
    ) => Set(ref commanderSwitchJournalResume, value);

    /// <summary>Injects exploration poi client into the isolated main-window fixture.</summary>
    public MainWindowViewModelTestBuilder WithExplorationPoiClient(IExplorationPoiClient value) =>
        Set(ref explorationPoiClient, value);

    public MainWindowViewModelTestBuilder WithApplicationLogService(ApplicationLogService value) =>
        Set(ref applicationLogService, value);

    public MainWindowViewModelTestBuilder WithBoxelSystemResolver(IBoxelSystemResolver value) =>
        Set(ref boxelSystemResolver, value);

    public MainWindowViewModelTestBuilder WithDesktopBehaviorSettingsStore(DesktopBehaviorSettingsStore value) =>
        Set(ref desktopBehaviorSettingsStore, value);

    /// <summary>Injects ed astro publisher into the isolated main-window fixture.</summary>
    public MainWindowViewModelTestBuilder WithEdAstroPublisher(IEdAstroPublisher value) =>
        Set(ref edAstroPublisher, value);

    public MainWindowViewModelTestBuilder WithEddnPublisher(IEddnPublisher value) => Set(ref eddnPublisher, value);

    public MainWindowViewModelTestBuilder WithExternalNetworkClient(HttpClient value) =>
        Set(ref externalNetworkClient, value);

    private sealed class OfflineNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    public MainWindowViewModelTestBuilder WithFirstFootfallInferenceService(IFirstFootfallInferenceService value) =>
        Set(ref firstFootfallInferenceService, value);

    public MainWindowViewModelTestBuilder WithFrontierProfile(CommanderProfileViewModel value) =>
        Set(ref frontierProfile, value);

    public MainWindowViewModelTestBuilder WithGameWindowSwitcher(IGameWindowSwitcher value) =>
        Set(ref gameWindowSwitcher, value);

    public MainWindowViewModelTestBuilder WithGreenGasGiantPublicationCoordinator(
        GreenGasGiantPublicationCoordinator value
    ) => Set(ref greenGasGiantPublicationCoordinator, value);

    public MainWindowViewModelTestBuilder WithGuardianOverlaySettingsStore(GuardianOverlaySettingsStore value) =>
        Set(ref guardianOverlaySettingsStore, value);

    public MainWindowViewModelTestBuilder WithHumanSiteSettingsStore(HumanSiteSettingsStore value) =>
        Set(ref humanSiteSettingsStore, value);

    public MainWindowViewModelTestBuilder WithInputSettings(GlobalInputSettingsViewModel value) =>
        Set(ref inputSettings, value);

    public MainWindowViewModelTestBuilder WithInaraPublisher(IInaraPublisher value) => Set(ref inaraPublisher, value);

    public MainWindowViewModelTestBuilder WithEdsmPublisher(IEdsmPublisher value) => Set(ref edsmPublisher, value);

    public MainWindowViewModelTestBuilder WithOverlayThemeSettings(OverlayThemeSettingsViewModel value) =>
        Set(ref overlayThemeSettings, value);

    public MainWindowViewModelTestBuilder WithScreenshotTimeProvider(TimeProvider value) =>
        Set(ref screenshotTimeProvider, value);

    public MainWindowViewModelTestBuilder WithScreenshotProcessingService(IScreenshotProcessingService value) =>
        Set(ref screenshotProcessingService, value);

    public MainWindowViewModelTestBuilder WithStationInfoSettingsStore(StationInfoSettingsStore value) =>
        Set(ref stationInfoSettingsStore, value);

    public MainWindowViewModelTestBuilder WithSystemBodyDataClient(ISystemBodyDataClient value) =>
        Set(ref systemBodyDataClient, value);

    public MainWindowViewModelTestBuilder WithEliteGameProcessDetector(IEliteGameProcessDetector value) =>
        Set(ref eliteGameProcessDetector, value);

    public MainWindowViewModelTestBuilder WithSystemBodyDataRetryDelay(TimeSpan value)
    {
        systemBodyDataRetryDelay = value;
        return this;
    }

    public MainWindowViewModelTestBuilder WithTargetFrontierId(string? value)
    {
        targetFrontierId = value;
        return this;
    }

    public MainWindowViewModelTestBuilder WithAllowAutomaticCommanderSwitch(
        bool allow = true,
        bool suppressInitialOtherCommanderSwitch = false
    )
    {
        allowAutomaticCommanderSwitch = allow;
        this.suppressInitialOtherCommanderSwitch = suppressInitialOtherCommanderSwitch;
        return this;
    }

    public MainWindowViewModelTestBuilder WithVoxStellarPublisher(IVoxStellarPublisher value) =>
        Set(ref voxStellarPublisher, value);

    private sealed class OfflineGameWindowSwitcher : IGameWindowSwitcher
    {
        public int GetAvailableWindowCount() => 0;

        public bool TryActivateCurrent() => false;

        public bool TryActivateNext() => false;

        public void Dispose() { }
    }

    internal sealed class OfflineControllerDeviceProvider : IControllerDeviceProvider
    {
        public static OfflineControllerDeviceProvider Instance { get; } = new();

        public ControllerDeviceDiscoveryResult Discover() => new([], ErrorMessage: null);
    }

    internal sealed class OfflineEliteGameProcessDetector : IEliteGameProcessDetector
    {
        public static OfflineEliteGameProcessDetector Instance { get; } = new();

        public bool IsRunning() => false;

        public int? TryGetRunningProcessCount() => 0;
    }

    public MainWindowViewModelTestBuilder WithIdleHousekeepingInterval(TimeSpan value)
    {
        idleHousekeepingInterval = value;
        return this;
    }

    public MainWindowViewModelTestBuilder WithPlatformJournalDiscovery(bool allow = true)
    {
        allowPlatformJournalDiscovery = allow;
        return this;
    }

    public MainWindowViewModelTestBuilder AsDiagnosticReplay(string status)
    {
        isDiagnosticReplay = true;
        diagnosticReplayStatus = status;
        return this;
    }

    public MainWindowViewModelTestBuilder FailAt(MainWindowViewModelConstructionCheckpoint value, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        checkpoint = current =>
        {
            if (current == value)
            {
                throw failure;
            }
        };
        return this;
    }

    private MainWindowViewModelTestBuilder Set<T>(ref T? field, T value)
        where T : class
    {
        field = value ?? throw new ArgumentNullException(nameof(value));
        return this;
    }

    private static AppDataPaths CreateIsolatedPaths()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-window-{Guid.NewGuid():N}");
        IsolatedRoots.Add(root);
        return new AppDataPaths(
            Path.Combine(root, "config"),
            Path.Combine(root, "data"),
            Path.Combine(root, "cache"),
            []
        );
    }

    private static void CleanupIsolatedRoots()
    {
        while (IsolatedRoots.TryTake(out string? root))
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup at test host exit.
            }
        }
    }
}
