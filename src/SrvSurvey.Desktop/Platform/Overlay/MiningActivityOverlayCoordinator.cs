using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class MiningActivityOverlayCoordinator : PassiveOverlayCoordinatorBase
{
    private readonly MiningWorkspaceViewModel workspace;
    private readonly HostedOverlayWindow notifications,
        cargo,
        firegroups,
        sessionOverview,
        missions;
    private readonly FiregroupsWorkspaceViewModel firegroupsWorkspace;

    public MiningActivityOverlayCoordinator(
        MiningWorkspaceViewModel workspace,
        FiregroupsWorkspaceViewModel firegroupsWorkspace,
        OverlayPresentationSession session
    )
    {
        this.workspace = workspace;
        this.firegroupsWorkspace = firegroupsWorkspace;
        var missionsModel = new MiningMissionsOverlayViewModel(workspace);
        missions = HostWindow(
            session,
            new PassiveOverlayWindowDefinition(
                "PlotMiningMissions",
                _ => new MiningMissionsOverlayWindow(missionsModel),
                (bounds, size) => OverlayWindowPlacement.TopRight(bounds, size, 8)
            )
        );
        var sessionModel = new MiningSessionOverlayViewModel(workspace);
        sessionOverview = HostWindow(
            session,
            new PassiveOverlayWindowDefinition(
                "PlotMiningSession",
                _ => new MiningSessionOverlayWindow(sessionModel),
                (bounds, size) => OverlayWindowPlacement.MiddleRight(bounds, size)
            )
        );
        var notificationModel = new MiningActivityOverlayViewModel(workspace, false);
        var cargoModel = new MiningCargoOverlayViewModel(workspace);
        var firegroupModel = new MiningActivityOverlayViewModel(null, true, firegroupsWorkspace);
        notifications = HostWindow(
            session,
            new PassiveOverlayWindowDefinition(
                "PlotMiningNotifications",
                _ => new MiningActivityOverlayWindow(notificationModel),
                (bounds, size) => OverlayWindowPlacement.TopCenter(bounds, size)
            )
        );
        cargo = HostWindow(
            session,
            new PassiveOverlayWindowDefinition(
                "PlotMiningCargo",
                _ => new MiningCargoOverlayWindow(cargoModel),
                (bounds, size) => OverlayWindowPlacement.TopRight(bounds, size)
            )
        );
        firegroups = HostWindow(
            session,
            new PassiveOverlayWindowDefinition(
                "PlotMiningFiregroups",
                _ => new MiningActivityOverlayWindow(firegroupModel),
                (bounds, size) => OverlayWindowPlacement.BottomRight(bounds, size)
            )
        );
        RegisterCleanup(missionsModel.Dispose);
        RegisterCleanup(sessionModel.Dispose);
        RegisterCleanup(notificationModel.Dispose);
        RegisterCleanup(cargoModel.Dispose);
        RegisterCleanup(firegroupModel.Dispose);
        ObserveProperties(
            workspace,
            static name =>
                name
                    is nameof(MiningWorkspaceViewModel.ShouldShowNotifications)
                        or nameof(MiningWorkspaceViewModel.ShouldShowCargo)
                        or nameof(MiningWorkspaceViewModel.ShouldShowSession)
                        or nameof(MiningWorkspaceViewModel.ShouldShowMissions)
        );
        ObserveProperty(firegroupsWorkspace, nameof(FiregroupsWorkspaceViewModel.ShouldShow));
        SynchronizeIntent();
    }

    protected override void SynchronizeIntentCore()
    {
        notifications.Reconcile(!IsSuppressed && workspace.ShouldShowNotifications);
        missions.Reconcile(!IsSuppressed && workspace.ShouldShowMissions);
        sessionOverview.Reconcile(!IsSuppressed && workspace.ShouldShowSession);
        cargo.Reconcile(!IsSuppressed && workspace.ShouldShowCargo);
        firegroups.Reconcile(!IsSuppressed && firegroupsWorkspace.ShouldShow);
    }
}
