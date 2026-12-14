using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class SphericalSearchOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly SphereLimitViewModel sphere;
    private readonly BoxelSearchViewModel boxel;
    private readonly RouteWorkspaceViewModel route;
    private readonly SphericalSearchOverlayViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public SphericalSearchOverlayCoordinator(
        SphereLimitViewModel sphere,
        BoxelSearchViewModel boxel,
        RouteWorkspaceViewModel route,
        OverlayPresentationSession presentationSession,
        SphericalSearchOverlayCoordinatorOptions? options = null
    )
    {
        options ??= new SphericalSearchOverlayCoordinatorOptions();
        this.sphere = sphere ?? throw new ArgumentNullException(nameof(sphere));
        this.boxel = boxel ?? throw new ArgumentNullException(nameof(boxel));
        this.route = route ?? throw new ArgumentNullException(nameof(route));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotSphericalSearch",
                _ => CreateWindow(),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopRight(gameBounds, windowSize, 8),
                ApplyPreparation
            )
        );
        viewModel = new SphericalSearchOverlayViewModel(
            sphere,
            boxel,
            route,
            hostedWindow.Capabilities,
            options.SystemNicknames,
            options.InputSettings
        );
        RegisterCleanup(viewModel.Dispose);
        ObserveProperty(sphere, nameof(SphereLimitViewModel.ShouldShowGalaxyMapOverlay));
        ObserveProperty(boxel, nameof(BoxelSearchViewModel.ShouldShowGalaxyMapOverlay));
        ObserveProperty(route, nameof(RouteWorkspaceViewModel.ShouldShowGalaxyMapOverlay));
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    public void ToggleVisibility() => SetSuppressed(!IsSuppressed);

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && ShouldShow);

    private bool ShouldShow =>
        sphere.ShouldShowGalaxyMapOverlay || boxel.ShouldShowGalaxyMapOverlay || route.ShouldShowGalaxyMapOverlay;

    private SphericalSearchOverlayWindow CreateWindow() => new(viewModel);

    private void ApplyPreparation(OverlayPreparationResult preparation) => viewModel.ApplyPreparation(preparation);
}

public sealed class SphericalSearchOverlayCoordinatorOptions
{
    public SystemNicknameViewModel? SystemNicknames { get; init; }

    public GlobalInputSettingsViewModel? InputSettings { get; init; }
}
