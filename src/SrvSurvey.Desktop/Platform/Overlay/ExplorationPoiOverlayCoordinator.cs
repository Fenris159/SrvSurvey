using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class ExplorationPoiOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly ExplorationPoiViewModel viewModel;
    private readonly HostedOverlayWindow window;

    /// <summary>Connects POI visibility evidence to the existing hosted overlay lifecycle.</summary>
    public ExplorationPoiOverlayCoordinator(ExplorationPoiViewModel viewModel, OverlayPresentationSession session)
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(session);
        window = HostWindow(
            session,
            new PassiveOverlayWindowDefinition(
                "PlotExplorationPois",
                _ => new ExplorationPoiOverlayWindow(viewModel),
                (bounds, size) => OverlayWindowPlacement.TopRight(bounds, size, 8)
            )
        );
        ObserveProperties(viewModel, static _ => true);
        SynchronizeIntent();
    }

    public bool IsVisible => window.IsVisible;

    /// <summary>Shows or hides the hosted POI panel from current settings and system evidence.</summary>
    protected override void SynchronizeIntentCore() => window.Reconcile(!IsSuppressed && viewModel.ShouldShow);
}
