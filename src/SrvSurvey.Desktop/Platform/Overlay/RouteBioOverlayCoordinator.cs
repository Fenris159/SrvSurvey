using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class RouteBioOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly RouteWorkspaceViewModel route;
    private readonly RouteBioOverlayViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public RouteBioOverlayCoordinator(RouteWorkspaceViewModel route, OverlayPresentationSession presentationSession)
    {
        this.route = route ?? throw new ArgumentNullException(nameof(route));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotRouteBio",
                _ => CreateWindow(),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopRight(gameBounds, windowSize, margin: 8),
                ApplyPreparation
            )
            {
                Placement = PlaceWithinVisibleBounds,
            }
        );
        viewModel = new RouteBioOverlayViewModel(route, hostedWindow.Capabilities);
        RegisterCleanup(viewModel.Dispose);
        ObserveProperties(
            route,
            static name =>
                name
                    is nameof(RouteWorkspaceViewModel.ShouldShowRouteBioOverlay)
                        or nameof(RouteWorkspaceViewModel.CurrentBioTargets)
        );
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() =>
        hostedWindow.Reconcile(!IsSuppressed && route.ShouldShowRouteBioOverlay);

    private RouteBioOverlayWindow CreateWindow() => new(viewModel);

    private void ApplyPreparation(OverlayPreparationResult preparation) => viewModel.ApplyPreparation(preparation);

    /// <summary>Measures the route panel and retains safe bottom clearance during content growth.</summary>
    private static PixelPoint PlaceWithinVisibleBounds(HostedOverlayPlacement placement)
    {
        Window target = placement.Window;
        Screen screen = placement.Screen;
        PixelRect workingArea = OverlayWindowPlacement.GetReliableBottomWorkingArea(
            new OverlayScreenGeometry(screen.Bounds, screen.WorkingArea),
            target
                .Screens.All.Select(current => new OverlayScreenGeometry(current.Bounds, current.WorkingArea))
                .ToArray()
        );
        PixelRect visibleBounds = OverlayWindowPlacement.GetUsableBounds(placement.GameBounds, workingArea);
        placement.VisibleBounds = new PixelRect(
            visibleBounds.X,
            visibleBounds.Y,
            visibleBounds.Width,
            Math.Max(1, visibleBounds.Height - 8)
        );
        target.MaxHeight = Math.Max(target.MinHeight, Math.Min(680, (visibleBounds.Height - 16) / screen.Scaling));
        PixelSize size = placement.PrepareSize();
        PixelPoint position = placement.GetPosition(size);
        return new PixelPoint(
            position.X,
            Math.Clamp(position.Y, visibleBounds.Y, Math.Max(visibleBounds.Y, visibleBounds.Bottom - size.Height - 8))
        );
    }
}
