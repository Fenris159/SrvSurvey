using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class ColonizationCommodityOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private const string PlotterName = "PlotBuildCommodities";
    private readonly ColonizationCommodityOverlayViewModel viewModel;
    private readonly HostedOverlayWindow hostedWindow;
    private readonly OverlayWindowRegistry windowRegistry;
    private bool userEnabled;
    private bool? manualVisibility;

    /// <summary>Hosts shopping cargo and distinguishes automatic eligibility from explicit session activation.</summary>
    public ColonizationCommodityOverlayCoordinator(
        ColonizationCommodityOverlayViewModel viewModel,
        OverlayPresentationSession presentationSession
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(presentationSession);
        windowRegistry = presentationSession.WindowRegistry;
        userEnabled = windowRegistry.IsUserVisible(PlotterName);
        hostedWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                PlotterName,
                _ => new ColonizationCommodityOverlayWindow(viewModel),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopRight(gameBounds, windowSize),
                viewModel.ApplyPreparation
            )
        );
        ObserveProperties(
            this.viewModel,
            static name =>
                name
                    is nameof(ColonizationCommodityOverlayViewModel.ShouldAutoShow)
                        or nameof(ColonizationCommodityOverlayViewModel.CanShowManually)
        );
        windowRegistry.Changed += OnRegistryChanged;
        SynchronizeIntent();
    }

    public bool IsVisible => hostedWindow.IsVisible;

    /// <summary>Toggles actual visibility, pins manual display, and keeps the availability checkbox in parity.</summary>
    public void ToggleVisibility(OverlayPanelVisibilityViewModel availability)
    {
        ArgumentNullException.ThrowIfNull(availability);
        if (IsDisposed)
        {
            return;
        }

        bool show = !IsVisible;
        availability.Panels.Single(panel => panel.PlotterName == PlotterName).IsEnabled = show;
        manualVisibility = show;

        SynchronizeIntent();
    }

    protected override void OnDisposing() => windowRegistry.Changed -= OnRegistryChanged;

    /// <summary>Pins the panel when availability is explicitly enabled and clears that request when disabled.</summary>
    private void OnRegistryChanged(object? sender, EventArgs eventArgs)
    {
        bool enabled = windowRegistry.IsUserVisible(PlotterName);
        if (enabled == userEnabled)
        {
            return;
        }

        userEnabled = enabled;
        manualVisibility = enabled ? true : null;
        SynchronizeIntent();
    }

    /// <summary>Requires availability for persistent display while preserving automatic docking and explicit shortcut requests.</summary>
    protected override void SynchronizeIntentCore()
    {
        bool wantsWindow = manualVisibility switch
        {
            true => viewModel.CanShowManually,
            false => false,
            null => viewModel.ShouldAutoShow && (viewModel.Preferences.AutoShow || userEnabled),
        };
        hostedWindow.Reconcile(!IsSuppressed && wantsWindow);
    }
}
