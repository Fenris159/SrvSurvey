using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class StationInfoOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private const string PlotterName = "PlotStationInfo";

    private readonly StationInfoViewModel stationInfo;
    private readonly HostedOverlayWindow hostedWindow;
    private StationInfoOverlayViewModel? overlayViewModel;

    public StationInfoOverlayCoordinator(
        StationInfoViewModel stationInfo,
        OverlayPresentationSession presentationSession
    )
    {
        this.stationInfo = stationInfo ?? throw new ArgumentNullException(nameof(stationInfo));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                PlotterName,
                capabilities => new StationInfoOverlayWindow(GetOrCreateOverlayViewModel(capabilities)),
                (gameBounds, windowSize) => OverlayWindowPlacement.MiddleLeft(gameBounds, windowSize, margin: 8),
                preparation => overlayViewModel?.ApplyPreparation(preparation)
            ),
            forwardVisibility: true
        );
        ObserveProperty(stationInfo, nameof(StationInfoViewModel.ShouldShow));
        SynchronizeIntent();
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && stationInfo.ShouldShow);

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) =>
        VisibilityChanged?.Invoke(this, EventArgs.Empty);

    private StationInfoOverlayViewModel GetOrCreateOverlayViewModel(OverlayPlatformCapabilities capabilities) =>
        overlayViewModel ??= new StationInfoOverlayViewModel(stationInfo, capabilities);
}
