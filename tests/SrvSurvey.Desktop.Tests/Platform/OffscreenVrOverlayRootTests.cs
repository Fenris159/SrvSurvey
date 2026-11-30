using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Infrastructure;

namespace SrvSurvey.Desktop.Tests.Platform;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class OffscreenVrOverlayRootTests
{
    [AvaloniaFact]
    public void WindowlessPanelRendersAndClicksANestedReleaseButton()
    {
        var button = new Button { Content = "Press", Height = 40 };
        var content = new Border
        {
            Padding = new Thickness(16),
            Background = Brushes.Blue,
            Child = button,
        };
        using var root = new OffscreenVrOverlayRoot(content, 240);
        CommitComposition();
        var surface = new VrOverlaySurface(root, "PlotJumpInfo", content, true, 1);
        using var router = new VrOverlayInputRouter();
        int clicks = 0;
        button.Click += (_, _) => clicks++;

        Assert.Null(root.TryGetPlatformHandle());
        VrOverlayFrame frame = VrOverlayFrameRenderer.Render(content, content.Bounds.Size, root.RenderScaling);
        Assert.Equal(240, frame.Width);
        Assert.Equal(72, frame.Height);
        Assert.Equal(255, frame.RgbaBytes[3]);
        router.Dispatch(
            surface,
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 30, 30)
        );
        Assert.True(button.IsPressed);
        Assert.Equal(0, clicks);
        router.Dispatch(
            surface,
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 30, 30)
        );
        Assert.Equal(1, clicks);
        Assert.False(router.HasCapture);
    }

    [AvaloniaFact]
    public void FocusedPanelGrowsItsHitTestAreaAndShrinksWithItsContent()
    {
        var first = new Button { Content = "First", Height = 40 };
        var stack = new StackPanel { Children = { first } };
        var content = new Border { Padding = new Thickness(16), Child = stack };
        using var root = new OffscreenVrOverlayRoot(content, 240);
        CommitComposition();
        using var router = new VrOverlayInputRouter();
        var surface = new VrOverlaySurface(root, "PlotJumpInfo", content, true, 1);
        Click(router, surface, 30);
        Assert.True(first.IsFocused);

        var second = new Button { Content = "Second", Height = 60 };
        int clicks = 0;
        second.Click += (_, _) => clicks++;
        stack.Children.Add(second);
        root.SynchronizeLayout();
        CommitComposition();
        Assert.Equal(new Size(240, 132), root.ClientSize);
        Click(router, surface, 80);
        Assert.Equal(1, clicks);

        stack.Children.Remove(second);
        root.SynchronizeLayout();
        CommitComposition();
        Assert.Equal(new Size(240, 72), root.ClientSize);
    }

    private static void Click(VrOverlayInputRouter router, VrOverlaySurface surface, double y)
    {
        router.Dispatch(
            surface,
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 30, y)
        );
        router.Dispatch(
            surface,
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 30, y)
        );
    }

    private static void CommitComposition()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }
}
