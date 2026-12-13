using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Settlements;
using SrvSurvey.Core.Storage;
using SrvSurvey.Core.Updates;
using SrvSurvey.Desktop;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Runtime;

internal sealed record DesktopStartup(string[] Arguments, ApplicationLogService? ApplicationLog)
{
    internal AppDataPaths? AppDataPathsOverride { get; init; }

    /// <summary>Borrows an isolated network boundary for composed hosts, including commander replacements.</summary>
    internal HttpClient? ExternalNetworkClient { get; init; }

    internal bool AllowPlatformJournalDiscovery { get; init; } = true;

    internal bool EnableGlobalInputServices { get; init; } = true;

    internal Func<IGameWindowTracker>? GameWindowTrackerFactory { get; init; }

    internal IControllerDeviceProvider? ControllerDeviceProvider { get; init; }

    internal IEliteGameProcessDetector? EliteGameProcessDetector { get; init; }

    internal Func<
        string,
        SrvSurvey.Desktop.Platform.Frontier.IFrontierAccountService
    >? FrontierAccountServiceFactory { get; init; }

    internal DiagnosticReplayContext? DiagnosticReplay { get; init; }

    internal bool BringMainWindowToFront { get; init; }

    internal bool IsCommanderSwitch { get; init; }

    internal CommanderSwitchWindowState? CommanderSwitchWindowState { get; init; }

    internal Action<DesktopStartupCheckpoint>? Checkpoint { get; init; }

    internal Action<DesktopRuntime>? OnRuntimeReplaced { get; init; }

    internal Func<SrvSurvey.Desktop.Platform.Overlay.IGameWindowSwitcher>? GameWindowSwitcherFactory { get; init; }

    internal SrvSurvey.Desktop.ProfileSync.ProfileSyncService? ProfileSyncService { get; init; }

    internal SrvSurvey.Desktop.Platform.CommanderClaimLease? CommanderClaimLease { get; init; }

    internal IReadOnlyDictionary<string, JournalCheckpoint>? CommanderJournalCheckpoints { get; init; }

    internal JournalBaselineSnapshot? CommanderJournalBaseline { get; init; }

    internal JournalSwitchResume? CommanderSwitchJournalResume { get; init; }

    internal ReleaseUpdateSessionState? ReleaseUpdateSessionState { get; init; }

    internal Task<ReleaseUpdateSessionState>? PendingReleaseUpdateCheck { get; init; }

    internal ReferenceDataUpdateSessionState? ReferenceDataUpdateSessionState { get; init; }

    internal Task<ReferenceDataUpdateSessionState>? PendingReferenceDataRefresh { get; init; }
}

internal sealed partial class DesktopRuntime
{
    private HttpClient? externalNetworkClientOverride;
    private bool allowPlatformJournalDiscovery = true;
    private bool enableGlobalInputServices = true;
    private Func<IGameWindowTracker>? gameWindowTrackerFactory;
    private IControllerDeviceProvider? controllerDeviceProvider;
    private IEliteGameProcessDetector? eliteGameProcessDetector;
    private Func<string, SrvSurvey.Desktop.Platform.Frontier.IFrontierAccountService>? frontierAccountServiceFactory;
    // Production phases dispose these resources through failure-isolating
    // helpers. CA2213 cannot follow that delegated ownership boundary.
#pragma warning disable CA2213
    private GuardianOverlayCoordinator? guardianOverlayCoordinator;
    private PosixSignalRegistration? linuxTerminationRegistration;
    private ColonizationCommodityOverlayCoordinator? colonizationCommodityOverlayCoordinator;
    private ColonizationWishListOverlayCoordinator? colonizationWishListOverlayCoordinator;
    private SphericalSearchOverlayCoordinator? sphericalSearchOverlayCoordinator;
    private JumpInfoOverlayCoordinator? jumpInfoOverlayCoordinator;
    private RouteBioOverlayCoordinator? routeBioOverlayCoordinator;
    private FleetCarrierRouteOverlayCoordinator? fleetCarrierRouteOverlayCoordinator;
    private FleetCarrierRouteOverlayCoordinator? squadronCarrierRouteOverlayCoordinator;
    private FleetCarrierJumpCountdownCoordinator? fleetCarrierJumpCountdownCoordinator;
    private FleetCarrierJumpCountdownCoordinator? squadronCarrierJumpCountdownCoordinator;
    private MiningActivityOverlayCoordinator? miningActivityOverlayCoordinator;
    private SurfaceMiningOverlayCoordinator? surfaceMiningOverlayCoordinator;
    private MineMapOverlayCoordinator? mineMapOverlayCoordinator;
    private MiningDetectionCoordinator? miningDetectionCoordinator;
    private GroundTargetOverlayCoordinator? groundTargetOverlayCoordinator;
    private CombatOverlayCoordinator? combatOverlayCoordinator;
    private StationInfoOverlayCoordinator? stationInfoOverlayCoordinator;
    private HumanSiteOverlayCoordinator? humanSiteOverlayCoordinator;
    private SystemSurveyOverlayCoordinator? systemSurveyOverlayCoordinator;
    private QuestIndicatorOverlayCoordinator? questIndicatorOverlayCoordinator;
    private NotificationOverlayCoordinator? notificationOverlayCoordinator;
    private PulseOverlayCoordinator? pulseOverlayCoordinator;
    private StreamOverlayCoordinator? streamOverlayCoordinator;
    private VrOverlayCoordinator? vrOverlayCoordinator;
    private GalaxyMapOverlayCoordinator? galaxyMapOverlayCoordinator;
    private ExplorationPoiOverlayCoordinator? explorationPoiOverlayCoordinator;
    private MultiGameCommanderOverlayCoordinator? multiGameCommanderOverlayCoordinator;
    private SystemNotesWindowCoordinator? systemNotesWindowCoordinator;
    private ColonizationProjectPreviewWindowCoordinator? colonizationProjectPreviewWindowCoordinator;
    private RouteWindowCoordinator? routeWindowCoordinator;
    private RouteWindowCoordinator? fleetCarrierRouteWindowCoordinator;
    private RouteWindowCoordinator? squadronCarrierRouteWindowCoordinator;
    private BiologyPredictionsWindowCoordinator? biologyPredictionsWindowCoordinator;
    private BiologyCodexWindowCoordinator? biologyCodexWindowCoordinator;
    private BiologyCodexBingoWindowCoordinator? biologyCodexBingoWindowCoordinator;
    private ErrorReportWindowCoordinator? errorReportWindowCoordinator;
    private GlobalKeyboardHookService? globalKeyboardHookService;
    private GlobalControllerInputService? globalControllerInputService;
    private VrControllerInputService? vrControllerInputService;
    private OverlayPresentationSession? overlayPresentationSession;
    private DesktopOverlayController? overlayController;
    private MainWindowViewModel? mainViewModel;
    private MainWindow? mainWindow;
    private ApplicationLogService? applicationLogService;
    private ApplicationInstanceManager? applicationInstanceManager;
    private WindowChromeThemeCoordinator? windowChromeThemeCoordinator;
    private IDisposable? diagnosticNetworkClientOwnership;
    private DiagnosticReplayContext? diagnosticReplayContext;
    private SrvSurvey.Desktop.ProfileSync.ProfileSyncService? unownedProfileSyncService;
    private CommanderClaimLease? unownedCommanderClaimLease;
    private readonly CancellationTokenSource releaseHistoryCleanupCancellation = new();
#pragma warning restore CA2213
    private readonly ReleaseUpdateHistoryCleanupCoordinator releaseHistoryCleanup = new();
    private readonly Lock waylandScreenSharePromptGate = new();
    private Task? releaseHistoryCleanupTask;
    private Task<bool>? waylandScreenSharePromptTask;
    private GlobalInputSettingsViewModel? globalInputSettings;
    private IGameTextInputService? gameTextInputService;
    private readonly JournalMonitorSession journalMonitorSession = new();
    private Application? hostApplication;
    private IClassicDesktopStyleApplicationLifetime? hostDesktop;
    private AppDataPaths? startupAppDataPaths;
    private Action<DesktopRuntime>? onRuntimeReplaced;
    private Func<IGameWindowSwitcher>? gameWindowSwitcherFactory;
    private Dictionary<string, JournalCheckpoint> commanderJournalCheckpoints = new(StringComparer.OrdinalIgnoreCase);
    private JournalBaselineSnapshot? commanderJournalBaseline;
    private bool isCommanderSwitchStartup;
    private bool releaseUpdateStateRestored;
    private bool referenceDataUpdateStateRestored;
    private bool journalMonitorStarted;
    private string[] originalStartupArguments = [];

    private static (CommanderProfileViewModel? Profile, string? Status) CreateDiagnosticProfile(
        DiagnosticReplayContext? replay
    ) =>
        replay is null
            ? (null, null)
            : (
                new CommanderProfileViewModel(new DiagnosticReplayFrontierAccountService()),
                $"Diagnostic replay: {replay.Commander.Name} ({replay.Commander.FrontierId}); external effects disabled."
            );

    private bool ShouldKeepOverlaysVisible() =>
        mainViewModel is { } current
        && (
            current.OverlayBehavior.KeepWhenGameLosesFocus
            || current.OverlayInteraction.IsEditing
            || current.OverlayInteraction.IsLiveInteractionEnabled
        );

