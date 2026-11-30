using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Infrastructure;

namespace SrvSurvey.Desktop.Tests.Platform;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class OffscreenLiveOverlayTests
{
    [AvaloniaFact]
    public void LivePanelBindsAndClicksWithoutADesktopGameWindow()
    {
        var registry = new OverlayWindowRegistry();
        using var harness = new HostedOverlayTestHarness(
            registry,
            presentationMode: OverlayPresentationMode.OffscreenVr
        )
        {
            GameWindow = GameWindowSnapshot.Unavailable,
        };
        var model = new LiveModel();
        var button = new Button { Content = "Click", Height = 40 };
        var background = new Border { Padding = new Thickness(16), Child = button };
        background.Bind(Border.BackgroundProperty, new Binding(nameof(LiveModel.Tint)));
        var panel = new UserControl { Height = 100, Content = background };
        panel.Bind(Layoutable.WidthProperty, new Binding(nameof(LiveModel.PanelWidth)));
        int clicks = 0;
        int mappedWindows = 0;
        button.Click += (_, _) => clicks++;
        using HostedOverlayWindow host = harness.Session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotJumpInfo",
                _ =>
                {
                    var window = new Window
                    {
                        Width = 600,
                        SizeToContent = SizeToContent.Height,
                        Content = panel,
                        DataContext = model,
                    };
                    window.Opened += (_, _) => mappedWindows++;
                    return window;
                },
                (_, _) => default
            )
        );
        registry.SetVrPresentationActive(true);
        host.Reconcile(true);
        CommitComposition();

        var surface = VrOverlaySurface.FromWindow(Assert.Single(registry.Snapshot()));
        Assert.True(surface.IsVisible);
        Assert.Same(model, panel.DataContext);
        Assert.Null(surface.Root.TryGetPlatformHandle());
        Assert.Equal(250, surface.RenderSource.Bounds.Width);
        VrOverlayFrame blue = VrOverlayFrameRenderer.Render(
            surface.RenderSource,
            surface.RenderSource.Bounds.Size,
            surface.Root.RenderScaling
        );
        Assert.Equal(255, blue.RgbaBytes[2]);
        model.Tint = Brushes.Red;
        model.PanelWidth = 720;
        harness.Tick();
        CommitComposition();
        Assert.Equal(720, surface.RenderSource.Bounds.Width);
        VrOverlayFrame red = VrOverlayFrameRenderer.Render(
            surface.RenderSource,
            surface.RenderSource.Bounds.Size,
            surface.Root.RenderScaling
        );
        Assert.Equal(255, red.RgbaBytes[0]);
        Assert.Equal(0, red.RgbaBytes[2]);
        using var router = new VrOverlayInputRouter();
        router.Dispatch(
            surface,
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 30, 30)
        );
        router.Dispatch(
            surface,
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 30, 30)
        );
        Assert.Equal(1, clicks);
        Assert.Equal(0, mappedWindows);
        Assert.False(Assert.IsType<Window>(host.CurrentWindow).IsVisible);
    }

    [AvaloniaFact]
    public void VrAvailabilityAndVisibilityRulesControlTheLivePresentationLifetime()
    {
        var registry = new OverlayWindowRegistry();
        using var harness = new HostedOverlayTestHarness(
            registry,
            presentationMode: OverlayPresentationMode.OffscreenVr
        )
        {
            GameWindow = GameWindowSnapshot.Unavailable,
        };
        int started = 0;
        int ended = 0;
        using HostedOverlayWindow host = harness.Session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotJumpInfo",
                _ => new Window
                {
                    Width = 600,
                    Content = new Border { Height = 100, Background = Brushes.Blue },
                },
                (_, _) => default
            )
            {
                BeginPresentation = () =>
                {
                    started++;
                    return true;
                },
                EndPresentation = () => ended++,
            }
        );
        host.Reconcile(true);
        Assert.Empty(registry.Snapshot());
        Assert.Equal(0, started);
        registry.SetVrPresentationActive(true);
        harness.Tick();
        var first = VrOverlaySurface.FromWindow(Assert.Single(registry.Snapshot()));
        Assert.True(host.IsVisible);
        registry.SetUserVisibility("PlotJumpInfo", false);
        harness.Tick();
        Assert.False(Assert.Single(registry.Snapshot()).IsVisible);
        registry.SetUserVisibility("PlotJumpInfo", true);
        harness.Tick();
        Assert.True(Assert.Single(registry.Snapshot()).IsVisible);
        registry.SetVrPresentationActive(false);
        harness.Tick();
        Assert.Empty(registry.Snapshot());
        Assert.False(first.Root.IsVisible);
        Assert.Null(first.Root.Content);
        Assert.Equal(1, ended);
        registry.SetVrPresentationActive(true);
        harness.Tick();
        var reopened = VrOverlaySurface.FromWindow(Assert.Single(registry.Snapshot()));
        Assert.Same(first.Root, reopened.Root);
        Assert.NotSame(first.RenderSource, reopened.RenderSource);
        host.Reconcile(false);
        Assert.Empty(registry.Snapshot());
        Assert.Equal(2, started);
        Assert.Equal(2, ended);
    }

    private static void CommitComposition()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class LiveModel : INotifyPropertyChanged
    {
        private IBrush tint = Brushes.Blue;
        private double panelWidth = 250;
        public event PropertyChangedEventHandler? PropertyChanged;
        public IBrush Tint
        {
            get => tint;
            set
            {
                tint = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tint)));
            }
        }
        public double PanelWidth
        {
            get => panelWidth;
            set
            {
                panelWidth = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PanelWidth)));
            }
        }
    }
}
