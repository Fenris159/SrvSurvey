using Avalonia;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class HumanSiteOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly HumanSiteViewModel humanSite;
    private readonly HumanSiteOverlayViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;

    public HumanSiteOverlayCoordinator(HumanSiteViewModel humanSite, OverlayPresentationSession presentationSession)
    {
        this.humanSite = humanSite ?? throw new ArgumentNullException(nameof(humanSite));
        ArgumentNullException.ThrowIfNull(presentationSession);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotHumanSite",
                _ => CreateWindow(),
                (gameBounds, windowSize) => OverlayWindowPlacement.MiddleLeft(gameBounds, windowSize, margin: 8),
                ApplyPreparation
            )
            {
                Placement = SizeAndPlace,
            },
            forwardVisibility: true
        );
        viewModel = new HumanSiteOverlayViewModel(humanSite, hostedWindow.Capabilities);
        ObserveProperties(
            humanSite,
            static name =>
                name
                    is nameof(HumanSiteViewModel.ShouldShow)
                        or nameof(HumanSiteViewModel.IsHuge)
                        or nameof(HumanSiteViewModel.PreferredWidth)
                        or nameof(HumanSiteViewModel.PreferredHeight)
        );
        SynchronizeIntent();
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => hostedWindow.IsVisible;

    public bool AdjustZoom(bool zoomIn)
    {
        if (IsDisposed || !IsVisible)
        {
            return false;
        }

        humanSite.AdjustZoom(zoomIn);
        return true;
    }

    public bool ResetZoom()
    {
        if (IsDisposed || !IsVisible)
        {
            return false;
        }

        humanSite.EnableAutomaticZoom();
        return true;
    }

    public bool ToggleHuge()
    {
        if (IsDisposed || !IsVisible)
        {
            return false;
        }

        humanSite.ToggleHuge();
        SynchronizeIntent();
        return true;
    }

    protected override void SynchronizeIntentCore() => hostedWindow.Reconcile(!IsSuppressed && humanSite.ShouldShow);

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) =>
        VisibilityChanged?.Invoke(this, EventArgs.Empty);

    private HumanSiteOverlayWindow CreateWindow() => new(viewModel);

    private void ApplyPreparation(OverlayPreparationResult preparation) => viewModel.ApplyPreparation(preparation);

    private PixelPoint SizeAndPlace(HostedOverlayPlacement placement)
    {
        PixelRect gameBounds = placement.GameBounds;
        double scaling = placement.Screen.Scaling;
        placement.SetBaseSize(
            humanSite.IsHuge ? gameBounds.Width * 0.4 / scaling : humanSite.PreferredWidth,
            humanSite.IsHuge ? gameBounds.Height * 0.9 / scaling : humanSite.PreferredHeight
        );
        return placement.GetPosition(placement.PrepareSize());
    }
}
