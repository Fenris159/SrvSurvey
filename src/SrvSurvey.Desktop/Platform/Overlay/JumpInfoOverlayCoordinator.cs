using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class JumpInfoOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly JumpInfoViewModel jumpInfo;
    private readonly JumpInfoOverlayViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public JumpInfoOverlayCoordinator(
        JumpInfoViewModel jumpInfo,
        OverlayPresentationSession presentationSession,
        SystemNicknameViewModel? systemNicknames = null
    )
    {
        this.jumpInfo = jumpInfo ?? throw new ArgumentNullException(nameof(jumpInfo));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotJumpInfo",
                _ => CreateWindow(),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopCenter(gameBounds, windowSize),
                ApplyPreparation
            )
            {
                Tick = OnTick,
                ShouldTick = () => jumpInfo.ShouldShow,
                BeginPresentation = BeginPresentation,
                EndPresentation = jumpInfo.EndOverlayPresentation,
            },
            forwardVisibility: true
        );
        viewModel = new JumpInfoOverlayViewModel(jumpInfo, hostedWindow.Capabilities, systemNicknames);
        RegisterCleanup(viewModel.Dispose);
        ObserveProperty(jumpInfo, nameof(JumpInfoViewModel.ShouldShow));
        SynchronizeIntent();
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && jumpInfo.ShouldShow);

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) =>
        VisibilityChanged?.Invoke(this, EventArgs.Empty);

    private JumpInfoOverlayWindow CreateWindow() => new(viewModel);

    private void ApplyPreparation(OverlayPreparationResult preparation) => viewModel.ApplyPreparation(preparation);

    private void OnTick()
    {
        jumpInfo.AdvanceTimedTransitions();
        SynchronizeIntent();
    }

    private bool BeginPresentation()
    {
        jumpInfo.BeginOverlayPresentation();
        return jumpInfo.ShouldShow;
    }
}
