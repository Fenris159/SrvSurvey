using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Shows the saved shopping plan through the shared passive overlay lifecycle.</summary>
public sealed class ColonizationWishListOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly ColonizationWishListViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public ColonizationWishListOverlayCoordinator(
        ColonizationWishListViewModel viewModel,
        OverlayPresentationSession presentationSession
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotColonizationWishList",
                _ => new ColonizationWishListOverlayWindow(viewModel),
                (bounds, size) => new(bounds.X, bounds.Y + Math.Max(0, (bounds.Height - size.Height) / 2))
            )
        );
        ObserveProperty(viewModel, nameof(ColonizationWishListViewModel.HasItems));
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && viewModel.HasItems);
}