    /// <summary>Composes desktop services, settings, and capture dependencies at startup.</summary>
    private void InitializeDesktopApplication(
        Application application,
        IClassicDesktopStyleApplicationLifetime desktop,
        DesktopStartup startup
    )
    {
        hostApplication = application;
        hostDesktop = desktop;
        onRuntimeReplaced = startup.OnRuntimeReplaced;
        gameWindowSwitcherFactory = startup.GameWindowSwitcherFactory;
        isCommanderSwitchStartup = startup.IsCommanderSwitch;
        commanderJournalCheckpoints = startup.CommanderJournalCheckpoints is null
            ? new Dictionary<string, JournalCheckpoint>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, JournalCheckpoint>(
                startup.CommanderJournalCheckpoints,
                StringComparer.OrdinalIgnoreCase
            );
        commanderJournalBaseline = startup.CommanderJournalBaseline;
        unownedProfileSyncService = startup.ProfileSyncService;
        unownedCommanderClaimLease = startup.CommanderClaimLease;
        DiagnosticReplayContext? diagnosticReplay = startup.DiagnosticReplay;
        originalStartupArguments = startup.Arguments.ToArray();
        diagnosticReplayContext = diagnosticReplay;
        HttpClient? externalNetworkClient = DiagnosticReplayContext.CreateNetworkClient(diagnosticReplay);
        diagnosticNetworkClientOwnership = externalNetworkClient;
        externalNetworkClientOverride = startup.ExternalNetworkClient;
        allowPlatformJournalDiscovery = startup.AllowPlatformJournalDiscovery;
        enableGlobalInputServices = startup.EnableGlobalInputServices;
        gameWindowTrackerFactory = startup.GameWindowTrackerFactory;
        controllerDeviceProvider = startup.ControllerDeviceProvider;
        eliteGameProcessDetector = startup.EliteGameProcessDetector;
        frontierAccountServiceFactory = startup.FrontierAccountServiceFactory;
        externalNetworkClient ??= externalNetworkClientOverride;
        AppDataPaths appDataPaths = startup.AppDataPathsOverride ?? AppDataPaths.ResolveCurrent();
        Func<CancellationToken, Task<bool>> confirmWaylandScreenShare = cancellationToken =>
            ConfirmWaylandScreenShareAsync(desktop, cancellationToken);
        ApplicationLogService applicationLog =
            startup.ApplicationLog ?? new ApplicationLogService(appDataPaths.DataDirectory);
        applicationLogService = applicationLog;
        MigrateLegacyStateIfNeeded(diagnosticReplay, startup.IsCommanderSwitch, appDataPaths, applicationLog);

        string? configuredJournalDirectory =
            diagnosticReplay?.JournalDirectory ?? StartupOptions.GetJournalDirectory(startup.Arguments);
        var commanderPreferenceStore = new CommanderPreferenceSettingsStore(appDataPaths.SharedUiSettingsPath);
        CommanderPreferenceResolution commanderPreferenceResolution = ResolveCommanderPreference(
            diagnosticReplay,
            startup.Arguments,
            commanderPreferenceStore,
            appDataPaths.DataDirectory
        );
        LogCommanderPreferenceStatusIfNeeded(commanderPreferenceResolution, startup.IsCommanderSwitch, applicationLog);

        CommanderStartupTarget commanderTarget = ResolveCommanderStartupTarget(
            diagnosticReplay,
            startup.Arguments,
            commanderPreferenceResolution,
            appDataPaths
        );
        string? effectiveFrontierId = ResolveEffectiveStartupFrontierId(
            appDataPaths,
            commanderTarget.TargetFrontierId,
            discoverJournalCommander: diagnosticReplay is null,
            configuredJournalDirectory,
            startup.AllowPlatformJournalDiscovery
        );
        CommanderClaimLease? startupCommanderClaim = AcquireStartupCommanderClaim(
            diagnosticReplay,
            appDataPaths,
            effectiveFrontierId,
            startup.CommanderClaimLease
        );
        unownedCommanderClaimLease = startupCommanderClaim;
        appDataPaths = PrepareCommanderSettings(appDataPaths, effectiveFrontierId, applicationLog);
        startupAppDataPaths = appDataPaths;
        ApplyCommanderLocalizationIfSwitched(startup.IsCommanderSwitch, appDataPaths);

        LegacyOverlayTheme overlayTheme = LoadOverlayTheme(appDataPaths, applicationLog);
        var overlayLayoutStore = new LegacyOverlayLayoutStore(
            appDataPaths.OverlaySettingsDirectory,
            message => applicationLog.Append(message)
        );
        LegacyOverlayLayout overlayLayout = LoadOverlayLayout(overlayLayoutStore, applicationLog);

        var themeService = new RavenThemeService(
            application,
            new ThemePreferenceStore(appDataPaths.UiSettingsPath),
            overlayTheme
        );
        themeService.ApplyCurrent();
        themeService.OverlayThemeChanged += (_, _) =>
        {
            OverlayThemeResources.RefreshAll();
        };
        var capabilities = OverlayPlatformCapabilities.DetectCurrent();
        globalInputSettings = new GlobalInputSettingsViewModel(
            new GlobalInputSettingsStore(appDataPaths.UiSettingsPath),
            capabilities,
            startup.ControllerDeviceProvider
        );
        GlobalInputSettingsViewModel inputSettings = globalInputSettings;
        var overlayPresentation = OverlayPresentationSession.CreateCurrent(
            gameWindowTracker: CreateRawGameWindowTracker(),
            registry: null,
            overlayLayout,
            ShouldKeepOverlaysVisible,
            diagnostic =>
                applicationLog.Append(
                    $"Overlay host '{diagnostic.PlotterName}' "
                        + $"{diagnostic.Phase} -> {diagnostic.Health}: "
                        + diagnostic.Status
                ),
            CreateRawGameWindowTracker
        );
        overlayPresentationSession = overlayPresentation;
        applicationLog.Append(
            $"Overlay presentation: {overlayPresentation.Decision.Mode}. " + overlayPresentation.Decision.Reason
        );
        var overlayInteraction = new OverlayInteractionViewModel(
            overlayPresentation.CreatePlatformService(),
            CreateRawGameWindowTracker(),
            overlayLayoutStore,
            overlayLayout,
            editorControlsSettingsStore: new OverlayEditorControlsSettingsStore(appDataPaths.UiSettingsPath)
        );
        using var overlayInteractionOwnership = new MainWindowViewModelStartupResource<OverlayInteractionViewModel>(
            overlayInteraction,
            exception => applicationLog.Append("Main window startup cleanup failed: " + exception.Message)
        );
        gameTextInputService = diagnosticReplay is null ? GameTextInputService.CreateCurrent() : null;
        startup.Checkpoint?.Invoke(DesktopStartupCheckpoint.OverlayInfrastructureReady);
        IFirstFootfallInferenceService firstFootfallInferenceService = diagnosticReplay is null
            ? FirstFootfallInferenceService.CreateCurrent(
                confirmWaylandScreenShare,
                message => applicationLog.Append(message)
            )
            : new UnavailableFirstFootfallInferenceService();
        var canonnHumanSiteClient = new CanonnHumanSiteClient(externalNetworkClient);
        (CommanderProfileViewModel? Profile, string? Status) replayProfile = CreateDiagnosticProfile(diagnosticReplay);
        using var mainViewModelStartup = new MainWindowViewModelStartup(
            configuredJournalDirectory,
            new MainWindowFoundationInputs
            {
                ThemeService = themeService,
                ProfileSyncService = startup.ProfileSyncService,
                AppDataPaths = appDataPaths,
                InputSettings = inputSettings,
                ApplicationLogService = applicationLog,
                TargetFrontierId = effectiveFrontierId,
                CommanderClaimLease = startupCommanderClaim,
                CommanderJournalBaseline = commanderJournalBaseline,
                CommanderSwitchJournalResume = startup.CommanderSwitchJournalResume,
                AllowAutomaticCommanderSwitch = commanderTarget.AllowAutomaticCommanderSwitch,
                SuppressInitialOtherCommanderSwitch = commanderTarget.SuppressInitialOtherCommanderSwitch,
                CommanderPreferenceSettingsStore = commanderPreferenceStore,
                CommanderPreferenceCommandLineOverride = commanderPreferenceResolution.IsCommandLineOverride,
                CommanderPreferenceInitialStatus = commanderPreferenceResolution.StatusMessage,
                FrontierProfile = replayProfile.Profile,
                FrontierAccountServiceFactory = startup.FrontierAccountServiceFactory,
                IsDiagnosticReplay = diagnosticReplay is not null,
                AllowPlatformJournalDiscovery = startup.AllowPlatformJournalDiscovery,
                DiagnosticReplayStatus = replayProfile.Status,
                ExternalNetworkClient = externalNetworkClient,
                ReplayViewportProvider = CaptureReplayViewport,
            },
            new MainWindowOverlayInputs
            {
                OverlayLayoutStore = overlayLayoutStore,
                OverlayLayout = overlayLayout,
                OverlayInteraction = overlayInteractionOwnership.Transfer(),
                ScreenshotProcessingService = diagnosticReplay is null
                    ? null
                    : new DiagnosticReplayScreenshotProcessingService(),
            },
            new MainWindowExplorationInputs
            {
                FirstFootfallInferenceService = firstFootfallInferenceService,
                SystemBodyDataClient = new SystemBodyDataClient(externalNetworkClient),
                EliteGameProcessDetector = startup.EliteGameProcessDetector,
            },
            new MainWindowTravelInputs
            {
                GameWindowSwitcher = diagnosticReplay is null
                    ? startup.GameWindowSwitcherFactory?.Invoke()
                    : new DiagnosticReplayGameWindowSwitcher(),
            },
            new MainWindowOnlineInputs
            {
                CanonnHumanSiteClient = canonnHumanSiteClient,
                CanonnHumanSitePublisher = canonnHumanSiteClient,
            }
        );
        startup.Checkpoint?.Invoke(DesktopStartupCheckpoint.MainViewModelDependenciesReady);
        mainViewModel = MainWindowViewModelFactory.Create(mainViewModelStartup);
        unownedProfileSyncService = null;
        unownedCommanderClaimLease = null;
        MainWindowViewModel viewModel = mainViewModel;
        overlayPresentation.ConfigureWindowManagement(
            viewModel.OverlayBehavior.BypassWindowManagement,
            message => applicationLog.Append(message)
        );
        mainWindow = new MainWindow(viewModel);
        viewModel.ExplorationPois.UseActions(
            WriteClipboardAsync,
            async uri => await mainWindow.Launcher.LaunchUriAsync(uri)
        );
        windowChromeThemeCoordinator = new WindowChromeThemeCoordinator(mainWindow, themeService);
        mainWindow.Opened += HandleMainWindowOpened;
        AttachMainWindow(mainWindow);
        if (diagnosticReplay is null)
        {
            viewModel.ProfileImportPreparing += StopJournalMonitorForProfileImportAsync;
            viewModel.BoxelClipboard.SetWriter(WriteClipboardAsync);
            viewModel.FrontierProfile.AuthorizationCallbackReceived += HandleFrontierAuthorizationCallback;
            viewModel.ReferenceDataUpdates.SetRestartHandler(() =>
                RestartApplicationAsync("Published reference data refreshed")
            );
            viewModel.Localization.SetRestartHandler(() => RestartApplicationAsync("Language preference changed"));
            ConfigureReleaseInstaller(
                viewModel,
                desktop,
                appDataPaths,
                applicationLog,
                StartupOptions.ForRestart(startup.Arguments, appDataPaths.SettingsFrontierId)
            );
            if (startup.PendingReleaseUpdateCheck is { } pendingReleaseCheck)
            {
                viewModel.ReleaseUpdates.TryRestoreSessionState(startup.ReleaseUpdateSessionState);
                _ = viewModel.ReleaseUpdates.AttachPendingCheckAsync(
                    pendingReleaseCheck,
                    releaseHistoryCleanupCancellation.Token
                );
                releaseUpdateStateRestored = true;
            }
            else
            {
                releaseUpdateStateRestored = viewModel.ReleaseUpdates.TryRestoreSessionState(
                    startup.ReleaseUpdateSessionState
                );
            }

            if (startup.PendingReferenceDataRefresh is { } pendingReferenceRefresh)
            {
                viewModel.ReferenceDataUpdates.TryRestoreSessionState(startup.ReferenceDataUpdateSessionState);
                _ = viewModel.ReferenceDataUpdates.AttachPendingRefreshAsync(
                    pendingReferenceRefresh,
                    releaseHistoryCleanupCancellation.Token
                );
                referenceDataUpdateStateRestored = true;
            }
            else
            {
                referenceDataUpdateStateRestored = viewModel.ReferenceDataUpdates.TryRestoreSessionState(
                    startup.ReferenceDataUpdateSessionState
                );
            }
            viewModel.ProfileImportCompleted += RestartAfterProfileImportAsync;
            viewModel.JournalSettings.RestartRequested += RestartAfterJournalChangeAsync;
            viewModel.ProfileSync.RestartRequested += RestartAfterJournalChangeAsync;
            viewModel.CommanderPreference.RestartRequested += RestartAfterCommanderPreferenceChangeAsync;
            viewModel.AutomaticCommanderSwitchRequested += HandleAutomaticCommanderSwitchRequested;
            viewModel.SetJournalCommandPlatformServices(
                directory => mainWindow.Launcher.LaunchDirectoryInfoAsync(directory),
                () => RequestShutdownOnUiThreadAsync(DesktopShutdownReason.JournalCommand, CancellationToken.None),
                WriteClipboardAsync
            );
        }
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var errorReports = new ErrorReportWindowCoordinator(
            mainWindow,
            applicationLog,
            () => viewModel.CurrentJournalPath,
            () =>
            {
                viewModel.ShowDiagnostics();
                mainWindow.Activate();
            }
        );
        errorReportWindowCoordinator = errorReports;
        Dispatcher.UIThread.UnhandledException += HandleUiException;
        TaskScheduler.UnobservedTaskException += HandleUnobservedTaskException;
        DesktopOverlayController.PreparePresentation(viewModel, OverlayWindowRegistry.Shared);
        startup.Checkpoint?.Invoke(DesktopStartupCheckpoint.MainWindowReady);
        systemNotesWindowCoordinator = new SystemNotesWindowCoordinator(viewModel.SystemNotes, mainWindow);
        colonizationProjectPreviewWindowCoordinator = new ColonizationProjectPreviewWindowCoordinator(
            viewModel.Colonization,
            mainWindow
        );
        routeWindowCoordinator = new RouteWindowCoordinator(viewModel.Route, mainWindow);
        fleetCarrierRouteWindowCoordinator = new RouteWindowCoordinator(viewModel.FleetCarrierRoute, mainWindow);
        fleetCarrierJumpCountdownCoordinator = new FleetCarrierJumpCountdownCoordinator(viewModel.FleetCarrierRoute);
        squadronCarrierJumpCountdownCoordinator = new FleetCarrierJumpCountdownCoordinator(
            viewModel.SquadronCarrierRoute
        );
        squadronCarrierRouteWindowCoordinator = new RouteWindowCoordinator(viewModel.SquadronCarrierRoute, mainWindow);
        biologyPredictionsWindowCoordinator = new BiologyPredictionsWindowCoordinator(
            viewModel.BiologyPredictions,
            mainWindow
        );
        biologyCodexWindowCoordinator = new BiologyCodexWindowCoordinator(
            viewModel.BiologyCodex,
            mainWindow,
            viewModel.CodexImages,
            externalNetworkClient is null
                ? null
                : new CodexImageCache(
                    () =>
                        new CodexImageLocations(
                            viewModel.CodexImages.EffectiveCacheDirectory,
                            viewModel.CodexImages.EffectiveLocalFloraDirectory
                        ),
                    externalNetworkClient
                )
        );
        biologyCodexBingoWindowCoordinator = new BiologyCodexBingoWindowCoordinator(
            viewModel.CodexBingo,
            mainWindow,
            viewModel.OpenCodexBingoNearestSearchAsync
        );
        sphericalSearchOverlayCoordinator = new SphericalSearchOverlayCoordinator(
            viewModel.Search,
            viewModel.BoxelSearch,
            viewModel.Route,
            overlayPresentation,
            new SphericalSearchOverlayCoordinatorOptions
            {
                SystemNicknames = viewModel.SystemNicknames,
                InputSettings = viewModel.InputSettings,
            }
        );
        guardianOverlayCoordinator = new GuardianOverlayCoordinator(viewModel.Guardian, overlayPresentation);
        jumpInfoOverlayCoordinator = new JumpInfoOverlayCoordinator(
            viewModel.JumpInfo,
            overlayPresentation,
            viewModel.SystemNicknames
        );
        routeBioOverlayCoordinator = new RouteBioOverlayCoordinator(viewModel.Route, overlayPresentation);
        fleetCarrierRouteOverlayCoordinator = new FleetCarrierRouteOverlayCoordinator(
            viewModel.FleetCarrierRoute,
            overlayPresentation
        );
        squadronCarrierRouteOverlayCoordinator = new FleetCarrierRouteOverlayCoordinator(
            viewModel.SquadronCarrierRoute,
            overlayPresentation
        );
        surfaceMiningOverlayCoordinator = new SurfaceMiningOverlayCoordinator(viewModel.Mining, overlayPresentation);
        mineMapOverlayCoordinator = new MineMapOverlayCoordinator(viewModel.MineMap, overlayPresentation);
        miningActivityOverlayCoordinator = new MiningActivityOverlayCoordinator(
            viewModel.MiningWorkspace,
            viewModel.Firegroups,
            overlayPresentation
        );
        miningDetectionCoordinator = new MiningDetectionCoordinator(
            viewModel.Mining,
            CreateRawGameWindowTracker(),
            GameScreenCapture.CreateCurrent(
                enableWaylandPortalFallback: true,
                confirmWaylandScreenShare: confirmWaylandScreenShare,
                log: message => applicationLog.Append(message),
                capturePurpose: "Surface Mining rig detection",
                waylandFeature: WaylandCaptureFeatures.SurfaceMiningRig
            )
        );
        groundTargetOverlayCoordinator = new GroundTargetOverlayCoordinator(
            viewModel.GroundTarget,
            overlayPresentation
        );
        combatOverlayCoordinator = new CombatOverlayCoordinator(viewModel.Combat, overlayPresentation);
        stationInfoOverlayCoordinator = new StationInfoOverlayCoordinator(viewModel.StationInfo, overlayPresentation);
        humanSiteOverlayCoordinator = new HumanSiteOverlayCoordinator(viewModel.HumanSite, overlayPresentation);
        systemSurveyOverlayCoordinator = new SystemSurveyOverlayCoordinator(
            viewModel.SystemSurvey,
            viewModel.SurfaceSurvey,
            overlayPresentation,
            new SystemSurveyOverlayCoordinatorOptions
            {
                CommanderNameProvider = () => viewModel.CommanderName,
                ExobiologyCatalog = viewModel.SystemSurvey.BiologyReferenceCatalog,
                GameScreenCapture = GameScreenCapture.CreateCurrent(
                    enableWaylandPortalFallback: true,
                    confirmWaylandScreenShare: confirmWaylandScreenShare,
                    log: message => applicationLog.Append(message),
                    capturePurpose: "FSS tuning detection",
                    waylandFeature: WaylandCaptureFeatures.FssTuning
                ),
                FssDiagnosticDirectory = Path.Combine(appDataPaths.CacheDirectory, "fss-diagnostics"),
            }
        );
        questIndicatorOverlayCoordinator = new QuestIndicatorOverlayCoordinator(
            viewModel.QuestIndicator,
            overlayPresentation
        );
        notificationOverlayCoordinator = new NotificationOverlayCoordinator(
            viewModel.Notifications,
            overlayPresentation
        );
        pulseOverlayCoordinator = new PulseOverlayCoordinator(viewModel.PulseOverlay, overlayPresentation);
        streamOverlayCoordinator = new StreamOverlayCoordinator(viewModel.StreamOverlay, overlayPresentation);
        vrOverlayCoordinator = new VrOverlayCoordinator(
            viewModel.VrOverlay,
            modeProvider: () => viewModel.CurrentVrOverlayMode
        );
        galaxyMapOverlayCoordinator = new GalaxyMapOverlayCoordinator(viewModel.GalaxyMap, overlayPresentation);
        explorationPoiOverlayCoordinator = new ExplorationPoiOverlayCoordinator(
            viewModel.ExplorationPois,
            overlayPresentation
        );
        multiGameCommanderOverlayCoordinator = new MultiGameCommanderOverlayCoordinator(
            viewModel.CommanderInstances,
            viewModel.OverlayBehavior,
            overlayPresentation,
            () => desktop.Windows.Any(window => window.IsActive)
        );

        colonizationCommodityOverlayCoordinator = new ColonizationCommodityOverlayCoordinator(
            viewModel.Colonization.CommodityOverlay,
            overlayPresentation
        );
        colonizationWishListOverlayCoordinator = new ColonizationWishListOverlayCoordinator(
            viewModel.Colonization.WishList,
            overlayPresentation
        );
        overlayController = new DesktopOverlayController(
            viewModel,
            OverlayWindowRegistry.Shared,
            combatOverlayCoordinator,
            colonizationCommodityOverlayCoordinator,
            ApplyNonCombatOverlaySuppression
        );
        startup.Checkpoint?.Invoke(DesktopStartupCheckpoint.OverlayDependentsReady);
        if (diagnosticReplay is null && startup.EnableGlobalInputServices)
        {
            StartGlobalInputServices(inputSettings, capabilities, viewModel, desktop);
        }
        linuxTerminationRegistration = RegisterLinuxTermination();
        StartReleaseUpdateHistoryCleanupIfNeeded(
            diagnosticReplay,
            startup.IsCommanderSwitch,
            appDataPaths,
            applicationLog
        );
        startup.Checkpoint?.Invoke(DesktopStartupCheckpoint.ProducersReady);
        LogUpdateStartupInitializedIfNeeded(startup.IsCommanderSwitch, applicationLog);
        PresentMainWindow(desktop, mainWindow, appDataPaths, viewModel, applicationLog, startup);
    }

