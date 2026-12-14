using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class GuardianOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private const string GuardianPlotterName = "PlotGuardians";

    private readonly GuardianViewModel guardian;
    private readonly GuardianOverlayViewModel viewModel;
    private readonly OverlayPresentationSession presentationSession;
    private readonly OverlayWindowRegistry windowRegistry;
    private readonly AuxiliaryZoomOverlayHost zoomHost;
    private readonly HostedOverlayWindow liveSiteWindow;
    private readonly HostedOverlayWindow guardianStatusWindow;
    private readonly HostedOverlayWindow systemSummaryWindow;
    private readonly HostedOverlayWindow ramTahWindow;
    private bool isSynchronizingIntent;

    public GuardianOverlayCoordinator(GuardianViewModel guardian, OverlayPresentationSession presentationSession)
    {
        this.guardian = guardian ?? throw new ArgumentNullException(nameof(guardian));
        this.presentationSession = presentationSession ?? throw new ArgumentNullException(nameof(presentationSession));
        windowRegistry = presentationSession.WindowRegistry;
        liveSiteWindow = HostGuardianWindow(
            GuardianPlotterName,
            model => new GuardianOverlayWindow(model),
            (gameBounds, windowSize) => OverlayWindowPlacement.BottomRight(gameBounds, windowSize, 20),
            OnTick,
            () => false
        );
        zoomHost = new AuxiliaryZoomOverlayHost(
            presentationSession,
            liveSiteWindow,
            GuardianPlotterName,
            () => new GuardianZoomOverlayWindow(new GuardianZoomOverlayViewModel(zoomIn => AdjustZoom(zoomIn))),
            PositionZoomWindow,
            showOwnedByHost: false
        );
        guardianStatusWindow = HostGuardianWindow(
            "PlotGuardianStatus",
            model => new GuardianStatusOverlayWindow(model),
            (gameBounds, windowSize) => OverlayWindowPlacement.TopCenter(gameBounds, windowSize, 8)
        );
        systemSummaryWindow = HostGuardianWindow(
            "PlotGuardianSystem",
            model => new GuardianSystemOverlayWindow(model),
            (gameBounds, _) => new PixelPoint(gameBounds.X + 10, gameBounds.Y + 8)
        );
        ramTahWindow = HostGuardianWindow(
            "PlotRamTah",
            model => new RamTahOverlayWindow(model),
            (gameBounds, windowSize) => OverlayWindowPlacement.MiddleRight(gameBounds, windowSize, 8)
        );
        viewModel = new GuardianOverlayViewModel(guardian, liveSiteWindow.Capabilities);
        ObserveProperties(
            this.guardian,
            static name =>
                name
                    is nameof(GuardianViewModel.HasActiveSite)
                        or nameof(GuardianViewModel.EnableGuardianSites)
                        or nameof(GuardianViewModel.ShouldShowLiveSiteOverlay)
                        or nameof(GuardianViewModel.ShouldShowGuardianStatusOverlay)
                        or nameof(GuardianViewModel.ShouldShowGuardianSystemSummary)
                        or nameof(GuardianViewModel.ShouldShowRamTahOverlay)
        );
        windowRegistry.Changed += OnWindowRegistryChanged;
        SynchronizeIntent();
    }

    public bool IsVisible => IsLiveSiteVisible || IsGuardianStatusVisible || IsSystemSummaryVisible || IsRamTahVisible;

    public bool IsLiveSiteVisible => liveSiteWindow.IsVisible;

    public bool IsGuardianStatusVisible => guardianStatusWindow.IsVisible;

    public bool IsSystemSummaryVisible => systemSummaryWindow.IsVisible;

    public bool IsRamTahVisible => ramTahWindow.IsVisible;

    public event EventHandler? VisibilityChanged;

    public string PlatformStatus => liveSiteWindow.Capabilities.StatusText;

    public void ToggleVisibility() => SetSuppressed(!IsSuppressed);

    public bool AdjustZoom(bool zoomIn) => !IsDisposed && IsLiveSiteVisible && guardian.AdjustMapZoom(zoomIn);

    public bool ResetZoom()
    {
        if (IsDisposed || !IsLiveSiteVisible)
        {
            return false;
        }

        guardian.EnableAutomaticMapZoom();
        return true;
    }

    protected override void OnDisposing()
    {
        windowRegistry.Changed -= OnWindowRegistryChanged;
        zoomHost.Dispose();
    }

    protected override void SynchronizeIntentCore()
    {
        isSynchronizingIntent = true;
        try
        {
            liveSiteWindow.Reconcile(!IsSuppressed && guardian.ShouldShowLiveSiteOverlay);
            zoomHost.Synchronize();
            guardianStatusWindow.Reconcile(
                !IsSuppressed
                    && guardian.ShouldShowGuardianStatusOverlay
                    && windowRegistry.ShouldHost("PlotGuardianStatus")
            );
            systemSummaryWindow.Reconcile(
                !IsSuppressed
                    && guardian.ShouldShowGuardianSystemSummary
                    && windowRegistry.ShouldHost("PlotGuardianSystem")
            );
            ramTahWindow.Reconcile(!IsSuppressed && guardian.ShouldShowRamTahOverlay);
        }
        finally
        {
            isSynchronizingIntent = false;
        }
    }

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs)
    {
        if (ReferenceEquals(sender, liveSiteWindow))
        {
            zoomHost.Synchronize();
        }

        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private HostedOverlayWindow HostGuardianWindow(
        string plotterName,
        Func<GuardianOverlayViewModel, Window> createWindow,
        Func<PixelRect, PixelSize, PixelPoint> fallbackPlacement,
        Action? tick = null,
        Func<bool>? shouldTick = null
    )
    {
        return HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                plotterName,
                _ => createWindow(viewModel),
                fallbackPlacement,
                preparation => viewModel.ApplyPreparation(preparation)
            )
            {
                Tick = tick,
                ShouldTick = shouldTick,
            },
            forwardVisibility: true
        );
    }

    private void OnWindowRegistryChanged(object? sender, EventArgs eventArgs)
    {
        if (!isSynchronizingIntent)
        {
            SynchronizeIntent();
        }
    }

    private void OnTick()
    {
        guardian.UpdateOverlayAnimation(DateTimeOffset.UtcNow);
        zoomHost.Synchronize();
    }

    private void PositionZoomWindow(Window window, Window siteWindow)
    {
        PixelRect gameBounds = liveSiteWindow.GameWindow.ClientBounds;
        Screen? screen =
            siteWindow.Screens.ScreenFromBounds(gameBounds)
            ?? window.Screens.ScreenFromBounds(gameBounds)
            ?? window.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        const int inset = 8;
        double scale = screen.Scaling;
        PixelSize siteSize = OverlayWindowMetrics.PrepareForPlacement(
            siteWindow,
            presentationSession.OverlayLayout,
            GuardianPlotterName,
            scale
        );
        int width = Math.Max(1, (int)Math.Ceiling(window.Width * scale));
        int height = Math.Max(1, (int)Math.Ceiling(window.Height * scale));
        var position = new PixelPoint(
            siteWindow.Position.X + siteSize.Width - width - (int)Math.Ceiling(inset * scale),
            siteWindow.Position.Y + siteSize.Height - height - (int)Math.Ceiling(inset * scale)
        );
        if (window.Position != position)
        {
            window.Position = position;
        }
    }
}
