using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Input;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Combat;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Diagnostics.Replay;
using SrvSurvey.Core.Discord;
using SrvSurvey.Core.EdAstro;
using SrvSurvey.Core.Edsm;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Guardian;
using SrvSurvey.Core.Inara;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Journeys;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Network;
using SrvSurvey.Core.Quests;
using SrvSurvey.Core.Routes;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Settlements;
using SrvSurvey.Core.Storage;
using SrvSurvey.Core.Travel;
using SrvSurvey.Core.Updates;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.Theming;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : INotifyPropertyChanged, IDisposable, IAsyncDisposable
{
    internal static string PublicationSoftwareVersion { get; } =
        ReleaseVersion.FromAssembly(typeof(MainWindowViewModel).Assembly).ToString();
    private const string OverviewNavigationKey = "overview";

    private static readonly TimeSpan DefaultSystemBodyDataRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaximumSystemBodyDataRetryDelay = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan DefaultMonitorPollingInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaximumIdleMonitorPollingInterval = TimeSpan.FromSeconds(3);
    private const int MaximumSystemBodyDataRetryAttempts = 3;

    private const string Unavailable = "—";
    private const string ExplorationNavigationKey = "exploration";
    private const string MiningNavigationKey = "mining";
    private const string MineMapNavigationKey = "mine-map";
    private const string ExobiologyNavigationKey = "exobiology";
    private const string TravelNavigationKey = "travel";
    private const string JourneysNavigationKey = "journeys";
    private const string BoxelNavigationKey = "boxel";
    private const string SearchNavigationKey = "search";
    private const string BookmarksNavigationKey = "bookmarks";
    private const string GuardianNavigationKey = "guardian";
    private const string QuestsNavigationKey = "quests";
    private const string ColonisationNavigationKey = "colonisation";
    private const string DiagnosticsNavigationKey = "diagnostics";
    private const string SettingsNavigationKey = "settings";
    private const string GuidesNavigationKey = "guides";
    private const string SurveyNavigationGroup = "survey";
    private const string NavigationNavigationGroup = "navigation";
    private const string ActivitiesNavigationGroup = "activities";
    private const string CommanderProfileLoadFailedMessage = "The commander profile could not be loaded.";

    private readonly JournalFolderResolution folderResolution;
    private readonly JournalDirectoryMonitor? journalMonitor;
    private readonly JournalProjectionState projectionState = new();
    private readonly JournalProjection journalProjections;
    private readonly MainWindowViewModelConstructionRollback ownedCleanup;
    private readonly Lazy<GuidesViewModel> guides = new(() => new GuidesViewModel(GuideCatalog.Create()));

    private JournalSessionState journalState => projectionState.Session;
    private ExplorationState explorationState => projectionState.Exploration;
    private ExobiologyState exobiologyState => projectionState.Exobiology;
    private readonly CommanderProfileStore commanderProfileStore;
    private readonly CommanderCodexStore commanderCodexStore;
    private readonly CommanderCodexJournalTracker commanderCodexJournalTracker;
    private readonly SystemScanPersistenceStore systemScanPersistenceStore;
    private readonly SystemBodyDataRetryStore systemBodyDataRetryStore;
    private readonly ISystemBodyDataClient? systemBodyDataClient;
    private readonly IEliteGameProcessDetector eliteGameProcessDetector;
    private readonly TimeSpan systemBodyDataRetryDelay;
    private readonly TimeSpan idleHousekeepingInterval;
    private CargoInventoryState cargoInventoryState => projectionState.CargoInventory;
    private readonly FirstFootfallInferenceSettingsStore firstFootfallInferenceSettingsStore;
    // DisposeAsync releases these owned resources through ownedCleanup.
    // The analyzers cannot follow the delegated cleanup stack.
#pragma warning disable CA2213, S2930
    private readonly JournalSourceRegistry journalSources;
    private readonly CommanderClaimRegistry commanderClaims;
    private readonly CompanionTimelineStore companionTimelineStore;
    private readonly IFirstFootfallInferenceService firstFootfallInferenceService;
    private bool firstFootfallDisposed;
    private readonly CancellationTokenSource firstFootfallInferenceCancellation = new();
    private readonly SemaphoreSlim journalUpdateGate = new(1, 1);
    private readonly Lock journalUpdateLifetime = new();
    private int journalUpdateUsers;
    private TaskCompletionSource? journalUpdatesDrained;

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "The system-body worker disposes the captured source in its finally block."
    )]
    private CancellationTokenSource? systemBodyDataCancellation;
    private readonly RouteAutoCopyCoordinator routeAutoCopyCoordinator;
    private readonly PriorScansPanelAvailabilityBinding priorScansPanelAvailability;
    private readonly BoxelSearchSession boxelSearchSession;
    private readonly BoxelSurveyStatsCoordinator boxelSurveyStats;
    private readonly FallbackSystemNameSuggestionClient boxelNameSuggestions;
    private readonly QuestRuntimeCoordinator questRuntimeCoordinator;
    private readonly HttpClient? visitedStarsHttpClient;