    private readonly record struct CommanderStartupTarget(
        string? TargetFrontierId,
        bool AllowAutomaticCommanderSwitch,
        bool SuppressInitialOtherCommanderSwitch
    );

    private static CommanderStartupTarget ResolveCommanderStartupTarget(
        DiagnosticReplayContext? diagnosticReplay,
        IReadOnlyList<string> arguments,
        CommanderPreferenceResolution preference,
        AppDataPaths appDataPaths
    )
    {
        if (diagnosticReplay is not null)
        {
            return default;
        }

        string? explicitFrontierId = StartupOptions.GetFrontierId(arguments);
        string? instanceFrontierId = StartupOptions.GetInstanceFrontierId(arguments);
        string? preferredFrontierId = CommanderSettingsProfile.NormalizeFrontierId(preference.TargetFrontierId);
        string? targetFrontierId =
            explicitFrontierId ?? instanceFrontierId ?? preferredFrontierId ?? appDataPaths.SettingsFrontierId;
        bool allowAutomatic = explicitFrontierId is null && preferredFrontierId is null;
        return new CommanderStartupTarget(
            targetFrontierId,
            allowAutomatic,
            allowAutomatic && instanceFrontierId is not null
        );
    }

    private static void LogCommanderPreferenceStatusIfNeeded(
        CommanderPreferenceResolution resolution,
        bool isCommanderSwitch,
        ApplicationLogService applicationLog
    )
    {
        if (resolution.StatusMessage is not null && !isCommanderSwitch)
        {
            applicationLog.Append(resolution.StatusMessage);
        }
    }

