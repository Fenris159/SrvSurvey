using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Platform;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class HostedOverlayWindowTests
{
    /// <summary>Verifies live spherical-search growth and shrinkage preserve the saved window anchor.</summary>
    [AvaloniaTheory]
    [InlineData(LegacyHorizontalAnchor.Left, LegacyVerticalAnchor.Top, false, 1)]
    [InlineData(LegacyHorizontalAnchor.Right, LegacyVerticalAnchor.Bottom, false, 1)]
    [InlineData(LegacyHorizontalAnchor.Center, LegacyVerticalAnchor.Middle, false, 1)]
    [InlineData(LegacyHorizontalAnchor.Right, LegacyVerticalAnchor.Top, true, 1)]
    [InlineData(LegacyHorizontalAnchor.Left, LegacyVerticalAnchor.Bottom, true, 1)]
    [InlineData(LegacyHorizontalAnchor.Right, LegacyVerticalAnchor.Bottom, true, 1)]
    [InlineData(LegacyHorizontalAnchor.Right, LegacyVerticalAnchor.Bottom, true, 1.5)]
    [InlineData(LegacyHorizontalAnchor.Center, LegacyVerticalAnchor.Middle, true, 1.5)]
    public async Task SphericalSearchFollowsLiveContentAndItsSavedAnchor(
        LegacyHorizontalAnchor horizontal,
        LegacyVerticalAnchor vertical,
        bool savedSize,
        double scaling
    )
    {
        const string name = "PlotSphericalSearch";
        var platform = new RecordingOverlayPlatform();
        var timer = new ManualHostedOverlayTimer();
        var layout = new LegacyOverlayLayout(
            new Dictionary<string, LegacyOverlayPlacement>
            {
                [name] = new(
                    horizontal,
                    horizontal == LegacyHorizontalAnchor.Center ? 0 : 24,
                    vertical,
                    vertical == LegacyVerticalAnchor.Middle ? 0 : 40,
                    1,
                    SizeOverride: savedSize ? new(240, 120) : null
                ),
            },
            null,
            null
        );
        using var model = (SphericalSearchOverlayViewModel)OverlayEditorPreviewCatalog.Create(name);
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Spherical search autosizing"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => timer,
                layout
            )
        );
        using HostedOverlayWindow host = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                name,
                _ =>
                {
                    var searchWindow = new SphericalSearchOverlayWindow(model);
                    searchWindow.SetRenderScaling(scaling);
                    return searchWindow;
                },
                (_, _) => default
            )
        );
        host.Reconcile(true);
        Window window = Assert.IsType<SphericalSearchOverlayWindow>(host.CurrentWindow);
        using WriteableBitmap? initial = window.CaptureRenderedFrame();
        timer.Pulse();
        PixelSize initialSize = OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, name));
        model.Sphere.LoadProfile(
            "F123",
            "Drew",
            true,
            new SphereLimitSnapshot(true, "Sol", new GalacticCoordinate(0, 0, 0), 50)
        );
        model.InstallEditorPreview(
            "Praea Euq IL-P c5-123456789 (Expedition staging system)",
            "Eol Prou AA-A h123456789",
            "Sol",
            "Sol"
        );
        await model.Sphere.UpdateNavigationAsync(null, new EliteStatus { GuiFocus = GuiFocus.GalaxyMap });
        using WriteableBitmap? expanded = window.CaptureRenderedFrame();
        timer.Pulse();
        window.UpdateLayout();
        PixelSize expandedSize = OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, name));
        Assert.True(
            expandedSize.Width > initialSize.Width,
            $"Width stayed {initialSize.Width} -> {expandedSize.Width}."
        );
        Assert.True(
            expandedSize.Height > initialSize.Height,
            $"Height stayed {initialSize.Height} -> {expandedSize.Height}."
        );
        Assert.Equal(layout.GetPosition(name, AvailableGameWindow.ClientBounds, expandedSize), window.Position);
        Assert.True(window.ClientSize.Width * scaling >= expandedSize.Width - 1);
        Assert.True(window.ClientSize.Height * scaling >= expandedSize.Height - 1);
        model.InstallEditorPreview("Sol", "Sol", "Sol", "Sol");
        using WriteableBitmap? shorterText = window.CaptureRenderedFrame();
        timer.Pulse();
        PixelSize shorterSize = OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, name));
        Assert.True(shorterSize.Width < expandedSize.Width);
        Assert.Equal(expandedSize.Height, shorterSize.Height);
        Assert.Equal(layout.GetPosition(name, AvailableGameWindow.ClientBounds, shorterSize), window.Position);
        await model.Sphere.UpdateNavigationAsync(null, new EliteStatus { GuiFocus = GuiFocus.NoFocus });
        using WriteableBitmap? contracted = window.CaptureRenderedFrame();
        timer.Pulse();
        Assert.Equal(initialSize, OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, name)));
        Assert.Equal(layout.GetPosition(name, AvailableGameWindow.ClientBounds, initialSize), window.Position);
    }

    /// <summary>Live growth retains the chosen corner while leaving persisted coordinates unchanged.</summary>
    [AvaloniaTheory]
    [InlineData(30, false)]
    [InlineData(1700, true)]
    public void ResizingLiveContentKeepsItsInwardTopCornerWithoutEditingTheLayout(int x, bool right)
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer();
        var layout = new LegacyOverlayLayout(
            new Dictionary<string, LegacyOverlayPlacement>
            {
                ["PlotTrackTarget"] = new(LegacyHorizontalAnchor.Left, x, LegacyVerticalAnchor.Bottom, 900, 1),
            },
            null,
            null
        );
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Growth test"),
            new OverlayPresentationSessionDependencies(() => platform, () => tracker, _ => timer, layout)
        );
        using HostedOverlayWindow host = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 100, Height = 80 },
                (_, _) => new PixelPoint(x, 100)
            )
        );
        host.Reconcile(true);
        Window window = Assert.IsType<Window>(host.CurrentWindow);
        Dispatcher.UIThread.RunJobs();
        timer.Pulse();
        PixelPoint initial = window.Position;
        PixelSize initialSize = OverlayWindowMetrics.GetPixelSize(
            new RegisteredOverlayWindow(window, "PlotTrackTarget")
        );
        window.Width = 300;
        window.Height = 200;
        Dispatcher.UIThread.RunJobs();
        timer.Pulse();
        PixelSize grown = OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, "PlotTrackTarget"));
        Assert.Equal(initial.Y, window.Position.Y);
        Assert.Equal(initial.X + (right ? initialSize.Width : 0), window.Position.X + (right ? grown.Width : 0));
        window.Width = initialSize.Width;
        window.Height = initialSize.Height;
        Dispatcher.UIThread.RunJobs();
        timer.Pulse();
        Assert.Equal(initial, window.Position);
        Assert.Equal(x, layout.Placements["PlotTrackTarget"].HorizontalOffset);
        Assert.Equal(LegacyVerticalAnchor.Bottom, layout.Placements["PlotTrackTarget"].Vertical);
    }

    /// <summary>Hosted panels remain visible after height growth and respect a combined canvas smaller than its monitor.</summary>
    [AvaloniaTheory]
    [InlineData(OverlayPresentationMode.MultipleWindows)]
    [InlineData(OverlayPresentationMode.CombinedWindow)]
    public void GrowthFitsTheActivePresentationBounds(OverlayPresentationMode mode)
    {
        var bounds = new PixelRect(100, 100, 800, 600);
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(new GameWindowSnapshot((nint)1, 42, bounds, true, true));
        var timer = new ManualHostedOverlayTimer();
        var layout = new LegacyOverlayLayout(
            new Dictionary<string, LegacyOverlayPlacement>
            {
                ["PlotTrackTarget"] = new(LegacyHorizontalAnchor.Right, 10, LegacyVerticalAnchor.Top, 500, 1),
            },
            null,
            null
        );
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(mode, "Viewport regression"),
            new OverlayPresentationSessionDependencies(() => platform, () => tracker, _ => timer, layout)
        );
        using HostedOverlayWindow host = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 128, Height = 80 },
                (_, _) => bounds.Position
            )
        );
        host.Reconcile(true);
        Window window = Assert.IsType<Window>(host.CurrentWindow);
        Dispatcher.UIThread.RunJobs();
        timer.Pulse();
        PixelPoint original = window.Position;
        window.Width = 400;
        window.Height = 400;
        Dispatcher.UIThread.RunJobs();
        timer.Pulse();
        PixelRect limit = mode == OverlayPresentationMode.CombinedWindow ? bounds : window.Screens.Primary!.Bounds;
        PixelSize size = OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, "PlotTrackTarget"));
        Assert.InRange(window.Position.X + size.Width, limit.X, limit.Right);
        Assert.InRange(window.Position.Y + size.Height, limit.Y, limit.Bottom);
        if (mode == OverlayPresentationMode.CombinedWindow)
        {
            CombinedOverlayProjection projection = Assert.IsType<CombinedOverlayProjection>(
                CombinedOverlayProjection.Create(bounds, window.Position, new Size(size.Width, size.Height), 1)
            );
            Assert.Equal(size.Width, projection.InputRegion.Width);
        }
        window.Width = 128;
        window.Height = 80;
        Dispatcher.UIThread.RunJobs();
        timer.Pulse();
        Assert.Equal(original, window.Position);
    }

    /// <summary>Growth anchoring retains a coordinator's bottom margin and safe working area.</summary>
    [AvaloniaFact]
    public void GrowthRetainsCustomPlacementSafetyBounds()
    {
        var bounds = new PixelRect(0, 0, 1920, 1080);
        var safeBounds = new PixelRect(0, 0, 1920, 1040);
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(new GameWindowSnapshot((nint)1, 42, bounds, true, true));
        var timer = new ManualHostedOverlayTimer();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Custom safety bounds"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty
            )
        );
        using HostedOverlayWindow host = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 128, Height = 100 },
                (_, _) => new PixelPoint(20, 900)
            )
            {
                Placement = placement =>
                {
                    placement.VisibleBounds = safeBounds;
                    return new PixelPoint(20, 900);
                },
            }
        );
        host.Reconcile(true);
        Window window = Assert.IsType<Window>(host.CurrentWindow);
        window.Height = 400;
        Dispatcher.UIThread.RunJobs();
        timer.Pulse();
        Assert.Equal(new PixelPoint(20, 640), window.Position);
    }

    /// <summary>Legacy anchors use fully measured content on first opening instead of the window's provisional startup bounds.</summary>
    [AvaloniaTheory]
    [InlineData(LegacyHorizontalAnchor.Center, LegacyVerticalAnchor.Middle, 0)]
    [InlineData(LegacyHorizontalAnchor.Left, LegacyVerticalAnchor.Top, 20)]
    [InlineData(LegacyHorizontalAnchor.Right, LegacyVerticalAnchor.Bottom, 20)]
    public void LegacyPositionsUseMeasuredContentOnFirstOpening(
        LegacyHorizontalAnchor horizontal,
        LegacyVerticalAnchor vertical,
        int offset
    )
    {
        const string name = "PlotBodyInfo";
        var bounds = new PixelRect(0, 0, 1920, 1080);
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(new GameWindowSnapshot((nint)1, 42, bounds, true, true));
        var timer = new ManualHostedOverlayTimer();
        var layout = new LegacyOverlayLayout(
            new Dictionary<string, LegacyOverlayPlacement>
            {
                [name] = new(
                    horizontal,
                    offset,
                    vertical,
                    offset,
                    1,
                    TypographyScale: new(100, 100, 100, 100, 100, 100, 100)
                ),
            },
            null,
            null
        );
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Legacy startup positions"),
            new OverlayPresentationSessionDependencies(() => platform, () => tracker, _ => timer, layout)
        );
        using HostedOverlayWindow host = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                name,
                _ => new BodyInformationOverlayWindow(
                    (SystemSurveyOverlayViewModel)OverlayEditorPreviewCatalog.Create(name, 0)
                ),
                (_, _) => default
            )
        );
        host.Reconcile(true);
        Window window = Assert.IsType<BodyInformationOverlayWindow>(host.CurrentWindow);
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            using WriteableBitmap? frame = window.CaptureRenderedFrame();
            timer.Pulse();
        }
        PixelSize size = OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, name));
        Assert.Equal(layout.GetPosition(name, bounds, size), window.Position);
    }

    /// <summary>Combined presentation bounds drive growth even when the native source window retains its size.</summary>
    [AvaloniaFact]
    public void ReparentedPresentationGrowthKeepsTheCornerWhenNativeWindowSizeIsUnchanged()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer();
        var registry = new OverlayWindowRegistry();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Presentation growth test"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty
            )
            {
                WindowRegistry = registry,
            }
        );
        using HostedOverlayWindow host = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 128, Height = 108 },
                (_, _) => new PixelPoint(1700, 30)
            )
        );
        host.Reconcile(true);
        Dispatcher.UIThread.RunJobs();
        Window window = Assert.IsType<Window>(host.CurrentWindow);
        PixelPoint initial = window.Position;
        PixelSize nativeSize = OverlayWindowMetrics.GetPixelSize(
            new RegisteredOverlayWindow(window, "PlotTrackTarget")
        );
        var presentation = new Border();
        presentation.Measure(new Size(nativeSize.Width, nativeSize.Height));
        presentation.Arrange(new Rect(0, 0, nativeSize.Width, nativeSize.Height));
        registry.SetPresentationVisual(window, presentation);
        timer.Pulse();
        presentation.Measure(new Size(300, 200));
        presentation.Arrange(new Rect(0, 0, 300, 200));
        timer.Pulse();
        Assert.Equal(new PixelPoint(initial.X + nativeSize.Width - 300, initial.Y), window.Position);
        Assert.Equal(
            nativeSize,
            OverlayWindowMetrics.GetPixelSize(new RegisteredOverlayWindow(window, "PlotTrackTarget"))
        );
    }

    /// <summary>Mining warnings follow detection range, game focus, and the active vehicle through hosted visibility policy.</summary>
    [AvaloniaFact]
    public async Task MiningWarningHostFollowsRangeFocusAndVehicleChanges()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-mining-warning-{Guid.NewGuid():N}");
        try
        {
            using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
            var scan = new SystemScanState();
            foreach (
                string? json in new[]
                {
                    """{"event":"Location","StarSystem":"Test","SystemAddress":42}""",
                    """{"event":"Scan","StarSystem":"Test","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Radius":1000000,"PlanetClass":"Rocky body"}""",
                }
            )
            {
                Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? envelope, out _));
                scan.Apply(envelope!);
            }
            var commander = new SurfaceSurveySessionContext("F123", "Test", "Test", 42, null);
            var status = new EliteStatus
            {
                Flags = StatusFlags.InSrv | StatusFlags.HasLatLong,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            };
            await mining.ApplyUpdateAsync(commander, scan.CreateSnapshot(), status, "mev_rhino");
            await mining.ToggleRigAsync(1);
            var trackers = new List<RecordingGameWindowTracker>();
            var timers = new List<ManualHostedOverlayTimer>();
            var platform = new RecordingOverlayPlatform();
            var registry = new OverlayWindowRegistry();
            using var session = OverlayPresentationSession.CreateForAdapters(
                new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Mining warning test"),
                new OverlayPresentationSessionDependencies(
                    () => platform,
                    () =>
                    {
                        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
                        trackers.Add(tracker);
                        return tracker;
                    },
                    _ =>
                    {
                        var timer = new ManualHostedOverlayTimer();
                        timers.Add(timer);
                        return timer;
                    },
                    LegacyOverlayLayout.Empty,
                    WindowRegistry: registry
                )
            );
            using var coordinator = new SurfaceMiningOverlayCoordinator(mining, session);
            Assert.False(coordinator.IsWarningVisible);
            EliteStatus far = status with { Latitude = .25 };
            await mining.ApplyUpdateAsync(commander, scan.CreateSnapshot(), far, "mev_rhino");
            Assert.True(coordinator.IsWarningVisible);
            MiningWarningOverlayWindow warning = Assert.Single(
                platform.PreparedWindows.OfType<MiningWarningOverlayWindow>()
            );
            Assert.True(warning.Topmost);
            Assert.True(registry.TryGetPlotterName(warning, out string? name));
            Assert.Equal("PlotMiningWarning", name);
            foreach (RecordingGameWindowTracker tracker in trackers)
            {
                tracker.Snapshot = AvailableGameWindow with { IsForeground = false };
            }

            foreach (ManualHostedOverlayTimer timer in timers)
            {
                timer.Pulse();
            }

            Assert.False(coordinator.IsWarningVisible);
            foreach (RecordingGameWindowTracker tracker in trackers)
            {
                tracker.Snapshot = AvailableGameWindow;
            }

            foreach (ManualHostedOverlayTimer timer in timers)
            {
                timer.Pulse();
            }

            Assert.True(coordinator.IsWarningVisible);
            coordinator.SetSuppressed(true);
            Assert.False(coordinator.IsWarningVisible);
            coordinator.SetSuppressed(false);
            Assert.True(coordinator.IsWarningVisible);
            await mining.ApplyUpdateAsync(commander, scan.CreateSnapshot(), status, "mev_rhino");
            Assert.False(coordinator.IsWarningVisible);
            await mining.ApplyUpdateAsync(commander, scan.CreateSnapshot(), far, "mev_rhino");
            Assert.True(coordinator.IsWarningVisible);
            await mining.ApplyUpdateAsync(
                commander,
                scan.CreateSnapshot(),
                far with
                {
                    Flags = StatusFlags.HasLatLong,
                    Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet,
                },
                "mev_rhino",
                parkedSrvType: "mev_rhino"
            );
            Assert.False(coordinator.IsWarningVisible);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [AvaloniaFact]
    public void DispatcherTimerSupportsItsHostedLifecycle()
    {
        var timer = new DispatcherHostedOverlayTimer(TimeSpan.FromMinutes(1));
        int ticks = 0;
        EventHandler handler = (_, _) => ticks++;

        Exception? exception = Record.Exception(() =>
        {
            timer.Tick += handler;
            timer.Start();
            timer.Stop();
            timer.Tick -= handler;
            timer.Dispose();
        });

        Assert.Null(exception);
        Assert.Equal(0, ticks);
    }

    [AvaloniaFact]
    public void CurrentSessionReportsTheDetectedPresentationDecision()
    {
        OverlayPresentationDecision expected = OverlayPresentationModeSelector.DetectCurrent(
            OverlayPlatformCapabilities.DetectCurrent()
        );

        using var session = OverlayPresentationSession.CreateCurrent();

        Assert.Equal(expected, session.Decision);
    }

    [AvaloniaFact]
    public void EligibleIntentCreatesPositionsAndPreparesOneWindow()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer();
        var registry = new OverlayWindowRegistry();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty,
                WindowRegistry: registry
            )
        );
        var preparation = default(OverlayPreparationResult);
        int fallbackCalls = 0;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 128, Height = 108 },
                (gameBounds, windowSize) =>
                {
                    fallbackCalls++;
                    Assert.Equal(AvailableGameWindow.ClientBounds, gameBounds);
                    Assert.True(windowSize.Width > 0);
                    Assert.True(windowSize.Height > 0);
                    return new PixelPoint(25, 30);
                },
                result => preparation = result
            )
        );

        hosted.Reconcile(wantsWindow: true);

        Assert.True(hosted.IsVisible);
        Assert.Equal(OverlayHostHealth.Healthy, hosted.Health);
        Assert.Single(platform.PreparedWindows);
        Assert.Equal(new PixelPoint(25, 30), platform.PreparedWindows[0].Position);
        Assert.Equal("Prepared", preparation?.Status);
        Assert.Equal(1, fallbackCalls);
        Assert.True(timer.IsStarted);
        Assert.True(registry.TryGetPlotterName(platform.PreparedWindows[0], out string? registeredPlotter));
        Assert.Equal("PlotTrackTarget", registeredPlotter);
    }

    [AvaloniaFact]
    public void CustomEligibilityOpensWhileTheGameIsInTheBackground()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow with { IsForeground = false });
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Custom eligibility"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty
            )
        );
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 64, Height = 64 },
                (gameBounds, _) => gameBounds.Position
            )
            {
                IsGameWindowEligible = snapshot => snapshot.IsAvailable && snapshot.IsVisible,
            }
        );

        hosted.Reconcile(wantsWindow: true);

        Assert.True(hosted.IsVisible);
        Assert.Single(platform.PreparedWindows);
        tracker.Snapshot = AvailableGameWindow with { IsVisible = false };
        hosted.Reconcile(wantsWindow: true);
        Assert.False(hosted.IsVisible);
    }

    [AvaloniaFact]
    public void WindowFactoryFaultIsLatchedReportedAndNotRetried()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var diagnostics = new List<OverlayHostDiagnostic>();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty,
                diagnostics.Add
            )
        );
        int factoryCalls = 0;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ =>
                {
                    factoryCalls++;
                    throw new InvalidOperationException("Factory failed");
                },
                (_, _) => new PixelPoint(25, 30)
            )
        );

        hosted.Reconcile(wantsWindow: true);
        hosted.Reconcile(wantsWindow: true);

        Assert.False(hosted.IsVisible);
        Assert.Equal(OverlayHostHealth.Faulted, hosted.Health);
        Assert.Equal(1, factoryCalls);
        OverlayHostDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("PlotTrackTarget", diagnostic.PlotterName);
        Assert.Equal(OverlayHostPhase.Opening, diagnostic.Phase);
        Assert.Equal(OverlayHostHealth.Faulted, diagnostic.Health);
        Assert.Equal("Factory failed", diagnostic.Status);
        Assert.IsType<InvalidOperationException>(diagnostic.Exception);
    }

    [AvaloniaFact]
    public void NullWindowFactoryResultIsLatchedAsAHostFault()
    {
        var diagnostics = new List<OverlayHostDiagnostic>();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => new RecordingOverlayPlatform(),
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty,
                diagnostics.Add
            )
        );
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition("PlotTrackTarget", _ => null!, (_, _) => new PixelPoint(25, 30))
        );

        hosted.Reconcile(wantsWindow: true);

        Assert.Equal(OverlayHostHealth.Faulted, hosted.Health);
        Assert.False(hosted.IsVisible);
        OverlayHostDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Contains("returned null", diagnostic.Status);
    }

    [AvaloniaFact]
    public void UnsupportedCapabilitiesAreReportedOnceAndStopPolling()
    {
        var capabilities = OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxWayland);
        var platform = new RecordingOverlayPlatform(capabilities);
        var timer = new ManualHostedOverlayTimer();
        var diagnostics = new List<OverlayHostDiagnostic>();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => timer,
                LegacyOverlayLayout.Empty,
                diagnostics.Add
            )
        );
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 128, Height = 108 },
                (_, _) => new PixelPoint(25, 30)
            )
        );

        hosted.Reconcile(wantsWindow: true);
        hosted.Reconcile(wantsWindow: true);
        timer.Pulse();

        Assert.False(hosted.IsVisible);
        Assert.False(timer.IsStarted);
        Assert.Equal(OverlayHostHealth.Unsupported, hosted.Health);
        OverlayHostDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(OverlayHostPhase.Hidden, diagnostic.Phase);
        Assert.Equal(OverlayHostHealth.Unsupported, diagnostic.Health);
        Assert.Equal(capabilities.StatusText, diagnostic.Status);
    }

    [AvaloniaFact]
    public void DiagnosticSinkFailureDoesNotEscapeTheHostedLifecycle()
    {
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => new RecordingOverlayPlatform(),
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty,
                _ => throw new InvalidOperationException("Diagnostic sink failed")
            )
        );
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => throw new InvalidOperationException("Factory failed"),
                (_, _) => new PixelPoint(25, 30)
            )
        );

        Exception? exception = Record.Exception(() => hosted.Reconcile(wantsWindow: true));

        Assert.Null(exception);
        Assert.Equal(OverlayHostHealth.Faulted, hosted.Health);
    }

    [Fact]
    public void ConstructionFailureReleasesEarlierDependencyLeases()
    {
        var platform = new RecordingOverlayPlatform();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => throw new InvalidOperationException("Tracker failed"),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty
            )
        );

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            session.HostPassiveWindow(
                new PassiveOverlayWindowDefinition(
                    "PlotTrackTarget",
                    _ => new Window { Width = 128, Height = 108 },
                    (_, _) => new PixelPoint(25, 30)
                )
            )
        );

        Assert.Equal("Tracker failed", exception.Message);
        Assert.Equal(1, platform.DisposeCalls);
    }

    [Fact]
    public void NonPositivePollingIntervalIsRejectedBeforeLeaseAcquisition()
    {
        int platformFactoryCalls = 0;
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () =>
                {
                    platformFactoryCalls++;
                    return new RecordingOverlayPlatform();
                },
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty
            )
        );
        PassiveOverlayWindowDefinition definition = CreateDefinition() with { PollInterval = TimeSpan.Zero };

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            session.HostPassiveWindow(definition)
        );

        Assert.Equal("definition", exception.ParamName);
        Assert.Equal(0, platformFactoryCalls);
    }

    [Fact]
    public void TimerFactoryFailureReleasesPlatformAndTrackerLeases()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => throw new InvalidOperationException("Timer failed"),
                LegacyOverlayLayout.Empty
            )
        );

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            session.HostPassiveWindow(CreateDefinition())
        );

        Assert.Equal("Timer failed", exception.Message);
        Assert.Equal(1, platform.DisposeCalls);
        Assert.Equal(1, tracker.DisposeCalls);
    }

    [Fact]
    public void TimerStartFailureReleasesEveryAcquiredLease()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer
        {
            StartException = new InvalidOperationException("Timer start failed"),
        };
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty
            )
        );

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            session.HostPassiveWindow(CreateDefinition() with { Tick = () => { } })
        );

        Assert.Equal("Timer start failed", exception.Message);
        Assert.Equal(1, platform.DisposeCalls);
        Assert.Equal(1, tracker.DisposeCalls);
        Assert.Equal(1, timer.DisposeCalls);
    }

    [AvaloniaFact]
    public async Task BackgroundReconciliationCreatesWindowOnUiThread()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty
            )
        );
        int uiThread = Environment.CurrentManagedThreadId;
        int factoryThread = 0;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ =>
                {
                    factoryThread = Environment.CurrentManagedThreadId;
                    return new Window { Width = 128, Height = 108 };
                },
                (_, _) => new PixelPoint(25, 30)
            )
        );

        await Task.Run(() => hosted.Reconcile(wantsWindow: true));
        await Dispatcher.UIThread.InvokeAsync(() => { });

        Assert.True(hosted.IsVisible);
        Assert.Equal(uiThread, factoryThread);
    }

    [AvaloniaFact]
    public void ReentrantIntentChangeRunsOneCoalescedFollowUp()
    {
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => new RecordingOverlayPlatform(),
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty
            )
        );
        HostedOverlayWindow? hosted = null;
        int visibilityChanges = 0;
        hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 128, Height = 108 },
                (_, _) => new PixelPoint(25, 30),
                _ => hosted!.Reconcile(wantsWindow: false)
            )
        );
        hosted.VisibilityChanged += (_, _) => visibilityChanges++;

        hosted.Reconcile(wantsWindow: true);

        Assert.False(hosted.IsVisible);
        Assert.Equal(2, visibilityChanges);
    }

    [AvaloniaFact]
    public void VisibleNotificationIsDeferredUntilTheWindowCanOwnAChild()
    {
        var timer = new ManualHostedOverlayTimer();
        bool hideDuringFirstPreparation = true;
        var platform = new RecordingOverlayPlatform
        {
            PrepareAction = window =>
            {
                if (hideDuringFirstPreparation)
                {
                    hideDuringFirstPreparation = false;
                    window.Hide();
                }
            },
        };
        var diagnostics = new List<OverlayHostDiagnostic>();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => timer,
                LegacyOverlayLayout.Empty,
                diagnostics.Add
            )
        );
        using HostedOverlayWindow hosted = session.HostPassiveWindow(CreateDefinition());
        Window? child = null;
        hosted.VisibilityChanged += (_, _) =>
        {
            if (hosted.IsVisible)
            {
                child = new Window { Width = 64, Height = 64 };
                child.Show(hosted.CurrentWindow!);
            }
        };

        hosted.Reconcile(wantsWindow: true);

        Assert.Equal(OverlayHostHealth.Healthy, hosted.Health);
        Assert.False(hosted.IsVisible);
        Assert.Null(child);
        Assert.Empty(diagnostics);

        hosted.CurrentWindow!.Show();
        timer.Pulse();

        Assert.True(hosted.IsVisible);
        Assert.True(child?.IsVisible);
        child?.Close();
    }

    [AvaloniaFact]
    public void PassivePreparationFailureLatchesWithoutPublishingVisibility()
    {
        var platform = new RecordingOverlayPlatform
        {
            PreparationResult = new OverlayPreparationResult(
                IsPrepared: false,
                IsClickThrough: false,
                Status: "Click-through failed"
            ),
        };
        var diagnostics = new List<OverlayHostDiagnostic>();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty,
                diagnostics.Add
            )
        );
        int factoryCalls = 0;
        int visibilityChanges = 0;
        var observedPreparations = new List<OverlayPreparationResult>();
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ =>
                {
                    factoryCalls++;
                    return new Window { Width = 128, Height = 108 };
                },
                (_, _) => new PixelPoint(25, 30),
                observedPreparations.Add
            )
        );
        hosted.VisibilityChanged += (_, _) => visibilityChanges++;

        hosted.Reconcile(wantsWindow: true);
        hosted.Reconcile(wantsWindow: true);

        Assert.False(hosted.IsVisible);
        Assert.Equal(OverlayHostHealth.PassivePreparationFailed, hosted.Health);
        Assert.Equal(1, factoryCalls);
        Assert.Equal(0, visibilityChanges);
        Assert.Single(observedPreparations);
        OverlayHostDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(OverlayHostHealth.PassivePreparationFailed, diagnostic.Health);
        Assert.Equal("Click-through failed", diagnostic.Status);
    }

    [AvaloniaFact]
    public void ExternallyClosedWindowReopensWhileIntentRemainsEligible()
    {
        var timer = new ManualHostedOverlayTimer();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => new RecordingOverlayPlatform(),
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => timer,
                LegacyOverlayLayout.Empty
            )
        );
        var windows = new List<Window>();
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ =>
                {
                    var window = new Window { Width = 128, Height = 108 };
                    windows.Add(window);
                    return window;
                },
                (_, _) => new PixelPoint(25, 30)
            )
        );
        int visibilityChanges = 0;
        hosted.VisibilityChanged += (_, _) => visibilityChanges++;

        hosted.Reconcile(wantsWindow: true);
        windows[0].Close();
        timer.Pulse();

        Assert.True(hosted.IsVisible);
        Assert.Equal(2, windows.Count);
        Assert.Equal(3, visibilityChanges);
    }

    /// <summary>A hide/show request permits another opening after a transient failure, even when dispatched together.</summary>
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HideAndShowRetriesFailedOpening(bool factoryFails, bool backgroundRequest)
    {
        bool fail = true;
        using var overlays = new HostedOverlayTestHarness
        {
            Prepare = _ => new OverlayPreparationResult(!fail, !fail, fail ? "Failed" : "Prepared"),
        };
        using HostedOverlayWindow hosted = overlays.Session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => fail && factoryFails ? throw new InvalidOperationException("Transient failure") : new Window(),
                (_, _) => new PixelPoint(25, 30)
            )
        );

        hosted.Reconcile(true);
        Assert.False(hosted.IsVisible);
        Assert.Equal(
            factoryFails ? OverlayHostHealth.Faulted : OverlayHostHealth.PassivePreparationFailed,
            hosted.Health
        );

        fail = false;
        overlays.Tick();
        Assert.False(hosted.IsVisible);

        if (backgroundRequest)
        {
            await Task.Run(() =>
            {
                hosted.Reconcile(false);
                hosted.Reconcile(true);
            });
            Dispatcher.UIThread.RunJobs();
        }
        else
        {
            hosted.Reconcile(false);
            hosted.Reconcile(true);
        }

        Assert.True(hosted.IsVisible);
        Assert.Equal(OverlayHostHealth.Healthy, hosted.Health);
        Assert.Equal(factoryFails ? 1 : 2, overlays.PreparedWindows.Count);
    }

    [AvaloniaFact]
    public void SessionDisposalReleasesHostedResourcesExactlyOnce()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer();
        var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty
            )
        );
        HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Width = 128, Height = 108 },
                (_, _) => new PixelPoint(25, 30)
            )
        );

        session.Dispose();
        session.Dispose();
        hosted.Dispose();
        hosted.Reconcile(wantsWindow: true);

        Assert.Equal(OverlayHostHealth.Disposed, hosted.Health);
        Assert.Equal(1, platform.DisposeCalls);
        Assert.Equal(1, tracker.DisposeCalls);
        Assert.Equal(1, timer.DisposeCalls);
    }

    [AvaloniaFact]
    public void SessionDisposalContinuesAfterAHostedWindowFails()
    {
        var platforms = new List<RecordingOverlayPlatform>();
        var trackers = new List<RecordingGameWindowTracker>();
        var timers = new List<ManualHostedOverlayTimer>();
        var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () =>
                {
                    var platform = new RecordingOverlayPlatform
                    {
                        DisposeException = new InvalidOperationException("Platform disposal failed"),
                    };
                    platforms.Add(platform);
                    return platform;
                },
                () =>
                {
                    var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
                    trackers.Add(tracker);
                    return tracker;
                },
                _ =>
                {
                    var timer = new ManualHostedOverlayTimer();
                    timers.Add(timer);
                    return timer;
                },
                LegacyOverlayLayout.Empty
            )
        );
        _ = session.HostPassiveWindow(CreateDefinition());
        _ = session.HostPassiveWindow(CreateDefinition());

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(session.Dispose);

        Assert.Equal("Platform disposal failed", exception.Message);
        Assert.Equal(2, platforms.Sum(platform => platform.DisposeCalls));
        Assert.All(trackers, tracker => Assert.Equal(1, tracker.DisposeCalls));
        Assert.All(timers, timer => Assert.Equal(1, timer.DisposeCalls));
    }

    [AvaloniaFact]
    public async Task OffThreadDisposalFailsBeforeReleasingResources()
    {
        var platform = new RecordingOverlayPlatform();
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty
            )
        );
        HostedOverlayWindow hosted = session.HostPassiveWindow(CreateDefinition());

        Exception? exception = await Record.ExceptionAsync(() => Task.Run(hosted.Dispose));

        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(OverlayHostHealth.Healthy, hosted.Health);
        Assert.Equal(0, platform.DisposeCalls);
        Assert.Equal(0, tracker.DisposeCalls);
        Assert.Equal(0, timer.DisposeCalls);

        hosted.Dispose();
    }

    /// <summary>One failed lease must not strand later leases, and the first failure stays observable.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void HostedDisposalReleasesEveryLeaseAfterAnEarlierFailure(bool timerFails)
    {
        var failure = new InvalidOperationException("First disposal failure");
        var platform = new RecordingOverlayPlatform
        {
            DisposeException = new InvalidOperationException("Later platform failure"),
        };
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow)
        {
            DisposeException = timerFails ? null : failure,
        };
        var timer = new ManualHostedOverlayTimer { DisposeException = timerFails ? failure : null };
        using OverlayPresentationSession session = CreateSession(platform, tracker, timer);
        HostedOverlayWindow hosted = session.HostPassiveWindow(CreateDefinition());
        hosted.Reconcile(wantsWindow: true);

        Exception? observed = Record.Exception(hosted.Dispose);
        hosted.Dispose();

        Assert.Same(failure, observed);
        Assert.Equal(OverlayHostHealth.Disposed, hosted.Health);
        Assert.False(hosted.IsVisible);
        Assert.False(timer.IsStarted);
        Assert.Equal(1, timer.DisposeCalls);
        Assert.Equal(1, tracker.DisposeCalls);
        Assert.Equal(1, platform.DisposeCalls);
    }

    [AvaloniaFact]
    public void NativeWaylandBridgeClosesAndRestoresOverlayOnDesktopFocusChanges()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string focus = Path.Combine(directory, GamescopeGameWindowFocus.MarkerPrefix + Environment.ProcessId);
            File.WriteAllText(focus, "123\n1\n");
            File.WriteAllText(
                Path.Combine(directory, GamescopeGameWindowBridge.MarkerPrefix + Environment.ProcessId),
                "123\n:7\n100 80 1280 800\n"
            );
            bool keepVisible = false;
            var timer = new ManualHostedOverlayTimer();
            var tracker = new OverlayGameWindowTracker(
                new GamescopeGameWindowTracker(
                    new RecordingGameWindowTracker(GameWindowSnapshot.Unavailable),
                    () => GamescopeGameWindowBridge.TryRead(directory, _ => 123),
                    _ => new RecordingGameWindowTracker(AvailableGameWindow)
                ),
                () => keepVisible
            );
            using var session = OverlayPresentationSession.CreateForAdapters(
                new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Native Wayland focus"),
                new OverlayPresentationSessionDependencies(
                    () => new RecordingOverlayPlatform(),
                    () => tracker,
                    _ => timer,
                    LegacyOverlayLayout.Empty
                )
            );
            using HostedOverlayWindow hosted = session.HostPassiveWindow(
                new PassiveOverlayWindowDefinition(
                    "PlotTrackTarget",
                    _ => new Window { Width = 64, Height = 64 },
                    (bounds, _) => bounds.Position
                )
            );
            hosted.Reconcile(wantsWindow: true);
            Assert.True(hosted.IsVisible);

            File.WriteAllText(focus, "123\n0\n");
            timer.Pulse();
            Assert.False(hosted.IsVisible);

            File.WriteAllText(focus, "123\n1\n");
            timer.Pulse();
            Assert.True(hosted.IsVisible);

            keepVisible = true;
            File.WriteAllText(focus, "123\n0\n");
            timer.Pulse();
            Assert.True(hosted.IsVisible);
            keepVisible = false;
            timer.Pulse();
            Assert.False(hosted.IsVisible);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaFact]
    public void PollingClosesAndRestoresWindowAsGameEligibilityChanges()
    {
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => new RecordingOverlayPlatform(),
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty
            )
        );
        int factoryCalls = 0;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ =>
                {
                    factoryCalls++;
                    return new Window { Width = 128, Height = 108 };
                },
                (_, _) => new PixelPoint(25, 30)
            )
        );

        hosted.Reconcile(wantsWindow: true);
        tracker.Snapshot = AvailableGameWindow with { IsForeground = false };
        timer.Pulse();
        Assert.False(hosted.IsVisible);

        tracker.Snapshot = AvailableGameWindow;
        timer.Pulse();

        Assert.True(hosted.IsVisible);
        Assert.Equal(2, factoryCalls);
    }

    [AvaloniaFact]
    public void TickHookRunsBeforeEachPollAndItsReconciliationIsThatPoll()
    {
        var tracker = new RecordingGameWindowTracker(AvailableGameWindow);
        var timer = new ManualHostedOverlayTimer();
        using OverlayPresentationSession session = CreateSession(new RecordingOverlayPlatform(), tracker, timer);
        HostedOverlayWindow? hosted = null;
        bool intent = true;
        bool reconcileFromTick = true;
        int ticks = 0;
        hosted = session.HostPassiveWindow(
            CreateDefinition() with
            {
                Tick = () =>
                {
                    ticks++;
                    if (reconcileFromTick)
                    {
                        hosted!.Reconcile(intent);
                    }
                },
            }
        );
        using HostedOverlayWindow disposable = hosted;

        hosted.Reconcile(wantsWindow: true);
        int snapshotsBeforeTicks = tracker.SnapshotCalls;
        intent = false;
        timer.Pulse();

        Assert.Equal(1, ticks);
        Assert.False(hosted.IsVisible);
        Assert.Equal(snapshotsBeforeTicks + 1, tracker.SnapshotCalls);

        reconcileFromTick = false;
        timer.Pulse();

        Assert.Equal(2, ticks);
        Assert.Equal(snapshotsBeforeTicks + 1, tracker.SnapshotCalls);
    }

    [AvaloniaFact]
    public void UnsupportedCapabilitiesKeepFeatureTicksRunning()
    {
        var platform = new RecordingOverlayPlatform(OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxWayland));
        var timer = new ManualHostedOverlayTimer();
        using OverlayPresentationSession session = CreateSession(
            platform,
            new RecordingGameWindowTracker(AvailableGameWindow),
            timer
        );
        int ticks = 0;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(CreateDefinition() with { Tick = () => ticks++ });

        hosted.Reconcile(wantsWindow: true);
        timer.Pulse();
        timer.Pulse();

        Assert.Equal(OverlayHostHealth.Unsupported, hosted.Health);
        Assert.True(timer.IsStarted);
        Assert.Equal(2, ticks);
        Assert.False(hosted.IsVisible);
        Assert.Empty(platform.PreparedWindows);
    }

    [AvaloniaFact]
    public void PresentationHooksBracketEveryOpenedWindow()
    {
        var platform = new RecordingOverlayPlatform();
        using OverlayPresentationSession session = CreateSession(
            platform,
            new RecordingGameWindowTracker(AvailableGameWindow),
            new ManualHostedOverlayTimer()
        );
        var events = new List<string>();
        HostedOverlayWindow hosted = session.HostPassiveWindow(
            CreateDefinition() with
            {
                BeginPresentation = () =>
                {
                    events.Add("begin");
                    return true;
                },
                EndPresentation = () => events.Add("end"),
            }
        );
        hosted.VisibilityChanged += (_, _) => events.Add(hosted.IsVisible ? "visible" : "hidden");

        hosted.Reconcile(wantsWindow: true);
        hosted.Reconcile(wantsWindow: false);
        hosted.Reconcile(wantsWindow: true);
        hosted.CurrentWindow!.Close();
        hosted.Reconcile(wantsWindow: true);
        hosted.Dispose();

        Assert.Equal(
            [
                "begin",
                "visible",
                "end",
                "hidden",
                "begin",
                "visible",
                "end",
                "hidden",
                "begin",
                "visible",
                "end",
                "hidden",
            ],
            events
        );
        Assert.Equal(3, platform.PreparedWindows.Count);
    }

    [AvaloniaFact]
    public void DeclinedPresentationEndsWithoutCreatingAWindow()
    {
        using OverlayPresentationSession session = CreateSession(
            new RecordingOverlayPlatform(),
            new RecordingGameWindowTracker(AvailableGameWindow),
            new ManualHostedOverlayTimer()
        );
        int factoryCalls = 0;
        int ends = 0;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ =>
                {
                    factoryCalls++;
                    return new Window { Width = 128, Height = 108 };
                },
                (_, _) => new PixelPoint(25, 30)
            )
            {
                BeginPresentation = () => false,
                EndPresentation = () => ends++,
            }
        );

        hosted.Reconcile(wantsWindow: true);
        hosted.Reconcile(wantsWindow: false);

        Assert.False(hosted.IsVisible);
        Assert.Equal(0, factoryCalls);
        Assert.Equal(1, ends);
        Assert.Equal(OverlayHostHealth.Healthy, hosted.Health);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedOpeningEndsItsPresentation(bool factoryFails)
    {
        var platform = new RecordingOverlayPlatform
        {
            PreparationResult = new OverlayPreparationResult(false, false, "Click-through failed"),
        };
        using OverlayPresentationSession session = CreateSession(
            platform,
            new RecordingGameWindowTracker(AvailableGameWindow),
            new ManualHostedOverlayTimer()
        );
        int ends = 0;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => factoryFails ? throw new InvalidOperationException("Factory failed") : new Window(),
                (_, _) => new PixelPoint(25, 30)
            )
            {
                BeginPresentation = () => true,
                EndPresentation = () => ends++,
            }
        );

        hosted.Reconcile(wantsWindow: true);
        hosted.Reconcile(wantsWindow: true);

        Assert.False(hosted.IsVisible);
        Assert.Equal(1, ends);
        Assert.Equal(
            factoryFails ? OverlayHostHealth.Faulted : OverlayHostHealth.PassivePreparationFailed,
            hosted.Health
        );
    }

    [AvaloniaFact]
    public void ConfigureWindowRunsAfterThemingAndBeforeShowing()
    {
        var registry = new OverlayWindowRegistry();
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => new RecordingOverlayPlatform(),
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty,
                WindowRegistry: registry
            )
        );
        bool? registeredWhenConfigured = null;
        bool? visibleWhenConfigured = null;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            CreateDefinition() with
            {
                ConfigureWindow = window =>
                {
                    registeredWhenConfigured = registry.TryGetPlotterName(window, out _);
                    visibleWhenConfigured = window.IsVisible;
                },
            }
        );

        hosted.Reconcile(wantsWindow: true);

        Assert.True(hosted.IsVisible);
        Assert.True(registeredWhenConfigured);
        Assert.False(visibleWhenConfigured);
    }

    [AvaloniaFact]
    public void PlacementHookReplacesStandardSizingAndPlacement()
    {
        var platform = new RecordingOverlayPlatform();
        using OverlayPresentationSession session = CreateSession(
            platform,
            new RecordingGameWindowTracker(AvailableGameWindow),
            new ManualHostedOverlayTimer()
        );
        HostedOverlayPlacement? observed = null;
        using HostedOverlayWindow hosted = session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotTrackTarget",
                _ => new Window { Content = new Border() },
                (gameBounds, _) => new PixelPoint(gameBounds.X + 25, gameBounds.Y + 30)
            )
            {
                Placement = placement =>
                {
                    observed = placement;
                    placement.SetBaseSize(200, 100);
                    PixelPoint standard = placement.GetPosition(placement.PrepareSize());
                    return new PixelPoint(standard.X + 5, standard.Y + 7);
                },
            }
        );

        hosted.Reconcile(wantsWindow: true);

        Window window = Assert.Single(platform.PreparedWindows);
        Assert.Equal(new PixelPoint(30, 37), window.Position);
        Assert.Same(window, observed?.Window);
        Assert.Equal(AvailableGameWindow.ClientBounds, observed?.GameBounds);
        Assert.NotNull(observed?.Screen);
        Assert.Equal(AvailableGameWindow, hosted.GameWindow);
        Assert.Same(platform.Capabilities, hosted.Capabilities);
    }

    [AvaloniaFact]
    public void SessionSharesItsAdaptersWithAuxiliaryWindows()
    {
        var platform = new RecordingOverlayPlatform();
        var registry = new OverlayWindowRegistry();
        LegacyOverlayLayout layout = LegacyOverlayLayout.Empty;
        using var session = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                layout,
                WindowRegistry: registry
            )
        );
        using var sharedRegistrySession = OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                layout
            )
        );

        Assert.Same(platform, session.CreatePlatformService());
        Assert.Same(layout, session.OverlayLayout);
        Assert.Same(registry, session.WindowRegistry);
        Assert.Same(OverlayWindowRegistry.Shared, sharedRegistrySession.WindowRegistry);
    }

    [AvaloniaFact]
    public void SharedPlatformStaysAliveUntilTheSessionClosesAllHosts()
    {
        var platform = new RecordingOverlayPlatform();
        int created = 0;
        var session = OverlayPresentationSession.CreateWithSharedPlatform(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Shared native platform"),
            new OverlayPresentationSessionDependencies(
                () =>
                {
                    created++;
                    return platform;
                },
                () => new RecordingGameWindowTracker(AvailableGameWindow),
                _ => new ManualHostedOverlayTimer(),
                LegacyOverlayLayout.Empty
            )
        );
        HostedOverlayWindow first = session.HostPassiveWindow(CreateDefinition());
        HostedOverlayWindow second = session.HostPassiveWindow(CreateDefinition());
        first.Reconcile(true);
        second.Reconcile(true);
        Assert.Equal(1, created);
        first.Dispose();
        using (IOverlayPlatformService auxiliary = session.CreatePlatformService())
        {
            Assert.True(auxiliary.SetInteractive(new Window(), true).IsInteractive);
        }
        Assert.Equal(0, platform.DisposeCalls);
        second.Reconcile(true);
        Assert.True(second.IsVisible);
        session.Dispose();
        session.Dispose();
        Assert.Equal(1, platform.DisposeCalls);
        Assert.Equal(OverlayHostHealth.Disposed, second.Health);
    }

    private static OverlayPresentationSession CreateSession(
        IOverlayPlatformService platform,
        IGameWindowTracker tracker,
        IHostedOverlayTimer timer
    )
    {
        return OverlayPresentationSession.CreateForAdapters(
            new OverlayPresentationDecision(OverlayPresentationMode.MultipleWindows, "Test session"),
            new OverlayPresentationSessionDependencies(
                () => platform,
                () => tracker,
                _ => timer,
                LegacyOverlayLayout.Empty
            )
        );
    }

    private static GameWindowSnapshot AvailableGameWindow { get; } =
        new(
            NativeHandle: (nint)1,
            ProcessId: 42,
            ClientBounds: new PixelRect(0, 0, 1920, 1080),
            IsVisible: true,
            IsForeground: true
        );

    private static PassiveOverlayWindowDefinition CreateDefinition()
    {
        return new PassiveOverlayWindowDefinition(
            "PlotTrackTarget",
            _ => new Window { Width = 128, Height = 108 },
            (_, _) => new PixelPoint(25, 30)
        );
    }

    private sealed class RecordingOverlayPlatform : IOverlayPlatformService
    {
        public RecordingOverlayPlatform(OverlayPlatformCapabilities? capabilities = null)
        {
            Capabilities = capabilities ?? OverlayPlatformCapabilities.ForHost(OverlayHostKind.Windows);
        }

        public OverlayPlatformCapabilities Capabilities { get; }

        public List<Window> PreparedWindows { get; } = [];

        public OverlayPreparationResult PreparationResult { get; init; } = new(true, true, "Prepared");

        public int DisposeCalls { get; private set; }

        public Exception? DisposeException { get; init; }

        public Action<Window>? PrepareAction { get; init; }

        public OverlayPreparationResult PreparePassiveWindow(Window window)
        {
            PrepareAction?.Invoke(window);
            PreparedWindows.Add(window);
            return PreparationResult;
        }

        public OverlayInteractionResult SetInteractive(Window window, bool interactive)
        {
            return new OverlayInteractionResult(IsPrepared: true, IsInteractive: interactive, Status: "Prepared");
        }

        public void Dispose()
        {
            DisposeCalls++;
            if (DisposeException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(DisposeException).Throw();
            }
        }
    }

    private sealed class RecordingGameWindowTracker : IGameWindowTracker
    {
        public RecordingGameWindowTracker(GameWindowSnapshot snapshot)
        {
            Snapshot = snapshot;
        }

        public int DisposeCalls { get; private set; }

        public Exception? DisposeException { get; init; }

        public int SnapshotCalls { get; private set; }

        public GameWindowSnapshot Snapshot { get; set; }

        public GameWindowSnapshot GetSnapshot()
        {
            SnapshotCalls++;
            return Snapshot;
        }

        public void Dispose()
        {
            DisposeCalls++;
            if (DisposeException is { } failure)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }
    }

    private sealed class ManualHostedOverlayTimer : IHostedOverlayTimer
    {
        public event EventHandler? Tick;

        public bool IsStarted { get; private set; }

        public int DisposeCalls { get; private set; }

        public Exception? StartException { get; init; }

        public Exception? DisposeException { get; init; }

        public void Start()
        {
            if (StartException is not null)
            {
                throw StartException;
            }

            IsStarted = true;
        }

        public void Stop()
        {
            IsStarted = false;
        }

        public void Pulse()
        {
            Tick?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            DisposeCalls++;
            Stop();
            if (DisposeException is { } failure)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }
    }
}
