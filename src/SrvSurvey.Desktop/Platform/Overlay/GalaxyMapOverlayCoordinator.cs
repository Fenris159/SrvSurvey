using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class GalaxyMapOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly GalaxyMapOverlayViewModel viewModel;
    private readonly OverlayWindowRegistry registry;
    private readonly HostedOverlayWindow hostedWindow;

    public GalaxyMapOverlayCoordinator(
        GalaxyMapOverlayViewModel viewModel,
        OverlayPresentationSession presentationSession
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(presentationSession);
        registry = OverlayWindowRegistry.Shared;
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotGalMap",
                _ => new GalaxyMapOverlayWindow(viewModel),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopLeft(gameBounds, windowSize, 8)
            )
        );
        ObserveProperties(
            viewModel,
            propertyName =>
            {
                if (propertyName is nameof(GalaxyMapOverlayViewModel.IsGalaxyMapOpen))
                {
                    registry.SetGalaxyMapContextActive(viewModel.IsGalaxyMapOpen);
                }

                return propertyName
                    is nameof(GalaxyMapOverlayViewModel.ShouldShow)
                        or nameof(GalaxyMapOverlayViewModel.IsGalaxyMapOpen)
                        or nameof(GalaxyMapOverlayViewModel.PrimarySystem)
                        or nameof(GalaxyMapOverlayViewModel.SecondarySystem)
                        or nameof(GalaxyMapOverlayViewModel.Factions);
            }
        );
        registry.SetGalaxyMapContextActive(viewModel.IsGalaxyMapOpen);
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void OnDisposing() => registry.SetGalaxyMapContextActive(false);

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && viewModel.ShouldShow);
}