    private void StartReleaseUpdateHistoryCleanupIfNeeded(
        DiagnosticReplayContext? diagnosticReplay,
        bool isCommanderSwitch,
        AppDataPaths appDataPaths,
        ApplicationLogService applicationLog
    )
    {
        if (diagnosticReplay is null && !isCommanderSwitch)
        {
            releaseHistoryCleanupTask = CleanReleaseUpdateHistoryAsync(
                appDataPaths,
                applicationLog,
                releaseHistoryCleanupCancellation.Token
            );
        }
    }

    private static void LogUpdateStartupInitializedIfNeeded(
        bool isCommanderSwitch,
        ApplicationLogService applicationLog
    )
    {
        if (!isCommanderSwitch && Program.UpdateStartupMode == ApplicationUpdateStartupMode.Confirm)
        {
            applicationLog.Append("Update startup: desktop initialized; waiting for the main window's first frame.");
        }
    }

    private static void ApplyCommanderLocalizationIfSwitched(bool isCommanderSwitch, AppDataPaths appDataPaths)
    {
        if (!isCommanderSwitch)
        {
            return;
        }

        string language = LocalizationSettingsStore.ResolveCurrent(appDataPaths);
        SrvSurvey.Desktop.Localization.LocalizationCatalog.Initialize(language);
        SrvSurvey.Desktop.Localization.LocalizationCatalog.ApplyCulture(language);
    }

    private void PresentMainWindow(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        AppDataPaths appDataPaths,
        MainWindowViewModel viewModel,
        ApplicationLogService applicationLog,
        DesktopStartup startup
    )
    {
        bool needsStartupUpdateConfirmation =
            startup.DiagnosticReplay is null
            && (!startup.IsCommanderSwitch || ApplicationUpdateBootstrap.HasPendingStartupUpdateAction);
        bool hideToTray = ShouldHideReplacementWindowToTray(
            needsStartupUpdateConfirmation,
            startup.CommanderSwitchWindowState,
            viewModel.DesktopBehavior.MinimizeToTray,
            window.HasTrayIcon
        );
        if (hideToTray)
        {
            desktop.MainWindow = window;
            window.ShowInTaskbar = false;
            StartJournalMonitor();
            return;
        }

        bool bringToFront = startup.CommanderSwitchWindowState is { } preserved
            ? preserved.WasActive && !preserved.WasMinimized
            : startup.BringMainWindowToFront;
        if (startup.CommanderSwitchWindowState is { WasMinimized: true } or { WasActive: false })
        {
            window.ShowActivated = false;
            if (startup.CommanderSwitchWindowState.WasMinimized)
            {
                window.WindowState = WindowState.Minimized;
            }
        }

        ApplicationStartupWindowPresenter.Present(
            desktop,
            window,
            bringToFront,
            needsStartupUpdateConfirmation
                ? () =>
                {
                    if (shutdownTask is null)
                    {
                        ConfirmUpdateReplacementHealth(appDataPaths, viewModel, applicationLog);
                    }
                }
                : null
        );
    }

    internal static bool ShouldHideReplacementWindowToTray(
        bool needsStartupUpdateConfirmation,
        CommanderSwitchWindowState? windowState,
        bool minimizeToTray,
        bool hasTrayIcon
    ) =>
        !needsStartupUpdateConfirmation
        && hasTrayIcon
        && (windowState is { WasHiddenToTray: true } || (windowState is { WasMinimized: true } && minimizeToTray));

    private static string? ResolveEffectiveStartupFrontierId(
        AppDataPaths paths,
        string? targetFrontierId,
        bool discoverJournalCommander,
        string? configuredJournalDirectory,
        bool allowPlatformJournalDiscovery
    )
    {
        string? settingsFrontierId =
            CommanderSettingsProfile.NormalizeFrontierId(targetFrontierId)
            ?? CommanderSettingsProfile.NormalizeFrontierId(paths.SettingsFrontierId);
        if (settingsFrontierId is null && discoverJournalCommander)
        {
            settingsFrontierId = CommanderSettingsProfile.FindLatestJournalFrontierId(
                paths.SharedUiSettingsPath,
                configuredJournalDirectory,
                allowPlatformJournalDiscovery
            );
        }

        return settingsFrontierId;
    }

    /// <summary>Retains commander-specific save paths even when initial migration cannot complete.</summary>
    internal static AppDataPaths PrepareCommanderSettings(
        AppDataPaths paths,
        string? settingsFrontierId,
        ApplicationLogService applicationLog
    )
    {
        paths = paths with { SettingsFrontierId = CommanderSettingsProfile.NormalizeFrontierId(settingsFrontierId) };
        try
        {
            CommanderSettingsProfile.Prepare(paths);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            applicationLog.Append("Commander settings could not be initialized: " + exception.Message);
            applicationLog.Append(
                "Settings remain bound to the commander at '"
                    + paths.OverlaySettingsDirectory
                    + "'; they will not be redirected to the shared profile."
            );
        }

        return paths;
    }

    private void HandleMainWindowOpened(object? sender, EventArgs eventArgs)
    {
        if (mainWindow is { } window)
        {
            window.Opened -= HandleMainWindowOpened;
        }

        StartJournalMonitor();
    }

    private void StartJournalMonitor()
    {
        if (journalMonitorStarted || shutdownTask is not null)
        {
            return;
        }

        journalMonitorStarted = true;
        _ = journalMonitorSession.Start(
            RunJournalMonitorAsync,
            exception => applicationLogService?.Append("Journal monitor stopped unexpectedly: " + exception)
        );
    }

    /// <summary>Starts journal processing while deferring automatic game focus until silent shortcut restoration completes.</summary>
    private async Task RunJournalMonitorAsync(CancellationToken cancellationToken)
    {
        if (mainViewModel is not { } viewModel)
        {
            return;
        }

        if (!viewModel.IsDiagnosticReplay)
        {
            if (!releaseUpdateStateRestored)
            {
                _ = viewModel.ReleaseUpdates.CheckAsync();
            }

            if (!referenceDataUpdateStateRestored)
            {
                _ = viewModel.ReferenceDataUpdates.RefreshAsync();
            }
        }
        await viewModel.RefreshAsync();
        if (!cancellationToken.IsCancellationRequested)
        {
            if (!viewModel.IsDiagnosticReplay && !isCommanderSwitchStartup)
            {
                _ = RequestStartupFocusAfterInputAsync(viewModel, cancellationToken);
            }
            await viewModel.MonitorAsync(cancellationToken: cancellationToken);
        }
    }

    private static CommanderClaimLease? AcquireStartupCommanderClaim(
        DiagnosticReplayContext? diagnosticReplay,
        AppDataPaths appDataPaths,
        string? targetFrontierId,
        CommanderClaimLease? inheritedLease
    )
    {
        if (diagnosticReplay is not null)
        {
            return inheritedLease;
        }

        string? normalized = CommanderSettingsProfile.NormalizeFrontierId(targetFrontierId);
        if (normalized is null)
        {
            return inheritedLease;
        }

        if (
            inheritedLease is not null
            && string.Equals(inheritedLease.FrontierId, normalized, StringComparison.OrdinalIgnoreCase)
        )
        {
            return inheritedLease;
        }

        return CommanderClaimRegistry.TryAcquire(appDataPaths.CacheDirectory, normalized)
            ?? throw new InvalidOperationException(
                string.Concat("Another SrvSurvey instance is already open", " (", normalized, ").")
            );
    }