#pragma warning restore CA2213, S2930
    private readonly GreenGasGiantPublicationCoordinator greenGasGiantPublicationCoordinator;
    private readonly IEddnPublisher eddnPublisher;
    private readonly IEdAstroPublisher edAstroPublisher;
    private readonly IVoxStellarPublisher voxStellarPublisher;
    private readonly IInaraPublisher inaraPublisher;
    private readonly IEdsmPublisher edsmPublisher;
    private readonly RavenThemeService? themeService;
    private readonly LegacyProfileImporter profileImporter;
    private readonly Func<IReadOnlyList<string>> profileJournalDirectories;
    private readonly CommanderProfileCatalog sharedCommanderProfileCatalog;
    private readonly CommanderProfileCatalog availableJournalsCommanderCatalog;
    private readonly QuestSettingsStore questSettingsStore;
    private readonly ApplicationLogService? applicationLogService;
    private Func<DirectoryInfo, Task<bool>>? journalCommandDirectoryLauncher;
    private Func<Task>? journalCommandShutdownRequester;
    private Func<string, Task>? journalCommandClipboardWriter;
    private readonly WorkspaceAsyncCommand importLegacyProfileCommand;
    private readonly WorkspaceAsyncCommand resetExplorationCommand;
    private readonly WorkspaceAsyncCommand cancelResetExplorationCommand;
    private readonly WorkspaceAsyncCommand resetExobiologyCommand;
    private readonly WorkspaceAsyncCommand cancelResetExobiologyCommand;
    private readonly WorkspaceAsyncCommand clearSurfaceTrackersCommand;
    private readonly WorkspaceAsyncCommand toggleFirstFootfallCommand;
    private bool isBusy;
    private bool isImportingProfile;
    private bool acceptsProfileImportProgress;
    private ProfileImportStage? lastLoggedProfileImportStage;
    private string statusMessage;
    private string commanderName = Unavailable;
    private string frontierId = Unavailable;
    private string gameDescription = Unavailable;
    private string gameMode = Unavailable;
    private string systemDescription = Unavailable;
    private string overviewSystemName = Unavailable;
    private long? overviewSystemAddress;
    private string bodyName = Unavailable;
    private string sessionState = "Waiting for journal";
    private string lastUpdated = string.Empty;
    private string themeStatusMessage = string.Empty;
    private string vehicleState = Unavailable;
    private string surfacePosition = Unavailable;
    private string headingAndAltitude = Unavailable;
    private string gameUiFocus = Unavailable;
    private string estimatedExplorationValue = "0 CR";
    private string explorationJumps = "0";
    private string explorationDistance = "0.0 ly";
    private string explorationBodies = "Scanned: 0, DSS: 0, Landed: 0";
    private string explorationStatusMessage = "Waiting for commander profile.";
    private string unclaimedBioRewards = "0 CR";
    private string unclaimedBioScans = "0 samples";
    private string organicScanProgress = "Ready for sample 1 of 3";
    private string activeOrganicSpecies = Unavailable;
    private string organicSampleRange = Unavailable;
    private string bioFirstFootfall = "Unknown";
    private bool isCurrentBodyFirstFootfall;
    private bool canToggleCurrentBodyFirstFootfall;
    private bool isOrganicSample1Complete;
    private bool isOrganicSample2Complete;
    private string exobiologyStatusMessage = "Waiting for commander profile.";
    private string commanderCodexStatusMessage = "Waiting for Commander Codex journal entries.";
    private bool isResetExobiologyPending;
    private string? activeProfileFrontierId
    {
        get => projectionState.ProfileFrontierId;
        set => projectionState.ProfileFrontierId = value;
    }
    private string? activeProfileCommanderName
    {
        get => projectionState.ProfileCommanderName;
        set => projectionState.ProfileCommanderName = value;
    }
    private bool activeProfileIsOdyssey
    {
        get => projectionState.ProfileIsOdyssey;
        set => projectionState.ProfileIsOdyssey = value;
    }
    private NavigationItemViewModel? selectedNavigation;
    private string? expandedNavigationGroup;
    private DiagnosticsWorkspaceTab selectedDiagnosticsTab = DiagnosticsWorkspaceTab.Source;
    private bool isProfileSelected;
    private bool isSidebarCollapsed;
    private ThemeOptionViewModel selectedTheme;
    private IReadOnlyList<LegacyProfileOptionViewModel>? legacyProfiles;
    private bool legacyProfilesDiscovered;
    private bool legacyProfileSourceExplicit;
    private LegacyProfileOptionViewModel? selectedLegacyProfile;
    private string legacyProfileSourcePath = string.Empty;
    private ProfileImportSource profileImportSource = new(string.Empty, ProfileImportSourceKind.Legacy, null);
    private bool? canRetryProfileRecovery;
    private string? profileStatusMessage;
    private string settingsLinkStatusMessage = string.Empty;
    private string questStatusMessage = "Quests are disabled.";
    private string? surveyCodexFrontierId;
    private int? surveyCodexRegionId;
    private long? surveyCodexSystemAddress;
    private long? activeSystemVisitAddress;
    private DateTimeOffset? activeSystemVisitedAt;
    private string? loadedSystemHistoryKey;
    private string? loadedSystemBodyDataKey;
    private string? loadedSystemBodyDataVisitKey;
    private string? reservedSystemBodyDataLoadKey;
    private SystemBodyDataRetryState? systemBodyDataRetryState;
    private DateTimeOffset? systemBodyDataRetryAt;
    private int systemBodyDataRetryAttempts;
    private bool isSystemBodyDataLoadDeferred;
    private bool isSystemBodyDataGameSessionConfirmed;
    private EliteStatus? latestStatus => projectionState.LatestStatus;
    private CargoSnapshot? latestCargo
    {
        get => projectionState.LatestCargo;
        set => projectionState.LatestCargo = value;
    }
    private ShipLockerSnapshot? latestShipLocker
    {
        get => projectionState.LatestShipLocker;
        set => projectionState.LatestShipLocker = value;
    }
    private bool awaitFreshCargoSnapshot
    {
        get => projectionState.AwaitFreshCargoSnapshot;
        set => projectionState.AwaitFreshCargoSnapshot = value;
    }
    private bool disposed;
    private readonly bool suppressInitialOtherCommanderSwitch;
    private bool initialAutomaticSwitchBaselineCaptured;
    private ObservedJournalIdentity? suppressedStartupOtherCommanderJournal;
    private ObservedJournalIdentity? suppressedConflictOtherCommanderJournal;
    private JournalBaselineSnapshot? journalBaseline;
    private JournalCheckpoint? confirmedJournalCheckpoint;
    private JournalCheckpoint? lastPersistedJournalCheckpoint;
    private bool explorationSavePending;
    private bool exobiologySavePending;
    private readonly List<JournalMonitorUpdate> blockedUnboundUpdates = [];
    private string? blockedUnboundJournalPath;
    private string? blockedUnboundFrontierId;
    private bool automaticCommanderSwitchRequested;
    private bool profileSyncDetached;

    public MainWindowViewModel(string? configuredJournalDirectory)
        : this(configuredJournalDirectory, new MainWindowViewModelConstructionContext()) { }

    /// <summary>Constructs owned workspaces and services with failure-safe construction rollback.</summary>
    internal MainWindowViewModel(
        string? configuredJournalDirectory,
        MainWindowViewModelConstructionContext construction
    )
    {
        ArgumentNullException.ThrowIfNull(construction);
        MainWindowFoundationInputs foundation = construction.Foundation;
        MainWindowOverlayInputs overlay = construction.Overlay;
        MainWindowExplorationInputs exploration = construction.Exploration;
        MainWindowTravelInputs travel = construction.Travel;
        MainWindowOnlineInputs online = construction.Online;
        HttpClient? externalNetworkClient = foundation.ExternalNetworkClient;

        ownedCleanup = new MainWindowViewModelConstructionRollback(foundation.ApplicationLogService);
        ownedCleanup.Add(firstFootfallInferenceCancellation.Dispose);
        ownedCleanup.Add(journalUpdateGate.Dispose);
        ownedCleanup.Add(foundation.FrontierProfile);
        ownedCleanup.Add(overlay.OverlayInteraction);
        ownedCleanup.Add(() => DisposeProvidedFirstFootfall(exploration.FirstFootfallInferenceService));
        IGameWindowSwitcher? pendingGameWindowSwitcher = travel.GameWindowSwitcher;
        ownedCleanup.Add(() => pendingGameWindowSwitcher?.Dispose());
        CommanderClaimLease? pendingCommanderClaim = foundation.CommanderClaimLease;
        ownedCleanup.Add(() => pendingCommanderClaim?.Dispose());
        RegisterProvidedOnlineCleanup(online);

        try
        {
            themeService = foundation.ThemeService;
            profileImporter = new LegacyProfileImporter();
            applicationLogService = foundation.ApplicationLogService;
            IsDiagnosticReplay = foundation.IsDiagnosticReplay;
            DiagnosticReplayStatus = foundation.DiagnosticReplayStatus ?? string.Empty;
            AppDataPaths = foundation.AppDataPaths ?? AppDataPaths.ResolveCurrent();
            journalSources = new JournalSourceRegistry(AppDataPaths.CacheDirectory);
            ownedCleanup.Add(journalSources);
            commanderClaims = new CommanderClaimRegistry(AppDataPaths.CacheDirectory);
            ownedCleanup.Add(commanderClaims);
            (AllowAutomaticCommanderSwitch, suppressInitialOtherCommanderSwitch) = ResolveAutomaticCommanderSwitchMode(
                IsDiagnosticReplay,
                foundation
            );
            var sharedJournalSettingsStore = new JournalSettingsStore(AppDataPaths.SharedUiSettingsPath);
            IReadOnlyList<string> savedJournalDirectories = sharedJournalSettingsStore.Load().Directories;
            bool allowPlatformJournalDiscovery = foundation.AllowPlatformJournalDiscovery;
            folderResolution = ResolveJournalFolder(
                savedJournalDirectories,
                configuredJournalDirectory,
                IsDiagnosticReplay,
                allowPlatformJournalDiscovery
            );
            profileJournalDirectories = () =>
                ResolveProfileJournalDirectories(
                    sharedJournalSettingsStore,
                    configuredJournalDirectory,
                    IsDiagnosticReplay,
                    allowPlatformJournalDiscovery
                );
            sharedCommanderProfileCatalog = new CommanderProfileCatalog(
                AppDataPaths.DataDirectory,
                profileJournalDirectories
            );
            availableJournalsCommanderCatalog = new CommanderProfileCatalog(
                AppDataPaths.DataDirectory,
                folderResolution.AvailablePaths
            );
            idleHousekeepingInterval = foundation.IdleHousekeepingInterval ?? TimeSpan.FromSeconds(5);
            FrontierProfile =
                foundation.FrontierProfile
                ?? new CommanderProfileViewModel(
                    foundation.FrontierAccountServiceFactory?.Invoke(AppDataPaths.DataDirectory)
                        ?? FrontierAccountService.CreateCurrent(AppDataPaths.DataDirectory),
                    communityGoalHistoryReader: CreateCommunityGoalHistoryReader(folderResolution),
                    profileCatalog: sharedCommanderProfileCatalog
                );
            ownedCleanup.AddIfCreated(foundation.FrontierProfile, FrontierProfile);
            LegacyReferenceCatalogLoadResult legacyReferences = LegacyReferenceCatalogLoader.Load(
                AppDataPaths.DataDirectory
            );
            var regionalCodexCandidates = RegionalCodexCandidateCatalog.Load(AppDataPaths.DataDirectory);
            var knownSystems = KnownSystemAddressCatalog.Load(AppDataPaths.DataDirectory);
            AppendReferenceCatalogWarnings(
                applicationLogService,
                legacyReferences.Warnings,
                regionalCodexCandidates.Warnings,
                knownSystems.Warnings
            );
            ReferenceDataStatus = BuildReferenceDataStatus(legacyReferences, regionalCodexCandidates, knownSystems);

            ReferenceDataUpdates = new ReferenceDataUpdateViewModel(
                new PublishedReferenceUpdateService(client: externalNetworkClient),
                AppDataPaths.DataDirectory,
                ReferenceDataStatus,
                CreateReferenceUpdateLogger(applicationLogService)
            );
            Localization = new LocalizationViewModel(
                new LocalizationSettingsStore(AppDataPaths.UiSettingsPath, AppDataPaths.OverlaySettingsDirectory)
            );
            DiscordCarrierAnnouncements = new DiscordCarrierAnnouncementsViewModel(
                new DiscordCarrierSettingsStore(AppDataPaths.UiSettingsPath),
                new DiscordCarrierWebhookClient(
                    externalNetworkClient,
                    imageCropper: DiscordCarrierImageProcessor.Crop,
                    log: message => applicationLogService?.Append(message)
                ),
                () => !IsDiagnosticReplay,
                log: message => applicationLogService?.Append(message)
            );
            ownedCleanup.Add(DiscordCarrierAnnouncements.DisposeAsync);
            WaylandCapture = new WaylandCaptureSettingsViewModel(
                AppDataPaths.DataDirectory,
                !IsDiagnosticReplay && OperatingSystem.IsLinux() && GameScreenCapture.IsWaylandSession(),
                message => applicationLogService?.Append(message),
                new WaylandCaptureSettingsStore(AppDataPaths.UiSettingsPath)
            );

            Uri? ravenServiceUri = new RavenServiceSettingsStore(AppDataPaths.UiSettingsPath).LoadServiceUri();
            questSettingsStore = new QuestSettingsStore(AppDataPaths.UiSettingsPath);
            questRuntimeCoordinator = new QuestRuntimeCoordinator(
                new LegacyQuestStateStore(AppDataPaths.DataDirectory),
                new RavenQuestClient(httpClient: externalNetworkClient, serviceUri: ravenServiceUri),
                message => applicationLogService?.Append(message)
            );
            ownedCleanup.Add(questRuntimeCoordinator.DisposeAsync);
            QuestWorkspace = new QuestWorkspaceViewModel(questRuntimeCoordinator, questSettingsStore);
            ownedCleanup.Add(QuestWorkspace.Dispose);
            QuestIndicator = new QuestIndicatorViewModel();
            questRuntimeCoordinator.Changed += OnQuestCoordinatorChanged;
            ownedCleanup.Add(() => questRuntimeCoordinator.Changed -= OnQuestCoordinatorChanged);
            SystemNicknames = new SystemNicknameViewModel(
                SystemNicknameCatalog.Load(AppDataPaths.DataDirectory),
                new SystemNicknameSettingsStore(AppDataPaths.UiSettingsPath)
            );
            DiagnosticsLog = new DiagnosticsLogViewModel(applicationLogService);
            ownedCleanup.Add(DiagnosticsLog.Dispose);
            ReleaseUpdates = new ReleaseUpdateViewModel(
                new ReleaseUpdateService(
                    releaseClient: externalNetworkClient is null
                        ? null
                        : new CrossPlatformReleaseClient(externalNetworkClient)
                ),
                ReleaseVersion.FromAssembly(typeof(MainWindowViewModel).Assembly),
                new ReleaseUpdateSettingsStore(AppDataPaths.UiSettingsPath)
            );
            JournalInspector = new JournalInspectorViewModel(ReplayQuestJournalEventAsync);
            companionTimelineStore = new CompanionTimelineStore(
                CompanionTimelineStore.ResolveDirectory(AppDataPaths.DataDirectory)
            );
            ownedCleanup.Add(companionTimelineStore);
            JournalHistory = new JournalHistoryViewModel(
                ResolveJournalPathOrDefault(folderResolution, AppDataPaths.DataDirectory),
                (typeof(MainWindowViewModel).Assembly.GetName().Version ?? new Version(0, 0)).ToString(),
                companionHistoryDirectory: companionTimelineStore.DirectoryPath,
                presentationSnapshotProvider: () =>
                    ReplayPresentationSnapshotStore.Capture(AppDataPaths, foundation.ReplayViewportProvider?.Invoke())
            );
            ownedCleanup.Add(JournalHistory.Dispose);
            JournalSettings = new JournalSettingsViewModel(sharedJournalSettingsStore, configuredJournalDirectory);
            commanderProfileStore = new CommanderProfileStore(AppDataPaths.DataDirectory);
            ExplorationHistory = new ExplorationHistoryViewModel(
                AppDataPaths.DataDirectory,
                commanderProfileStore,
                () => folderResolution.AvailablePaths,
                logDiagnostic: message => applicationLogService?.Append(message)
            );
            ExplorationHistory.BalanceChanged += OnExplorationHistoryBalanceChanged;
            ownedCleanup.Add(ExplorationHistory.DisposeAsync);
            ownedCleanup.Add(() => ExplorationHistory.BalanceChanged -= OnExplorationHistoryBalanceChanged);
            commanderCodexStore = new CommanderCodexStore(AppDataPaths.DataDirectory);
            commanderCodexJournalTracker = new CommanderCodexJournalTracker(commanderCodexStore);
            systemScanPersistenceStore = new SystemScanPersistenceStore(AppDataPaths.DataDirectory);
            systemBodyDataRetryStore = new SystemBodyDataRetryStore(AppDataPaths.CacheDirectory);
            systemBodyDataClient = exploration.SystemBodyDataClient;
            eliteGameProcessDetector = exploration.EliteGameProcessDetector ?? new EliteGameProcessDetector();
            systemBodyDataRetryDelay = exploration.SystemBodyDataRetryDelay ?? DefaultSystemBodyDataRetryDelay;
            firstFootfallInferenceSettingsStore = new FirstFootfallInferenceSettingsStore(AppDataPaths.UiSettingsPath);
            firstFootfallInferenceService =
                exploration.FirstFootfallInferenceService ?? new UnavailableFirstFootfallInferenceService();
            RegisterOwnedFirstFootfallCleanup(exploration.FirstFootfallInferenceService);
            construction.Checkpoint?.Invoke(MainWindowViewModelConstructionCheckpoint.FoundationReady);
            InputSettings =
                foundation.InputSettings
                ?? new GlobalInputSettingsViewModel(
                    new GlobalInputSettingsStore(AppDataPaths.UiSettingsPath),
                    OverlayPlatformCapabilities.DetectCurrent(),
                    foundation.ControllerDeviceProvider,
                    deferControllerDiscovery: true
                );
            OverlayPanelVisibility = new OverlayPanelVisibilityViewModel(
                new OverlayPanelVisibilitySettingsStore(AppDataPaths.UiSettingsPath),
                InputSettings
            );
            OverlayExceptions = new OverlayExceptionsViewModel(
                new OverlayVehicleSettingsStore(AppDataPaths.UiSettingsPath)
            );
            IGameWindowSwitcher sharedGameWindowSwitcher =
                pendingGameWindowSwitcher ?? GameWindowSwitcher.CreateCurrent();
            pendingGameWindowSwitcher = sharedGameWindowSwitcher;
            DesktopBehavior = new DesktopBehaviorViewModel(
                overlay.DesktopBehaviorSettingsStore ?? new DesktopBehaviorSettingsStore(AppDataPaths.UiSettingsPath),
                sharedGameWindowSwitcher
            );
            LegacyOverlayLayoutStore sharedOverlayLayoutStore =
                overlay.OverlayLayoutStore ?? new LegacyOverlayLayoutStore(AppDataPaths.OverlaySettingsDirectory);
            LegacyOverlayLayout activeOverlayLayout = overlay.OverlayLayout ?? sharedOverlayLayoutStore.Load();
            OverlayLayout = new OverlayLayoutSettingsViewModel(sharedOverlayLayoutStore, activeOverlayLayout);
            OverlayScale = new OverlayScaleSettingsViewModel(
                new OverlayScaleSettingsStore(AppDataPaths.UiSettingsPath),
                activeOverlayLayout
            );
            OverlayBehavior = new OverlayBehaviorViewModel(
                new OverlayBehaviorSettingsStore(AppDataPaths.UiSettingsPath)
            );
            OverlayInteraction =
                overlay.OverlayInteraction
                ?? new OverlayInteractionViewModel(OverlayPlatformCapabilities.DetectCurrent());
            OverlayInteraction.OverlayBehavior = OverlayBehavior;
            ownedCleanup.AddIfCreated(overlay.OverlayInteraction, OverlayInteraction);
            OverlayVisibilityBinding = InputSettings.Bindings.Single(binding =>
                binding.Definition.Action == GlobalInputAction.ToggleAllVisibility
            );
            OverlayInteractionBinding = InputSettings.Bindings.Single(binding =>
                binding.Definition.Action == GlobalInputAction.ToggleOverlayInteraction
            );
            VrOverlayInteractionBinding = InputSettings.Bindings.Single(binding =>
                binding.Definition.Action == GlobalInputAction.ToggleVrOverlayInteraction
            );
            CollapseCoveredColonyGroupsBinding = InputSettings.Bindings.Single(binding =>
                binding.Definition.Action == GlobalInputAction.ToggleCollapseCoveredColonyGroups
            );
            OverlayTheme =
                overlay.OverlayThemeSettings
                ?? new OverlayThemeSettingsViewModel(
                    new LegacyOverlayThemeStore(Path.Combine(AppDataPaths.OverlaySettingsDirectory, "theme.json")),
                    new OverlayThemeStateStore(
                        Path.Combine(AppDataPaths.OverlaySettingsDirectory, "overlay-theme-states.json")
                    ),
                    themeService
                );
            ScreenshotProcessing = new ScreenshotProcessingViewModel(
                new ScreenshotProcessingSettingsStore(AppDataPaths.UiSettingsPath),
                overlay.ScreenshotProcessingService,
                ResolvePrimaryJournalPath(folderResolution),
                AppDataPaths.ScreenshotQueueDirectory,
                deferOutputInitialization: true,
                timeProvider: overlay.ScreenshotTimeProvider
            );
            ScreenshotProcessing.UseDiagnosticLog(message => applicationLogService?.Append(message));
            construction.Checkpoint?.Invoke(MainWindowViewModelConstructionCheckpoint.OverlayReady);
            DockToDock = new DockToDockViewModel(
                new DockToDockSettingsStore(AppDataPaths.UiSettingsPath),
                new DockToDockLogService(
                    IsDiagnosticReplay
                        ? Path.Combine(AppDataPaths.DataDirectory, DockToDockCsvWriter.FileName)
                        : DockToDockCsvWriter.GetDefaultPath()
                )
            );
            Notifications = new NotificationViewModel(new NotificationSettingsStore(AppDataPaths.UiSettingsPath));
            PulseOverlay = new PulseOverlayViewModel(new PulseOverlaySettingsStore(AppDataPaths.UiSettingsPath));
            StreamOverlay = new StreamOverlayViewModel(new StreamOverlaySettingsStore(AppDataPaths.UiSettingsPath));
            VrOverlay = new VrOverlayViewModel(
                new VrOverlaySettingsStore(AppDataPaths.UiSettingsPath),
                new VrOverlayCalibrationStore(AppDataPaths.OverlaySettingsDirectory)
            );
            NetworkPrivacy = new NetworkPrivacyViewModel(new NetworkPrivacySettingsStore(AppDataPaths.UiSettingsPath));
            Inara = new InaraSettingsViewModel(commanderProfileStore);
            inaraPublisher = CreateInaraPublisher(online.InaraPublisher, externalNetworkClient);
            inaraPublisher.SetUploadPrivacy(NetworkPrivacy.UploadPrivacy);
            Inara.ApiKeyChanged += OnInaraApiKeyChanged;
            ownedCleanup.Add(() => Inara.ApiKeyChanged -= OnInaraApiKeyChanged);
            Edsm = new EdsmSettingsViewModel(commanderProfileStore);
            edsmPublisher = CreateEdsmPublisher(online.EdsmPublisher, externalNetworkClient);
            edsmPublisher.SetUploadPrivacy(NetworkPrivacy.UploadPrivacy);
            Edsm.CredentialsChanged += OnEdsmCredentialsChanged;
            ownedCleanup.Add(() => Edsm.CredentialsChanged -= OnEdsmCredentialsChanged);
            eddnPublisher =
                online.EddnPublisher
                ?? new EddnCommanderPublisher(
                    PublicationSoftwareVersion,
                    Path.Combine(AppDataPaths.JournalUploadDirectory, "eddn"),
                    Path.Combine(AppDataPaths.DataDirectory, "eddn-outbox-v1.json"),
                    client: externalNetworkClient,
                    log: message => applicationLogService?.Append(message)
                );
            ownedCleanup.AddIfCreated(online.EddnPublisher, eddnPublisher as IDisposable);
            NetworkPrivacy.EddnUploadEnabledChanged += OnEddnUploadEnabledChanged;
            ownedCleanup.Add(() => NetworkPrivacy.EddnUploadEnabledChanged -= OnEddnUploadEnabledChanged);
            eddnPublisher.SetUploadPrivacy(NetworkPrivacy.UploadPrivacy);
            InitializeEddnPublisher(foundation.TargetFrontierId);
            edAstroPublisher =
                online.EdAstroPublisher
                ?? new EdAstroPublisher(
                    PublicationSoftwareVersion,
                    client: externalNetworkClient,
                    log: message => applicationLogService?.Append(message),
                    outboxDirectory: JournalUploadStorageDirectory
                );
            ownedCleanup.AddIfCreated(online.EdAstroPublisher, edAstroPublisher);
            NetworkPrivacy.EdAstroUploadEnabledChanged += OnEdAstroUploadEnabledChanged;
            ownedCleanup.Add(() => NetworkPrivacy.EdAstroUploadEnabledChanged -= OnEdAstroUploadEnabledChanged);
            edAstroPublisher.SetUploadPrivacy(NetworkPrivacy.UploadPrivacy);
            edAstroPublisher.SetEnabled(NetworkPrivacy.EdAstroUploadEnabled);
            voxStellarPublisher = CreateVoxStellarPublisher(online.VoxStellarPublisher, externalNetworkClient);
            VoxStellar = new VoxStellarSharingViewModel(
                new VoxStellarSettingsStore(AppDataPaths.UiSettingsPath),
                voxStellarPublisher.IsConfigured
            );
            ownedCleanup.AddIfCreated(online.VoxStellarPublisher, voxStellarPublisher as IDisposable);
            VoxStellar.UploadEnabledChanged += OnVoxStellarUploadEnabledChanged;
            ownedCleanup.Add(() => VoxStellar.UploadEnabledChanged -= OnVoxStellarUploadEnabledChanged);
            voxStellarPublisher.SetEnabled(VoxStellar.JournalUploadEnabled);
            greenGasGiantPublicationCoordinator =
                online.GreenGasGiantPublicationCoordinator
                ?? new GreenGasGiantPublicationCoordinator(
                    legacyReferences.GreenGasGiants,
                    new GreenGasGiantClient(httpClient: externalNetworkClient, serviceUri: ravenServiceUri)
                );
            Colonization = new ColonizationViewModel(
                new ColonizationSettingsStore(AppDataPaths.UiSettingsPath),
                client: new RavenColonialClient(
                    httpClient: externalNetworkClient,
                    serviceUri: ravenServiceUri,
                    identity: () => Colonization?.GetRavenIdentity(activeProfileCommanderName)
                ),
                commanderProfileStore: commanderProfileStore,
                legacyProfileStore: new LegacyColonizationProfileStore(AppDataPaths.DataDirectory)
            )
            {
                MarketSearchFactory = () => new ColonizationMarketSearchClient(externalNetworkClient),
                CarrierNotifications = Notifications,
            };
            Colonization.UseCargoLog(message => applicationLogService?.Append(message));
            ownedCleanup.Add(Colonization.Dispose);
            ConfigureBodyCatalogRecovery(externalNetworkClient, applicationLogService);
            OverlayInteraction.ColonizationOverlay = Colonization.CommodityOverlay;
            FleetCarrierWorkspace = new FleetCarrierWorkspaceViewModel(FrontierProfile, Colonization);
            ownedCleanup.Add(FleetCarrierWorkspace.Dispose);
            var sharedSystemResolver = new SpanshStarSystemResolver(externalNetworkClient);
            Bookmarks = new BookmarksViewModel(AppDataPaths.DataDirectory, ShowSurfaceMiningMap);
            Firegroups = new FiregroupsWorkspaceViewModel(
                AppDataPaths.DataDirectory,
                new FiregroupsOverlaySettingsStore(AppDataPaths.UiSettingsPath)
            );
            MiningWorkspace = new MiningWorkspaceViewModel(
                AppDataPaths.DataDirectory,
                sharedSystemResolver,
                Bookmarks,
                externalNetworkClient,
                firegroups: Firegroups,
                options: new()
                {
                    OverlaySettings = new MiningOverlaySettingsStore(AppDataPaths.SharedUiSettingsPath),
                    CommanderId = foundation.TargetFrontierId ?? AppDataPaths.SettingsFrontierId,
                }
            );
            MiningWorkspace.UseSessionBindings(InputSettings);
            MiningWorkspace.UseJournalDirectories(LiveJournalDirectories());
            MiningWorkspace.Search.UseDiagnosticLog(message => applicationLogService?.Append(message));
            ownedCleanup.Add(MiningWorkspace.Dispose);
            ExobiologyReferenceCatalog sharedExobiologyCatalog = legacyReferences.Exobiology;
            string defaultCodexImageCache = Path.Combine(AppDataPaths.CacheDirectory, "codex-images");
            CodexImages = new CodexImageSettingsViewModel(
                new CodexImageSettingsStore(AppDataPaths.UiSettingsPath, defaultCodexImageCache),
                sharedExobiologyCatalog,
                defaultCodexImageCache
            );
            var systemNoteStore = new SystemNoteStore(AppDataPaths.DataDirectory);
            var systemNotesSettingsStore = new SystemNotesSettingsStore(AppDataPaths.OverlaySettingsDirectory);
            var journeyService = new JourneyService(
                new JourneyStore(AppDataPaths.DataDirectory),
                CreateJourneyHistoryReader(folderResolution, AppDataPaths.DataDirectory),
                commanderProfileStore,
                sharedExobiologyCatalog,
                CreateReferenceUpdateLogger(applicationLogService)
            );
            Search = new SphereLimitViewModel(commanderProfileStore, sharedSystemResolver);
            NearestSystems = new NearestSystemsViewModel(
                new NearestSystemsClient(externalNetworkClient),
                sharedSystemResolver
            );
            ownedCleanup.Add(NearestSystems.Dispose);
            boxelSurveyStats = new BoxelSurveyStatsCoordinator(new BoxelSurveyStatsStore(AppDataPaths.DataDirectory));
            ownedCleanup.Add(boxelSurveyStats.DisposeAsync);
            boxelSurveyStats.TreatNavBeaconAsFullyScanned = new BoxelSurveyStatsSettingsStore(
                AppDataPaths.UiSettingsPath
            )
                .Load()
                .TreatNavBeaconAsFullyScanned;
            BoxelClipboard = new BoxelClipboardAdapter();
            ownedCleanup.Add(exploration.BoxelPredictor);
            boxelSearchSession = new BoxelSearchSession(
                commanderProfileStore,
                new LegacySystemDataReader(AppDataPaths.DataDirectory),
                new EmptyBoxelStore(AppDataPaths.DataDirectory),
                new SavedBoxelSearchStore(AppDataPaths.DataDirectory),
                exploration.BoxelSystemResolver ?? new SpanshBoxelClient(externalNetworkClient),
                new BoxelSearchSessionServices
                {
                    Clipboard = BoxelClipboard,
                    Predictor = exploration.BoxelPredictor,
                    Diagnostics = applicationLogService is null
                        ? null
                        : new ApplicationLogBoxelSearchDiagnosticSink(applicationLogService),
                }
            );
            ownedCleanup.Add(boxelSearchSession.DisposeAsync);
            boxelNameSuggestions = new FallbackSystemNameSuggestionClient(
                new EdsmSystemNameSuggestionClient(externalNetworkClient),
                new ArdentSystemNameSuggestionClient(externalNetworkClient)
            );
            ownedCleanup.Add(boxelNameSuggestions.Dispose);
            BoxelSearch = new BoxelSearchViewModel(
                boxelSearchSession,
                knownSystems: knownSystems,
                systemNameSuggestionClient: boxelNameSuggestions,
                surveyStats: boxelSurveyStats
            );
            ownedCleanup.Add(BoxelSearch.CancelPendingOperations);
            construction.Checkpoint?.Invoke(MainWindowViewModelConstructionCheckpoint.ExplorationReady);
            GroundTarget = new GroundTargetViewModel(
                new GroundTargetSettingsStore(AppDataPaths.OverlaySettingsDirectory)
            );
            SystemNotes = new SystemNotesViewModel(systemNoteStore, systemNotesSettingsStore, journeyService);
            Journey = new JourneyWorkspaceViewModel(
                journeyService,
                systemNoteStore,
                systemNotesSettingsStore,
                GetConvertedScreenshotDirectory
            );
            var spanshRouteClient = new SpanshRouteClient(externalNetworkClient);
            var spanshPlannerClient = new SpanshPlannerClient(externalNetworkClient);
            var routeNameImporter = new RouteNameImporter(sharedSystemResolver);
            var routeService = new FollowRouteService(new FollowRouteStore(AppDataPaths.DataDirectory));
            Route = new RouteWorkspaceViewModel(
                routeService,
                routeNameImporter,
                spanshRouteClient,
                plannerClient: spanshPlannerClient,
                currentShip: CurrentShipExport
            );
            ownedCleanup.Add(Route.SpanshSearch!.Dispose);
            RouteManager = new RouteManagerViewModel(routeService, Route);
            var sharedJumpInfoSettingsStore = new JumpInfoSettingsStore(AppDataPaths.UiSettingsPath);
            var sharedSystemSummaryClient = new SystemSummaryClient(
                externalNetworkClient,
                useSpanshLastUpdated: () => sharedJumpInfoSettingsStore.Load().UseSpanshLastUpdated
            );
            var carrierRouteLibrary = new FollowRouteStore(AppDataPaths.DataDirectory, FollowRouteKind.FleetCarrier);
            (FleetCarrierRoute, FleetCarrierRouteManager) = CreateCarrierRouteWorkspace(
                carrierRouteLibrary.ForCarrier(FollowRouteCarrierKind.Personal),
                FollowRouteCarrierKind.Personal,
                routeNameImporter,
                spanshRouteClient,
                spanshPlannerClient,
                sharedSystemSummaryClient,
                sharedSystemResolver
            );
            ownedCleanup.Add(FleetCarrierRoute.SpanshSearch!.Dispose);
            ownedCleanup.Add(FleetCarrierRoute.CancelCarrierDestinationLookup);
            (SquadronCarrierRoute, SquadronCarrierRouteManager) = CreateCarrierRouteWorkspace(
                carrierRouteLibrary.ForCarrier(FollowRouteCarrierKind.Squadron),
                FollowRouteCarrierKind.Squadron,
                routeNameImporter,
                spanshRouteClient,
                spanshPlannerClient,
                sharedSystemSummaryClient,
                sharedSystemResolver
            );
            FleetCarrierRoute.ShareCarrierLibraryWith(SquadronCarrierRoute);
            ownedCleanup.Add(SquadronCarrierRoute.SpanshSearch!.Dispose);
            ownedCleanup.Add(SquadronCarrierRoute.CancelCarrierDestinationLookup);
            FrontierProfile.PropertyChanged += OnFrontierProfilePropertyChanged;
            ownedCleanup.Add(() => FrontierProfile.PropertyChanged -= OnFrontierProfilePropertyChanged);
            routeAutoCopyCoordinator = new RouteAutoCopyCoordinator(
                Route,
                FleetCarrierRoute,
                boxelSearchSession,
                SquadronCarrierRoute
            );
            ownedCleanup.Add(routeAutoCopyCoordinator.Dispose);
            JumpInfo = new JumpInfoViewModel(
                sharedSystemSummaryClient,
                sharedJumpInfoSettingsStore,
                legacyReferences.GuardianSites,
                log: message => applicationLogService?.Append(message)
            );
            ownedCleanup.Add(JumpInfo.Dispose);
            GalaxyMap = new GalaxyMapOverlayViewModel(
                sharedSystemSummaryClient,
                new GalaxyMapSettingsStore(AppDataPaths.UiSettingsPath),
                SystemNicknames,
                log: message => applicationLogService?.Append(message)
            );
            ownedCleanup.Add(GalaxyMap.Dispose);
            StationInfo = new StationInfoViewModel(
                sharedSystemSummaryClient,
                travel.StationInfoSettingsStore ?? new StationInfoSettingsStore(AppDataPaths.UiSettingsPath),
                log: message => applicationLogService?.Append(message)
            );
            ownedCleanup.Add(StationInfo.Dispose);
            construction.Checkpoint?.Invoke(MainWindowViewModelConstructionCheckpoint.TravelReady);
            BiologyRewards = new BiologyRewardSettingsViewModel(
                new BiologyRewardSettingsStore(AppDataPaths.UiSettingsPath)
            );
            SystemSurvey = new SystemSurveyViewModel(
                new SystemSurveySettingsStore(AppDataPaths.UiSettingsPath),
                biologyCatalog: sharedExobiologyCatalog,
                biologyRewardThresholds: BiologyRewards.Thresholds,
                biologyCriteria: legacyReferences.BiologyCriteria,
                regionalCodexCandidates: regionalCodexCandidates
            );
            priorScansPanelAvailability = new PriorScansPanelAvailabilityBinding(SystemSurvey, OverlayPanelVisibility);
            ownedCleanup.Add(priorScansPanelAvailability.Dispose);
            ExplorationPois = new ExplorationPoiViewModel(
                exploration.ExplorationPoiClient
                    ?? new EdAstroPoiClient(AppDataPaths.CacheDirectory, externalNetworkClient),
                new ExplorationPoiSettingsStore(AppDataPaths.UiSettingsPath),
                Bookmarks.Catalog,
                sharedSystemResolver,
                new CodexImageCache(Path.Combine(AppDataPaths.CacheDirectory, "poi-images"), externalNetworkClient)
            );
            ownedCleanup.Add(ExplorationPois.Dispose);
            ExplorationPois.CatalogChanged += OnPoiCatalogChanged;
            SystemSurvey.PropertyChanged += OnPoiExternalDataChanged;
            ownedCleanup.Add(() => ExplorationPois.CatalogChanged -= OnPoiCatalogChanged);
            ownedCleanup.Add(() => SystemSurvey.PropertyChanged -= OnPoiExternalDataChanged);
            ExplorationPois.SetExternalEnabled(SystemSurvey.UseExternalData && !IsDiagnosticReplay);
            HumanSite = new HumanSiteViewModel(
                new HumanSiteViewModelOptions
                {
                    SettingsStore =
                        exploration.HumanSiteSettingsStore ?? new HumanSiteSettingsStore(AppDataPaths.UiSettingsPath),
                    KnowledgeStore = new HumanSiteKnowledgeStore(AppDataPaths.DataDirectory),
                    MaterialStore = new HumanSiteMaterialStore(AppDataPaths.DataDirectory),
                    TemplateCatalog = legacyReferences.HumanSiteTemplates,
                    CanonnClient = online.CanonnHumanSiteClient,
                    UseExternalData = () => SystemSurvey.UseExternalData,
                    CanonnPublisher = online.CanonnHumanSitePublisher,
                    PublishCanonnGeometry = () => NetworkPrivacy.UploadHumanSettlementGeometry,
                    ReportCanonnPublication = result =>
                    {
                        NetworkPrivacy.ReportPublicationResult(result);
                        if (!string.IsNullOrWhiteSpace(result.Warning))
                        {
                            applicationLogService?.Append(result.Warning);
                        }
                    },
                }
            );
            BiologyRewards.PropertyChanged += OnBiologyRewardsChanged;
            ownedCleanup.Add(() => BiologyRewards.PropertyChanged -= OnBiologyRewardsChanged);
            Combat = new CombatViewModel(
                new CombatSettingsStore(AppDataPaths.UiSettingsPath),
                commanderProfileStore,
                journalDirectories: LiveJournalDirectories
            );
            var systemSurfaceStore = new SystemSurfaceStore(AppDataPaths.DataDirectory);
            SurfaceSurvey = new SurfaceSurveyViewModel(
                SystemSurvey,
                systemSurfaceStore,
                new SurfaceSurveyJournalTracker(systemSurfaceStore, sharedExobiologyCatalog)
            );
            ownedCleanup.Add(SurfaceSurvey.Dispose);
            Mining = new SurfaceMiningViewModel(
                new SystemSurfaceStore(Path.Combine(AppDataPaths.DataDirectory, "mining")),
                new SurfaceMiningSettingsStore(AppDataPaths.UiSettingsPath)
            );
            ownedCleanup.Add(Mining.Dispose);
            NhoeTelemetry = new NhoeTelemetryViewModel(
                new NhoeSettingsStore(AppDataPaths.UiSettingsPath),
                WaylandCapture,
                SystemSurvey,
                Mining,
                ResolvePrimaryJournalPath(folderResolution),
                IsDiagnosticReplay
            );
            ownedCleanup.Add(NhoeTelemetry.Dispose);
            MineMap = new MineMapViewModel(
                AppDataPaths.DataDirectory,
                new MineMapSettingsStore(AppDataPaths.UiSettingsPath),
                Notifications.ShowMessage,
                ShowSurfaceMiningGuide,
                ShowBookmarkEditor,
                Bookmarks.Catalog,
                requestOverviewMapVisibility: () => OverlayPanelVisibility.EnsureVisible("PlotMineMap")
            );
            MineMap.UseSurfaceSearch(
                MiningWorkspace.SearchClient,
                message => applicationLogService?.Append(message),
                ownsClient: false,
                refreshPrices: false
            );
            ownedCleanup.Add(MineMap.Dispose);
            MineMap.PropertyChanged += OnMineMapPropertyChanged;
            ownedCleanup.Add(() => MineMap.PropertyChanged -= OnMineMapPropertyChanged);
            OverlayInteraction.MiningDetection = Mining.Detection;
            BiologyPredictions = new BiologyPredictionsViewModel(
                SystemSurvey,
                new BiologyPredictionsSettingsStore(AppDataPaths.UiSettingsPath)
            );
            ownedCleanup.Add(BiologyPredictions.Dispose);
            BiologyCodex = new BiologyCodexViewModel(
                SystemSurvey,
                sharedExobiologyCatalog,
                legacyReferences.BiologyCriteria,
                () => activeProfileCommanderName ?? journalState.CommanderName
            );
            ownedCleanup.Add(BiologyCodex.Dispose);
            string journalImportDirectory = ResolveJournalPathOrDefault(folderResolution, AppDataPaths.DataDirectory);
            ProfileBackupDirectory = Path.Combine(
                Path.GetDirectoryName(AppDataPaths.DataDirectory) ?? AppDataPaths.ConfigDirectory,
                "legacy-backups"
            );
            CodexBingo = new BiologyCodexBingoViewModel(
                commanderCodexStore,
                sharedExobiologyCatalog,
                new CanonnCodexChallengeImporter(
                    new CanonnCodexChallengeClient(externalNetworkClient),
                    commanderCodexStore,
                    sharedExobiologyCatalog
                ),
                new CommanderCodexJournalImporter(journalImportDirectory, commanderCodexStore),
                new CodexDiscoveryLocationClient(externalNetworkClient)
            );
            ownedCleanup.Add(CodexBingo.Dispose);
            JournalPostProcessor = new JournalPostProcessorViewModel(
                availableJournalsCommanderCatalog,
                new JournalHistoryAnalyzer(journalImportDirectory),
                new LegacySystemBiologyAnalyzer(AppDataPaths.DataDirectory),
                new HistoricalSystemRebuildService(
                    AppDataPaths.DataDirectory,
                    journalImportDirectory,
                    Path.Combine(ProfileBackupDirectory, "historical-systems")
                ),
                new CommanderCodexJournalImporter(journalImportDirectory, commanderCodexStore),
                new GreenGasGiantClient(httpClient: externalNetworkClient, serviceUri: ravenServiceUri),
                () => NetworkPrivacy.UploadGreenGasGiantCandidates
            );
            ownedCleanup.Add(JournalPostProcessor.Cancel);
            RamTah = new RamTahViewModel(commanderProfileStore);
            Guardian = new GuardianViewModel(
                AppDataPaths.DataDirectory,
                new GuardianViewModelOptions
                {
                    References = legacyReferences.GuardianSites,
                    PublishedSites = legacyReferences.GuardianPublishedSites,
                    Templates = legacyReferences.GuardianTemplates,
                    RamTah = RamTah,
                    OverlaySettingsStore =
                        overlay.GuardianOverlaySettingsStore
                        ?? new GuardianOverlaySettingsStore(AppDataPaths.UiSettingsPath),
                    SystemResolver = sharedSystemResolver,
                    GesturePreferences = new GuardianGestureSettingsStore(AppDataPaths.UiSettingsPath).Load(),
                    AerialAltitudeProvider = () =>
                        new GuardianAerialAltitudes(
                            ScreenshotProcessing.AerialAltitudeAlpha,
                            ScreenshotProcessing.AerialAltitudeBeta,
                            ScreenshotProcessing.AerialAltitudeGamma
                        ),
                    ScreenshotTargetFolderProvider = () => ScreenshotProcessing.TargetFolder,
                }
            );
            ownedCleanup.Add(Guardian.Dispose);
            ScreenshotProcessing.PropertyChanged += OnScreenshotProcessingChanged;
            ownedCleanup.Add(() => ScreenshotProcessing.PropertyChanged -= OnScreenshotProcessingChanged);
            projectionState.Exobiology = new ExobiologyState(sharedExobiologyCatalog);
            importLegacyProfileCommand = new WorkspaceAsyncCommand(
                ImportLegacyProfileAsync,
                CanImportLegacyProfile,
                preventReentrancy: false
            );
            ImportLegacyProfileCommand = importLegacyProfileCommand;
            JournalFolderPath = ResolvePrimaryJournalPath(folderResolution) ?? "No journal location is configured.";
            CandidatePaths = FormatCandidatePathsDisplay(folderResolution);
            // Journal ownership must stay aligned with the commander-specific settings loaded at startup.
            TargetFrontierId =
                NormalizeOptionalId(foundation.TargetFrontierId)
                ?? CommanderSettingsProfile.NormalizeFrontierId(AppDataPaths.SettingsFrontierId);
            string? claimFrontierId = TargetFrontierId ?? AppDataPaths.SettingsFrontierId;
            CommanderClaimLease? inheritedClaim = pendingCommanderClaim;
            pendingCommanderClaim = null;
            AcquireStartupCommanderClaim(inheritedClaim, claimFrontierId);
            CommanderPreference = new CommanderPreferenceViewModel(
                foundation.CommanderPreferenceSettingsStore
                    ?? new CommanderPreferenceSettingsStore(AppDataPaths.SharedUiSettingsPath),
                sharedCommanderProfileCatalog,
                foundation.CommanderPreferenceCommandLineOverride,
                foundation.CommanderPreferenceInitialStatus
            );
            CommanderInstances = new CommanderInstancesViewModel(
                sharedCommanderProfileCatalog,
                new ApplicationCommanderInstanceLauncher(),
                JournalFolderPath,
                TargetFrontierId,
                sharedGameWindowSwitcher,
                eliteGameProcessDetector
            );
            CommanderInstances.PropertyChanged += OnCommanderInstancesPropertyChanged;
            ownedCleanup.Add(CommanderInstances.Dispose);
            ownedCleanup.Add(() => CommanderInstances.PropertyChanged -= OnCommanderInstancesPropertyChanged);
            pendingGameWindowSwitcher = null;
            SetSharedCargoSuppressed(CommanderInstances.HasMultipleGameWindows);
            eddnPublisher.SetSuspended(IsDiagnosticReplay);
            edAstroPublisher.SetSuspended(IsDiagnosticReplay);
            eddnPublisher.SetCompanionDataAllowed(!CommanderInstances.HasMultipleGameWindows && !IsDiagnosticReplay);
            (visitedStarsHttpClient, VisitedStarsCache) = CreateVisitedStarsCache(
                appDataPaths: AppDataPaths,
                journalDirectories: folderResolution.AvailablePaths,
                externalNetworkClient,
                eliteGameProcessDetector,
                externalEffectsAllowed: !IsDiagnosticReplay
            );
            ownedCleanup.Add(visitedStarsHttpClient);
            ActiveUsers = new ActiveUsersViewModel(
                new DailyActiveUsersClient(
                    AppDataPaths.DataDirectory,
                    ReleaseVersion.FromAssembly(typeof(MainWindowViewModel).Assembly).ToString(),
                    System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier.Split('-')[0],
                    externalNetworkClient,
                    message => applicationLogService?.Append(message)
                ),
                enabled: !IsDiagnosticReplay
            );
            ownedCleanup.Add(ActiveUsers.DisposeAsync);
            statusMessage = BuildJournalReadyStatus(folderResolution.IsFound, TargetFrontierId);
            journalBaseline = ResolveInitialJournalBaseline(
                foundation.CommanderJournalBaseline,
                folderResolution.AvailablePaths
            );
            journalMonitor = CreateJournalMonitor(
                folderResolution,
                TargetFrontierId,
                foundation.CommanderSwitchJournalResume
            );
            journalProjections = CreateJournalProjection();
            RefreshCommand = new WorkspaceAsyncCommand(RefreshAsync, () => !IsBusy, preventReentrancy: false);
            ShowProfileCommand = new WorkspaceAsyncCommand(ShowProfileAsync, () => true, preventReentrancy: false);
            resetExplorationCommand = new WorkspaceAsyncCommand(
                ResetExplorationAsync,
                CanEditCommanderProfile,
                preventReentrancy: false
            );
            ResetExplorationCommand = resetExplorationCommand;
            resetExplorationOdometerCommand = new WorkspaceAsyncCommand(
                ResetExplorationOdometerAsync,
                CanEditCommanderProfile,
                preventReentrancy: false
            );
            resetExplorationValueCommand = new WorkspaceAsyncCommand(
                ResetExplorationValueAsync,
                CanEditCommanderProfile,
                preventReentrancy: false
            );
            cancelResetExplorationCommand = new WorkspaceAsyncCommand(
                CancelResetExplorationAsync,
                () => IsResetExplorationPending,
                preventReentrancy: false
            );
            CancelResetExplorationCommand = cancelResetExplorationCommand;
            resetExobiologyCommand = new WorkspaceAsyncCommand(
                ResetExobiologyAsync,
                CanEditCommanderProfile,
                preventReentrancy: false
            );
            ResetExobiologyCommand = resetExobiologyCommand;
            cancelResetExobiologyCommand = new WorkspaceAsyncCommand(
                CancelResetExobiologyAsync,
                () => IsResetExobiologyPending,
                preventReentrancy: false
            );
            CancelResetExobiologyCommand = cancelResetExobiologyCommand;
            clearSurfaceTrackersCommand = new WorkspaceAsyncCommand(
                ClearSurfaceTrackersAsync,
                CanEditCommanderProfile,
                preventReentrancy: false
            );
            ClearSurfaceTrackersCommand = clearSurfaceTrackersCommand;
            toggleFirstFootfallCommand = new WorkspaceAsyncCommand(
                async () =>
                {
                    await ToggleCurrentBodyFirstFootfallAsync();
                },
                () => CanToggleCurrentBodyFirstFootfall,
                preventReentrancy: false
            );
            ToggleFirstFootfallCommand = toggleFirstFootfallCommand;

            NavigationItems =
            [
                new(OverviewNavigationKey, "Overview", "Commander and current journal state"),
                new("fleet-carrier", "Fleet Carrier", "Carrier operations and cargo"),
                new("firegroups", "Firegroups", "Configure your firegroup reference", true),
                new(ExplorationNavigationKey, "Exploration", "Trip totals and body scans", true),
                new(ExobiologyNavigationKey, "Exobiology", "Organic scans and unclaimed rewards", true),
                new(TravelNavigationKey, "Travel", "Ground targets, journeys, and routes", true),
                new(JourneysNavigationKey, "Journeys", "Expedition history, statistics, and reports"),
                new(BoxelNavigationKey, "Boxel", "Procedural boxel searches and completion tracking", true),
                new(SearchNavigationKey, "Search", "Spherical limits and nearby biology"),
                new(BookmarksNavigationKey, "Bookmarks", "Systems, mining rings, and surface mining maps"),
                new(MiningNavigationKey, "Mining", "Mining sessions, locations, missions and reports", true),
                new(MineMapNavigationKey, "Surface Mining", "Saved surface mining locations and deposit maps", true),
                new(GuardianNavigationKey, "Guardian", "Sites, maps, and Ram Tah", true),
                new(QuestsNavigationKey, "Quests", "Communications and active objectives", true),
                new(ColonisationNavigationKey, "Colonization", "Raven Colonial projects", true),
                new(DiagnosticsNavigationKey, "Diagnostics", "Journal source and parsed state"),
                new(SettingsNavigationKey, "Settings", "Application and integration options"),
                new("theme", "Theme", "Application and in-game appearance"),
                new(GuidesNavigationKey, "Guides", "Help documentation and overlay icon glossary"),
            ];
            Journey.SetWorkspaceOpener(() =>
            {
                SelectedNavigation = NavigationItems.Single(item => item.Key == JourneysNavigationKey);
                return Task.FromResult(true);
            });
            selectedNavigation = NavigationItems[0];
            selectedNavigation.IsSelected = true;
            OverviewNavigationItems = NavigationItems
                .Where(item => item.Key is OverviewNavigationKey or "fleet-carrier" or "firegroups")
                .ToArray();
            SurveyNavigationItems = NavigationItems
                .Where(item => item.Key is ExplorationNavigationKey or ExobiologyNavigationKey or BoxelNavigationKey)
                .ToArray();
            NavigationWorkspaceItems = NavigationItems
                .Where(item =>
                    item.Key
                        is TravelNavigationKey
                            or JourneysNavigationKey
                            or SearchNavigationKey
                            or BookmarksNavigationKey
                )
                .ToArray();
            ActivityNavigationItems = NavigationItems.Where(IsActivityNavigationItem).ToArray();
            UtilityNavigationItems = new[]
            {
                SettingsNavigationKey,
                "theme",
                GuidesNavigationKey,
                DiagnosticsNavigationKey,
            }
                .Select(key => NavigationItems.Single(item => item.Key == key))
                .ToArray();
            SettingsWorkspace = new SettingsWorkspaceViewModel();
            ProfileSync = new ProfileSyncViewModel(
                foundation.ProfileSyncService
                    ?? new SrvSurvey.Desktop.ProfileSync.ProfileSyncService(
                        new SrvSurvey.Desktop.ProfileSync.ProfileSyncStore(AppDataPaths)
                    )
            );
            ownedCleanup.Add(() =>
            {
                if (!profileSyncDetached && !Volatile.Read(ref disposed))
                {
                    ProfileSync.Dispose();
                }
            });
            ProfileSync.BeforeCapture = SaveWorkspaceContinuity;
            RestoreWorkspaceContinuity();

            RavenThemeDefinition currentTheme =
                themeService?.Current ?? RavenThemeCatalog.Get(RavenThemeCatalog.DefaultThemeKey);
            ThemeOptions = RavenThemeCatalog
                .All.Select(theme => new ThemeOptionViewModel(theme, SelectTheme))
                .ToArray();
            selectedTheme = ThemeOptions.Single(option => option.Definition.Key == currentTheme.Key);
            construction.Checkpoint?.Invoke(MainWindowViewModelConstructionCheckpoint.OnlineAndShellReady);
        }
        catch
        {
            ownedCleanup.Rollback();
            throw;
        }
    }

    private void InitializeEddnPublisher(string? targetFrontierId)
    {
        eddnPublisher.SetEnabled(NetworkPrivacy.EddnUploadEnabled);
        if (eddnPublisher is EddnCommanderPublisher commanderPublisher)
        {
            commanderPublisher.RestorePendingAccount(targetFrontierId ?? AppDataPaths.SettingsFrontierId);
        }
    }

    private IReadOnlyList<string> LiveJournalDirectories() => IsDiagnosticReplay ? [] : folderResolution.AvailablePaths;

    private static bool IsActivityNavigationItem(NavigationItemViewModel item) =>
        item.Key
            is MiningNavigationKey
                or MineMapNavigationKey
                or GuardianNavigationKey
                or QuestsNavigationKey
                or ColonisationNavigationKey;

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<NavigationItemViewModel> NavigationItems { get; }

    public IReadOnlyList<NavigationItemViewModel> OverviewNavigationItems { get; }

    public IReadOnlyList<NavigationItemViewModel> SurveyNavigationItems { get; }

    public IReadOnlyList<NavigationItemViewModel> NavigationWorkspaceItems { get; }

    public IReadOnlyList<NavigationItemViewModel> ActivityNavigationItems { get; }

    public IReadOnlyList<NavigationItemViewModel> UtilityNavigationItems { get; }

    public bool IsSidebarCollapsed
    {
        get => isSidebarCollapsed;
        set
        {
            if (SetField(ref isSidebarCollapsed, value))
            {
                OnPropertyChanged(nameof(SidebarWidth));
                OnPropertyChanged(nameof(SidebarToggleLabel));
            }
        }
    }

    public double SidebarWidth => IsSidebarCollapsed ? 44 : 248;

    public string SidebarToggleLabel => IsSidebarCollapsed ? "Expand sidebar" : "Collapse sidebar";

    public bool IsSurveyNavigationExpanded => expandedNavigationGroup == SurveyNavigationGroup;

    public bool IsNavigationNavigationExpanded => expandedNavigationGroup == NavigationNavigationGroup;

    public bool IsActivitiesNavigationExpanded => expandedNavigationGroup == ActivitiesNavigationGroup;

    public IReadOnlyList<ThemeOptionViewModel> ThemeOptions { get; }

    public GuidesViewModel Guides => guides.Value;

    public CommanderProfileViewModel FrontierProfile { get; }
    public FleetCarrierWorkspaceViewModel FleetCarrierWorkspace { get; }

    public GlobalInputSettingsViewModel InputSettings { get; }

    public OverlayPanelVisibilityViewModel OverlayPanelVisibility { get; }

    public OverlayExceptionsViewModel OverlayExceptions { get; }

    public DesktopBehaviorViewModel DesktopBehavior { get; }

    public SettingsWorkspaceViewModel SettingsWorkspace { get; }

    public ProfileSyncViewModel ProfileSync { get; }

    public BiologyRewardSettingsViewModel BiologyRewards { get; }
    public ExplorationPoiViewModel ExplorationPois { get; }

    public OverlayLayoutSettingsViewModel OverlayLayout { get; }

    public OverlayScaleSettingsViewModel OverlayScale { get; }

    public OverlayBehaviorViewModel OverlayBehavior { get; }

    public OverlayInteractionViewModel OverlayInteraction { get; }

    public InputBindingViewModel OverlayVisibilityBinding { get; }

    public InputBindingViewModel OverlayInteractionBinding { get; }

    public InputBindingViewModel VrOverlayInteractionBinding { get; }

    public InputBindingViewModel CollapseCoveredColonyGroupsBinding { get; }

    public OverlayThemeSettingsViewModel OverlayTheme { get; }

    public string MigrateLegacyOverlayScales(double renderScaling)
    {
        OverlayScaleMigrationResult global = OverlayScale.MigrateLegacyScale(renderScaling);
        LegacyOverlayScaleMigrationResult panels = OverlayLayout.MigrateLegacyScaleOverrides(renderScaling);
        if (!global.Migrated && panels.MigratedCount == 0)
        {
            return string.Empty;
        }

        return $"Migrated {(global.Migrated ? 1 : 0):N0} global and {panels.MigratedCount:N0} panel overlay scale setting(s) relative to the {renderScaling:0.##}x operating-system display scale.";
    }

    public ScreenshotProcessingViewModel ScreenshotProcessing { get; }

    public DockToDockViewModel DockToDock { get; }

    public NotificationViewModel Notifications { get; }

    public DiscordCarrierAnnouncementsViewModel DiscordCarrierAnnouncements { get; }

    public PulseOverlayViewModel PulseOverlay { get; }

    public StreamOverlayViewModel StreamOverlay { get; }

    public VrOverlayViewModel VrOverlay { get; }

    public GalaxyMapOverlayViewModel GalaxyMap { get; }

    public NetworkPrivacyViewModel NetworkPrivacy { get; }

    public VoxStellarSharingViewModel VoxStellar { get; }

    public InaraSettingsViewModel Inara { get; }

    public EdsmSettingsViewModel Edsm { get; }

    public QuestWorkspaceViewModel QuestWorkspace { get; }

    public QuestIndicatorViewModel QuestIndicator { get; }

    public CommanderInstancesViewModel CommanderInstances { get; }

    public bool IsSharedCargoSuppressed => CommanderInstances.HasMultipleGameWindows;

    internal CargoSnapshot? CurrentCargo => latestCargo;

    internal bool IsWaitingForFreshCargoSnapshot => awaitFreshCargoSnapshot;

    public CommanderPreferenceViewModel CommanderPreference { get; }

    public VisitedStarsCacheViewModel VisitedStarsCache { get; }

    /// <summary>Owns the machine-local daily activity refresh and sidebar count for this session.</summary>
    public ActiveUsersViewModel ActiveUsers { get; }

    public IReadOnlyList<QuestRuntimeSnapshot> Quests => questRuntimeCoordinator.Snapshot;

    public int QuestUnreadMessageCount => Quests.Sum(quest => quest.UnreadMessageCount);

    public string QuestStatusMessage
    {
        get => questStatusMessage;
        private set => SetField(ref questStatusMessage, value);
    }

    public AppDataPaths AppDataPaths { get; }

    public bool IsDiagnosticReplay { get; private set; }

    public string DiagnosticReplayStatus { get; private set; } = string.Empty;

    public Task PendingSystemBodyDataLoad { get; private set; } = Task.CompletedTask;

    public GroundTargetViewModel GroundTarget { get; }

    public SystemNotesViewModel SystemNotes { get; }

    public JourneyWorkspaceViewModel Journey { get; }

    public RouteWorkspaceViewModel Route { get; }

    public RouteManagerViewModel RouteManager { get; }

    public RouteWorkspaceViewModel FleetCarrierRoute { get; }

    public RouteManagerViewModel FleetCarrierRouteManager { get; }

    public RouteWorkspaceViewModel SquadronCarrierRoute { get; }

    public RouteManagerViewModel SquadronCarrierRouteManager { get; }

    private FrontierAccountSnapshot? GetRouteCarrierSnapshot() =>
        FrontierProfile.IsViewingJournalCommander ? FrontierProfile.Snapshot : null;

    private async Task RefreshRouteCarrierSnapshotAsync()
    {
        if (!FrontierProfile.IsViewingJournalCommander || !FrontierProfile.IsLinked || FrontierProfile.IsBusy)
        {
            throw new InvalidOperationException("Frontier carrier data is not available for the journal commander.");
        }
        FrontierAccountSnapshot? previous = FrontierProfile.Snapshot;
        await FrontierProfile.RefreshAsync();
        if (
            !FrontierProfile.IsViewingJournalCommander
            || FrontierProfile.Snapshot is null
            || ReferenceEquals(previous, FrontierProfile.Snapshot)
        )
        {
            throw new IOException(FrontierProfile.StatusMessage);
        }
    }

    public JumpInfoViewModel JumpInfo { get; }

    public StationInfoViewModel StationInfo { get; }

    public HumanSiteViewModel HumanSite { get; }

    public SystemSurveyViewModel SystemSurvey { get; }

    public SurfaceSurveyViewModel SurfaceSurvey { get; }

    public SurfaceMiningViewModel Mining { get; }

    public MineMapViewModel MineMap { get; }

    public MiningWorkspaceViewModel MiningWorkspace { get; }
    public FiregroupsWorkspaceViewModel Firegroups { get; }

    public BookmarksViewModel Bookmarks { get; }

    public Task<bool> ToggleTrackerOrMiningRigAsync(int number, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, 8);
        if (SystemSurvey.IsRhinoSurfaceContext)
        {
            return number <= 6 ? Mining.ToggleRigAsync(number) : Task.FromResult(false);
        }

        return SurfaceSurvey.ToggleQuickTrackerAsync(number, cancellationToken);
    }

    public CombatViewModel Combat { get; }

    public BiologyPredictionsViewModel BiologyPredictions { get; }

    public BiologyCodexViewModel BiologyCodex { get; }

    public CodexImageSettingsViewModel CodexImages { get; }

    public BiologyCodexBingoViewModel CodexBingo { get; }

    public SphereLimitViewModel Search { get; }

    public BoxelSearchViewModel BoxelSearch { get; }

    public IBoxelSearchSession BoxelSearchSession => boxelSearchSession;

    public BoxelClipboardAdapter BoxelClipboard { get; }

    public BoxelSurveyStatsCoordinator BoxelSurveyStats => boxelSurveyStats;

    public NearestSystemsViewModel NearestSystems { get; }

    public GuardianViewModel Guardian { get; }

    public RamTahViewModel RamTah { get; }

    public ColonizationViewModel Colonization { get; }

    public SystemNicknameViewModel SystemNicknames { get; }

    public DiagnosticsLogViewModel DiagnosticsLog { get; }

    public string ReferenceDataStatus { get; }

    public ReferenceDataUpdateViewModel ReferenceDataUpdates { get; }

    public LocalizationViewModel Localization { get; }

    public NhoeTelemetryViewModel NhoeTelemetry { get; }
    public WaylandCaptureSettingsViewModel WaylandCapture { get; }

    public ReleaseUpdateViewModel ReleaseUpdates { get; }

    public JournalInspectorViewModel JournalInspector { get; }

    public JournalHistoryViewModel JournalHistory { get; }

    public JournalSettingsViewModel JournalSettings { get; }

    public CurrentShipExportViewModel CurrentShipExport { get; } = new();

    public JournalPostProcessorViewModel JournalPostProcessor { get; }

    public IReadOnlyList<LegacyProfileOptionViewModel> LegacyProfiles
    {
        get
        {
            EnsureLegacyProfilesDiscovered();
            return legacyProfiles!;
        }
    }

    public string? TargetFrontierId { get; }

    internal bool AllowAutomaticCommanderSwitch { get; }

    internal event Action<string>? AutomaticCommanderSwitchRequested;

    public string ProfileDataDirectory => AppDataPaths.DataDirectory;

    public string ProfileBackupDirectory { get; }

    public ICommand ImportLegacyProfileCommand { get; }

    public event Func<Task>? ProfileImportPreparing;

    public event Func<Task>? ProfileImportCompleted;

    public LegacyProfileOptionViewModel? SelectedLegacyProfile
    {
        get
        {
            EnsureLegacyProfilesDiscovered();
            return selectedLegacyProfile;
        }
        set
        {
            EnsureLegacyProfilesDiscovered();
            legacyProfileSourceExplicit = true;
            if (SetField(ref selectedLegacyProfile, value))
            {
                if (value is not null)
                {
                    LegacyProfileSourcePath = value.Path;
                }

                importLegacyProfileCommand.Refresh();
            }
        }
    }

    public string LegacyProfileSourcePath
    {
        get
        {
            if (!legacyProfileSourceExplicit)
            {
                EnsureLegacyProfilesDiscovered();
            }

            return legacyProfileSourcePath;
        }
        set
        {
            legacyProfileSourceExplicit = true;
            string normalized = value?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(normalized) && Directory.Exists(normalized))
            {
                profileImportSource = LegacyProfileLocator.ResolveManualSelectionSource(
                    normalized,
                    AppDataPaths.DataDirectory
                );
                normalized = profileImportSource.DataDirectory;
            }
            else
            {
                profileImportSource = new ProfileImportSource(normalized, ProfileImportSourceKind.Legacy, null);
            }
            if (!SetField(ref legacyProfileSourcePath, normalized))
            {
                return;
            }

            if (!IsImportingProfile)
            {
                ProfileStatusMessage = string.IsNullOrWhiteSpace(normalized)
                    ? "Choose an SrvSurvey profile or application-data folder to import."
                    : (Directory.Exists(normalized)) switch
                    {
                        true => "The selected SrvSurvey profile is ready for verified import.",
                        false => "The selected SrvSurvey profile folder does not exist or is unavailable.",
                    };
            }

            importLegacyProfileCommand.Refresh();
        }
    }

    public string ProfileStatusMessage
    {
        get
        {
            if (profileStatusMessage is null)
            {
                EnsureLegacyProfilesDiscovered();
            }

            return profileStatusMessage!;
        }
        private set => SetField(ref profileStatusMessage, value);
    }

    public string SettingsLinkStatusMessage
    {
        get => settingsLinkStatusMessage;
        private set => SetField(ref settingsLinkStatusMessage, value);
    }

    public void ReportSettingsLinkResult(string description, bool launched, string? error = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (launched)
        {
            SettingsLinkStatusMessage =
                $"Opened {LocalizationCatalog.TranslateLabel(description)} in the default browser.";
            return;
        }

        string reason = string.IsNullOrWhiteSpace(error)
            ? LocalizationCatalog.TranslateLabel("the desktop launcher declined the request.")
            : error;
        SettingsLinkStatusMessage = $"Could not open {LocalizationCatalog.TranslateLabel(description)}: {reason}";
    }

    public string ImportProfileButtonText
    {
        get
        {
            if (IsImportingProfile)
            {
                return "Importing profile...";
            }
            if (CanRetryProfileRecovery && HasCompletedLegacyImport)
            {
                return "Retry profile recovery";
            }
            return "Back up, verify, and merge";
        }
    }

    private bool CanRetryProfileRecovery =>
        canRetryProfileRecovery ??= LegacyProfileImporter.CanRetryRecovery(AppDataPaths.DataDirectory);

    public bool HasCompletedLegacyImport =>
        File.Exists(Path.Combine(AppDataPaths.DataDirectory, LegacyProfileImporter.ManifestFileName));

    public bool IsImportingProfile
    {
        get => isImportingProfile;
        private set
        {
            if (SetField(ref isImportingProfile, value))
            {
                importLegacyProfileCommand.Refresh();
                OnPropertyChanged(nameof(ImportProfileButtonText));
            }
        }
    }

    private void EnsureLegacyProfilesDiscovered()
    {
        if (legacyProfilesDiscovered)
        {
            return;
        }

        legacyProfilesDiscovered = true;
        legacyProfiles = LegacyProfileLocator
            .Discover(AppDataPaths.LegacyProfileCandidates)
            .Select(candidate => new LegacyProfileOptionViewModel(candidate))
            .ToArray();
        if (!legacyProfileSourceExplicit)
        {
            selectedLegacyProfile = SelectInitialLegacyProfile(legacyProfiles);
            legacyProfileSourcePath = selectedLegacyProfile?.Path ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(legacyProfileSourcePath))
            {
                profileImportSource = LegacyProfileLocator.ResolveManualSelectionSource(
                    legacyProfileSourcePath,
                    AppDataPaths.DataDirectory
                );
            }
        }

        profileStatusMessage ??= GetInitialProfileStatus();
    }

    public string JournalFolderPath { get; }

    public string? CurrentJournalPath => journalMonitor?.CurrentJournalPath;

    public string CandidatePaths { get; }

    public ICommand RefreshCommand { get; }

    public ICommand ShowProfileCommand { get; }

    /// <summary>Restores portable workspace selections after all activity models are available.</summary>
    private void RestoreWorkspaceContinuity()
    {
        WorkspaceContinuityPreferences preferences = new WorkspaceContinuitySettingsStore(
            AppDataPaths.UiSettingsPath
        ).Load();
        MiningWorkspace.SelectedTab = preferences.MiningTab;
        MineMap.SelectedTab = preferences.SurfaceMiningTab;
        Guardian.SelectedWorkspaceTabIndex = preferences.GuardianTab;
        SelectedExplorationTabIndex = preferences.ExplorationTab;
        Colonization.SelectedWorkspaceTabIndex = preferences.ColonizationTab;
        SelectedDiagnosticsTabIndex = preferences.DiagnosticsTab;
        ICommand carrierTab = preferences.FleetCarrierTab switch
        {
            1 => FleetCarrierWorkspace.SelectSquadronTabCommand,
            2 => FleetCarrierWorkspace.SelectLinkedTabCommand,
            _ => FleetCarrierWorkspace.SelectPersonalTabCommand,
        };
        carrierTab.Execute(null);
        SelectedNavigation =
            NavigationItems.FirstOrDefault(item => item.Key == preferences.Navigation) ?? NavigationItems[0];
    }

    /// <summary>Saves current workspace choices before exporting or shutting down.</summary>
    private void SaveWorkspaceContinuity() =>
        new WorkspaceContinuitySettingsStore(AppDataPaths.UiSettingsPath).Save(
            new(
                SelectedNavigation?.Key ?? OverviewNavigationKey,
                MiningWorkspace.SelectedTab,
                MineMap.SelectedTab,
                Guardian.SelectedWorkspaceTabIndex,
                (int)FleetCarrierWorkspace.SelectedTab,
                SelectedExplorationTabIndex,
                Colonization.SelectedWorkspaceTabIndex,
                SelectedDiagnosticsTabIndex
            )
        );

    public NavigationItemViewModel? SelectedNavigation
    {
        get => selectedNavigation;
        set
        {
            NavigationItemViewModel? previous = selectedNavigation;
            if (!SetField(ref selectedNavigation, value))
            {
                return;
            }

            previous?.IsSelected = false;

            if (value is not null)
            {
                value.IsSelected = true;
                ExpandNavigationGroupFor(value.Key);
                if (value.Key == BoxelNavigationKey)
                {
                    BoxelSearch.RefreshDefaultSearchStartDate();
                }
                else if (value.Key == SettingsNavigationKey)
                {
                    InputSettings.EnsureControllerDevicesDiscovered();
                }

                isProfileSelected = false;
            }

            RaiseNavigationSelectionChanged();
        }
    }

    public bool IsProfileSelected => isProfileSelected;

    public bool IsOverviewSelected => SelectedNavigation?.Key == OverviewNavigationKey && !IsProfileSelected;

    public bool IsExplorationSelected => SelectedNavigation?.Key == ExplorationNavigationKey && !IsProfileSelected;

    public bool IsBookmarksSelected => SelectedNavigation?.Key == BookmarksNavigationKey && !IsProfileSelected;

    public bool IsFleetCarrierSelected => SelectedNavigation?.Key == "fleet-carrier" && !IsProfileSelected;
    public bool IsFiregroupsSelected => SelectedNavigation?.Key == "firegroups" && !IsProfileSelected;

    public bool IsMiningSelected => SelectedNavigation?.Key == MiningNavigationKey && !IsProfileSelected;

    public bool IsMineMapSelected => SelectedNavigation?.Key == MineMapNavigationKey && !IsProfileSelected;

    public bool IsExobiologySelected => SelectedNavigation?.Key == ExobiologyNavigationKey && !IsProfileSelected;

    public bool IsJourneysSelected => SelectedNavigation?.Key == JourneysNavigationKey && !IsProfileSelected;

    public bool IsTravelSelected => SelectedNavigation?.Key == TravelNavigationKey && !IsProfileSelected;

    public bool IsBoxelSelected => SelectedNavigation?.Key == BoxelNavigationKey && !IsProfileSelected;

    public bool IsSearchSelected => SelectedNavigation?.Key == SearchNavigationKey && !IsProfileSelected;

    public bool IsGuardianSelected => SelectedNavigation?.Key == GuardianNavigationKey && !IsProfileSelected;

    public bool IsQuestsSelected => SelectedNavigation?.Key == QuestsNavigationKey && !IsProfileSelected;

    public bool IsColonizationSelected => SelectedNavigation?.Key == ColonisationNavigationKey && !IsProfileSelected;

    public bool IsDiagnosticsSelected => SelectedNavigation?.Key == DiagnosticsNavigationKey && !IsProfileSelected;

    public DiagnosticsWorkspaceTab SelectedDiagnosticsTab
    {
        get => selectedDiagnosticsTab;
        set
        {
            if (!SetField(ref selectedDiagnosticsTab, value))
            {
                return;
            }

            OnPropertyChanged(nameof(SelectedDiagnosticsTabIndex));
            OnPropertyChanged(nameof(IsDiagnosticsSourceSelected));
            OnPropertyChanged(nameof(IsDiagnosticsHistorySelected));
            OnPropertyChanged(nameof(IsDiagnosticsUpdatesSelected));
            OnPropertyChanged(nameof(IsDiagnosticsProcessingSelected));
            OnPropertyChanged(nameof(IsDiagnosticsInspectorSelected));
            OnPropertyChanged(nameof(IsDiagnosticsLogsSelected));
            OnPropertyChanged(nameof(DiagnosticsTabTitle));
            OnPropertyChanged(nameof(DiagnosticsTabDescription));
            if (value == DiagnosticsWorkspaceTab.History && !JournalHistory.HasEvents)
            {
                _ = JournalHistory.RefreshAsync();
            }
        }
    }

    public int SelectedDiagnosticsTabIndex
    {
        get => (int)SelectedDiagnosticsTab;
        set
        {
            if (Enum.IsDefined(typeof(DiagnosticsWorkspaceTab), value))
            {
                SelectedDiagnosticsTab = (DiagnosticsWorkspaceTab)value;
            }
        }
    }

    public bool IsDiagnosticsSourceSelected => SelectedDiagnosticsTab == DiagnosticsWorkspaceTab.Source;

    public bool IsDiagnosticsHistorySelected => SelectedDiagnosticsTab == DiagnosticsWorkspaceTab.History;

    public bool IsDiagnosticsUpdatesSelected => SelectedDiagnosticsTab == DiagnosticsWorkspaceTab.Updates;

    public bool IsDiagnosticsProcessingSelected => SelectedDiagnosticsTab == DiagnosticsWorkspaceTab.Processing;

    public bool IsDiagnosticsInspectorSelected => SelectedDiagnosticsTab == DiagnosticsWorkspaceTab.Inspector;

    public bool IsDiagnosticsLogsSelected => SelectedDiagnosticsTab == DiagnosticsWorkspaceTab.Logs;

    public string DiagnosticsTabTitle =>
        SelectedDiagnosticsTab switch
        {
            DiagnosticsWorkspaceTab.Source => "Journal source",
            DiagnosticsWorkspaceTab.History => "Journal history",
            DiagnosticsWorkspaceTab.Updates => "Updates",
            DiagnosticsWorkspaceTab.Processing => "Processing",
            DiagnosticsWorkspaceTab.Inspector => "Inspector",
            DiagnosticsWorkspaceTab.Logs => "Logs",
            _ => "Diagnostics",
        };

    public string DiagnosticsTabDescription =>
        SelectedDiagnosticsTab switch
        {
            DiagnosticsWorkspaceTab.Source => "The active bootstrap source and the locations checked on this platform.",
            DiagnosticsWorkspaceTab.History =>
                "Search the durable game journal record and export a bounded diagnostic replay package.",
            DiagnosticsWorkspaceTab.Updates =>
                "Check application and reference-data releases without changing profile data.",
            DiagnosticsWorkspaceTab.Processing => "Process historical journals and maintain supporting reference data.",
            DiagnosticsWorkspaceTab.Inspector => "Inspect parsed journal events and the current live status state.",
            DiagnosticsWorkspaceTab.Logs => "Review, copy, and open this application's diagnostic logs.",
            _ => string.Empty,
        };

    public bool IsSettingsSelected => SelectedNavigation?.Key == SettingsNavigationKey && !IsProfileSelected;

    public bool IsThemeSelected => SelectedNavigation?.Key == "theme" && !IsProfileSelected;

    public bool IsGuidesSelected => SelectedNavigation?.Key == GuidesNavigationKey && !IsProfileSelected;

    public async Task ShowProfileAsync()
    {
        if (!isProfileSelected)
        {
            isProfileSelected = true;
            selectedNavigation?.IsSelected = false;
            selectedNavigation = null;
            OnPropertyChanged(nameof(SelectedNavigation));
            RaiseNavigationSelectionChanged();
        }

        await FrontierProfile.OpenAsync(CancellationToken.None);
    }

    public void ToggleNavigationGroup(string groupKey)
    {
        if (groupKey is not (SurveyNavigationGroup or NavigationNavigationGroup or ActivitiesNavigationGroup))
        {
            return;
        }

        SetExpandedNavigationGroup(expandedNavigationGroup == groupKey ? null : groupKey);
    }

    private void ExpandNavigationGroupFor(string navigationKey)
    {
        string? group = navigationKey switch
        {
            ExplorationNavigationKey or ExobiologyNavigationKey or BoxelNavigationKey => SurveyNavigationGroup,
            TravelNavigationKey or JourneysNavigationKey or SearchNavigationKey or BookmarksNavigationKey =>
                NavigationNavigationGroup,
            MiningNavigationKey
            or MineMapNavigationKey
            or GuardianNavigationKey
            or QuestsNavigationKey
            or ColonisationNavigationKey => ActivitiesNavigationGroup,
            _ => null,
        };
        if (group is not null)
        {
            SetExpandedNavigationGroup(group);
        }
    }

    private void SetExpandedNavigationGroup(string? groupKey)
    {
        if (expandedNavigationGroup == groupKey)
        {
            return;
        }

        expandedNavigationGroup = groupKey;
        OnPropertyChanged(nameof(IsSurveyNavigationExpanded));
        OnPropertyChanged(nameof(IsNavigationNavigationExpanded));
        OnPropertyChanged(nameof(IsActivitiesNavigationExpanded));
    }

    private void RaiseNavigationSelectionChanged()
    {
        MineMap.SetWorkspaceActive(IsMineMapSelected);
        OnPropertyChanged(nameof(IsProfileSelected));
        OnPropertyChanged(nameof(IsOverviewSelected));
        OnPropertyChanged(nameof(IsExplorationSelected));
        OnPropertyChanged(nameof(IsMiningSelected));
        OnPropertyChanged(nameof(IsMineMapSelected));
        OnPropertyChanged(nameof(IsFleetCarrierSelected));
        OnPropertyChanged(nameof(IsFiregroupsSelected));
        OnPropertyChanged(nameof(IsBookmarksSelected));
        OnPropertyChanged(nameof(IsExobiologySelected));
        OnPropertyChanged(nameof(IsTravelSelected));
        OnPropertyChanged(nameof(IsJourneysSelected));
        OnPropertyChanged(nameof(IsBoxelSelected));
        OnPropertyChanged(nameof(IsSearchSelected));
        OnPropertyChanged(nameof(IsGuardianSelected));
        OnPropertyChanged(nameof(IsQuestsSelected));
        OnPropertyChanged(nameof(IsColonizationSelected));
        OnPropertyChanged(nameof(IsDiagnosticsSelected));
        OnPropertyChanged(nameof(IsSettingsSelected));
        OnPropertyChanged(nameof(IsThemeSelected));
        OnPropertyChanged(nameof(IsGuidesSelected));
    }

    public void ShowDiagnostics(DiagnosticsWorkspaceTab? selectedTab = null)
    {
        if (selectedTab is not null)
        {
            SelectedDiagnosticsTab = selectedTab.Value;
        }

        SelectedNavigation = NavigationItems.Single(item => item.Key == DiagnosticsNavigationKey);
    }

    public void ShowSettings()
    {
        SelectedNavigation = NavigationItems.Single(item => item.Key == SettingsNavigationKey);
    }

    private void ShowSurfaceMiningGuide()
    {
        Guides.SelectedCategory = Guides.Categories.Single(category => category.Key == "surface-mining");
        SelectedNavigation = NavigationItems.Single(item => item.Key == GuidesNavigationKey);
    }

    private void ShowBookmarkEditor(Guid bookmarkId)
    {
        SelectedNavigation = NavigationItems.Single(item => item.Key == BookmarksNavigationKey);
        Bookmarks.SelectBookmark(bookmarkId);
    }

    private void ShowSurfaceMiningMap(Guid bookmarkId)
    {
        if (!MineMap.SelectSurvey(bookmarkId))
        {
            return;
        }

        SelectedNavigation = NavigationItems.Single(item => item.Key == MineMapNavigationKey);
    }

    public bool BeginVrAdjustment()
    {
        SelectedNavigation = NavigationItems.Single(item => item.Key == SettingsNavigationKey);
        return VrOverlay.BeginAdjustment();
    }

    public string? CurrentVrOverlayMode
    {
        get
        {
            EliteStatus? status = latestStatus;
            if (status is null)
            {
                return journalState.ShipType;
            }

            return status.GuiFocus switch
            {
                GuiFocus.GalaxyMap => "GalaxyMap",
                GuiFocus.SystemMap => "SystemMap",
                GuiFocus.Orrery => "Orrery",
                GuiFocus.Fss => "FSS",
                GuiFocus.Saa => "SAA",
                _ when status.OnFoot => "OnFoot",
                _ when status.InFighter => "fighter",
                _ when status.InSrv => journalState.ActiveSrvType ?? "testbuggy",
                _ => journalState.ShipType,
            };
        }
    }

    public void ShowQuests()
    {
        SelectedNavigation = NavigationItems.Single(item => item.Key == QuestsNavigationKey);
    }

    public async Task OpenCodexBingoNearestSearchAsync(CodexBingoNearestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        SelectedNavigation = NavigationItems.Single(item => item.Key == SearchNavigationKey);
        await NearestSystems.SearchCodexAsync(request.Query);
    }

    public string SelectedThemeName => selectedTheme.DisplayName;

    public bool IsMonochromeTheme => selectedTheme.Definition.Key == "monochrome-dark";

    public string ThemeStatusMessage
    {
        get => themeStatusMessage;
        private set => SetField(ref themeStatusMessage, value);
    }

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetField(ref isBusy, value))
            {
                ((WorkspaceAsyncCommand)RefreshCommand).Refresh();
                OnPropertyChanged(nameof(RefreshButtonText));
            }
        }
    }

    public string RefreshButtonText => IsBusy ? "Refreshing…" : "Refresh";

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public string CommanderName
    {
        get => commanderName;
        private set => SetField(ref commanderName, value);
    }

    public string FrontierId
    {
        get => frontierId;
        private set => SetField(ref frontierId, value);
    }

    public string GameDescription
    {
        get => gameDescription;
        private set => SetField(ref gameDescription, value);
    }

    public string GameMode
    {
        get => gameMode;
        private set => SetField(ref gameMode, value);
    }

    public string SystemDescription
    {
        get => systemDescription;
        private set => SetField(ref systemDescription, value);
    }

    public string OverviewSystemName
    {
        get => overviewSystemName;
        private set => SetField(ref overviewSystemName, value);
    }

    public long? OverviewSystemAddress
    {
        get => overviewSystemAddress;
        private set
        {
            if (SetField(ref overviewSystemAddress, value))
            {
                OnPropertyChanged(nameof(HasOverviewSystemAddress));
                OnPropertyChanged(nameof(OverviewSystemAddressText));
            }
        }
    }

    public bool HasOverviewSystemAddress => OverviewSystemAddress is > 0;

    public string OverviewSystemAddressText => SystemAddressFormatter.Format(OverviewSystemAddress);

    public string BodyName
    {
        get => bodyName;
        private set => SetField(ref bodyName, value);
    }

    public string SessionState
    {
        get => sessionState;
        private set => SetField(ref sessionState, value);
    }

    public string LastUpdated
    {
        get => lastUpdated;
        private set => SetField(ref lastUpdated, value);
    }

    public string VehicleState
    {
        get => vehicleState;
        private set => SetField(ref vehicleState, value);
    }

    public string SurfacePosition
    {
        get => surfacePosition;
        private set => SetField(ref surfacePosition, value);
    }

    public string HeadingAndAltitude
    {
        get => headingAndAltitude;
        private set => SetField(ref headingAndAltitude, value);
    }

    public string GameUiFocus
    {
        get => gameUiFocus;
        private set => SetField(ref gameUiFocus, value);
    }

    public string EstimatedExplorationValue
    {
        get => estimatedExplorationValue;
        private set => SetField(ref estimatedExplorationValue, value);
    }

    public string ExplorationJumps
    {
        get => explorationJumps;
        private set => SetField(ref explorationJumps, value);
    }

    public string ExplorationDistance
    {
        get => explorationDistance;
        private set => SetField(ref explorationDistance, value);
    }

    public string ExplorationBodies
    {
        get => explorationBodies;
        private set => SetField(ref explorationBodies, value);
    }

    public string ExplorationStatusMessage
    {
        get => explorationStatusMessage;
        private set => SetField(ref explorationStatusMessage, value);
    }

    public ICommand ResetExplorationCommand { get; }

    public ICommand CancelResetExplorationCommand { get; }

    public bool IsResetExplorationPending => pendingExplorationReset is not null;

    public string ResetExplorationButtonText =>
        pendingExplorationReset == ExplorationResetScope.Everything
            ? "Confirm Reset Everything"
            : "Reset Everything Above";

    public string UnclaimedBioRewards
    {
        get => unclaimedBioRewards;
        private set => SetField(ref unclaimedBioRewards, value);
    }

    public string UnclaimedBioScans
    {
        get => unclaimedBioScans;
        private set => SetField(ref unclaimedBioScans, value);
    }

    public string OrganicScanProgress
    {
        get => organicScanProgress;
        private set => SetField(ref organicScanProgress, value);
    }

    public string ActiveOrganicSpecies
    {
        get => activeOrganicSpecies;
        private set => SetField(ref activeOrganicSpecies, value);
    }

    public string OrganicSampleRange
    {
        get => organicSampleRange;
        private set => SetField(ref organicSampleRange, value);
    }

    public string BioFirstFootfall
    {
        get => bioFirstFootfall;
        private set => SetField(ref bioFirstFootfall, value);
    }

    /// <summary>
    /// Current-body first-footfall state for the Exobiology workspace checkbox
    /// (legacy Main <c>checkFirstFootFall</c>).
    /// </summary>
    public bool IsCurrentBodyFirstFootfall
    {
        get => isCurrentBodyFirstFootfall;
        private set => SetField(ref isCurrentBodyFirstFootfall, value);
    }

    public bool CanToggleCurrentBodyFirstFootfall
    {
        get => canToggleCurrentBodyFirstFootfall;
        private set
        {
            if (SetField(ref canToggleCurrentBodyFirstFootfall, value))
            {
                toggleFirstFootfallCommand.Refresh();
            }
        }
    }

    public bool IsOrganicSample1Complete
    {
        get => isOrganicSample1Complete;
        private set => SetField(ref isOrganicSample1Complete, value);
    }

    public bool IsOrganicSample2Complete
    {
        get => isOrganicSample2Complete;
        private set => SetField(ref isOrganicSample2Complete, value);
    }

    public bool HasActiveOrganicSample => IsOrganicSample1Complete;

    public string ExobiologyStatusMessage
    {
        get => exobiologyStatusMessage;
        private set => SetField(ref exobiologyStatusMessage, value);
    }

    public string CommanderCodexStatusMessage
    {
        get => commanderCodexStatusMessage;
        private set => SetField(ref commanderCodexStatusMessage, value);
    }

    public ICommand ResetExobiologyCommand { get; }

    public ICommand CancelResetExobiologyCommand { get; }

    public ICommand ClearSurfaceTrackersCommand { get; }

    public ICommand ToggleFirstFootfallCommand { get; }

    public bool IsResetExobiologyPending
    {
        get => isResetExobiologyPending;
        private set
        {
            if (SetField(ref isResetExobiologyPending, value))
            {
                OnPropertyChanged(nameof(ResetExobiologyButtonText));
                cancelResetExobiologyCommand.Refresh();
            }
        }
    }

    public string ResetExobiologyButtonText => IsResetExobiologyPending ? "Confirm clear" : "Clear unclaimed";

    /// <summary>Loads the active commander workspace and services refreshes requested while an obsolete load was busy.</summary>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IReadOnlyList<string> profileDirectories = profileJournalDirectories();
        Task<CommanderProfileCatalogResult> profileCatalogTask = sharedCommanderProfileCatalog.LoadAsync(
            CancellationToken.None
        );
        Task<CommanderProfileCatalogResult> availableCatalogTask = profileDirectories.SequenceEqual(
            folderResolution.AvailablePaths,
            StringComparer.OrdinalIgnoreCase
        )
            ? profileCatalogTask
            : availableJournalsCommanderCatalog.LoadAsync(CancellationToken.None);
        await Task.WhenAll(
            CommanderPreference.RefreshAsync(profileCatalogTask),
            CommanderInstances.RefreshAsync(profileCatalogTask),
            VisitedStarsCache.RefreshAsync(availableCatalogTask),
            JournalPostProcessor.RefreshCommandersAsync(availableCatalogTask)
        );
        if (journalMonitor is null)
        {
            StatusMessage =
                $"Journal folder not found. Set "
                + $"{JournalFolderLocator.EnvironmentVariableName} or use "
                + "--journal-directory <path>.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Reading journal and status updates…";

            if (!IsDiagnosticReplay)
            {
                await companionTimelineStore.CleanupAsync(CancellationToken.None);
            }

            await PollAndApplyMonitorUpdateAsync(isManualRefresh: true, CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            IsBusy = false;
            LastUpdated = $"Last refresh: {DateTimeOffset.Now:G}";
        }
    }

    /// <summary>Polls journals until shutdown and propagates cancellation through awaited Raven synchronization.</summary>
    public async Task MonitorAsync(TimeSpan? pollingInterval = null, CancellationToken cancellationToken = default)
    {
        if (journalMonitor is null)
        {
            return;
        }

        using var changes = new JournalDirectoryChangeSignal(journalMonitor.JournalDirectories);
        int consecutiveIdlePolls = 0;
        try
        {
            while (!Volatile.Read(ref disposed))
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool hadActivity = await PollAndApplyMonitorUpdateAsync(
                    isManualRefresh: false,
                    cancellationToken,
                    changeSignal: changes
                );
                consecutiveIdlePolls = hadActivity ? 0 : Math.Min(consecutiveIdlePolls + 1, 4);
                TimeSpan waitInterval = ComputeMonitorFallbackInterval(
                    pollingInterval,
                    changes.IsWatchingAllDirectories,
                    consecutiveIdlePolls
                );
                await changes.WaitAsync(waitInterval, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal desktop shutdown.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusMessage = "Live journal monitoring stopped: " + exception.Message;
        }
    }

    private static TimeSpan ComputeMonitorFallbackInterval(
        TimeSpan? configuredInterval,
        bool isWatchingAllDirectories,
        int consecutiveIdlePolls
    )
    {
        if (configuredInterval is { } explicitInterval)
        {
            return explicitInterval;
        }

        int backoffShift = isWatchingAllDirectories ? Math.Clamp(consecutiveIdlePolls, 0, 4) : 0;
        long scaledTicks = DefaultMonitorPollingInterval.Ticks << backoffShift;
        return TimeSpan.FromTicks(Math.Min(scaledTicks, MaximumIdleMonitorPollingInterval.Ticks));
    }

    public void SetJournalCommandPlatformServices(
        Func<DirectoryInfo, Task<bool>>? launchDirectory,
        Func<Task>? requestShutdown,
        Func<string, Task>? writeClipboard
    )
    {
        journalCommandDirectoryLauncher = launchDirectory;
        journalCommandShutdownRequester = requestShutdown;
        journalCommandClipboardWriter = writeClipboard;
    }

    public async Task ImportLegacyProfileAsync()
    {
        if (IsDiagnosticReplay)
        {
            ProfileStatusMessage = "Profile import is unavailable during diagnostic replay.";
            return;
        }

        if (!CanImportLegacyProfile())
        {
            return;
        }

        IDisposable? logWriteSuspension = null;
        try
        {
            IsImportingProfile = true;
            lastLoggedProfileImportStage = null;
            ProfileStatusMessage =
                "Preparing the verified profile import. Large profiles on a network share can take several minutes; progress will appear here.";
            logWriteSuspension = applicationLogService?.SuspendFileWrites();
            await PrepareForProfileImportAsync();
            Volatile.Write(ref acceptsProfileImportProgress, true);
            var finalProgressDispatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var progress = new Progress<ProfileImportProgress>(progress =>
            {
                try
                {
                    if (Volatile.Read(ref acceptsProfileImportProgress))
                    {
                        ReportProfileImportProgress(progress);
                    }
                }
                finally
                {
                    if (progress.Stage == ProfileImportStage.ActivatingProfile)
                    {
                        finalProgressDispatch.TrySetResult();
                    }
                }
            });
            ProfileImportSource selectedSource = profileImportSource;
            ProfileImportResult result = await profileImporter.ImportAsync(
                selectedSource,
                AppDataPaths.DataDirectory,
                ProfileBackupDirectory,
                progress,
                CancellationToken.None
            );
            await finalProgressDispatch.Task;
            Volatile.Write(ref acceptsProfileImportProgress, false);
            canRetryProfileRecovery = result.Warnings.Count > 0;
            if (selectedSource.Kind == ProfileImportSourceKind.CrossPlatform)
            {
                await CompleteCrossPlatformProfileImportAsync(selectedSource, result);
            }
            else
            {
                await CompleteLegacyProfileImportAsync(result);
            }
            OnPropertyChanged(nameof(HasCompletedLegacyImport));
            OnPropertyChanged(nameof(ImportProfileButtonText));
            logWriteSuspension?.Dispose();
            logWriteSuspension = null;
            await CompleteProfileImportAsync();
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or InvalidOperationException
            )
        {
            ProfileStatusMessage = "Profile import stopped: " + exception.Message;
            if (exception.Data[LegacyProfileImporter.RecoveryDirectoryDataKey] is string recoveryDirectory)
            {
                ProfileStatusMessage = LocalizationCatalog.JoinSentences(
                    ProfileStatusMessage,
                    $"Recovered files were retained at: {recoveryDirectory}"
                );
            }
        }
        finally
        {
            logWriteSuspension?.Dispose();
            Volatile.Write(ref acceptsProfileImportProgress, false);
            IsImportingProfile = false;
            importLegacyProfileCommand.Refresh();
        }
    }

    private void ReportProfileImportProgress(ProfileImportProgress progress)
    {
        string stageMessage = progress.Stage switch
        {
            ProfileImportStage.ScanningLegacyProfile => "Scanning and checksum-verifying the selected profile...",
            ProfileImportStage.ScanningCurrentProfile => "Scanning the current SrvSurvey profile...",
            ProfileImportStage.BackingUpLegacyProfile => "Creating a verified backup of the selected profile...",
            ProfileImportStage.BackingUpCurrentProfile => "Creating a verified backup of the current profile...",
            ProfileImportStage.BuildingMergedProfile => "Building the merged profile in a staging folder...",
            ProfileImportStage.VerifyingMergedProfile => "Verifying the staged profile and both source profiles...",
            ProfileImportStage.ActivatingProfile => "Activating the verified merged profile...",
            _ => throw new ArgumentOutOfRangeException(nameof(progress)),
        };
        string message =
            progress.TotalFiles > 0
                ? LocalizationCatalog.TranslateTemplate(
                    "{0} {1}/{2} files · {3}/{4} MiB",
                    LocalizationCatalog.TranslateLabel(stageMessage),
                    progress.CompletedFiles.ToString("N0", CultureInfo.CurrentCulture),
                    progress.TotalFiles.ToString("N0", CultureInfo.CurrentCulture),
                    (progress.CompletedBytes / (1024d * 1024d)).ToString("N1", CultureInfo.CurrentCulture),
                    (progress.TotalBytes / (1024d * 1024d)).ToString("N1", CultureInfo.CurrentCulture)
                )
                : stageMessage;
        ProfileStatusMessage = message;
        if (lastLoggedProfileImportStage != progress.Stage)
        {
            lastLoggedProfileImportStage = progress.Stage;
            applicationLogService?.Append("Profile import: " + stageMessage);
        }
    }

    private async Task CompleteCrossPlatformProfileImportAsync(
        ProfileImportSource selectedSource,
        ProfileImportResult result
    )
    {
        var warnings = result.Warnings.ToList();
        string settingsStatus = "No adjacent cross-platform-ui.json file was selected.";
        if (selectedSource.UiSettingsPath is not null)
        {
            settingsStatus = "The current-format UI settings were not imported.";
            await TryProfileImportStepAsync(
                "cross-platform-ui.json",
                async () =>
                {
                    CrossPlatformUiSettingsImportResult settings = await CrossPlatformUiSettingsImporter.ImportAsync(
                        selectedSource.UiSettingsPath,
                        AppDataPaths.UiSettingsPath,
                        result.BackupDirectory,
                        CancellationToken.None
                    );
                    settingsStatus = settings.Imported
                        ? "Imported the current-format UI settings."
                        : "The current-format UI settings did not require import.";
                },
                warnings
            );
        }

        int retainedFiles = result.Manifest.PreviousDestinationEntries.Count - result.Manifest.Conflicts.Count;
        long importedBytes = result.Manifest.GetImportedEntries().Sum(entry => entry.Length);
        ProfileStatusMessage =
            $"Imported {result.Manifest.GetImportedEntries().Count:N0} current-format files, "
            + $"checksum-verified {importedBytes:N0} bytes, "
            + $"retained {retainedFiles:N0} local-only files, and recorded "
            + $"{result.Manifest.Conflicts.Count:N0} path collisions. "
            + "Overlay settings and layouts were skipped; current settings and layouts were kept. "
            + LocalizationCatalog.TranslateLabel(settingsStatus)
            + $" Verified backups: {result.BackupDirectory}";
        await AppendProfileImportWarningsAsync(result, warnings);
    }

    private async Task CompleteLegacyProfileImportAsync(ProfileImportResult result)
    {
        var warnings = result.Warnings.ToList();
        LegacyUiSettingsMigrationResult settingsMigration = LegacyUiSettingsMigrationResult.NotRequired;
        await TryProfileImportStepAsync(
            "settings.json",
            () =>
            {
                settingsMigration = new LegacyUiSettingsMigrator().MigrateIfNeeded(AppDataPaths);
                if (settingsMigration.Error is not null)
                {
                    warnings.Add(new ProfileImportWarning("settings.json", settingsMigration.Error));
                }
                return Task.CompletedTask;
            },
            warnings
        );
        LegacyOrganicProfileMigrationResult organicMigration = LegacyOrganicProfileMigrationResult.NotRequired;
        await TryProfileImportStepAsync(
            "organic",
            async () =>
            {
                organicMigration = await new LegacyOrganicProfileMigrator(AppDataPaths.DataDirectory).MigrateAsync(
                    CancellationToken.None
                );
                warnings.AddRange(organicMigration.Errors.Select(error => new ProfileImportWarning("organic", error)));
            },
            warnings
        );

        int retainedFiles = result.Manifest.PreviousDestinationEntries.Count - result.Manifest.Conflicts.Count;
        long importedBytes = result.Manifest.GetImportedEntries().Sum(entry => entry.Length);
        ProfileStatusMessage =
            $"Imported {result.Manifest.GetImportedEntries().Count:N0} legacy files, "
            + $"checksum-verified {importedBytes:N0} bytes, "
            + $"retained {retainedFiles:N0} current-only files, and recorded "
            + $"{result.Manifest.Conflicts.Count:N0} path collisions. "
            + "Overlay settings and layouts were skipped; current settings and layouts were kept. "
            + LocalizationCatalog.TranslateLabel(GetSettingsMigrationStatus(settingsMigration))
            + " "
            + LocalizationCatalog.TranslateLabel(GetOrganicMigrationStatus(organicMigration))
            + $"Verified backups: {result.BackupDirectory}";
        await AppendProfileImportWarningsAsync(result, warnings);
    }

    private static async Task TryProfileImportStepAsync(
        string path,
        Func<Task> action,
        List<ProfileImportWarning> warnings
    )
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            warnings.Add(new ProfileImportWarning(path, exception.Message));
        }
    }

    private async Task AppendProfileImportWarningsAsync(ProfileImportResult result, List<ProfileImportWarning> warnings)
    {
        if (warnings.Count == 0)
        {
            return;
        }
        canRetryProfileRecovery = true;
        string report = Path.Combine(result.BackupDirectory, LegacyProfileImporter.RecoveryReportFileName);
        try
        {
            await File.WriteAllTextAsync(
                report,
                JsonSerializer.Serialize(
                    new
                    {
                        result.Manifest.SourceDirectory,
                        result.Manifest.Entries,
                        Warnings = warnings,
                    }
                ),
                CancellationToken.None
            );
            await LegacyProfileImporter.SaveRecoveryWarningsAsync(result, warnings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add(new ProfileImportWarning("warning report", exception.Message));
        }
        foreach (ProfileImportWarning warning in warnings)
        {
            applicationLogService?.Append($"Profile import warning: {warning.RelativePath}: {warning.Message}");
        }
        string details = string.Join(
            " | ",
            warnings.Take(10).Select(warning => $"{warning.RelativePath}: {warning.Message}")
        );
        ProfileStatusMessage = LocalizationCatalog.JoinSentences(
            ProfileStatusMessage,
            $"Recovered data was kept. Warnings ({warnings.Count:N0}): {details} Full report: {report}"
        );
    }

    private async Task PrepareForProfileImportAsync()
    {
        Func<Task>? preparingHandlers = ProfileImportPreparing;
        if (preparingHandlers is null)
        {
            return;
        }

        foreach (Func<Task> handler in preparingHandlers.GetInvocationList().Cast<Func<Task>>())
        {
            await handler();
        }
    }

    private async Task CompleteProfileImportAsync()
    {
        Func<Task>? completedHandlers = ProfileImportCompleted;
        if (completedHandlers is null)
        {
            ProfileStatusMessage = LocalizationCatalog.JoinSentences(
                ProfileStatusMessage,
                "Restart SrvSurvey to load the migrated profile."
            );
            return;
        }

        ProfileStatusMessage = LocalizationCatalog.JoinSentences(
            ProfileStatusMessage,
            "Verification complete; restarting SrvSurvey with the migrated profile..."
        );
        try
        {
            foreach (Func<Task> handler in completedHandlers.GetInvocationList().Cast<Func<Task>>())
            {
                await handler();
            }
        }
        catch (Exception exception)
        {
            ProfileStatusMessage = LocalizationCatalog.JoinSentences(
                ProfileStatusMessage,
                $"Automatic restart failed: {exception.Message} Close and reopen SrvSurvey manually; the verified import is safe."
            );
        }
    }

    private static string GetSettingsMigrationStatus(LegacyUiSettingsMigrationResult migration)
    {
        if (migration.Error is not null)
        {
            return "Player data is byte-verified, but legacy UI preferences could "
                + "not be translated; the current Avalonia settings were left "
                + $"unchanged. {migration.Error}";
        }

        return migration.Migrated
            ? $"Translated {migration.MappedPreferenceCount:N0} legacy UI preferences."
            : "No legacy UI preference translation was required.";
    }

    private static string GetOrganicMigrationStatus(LegacyOrganicProfileMigrationResult migration)
    {
        string status = migration.Migrated
            ? "Converted retired organic history without changing its source: "
                + $"{migration.MigratedProfileCount:N0} profile(s), "
                + $"{migration.MigratedBodyCount:N0} body file(s), "
                + $"{migration.MigratedScanCount:N0} scan(s), and "
                + $"{migration.MigratedOrganismCount:N0} organism(s). "
            : "No retired organic-history conversion was required. ";
        if (migration.Errors.Count > 0)
        {
            status +=
                $"Preserved {migration.Errors.Count:N0} unconverted "
                + "organic-history file(s); see Diagnostics for details. ";
        }

        return status;
    }

    private bool CanImportLegacyProfile()
    {
        return !IsDiagnosticReplay
            && !IsImportingProfile
            && Directory.Exists(LegacyProfileSourcePath)
            && !File.Exists(AppDataPaths.DataDirectory);
    }

    private string GetInitialProfileStatus()
    {
        if (IsDiagnosticReplay)
        {
            return "Profile import is unavailable during diagnostic replay.";
        }

        if (HasCompletedLegacyImport && CanRetryProfileRecovery)
        {
            return "Recovered profile data is available. The previous import reported warnings; choose a profile folder to retry recovery. "
                + $"Full report: {LegacyProfileImporter.GetRecoveryReportPath(AppDataPaths.DataDirectory)}";
        }

        if (HasCompletedLegacyImport)
        {
            return $"Profile data is available in {AppDataPaths.DataDirectory}. Further imports add missing data and keep current values; verified backups are retained.";
        }

        if (File.Exists(AppDataPaths.DataDirectory))
        {
            return $"The cross-platform profile path is occupied by a file and cannot "
                + $"be imported: {AppDataPaths.DataDirectory}";
        }

        return LegacyProfiles.Count == 0
            ? "No original profile was detected automatically. Choose a profile folder or Wine/Proton prefix manually."
            : $"Found {LegacyProfiles.Count:N0} legacy profile source(s). "
                + "Import creates checksum-verified backups, preserves current-only files, "
                + "records collisions, and activates the merged copy transactionally.";
    }

    // Constructor helper methods keep nested conditionals out of the MainWindow
    // constructor so Sonar S3776 stays at or below the complexity budget.
    private static CommunityGoalJournalHistoryReader? CreateCommunityGoalHistoryReader(
        JournalFolderResolution resolution
    ) => resolution.SelectedPath is { } journalPath ? new CommunityGoalJournalHistoryReader(journalPath) : null;

    private static JourneyJournalHistoryReader CreateJourneyHistoryReader(
        JournalFolderResolution resolution,
        string dataDirectory
    ) =>
        new(
            resolution.AvailablePaths.Count > 0
                ? resolution.AvailablePaths
                : [ResolveJournalPathOrDefault(resolution, dataDirectory)]
        );

    private static Action<string>? CreateReferenceUpdateLogger(ApplicationLogService? logService) =>
        logService is null ? null : message => logService.Append(message);

    private static string? ResolvePrimaryJournalPath(JournalFolderResolution resolution)
    {
        if (resolution.SelectedPath is not null)
        {
            return resolution.SelectedPath;
        }

        return resolution.CandidatePaths.Count > 0 ? resolution.CandidatePaths[0] : null;
    }

    private static string ResolveJournalPathOrDefault(JournalFolderResolution resolution, string dataDirectory) =>
        ResolvePrimaryJournalPath(resolution) ?? Path.Combine(dataDirectory, "journals");

    private static JournalFolderResolution ResolveJournalFolder(
        IReadOnlyList<string> savedJournalDirectories,
        string? configuredJournalDirectory,
        bool isDiagnosticReplay,
        bool allowPlatformJournalDiscovery = true
    )
    {
        if (!isDiagnosticReplay)
        {
            if (allowPlatformJournalDiscovery)
            {
                return JournalFolderLocator.ResolveCurrentWithSettings(
                    savedJournalDirectories,
                    configuredJournalDirectory
                );
            }

            bool hasOverride = !string.IsNullOrWhiteSpace(configuredJournalDirectory);
            return JournalFolderLocator.ResolveWithSettings(
                hasOverride ? [configuredJournalDirectory!] : savedJournalDirectories,
                environmentPath: null,
                userProfile: null,
                DesktopPlatform.Other,
                Directory.Exists,
                exclusiveConfiguredPath: hasOverride
            );
        }

        string? replayDirectory = configuredJournalDirectory?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(replayDirectory))
        {
            return new JournalFolderResolution(null, []);
        }

        return new JournalFolderResolution(
            Directory.Exists(replayDirectory) ? replayDirectory : null,
            [replayDirectory]
        );
    }

    private static IReadOnlyList<string> ResolveProfileJournalDirectories(
        JournalSettingsStore settingsStore,
        string? configuredJournalDirectory,
        bool isDiagnosticReplay,
        bool allowPlatformJournalDiscovery = true
    )
    {
        if (isDiagnosticReplay)
        {
            return [];
        }

        IReadOnlyList<string> savedDirectories = settingsStore.Load().Directories;
        IReadOnlyList<string> discovered = allowPlatformJournalDiscovery
            ? JournalFolderLocator
                .ResolveCurrentWithSettings(savedDirectories, commandLineOverride: null)
                .AvailablePaths
            : JournalFolderLocator
                .ResolveWithSettings(
                    savedDirectories,
                    environmentPath: null,
                    userProfile: null,
                    DesktopPlatform.Other,
                    Directory.Exists
                )
                .AvailablePaths;
        if (string.IsNullOrWhiteSpace(configuredJournalDirectory) || !Directory.Exists(configuredJournalDirectory))
        {
            return discovered;
        }

        return new[] { configuredJournalDirectory }
            .Concat(discovered)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
    }

    private static string FormatCandidatePathsDisplay(JournalFolderResolution resolution) =>
        resolution.CandidatePaths.Count == 0
            ? "No default locations are available for this platform."
            : string.Join(Environment.NewLine, resolution.CandidatePaths);

    private static string? NormalizeOptionalId(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static (bool AllowAutomatic, bool SuppressInitialOther) ResolveAutomaticCommanderSwitchMode(
        bool isDiagnosticReplay,
        MainWindowFoundationInputs foundation
    )
    {
        bool allowAutomatic = !isDiagnosticReplay && foundation.AllowAutomaticCommanderSwitch;
        return (allowAutomatic, allowAutomatic && foundation.SuppressInitialOtherCommanderSwitch);
    }

    private static LegacyProfileOptionViewModel? SelectInitialLegacyProfile(
        IReadOnlyList<LegacyProfileOptionViewModel> profiles
    ) => profiles.Count > 0 ? profiles[0] : null;

    private static string BuildJournalReadyStatus(bool isFound, string? targetFrontierId)
    {
        if (!isFound)
        {
            return $"Journal folder not found. Set {JournalFolderLocator.EnvironmentVariableName} "
                + "or start with --journal-directory <path>.";
        }

        return targetFrontierId is null
            ? "Ready to read the newest Journal.*.log file."
            : $"Ready to read journals for {targetFrontierId}.";
    }

    private static JournalDirectoryMonitor? CreateJournalMonitor(
        JournalFolderResolution resolution,
        string? targetFrontierId,
        JournalSwitchResume? switchResume
    ) =>
        resolution.AvailablePaths.Count == 0
            ? null
            : new JournalDirectoryMonitor(resolution.AvailablePaths, targetFrontierId, switchResume);

    private static (HttpClient? Client, VisitedStarsCacheViewModel Cache) CreateVisitedStarsCache(
        AppDataPaths appDataPaths,
        IReadOnlyList<string> journalDirectories,
        HttpClient? externalNetworkClient,
        IEliteGameProcessDetector processDetector,
        bool externalEffectsAllowed
    )
    {
        Func<bool> isGameRunning = externalEffectsAllowed ? processDetector.IsRunning : static () => false;
        Func<string, string?> targetResolver = externalEffectsAllowed
            ? VisitedStarsCacheTargetLocator.ResolveCurrent
            : static _ => null;
        HttpClient client = externalNetworkClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        var cache = new VisitedStarsCacheViewModel(
            new CommanderProfileCatalog(appDataPaths.DataDirectory, journalDirectories),
            new VisitedStarsCacheService(
                client,
                Path.Combine(appDataPaths.CacheDirectory, "star-cache"),
                isGameRunning
            ),
            targetResolver,
            isGameRunning,
            externalEffectsAllowed
        );
        return (externalNetworkClient is null ? client : null, cache);
    }

    private void SelectTheme(ThemeOptionViewModel option)
    {
        try
        {
            themeService?.Select(option.Definition.Key);
            selectedTheme = option;
            ThemeStatusMessage = string.Empty;
            OnPropertyChanged(nameof(SelectedThemeName));
            OnPropertyChanged(nameof(IsMonochromeTheme));
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ThemeStatusMessage = $"The theme changed for this session but could not be saved: " + exception.Message;
        }
    }

    /// <summary>Projects the latest commander session into workspace state and starts eligible daily activity refreshes.</summary>
    private void ApplySnapshot(JournalSnapshot snapshot)
    {
        ActiveUsers.SessionLoaded(!string.IsNullOrWhiteSpace(snapshot.FrontierId));
        CommanderInstances.UpdateCurrent(snapshot.FrontierId, snapshot.CommanderName);
        VisitedStarsCache.UpdateContext(snapshot.FrontierId, snapshot.CommanderName, snapshot.SystemName);
        CommanderName = Display(snapshot.CommanderName);
        FrontierId = Display(snapshot.FrontierId);
        GameDescription = string.Join(
            " ",
            new[]
            {
                snapshot.GameVersion,
                snapshot.GameBuild is null ? null : $"({snapshot.GameBuild})",
                snapshot.IsOdyssey switch
                {
                    true => "Odyssey",
                    false => "Horizons",
                    null => null,
                },
            }.Where(value => !string.IsNullOrWhiteSpace(value))
        );
        if (string.IsNullOrWhiteSpace(GameDescription))
        {
            GameDescription = Unavailable;
        }

        GameMode = Display(snapshot.GameMode);
        SystemDescription = snapshot.SystemAddress is null
            ? Display(snapshot.SystemName)
            : $"{Display(snapshot.SystemName)} ({snapshot.SystemAddress})";
        OverviewSystemName = Display(snapshot.SystemName);
        OverviewSystemAddress = snapshot.SystemAddress is > 0 ? snapshot.SystemAddress : null;
        BodyName = Display(snapshot.BodyName);
        SessionState = snapshot.IsShutdown ? "Session closed" : "Session active";

        string malformedSuffix =
            snapshot.MalformedLineCount == 0
                ? string.Empty
                : $"; ignored {snapshot.MalformedLineCount} malformed/partial line(s)";
        StatusMessage =
            $"Loaded {snapshot.ValidLineCount} events from "
            + $"{Path.GetFileName(snapshot.SourcePath)}; "
            + $"{snapshot.RecognizedEventCount} bootstrap events recognized"
            + LocalizationCatalog.TranslateLabel(malformedSuffix)
            + ".";
    }

    private void AcquireStartupCommanderClaim(CommanderClaimLease? inheritedClaim, string? claimFrontierId)
    {
        if (
            inheritedClaim is not null
            && string.Equals(inheritedClaim.FrontierId, claimFrontierId, StringComparison.OrdinalIgnoreCase)
        )
        {
            commanderClaims.Adopt(inheritedClaim);
            return;
        }

        inheritedClaim?.Dispose();
        if (!IsDiagnosticReplay && claimFrontierId is not null && !commanderClaims.Claim(claimFrontierId))
        {
            throw new InvalidOperationException(
                string.Concat("Another SrvSurvey instance is already open", " (", claimFrontierId, ").")
            );
        }
    }

    private static JournalBaselineSnapshot? ResolveInitialJournalBaseline(
        JournalBaselineSnapshot? inheritedBaseline,
        IReadOnlyList<string> availablePaths
    ) => inheritedBaseline ?? (availablePaths.Count > 0 ? JournalBaselineSnapshot.Capture(availablePaths) : null);

    /// <summary>Keeps each journal poll and its asynchronous projection together so event-time maps remain valid.</summary>
    private async Task<bool> PollAndApplyMonitorUpdateAsync(
        bool isManualRefresh,
        CancellationToken cancellationToken,
        JournalDirectoryChangeSignal? changeSignal = null
    )
    {
        lock (journalUpdateLifetime)
        {
            if (disposed || Volatile.Read(ref automaticCommanderSwitchRequested))
            {
                return false;
            }
            journalUpdateUsers++;
        }
        string? automaticSwitchTarget = null;
        bool hadActivity = false;
        try
        {
            await journalUpdateGate.WaitAsync(cancellationToken);
            try
            {
                (automaticSwitchTarget, hadActivity) = await PollLockedMonitorUpdateAsync(
                    isManualRefresh,
                    changeSignal,
                    cancellationToken
                );
            }
            finally
            {
                journalUpdateGate.Release();
            }
        }
        finally
        {
            lock (journalUpdateLifetime)
            {
                journalUpdateUsers--;
                if (journalUpdateUsers == 0)
                {
                    journalUpdatesDrained?.TrySetResult();
                }
            }
        }

        if (automaticSwitchTarget is not null)
        {
            AutomaticCommanderSwitchRequested?.Invoke(automaticSwitchTarget);
        }

        return hadActivity;
    }

    private async Task<(string? AutomaticSwitchTarget, bool HadActivity)> PollLockedMonitorUpdateAsync(
        bool isManualRefresh,
        JournalDirectoryChangeSignal? changeSignal,
        CancellationToken cancellationToken
    )
    {
        if (Volatile.Read(ref disposed) || Volatile.Read(ref automaticCommanderSwitchRequested))
        {
            return (null, false);
        }

        JournalMonitorUpdate update = await journalMonitor!.PollAsync(changeSignal, cancellationToken);
        bool hadActivity = update.HasChanges || update.HasPendingLiveTail;
        if (TryHandleUnboundJournalOwnership(update, out string? unboundSwitchTarget))
        {
            return (unboundSwitchTarget, hadActivity);
        }

        bool retryExploration = explorationSavePending;
        bool retryExobiology = exobiologySavePending;
        bool unboundCancelled = await ApplyPendingUnboundUpdatesAsync(isManualRefresh, cancellationToken);
        await ApplyAndPersistMonitorUpdateAsync(
            update,
            isManualRefresh,
            retryExploration,
            retryExobiology,
            unboundCancelled,
            cancellationToken
        );
        int remainingCatchUpPolls = 32;
        while (
            update.HasPendingLiveTail
            && update.Errors.Count == 0
            && remainingCatchUpPolls-- > 0
            && !Volatile.Read(ref disposed)
            && !Volatile.Read(ref automaticCommanderSwitchRequested)
        )
        {
            retryExploration = explorationSavePending;
            retryExobiology = exobiologySavePending;
            update = await journalMonitor.PollAsync(cancellationToken);
            hadActivity = hadActivity || update.HasChanges || update.HasPendingLiveTail;
            await ApplyAndPersistMonitorUpdateAsync(
                update,
                isManualRefresh,
                retryExploration,
                retryExobiology,
                priorDrainedCancellation: false,
                cancellationToken
            );
        }

        string? switchTarget = update.HasPendingLiveTail ? null : EvaluateAutomaticCommanderSwitch(update);
        return (switchTarget, hadActivity || unboundCancelled || explorationSavePending || exobiologySavePending);
    }

    /// <summary>Requires exclusive commander ownership before an unbound runtime projects commander-scoped journal writes.</summary>
    private bool TryHandleUnboundJournalOwnership(JournalMonitorUpdate update, out string? switchTarget)
    {
        switchTarget = null;
        if (
            IsDiagnosticReplay
            || CommanderSettingsProfile.NormalizeFrontierId(AppDataPaths.SettingsFrontierId ?? TargetFrontierId)
                is not null
        )
        {
            return false;
        }

        string? batchFrontierId = ResolveUnboundBatchFrontierId(update);
        if (batchFrontierId is null)
        {
            if (
                blockedUnboundJournalPath is not null
                && update.JournalPath is not null
                && !JournalPathsEqual(update.JournalPath, blockedUnboundJournalPath)
            )
            {
                ClearBlockedUnboundState();
            }

            return false;
        }

        if (AllowAutomaticCommanderSwitch && AutomaticCommanderSwitchRequested is not null)
        {
            switchTarget = EvaluateAutomaticCommanderSwitch(update, batchFrontierId);
            if (switchTarget is not null)
            {
                ClearBlockedUnboundState();
            }
            else
            {
                blockedUnboundJournalPath = update.JournalPath;
                blockedUnboundFrontierId = batchFrontierId;
            }

            return true;
        }

        if (!commanderClaims.Claim(batchFrontierId))
        {
            RetainBlockedUnboundUpdate(update, batchFrontierId);
            return true;
        }

        if (
            blockedUnboundFrontierId is not null
            && !string.Equals(blockedUnboundFrontierId, batchFrontierId, StringComparison.OrdinalIgnoreCase)
        )
        {
            blockedUnboundUpdates.Clear();
        }

        blockedUnboundJournalPath = null;
        blockedUnboundFrontierId = null;
        return false;
    }

    private string? ResolveUnboundBatchFrontierId(JournalMonitorUpdate update)
    {
        string? declared = CommanderSettingsProfile.NormalizeFrontierId(
            JournalCommanderEvents.ReadFinalIdentity(update.JournalEvents, null, null).FrontierId
        );
        if (declared is not null)
        {
            return declared;
        }

        string? observed = CommanderSettingsProfile.NormalizeFrontierId(update.NewestIdentifiedJournal?.FrontierId);
        if (observed is not null)
        {
            return observed;
        }

        return
            update.JournalPath is not null
            && blockedUnboundJournalPath is not null
            && JournalPathsEqual(update.JournalPath, blockedUnboundJournalPath)
            ? blockedUnboundFrontierId
            : null;
    }

    private void RetainBlockedUnboundUpdate(JournalMonitorUpdate update, string frontierId)
    {
        if (
            !JournalPathsEqual(update.JournalPath, blockedUnboundJournalPath)
            || !string.Equals(blockedUnboundFrontierId, frontierId, StringComparison.OrdinalIgnoreCase)
        )
        {
            blockedUnboundUpdates.Clear();
        }

        blockedUnboundJournalPath = update.JournalPath;
        blockedUnboundFrontierId = frontierId;
        if (update.HasChanges)
        {
            blockedUnboundUpdates.Add(update);
        }
    }

    private void ClearBlockedUnboundState()
    {
        blockedUnboundUpdates.Clear();
        blockedUnboundJournalPath = null;
        blockedUnboundFrontierId = null;
    }

    private async Task<bool> ApplyPendingUnboundUpdatesAsync(bool isManualRefresh, CancellationToken cancellationToken)
    {
        if (blockedUnboundUpdates.Count == 0)
        {
            return false;
        }

        JournalMonitorUpdate[] pending = blockedUnboundUpdates.ToArray();
        blockedUnboundUpdates.Clear();
        bool cancelledAfterDrain = false;
        foreach (JournalMonitorUpdate pendingUpdate in pending)
        {
            if (Volatile.Read(ref disposed) || Volatile.Read(ref automaticCommanderSwitchRequested))
            {
                return cancelledAfterDrain;
            }

            try
            {
                await ApplyMonitorUpdateAsync(pendingUpdate, isManualRefresh, cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested && (pendingUpdate.HasChanges || isManualRefresh))
            {
                cancelledAfterDrain = true;
            }
        }

        return cancelledAfterDrain;
    }

    private async Task ApplyAndPersistMonitorUpdateAsync(
        JournalMonitorUpdate update,
        bool isManualRefresh,
        bool retryExploration,
        bool retryExobiology,
        bool priorDrainedCancellation,
        CancellationToken cancellationToken
    )
    {
        bool cancelledAfterDrain = priorDrainedCancellation;
        if (update.HasChanges || isManualRefresh)
        {
            try
            {
                await ApplyMonitorUpdateAsync(update, isManualRefresh, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelledAfterDrain = true;
            }
        }
        else if (!cancelledAfterDrain)
        {
            await ApplyMonitorUpdateAsync(update, isManualRefresh, cancellationToken);
        }

        await RetryPendingProfileSavesAsync(retryExploration, retryExobiology);
        PersistConfirmedJournalCheckpoint();
        if (cancelledAfterDrain)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static bool JournalPathsEqual(string? first, string? second) =>
        first is not null
        && second is not null
        && string.Equals(
            first,
            second,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
        );

    private async Task RetryPendingProfileSavesAsync(bool retryExploration, bool retryExobiology)
    {
        if (IsDiagnosticReplay || !activeCommanderProfileReady || activeProfileFrontierId is null)
        {
            return;
        }

        if (retryExploration && explorationSavePending)
        {
            await SaveExplorationAsync(explorationState.CreateSnapshot());
        }

        if (retryExobiology && exobiologySavePending)
        {
            await SaveExobiologyAsync(exobiologyState.CreateSnapshot());
        }
    }

    private void PersistConfirmedJournalCheckpoint()
    {
        if (
            IsDiagnosticReplay
            || explorationSavePending
            || exobiologySavePending
            || !activeCommanderProfileReady
            || CommanderSettingsProfile.NormalizeFrontierId(activeProfileFrontierId) is not { } confirmedFrontierId
            || !string.Equals(
                CommanderSettingsProfile.NormalizeFrontierId(journalState.FrontierId),
                confirmedFrontierId,
                StringComparison.OrdinalIgnoreCase
            )
            || journalMonitor?.CurrentCheckpoint is not { ByteOffset: > 0 } checkpoint
        )
        {
            return;
        }

        confirmedJournalCheckpoint = checkpoint;
        if (
            checkpoint != lastPersistedJournalCheckpoint
            && CommanderJournalCheckpointStore.TrySave(AppDataPaths.CacheDirectory, confirmedFrontierId, checkpoint)
        )
        {
            lastPersistedJournalCheckpoint = checkpoint;
        }
    }

    /// <summary>Returns true when Automatic mode is currently allowed to switch commanders without disrupting active work.</summary>
    internal bool CanProceedWithAutomaticCommanderSwitch() =>
        AllowAutomaticCommanderSwitch
        && !IsDiagnosticReplay
        && !IsImportingProfile
        && !ProfileSync.IsBusy
        && !ReleaseUpdates.IsInstalling
        && !ApplicationUpdateBootstrap.HasPendingStartupUpdateAction
        && !explorationSavePending
        && !exobiologySavePending
        && !HasUnsavedWorkspaceEdits();

    /// <summary>Releases any reserved switch lease and resumes polling when a queued automatic switch is declined.</summary>
    internal void CancelAutomaticCommanderSwitch()
    {
        commanderClaims.DetachReservedLease()?.Dispose();
        Volatile.Write(ref automaticCommanderSwitchRequested, false);
    }

    /// <summary>Detects an active commander switch in Automatic mode while protecting concurrent multi-commander sessions.</summary>
    private string? EvaluateAutomaticCommanderSwitch(
        JournalMonitorUpdate update,
        string? fallbackUnboundFrontierId = null
    )
    {
        if (
            !CanProceedWithAutomaticCommanderSwitch()
            || automaticCommanderSwitchRequested
            || AutomaticCommanderSwitchRequested is null
        )
        {
            return null;
        }

        string? currentFrontierId = CommanderSettingsProfile.NormalizeFrontierId(
            AppDataPaths.SettingsFrontierId ?? TargetFrontierId
        );
        string? candidateFrontierId = ResolveAutomaticSwitchCandidate(
            update,
            currentFrontierId,
            fallbackUnboundFrontierId
        );
        if (candidateFrontierId is null)
        {
            return null;
        }

        CommanderInstances.RefreshGameWindowCount();
        bool concurrentClients = HasConcurrentOrUnverifiedGameClients();
        bool claimedByOther = commanderClaims.IsClaimedByOtherInstance(candidateFrontierId);
        if (concurrentClients || claimedByOther || !commanderClaims.TryReserve(candidateFrontierId))
        {
            suppressedConflictOtherCommanderJournal = update.NewestIdentifiedJournal;
            return null;
        }

        Volatile.Write(ref automaticCommanderSwitchRequested, true);
        applicationLogService?.Append(
            $"Automatic commander switch: detected active journal for {candidateFrontierId} "
                + $"(current: {currentFrontierId ?? "none"})."
        );
        return candidateFrontierId;
    }

    private bool HasUnsavedWorkspaceEdits() =>
        OverlayInteraction.IsEditing
        || OverlayInteraction.HasPendingLivePositions
        || VrOverlay.IsAdjusting
        || Journey.IsDirty
        || SystemNotes.IsDirty
        || OverlayLayout.IsDirty
        || OverlayTheme.IsDirty
        || HasUnsavedRouteEdits(Route, RouteManager)
        || HasUnsavedRouteEdits(FleetCarrierRoute, FleetCarrierRouteManager)
        || HasUnsavedRouteEdits(SquadronCarrierRoute, SquadronCarrierRouteManager)
        || HumanSite.TemplateAuthor.HasPendingBuilding
        || Colonization.HasUnsavedProjectVisibility
        || Colonization.EditingProjectLinks
        || Colonization.SystemEditor.HasLocalChanges
        || Colonization.Nexus.HasActiveEditorWork
        || Colonization.HasActiveCarrierManifestWork
        || DiscordCarrierAnnouncements.HasChanges
        || Bookmarks.HasUnsavedChanges;

    private static bool HasUnsavedRouteEdits(RouteWorkspaceViewModel route, RouteManagerViewModel manager) =>
        route.HasDefinitionChanges
        || route.HasNotesChanges
        || route.HasPendingNotesDraft
        || manager.HasPendingDialogDraft;

    private bool HasConcurrentOrUnverifiedGameClients()
    {
        if (CommanderInstances.HasMultipleGameWindows)
        {
            return true;
        }

        int? runningGameProcesses = eliteGameProcessDetector.TryGetRunningProcessCount();
        if (runningGameProcesses is > 1)
        {
            return true;
        }

        return !CommanderInstances.IsGameWindowEnumerationAvailable && runningGameProcesses is null;
    }

    /// <summary>Resolves a different commander's newly active journal while preserving retained-restart baselines.</summary>
    private string? ResolveAutomaticSwitchCandidate(
        JournalMonitorUpdate update,
        string? currentFrontierId,
        string? fallbackUnboundFrontierId = null
    )
    {
        ObservedJournalIdentity? observed = update.NewestIdentifiedJournal;
        if (observed is null)
        {
            initialAutomaticSwitchBaselineCaptured = true;
            suppressedConflictOtherCommanderJournal = null;
            return currentFrontierId is null
                ? fallbackUnboundFrontierId ?? CommanderSettingsProfile.NormalizeFrontierId(journalState.FrontierId)
                : null;
        }

        string? normalizedObserved = CommanderSettingsProfile.NormalizeFrontierId(observed.FrontierId);
        if (
            normalizedObserved is null
            || string.Equals(normalizedObserved, currentFrontierId, StringComparison.OrdinalIgnoreCase)
        )
        {
            initialAutomaticSwitchBaselineCaptured = true;
            suppressedStartupOtherCommanderJournal = null;
            suppressedConflictOtherCommanderJournal = null;
            return null;
        }

        if (observed.IsShutdown)
        {
            initialAutomaticSwitchBaselineCaptured = true;
            return null;
        }

        if (suppressInitialOtherCommanderSwitch && !initialAutomaticSwitchBaselineCaptured)
        {
            suppressedStartupOtherCommanderJournal = observed;
            initialAutomaticSwitchBaselineCaptured = true;
            return null;
        }

        return observed == suppressedStartupOtherCommanderJournal || observed == suppressedConflictOtherCommanderJournal
            ? null
            : normalizedObserved;
    }

    /// <summary>Hands off the shared profile-sync service before an in-process commander switch tears down this workspace.</summary>
    internal SrvSurvey.Desktop.ProfileSync.ProfileSyncService DetachProfileSyncService()
    {
        profileSyncDetached = true;
        return ProfileSync.DetachService();
    }

    /// <summary>Hands off the reserved commander claim lease before an in-process commander switch tears down this workspace.</summary>
    internal CommanderClaimLease? DetachReservedCommanderClaim(string? expectedFrontierId = null) =>
        commanderClaims.DetachReservedLease(expectedFrontierId);

    /// <summary>Returns the last journal file and byte offset whose commander profile persistence succeeded.</summary>
    internal JournalCheckpoint? CurrentJournalCheckpoint => confirmedJournalCheckpoint;

    /// <summary>Returns the process-wide journal baseline separating historical files from newly created sessions.</summary>
    internal JournalBaselineSnapshot? CurrentJournalBaseline => journalBaseline;

    /// <summary>Returns the commander identity actually projected in this workspace, falling back to configured startup targets.</summary>
    internal string? ProjectedFrontierId =>
        CommanderSettingsProfile.NormalizeFrontierId(
            activeProfileFrontierId ?? journalState.FrontierId ?? TargetFrontierId ?? AppDataPaths.SettingsFrontierId
        );

    /// <summary>Projects monitor updates and services retained Raven work even when the journal poll is idle.</summary>
    internal Task ApplyMonitorUpdateAsync(
        JournalMonitorUpdate update,
        bool isManualRefresh,
        CancellationToken cancellationToken = default
    ) => journalProjections.ApplyAsync(new JournalProjectionContext(update, isManualRefresh, cancellationToken));

    private void ApplyMonitorStatusMessages(JournalMonitorUpdate update, bool isManualRefresh)
    {
        if (update.JournalEvents.Count > 0)
        {
            ApplySnapshot(journalState.CreateSnapshot(update.JournalPath));
        }
        else if (isManualRefresh)
        {
            StatusMessage = update.JournalPath is null
                ? $"No Journal.*.log files were found in {JournalFolderPath}."
                : $"Monitoring {Path.GetFileName(update.JournalPath)}; no new events.";
        }

        if (update.Status is not null)
        {
            ApplyStatus(update.Status);
        }

        if (update.Errors.Count > 0)
        {
            StatusMessage = string.Join(Environment.NewLine, update.Errors);
        }
        else if (update.StatusReadErrorRecovered && update.JournalEvents.Count == 0 && !isManualRefresh)
        {
            if (journalState.IsShutdown)
            {
                StatusMessage = "Elite session closed normally; waiting for the next journal session.";
            }
            else if (update.JournalPath is null)
            {
                StatusMessage = "Status.json is readable again.";
            }
            else
            {
                StatusMessage =
                    $"Status.json is readable again; monitoring " + $"{Path.GetFileName(update.JournalPath)}.";
            }
        }

        if (
            update.JournalEvents.Count > 0
            || update.Status is not null
            || update.NavRoute is not null
            || update.Cargo is not null
            || update.ShipLocker is not null
            || update.Market is not null
            || update.Errors.Count > 0
            || update.StatusReadErrorRecovered
            || isManualRefresh
        )
        {
            LastUpdated = $"Last update: {DateTimeOffset.Now:G}";
        }
    }

    private async Task RefreshSystemSurveyCommanderCodexAsync(bool forceRefresh)
    {
        string? resolvedFrontierId = activeProfileFrontierId ?? journalState.FrontierId;
        string? resolvedCommanderName = activeProfileCommanderName ?? journalState.CommanderName;
        long? systemAddress = journalState.SystemAddress;
        int? regionId = journalState.StarPosition is { } position ? GalacticRegionMap.Find(position)?.Id : null;
        if (string.IsNullOrWhiteSpace(resolvedFrontierId) || systemAddress is null)
        {
            surveyCodexFrontierId = null;
            surveyCodexRegionId = null;
            surveyCodexSystemAddress = null;
            SystemSurvey.UpdateCommanderCodexContext(null, null);
            return;
        }

        if (
            !forceRefresh
            && string.Equals(surveyCodexFrontierId, resolvedFrontierId, StringComparison.OrdinalIgnoreCase)
            && surveyCodexRegionId == regionId
            && surveyCodexSystemAddress == systemAddress
        )
        {
            return;
        }

        CommanderCodexLoadResult global = await commanderCodexStore.LoadAsync(
            resolvedFrontierId,
            resolvedCommanderName,
            cancellationToken: CancellationToken.None
        );
        CommanderCodexLoadResult? regional = regionId is > 0
            ? await commanderCodexStore.LoadAsync(
                resolvedFrontierId,
                resolvedCommanderName,
                regionId.Value,
                CancellationToken.None
            )
            : null;
        surveyCodexFrontierId = resolvedFrontierId;
        surveyCodexRegionId = regionId;
        surveyCodexSystemAddress = systemAddress;
        SystemSurvey.UpdateCommanderCodexContext(global.Data, regional?.Data, regionId);

        string[] warnings = global.Warnings.Concat(regional?.Warnings ?? []).ToArray();
        if (warnings.Length > 0)
        {
            CommanderCodexStatusMessage = string.Join(Environment.NewLine, warnings);
        }
    }

    private async Task<QuestRuntimeUpdateResult> ReplayQuestJournalEventAsync(JournalEventEnvelope journalEvent)
    {
        if (folderResolution.SelectedPath is null)
        {
            throw new InvalidOperationException("A journal folder is required to replay quest events.");
        }

        bool enabled = questSettingsStore.LoadEnabled();
        if (!enabled)
        {
            throw new InvalidOperationException("Quests must be enabled before replaying an event.");
        }

        QuestRuntimeUpdateResult result = await questRuntimeCoordinator.ReplayEventAsync(
            folderResolution.SelectedPath,
            journalEvent,
            allowCargoFile: !IsSharedCargoSuppressed,
            cancellationToken: CancellationToken.None
        );
        QuestWorkspace.ApplyRuntimeResult(result, enabled);
        UpdateQuestOverlayPresentation(result.Quests, enabled);
        OnPropertyChanged(nameof(Quests));
        OnPropertyChanged(nameof(QuestUnreadMessageCount));
        QuestStatusMessage =
            result.Warnings.Count > 0
                ? string.Join(Environment.NewLine, result.Warnings)
                : (result.Quests.Count == 0) switch
                {
                    true => "No active quests received the replayed event.",
                    false => $"Replayed {journalEvent.EventName}; "
                        + $"{result.Quests.Count:N0} active quest(s), "
                        + $"{QuestUnreadMessageCount:N0} unread message(s).",
                };
        return result;
    }

    /// <summary>Switches Commander services and restores saved state while retaining exploration bootstrap provenance.</summary>
    private async Task<bool> EnsureCommanderProfileAsync()
    {
        if (string.IsNullOrWhiteSpace(journalState.FrontierId))
        {
            return false;
        }

        bool isOdyssey = journalState.IsLegacy != true;
        if (
            string.Equals(activeProfileFrontierId, journalState.FrontierId, StringComparison.OrdinalIgnoreCase)
            && activeProfileIsOdyssey == isOdyssey
            && activeCommanderProfileReady
        )
        {
            activeProfileCommanderName = journalState.CommanderName ?? activeProfileCommanderName;
            return projectionState.ProfileRestoredFromDisk;
        }

        CommanderProfileLoadResult result = await commanderProfileStore.LoadAsync(
            journalState.FrontierId,
            isOdyssey,
            CancellationToken.None
        );
        projectionState.ProfileRestoredFromDisk = result.Data is not null && result.Exists;
        projectionState.ProfileHasExplorationTotals = result.HasExplorationTotals;
        loadedSystemHistoryKey = null;
        loadedSystemBodyDataKey = null;
        ResetSystemBodyDataRetryContext();
        CancelSystemBodyDataRequest();
        if (!string.Equals(activeProfileFrontierId, journalState.FrontierId, StringComparison.OrdinalIgnoreCase))
        {
            explorationSavePending = false;
            exobiologySavePending = false;
            confirmedJournalCheckpoint = null;
            lastPersistedJournalCheckpoint = null;
        }

        activeProfileFrontierId = journalState.FrontierId;
        activeProfileCommanderName = journalState.CommanderName ?? result.Data?.CommanderName;
        activeProfileIsOdyssey = isOdyssey;
        activeCommanderProfileReady = result.Data is not null;
        resetExplorationCommand.Refresh();
        resetExplorationOdometerCommand.Refresh();
        resetExplorationValueCommand.Refresh();
        SetPendingExplorationReset(null);
        IsResetExobiologyPending = false;
        resetExobiologyCommand.Refresh();
        clearSurfaceTrackersCommand.Refresh();

        if (result.Data is null)
        {
            ExplorationHistory.SetCommander(null, null, isOdyssey, false);
            explorationState.Reset();
            UpdateExplorationDisplay(ExplorationSnapshot.Empty);
            exobiologyState.Reset();
            UpdateExobiologyDisplay(ExobiologySnapshot.Empty);
            await boxelSurveyStats.SwitchCommanderAsync(journalState.FrontierId, CancellationToken.None);
            projectionState.ProfileRavenApiKey = null;
            Inara.SetCommanderProfile(null, journalState.CommanderName, isOdyssey, inaraApiKey: null);
            FrontierProfile.SetInaraApiKey(null);
            Edsm.SetCommanderProfile(null, journalState.CommanderName, isOdyssey, savedApiKey: null);
            SurfaceSurvey.Reset();
            Combat.LoadProfile(null, null, isOdyssey, CombatSnapshot.Empty);
            Colonization.SetCommanderProfile(null, isOdyssey, apiKey: null);
            ExplorationStatusMessage = result.Error ?? CommanderProfileLoadFailedMessage;
            ExobiologyStatusMessage = result.Error ?? CommanderProfileLoadFailedMessage;
            Search.SetProfileError(result.Error ?? CommanderProfileLoadFailedMessage);
            await BoxelSearch.SetProfileErrorAsync(result.Error ?? CommanderProfileLoadFailedMessage);
            Guardian.SetProfileError(result.Error ?? CommanderProfileLoadFailedMessage);
            RamTah.SetProfileError(result.Error ?? CommanderProfileLoadFailedMessage);
            return false;
        }

        projectionState.ProfileRavenApiKey = result.Data.RavenColonialApiKey;
        Inara.SetCommanderProfile(
            result.Data.FrontierId,
            activeProfileCommanderName,
            result.Data.IsOdyssey,
            result.Data.InaraApiKey
        );
        FrontierProfile.SetInaraApiKey(result.Data.InaraApiKey);
        Edsm.SetCommanderProfile(
            result.Data.FrontierId,
            activeProfileCommanderName,
            result.Data.IsOdyssey,
            result.Data.EdsmApiKey
        );
        Colonization.SetCommanderProfile(
            result.Data.FrontierId,
            result.Data.IsOdyssey,
            result.Data.RavenColonialApiKey
        );

        explorationState.Reset(result.Data.Exploration);
        ExplorationHistory.SetCommander(
            result.Data.FrontierId,
            activeProfileCommanderName,
            result.Data.IsOdyssey,
            result.Data.AutoResetExplorationValue,
            result.Data.ExplorationSurveyStart
        );
        exobiologyState.Reset(result.Data.Exobiology);
        SurfaceSurvey.Reset(result.Data.Exobiology);
        Combat.LoadProfile(
            result.Data.FrontierId,
            activeProfileCommanderName,
            result.Data.IsOdyssey,
            result.Data.Combat
        );
        Search.LoadProfile(
            result.Data.FrontierId,
            activeProfileCommanderName,
            result.Data.IsOdyssey,
            result.Data.SphereLimit
        );
        await BoxelSearch.LoadProfileAsync(
            result.Data.FrontierId,
            activeProfileCommanderName,
            result.Data.IsOdyssey,
            result.Data.BoxelSearch
        );
        await BoxelSearch.UpdateCurrentSystemAsync(
            journalState.SystemName,
            journalState.StarPosition,
            journalState.SystemAddress
        );
        await boxelSurveyStats.SwitchCommanderAsync(result.Data.FrontierId, CancellationToken.None);
        await Guardian.LoadProfileAsync(result.Data.FrontierId, result.Data.IsOdyssey, CancellationToken.None);
        RamTah.LoadProfile(
            result.Data.FrontierId,
            activeProfileCommanderName,
            result.Data.IsOdyssey,
            result.Data.RamTah
        );
        UpdateExplorationDisplay(result.Data.Exploration);
        UpdateExobiologyDisplay(result.Data.Exobiology);
        ExplorationStatusMessage = result.Exists
            ? $"Loaded compatible totals from {Path.GetFileName(result.Path)}."
            : $"No existing profile was found; session totals will be saved to " + Path.GetFileName(result.Path) + ".";
        ExobiologyStatusMessage = result.Exists
            ? $"Loaded legacy-compatible organic scan state from " + Path.GetFileName(result.Path) + "."
            : $"No existing profile was found; organic scan state will be saved to "
                + Path.GetFileName(result.Path)
                + ".";
        return result.Exists;
    }

    private async Task SaveExplorationAsync(ExplorationSnapshot snapshot)
    {
        if (activeProfileFrontierId is null || !activeCommanderProfileReady)
        {
            return;
        }

        try
        {
            await commanderProfileStore.SaveExplorationAsync(
                activeProfileFrontierId,
                activeProfileCommanderName,
                activeProfileIsOdyssey,
                snapshot,
                CancellationToken.None
            );
            explorationSavePending = false;
            ExplorationStatusMessage =
                $"Totals saved to "
                + Path.GetFileName(
                    commanderProfileStore.GetProfilePath(activeProfileFrontierId, activeProfileIsOdyssey)
                )
                + ".";
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            explorationSavePending = true;
            ExplorationStatusMessage = "Totals changed for this session but could not be saved: " + exception.Message;
        }
    }

    private void UpdateExplorationDisplay(ExplorationSnapshot snapshot)
    {
        long estimatedValue = ExplorationHistory.AutomaticEstimatedValue ?? snapshot.EstimatedRewards;
        EstimatedExplorationValue = $"{estimatedValue:N0} CR";
        ExplorationJumps = snapshot.JumpCount.ToString("N0", CultureInfo.CurrentCulture);
        ExplorationDistance = $"{snapshot.DistanceTravelled:N1} ly";
        ExplorationBodies =
            $"Scanned: {snapshot.ScanCount:N0}, "
            + $"DSS: {snapshot.DetailedSurfaceScanCount:N0}, "
            + $"Landed: {snapshot.LandedBodyCount:N0}";
    }

    private async Task SaveExobiologyAsync(ExobiologySnapshot snapshot)
    {
        if (activeProfileFrontierId is null || !activeCommanderProfileReady)
        {
            return;
        }

        try
        {
            await commanderProfileStore.SaveExobiologyAsync(
                activeProfileFrontierId,
                activeProfileCommanderName,
                activeProfileIsOdyssey,
                snapshot,
                CancellationToken.None
            );
            exobiologySavePending = false;
            ExobiologyStatusMessage =
                $"Organic scan state saved to "
                + Path.GetFileName(
                    commanderProfileStore.GetProfilePath(activeProfileFrontierId, activeProfileIsOdyssey)
                )
                + ".";
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            exobiologySavePending = true;
            ExobiologyStatusMessage =
                "Organic scan state changed for this session but could not be saved: " + exception.Message;
        }
    }

    private void UpdateExobiologyDisplay(ExobiologySnapshot snapshot)
    {
        UnclaimedBioRewards = $"{snapshot.OrganicRewards:N0} CR";
        UnclaimedBioScans =
            snapshot.ScannedBioEntryIds.Count == 1 ? "1 organism" : $"{snapshot.ScannedBioEntryIds.Count:N0} organisms";
        BioSampleSnapshot? activeSample = snapshot.ScanTwo ?? snapshot.ScanOne;
        ActiveOrganicSpecies = activeSample is null
            ? Unavailable
            : exobiologyState.ActiveSpeciesDisplayName ?? activeSample.Species;
        if (activeSample is null)
        {
            OrganicSampleRange = Unavailable;
        }
        else if (exobiologyState.NearestActiveSampleDistance is not { } distance)
        {
            OrganicSampleRange = $"{activeSample.Radius:N0} m minimum separation";
        }
        else if (exobiologyState.RemainingSampleDistance > 0)
        {
            OrganicSampleRange =
                $"{distance:N0} m from nearest sample · {exobiologyState.RemainingSampleDistance:N0} m remaining";
        }
        else
        {
            OrganicSampleRange = $"{distance:N0} m from nearest sample · clear to sample";
        }
        if (snapshot.ScanOne is null)
        {
            OrganicScanProgress = "Ready for sample 1 of 3";
        }
        else if (snapshot.ScanTwo is null)
        {
            OrganicScanProgress = "Sample 1 of 3 recorded";
        }
        else
        {
            OrganicScanProgress = "Samples 1 and 2 of 3 recorded";
        }
        BioFirstFootfall = exobiologyState.CurrentBodyFirstFootfall switch
        {
            true => "Confirmed; 5x reward applies",
            false => "Not first footfall",
            null => "Unknown for current body",
        };
        IsCurrentBodyFirstFootfall = exobiologyState.CurrentBodyFirstFootfall == true;
        CanToggleCurrentBodyFirstFootfall =
            exobiologyState.CurrentBodySystemAddress is not null
            && exobiologyState.CurrentBodyId is not null
            && SystemSurvey.Snapshot.SystemAddress == exobiologyState.CurrentBodySystemAddress;
        IsOrganicSample1Complete = snapshot.ScanOne is not null;
        IsOrganicSample2Complete = snapshot.ScanTwo is not null;
        OnPropertyChanged(nameof(HasActiveOrganicSample));
    }

    private async Task LoadCurrentSystemHistoryAsync()
    {
        SystemScanSnapshot current = SystemSurvey.Snapshot;
        if (
            string.IsNullOrWhiteSpace(activeProfileFrontierId)
            || string.IsNullOrWhiteSpace(current.SystemName)
            || current.SystemAddress is not { } systemAddress
            || systemAddress <= 0
        )
        {
            return;
        }

        string key = activeProfileFrontierId + "\n" + systemAddress;
        if (string.Equals(loadedSystemHistoryKey, key, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        loadedSystemHistoryKey = key;
        SystemScanHistoryLoadResult result = await systemScanPersistenceStore.LoadAsync(
            activeProfileFrontierId,
            activeProfileCommanderName ?? journalState.CommanderName,
            current.SystemName,
            systemAddress,
            current.StarPosition,
            CancellationToken.None
        );
        if (result.Error is not null)
        {
            string message =
                "Imported system history was preserved but could not "
                + "be loaded safely from "
                + Path.GetFileName(result.Path)
                + ": "
                + result.Error;
            applicationLogService?.Append(message);
            StatusMessage = message;
            await BackfillOrganicScansFromRecentJournalsAsync(systemAddress);
            return;
        }

        if (result.Snapshot is { } history)
        {
            SystemSurvey.MergeKnownSystemData(history);
        }

        await BackfillOrganicScansFromRecentJournalsAsync(systemAddress);
    }

    private async Task BackfillOrganicScansFromRecentJournalsAsync(long systemAddress)
    {
        string? journalDirectory = ResolvePrimaryJournalPath(folderResolution);
        if (string.IsNullOrWhiteSpace(journalDirectory) || !Directory.Exists(journalDirectory))
        {
            return;
        }

        try
        {
            IReadOnlyList<JournalEventEnvelope> organicScans = await OrganicScanJournalBackfill.ReadAsync(
                journalDirectory,
                systemAddress,
                cancellationToken: CancellationToken.None
            );
            if (organicScans.Count == 0)
            {
                return;
            }

            SystemSurvey.ApplyUpdate(organicScans, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            string message =
                "Recent journal organic-scan history could not be backfilled for the current system: "
                + exception.Message;
            applicationLogService?.Append(message);
        }
    }

    private sealed record SystemBodyDataLoadContext(
        ISystemBodyDataClient Client,
        string FrontierId,
        string SystemName,
        long SystemAddress,
        DateTimeOffset VisitedAt,
        bool IncludeBiologicalData,
        string VisitKey,
        string Key
    );

    private void ConfigureBodyCatalogRecovery(HttpClient? networkClient, ApplicationLogService? log)
    {
        Colonization.SystemEditor.BodyRecoveryClient = new ColonizationBodyRecoveryClient(networkClient);
        Colonization.SystemEditor.BodyCatalogUpdatesAllowed = !IsDiagnosticReplay;
        Colonization.SystemEditor.BodyCatalogLog = message => log?.Append(message);
        Colonization.SystemEditor.HasLocalFssCompletion = address =>
            journalState.IsLegacy != true
            && SystemSurvey.Snapshot.SystemAddress == address
            && SystemSurvey.Snapshot.AllBodiesFound;
        Colonization.SystemEditor.BodyJournalHistoryReader = ReadBodyJournalHistoryAsync;
    }

    private Task<IReadOnlyList<JournalEventEnvelope>> ReadBodyJournalHistoryAsync(long address, CancellationToken token)
    {
        string? fid = activeProfileFrontierId;
        string? source = CurrentJournalPath;
        return
            source is not null
            && fid is not null
            && string.Equals(journalState.FrontierId, fid, StringComparison.OrdinalIgnoreCase)
            ? ColonizationBodyJournalHistoryReader.ReadAsync(Path.GetDirectoryName(source)!, address, fid, token)
            : Task.FromResult<IReadOnlyList<JournalEventEnvelope>>([]);
    }

    private async Task LoadCurrentSystemBodyDataAsync()
    {
        if (!TryCreateSystemBodyDataLoadContext(out SystemBodyDataLoadContext? context))
        {
            return;
        }

        if (!await RestoreSystemBodyDataRetryStateAsync(context) || !ShouldStartSystemBodyDataRequest(context))
        {
            return;
        }

        await RequestSystemBodyDataAsync(context);
    }

    private bool TryCreateSystemBodyDataLoadContext(out SystemBodyDataLoadContext context)
    {
        context = default!;
        ISystemBodyDataClient? client = systemBodyDataClient;
        if (client is null)
        {
            return false;
        }

        if (!SystemSurvey.UseExternalData)
        {
            loadedSystemBodyDataKey = null;
            reservedSystemBodyDataLoadKey = null;
            isSystemBodyDataLoadDeferred = false;
            CancelSystemBodyDataRequest();
            return false;
        }

        SystemScanSnapshot current = SystemSurvey.Snapshot;
        if (
            string.IsNullOrWhiteSpace(current.SystemName)
            || current.SystemAddress is not { } systemAddress
            || systemAddress <= 0
        )
        {
            loadedSystemBodyDataKey = null;
            ResetSystemBodyDataRetryContext();
            CancelSystemBodyDataRequest();
            return false;
        }

        string? commanderFrontierId = activeProfileFrontierId;
        if (
            string.IsNullOrWhiteSpace(commanderFrontierId)
            || activeSystemVisitAddress != systemAddress
            || activeSystemVisitedAt is not { } visitedAt
        )
        {
            loadedSystemBodyDataKey = null;
            reservedSystemBodyDataLoadKey = null;
            isSystemBodyDataLoadDeferred = true;
            CancelSystemBodyDataRequest();
            return false;
        }

        if (!IsEliteGameSessionActive())
        {
            loadedSystemBodyDataKey = null;
            reservedSystemBodyDataLoadKey = null;
            isSystemBodyDataLoadDeferred = true;
            CancelSystemBodyDataRequest();
            return false;
        }

        isSystemBodyDataLoadDeferred = false;
        string visitKey = commanderFrontierId + "\n" + systemAddress + "\n" + visitedAt.ToUniversalTime().Ticks;
        bool includeBiologicalData = SystemSurvey.UseExternalBioData;
        string key = visitKey + "\nbiology=" + includeBiologicalData;
        context = new SystemBodyDataLoadContext(
            client,
            commanderFrontierId,
            current.SystemName,
            systemAddress,
            visitedAt,
            includeBiologicalData,
            visitKey,
            key
        );
        return true;
    }

    private async Task<bool> RestoreSystemBodyDataRetryStateAsync(SystemBodyDataLoadContext context)
    {
        if (string.Equals(reservedSystemBodyDataLoadKey, context.Key, StringComparison.Ordinal))
        {
            return false;
        }

        bool visitChanged = !string.Equals(loadedSystemBodyDataVisitKey, context.VisitKey, StringComparison.Ordinal);
        bool replacesReservation = reservedSystemBodyDataLoadKey is not null;
        if (!visitChanged && !replacesReservation)
        {
            return true;
        }

        if (visitChanged)
        {
            ResetSystemBodyDataRetryContext();
            loadedSystemBodyDataVisitKey = context.VisitKey;
        }

        reservedSystemBodyDataLoadKey = context.Key;
        try
        {
            if (visitChanged)
            {
                systemBodyDataRetryState = await LoadSystemBodyDataRetryStateAsync(
                    context.FrontierId,
                    context.SystemAddress,
                    context.VisitedAt
                );
            }

            if (!OwnsSystemBodyDataReservation(context.Key))
            {
                return false;
            }

            if (visitChanged && systemBodyDataRetryState is { } restored)
            {
                systemBodyDataRetryAttempts = restored.AttemptCount;
                systemBodyDataRetryAt = restored.RetryAt;
            }

            return true;
        }
        finally
        {
            if (OwnsSystemBodyDataReservation(context.Key))
            {
                reservedSystemBodyDataLoadKey = null;
            }
        }
    }

    private bool ShouldStartSystemBodyDataRequest(SystemBodyDataLoadContext context)
    {
        if (
            systemBodyDataRetryState is { } state
            && (
                state.IsComplete(context.IncludeBiologicalData)
                || state.AttemptCount > MaximumSystemBodyDataRetryAttempts
            )
        )
        {
            loadedSystemBodyDataKey = context.Key;
            systemBodyDataRetryAt = null;
            return false;
        }

        if (systemBodyDataRetryAt > DateTimeOffset.UtcNow)
        {
            loadedSystemBodyDataKey = context.Key;
            return false;
        }

        bool sameKey = string.Equals(loadedSystemBodyDataKey, context.Key, StringComparison.Ordinal);
        if (sameKey && systemBodyDataCancellation is not null)
        {
            return false;
        }

        if (sameKey && (systemBodyDataRetryAt is null || systemBodyDataRetryAt > DateTimeOffset.UtcNow))
        {
            return false;
        }

        return true;
    }

    private async Task RequestSystemBodyDataAsync(SystemBodyDataLoadContext context)
    {
        CancelSystemBodyDataRequest();
        var cancellation = new CancellationTokenSource();
        systemBodyDataCancellation = cancellation;
        loadedSystemBodyDataKey = context.Key;
        systemBodyDataRetryAt = null;
        try
        {
            await RememberSystemBodyDataAttemptAsync(context.FrontierId, context.SystemAddress, context.VisitedAt);
            if (!IsEliteGameSessionActive())
            {
                return;
            }

            SystemBodyDataLoadResult result = await context.Client.GetAsync(
                context.SystemName,
                context.SystemAddress,
                cancellation.Token
            );
            if (
                cancellation.IsCancellationRequested
                || SystemSurvey.Snapshot.SystemAddress != context.SystemAddress
                || !SystemSurvey.UseExternalData
                || !IsEliteGameSessionActive()
            )
            {
                return;
            }

            bool changed = false;
            foreach (SystemBodyDataProviderSnapshot provider in result.Providers)
            {
                changed |= SystemSurvey.MergeKnownSystemData(provider.Snapshot, context.IncludeBiologicalData);
            }

            foreach (string warning in result.Warnings)
            {
                applicationLogService?.Append(warning);
            }

            await UpdateSystemBodyDataRetryStateAsync(
                context.FrontierId,
                context.SystemAddress,
                context.VisitedAt,
                context.IncludeBiologicalData,
                result.NotIndexedProviders
            );

            if (changed)
            {
                await PersistCurrentSystemScanAsync();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // A newer system or preference replaced this request.
        }
        finally
        {
            if (ReferenceEquals(systemBodyDataCancellation, cancellation))
            {
                systemBodyDataCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private bool OwnsSystemBodyDataReservation(string key) =>
        string.Equals(reservedSystemBodyDataLoadKey, key, StringComparison.Ordinal);

    private async Task RememberSystemBodyDataAttemptAsync(
        string frontierId,
        long systemAddress,
        DateTimeOffset visitedAt
    )
    {
        systemBodyDataRetryAttempts++;
        systemBodyDataRetryAt =
            systemBodyDataRetryAttempts <= MaximumSystemBodyDataRetryAttempts
                ? DateTimeOffset.UtcNow + GetSystemBodyDataRetryDelay(systemBodyDataRetryAttempts)
                : null;
        systemBodyDataRetryState = CreateSystemBodyDataRetryState(
            frontierId,
            systemAddress,
            visitedAt,
            systemBodyDataRetryAt
        );
        await SaveSystemBodyDataRetryStateAsync(systemBodyDataRetryState);
    }

    private async Task UpdateSystemBodyDataRetryStateAsync(
        string frontierId,
        long systemAddress,
        DateTimeOffset visitedAt,
        bool includedBiologicalData,
        IReadOnlyList<string> notIndexedProviders
    )
    {
        if (notIndexedProviders.Count == 0)
        {
            systemBodyDataRetryAt = null;
            systemBodyDataRetryState = new SystemBodyDataRetryState(
                frontierId,
                systemAddress,
                visitedAt,
                systemBodyDataRetryAttempts,
                null,
                StandardDataComplete: true,
                BiologicalDataComplete: includedBiologicalData
                    || systemBodyDataRetryState?.BiologicalDataComplete == true
            );
            await SaveSystemBodyDataRetryStateAsync(systemBodyDataRetryState);
            return;
        }

        if (systemBodyDataRetryAttempts > MaximumSystemBodyDataRetryAttempts)
        {
            systemBodyDataRetryAt = null;
            applicationLogService?.Append(
                $"External body data remains unindexed by {string.Join(", ", notIndexedProviders)}; "
                    + "automatic retries are paused until the system context changes."
            );
            return;
        }

        TimeSpan delay = GetSystemBodyDataRetryDelay(systemBodyDataRetryAttempts);
        applicationLogService?.Append(
            $"External body data is not indexed yet by {string.Join(", ", notIndexedProviders)}; "
                + $"retry {systemBodyDataRetryAttempts:N0} of "
                + $"{MaximumSystemBodyDataRetryAttempts:N0} is scheduled in "
                + $"{delay.TotalSeconds:N0} seconds."
        );
    }

    private TimeSpan GetSystemBodyDataRetryDelay(int retryAttempt)
    {
        long multiplier = 1L << (retryAttempt - 1);
        long delayTicks = Math.Min(systemBodyDataRetryDelay.Ticks * multiplier, MaximumSystemBodyDataRetryDelay.Ticks);
        return TimeSpan.FromTicks(delayTicks);
    }

    private void StartSystemBodyDataRetryIfDue()
    {
        if (
            !isSystemBodyDataLoadDeferred
            && (systemBodyDataRetryAt is null || systemBodyDataRetryAt > DateTimeOffset.UtcNow)
        )
        {
            return;
        }

        if (!IsEliteGameSessionActive())
        {
            return;
        }

        PendingSystemBodyDataLoad = LoadCurrentSystemBodyDataAsync();
    }

    private void ResetSystemBodyDataRetryContext()
    {
        loadedSystemBodyDataVisitKey = null;
        reservedSystemBodyDataLoadKey = null;
        systemBodyDataRetryState = null;
        systemBodyDataRetryAt = null;
        systemBodyDataRetryAttempts = 0;
        isSystemBodyDataLoadDeferred = false;
    }

    private bool IsEliteGameSessionActive()
    {
        if (!eliteGameProcessDetector.IsRunning())
        {
            isSystemBodyDataGameSessionConfirmed = false;
            return false;
        }

        return isSystemBodyDataGameSessionConfirmed && !journalState.IsShutdown && !journalState.IsAtMainMenu;
    }

    private void UpdateSystemBodyDataGameSessionConfirmation(JournalMonitorUpdate update)
    {
        if (!eliteGameProcessDetector.IsRunning() || journalState.IsShutdown || journalState.IsAtMainMenu)
        {
            isSystemBodyDataGameSessionConfirmed = false;
            return;
        }

        if (update.JournalEvents.Any(journalEvent => IsSystemVisitEvent(journalEvent.EventName)))
        {
            isSystemBodyDataGameSessionConfirmed = true;
        }
    }

    private SystemBodyDataRetryState CreateSystemBodyDataRetryState(
        string frontierId,
        long systemAddress,
        DateTimeOffset visitedAt,
        DateTimeOffset? retryAt
    )
    {
        return new SystemBodyDataRetryState(
            frontierId,
            systemAddress,
            visitedAt,
            systemBodyDataRetryAttempts,
            retryAt,
            systemBodyDataRetryState?.StandardDataComplete == true,
            systemBodyDataRetryState?.BiologicalDataComplete == true
        );
    }

    private async Task<SystemBodyDataRetryState?> LoadSystemBodyDataRetryStateAsync(
        string frontierId,
        long systemAddress,
        DateTimeOffset visitedAt
    )
    {
        try
        {
            SystemBodyDataRetryState? state = await systemBodyDataRetryStore.LoadAsync(
                frontierId,
                CancellationToken.None
            );
            return state?.SystemAddress == systemAddress && state.VisitedAt == visitedAt ? state : null;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            applicationLogService?.Append(
                "External body retry state could not be restored safely: " + exception.Message
            );
            return null;
        }
    }

    private async Task SaveSystemBodyDataRetryStateAsync(SystemBodyDataRetryState state)
    {
        try
        {
            await systemBodyDataRetryStore.SaveAsync(state, CancellationToken.None);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            applicationLogService?.Append(
                "External body retry state could not be remembered safely: " + exception.Message
            );
        }
    }

    private void CancelSystemBodyDataRequest()
    {
        CancellationTokenSource? cancellation = systemBodyDataCancellation;
        systemBodyDataCancellation = null;
        cancellation?.Cancel();
    }

    private async Task PersistSystemScanAsync(IReadOnlyList<JournalEventEnvelope> journalEvents)
    {
        SystemScanSnapshot snapshot = SystemSurvey.Snapshot;
        if (
            string.IsNullOrWhiteSpace(activeProfileFrontierId)
            || snapshot.SystemAddress is not { } systemAddress
            || systemAddress <= 0
            || string.IsNullOrWhiteSpace(snapshot.SystemName)
        )
        {
            return;
        }

        if (
            activeSystemVisitAddress != systemAddress
            || activeSystemVisitedAt is not { } visitedAt
            || !journalEvents.Any(journalEvent => IsSystemScanPersistenceEvent(journalEvent.EventName))
        )
        {
            return;
        }

        await PersistCurrentSystemScanAsync(snapshot, visitedAt);
    }

    private void UpdateActiveSystemVisit(IReadOnlyList<JournalEventEnvelope> journalEvents)
    {
        long? systemAddress = SystemSurvey.Snapshot.SystemAddress;
        if (systemAddress is null)
        {
            return;
        }

        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            if (
                !IsSystemVisitEvent(journalEvent.EventName)
                || journalEvent.Timestamp is not { } timestamp
                || !TryGetSystemAddress(journalEvent, out long eventAddress)
                || eventAddress != systemAddress
            )
            {
                continue;
            }

            activeSystemVisitAddress = eventAddress;
            activeSystemVisitedAt = timestamp;
        }
    }

    private async Task PersistCurrentSystemScanAsync((int BodyId, bool Value)? firstFootfallCorrection = null)
    {
        SystemScanSnapshot snapshot = SystemSurvey.Snapshot;
        if (
            snapshot.SystemAddress is not { } systemAddress
            || activeSystemVisitAddress != systemAddress
            || activeSystemVisitedAt is not { } visitedAt
        )
        {
            return;
        }

        await PersistCurrentSystemScanAsync(snapshot, visitedAt, firstFootfallCorrection);
    }

    private async Task PersistCurrentSystemScanAsync(
        SystemScanSnapshot snapshot,
        DateTimeOffset visitedAt,
        (int BodyId, bool Value)? firstFootfallCorrection = null
    )
    {
        if (string.IsNullOrWhiteSpace(activeProfileFrontierId))
        {
            return;
        }

        try
        {
            var context = new SystemScanPersistenceContext(
                activeProfileFrontierId,
                activeProfileCommanderName ?? journalState.CommanderName,
                visitedAt
            );
            SystemScanPersistenceResult result = firstFootfallCorrection is { } correction
                ? await systemScanPersistenceStore.SaveFirstFootfallCorrectionAsync(
                    context,
                    snapshot,
                    correction.BodyId,
                    correction.Value,
                    CancellationToken.None
                )
                : await systemScanPersistenceStore.SaveAsync(context, snapshot, CancellationToken.None);
            SystemSurvey.SetRepeatVisitBiologySuppression(result.ShouldSuppressBiologyOverlays);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            string message =
                "System survey history was not updated because its "
                + "legacy-compatible data file could not be written safely: "
                + exception.Message;
            applicationLogService?.Append(message);
            StatusMessage = message;
        }
    }

    private static bool IsSystemVisitEvent(string eventName)
    {
        return eventName is "Location" or "FSDJump" or "CarrierJump";
    }

    private static bool IsSystemScanPersistenceEvent(string eventName)
    {
        return eventName
            is "Location"
                or "FSDJump"
                or "CarrierJump"
                or "FSSDiscoveryScan"
                or "FSSAllBodiesFound"
                or "Scan"
                or "ScanBaryCentre"
                or "SAAScanComplete"
                or "FSSBodySignals"
                or "SAASignalsFound"
                or "ScanOrganic"
                or "CodexEntry"
                or "FSSSignalDiscovered"
                or "ApproachBody"
                or "Touchdown"
                or "SupercruiseExit"
                or "Disembark";
    }

    private static bool TryGetSystemAddress(JournalEventEnvelope journalEvent, out long systemAddress)
    {
        systemAddress = 0;
        if (!journalEvent.Payload.TryGetProperty("SystemAddress", out JsonElement address))
        {
            return false;
        }

        if (address.ValueKind == System.Text.Json.JsonValueKind.Number)
        {
            return address.TryGetInt64(out systemAddress);
        }

        return address.ValueKind == System.Text.Json.JsonValueKind.String
            && long.TryParse(address.GetString(), out systemAddress);
    }

    public Task ResetExplorationAsync() => ResetExplorationAsync(ExplorationResetScope.Everything);

    private Task CancelResetExplorationAsync()
    {
        SetPendingExplorationReset(null);
        ExplorationStatusMessage = "Reset cancelled; totals were not changed.";
        return Task.CompletedTask;
    }

    public async Task ResetExobiologyAsync()
    {
        if (!CanEditCommanderProfile())
        {
            return;
        }
        if (!IsResetExobiologyPending)
        {
            IsResetExobiologyPending = true;
            ExobiologyStatusMessage =
                "Select Confirm clear to remove all unclaimed "
                + "organic rewards. Active sample progress will be kept.";
            return;
        }

        exobiologyState.ClearUnclaimedRewards();
        ExobiologySnapshot snapshot = exobiologyState.CreateSnapshot();
        UpdateExobiologyDisplay(snapshot);
        IsResetExobiologyPending = false;
        await SaveExobiologyAsync(snapshot);
    }

    public async Task ClearSurfaceTrackersAsync()
    {
        try
        {
            await SurfaceSurvey.ClearAllTrackersAsync(firstFootfallInferenceCancellation.Token);
            ExobiologyStatusMessage = SurfaceSurvey.StatusText;
        }
        catch (OperationCanceledException)
        {
            // Disposal/cancellation must not fault the async-void command.
        }
        finally
        {
            clearSurfaceTrackersCommand.Refresh();
        }
    }

    public async Task<bool> ToggleCurrentBodyFirstFootfallAsync()
    {
        SystemScanSnapshot system = SystemSurvey.Snapshot;
        if (
            exobiologyState.CurrentBodySystemAddress is not { } systemAddress
            || exobiologyState.CurrentBodyId is not { } bodyId
            || system.SystemAddress != systemAddress
        )
        {
            ExobiologyStatusMessage = "First-footfall state cannot be changed until the current body is known.";
            return false;
        }

        bool value = exobiologyState.CurrentBodyFirstFootfall != true;
        if (!SystemSurvey.SetBodyFirstFootfall(bodyId, value))
        {
            ExobiologyStatusMessage = "First-footfall state cannot be changed until the current body is known.";
            return false;
        }

        exobiologyState.SetFirstFootfall(systemAddress, bodyId, value);
        ExobiologySnapshot snapshot = exobiologyState.CreateSnapshot();
        UpdateExobiologyDisplay(snapshot);
        SystemSurvey.ApplyUpdate([], null, snapshot);
        await SaveExobiologyAsync(snapshot);
        await PersistCurrentSystemScanAsync((bodyId, value));
        return true;
    }

    private async Task<int> ApplyFirstFootfallTextCommandsAsync(IReadOnlyList<JournalEventEnvelope> journalEvents)
    {
        int applied = 0;
        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            if (!TryGetFirstFootfallCommand(journalEvent, out string? requestedBodyName))
            {
                continue;
            }

            if (await TryApplyFirstFootfallCommandAsync(requestedBodyName))
            {
                applied++;
            }
        }

        return applied;
    }

    private static bool TryGetFirstFootfallCommand(JournalEventEnvelope journalEvent, out string? requestedBodyName)
    {
        requestedBodyName = null;
        if (
            journalEvent.EventName != "SendText"
            || !journalEvent.Payload.TryGetProperty("Message", out JsonElement value)
            || value.ValueKind != JsonValueKind.String
        )
        {
            return false;
        }

        string? message = value.GetString()?.Trim().ToLowerInvariant();
        if (
            message is null
            || !(
                message.StartsWith(".firstfoot", StringComparison.Ordinal)
                || message.StartsWith(".ff", StringComparison.Ordinal)
            )
        )
        {
            return false;
        }

        requestedBodyName = message.Split(' ', 2) is { Length: 2 } parts ? parts[1].Trim() : null;
        return true;
    }

    private async Task<bool> TryApplyFirstFootfallCommandAsync(string? requestedBodyName)
    {
        SystemScanSnapshot system = SystemSurvey.Snapshot;
        if (system.SystemAddress is not { } systemAddress)
        {
            ExobiologyStatusMessage = "First-footfall state cannot be changed until the current system is known.";
            return false;
        }

        SystemScanBodySnapshot? body = ResolveFirstFootfallBody(system, requestedBodyName);
        if (body is null)
        {
            ExobiologyStatusMessage = "First-footfall state cannot be changed until the current body is known.";
            return false;
        }

        bool firstFootfall = !body.IsFirstFootfall;
        if (!SystemSurvey.SetBodyFirstFootfall(body.BodyId, firstFootfall))
        {
            return false;
        }

        exobiologyState.SetFirstFootfall(systemAddress, body.BodyId, firstFootfall);
        await PersistCurrentSystemScanAsync((body.BodyId, firstFootfall));
        ExobiologyStatusMessage = firstFootfall
            ? $"Recorded first footfall for {body.Name}."
            : $"Cleared first footfall for {body.Name}.";
        return true;
    }

    private static SystemScanBodySnapshot? ResolveFirstFootfallBody(
        SystemScanSnapshot system,
        string? requestedBodyName
    )
    {
        IEnumerable<SystemScanBodySnapshot> candidates = system.Bodies.Where(body => body.Kind != SystemBodyKind.Star);
        SystemScanBodySnapshot? currentBody = candidates.FirstOrDefault(body => body.BodyId == system.CurrentBodyId);
        if (
            string.IsNullOrWhiteSpace(requestedBodyName)
            || currentBody is not null && BodyNameMatchesCommand(currentBody, system.SystemName, requestedBodyName)
        )
        {
            return currentBody;
        }

        return candidates.FirstOrDefault(candidate =>
                BodyNameMatchesCommand(candidate, system.SystemName, requestedBodyName)
            ) ?? currentBody;
    }

    private async Task<bool> ApplyDesktopTextCommandsAsync(IReadOnlyList<JournalEventEnvelope> journalEvents)
    {
        bool requestShutdown = false;
        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            if (!TryGetDesktopTextCommand(journalEvent, out string? command))
            {
                continue;
            }

            requestShutdown |= await ExecuteDesktopTextCommandAsync(command);
        }

        return requestShutdown;
    }

    private static bool TryGetDesktopTextCommand(JournalEventEnvelope journalEvent, out string command)
    {
        command = string.Empty;
        if (
            journalEvent.EventName != "SendText"
            || !journalEvent.Payload.TryGetProperty("Message", out JsonElement value)
            || value.ValueKind != JsonValueKind.String
        )
        {
            return false;
        }

        command = value.GetString()?.Trim().ToLowerInvariant() ?? string.Empty;
        return command.Length > 0;
    }

    private async Task<bool> ExecuteDesktopTextCommandAsync(string command)
    {
        switch (command)
        {
            case ".imgs":
                await OpenCurrentSystemScreenshotFolderAsync();
                return false;
            case ".kill":
                return HandleKillDesktopCommand();
            case "!" when HumanSite.ActiveSite is { } site:
                await GroundTarget.SetTargetAsync(
                    new SurfaceCoordinate(site.Location.Latitude, site.Location.Longitude),
                    "The active settlement origin is now the ground target."
                );
                return false;
            case "@@":
                await CaptureShipCockpitOffsetAsync();
                return false;
            case "!!":
                await CopyGroundTargetOffsetAsync();
                return false;
            case "..":
                await CopySettlementOffsetAsync();
                return false;
            case "//":
                CompareSettlementOffsetCalculations();
                return false;
            default:
                return false;
        }
    }

    private bool HandleKillDesktopCommand()
    {
        if (journalCommandShutdownRequester is null)
        {
            StatusMessage = "The desktop shutdown service is not available.";
            return false;
        }

        return true;
    }

    private async Task CaptureShipCockpitOffsetAsync()
    {
        if (
            !TryGetSurfaceCommandContext(
                out EliteStatus? currentStatus,
                out SurfaceCoordinate currentLocation,
                out double radius
            ) || string.IsNullOrWhiteSpace(journalState.ShipType)
        )
        {
            StatusMessage = "A current ship and surface position are required to calibrate its cockpit offset.";
            return;
        }

        string shipType = journalState.ShipType;
        HumanSiteMapPoint offset = HumanSiteNavigation.GetSiteOffset(
            GroundTarget.Target,
            currentLocation,
            radius,
            currentStatus.NormalizedHeading
        );
        HumanSiteVehicleOffsets.Set(shipType, offset);
        string text = string.Create(
            CultureInfo.InvariantCulture,
            $"{{ \"{shipType}\", new HumanSiteMapPoint({offset.X:R}, {offset.Y:R}) }}, "
        );
        applicationLogService?.Append("Cockpit offset: " + text);
        if (await WriteJournalCommandClipboardAsync(text))
        {
            StatusMessage = $"Captured and copied the {shipType} cockpit offset for this session.";
        }
    }

    private async Task CopyGroundTargetOffsetAsync()
    {
        if (
            !TryGetAlignedSettlementCommandContext(
                out EliteStatus? currentStatus,
                out SurfaceCoordinate currentLocation,
                out double radius,
                out double siteHeading
            )
        )
        {
            return;
        }

        HumanSiteMapPoint offset = HumanSiteNavigation.GetSiteOffset(
            GroundTarget.Target,
            currentLocation,
            radius,
            siteHeading
        );
        double rotation = SurfaceNavigation.NormalizeDegrees(currentStatus.NormalizedHeading - siteHeading);
        string text = "\"offset\": " + FormatMapPoint(offset);
        if (rotation != 0)
        {
            text += string.Create(CultureInfo.InvariantCulture, $", \"rot\": {rotation:R}");
        }

        applicationLogService?.Append(text);
        if (await WriteJournalCommandClipboardAsync(text))
        {
            StatusMessage = "Copied the ground-target offset and settlement-relative rotation.";
        }
    }

    private async Task CopySettlementOffsetAsync()
    {
        if (
            !TryGetAlignedSettlementCommandContext(
                out _,
                out SurfaceCoordinate currentLocation,
                out double radius,
                out double siteHeading
            ) || HumanSite.ActiveSite is not { } site
        )
        {
            return;
        }

        HumanSiteMapPoint offset = HumanSiteNavigation.GetSiteOffset(
            new SurfaceCoordinate(site.Location.Latitude, site.Location.Longitude),
            currentLocation,
            radius,
            siteHeading
        );
        string text = FormatMapPoint(offset);
        applicationLogService?.Append("Relative to settlement origin: " + text);
        if (await WriteJournalCommandClipboardAsync(text))
        {
            StatusMessage = "Copied the current settlement-relative offset.";
        }
    }

    private void CompareSettlementOffsetCalculations()
    {
        if (
            !TryGetAlignedSettlementCommandContext(
                out _,
                out SurfaceCoordinate currentLocation,
                out double radius,
                out double siteHeading
            ) || HumanSite.ActiveSite is not { } site
        )
        {
            return;
        }

        var siteLocation = new SurfaceCoordinate(site.Location.Latitude, site.Location.Longitude);
        HumanSiteMapPoint direct = HumanSiteNavigation.GetSiteOffset(
            siteLocation,
            currentLocation,
            radius,
            siteHeading
        );
        double distance = SurfaceNavigation.GetDistance(siteLocation, currentLocation, radius);
        double angle = SurfaceNavigation.NormalizeDegrees(
            SurfaceNavigation.GetBearing(siteLocation, currentLocation) - siteHeading
        );
        double legacyRadians = (180 - angle) * Math.PI / 180;
        var alternate = new HumanSiteMapPoint(Math.Sin(legacyRadians) * distance, Math.Cos(legacyRadians) * distance);
        applicationLogService?.Append(
            "Settlement offset comparison: alternate "
                + FormatMapPoint(alternate)
                + " vs direct "
                + FormatMapPoint(direct)
        );
        StatusMessage = "Settlement offset comparison was written to the application log.";
    }

    private bool TryGetAlignedSettlementCommandContext(
        out EliteStatus currentStatus,
        out SurfaceCoordinate currentLocation,
        out double radius,
        out double siteHeading
    )
    {
        siteHeading = 0;
        if (
            !TryGetSurfaceCommandContext(out currentStatus, out currentLocation, out radius)
            || HumanSite.ActiveSite is not { Heading: { } heading }
        )
        {
            StatusMessage = "An aligned settlement and current surface position are required for this measurement.";
            return false;
        }

        siteHeading = heading;
        return true;
    }

    private bool TryGetSurfaceCommandContext(
        out EliteStatus currentStatus,
        out SurfaceCoordinate currentLocation,
        out double radius
    )
    {
        currentStatus = latestStatus!;
        currentLocation = default;
        radius = 0;
        if (latestStatus is not { HasLatitudeLongitude: true } status || status.PlanetRadius <= 0)
        {
            return false;
        }

        try
        {
            currentLocation = new SurfaceCoordinate(status.Latitude, status.Longitude);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        currentStatus = status;
        radius = (double)status.PlanetRadius;
        return double.IsFinite(radius) && radius > 0;
    }

    private async Task<bool> WriteJournalCommandClipboardAsync(string text)
    {
        if (journalCommandClipboardWriter is null)
        {
            StatusMessage = "The desktop clipboard is not available.";
            return false;
        }

        try
        {
            await journalCommandClipboardWriter(text);
            return true;
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            StatusMessage = "The measurement could not be copied: " + exception.Message;
            return false;
        }
    }

    private static string FormatMapPoint(HumanSiteMapPoint point)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{{ \"X\": {point.X:R}, \"Y\": {point.Y:R} }}");
    }

    private async Task<bool> OpenCurrentSystemScreenshotFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(journalState.SystemName))
        {
            StatusMessage = "The screenshot folder cannot be opened until the current system is known.";
            return false;
        }

        string folder = Path.Combine(
            ScreenshotProcessing.TargetFolder,
            SystemNoteStore.MakeSafeFileName(journalState.SystemName)
        );
        if (!Directory.Exists(folder))
        {
            StatusMessage = $"No screenshot folder exists for {journalState.SystemName}.";
            return false;
        }

        if (journalCommandDirectoryLauncher is null)
        {
            StatusMessage = "The desktop folder launcher is not available.";
            return false;
        }

        try
        {
            bool launched = await journalCommandDirectoryLauncher(new DirectoryInfo(folder));
            StatusMessage = launched
                ? "Opened the current system screenshot folder."
                : "The operating system could not open the screenshot folder.";
            return launched;
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            StatusMessage = "The screenshot folder could not be opened: " + exception.Message;
            return false;
        }
    }

    private static bool BodyNameMatchesCommand(SystemScanBodySnapshot body, string? systemName, string requestedName)
    {
        string localName =
            !string.IsNullOrWhiteSpace(systemName)
            && body.Name.StartsWith(systemName, StringComparison.OrdinalIgnoreCase)
                ? body.Name[systemName.Length..].Trim()
                : body.Name;
        return string.Equals(localName, requestedName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                localName.Replace(" ", string.Empty, StringComparison.Ordinal),
                requestedName,
                StringComparison.OrdinalIgnoreCase
            )
            || string.Equals(body.ShortName, requestedName, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> TryInferFirstFootfallAsync(JournalMonitorUpdate update)
    {
        FirstFootfallInferencePreferences preferences = firstFootfallInferenceSettingsStore.Load();
        SystemScanSnapshot system = SystemSurvey.Snapshot;
        SystemScanBodySnapshot? body = system.CurrentBodyId is { } bodyId
            ? system.Bodies.FirstOrDefault(candidate => candidate.BodyId == bodyId)
            : null;
        if (!CanAttemptFirstFootfallInference(update, preferences, system, body))
        {
            return false;
        }

        long systemAddress = system.SystemAddress!.Value;
        DateTimeOffset? disembarked = update.JournalEvents.Last(IsSurfaceDisembark).Timestamp;
        Task<FirstFootfallInferenceResult?> detection = DetectFirstFootfallAsync(preferences, disembarked);
        if (NhoeTelemetry.UseFirstFootfall && !detection.IsCompleted)
        {
            NhoeTelemetry.PendingFootfallUpdate = ApplyDelayedFootfallAsync(
                detection,
                systemAddress,
                body!,
                journalState.FrontierId
            );
            return false;
        }
        return ApplyFirstFootfall(await detection, systemAddress, body!);
    }

    private async Task ApplyDelayedFootfallAsync(
        Task<FirstFootfallInferenceResult?> detection,
        long systemAddress,
        SystemScanBodySnapshot body,
        string? frontierId
    )
    {
        FirstFootfallInferenceResult? result = await detection;
        if (result is null || disposed)
        {
            return;
        }
        await journalUpdateGate.WaitAsync(CancellationToken.None);
        try
        {
            if (
                !disposed
                && frontierId == journalState.FrontierId
                && NhoeTelemetry.UseFirstFootfall
                && ApplyFirstFootfall(result, systemAddress, body)
            )
            {
                ExobiologySnapshot snapshot = exobiologyState.CreateSnapshot();
                UpdateExobiologyDisplay(snapshot);
                SystemSurvey.ApplyUpdate([], null, snapshot);
                await SaveExobiologyAsync(snapshot);
                await PersistCurrentSystemScanAsync((body.BodyId, true));
            }
        }
        finally
        {
            journalUpdateGate.Release();
        }
    }

    private bool ApplyFirstFootfall(
        FirstFootfallInferenceResult? result,
        long systemAddress,
        SystemScanBodySnapshot body
    )
    {
        if (result is null || !result.Detected)
        {
            return false;
        }

        if (!IsFirstFootfallContextStillValid(systemAddress, body))
        {
            applicationLogService?.Append(
                "Ignored a first-footfall notification because the active " + "system or body changed during detection."
            );
            return false;
        }

        if (!SystemSurvey.SetCurrentBodyFirstFootfall(true))
        {
            return false;
        }

        exobiologyState.SetFirstFootfall(systemAddress, body.BodyId, true);
        string message =
            result.Detail
            ?? (
                "First footfall inferred from Elite's on-screen notification "
                + $"after {result.SampleCount:N0} sample(s); match ratio "
                + $"{result.MaximumMatchRatio:P3}."
            );
        applicationLogService?.Append(message);
        ExobiologyStatusMessage = message;
        return true;
    }

    private bool CanAttemptFirstFootfallInference(
        JournalMonitorUpdate update,
        FirstFootfallInferencePreferences preferences,
        SystemScanSnapshot system,
        SystemScanBodySnapshot? body
    ) =>
        !update.IsBootstrapRead
        && (NhoeTelemetry.UseFirstFootfall || preferences.Enabled)
        && Guardian.ActiveSite is null
        && update.JournalEvents.Any(IsSurfaceDisembark)
        && system.SystemAddress is not null
        && body is not null
        && system.Population == 0
        && !body.IsFirstFootfall
        && (NhoeTelemetry.UseFirstFootfall || body.WasFootfalled != false && !IsKnownLegacyValuableBody(body.Kind));

    private async Task<FirstFootfallInferenceResult?> DetectFirstFootfallAsync(
        FirstFootfallInferencePreferences preferences,
        DateTimeOffset? disembarked
    )
    {
        try
        {
            if (NhoeTelemetry.UseFirstFootfall)
            {
                return
                    disembarked is { } at
                    && await NhoeTelemetry.DetectFootfallAsync(
                        at.ToUnixTimeMilliseconds(),
                        firstFootfallInferenceCancellation.Token
                    )
                    ? new FirstFootfallInferenceResult(
                        FirstFootfallInferenceOutcome.Detected,
                        0,
                        0,
                        "First footfall detected by NHOE telemetry."
                    )
                    : null;
            }
            return await firstFootfallInferenceService.DetectAsync(
                preferences,
                firstFootfallInferenceCancellation.Token
            );
        }
        catch (OperationCanceledException) when (firstFootfallInferenceCancellation.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidOperationException
                        or NotSupportedException
            )
        {
            applicationLogService?.Append("First-footfall notification detection stopped safely: " + exception.Message);
            return null;
        }
    }

    private bool IsFirstFootfallContextStillValid(long systemAddress, SystemScanBodySnapshot body)
    {
        SystemScanSnapshot current = SystemSurvey.Snapshot;
        return Guardian.ActiveSite is null
            && current.SystemAddress == systemAddress
            && current.CurrentBodyId == body.BodyId
            && current.Population == 0;
    }

    private static bool IsSurfaceDisembark(JournalEventEnvelope journalEvent)
    {
        if (journalEvent.EventName != "Disembark")
        {
            return false;
        }

        JsonElement root = journalEvent.Payload;
        return root.TryGetProperty("OnPlanet", out JsonElement onPlanet)
            && onPlanet.ValueKind is JsonValueKind.True
            && (
                !root.TryGetProperty("OnStation", out JsonElement onStation)
                || onStation.ValueKind is not JsonValueKind.True
            );
    }

    private static bool IsKnownLegacyValuableBody(SystemBodyKind kind)
    {
        return kind
            is SystemBodyKind.Star
                or SystemBodyKind.GasGiant
                or SystemBodyKind.Planet
                or SystemBodyKind.LandablePlanet;
    }

    private Task CancelResetExobiologyAsync()
    {
        IsResetExobiologyPending = false;
        ExobiologyStatusMessage = "Clear cancelled; unclaimed rewards were not changed.";
        return Task.CompletedTask;
    }

    private void ApplyStatus(EliteStatus status)
    {
        VehicleState = DescribeVehicleState(status, journalState.ActiveSrvType);
        SurfacePosition = status.HasLatitudeLongitude ? $"{status.Latitude:F6}, {status.Longitude:F6}" : Unavailable;
        HeadingAndAltitude = status.HasLatitudeLongitude
            ? $"{status.NormalizedHeading}° / {status.Altitude:N0} m"
            : Unavailable;
        GameUiFocus = status.GuiFocus.ToString();
    }

    private static string DescribeVehicleState(EliteStatus status, string? activeSrvType)
    {
        if (status.OnFoot)
        {
            return "On foot";
        }

        if (status.InSrv)
        {
            return EliteSrvTypes.IsNomad(activeSrvType) ? "Nomad" : "SRV";
        }

        if (status.InFighter)
        {
            return "Fighter";
        }

        if (status.InMainShip)
        {
            return "Main ship";
        }

        if (status.InTaxi)
        {
            return "Taxi / shuttle";
        }

        return "Unknown";
    }

    private static void AppendReferenceCatalogWarnings(
        ApplicationLogService? applicationLogService,
        IReadOnlyList<string> legacyWarnings,
        IReadOnlyList<string> regionalWarnings,
        IReadOnlyList<string> knownSystemWarnings
    )
    {
        foreach (string warning in legacyWarnings)
        {
            applicationLogService?.Append(warning);
        }

        foreach (string warning in regionalWarnings)
        {
            applicationLogService?.Append(warning);
        }

        foreach (string warning in knownSystemWarnings)
        {
            applicationLogService?.Append(warning);
        }
    }

    private static string BuildReferenceDataStatus(
        LegacyReferenceCatalogLoadResult legacyReferences,
        RegionalCodexCandidateCatalog regionalCodexCandidates,
        KnownSystemAddressCatalog knownSystems
    )
    {
        string status =
            legacyReferences.LocalCatalogCount == 0
                ? "Validated embedded reference catalogs are active."
                : $"Using {legacyReferences.LocalCatalogCount:N0} validated catalog(s) "
                    + "from the imported legacy profile; all others use embedded defaults.";
        if (legacyReferences.Warnings.Count > 0)
        {
            status +=
                $" {legacyReferences.Warnings.Count:N0} incompatible "
                + "or incomplete legacy catalog(s) were ignored safely; see logs.";
        }

        status += DescribeRegionalCodexStatus(regionalCodexCandidates);
        status += DescribeKnownSystemsStatus(knownSystems);
        return status;
    }

    private static string DescribeRegionalCodexStatus(RegionalCodexCandidateCatalog regionalCodexCandidates)
    {
        if (regionalCodexCandidates.HasData)
        {
            return $" Imported regional Codex candidates: " + $"{regionalCodexCandidates.Count:N0}.";
        }

        if (regionalCodexCandidates.Warnings.Count > 0)
        {
            return " The imported regional Codex candidate " + "catalog was incompatible and ignored safely; see logs.";
        }

        return string.Empty;
    }

    private static string DescribeKnownSystemsStatus(KnownSystemAddressCatalog knownSystems)
    {
        if (knownSystems.HasData)
        {
            return $" Imported known system addresses: " + $"{knownSystems.Count:N0}.";
        }

        if (knownSystems.Warnings.Count > 0)
        {
            return " The imported known-system address " + "catalog was incompatible and ignored safely; see logs.";
        }

        return string.Empty;
    }

    private static string Display(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? Unavailable : value;
    }

    /// <summary>Uses profile-scoped durable storage for live publication and keeps diagnostic replay free of upload persistence.</summary>
    private string? JournalUploadStorageDirectory => IsDiagnosticReplay ? null : AppDataPaths.JournalUploadDirectory;

    /// <summary>Applies a confirmed key edit immediately, retaining uploads on rotation and discarding them only on removal.</summary>
    private void OnInaraApiKeyChanged(object? sender, EventArgs eventArgs)
    {
        FrontierProfile.SetInaraApiKey(Inara.StoredApiKey);
        inaraPublisher.CancelPendingPublication(discardRetainedReports: string.IsNullOrWhiteSpace(Inara.StoredApiKey));
    }

    /// <summary>Cancels stale credential use immediately and requests durable removal only for a confirmed clear.</summary>
    private void OnEdsmCredentialsChanged(object? sender, EventArgs eventArgs)
    {
        edsmPublisher.CancelPendingPublication(discardRetainedReports: string.IsNullOrWhiteSpace(Edsm.StoredApiKey));
    }

    private void OnVoxStellarUploadEnabledChanged(bool enabled)
    {
        voxStellarPublisher.SetEnabled(enabled);
    }

    public void Dispose()
    {
        Task.Run(() => DisposeAsync().AsTask(), CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Captures the final journal append and gives retained cargo a bounded shutdown attempt.</summary>
    private async Task DrainCarrierCargoAtShutdownAsync()
    {
        if (journalMonitor is null || IsDiagnosticReplay)
        {
            return;
        }
        // Producers and consumed projections have stopped. Capture the last append with no canceled monitor token.
        await journalUpdateGate.WaitAsync(CancellationToken.None);
        try
        {
            try
            {
                JournalMonitorUpdate update = await journalMonitor.PollAsync(CancellationToken.None);
                await journalProjections.CaptureCargoAsync(update);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                applicationLogService?.Append(
                    "The final journal append could not be read at shutdown: " + exception.Message
                );
            }
            finally
            {
                using var cargoShutdown = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await Colonization.FlushFleetCarrierCargoAsync(cargoShutdown.Token);
            }
        }
        finally
        {
            journalUpdateGate.Release();
        }
    }

    /// <summary>Drains journal work, saves workspace continuity, backs up the profile and releases owned services.</summary>
    public async ValueTask DisposeAsync()
    {
        Task drain;
        lock (journalUpdateLifetime)
        {
            if (disposed)
            {
                return;
            }
            Volatile.Write(ref disposed, true);
            if (journalUpdateUsers == 0)
            {
                drain = Task.CompletedTask;
            }
            else
            {
                journalUpdatesDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                drain = journalUpdatesDrained.Task;
            }
        }
        await drain;
        List<Exception> failures = [];

        await TryDisposeAsync(failures, () => new ValueTask(DrainCarrierCargoAtShutdownAsync()));
        TryDispose(failures, SaveWorkspaceContinuity);
        await TryDisposeAsync(failures, () => new ValueTask(Route.FlushWorkspaceAsync()));
        await TryDisposeAsync(failures, () => new ValueTask(FleetCarrierRoute.FlushWorkspaceAsync()));
        await TryDisposeAsync(failures, () => new ValueTask(SquadronCarrierRoute.FlushWorkspaceAsync()));
        TryDispose(failures, CancelSystemBodyDataRequest);
        await TryDisposeAsync(failures, () => new ValueTask(PendingSystemBodyDataLoad));
        await TryDisposeAsync(failures, () => new ValueTask(firstFootfallInferenceCancellation.CancelAsync()));
        TryDispose(failures, DisposeFirstFootfall);
        await ownedCleanup.DisposeAllAsync(failures);
        if (!profileSyncDetached)
        {
            if (!IsDiagnosticReplay)
            {
                await TryDisposeAsync(failures, () => new ValueTask(ProfileSync.ShutdownAsync()));
            }

            TryDispose(failures, ProfileSync.Dispose);
        }
        ThrowDisposalFailures(failures);
    }

    private static void TryDispose(List<Exception> failures, Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private static async Task TryDisposeAsync(List<Exception> failures, Func<ValueTask> cleanup)
    {
        try
        {
            await cleanup();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private void RegisterOwnedFirstFootfallCleanup(IFirstFootfallInferenceService? provided)
    {
        if (provided is null)
        {
            ownedCleanup.Add(DisposeFirstFootfall);
        }
    }

    private IInaraPublisher CreateInaraPublisher(IInaraPublisher? provided, HttpClient? externalNetworkClient)
    {
        if (provided is not null)
        {
            return provided;
        }
        var created = new InaraPublisher(
            PublicationSoftwareVersion,
            httpClient: externalNetworkClient,
            log: message => applicationLogService?.Append(message),
            acceptedEventLog: new InaraAcceptedEventLog(
                Path.Combine(AppDataPaths.DataDirectory, "logs", "inara-accepted.txt")
            ),
            outboxDirectory: JournalUploadStorageDirectory
        );
        ownedCleanup.Add(() => StopPublisherAsync(created.StopAsync));
        return created;
    }

    private IEdsmPublisher CreateEdsmPublisher(IEdsmPublisher? provided, HttpClient? externalNetworkClient)
    {
        if (provided is not null)
        {
            return provided;
        }
        var created = new EdsmPublisher(
            PublicationSoftwareVersion,
            httpClient: externalNetworkClient,
            log: message => applicationLogService?.Append(message),
            outboxDirectory: JournalUploadStorageDirectory
        );
        ownedCleanup.Add(() => StopPublisherAsync(created.StopAsync));
        return created;
    }

    private IVoxStellarPublisher CreateVoxStellarPublisher(
        IVoxStellarPublisher? provided,
        HttpClient? externalNetworkClient
    )
    {
        return provided
            ?? new VoxStellarPublisher(
                PublicationSoftwareVersion,
                IsDiagnosticReplay ? string.Empty : VoxStellarSharedKeyProvider.GetSharedKey(),
                new VoxStellarPublisherOptions
                {
                    Client = externalNetworkClient,
                    Log = message => applicationLogService?.Append(message),
                    OutboxDirectory = JournalUploadStorageDirectory,
                }
            );
    }

    private void RegisterProvidedOnlineCleanup(MainWindowOnlineInputs online)
    {
        if (online.InaraPublisher is { } providedInaraPublisher)
        {
            ownedCleanup.Add(() => StopPublisherAsync(providedInaraPublisher.StopAsync));
        }
        if (online.EdsmPublisher is { } providedEdsmPublisher)
        {
            ownedCleanup.Add(() => StopPublisherAsync(providedEdsmPublisher.StopAsync));
        }
        ownedCleanup.Add(online.EddnPublisher as IDisposable);
        ownedCleanup.Add(online.EdAstroPublisher);
        ownedCleanup.Add(online.VoxStellarPublisher as IDisposable);
    }

    private void DisposeFirstFootfall()
    {
        if (firstFootfallDisposed)
        {
            return;
        }
        firstFootfallDisposed = true;
        firstFootfallInferenceService?.Dispose();
    }

    private void DisposeProvidedFirstFootfall(IFirstFootfallInferenceService? provided)
    {
        if (firstFootfallDisposed)
        {
            return;
        }
        firstFootfallDisposed = true;
        provided?.Dispose();
    }

    private static async ValueTask StopPublisherAsync(Func<CancellationToken, Task> stopAsync)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await stopAsync(cancellation.Token);
    }

    private static void ThrowDisposalFailures(List<Exception> failures)
    {
        if (failures.Count == 0)
        {
            return;
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        throw new AggregateException("One or more main-window resources failed to dispose.", failures);
    }

    /// <summary>Applies saved EDAstro consent immediately to the delivery module.</summary>
    private void OnEdAstroUploadEnabledChanged(bool enabled) => edAstroPublisher.SetEnabled(enabled);

    private void OnEddnUploadEnabledChanged(bool enabled)
    {
        eddnPublisher.SetEnabled(enabled);
    }

    private string? GetConvertedScreenshotDirectory(string systemName) =>
        Path.IsPathFullyQualified(ScreenshotProcessing.TargetFolder)
            ? ScreenshotProcessingService.GetSystemFolderPath(ScreenshotProcessing.TargetFolder, systemName)
            : null;

    private void OnScreenshotProcessingChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        Guardian.RefreshAerialGuidance();
        if (eventArgs.PropertyName == nameof(ScreenshotProcessingViewModel.TargetFolder))
        {
            Guardian.RefreshScreenshotAvailability();
            Journey.RefreshScreenshotAvailability();
        }
    }

    /// <summary>Pauses shared-data consumers and journal delivery when multiple game windows make attribution ambiguous.</summary>
    private void OnCommanderInstancesPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName != nameof(CommanderInstancesViewModel.HasMultipleGameWindows))
        {
            return;
        }

        bool hasMultipleGameWindows = CommanderInstances.HasMultipleGameWindows;
        SetSharedCargoSuppressed(hasMultipleGameWindows);
        bool ambiguous = !journalSources.CanUseSource(CommanderInstances.AvailableGameWindowCount);
        if (ambiguous)
        {
            NhoeTelemetry.ObserveJournal(null);
        }
        eddnPublisher.SetCompanionDataAllowed(!ambiguous && !IsDiagnosticReplay);
        OnPropertyChanged(nameof(IsSharedCargoSuppressed));
    }

    /// <summary>Retains shared-data suppression while allowing Raven's independently verified commander sources.</summary>
    private void SetSharedCargoSuppressed(bool value)
    {
        if (value)
        {
            awaitFreshCargoSnapshot = true;
            cargoInventoryState.Reset(null);
            latestCargo = null;
            latestShipLocker = null;
            Guardian.ClearCargo();
        }

        FrontierProfile.UpdateLocalInventory(latestCargo, latestShipLocker, isSuppressed: value);

        DockToDock.SetSharedCargoSuppressed(value);
        Colonization.SetSharedCargoSuppressed(
            value && !journalSources.CanUseSource(CommanderInstances.AvailableGameWindowCount)
        );
    }

    private void OnQuestCoordinatorChanged(object? sender, EventArgs eventArgs)
    {
        UpdateQuestOverlayPresentation(questRuntimeCoordinator.Snapshot, questSettingsStore.LoadEnabled());
        OnPropertyChanged(nameof(Quests));
        OnPropertyChanged(nameof(QuestUnreadMessageCount));
    }

    private void UpdateQuestOverlayPresentation(IReadOnlyList<QuestRuntimeSnapshot> quests, bool enabled)
    {
        QuestIndicator.Update(quests, latestStatus, enabled, journalState.MusicTrack);
        HumanSite.UpdateQuests(quests);
        string[] tags = enabled ? quests.SelectMany(quest => quest.Tags).ToArray() : [];
        GalaxyMap.UpdateQuestTags(tags);
        JumpInfo.UpdateQuestTags(tags);
        StationInfo.UpdateQuestTags(tags);
    }

    private void OnBiologyRewardsChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(BiologyRewardSettingsViewModel.Thresholds))
        {
            SystemSurvey.UpdateBiologyRewardThresholds(BiologyRewards.Thresholds);
        }
    }

    private async void OnMineMapPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (Volatile.Read(ref disposed) || eventArgs.PropertyName != nameof(MineMapViewModel.ActiveLiveSurvey))
        {
            return;
        }

        try
        {
            await Mining.ApplyMineMapSurveyAsync(MineMap.ActiveLiveSurvey).ConfigureAwait(true);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref disposed))
        {
            // Shutdown can dispose the mining model after a final map notification was queued.
        }
    }

    private async void OnFrontierProfilePropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (
            Volatile.Read(ref disposed)
            || eventArgs.PropertyName
                is not (
                    nameof(CommanderProfileViewModel.Snapshot)
                    or nameof(CommanderProfileViewModel.IsViewingJournalCommander)
                )
        )
        {
            return;
        }

        if (GetRouteCarrierSnapshot() is not { } snapshot)
        {
            return;
        }

        try
        {
            await FleetCarrierRoute.ApplyCarrierAccountSnapshotAsync(snapshot).ConfigureAwait(true);
            await SquadronCarrierRoute.ApplyCarrierAccountSnapshotAsync(snapshot).ConfigureAwait(true);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref disposed))
        {
            // Shutdown can dispose route dependencies after a final profile update was queued.
        }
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
