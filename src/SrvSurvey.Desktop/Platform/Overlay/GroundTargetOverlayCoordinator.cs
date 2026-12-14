using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class GroundTargetOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private const string PlotterName = "PlotTrackTarget";

    private readonly GroundTargetViewModel groundTarget;
    private readonly HostedOverlayWindow hostedWindow;
    private GroundTargetOverlayViewModel? overlayViewModel;

    public GroundTargetOverlayCoordinator(
        GroundTargetViewModel groundTarget,
        OverlayPresentationSession presentationSession
    )
    {
        this.groundTarget = groundTarget ?? throw new ArgumentNullException(nameof(groundTarget));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                PlotterName,
                capabilities => new GroundTargetOverlayWindow(GetOrCreateOverlayViewModel(capabilities)),
                (gameBounds, windowSize) => OverlayWindowPlacement.BottomCenter(gameBounds, windowSize),
                preparation => overlayViewModel?.ApplyPreparation(preparation)
            ),
            forwardVisibility: true
        );
        ObserveProperty(groundTarget, nameof(GroundTargetViewModel.ShouldShow));
        SynchronizeIntent();
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && groundTarget.ShouldShow);

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) =>
        VisibilityChanged?.Invoke(this, EventArgs.Empty);

    private GroundTargetOverlayViewModel GetOrCreateOverlayViewModel(OverlayPlatformCapabilities capabilities) =>
        overlayViewModel ??= new GroundTargetOverlayViewModel(groundTarget, capabilities);
}
