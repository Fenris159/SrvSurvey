using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class MineMapOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly MineMapViewModel mineMap;
    private readonly HostedOverlayWindow hostedWindow;
    private readonly HostedOverlayWindow referenceWindow;
    private readonly HostedOverlayWindow surveyGuideWindow;
    private readonly AuxiliaryZoomOverlayHost zoomHost;
    private readonly IOverlayPlatformService alignmentPlatform;
    private readonly IGameWindowTracker alignmentGameWindowTracker;
    private readonly OverlayPresentationSession presentationSession;
    private readonly OverlayDispatcherTimer timer;
    private SurfaceMiningAlignmentOverlayWindow? alignmentWindow;
    private DateTimeOffset? surveyGuideCompletionStartedAt;
    private bool alignmentUnavailable;
    private bool timerRunning;

    public MineMapOverlayCoordinator(MineMapViewModel mineMap, OverlayPresentationSession presentationSession)
    {
        this.mineMap = mineMap ?? throw new ArgumentNullException(nameof(mineMap));
        ArgumentNullException.ThrowIfNull(presentationSession);
        this.presentationSession = presentationSession;
        alignmentPlatform = presentationSession.CreatePlatformService();
        alignmentGameWindowTracker = presentationSession.CreateGameWindowTracker();
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotMineMap",
                _ => new MineMapOverlayWindow(mineMap),
                (gameBounds, windowSize) => OverlayWindowPlacement.MiddleLeft(gameBounds, windowSize)
            ),
            forwardVisibility: true
        );
        zoomHost = new AuxiliaryZoomOverlayHost(
            presentationSession,
            hostedWindow,
            "PlotMineMap",
            () => new MineMapZoomOverlayWindow(mineMap),
            PositionZoomWindow,
            showOwnedByHost: true
        );
        referenceWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotMiningReference",
                _ => new MiningReferenceOverlayWindow(mineMap),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopRight(gameBounds, windowSize)
            )
        );
        surveyGuideWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotSurfaceMiningSurvey",
                _ => new SurfaceMiningSurveyOverlayWindow(mineMap),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopCenter(gameBounds, windowSize, margin: 8)
            )
        );
        ObserveProperties(
            mineMap,
            static name =>
                name
                    is null
                        or nameof(MineMapViewModel.ShouldShowOverlay)
                        or nameof(MineMapViewModel.ShouldShowMiningReference)
                        or nameof(MineMapViewModel.MiningReferenceRows)
                        or nameof(MineMapViewModel.ShouldShowAlignmentHelper)
                        or nameof(MineMapViewModel.ShouldShowSurveyGuideOverlay)
                        or nameof(MineMapViewModel.IsSurveyGuideComplete)
                        or nameof(MineMapViewModel.SurveyGuideTitle)
        );
        timer = new OverlayDispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += OnTimerTick;
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void OnDisposing()
    {
        timerRunning = false;
        timer.Stop();
        timer.Tick -= OnTimerTick;
        zoomHost.Dispose();
        CloseAlignmentWindow();
        alignmentGameWindowTracker.Dispose();
        alignmentPlatform.Dispose();
    }

    protected override void SynchronizeIntentCore()
    {
        hostedWindow.Reconcile(!IsSuppressed && mineMap.ShouldShowOverlay);
        referenceWindow.Reconcile(!IsSuppressed && mineMap.ShouldShowMiningReference);
        zoomHost.Synchronize();
        SynchronizeAlignmentWindow();
        SynchronizeSurveyGuideWindow();
        UpdateTimerState();
    }

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs)
    {
        zoomHost.Synchronize();
        UpdateTimerState();
    }

    private void OnTimerTick(object? sender, EventArgs eventArgs)
    {
        mineMap.ExpireSurveyGuideFeedback(DateTimeOffset.UtcNow);
        zoomHost.Synchronize();
        SynchronizeAlignmentWindow();
        SynchronizeSurveyGuideWindow();
        UpdateTimerState();
    }

    private bool ShouldRunTimer() =>
        !IsDisposed
        && (
            hostedWindow.IsVisible
            || (!IsSuppressed && (mineMap.ShouldShowAlignmentHelper || mineMap.ShouldShowSurveyGuideOverlay))
            || mineMap.IsSurveyGuideComplete
        );

    private void UpdateTimerState()
    {
        bool shouldRun = ShouldRunTimer();
        if (shouldRun == timerRunning)
        {
            return;
        }

        timerRunning = shouldRun;
        if (shouldRun)
        {
            timer.Start();
        }
        else
        {
            timer.Stop();
        }
    }

    private void SynchronizeSurveyGuideWindow()
    {
        if (mineMap.IsSurveyGuideComplete)
        {
            surveyGuideCompletionStartedAt ??= DateTimeOffset.UtcNow;
            if (IsSurveyGuideReminderExpired(surveyGuideCompletionStartedAt.Value, DateTimeOffset.UtcNow))
            {
                mineMap.DismissSurveyGuide();
                surveyGuideWindow.Reconcile(false);
                return;
            }
        }
        else
        {
            surveyGuideCompletionStartedAt = null;
        }

        surveyGuideWindow.Reconcile(!IsDisposed && !IsSuppressed && mineMap.ShouldShowSurveyGuideOverlay);
    }

    internal static bool IsSurveyGuideReminderExpired(DateTimeOffset startedAt, DateTimeOffset now) =>
        now - startedAt >= TimeSpan.FromSeconds(10);

    private void SynchronizeAlignmentWindow()
    {
        if (
            IsDisposed
            || presentationSession.UsesOffscreenVrPresentation
            || IsSuppressed
            || !mineMap.ShouldShowAlignmentHelper
            || alignmentUnavailable
        )
        {
            CloseAlignmentWindow();
            return;
        }

        GameWindowSnapshot gameWindow = alignmentGameWindowTracker.GetSnapshot();
        if (
            !alignmentPlatform.Capabilities.SupportsPassiveOverlay
            || !alignmentPlatform.Capabilities.SupportsClickThrough
            || !alignmentPlatform.Capabilities.SupportsGameWindowTracking
            || !gameWindow.IsAvailable
            || !gameWindow.IsVisible
            || !gameWindow.IsForeground
        )
        {
            CloseAlignmentWindow();
            return;
        }

        if (alignmentWindow is not null)
        {
            PositionAlignmentWindow(alignmentWindow, gameWindow.ClientBounds);
            return;
        }

        var overlay = new SurfaceMiningAlignmentOverlayWindow();
        overlay.Opened += OnAlignmentWindowOpened;
        overlay.Closed += OnAlignmentWindowClosed;
        alignmentWindow = overlay;
        PositionAlignmentWindow(overlay, gameWindow.ClientBounds);
        overlay.Show();
    }

    private void OnAlignmentWindowOpened(object? sender, EventArgs eventArgs)
    {
        if (sender is not SurfaceMiningAlignmentOverlayWindow opened || !ReferenceEquals(alignmentWindow, opened))
        {
            return;
        }

        GameWindowSnapshot gameWindow = alignmentGameWindowTracker.GetSnapshot();
        if (gameWindow.IsAvailable)
        {
            PositionAlignmentWindow(opened, gameWindow.ClientBounds);
        }

        OverlayPreparationResult preparation = alignmentPlatform.PreparePassiveWindow(opened);
        if (!preparation.IsClickThrough)
        {
            alignmentUnavailable = true;
            CloseAlignmentWindow();
        }
    }

    private void OnAlignmentWindowClosed(object? sender, EventArgs eventArgs)
    {
        if (sender is SurfaceMiningAlignmentOverlayWindow closed && ReferenceEquals(alignmentWindow, closed))
        {
            alignmentWindow = null;
        }
    }

    private static void PositionAlignmentWindow(Window overlay, PixelRect gameBounds)
    {
        Screen? screen = overlay.Screens.ScreenFromBounds(gameBounds) ?? overlay.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        PixelRect bounds = GetAlignmentHelperBounds(gameBounds);
        overlay.Width = bounds.Width / screen.Scaling;
        overlay.Height = bounds.Height / screen.Scaling;
        if (overlay.Position != bounds.Position)
        {
            overlay.Position = bounds.Position;
        }
    }

    internal static PixelRect GetAlignmentHelperBounds(PixelRect gameBounds)
    {
        const int lineWidth = 4;
        const double heightRatio = 0.3;
        int lineHeight = Math.Max(1, (int)Math.Round(gameBounds.Height * heightRatio));
        return new PixelRect(
            gameBounds.X + (gameBounds.Width - lineWidth) / 2,
            gameBounds.Y + (gameBounds.Height - lineHeight) / 2,
            lineWidth,
            lineHeight
        );
    }

    private static void PositionZoomWindow(Window controls, Window mapWindow)
    {
        Screen? screen = mapWindow.Screens.ScreenFromWindow(mapWindow) ?? mapWindow.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        const int inset = 12;
        double scale = screen.Scaling;
        int mapWidth = Math.Max(1, (int)Math.Ceiling(mapWindow.Bounds.Width * scale));
        int mapHeight = Math.Max(1, (int)Math.Ceiling(mapWindow.Bounds.Height * scale));
        int width = Math.Max(1, (int)Math.Ceiling(controls.Bounds.Width * scale));
        int height = Math.Max(1, (int)Math.Ceiling(controls.Bounds.Height * scale));
        var position = new PixelPoint(
            mapWindow.Position.X + mapWidth - width - (int)Math.Ceiling(inset * scale),
            mapWindow.Position.Y + mapHeight - height - (int)Math.Ceiling(inset * scale)
        );
        if (controls.Position != position)
        {
            controls.Position = position;
        }
    }

    private void CloseAlignmentWindow()
    {
        SurfaceMiningAlignmentOverlayWindow? closing = alignmentWindow;
        if (closing is null)
        {
            return;
        }

        alignmentWindow = null;
        closing.Opened -= OnAlignmentWindowOpened;
        closing.Closed -= OnAlignmentWindowClosed;
        closing.Close();
    }
}
