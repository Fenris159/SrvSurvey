using Avalonia.Controls;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform;

public sealed class BiologyCodexBingoWindowCoordinator : IDisposable
{
    private readonly BiologyCodexBingoViewModel viewModel;
    private readonly Window owner;
    private readonly Func<CodexBingoNearestRequest, Task> nearestSearchHandler;
    private readonly SingleInstanceWindowCoordinator<BiologyCodexBingoWindow> windowHost;
    private bool disposed;

    public BiologyCodexBingoWindowCoordinator(
        BiologyCodexBingoViewModel viewModel,
        Window owner,
        Func<CodexBingoNearestRequest, Task> nearestSearchHandler
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        this.nearestSearchHandler =
            nearestSearchHandler ?? throw new ArgumentNullException(nameof(nearestSearchHandler));
        windowHost = new SingleInstanceWindowCoordinator<BiologyCodexBingoWindow>(owner);
        viewModel.SetWindowOpener(ShowOrActivateAsync);
        viewModel.SetNearestSearchHandler(OpenNearestSearchAsync);
    }

    public bool IsVisible => windowHost.IsVisible;

    public Task<bool> ShowOrActivateAsync() =>
        windowHost.ShowOrActivateAsync(() => new BiologyCodexBingoWindow(viewModel), prepareAsync: InitializeAsync);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        viewModel.SetWindowOpener(null);
        viewModel.SetNearestSearchHandler(null);
        windowHost.Dispose();
    }

    private async Task<bool> InitializeAsync()
    {
        await viewModel.EnsureInitializedAsync();
        return true;
    }

    private async Task OpenNearestSearchAsync(CodexBingoNearestRequest request)
    {
        await nearestSearchHandler(request);
        owner.Activate();
    }
}
