using Avalonia.Controls;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform;

public sealed class BiologyPredictionsWindowCoordinator : IDisposable
{
    private readonly BiologyPredictionsViewModel viewModel;
    private readonly SingleInstanceWindowCoordinator<BiologyPredictionsWindow> windowHost;
    private bool disposed;

    public BiologyPredictionsWindowCoordinator(BiologyPredictionsViewModel viewModel, Window owner)
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        windowHost = new SingleInstanceWindowCoordinator<BiologyPredictionsWindow>(owner);
        viewModel.SetWindowOpener(ShowOrActivateAsync);
    }

    public bool IsVisible => windowHost.IsVisible;

    public Task<bool> ShowOrActivateAsync() =>
        Task.FromResult(
            windowHost.ShowOrActivate(() => new BiologyPredictionsWindow(viewModel), () => viewModel.HasSystem)
        );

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
}