    private void HandleAutomaticCommanderSwitchRequested(string nextFrontierId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _ = SwitchCommanderAsync(nextFrontierId, isAutomatic: true);
        });
    }

    /// <summary>Lets silent input discovery finish without pausing journal monitoring or forcing focus during shutdown.</summary>
    private async Task RequestStartupFocusAfterInputAsync(MainWindowViewModel viewModel, CancellationToken token)
    {
        try
        {
            await (globalKeyboardHookService?.StartupReady ?? Task.CompletedTask).WaitAsync(token);
            if (!token.IsCancellationRequested)
            {
                _ = viewModel.DesktopBehavior.RequestStartupFocus();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Closing SrvSurvey must not transfer focus after its startup input discovery is canceled.
        }
    }

    private Task StopJournalMonitorForProfileImportAsync()
    {
        return journalMonitorSession.StopAsync();
    }

    private void ConfigureReleaseInstaller(
        MainWindowViewModel viewModel,
        IClassicDesktopStyleApplicationLifetime desktop,
        AppDataPaths appDataPaths,
        ApplicationLogService applicationLog,
        string[] startupArguments
    )
    {
        string? appImagePath = AppImageRuntimeResolver.ResolveCurrentPath();
        applicationInstanceManager = new ApplicationInstanceManager(
            appDataPaths.DataDirectory,
            () => RequestShutdownOnUiThreadAsync(DesktopShutdownReason.RemoteInstanceRequest, CancellationToken.None),
            message => applicationLog.Append(message)
        );
        var installationWorkflow = new ReleaseInstallationWorkflow(
            new ReleaseInstallationWorkflowAdapters(
                new ReleasePackageDownloadService(),
                new ReleasePackageStagingService(),
                new ReleaseInstallationPreparer(historyCleanup: releaseHistoryCleanup),
                new ApplicationUpdateHandoffService(),
                applicationInstanceManager,
                (scan, _, cancellationToken) =>
                    ConfirmMultipleApplicationInstancesAsync(desktop, scan, cancellationToken)
            ),
            new ReleaseInstallationWorkflowContext(
                appDataPaths.DataDirectory,
                AppContext.BaseDirectory,
                startupArguments,
                cancellationToken =>
                    RequestShutdownOnUiThreadAsync(DesktopShutdownReason.UpdateHandoff, cancellationToken),
                appImagePath,
                message => applicationLog.Append(message)
            )
        );
        viewModel.ReleaseUpdates.ConfigureInstallationWorkflow(installationWorkflow);
    }

    private static async Task<bool> ConfirmMultipleApplicationInstancesAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        ApplicationInstanceScan scan,
        CancellationToken cancellationToken
    )
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            return await await Dispatcher.UIThread.InvokeAsync(
                () => ConfirmMultipleApplicationInstancesAsync(desktop, scan, cancellationToken),
                DispatcherPriority.Normal,
                cancellationToken
            );
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (desktop.MainWindow is not Window owner)
        {
            return false;
        }

        var dialog = new MultipleApplicationInstancesDialog(scan.TotalCount, scan.UnverifiedCount);
        return await dialog.ShowDialog<bool>(owner);
    }

    private Task<bool> ConfirmWaylandScreenShareAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        CancellationToken cancellationToken
    )
    {
        lock (waylandScreenSharePromptGate)
        {
            waylandScreenSharePromptTask ??= ShowWaylandScreenSharePromptAsync(desktop, cancellationToken);
            return waylandScreenSharePromptTask;
        }
    }

    private static async Task<bool> ShowWaylandScreenSharePromptAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        CancellationToken cancellationToken
    )
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            return await await Dispatcher.UIThread.InvokeAsync(
                () => ShowWaylandScreenSharePromptAsync(desktop, cancellationToken),
                DispatcherPriority.Normal,
                cancellationToken
            );
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (desktop.MainWindow is not Window owner)
        {
            return false;
        }

        var dialog = new WaylandScreenSharePromptDialog();
        Task<bool> result = dialog.ShowDialog<bool>(owner);
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
            Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible)
                {
                    dialog.Close(false);
                }
            })
        );
        return await result;
    }

    private PosixSignalRegistration? RegisterLinuxTermination()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        return PosixSignalRegistration.Create(
            PosixSignal.SIGTERM,
            context =>
            {
                context.Cancel = true;
                PostShutdownOnUiThread(DesktopShutdownReason.LinuxTermination);
            }
        );
    }

    internal void PostShutdownOnUiThread(DesktopShutdownReason reason)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _ = RequestShutdownAsync(reason);
        });
    }

    private static void MigrateLegacyUiSettings(AppDataPaths appDataPaths, ApplicationLogService applicationLog)
    {
        LegacyUiSettingsMigrationResult settingsMigration = new LegacyUiSettingsMigrator().MigrateIfNeeded(
            appDataPaths
        );
        if (settingsMigration.Migrated)
        {
            applicationLog.Append(
                $"Migrated {settingsMigration.MappedPreferenceCount:N0} legacy UI preferences."
                    + (
                        settingsMigration.PreviousSettingsBackupPath is null
                            ? string.Empty
                            : " Previous settings backup: " + settingsMigration.PreviousSettingsBackupPath
                    )
            );
            return;
        }

        if (settingsMigration.Error is not null)
        {
            applicationLog.Append("Legacy UI settings migration was skipped: " + settingsMigration.Error);
        }
    }

    private static void MigrateLegacyOrganicProfiles(AppDataPaths appDataPaths, ApplicationLogService applicationLog)
    {
        try
        {
            LegacyOrganicProfileMigrationResult organicMigration = new LegacyOrganicProfileMigrator(
                appDataPaths.DataDirectory
            )
                .MigrateAsync()
                .GetAwaiter()
                .GetResult();
            if (organicMigration.Migrated)
            {
                applicationLog.Append(
                    "Migrated retired organic history into legacy-compatible "
                        + $"profile/system data: {organicMigration.MigratedProfileCount:N0} "
                        + $"profile(s), {organicMigration.MigratedBodyCount:N0} body file(s), "
                        + $"{organicMigration.MigratedScanCount:N0} scan(s), and "
                        + $"{organicMigration.MigratedOrganismCount:N0} organism(s)."
                );
            }

            foreach (string error in organicMigration.Errors)
            {
                applicationLog.Append("Legacy organic history was preserved without conversion: " + error);
            }
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            applicationLog.Append(
                "Legacy organic migration was skipped without modifying its " + "source data: " + exception.Message
            );
        }
    }

    private static LegacyOverlayTheme LoadOverlayTheme(AppDataPaths appDataPaths, ApplicationLogService applicationLog)
    {
        LegacyOverlayTheme overlayTheme = new LegacyOverlayThemeStore(
            Path.Combine(appDataPaths.OverlaySettingsDirectory, "theme.json")
        ).Load();
        if (overlayTheme.Error is not null)
        {
            applicationLog.Append(overlayTheme.Error);
        }

        return overlayTheme;
    }

    private static LegacyOverlayLayout LoadOverlayLayout(
        LegacyOverlayLayoutStore overlayLayoutStore,
        ApplicationLogService applicationLog
    )
    {
        LegacyOverlayLayout overlayLayout = overlayLayoutStore.Load();
        if (overlayLayout.Error is not null)
        {
            applicationLog.Append(overlayLayout.Error);
        }

        return overlayLayout;
    }

    /// <summary>Starts platform input sources while suppressing compositor shortcuts during application text entry.</summary>
    private void StartGlobalInputServices(
        GlobalInputSettingsViewModel inputSettings,
        OverlayPlatformCapabilities capabilities,
        MainWindowViewModel viewModel,
        IClassicDesktopStyleApplicationLifetime desktop
    )
    {
        Func<bool> areShortcutsActive = () => AreGlobalInputShortcutsActive(viewModel, desktop);
        Func<bool> suppressShortcuts = () => desktop.Windows.Any(window => window.IsActive) && !areShortcutsActive();
        globalKeyboardHookService = new GlobalKeyboardHookService(
            inputSettings.CurrentSettings,
            capabilities.Host,
            CreateRawGameWindowTracker(),
            areShortcutsActive,
            additionalInput: new(
                SuppressShortcuts: suppressShortcuts,
                OverlayMonitorBounds: () => mainWindow?.GetOverlayMonitorBounds()
            )
        );
        globalControllerInputService = new GlobalControllerInputService(
            inputSettings.CurrentSettings,
            capabilities.Host,
            CreateRawGameWindowTracker(),
            areShortcutsActive,
            suppressShortcuts: suppressShortcuts
        );
        vrControllerInputService = new VrControllerInputService(inputSettings.CurrentSettings, suppressShortcuts);
        globalKeyboardHookService.StatusChanged += (_, _) => PostKeyboardRuntimeStatus(inputSettings);
        globalControllerInputService.StatusChanged += (_, _) => PostControllerRuntimeStatus(inputSettings);

        globalKeyboardHookService.ActionTriggered += (_, eventArgs) => HandleAction(eventArgs);
        inputSettings.KeyboardDetectionResetRequested += HandleKeyboardDetectionReset;
        inputSettings.SetDesktopShortcutSettingsHandler(globalKeyboardHookService.OpenDesktopShortcutSettingsAsync);
        globalControllerInputService.ActionTriggered += (_, eventArgs) => HandleAction(eventArgs);
        vrControllerInputService.ActionTriggered += (_, eventArgs) => HandleAction(eventArgs);
        vrOverlayCoordinator?.SetVrControllerInput(vrControllerInputService);
        inputSettings.SettingsChanged += (_, eventArgs) =>
        {
            globalKeyboardHookService?.Update(eventArgs.Settings);
            globalControllerInputService?.Update(eventArgs.Settings);
            vrControllerInputService?.Update(eventArgs.Settings);
        };
        inputSettings.UpdateRuntimeStatus(globalKeyboardHookService.Status);
        inputSettings.UpdateControllerRuntimeStatus(globalControllerInputService.Status);
        globalKeyboardHookService.Start();
        globalControllerInputService.Start();
    }

    private bool AreGlobalInputShortcutsActive(
        MainWindowViewModel viewModel,
        IClassicDesktopStyleApplicationLifetime desktop
    )
    {
        return mainWindow!.InputContext.AreShortcutsActive
            || (
                (viewModel.OverlayInteraction.IsEditing || viewModel.OverlayInteraction.IsLiveInteractionEnabled)
                && !mainWindow.IsActive
                && desktop.Windows.Any(window => window.IsActive)
            );
    }

    /// <summary>Resets session input detection without changing bindings or desktop approval.</summary>
    private void HandleKeyboardDetectionReset(object? sender, EventArgs args) =>
        globalKeyboardHookService?.ResetDetection();

    /// <summary>Publishes immutable input diagnostics on the UI dispatcher.</summary>
    private void PostKeyboardRuntimeStatus(GlobalInputSettingsViewModel inputSettings)
    {
        string? status = globalKeyboardHookService?.Status;
        if (status is not null)
        {
            KeyboardInputDiagnostics? diagnostics = globalKeyboardHookService?.Diagnostics;
            Dispatcher.UIThread.Post(() =>
            {
                inputSettings.UpdateRuntimeStatus(status);
                if (diagnostics is not null)
                {
                    inputSettings.UpdateKeyboardDiagnostics(diagnostics);
                }
            });
        }
    }

    private void PostControllerRuntimeStatus(GlobalInputSettingsViewModel inputSettings)
    {
        string? status = globalControllerInputService?.Status;
        if (status is not null)
        {
            Dispatcher.UIThread.Post(() => inputSettings.UpdateControllerRuntimeStatus(status));
        }
    }

    /// <summary>Stops desktop services before the application process exits.</summary>
    private void QuiesceDesktopRuntime(DesktopShutdownReason reason)
    {
        if (reason != DesktopShutdownReason.CommanderSwitch)
        {
            DisposeResource(ref linuxTerminationRegistration);
        }
        if (mainWindow is { } window)
        {
            window.Opened -= HandleMainWindowOpened;
            TryCleanup(window.RememberCurrentPositionForShutdown);
            if (
                reason
                is DesktopShutdownReason.Restart
                    or DesktopShutdownReason.UpdateHandoff
                    or DesktopShutdownReason.CommanderSwitch
            )
            {
                TryCleanup(() => overlayController?.SetManualSuppression(true));
            }
        }

        if (mainViewModel is { } viewModel)
        {
            viewModel.InputSettings.KeyboardDetectionResetRequested -= HandleKeyboardDetectionReset;
            viewModel.InputSettings.SetDesktopShortcutSettingsHandler(null);
            viewModel.BoxelClipboard.SetWriter(null);
            viewModel.SetJournalCommandPlatformServices(null, null, null);
            viewModel.ProfileImportPreparing -= StopJournalMonitorForProfileImportAsync;
            viewModel.ProfileImportCompleted -= RestartAfterProfileImportAsync;
            viewModel.JournalSettings.RestartRequested -= RestartAfterJournalChangeAsync;
            viewModel.ProfileSync.RestartRequested -= RestartAfterJournalChangeAsync;
            viewModel.CommanderPreference.RestartRequested -= RestartAfterCommanderPreferenceChangeAsync;
            viewModel.AutomaticCommanderSwitchRequested -= HandleAutomaticCommanderSwitchRequested;
            overlayController?.Dispose();
            overlayController = null;
            viewModel.FrontierProfile.AuthorizationCallbackReceived -= HandleFrontierAuthorizationCallback;
            viewModel.ReferenceDataUpdates.SetRestartHandler(null);
            viewModel.Localization.SetRestartHandler(null);
        }

        Dispatcher.UIThread.UnhandledException -= HandleUiException;
        TaskScheduler.UnobservedTaskException -= HandleUnobservedTaskException;
    }

    private async Task StopDesktopProducersAsync()
    {
        await TryCleanupAsync(journalMonitorSession.StopAsync);
        await TryCleanupAsync(StopReleaseUpdateHistoryCleanupAsync);

        ApplicationInstanceManager? instanceManager = applicationInstanceManager;
        applicationInstanceManager = null;
        if (instanceManager is not null)
        {
            await TryCleanupAsync(() => instanceManager.DisposeAsync().AsTask());
        }

        vrOverlayCoordinator?.SetVrControllerInput(null);
        vrControllerInputService = null;

        GlobalControllerInputService? controllerInput = globalControllerInputService;
        globalControllerInputService = null;
        if (controllerInput is not null)
        {
            await TryCleanupAsync(() => controllerInput.DisposeAsync().AsTask());
        }

        GlobalKeyboardHookService? keyboardInput = globalKeyboardHookService;
        globalKeyboardHookService = null;
        if (keyboardInput is not null)
        {
            await TryCleanupAsync(() => keyboardInput.DisposeAsync().AsTask());
        }
    }

    /// <summary>Disposes the desktop-dependent overlay resources after application producers stop.</summary>
    private Task DisposeDesktopDependentsAsync()
    {
        DisposeResource(ref windowChromeThemeCoordinator);
        if (mainWindow is { } window)
        {
            TryCleanup(window.ReleaseRuntimeDependents);
        }

        DisposeResource(ref multiGameCommanderOverlayCoordinator);
        DisposeResource(ref errorReportWindowCoordinator);
        DisposeResource(ref colonizationCommodityOverlayCoordinator);
        DisposeResource(ref colonizationWishListOverlayCoordinator);
        DisposeResource(ref systemNotesWindowCoordinator);
        DisposeResource(ref colonizationProjectPreviewWindowCoordinator);
        DisposeResource(ref routeWindowCoordinator);
        DisposeResource(ref fleetCarrierRouteWindowCoordinator);
        DisposeResource(ref squadronCarrierRouteWindowCoordinator);
        DisposeResource(ref fleetCarrierJumpCountdownCoordinator);
        DisposeResource(ref squadronCarrierJumpCountdownCoordinator);
        DisposeResource(ref biologyPredictionsWindowCoordinator);
        DisposeResource(ref biologyCodexWindowCoordinator);
        DisposeResource(ref biologyCodexBingoWindowCoordinator);
        DisposeResource(ref sphericalSearchOverlayCoordinator);
        DisposeResource(ref jumpInfoOverlayCoordinator);
        DisposeResource(ref routeBioOverlayCoordinator);
        DisposeResource(ref fleetCarrierRouteOverlayCoordinator);
        DisposeResource(ref squadronCarrierRouteOverlayCoordinator);
        DisposeResource(ref miningActivityOverlayCoordinator);
        DisposeResource(ref surfaceMiningOverlayCoordinator);
        DisposeResource(ref mineMapOverlayCoordinator);
        DisposeResource(ref miningDetectionCoordinator);
        DisposeResource(ref groundTargetOverlayCoordinator);
        DisposeResource(ref combatOverlayCoordinator);
        DisposeResource(ref stationInfoOverlayCoordinator);
        DisposeResource(ref humanSiteOverlayCoordinator);
        DisposeResource(ref questIndicatorOverlayCoordinator);
        DisposeResource(ref notificationOverlayCoordinator);
        DisposeResource(ref pulseOverlayCoordinator);
        DisposeResource(ref streamOverlayCoordinator);
        DisposeResource(ref vrOverlayCoordinator);
        DisposeResource(ref galaxyMapOverlayCoordinator);
        DisposeResource(ref explorationPoiOverlayCoordinator);
        DisposeResource(ref systemSurveyOverlayCoordinator);
        DisposeResource(ref guardianOverlayCoordinator);
        return Task.CompletedTask;
    }

    private async Task DisposeMainViewModelAsync()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        mainViewModel = null;
        if (viewModel is not null)
        {
            await TryCleanupAsync(() => viewModel.DisposeAsync().AsTask());
        }
    }

    private Task DisposeDesktopInfrastructureAsync()
    {
        DisposeResource(ref overlayPresentationSession);
        DisposeResource(ref diagnosticNetworkClientOwnership);
        DisposeResource(ref unownedCommanderClaimLease);
        DisposeResource(ref unownedProfileSyncService);
        diagnosticReplayContext = null;
        TryCleanup(ResetOverlayRegistryState);
        TryCleanup(releaseHistoryCleanupCancellation.Dispose);
        if (activeShutdownReason != DesktopShutdownReason.CommanderSwitch)
        {
            applicationLogService?.Append("Application exit");
        }
        return Task.CompletedTask;
    }

    private static void ResetOverlayRegistryState()
    {
        OverlayWindowRegistry.Shared.ResetSessionState();
    }

    private static CommanderPreferenceResolution ResolveCommanderPreference(
        DiagnosticReplayContext? diagnosticReplay,
        IReadOnlyList<string> startupArguments,
        CommanderPreferenceSettingsStore preferenceStore,
        string dataDirectory
    )
    {
        if (diagnosticReplay is not null)
        {
            return new CommanderPreferenceResolution(
                TargetFrontierId: null,
                IsCommandLineOverride: false,
                StatusMessage: "Diagnostic replay is waiting for commander identity from the imported journal."
            );
        }

        string? commandLineFrontierId = StartupOptions.GetFrontierId(startupArguments);
        return new CommanderPreferenceResolver(preferenceStore, new CommanderProfileCatalog(dataDirectory))
            .ResolveAsync(commandLineFrontierId, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    private static void MigrateLegacyStateIfNeeded(
        DiagnosticReplayContext? diagnosticReplay,
        bool isCommanderSwitch,
        AppDataPaths appDataPaths,
        ApplicationLogService applicationLog
    )
    {
        if (diagnosticReplay is not null || isCommanderSwitch)
        {
            return;
        }

        MigrateLegacyUiSettings(appDataPaths, applicationLog);
        MigrateLegacyOrganicProfiles(appDataPaths, applicationLog);
    }

    private void DisposeResource<T>(ref T? resource)
        where T : class, IDisposable
    {
        T? current = resource;
        resource = null;
        if (current is not null)
        {
            TryCleanup(current.Dispose);
        }
    }

    private void TryCleanup(Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            TryAppendShutdownFailure(exception);
        }
    }

    private async Task TryCleanupAsync(Func<Task> cleanup)
    {
        try
        {
            await cleanup();
        }
        catch (Exception exception)
        {
            TryAppendShutdownFailure(exception);
        }
    }

    private void TryAppendShutdownFailure(Exception exception)
    {
        try
        {
            applicationLogService?.Append("Desktop runtime shutdown failed: " + exception);
        }
        catch
        {
            // Shutdown must continue when logging is unavailable.
        }
    }

    private void TryAppendStartupFailure(Exception exception)
    {
        try
        {
            applicationLogService?.Append("Fatal desktop runtime startup error: " + exception);
        }
        catch
        {
            // Startup rollback still runs when logging is unavailable.
        }
    }

    private static void ConfirmUpdateReplacementHealth(
        AppDataPaths appDataPaths,
        MainWindowViewModel viewModel,
        ApplicationLogService applicationLog
    )
    {
        try
        {
            ApplyPendingUpdateOutcome(appDataPaths, viewModel, applicationLog);
            ConfirmPendingHealthyUpdate(appDataPaths, viewModel, applicationLog);
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or InvalidOperationException
            )
        {
            ApplicationUpdateBootstrap.SetPendingConfirmation(null);
            ApplicationUpdateBootstrap.SetPendingOutcome(null);
            applicationLog.Append("Update replacement health confirmation failed: " + exception.Message);
        }
    }

    private async Task CleanReleaseUpdateHistoryAsync(
        AppDataPaths appDataPaths,
        ApplicationLogService applicationLog,
        CancellationToken cancellationToken
    )
    {
        try
        {
            ReleasePackageCacheCleanupResult cacheResult = await releaseHistoryCleanup
                .CleanPackageCacheAsync(new ReleasePackageCacheCleaner(), appDataPaths.DataDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (cacheResult.DeletedVersions > 0)
            {
                applicationLog.Append(
                    $"Removed {cacheResult.DeletedVersions:N0} stale update cache versions "
                        + $"({cacheResult.DeletedPackageVersions:N0} package, "
                        + $"{cacheResult.DeletedStagedVersions:N0} staged)."
                );
            }

            foreach (string failure in cacheResult.Failures)
            {
                applicationLog.Append("Update cache cleanup retained an inaccessible directory: " + failure);
            }

            ReleaseInstallationPlanCleanupResult planResult = await releaseHistoryCleanup
                .CleanPlansAsync(new ReleaseInstallationPlanCleaner(), appDataPaths.DataDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (planResult.DeletedPlans > 0)
            {
                applicationLog.Append($"Removed {planResult.DeletedPlans:N0} stale installation plans.");
            }

            foreach (string failure in planResult.Failures)
            {
                applicationLog.Append("Installation-plan cleanup retained an inaccessible directory: " + failure);
            }

            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "release-package.json")))
            {
                return;
            }

            ReleaseInstallationCleanupResult installationResult = await releaseHistoryCleanup
                .CleanInstallationAsync(
                    new ReleaseInstallationHistoryCleaner(),
                    AppContext.BaseDirectory,
                    cancellationToken: cancellationToken
                )
                .ConfigureAwait(false);
            if (installationResult.DeletedDirectories > 0)
            {
                applicationLog.Append(
                    $"Removed {installationResult.DeletedDirectories:N0} stale update directories "
                        + $"({installationResult.DeletedBackupDirectories:N0} backup, "
                        + $"{installationResult.DeletedUpdateDirectories:N0} candidate, "
                        + $"{installationResult.DeletedFailedDirectories:N0} failed)."
                );
            }

            foreach (string failure in installationResult.Failures)
            {
                applicationLog.Append("Update history cleanup retained an inaccessible directory: " + failure);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Application shutdown cancels background history cleanup.
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            applicationLog.Append("Update history cleanup could not run: " + exception.Message);
        }
    }

    private async Task StopReleaseUpdateHistoryCleanupAsync()
    {
        await releaseHistoryCleanupCancellation.CancelAsync();
        Task? cleanupTask = releaseHistoryCleanupTask;
        if (cleanupTask is null)
        {
            return;
        }

        releaseHistoryCleanupTask = null;
        try
        {
            await cleanupTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The cancellation request stops any remaining background cleanup.
        }
        finally
        {
            releaseHistoryCleanupCancellation.Dispose();
        }
    }

    private static void ApplyPendingUpdateOutcome(
        AppDataPaths appDataPaths,
        MainWindowViewModel viewModel,
        ApplicationLogService applicationLog
    )
    {
        ReleaseInstallationOutcome? updateOutcome = ApplicationUpdateBootstrap
            .ConsumePendingOutcomeAsync(appDataPaths)
            .GetAwaiter()
            .GetResult();
        if (updateOutcome is null)
        {
            return;
        }

        viewModel.ReleaseUpdates.SetPreviousInstallationOutcome(updateOutcome);
        applicationLog.Append(
            $"Update {updateOutcome.Version} outcome: "
                + updateOutcome.Status
                + (string.IsNullOrWhiteSpace(updateOutcome.Error) ? string.Empty : " - " + updateOutcome.Error)
        );
    }

    private static void ConfirmPendingHealthyUpdate(
        AppDataPaths appDataPaths,
        MainWindowViewModel viewModel,
        ApplicationLogService applicationLog
    )
    {
        ReleaseInstallationHandoffPlan? confirmedUpdate = ApplicationUpdateBootstrap
            .ConfirmPendingHealthyAsync(appDataPaths)
            .GetAwaiter()
            .GetResult();
        if (confirmedUpdate is null)
        {
            return;
        }

        viewModel.ReleaseUpdates.SetPreviousInstallationOutcome(
            new ReleaseInstallationOutcome(
                ReleaseInstallationOutcomeStatus.Installed,
                confirmedUpdate.Preparation.RequestId,
                confirmedUpdate.Preparation.Version,
                DateTimeOffset.UtcNow,
                confirmedUpdate.Preparation.BackupDirectory,
                null,
                null
            )
        );
        applicationLog.Append(
            "Verified update replacement startup: the main window is visible and the UI dispatcher is responding."
        );
    }

    private IGameWindowTracker CreateRawGameWindowTracker()
    {
        return diagnosticReplayContext?.CreateGameWindowTracker()
            ?? gameWindowTrackerFactory?.Invoke()
            ?? GameWindowTracker.CreateCurrent();
    }

    private PixelRect? CaptureReplayViewport()
    {
        using IGameWindowTracker tracker = CreateRawGameWindowTracker();
        GameWindowSnapshot snapshot = tracker.GetSnapshot();
        return snapshot.IsAvailable ? snapshot.ClientBounds : null;
    }

    private void HandleFrontierAuthorizationCallback(object? sender, EventArgs eventArgs)
    {
        mainWindow?.RestoreAndActivate();
    }

    /// <summary>Starts a replacement after shutdown, retaining the commander unless startup preferences must be reselected.</summary>
    private async Task RestartApplicationAsync(string reason, bool preserveCommander = true)
    {
        await RestartAsync(() =>
        {
            new ApplicationRestartService(
                StartupOptions.ForRestart(
                    originalStartupArguments,
                    mainViewModel?.AppDataPaths.SettingsFrontierId,
                    preserveCommander
                )
            ).StartRestartHelper();
            applicationLogService?.Append(
                reason + "; restart helper started and will launch the replacement after this process exits."
            );
        });
    }

    private async Task RequestShutdownOnUiThreadAsync(
        DesktopShutdownReason reason,
        CancellationToken cancellationToken = default
    )
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            await RequestShutdownAsync(reason);
            return;
        }

        Task dispatchedShutdownTask = await Dispatcher.UIThread.InvokeAsync(
            () => RequestShutdownAsync(reason),
            DispatcherPriority.Normal,
            cancellationToken
        );
        await dispatchedShutdownTask;
    }

    private Task RestartAfterProfileImportAsync()
    {
        return RestartApplicationAsync("Profile import verified");
    }

    private Task RestartAfterJournalChangeAsync()
    {
        return RestartApplicationAsync("Journal folder changed");
    }

    /// <summary>Restarts without the retained assignment so the newly saved commander preference can take effect.</summary>
    private Task RestartAfterCommanderPreferenceChangeAsync()
    {
        return RestartApplicationAsync("Commander preference changed", preserveCommander: false);
    }

    private async Task WriteClipboardAsync(string text)
    {
        IClipboard clipboard =
            mainWindow?.Clipboard ?? throw new InvalidOperationException("The desktop clipboard is not available.");
        await clipboard.SetTextAsync(text);
        await clipboard.FlushAsync();
    }

    private async Task<string?> ReadClipboardAsync()
    {
        IClipboard clipboard =
            mainWindow?.Clipboard ?? throw new InvalidOperationException("The desktop clipboard is not available.");
        return await clipboard.TryGetValueAsync(DataFormat.Text);
    }

    private void HandleUiException(object? sender, DispatcherUnhandledExceptionEventArgs eventArgs)
    {
        errorReportWindowCoordinator?.Show(eventArgs.Exception);
        eventArgs.Handled = true;
    }

    private void HandleUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs eventArgs)
    {
        errorReportWindowCoordinator?.Show(eventArgs.Exception);
        eventArgs.SetObserved();
    }

    /// <summary>Applies the shared non-combat suppression decision to every hosted gameplay panel.</summary>
    private void ApplyNonCombatOverlaySuppression(bool suppress)
    {
        jumpInfoOverlayCoordinator?.SetSuppressed(suppress);
        routeBioOverlayCoordinator?.SetSuppressed(suppress);
        fleetCarrierRouteOverlayCoordinator?.SetSuppressed(suppress);
        squadronCarrierRouteOverlayCoordinator?.SetSuppressed(suppress);
        systemSurveyOverlayCoordinator?.SetSuppressed(suppress);
        miningActivityOverlayCoordinator?.SetSuppressed(suppress);
        surfaceMiningOverlayCoordinator?.SetSuppressed(suppress);
        mineMapOverlayCoordinator?.SetSuppressed(suppress);
        groundTargetOverlayCoordinator?.SetSuppressed(suppress);
        guardianOverlayCoordinator?.SetSuppressed(suppress);
        stationInfoOverlayCoordinator?.SetSuppressed(suppress);
        humanSiteOverlayCoordinator?.SetSuppressed(suppress);
        sphericalSearchOverlayCoordinator?.SetSuppressed(suppress);
        colonizationCommodityOverlayCoordinator?.SetSuppressed(suppress);
        colonizationWishListOverlayCoordinator?.SetSuppressed(suppress);
        questIndicatorOverlayCoordinator?.SetSuppressed(suppress);
        notificationOverlayCoordinator?.SetSuppressed(suppress);
        pulseOverlayCoordinator?.SetSuppressed(suppress);
        galaxyMapOverlayCoordinator?.SetSuppressed(suppress);
        explorationPoiOverlayCoordinator?.SetSuppressed(suppress);
        multiGameCommanderOverlayCoordinator?.SetSuppressed(suppress);
    }

    private void HandleAction(GlobalInputActionTriggeredEventArgs eventArgs)
    {
        if (ShortcutCaptureSession.IsActive)
        {
            return;
        }

        Dispatcher.UIThread.Post(async () =>
        {
            MainWindowViewModel? viewModel = mainViewModel;
            MainWindow? window = mainWindow;
            GlobalInputSettingsViewModel? inputSettings = globalInputSettings;
            if (viewModel is null || window is null || inputSettings is null)
            {
                return;
            }

            bool handled = await ExecuteGlobalInputActionAsync(eventArgs.Action);
            inputSettings.ReportAction(eventArgs.Action, handled);
        });
    }

    /// <summary>Dispatches shortcuts, including persistent colonization visibility before generic availability toggles.</summary>
    internal async Task<bool> ExecuteGlobalInputActionAsync(GlobalInputAction action)
    {
        MainWindowViewModel viewModel =
            mainViewModel ?? throw new InvalidOperationException("Main view model is not ready.");
        if (mainWindow is null)
        {
            throw new InvalidOperationException("Main window is not ready.");
        }

        if (overlayController?.TryExecute(action) is bool handled)
        {
            return handled;
        }

        if (GlobalInputActionCatalog.TryGetOverlayPlotterName(action, out string? plotterName))
        {
            return viewModel.OverlayPanelVisibility.Toggle(plotterName);
        }

        return action switch
        {
            GlobalInputAction.MapZoomIn => guardianOverlayCoordinator?.AdjustZoom(zoomIn: true) == true
                || humanSiteOverlayCoordinator?.AdjustZoom(zoomIn: true) == true
                || systemSurveyOverlayCoordinator?.AdjustSurfaceZoom(zoomIn: true) == true,
            GlobalInputAction.MapZoomOut => guardianOverlayCoordinator?.AdjustZoom(zoomIn: false) == true
                || humanSiteOverlayCoordinator?.AdjustZoom(zoomIn: false) == true
                || systemSurveyOverlayCoordinator?.AdjustSurfaceZoom(zoomIn: false) == true,
            GlobalInputAction.MapZoomAuto => guardianOverlayCoordinator?.ResetZoom() == true
                || humanSiteOverlayCoordinator?.ResetZoom() == true
                || systemSurveyOverlayCoordinator?.ResetSurfaceZoom() == true,
            GlobalInputAction.MapBeHuge => humanSiteOverlayCoordinator?.ToggleHuge() == true,
            GlobalInputAction.ToggleOverlayInteraction => ToggleOverlayInteraction(),
            GlobalInputAction.ToggleVrOverlayInteraction => ToggleVrOverlayInteraction(),
            GlobalInputAction.ShowJumpInfo => viewModel.JumpInfo.ToggleForcedVisibility(),
            GlobalInputAction.ShowFssInfo => viewModel.SystemSurvey.ToggleFssInfoVisibility(),
            GlobalInputAction.ShowBodyInfo => viewModel.SystemSurvey.ToggleBodyInfoVisibility(),
            GlobalInputAction.ShowStationInfo => viewModel.StationInfo.ToggleForcedVisibility(),
            GlobalInputAction.NextWindow => viewModel.CommanderInstances.SwitchToNextGameWindow(),
            GlobalInputAction.QuestShow => ShowQuestsWindow(),
            GlobalInputAction.ShowSystemNotes => systemNotesWindowCoordinator is not null
                && await systemNotesWindowCoordinator.ShowOrActivateAsync(),
            GlobalInputAction.CopyNextBoxel => await CopyNextBoxelAsync(),
            GlobalInputAction.PasteGalMap => await PasteGalaxyMapAsync(),
            GlobalInputAction.ToggleFirstFootfall => await viewModel.ToggleCurrentBodyFirstFootfallAsync(),
            GlobalInputAction.StartMiningSession
            or GlobalInputAction.PauseResumeMiningSession
            or GlobalInputAction.EndMiningSession => viewModel.MiningWorkspace.ExecuteSessionControl(action),
            GlobalInputAction.StreamOne => streamOverlayCoordinator?.Toggle() == true,
            GlobalInputAction.AdjustVr => BeginVrAdjustment(),
            GlobalInputAction.ResetVr => vrOverlayCoordinator?.ResetOrientation() == true,
            GlobalInputAction.Track1 => await ToggleQuickTrackerAsync(1),
            GlobalInputAction.Track2 => await ToggleQuickTrackerAsync(2),
            GlobalInputAction.Track3 => await ToggleQuickTrackerAsync(3),
            GlobalInputAction.Track4 => await ToggleQuickTrackerAsync(4),
            GlobalInputAction.Track5 => await ToggleQuickTrackerAsync(5),
            GlobalInputAction.Track6 => await ToggleQuickTrackerAsync(6),
            GlobalInputAction.Track7 => await ToggleQuickTrackerAsync(7),
            GlobalInputAction.Track8 => await ToggleQuickTrackerAsync(8),
            GlobalInputAction.RefreshColonyData => RefreshColonyData(),
            GlobalInputAction.CollapseColonyData => CollapseColonyData(),
            GlobalInputAction.ToggleImageEmbed => ToggleImageEmbed(),
            _ => false,
        };
    }

    private bool ShowQuestsWindow()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        MainWindow? window = mainWindow;
        if (viewModel is null || window is null)
        {
            return false;
        }

        viewModel.ShowQuests();
        window.Show();
        window.Activate();
        return true;
    }

    private async Task<bool> CopyNextBoxelAsync()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        if (
            viewModel is null
            || !viewModel.BoxelSearch.ShouldShowGalaxyMapOverlay
            || viewModel.BoxelSearch.NextSystemForInput is null
        )
        {
            return false;
        }

        await viewModel.BoxelSearch.CopyNextSystemAsync();
        return true;
    }

    private async Task<bool> PasteGalaxyMapAsync()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        if (viewModel is null || gameTextInputService is null)
        {
            return false;
        }

        bool isGalaxyMapOpen = viewModel.SystemSurvey.CurrentStatus?.GuiFocus == GuiFocus.GalaxyMap;
        string? routeNextHop = viewModel.Route.ShouldShowGalaxyMapOverlay ? viewModel.Route.NextHop?.Name : null;
        string? resolvedText = GalaxyMapTextResolver.Resolve(
            isGalaxyMapOpen,
            routeNextHop,
            viewModel.BoxelSearch.NextSystemForInput,
            viewModel.BoxelSearch.ShouldPasteNextSystem,
            clipboardText: null
        );
        if (resolvedText is null && isGalaxyMapOpen)
        {
            resolvedText = GalaxyMapTextResolver.Resolve(
                true,
                null,
                null,
                useBoxelNextSystem: false,
                await ReadClipboardAsync()
            );
        }

        return resolvedText is not null && gameTextInputService.EnterText(resolvedText).Succeeded;
    }

    private bool BeginVrAdjustment()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        MainWindow? window = mainWindow;
        if (viewModel is null || window is null)
        {
            return false;
        }

        bool handled = viewModel.BeginVrAdjustment();
        window.Show();
        window.Activate();
        return handled;
    }

    private Task<bool> ToggleQuickTrackerAsync(int trackerNumber)
    {
        MainWindowViewModel? viewModel = mainViewModel;
        if (viewModel is null)
        {
            return Task.FromResult(false);
        }

        return viewModel.ToggleTrackerOrMiningRigAsync(trackerNumber, CancellationToken.None);
    }

    private bool RefreshColonyData()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        if (viewModel is null || !viewModel.Colonization.IsEnabled)
        {
            return false;
        }

        _ = viewModel.Colonization.RefreshAsync();
        return true;
    }

    private bool CollapseColonyData()
    {
        mainViewModel?.Colonization.CommodityOverlay.ToggleSatisfiedGroups();
        return true;
    }

    private bool ToggleImageEmbed()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        if (viewModel is null)
        {
            return false;
        }

        bool handled = viewModel.ScreenshotProcessing.ToggleBanner();
        if (handled)
        {
            viewModel.Notifications.ShowBannerPreference(viewModel.ScreenshotProcessing.AddBanner);
        }

        return handled;
    }

    private bool ToggleOverlayInteraction()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        if (viewModel is null || !viewModel.OverlayInteraction.ToggleLiveOverlayInteraction())
        {
            return false;
        }

        viewModel.Notifications.ShowOverlayInteraction(viewModel.OverlayInteraction.IsLiveInteractionEnabled);
        return true;
    }

    private bool ToggleVrOverlayInteraction()
    {
        MainWindowViewModel? viewModel = mainViewModel;
        if (viewModel is null || vrOverlayCoordinator?.ToggleInteraction() != true)
        {
            return false;
        }

        viewModel.Notifications.ShowMessage(
            vrOverlayCoordinator.IsInteractionEnabled
                ? "VR overlay controller interaction enabled"
                : "VR overlay controller interaction disabled"
        );
        return true;
    }
}
