using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class PulseOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly PulseOverlayViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public PulseOverlayCoordinator(PulseOverlayViewModel viewModel, OverlayPresentationSession presentationSession)
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotPulse",
                _ => new PulseOverlayWindow(viewModel),
                (gameBounds, windowSize) => OverlayWindowPlacement.BottomLeft(gameBounds, windowSize, margin: 8)
            )
            {
                PollInterval = TimeSpan.FromMilliseconds(500),
                Tick = OnTick,
                ShouldTick = () => false,
            }
        );
        ObserveProperty(viewModel, nameof(PulseOverlayViewModel.ShouldShow));
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && viewModel.ShouldShow);

    private void OnTick()
    {
        if (viewModel.HasActiveCountdown)
        {
            viewModel.Refresh();
        }
    }
}
