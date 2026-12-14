using System.Windows.Input;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class GuardianZoomOverlayViewModel
{
    public GuardianZoomOverlayViewModel(Action<bool> adjustZoom)
    {
        ArgumentNullException.ThrowIfNull(adjustZoom);
        ZoomInCommand = new WorkspaceCommand(() => adjustZoom(true));
        ZoomOutCommand = new WorkspaceCommand(() => adjustZoom(false));
    }

    public ICommand ZoomInCommand { get; }

    public ICommand ZoomOutCommand { get; }
}
