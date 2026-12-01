using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Platform;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class OffscreenLiveOverlayTests
{
    [AvaloniaTheory]
    [InlineData(false, 600)]
    [InlineData(true, 720)]
    public void FirstPublishedFrameHasItsRoleTypographyAndFinalScale(bool legacyDesktopScale, double expectedWidth)
    {
        var registry = new OverlayWindowRegistry();
        var layout = new LegacyOverlayLayout(
            new Dictionary<string, LegacyOverlayPlacement>
            {
                ["PlotJumpInfo"] = OverlayLayoutCatalog.GetRequired("PlotJumpInfo").DefaultPlacement with
                {
                    ScaleIndex = legacyDesktopScale ? 3 : 0,
                },
            },
            1,
            null
        );
        var text = new TextBlock { Text = "Caption", Classes = { "eyebrow", "type-caption" } };
        var panel = new UserControl { Width = 600, Content = text };
        var observedWidths = new List<double>();
        var observedFontSizes = new List<double>();
        registry.Changed += (_, _) =>
        {
            foreach (RegisteredOverlayWindow surface in registry.Snapshot().Where(surface => surface.IsVisible))
            {
                observedWidths.Add(surface.RenderSource.Bounds.Width);
                observedFontSizes.Add(text.FontSize);
            }
        };
        using var presentation = new OffscreenLiveOverlayPresentation(registry);
        presentation.Open(
            new PassiveOverlayWindowDefinition("PlotJumpInfo", _ => new Window { Content = panel }, (_, _) => default)
            {
                // Simulate the source desktop's 2x scale before content moves to its 1x VR root.
                ConfigureWindow = legacyDesktopScale ? window => OverlayThemeResources.ApplyScale(window, 3, 2) : null,
            },
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            layout
        );

        Assert.Equal(expectedWidth, Assert.Single(observedWidths));
        Assert.Equal(10, Assert.Single(observedFontSizes));
    }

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

        // Accessible game windows still update GameWindow for capture gates without gating offscreen VR presentation.
        Assert.False(host.GameWindow.IsAvailable);
        harness.GameWindow = HostedOverlayTestHarness.AvailableGameWindow;
        harness.Tick();
        Assert.Equal(HostedOverlayTestHarness.AvailableGameWindow, host.GameWindow);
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
        // Registry observers publish immediately; reattachment must not wait for a host poll.
        Assert.Same(first.Root, VrOverlaySurface.FromWindow(Assert.Single(registry.Snapshot())).Root);
        Assert.NotNull(first.Root.Content);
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

    [AvaloniaFact]
    public void MultiGameCommanderPanelOpensInOffscreenVrModeWithoutADesktopGameWindow()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"SrvSurvey-offscreen-multigame-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var registry = new OverlayWindowRegistry();
            using var harness = new HostedOverlayTestHarness(
                registry,
                presentationMode: OverlayPresentationMode.OffscreenVr
            )
            {
                GameWindow = GameWindowSnapshot.Unavailable,
            };
            var switcher = new StubGameWindowSwitcher { AvailableWindowCount = 0 };
            var processDetector = new StubEliteGameProcessDetector { ProcessCount = 2 };
            using var commanderInstances = new CommanderInstancesViewModel(
                new CommanderProfileCatalog(tempDirectory),
                new StubCommanderLauncher(),
                tempDirectory,
                "F123",
                switcher,
                processDetector
            );
            commanderInstances.UpdateCurrent("F123", "Drew");
            var overlayBehavior = new OverlayBehaviorViewModel(
                new OverlayBehaviorSettingsStore(Path.Combine(tempDirectory, "ui-settings.json"))
            );
            using var coordinator = new MultiGameCommanderOverlayCoordinator(
                commanderInstances,
                overlayBehavior,
                harness.Session,
                isApplicationActive: () => false
            );

            Assert.False(coordinator.IsVisible);
            Assert.Empty(registry.Snapshot());

            registry.SetVrPresentationActive(true);
            CommitComposition();

            Assert.True(coordinator.IsVisible);
            RegisteredOverlayWindow surface = Assert.Single(registry.Snapshot());
            Assert.Equal("PlotMultiGameCommander", surface.PlotterName);
            Assert.True(surface.IsVisible);
            Assert.False(surface.Window.IsVisible);

            overlayBehavior.HideMultiGameCommanderOverlay = true;
            Assert.False(coordinator.IsVisible);
            Assert.Empty(registry.Snapshot());

            overlayBehavior.HideMultiGameCommanderOverlay = false;
            Assert.True(coordinator.IsVisible);

            coordinator.SetSuppressed(true);
            Assert.False(coordinator.IsVisible);

            coordinator.SetSuppressed(false);
            Assert.True(coordinator.IsVisible);

            processDetector.ProcessCount = 1;
            commanderInstances.RefreshGameWindowCount();
            Assert.False(coordinator.IsVisible);
            Assert.Empty(registry.Snapshot());
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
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

    private sealed class StubCommanderLauncher : ICommanderInstanceLauncher
    {
        public Task LaunchAsync(
            string frontierId,
            string journalDirectory,
            CancellationToken cancellationToken = default
        ) => Task.CompletedTask;
    }

    private sealed class StubGameWindowSwitcher : IGameWindowSwitcher
    {
        public int AvailableWindowCount { get; set; }

        public int GetAvailableWindowCount() => AvailableWindowCount;

        public bool TryActivateCurrent() => true;

        public bool TryActivateNext() => true;

        public void Dispose() { }
    }

    private sealed class StubEliteGameProcessDetector : IEliteGameProcessDetector
    {
        public int? ProcessCount { get; set; }

        public bool IsRunning() => ProcessCount is > 0;

        public int? TryGetRunningProcessCount() => ProcessCount;
    }
}
