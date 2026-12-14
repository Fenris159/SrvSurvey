using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class NotificationOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly NotificationViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public NotificationOverlayCoordinator(
        NotificationViewModel viewModel,
        OverlayPresentationSession presentationSession
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotFloatie",
                _ => new NotificationOverlayWindow(viewModel),
                (gameBounds, windowSize) => OverlayWindowPlacement.BottomCenter(gameBounds, windowSize, margin: 24)
            )
            {
                PollInterval = TimeSpan.FromMilliseconds(50),
                Tick = OnTick,
                ShouldTick = () => viewModel.ShouldShow,
            }
        );
        ObserveProperties(
            viewModel,
            static name => name is nameof(NotificationViewModel.ShouldShow) or nameof(NotificationViewModel.Messages)
        );
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && viewModel.ShouldShow);

    private void OnTick()
    {
        viewModel.Refresh();
        SynchronizeIntent();
    }
}
