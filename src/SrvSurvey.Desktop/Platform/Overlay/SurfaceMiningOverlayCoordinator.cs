using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class SurfaceMiningOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private const string PlotterName = "PlotSurfaceMining";

    private readonly SurfaceMiningViewModel surfaceMining;
    private readonly HostedOverlayWindow hostedWindow;
    private readonly HostedOverlayWindow warningWindow;
    private SurfaceMiningOverlayViewModel? overlayViewModel;

    public SurfaceMiningOverlayCoordinator(
        SurfaceMiningViewModel surfaceMining,
        OverlayPresentationSession presentationSession
    )
    {
        this.surfaceMining = surfaceMining ?? throw new ArgumentNullException(nameof(surfaceMining));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                PlotterName,
                capabilities => new SurfaceMiningOverlayWindow(GetOrCreateOverlayViewModel(capabilities)),
                (gameBounds, windowSize) => OverlayWindowPlacement.BottomCenter(gameBounds, windowSize),
                preparation => overlayViewModel?.ApplyPreparation(preparation)
            ),
            forwardVisibility: true
        );
        warningWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotMiningWarning",
                capabilities => new MiningWarningOverlayWindow(GetOrCreateOverlayViewModel(capabilities)),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopCenter(gameBounds, windowSize),
                preparation => overlayViewModel?.ApplyPreparation(preparation)
            ),
            forwardVisibility: true
        );
        ObserveProperties(
            surfaceMining,
            static name =>
                name
                    is null
                        or nameof(SurfaceMiningViewModel.ShouldShow)
                        or nameof(SurfaceMiningViewModel.ShouldShowRigWarning)
        );
        SynchronizeIntent();
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => hostedWindow.IsVisible;

    public bool IsWarningVisible => warningWindow.IsVisible;

    protected override void SynchronizeIntentCore()
    {
        hostedWindow.Reconcile(!IsSuppressed && surfaceMining.ShouldShow);
        warningWindow.Reconcile(!IsSuppressed && surfaceMining.ShouldShowRigWarning);
    }

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) =>
        VisibilityChanged?.Invoke(this, EventArgs.Empty);

    private SurfaceMiningOverlayViewModel GetOrCreateOverlayViewModel(OverlayPlatformCapabilities capabilities) =>
        overlayViewModel ??= new SurfaceMiningOverlayViewModel(surfaceMining, capabilities);
}
