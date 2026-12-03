using Avalonia;
using Avalonia.Controls;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>A VR render/input surface, independent of desktop window placement.</summary>
internal sealed record VrOverlaySurface(
    TopLevel Root,
    string PlotterName,
    Visual RenderSource,
    bool IsVisible,
    float Alpha
)
{
    public static VrOverlaySurface FromWindow(RegisteredOverlayWindow registration) =>
        new(
            TopLevel.GetTopLevel(registration.RenderSource) ?? registration.Window,
            registration.PlotterName,
            registration.RenderSource,
            registration.IsVisible,
            registration.PresentationVisual is null ? 1f : (float)registration.Window.Opacity
        );
}
