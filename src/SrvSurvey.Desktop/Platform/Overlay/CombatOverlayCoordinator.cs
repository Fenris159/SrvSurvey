using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class CombatOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly CombatViewModel combat;
    private readonly CombatOverlayViewModel viewModel;
    private readonly HostedOverlayWindow footCombatWindow;
    private readonly HostedOverlayWindow massacreWindow;

    public CombatOverlayCoordinator(CombatViewModel combat, OverlayPresentationSession presentationSession)
    {
        this.combat = combat ?? throw new ArgumentNullException(nameof(combat));
        ArgumentNullException.ThrowIfNull(presentationSession);
        footCombatWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotFootCombat",
                _ => CreateFootCombatWindow(),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopLeft(gameBounds, windowSize, 8),
                ApplyPreparation
            ),
            forwardVisibility: true
        );
        massacreWindow = HostWindow(
            presentationSession,
            new PassiveOverlayWindowDefinition(
                "PlotMassacre",
                _ => CreateMassacreWindow(),
                (gameBounds, windowSize) => OverlayWindowPlacement.TopRight(gameBounds, windowSize, 8),
                ApplyPreparation
            ),
            forwardVisibility: true
        );
        viewModel = new CombatOverlayViewModel(combat, footCombatWindow.Capabilities);
        ObserveProperties(
            combat,
            static name =>
                name
                    is nameof(CombatViewModel.ShouldShowFootCombat)
                        or nameof(CombatViewModel.ShouldShowMassacreMissions)
        );
        SynchronizeIntent();
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => IsFootCombatVisible || IsMassacreVisible;

    public bool IsFootCombatVisible => footCombatWindow.IsVisible;

    public bool IsMassacreVisible => massacreWindow.IsVisible;

    protected override void SynchronizeIntentCore()
    {
        footCombatWindow.Reconcile(!IsSuppressed && combat.ShouldShowFootCombat);
        massacreWindow.Reconcile(!IsSuppressed && combat.ShouldShowMassacreMissions);
    }

    protected override void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) =>
        VisibilityChanged?.Invoke(this, EventArgs.Empty);

    private FootCombatOverlayWindow CreateFootCombatWindow() => new(viewModel);

    private MassacreMissionsOverlayWindow CreateMassacreWindow() => new(viewModel);

    private void ApplyPreparation(OverlayPreparationResult preparation) => viewModel.ApplyPreparation(preparation);
}
