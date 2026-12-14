using Avalonia.Controls;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform;

public sealed class SystemNotesWindowCoordinator : IDisposable
{
    private readonly SystemNotesViewModel viewModel;
    private readonly SingleInstanceWindowCoordinator<SystemNotesWindow> windowHost;
    private bool disposed;

    public SystemNotesWindowCoordinator(SystemNotesViewModel viewModel, Window owner)
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        windowHost = new SingleInstanceWindowCoordinator<SystemNotesWindow>(
            owner,
            onWindowClosed: _ => this.viewModel.CloseSession()
        );
        this.viewModel.SetWindowOpener(ShowOrActivateAsync);
    }

    public bool IsVisible => windowHost.IsVisible;

    public Task<bool> ShowOrActivateAsync() =>
        windowHost.ShowOrActivateAsync(
            () => new SystemNotesWindow(viewModel),
            () => viewModel.HasCurrentSystem,
            viewModel.LoadCurrentAsync,
            guardConcurrentOpen: true
        );

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        viewModel.SetWindowOpener(null);
        bool wasVisible = windowHost.IsVisible;
        windowHost.Dispose();
        if (!wasVisible)
        {
            viewModel.CloseSession();
        }
    }
}
