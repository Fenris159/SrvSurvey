using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class QuestIndicatorOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly QuestIndicatorViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public QuestIndicatorOverlayCoordinator(
        QuestIndicatorViewModel viewModel,
        OverlayPresentationSession presentationSession
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotQuestMini",
                _ => new QuestIndicatorOverlayWindow(viewModel),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopRight(gameBounds, windowSize, margin: 8)
            ),
            forwardVisibility: true
        );
        ObserveProperty(viewModel, nameof(QuestIndicatorViewModel.ShouldShow));
        SynchronizeIntent();
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && viewModel.ShouldShow);

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) =>
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
}
