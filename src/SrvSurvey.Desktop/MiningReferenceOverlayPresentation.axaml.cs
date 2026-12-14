using Avalonia.Controls;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop;

public sealed partial class MiningReferenceOverlayPresentation
    : UserControl,
        IOverlayPanelSizePolicy,
        IOverlayPanelViewportAware
{
    public bool AutoWidth => true;

    public bool AutoHeight => true;

    public bool FollowPlacementAnchors => true;

    void IOverlayPanelViewportAware.SetAvailableHeight(double height) => ReferencePanel.MaxHeight = height;

    public MiningReferenceOverlayPresentation()
    {
        InitializeComponent();
    }
}
