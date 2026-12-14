using Avalonia.Controls;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform;

public sealed class RouteWindowCoordinator : IDisposable
{
    private readonly RouteWorkspaceViewModel viewModel;
    private readonly SingleInstanceWindowCoordinator<RouteWindow> windowHost;
    private bool disposed;

    public RouteWindowCoordinator(RouteWorkspaceViewModel viewModel, Window owner)
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        windowHost = new SingleInstanceWindowCoordinator<RouteWindow>(
            owner,
            onWindowCreated: routeWindow => routeWindow.Activated += OnWindowActivated,
            onWindowClosed: routeWindow => routeWindow.Activated -= OnWindowActivated
        );
        viewModel.SetWindowOpener(ShowOrActivateAsync);
    }

    public bool IsVisible => windowHost.IsVisible;

    public Task<bool> ShowOrActivateAsync() =>
        windowHost.ShowOrActivateAsync(() => new RouteWindow(viewModel), () => viewModel.HasProfile, PrepareRouteAsync);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        viewModel.SetWindowOpener(null);
        windowHost.Dispose();
    }

    private async Task<bool> PrepareRouteAsync()
    {
        viewModel.DismissDialogs();
        await viewModel.RefreshAsync();
        return true;
    }

    private void OnWindowActivated(object? sender, EventArgs eventArgs) => viewModel.SelectCarrierAutoCopyTarget();
}
