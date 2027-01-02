using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Platform;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class VrOverlayCoordinatorTests : IDisposable
{
    private const string SizingPreviewFactory = """
        {"PlotJumpInfo":"center:0, top:8 { s: 20, p: <1, 2, 3>, r: <4, 5, 6>}",
        "PlotSurfaceMining":"right:8, top:8 { s: 20, p: <1, 2, 3>, r: <4, 5, 6>}",
        "PlotMiningFiregroups":"right:8, top:8 { s: 20, p: <1, 2, 3>, r: <4, 5, 6>}"}
        """;
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-vr-coordinator-tests-{Guid.NewGuid():N}"
    );

    [AvaloniaTheory]
    [InlineData(null, 1)]
    [InlineData("PlotBioStatus", 1)]
    [InlineData("PlotJumpInfo", 0)]
    [InlineData("", 0)]
    public void LiveVrInteractionWorksOutsideCalibrationOnAnIsolatedDisplay(
        string? interruptedPlotter,
        int expectedClicks
    )
    {
        var registry = new OverlayWindowRegistry();
        using var harness = new HostedOverlayTestHarness(
            registry,
            presentationMode: OverlayPresentationMode.OffscreenVr
        )
        {
            GameWindow = GameWindowSnapshot.Unavailable,
        };
        int clicks = 0;
        using HostedOverlayWindow host = harness.Session.HostPassiveWindow(
            new PassiveOverlayWindowDefinition(
                "PlotJumpInfo",
                _ =>
                {
                    var button = new Button
                    {
                        Width = 240,
                        Height = 100,
                        Content = "Live action",
                    };
                    button.Click += (_, _) => clicks++;
                    return new Window { Width = 240, Content = button };
                },
                (_, _) => default
            )
        );
        host.Reconcile(true);
        VrOverlayViewModel model = CreateViewModel();
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, registry, runtime);
        Assert.Empty(registry.Snapshot());

        model.Enabled = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(model.IsAdjusting);
        Assert.True(Assert.Single(registry.Snapshot()).IsVisible);
        Assert.Contains("PlotJumpInfo", runtime.Frames.Keys);
        Assert.True(coordinator.ToggleInteraction());
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 20, 20)
        );
        if (interruptedPlotter is not null)
        {
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(interruptedPlotter, VrOverlayPointerEventKind.Reset, 0, 0)
            );
        }
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 20, 20)
        );
        coordinator.PollInteractionEvents();
        Assert.Equal(expectedClicks, clicks);
        Assert.True(coordinator.ToggleInteraction());
        Assert.False(model.IsInteractionEnabled);

        model.Enabled = false;
        Assert.Empty(registry.Snapshot());
        model.Enabled = true;
        Assert.True(Assert.Single(registry.Snapshot()).IsVisible);
        coordinator.Dispose();
        Assert.Empty(registry.Snapshot());
    }

    [AvaloniaFact]
    public void DesktopControlsToggleTheHeadsetPointerWithoutAGlobalShortcut()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.True(model.BeginAdjustment());

        // Entering adjustment with VR connected auto-enables interaction.
        Assert.True(coordinator.IsInteractionEnabled);
        Assert.True(model.IsInteractionEnabled);
        Assert.True(runtime.InteractionEnabled);
        model.ToggleInteractionCommand.Execute(null);
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.False(model.IsInteractionEnabled);
        Assert.False(runtime.InteractionEnabled);

        model.ToggleInteractionCommand.Execute(null);
        Assert.True(coordinator.IsInteractionEnabled);
        model.ToggleInteractionCommand.Execute(null);
        Assert.False(coordinator.IsInteractionEnabled);
        runtime.FailNextSetInteractionTrue = true;
        model.ToggleInteractionCommand.Execute(null);
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.False(runtime.InteractionEnabled);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingCalibrationRestoresThePointerStateFromBeforeAdjustment(bool wasEnabled)
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        if (wasEnabled)
        {
            Assert.True(coordinator.ToggleInteraction());
        }
        Assert.True(model.BeginAdjustment());
        // Adjustment auto-enables interaction when it was off, and keeps it
        // on when it was already on; closing restores the pre-adjustment state.
        Assert.True(model.IsInteractionEnabled);

        model.CancelCommand.Execute(null);

        Assert.Equal(wasEnabled, model.IsInteractionEnabled);
        Assert.Equal(wasEnabled, coordinator.IsInteractionEnabled);
        Assert.Equal(wasEnabled, runtime.InteractionEnabled);
    }

    [AvaloniaFact]
    public void EnteringAdjustmentAutoEnablesInteractionWhenVrConnectedAndOff()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.Equal(0, runtime.InteractionChangeCount);

        Assert.True(model.BeginAdjustment());

        Assert.True(coordinator.IsInteractionEnabled);
        Assert.True(model.IsInteractionEnabled);
        Assert.True(runtime.InteractionEnabled);
        Assert.Equal(1, runtime.InteractionChangeCount);

        model.CancelCommand.Execute(null);
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.False(runtime.InteractionEnabled);
    }

    [AvaloniaFact]
    public void EnteringAdjustmentKeepsInteractionOnWhenAlreadyOn()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.True(coordinator.ToggleInteraction());
        Assert.Equal(1, runtime.InteractionChangeCount);

        Assert.True(model.BeginAdjustment());

        Assert.True(coordinator.IsInteractionEnabled);
        Assert.True(runtime.InteractionEnabled);
        Assert.Equal(1, runtime.InteractionChangeCount);
        Assert.Contains("controller interaction is on", model.StatusMessage, StringComparison.Ordinal);

        model.CancelCommand.Execute(null);
        Assert.True(coordinator.IsInteractionEnabled);
    }

    [AvaloniaFact]
    public void ManualToggleOffDuringAdjustmentStaysOffAcrossSynchronize()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.True(model.BeginAdjustment());
        Assert.True(coordinator.IsInteractionEnabled);

        Assert.True(coordinator.ToggleInteraction());
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.DoesNotContain("interaction is on", model.StatusMessage, StringComparison.Ordinal);
        int changesAfterManualOff = runtime.InteractionChangeCount;

        model.RefreshConnectionCommand.Execute(null);
        model.RefreshConnectionCommand.Execute(null);
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.False(model.IsInteractionEnabled);
        Assert.False(runtime.InteractionEnabled);
        Assert.Equal(changesAfterManualOff, runtime.InteractionChangeCount);
    }

    [AvaloniaFact]
    public void AdjustmentOpenedBeforeVrConnectsEnablesInteractionWhenItConnects()
    {
        VrOverlayViewModel model = CreateViewModel();
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.False(runtime.IsInitialized);

        Assert.True(model.BeginAdjustment());

        Assert.False(coordinator.IsInteractionEnabled);
        Assert.DoesNotContain("Enable and connect VR overlays", model.StatusMessage, StringComparison.Ordinal);

        model.Enabled = true;

        Assert.True(runtime.IsInitialized);
        Assert.True(coordinator.IsInteractionEnabled);
        Assert.True(runtime.InteractionEnabled);
    }

    [AvaloniaFact]
    public void ReconnectDuringAdjustmentReenablesInteraction()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.True(model.BeginAdjustment());
        Assert.True(coordinator.IsInteractionEnabled);

        runtime.SimulateSessionLostOnNextProbe = true;
        model.RefreshConnectionCommand.Execute(null);
        Assert.False(runtime.IsInitialized);
        Assert.False(coordinator.IsInteractionEnabled);

        model.RefreshConnectionCommand.Execute(null);
        Assert.True(runtime.IsInitialized);
        Assert.True(coordinator.IsInteractionEnabled);
        Assert.True(runtime.InteractionEnabled);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReconnectDuringAdjustmentRestoresAPointerTheUserTurnedOn(bool onBeforeAdjustment)
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        if (onBeforeAdjustment)
        {
            Assert.True(coordinator.ToggleInteraction());
        }
        Assert.True(model.BeginAdjustment());
        if (!onBeforeAdjustment)
        {
            Assert.True(coordinator.ToggleInteraction());
            Assert.True(coordinator.ToggleInteraction());
        }
        Assert.True(coordinator.IsInteractionEnabled);

        runtime.SimulateSessionLostOnNextProbe = true;
        model.RefreshConnectionCommand.Execute(null);
        Assert.False(coordinator.IsInteractionEnabled);
        model.RefreshConnectionCommand.Execute(null);

        Assert.True(coordinator.IsInteractionEnabled);
        Assert.True(runtime.InteractionEnabled);
    }

    [AvaloniaFact]
    public void AdjustmentRetriesThePointerWhenInputIsReadyLaterThanRendering()
    {
        long now = 1000;
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime { FailNextSetInteractionTrue = true };
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime, clock: () => now);
        Assert.True(model.BeginAdjustment());
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.Contains("Interaction rejected", model.StatusMessage, StringComparison.Ordinal);

        now += 500;
        model.RefreshConnectionCommand.Execute(null);
        Assert.Equal(1, runtime.InteractionChangeCount);

        now += 2000;
        model.RefreshConnectionCommand.Execute(null);
        Assert.True(coordinator.IsInteractionEnabled);
        Assert.Contains("controller interaction is on", model.StatusMessage, StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(false, 16)]
    [InlineData(true, 16)]
    [InlineData(true, 1)]
    public void InputRetryPreservesUnsavedCalibrationFeedback(bool reconnect, int capacity)
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        long now = 100;
        var runtime = new StubOpenVrRuntime { FailNextSetInteractionTrue = true };
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime, clock: () => now);
        Assert.True(model.BeginAdjustment());
        if (reconnect)
        {
            runtime.SimulateSessionLostOnNextProbe = true;
            model.RefreshConnectionCommand.Execute(null);
            runtime.FailNextSetInteractionTrue = true;
        }
        runtime.MaximumOverlays = capacity;
        model.ReportAdjustmentStatus("Could not save PlotJumpInfo.");
        model.RefreshConnectionCommand.Execute(null);
        Assert.False(model.IsInteractionEnabled);
        Assert.Equal("Could not save PlotJumpInfo.", model.StatusMessage);
        now += 2000;
        model.RefreshConnectionCommand.Execute(null);
        Assert.True(model.IsInteractionEnabled);
        Assert.Equal("Could not save PlotJumpInfo.", model.StatusMessage);
    }

    [AvaloniaFact]
    public void ChangingInputSourceCancelsPendingCalibrationActivation()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        long now = 100;
        var runtime = new StubOpenVrRuntime { FailNextSetInteractionTrue = true };
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime, clock: () => now);
        Assert.True(model.BeginAdjustment());
        model.EdvrControllerInput = true;
        now += 2000;
        model.RefreshConnectionCommand.Execute(null);
        Assert.False(model.IsInteractionEnabled);
        Assert.True(coordinator.ToggleInteraction());
        Assert.True(model.IsInteractionEnabled);
    }

    [AvaloniaTheory]
    [InlineData(VrPlatformProfileCatalog.WivrnOpenXrProfileId, 0.8)]
    [InlineData(VrPlatformProfileCatalog.SteamVrProfileId, 0.2)]
    public void OnlySteamVrDragsAreDamped(string profileId, double expectedMovement)
    {
        VrOverlayViewModel model = CreateViewModel(
            """{ "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}" }""",
            VrPlatformProfileCatalog.ForPlatform(OSPlatform.Linux, Architecture.X64)
        );
        model.SelectedPlatformProfile = model.PlatformProfiles.Single(profile => profile.Id == profileId);
        Assert.Equal(profileId, model.SelectedPlatformProfile.Id);
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime, _ => true);
        Assert.True(model.BeginAdjustment());
        model.SelectedOverlayName = "PlotJumpInfo";
        model.Scale = 4;
        model.IsDragModeEnabled = true;
        double width = OverlayLayoutCatalog.GetRequired("PlotJumpInfo").PreviewSize.Width;
        double startX = model.PositionX;

        // A quick OpenXR drag arrives as one batch that ends with a release on the last position.
        foreach (
            (VrOverlayPointerEventKind kind, double x) in new[]
            {
                (VrOverlayPointerEventKind.LeftButtonDown, 0.5),
                (VrOverlayPointerEventKind.Move, 0.7),
                (VrOverlayPointerEventKind.LeftButtonUp, 0.7),
            }
        )
        {
            runtime.PointerEvents.Enqueue(new VrOverlayPointerEvent("PlotJumpInfo", kind, width * x, 10));
        }
        coordinator.PollInteractionEvents();

        Assert.Equal(startX + expectedMovement, model.PositionX, 2);
    }

    [AvaloniaFact]
    public void AdjustmentSamplesFollowThemeChangesAndUseOverlayFonts()
    {
        const string key = "RavenOverlayGuardianSurfaceBrush";
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        Assert.True(model.BeginAdjustment());
        using var session = new VrOverlayCalibrationSession();
        IReadOnlyList<VrOverlaySurface> surfaces = session.Refresh(model, pose: null);
        VrOverlaySurface sample = Assert.Single(surfaces, candidate => candidate.PlotterName == "PlotJumpInfo");
        VrOverlaySurface controls = Assert.Single(
            surfaces,
            candidate => candidate.PlotterName == VrOverlayCalibrationSession.ControlsPlotterName
        );
        Assert.Contains("srv-overlay", sample.Root.Classes);
        Assert.DoesNotContain("srv-overlay", controls.Root.Classes);

        IResourceDictionary resources = Application.Current!.Resources;
        bool existed = resources.TryGetValue(key, out object? before);
        try
        {
            var changed = new SolidColorBrush(Colors.HotPink);
            resources[key] = changed;
            session.Refresh(model, pose: null);
            Assert.True(
                ((Control)sample.RenderSource).Resources.TryGetValue("RavenGuardianSurfaceBrush", out object? now)
            );
            Assert.Same(changed, now);
        }
        finally
        {
            if (existed)
            {
                resources[key] = before;
            }
            else
            {
                resources.Remove(key);
            }
        }
    }

    [AvaloniaFact]
    public void CalibrationReusesItsWindowlessResourcesAcrossCloseAndReopen()
    {
        VrOverlayViewModel model = CreateViewModel(SizingPreviewFactory);
        using var session = new VrOverlayCalibrationSession();
        var roots = new HashSet<TopLevel>(ReferenceEqualityComparer.Instance);
        for (int cycle = 0; cycle < 3; cycle++)
        {
            Assert.True(model.BeginAdjustment());
            foreach (VrOverlaySurface surface in session.Refresh(model, null))
            {
                roots.Add(surface.Root);
            }
            model.SelectedOverlayName = "PlotSurfaceMining";
            foreach (VrOverlaySurface surface in session.Refresh(model, null))
            {
                roots.Add(surface.Root);
            }
            model.CancelCommand.Execute(null);
            Assert.Empty(session.Refresh(model, null));
        }
        Assert.Equal(2, roots.Count);
        Assert.All(
            roots,
            root =>
            {
                Assert.False(root.IsVisible);
                Assert.Null(root.Content);
            }
        );
    }

    [AvaloniaFact]
    public void CalibrationPreviewsPreservePresentationWidthsAndBindings()
    {
        VrOverlayViewModel model = CreateViewModel(SizingPreviewFactory);
        Assert.True(model.BeginAdjustment());
        using var session = new VrOverlayCalibrationSession();
        model.SelectedOverlayName = "PlotSurfaceMining";
        VrOverlaySurface mining = session
            .Refresh(model, null)
            .Single(surface => surface.PlotterName == "PlotSurfaceMining");
        Assert.Equal(250, mining.RenderSource.Bounds.Width);

        model.SelectedOverlayName = "PlotMiningFiregroups";
        VrOverlaySurface firegroups = session
            .Refresh(model, null)
            .Single(surface => surface.PlotterName == "PlotMiningFiregroups");
        MiningActivityOverlayPresentation presentation = Assert.IsType<MiningActivityOverlayPresentation>(
            firegroups.RenderSource
        );
        Assert.Equal(220, presentation.Width);
        using var notifications = new MiningActivityOverlayViewModel(null, firegroups: false);
        presentation.DataContext = notifications;
        session.Refresh(model, null);
        Assert.Equal(360, presentation.Width);
    }

    [AvaloniaFact]
    public void UnavailablePointerButtonExplainsHowToConnectDuringAdjustment()
    {
        VrOverlayViewModel model = CreateViewModel();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), new StubOpenVrRuntime());
        Assert.True(model.BeginAdjustment());
        // Opening adjustment while VR is disconnected must not itself report
        // the not-connected interaction error; only an explicit toggle does.
        Assert.DoesNotContain("Enable and connect VR overlays", model.StatusMessage, StringComparison.Ordinal);

        model.ToggleInteractionCommand.Execute(null);

        Assert.Equal("Enable and connect VR overlays before turning on controller interaction.", model.StatusMessage);
        Assert.False(model.IsInteractionEnabled);

        model.Enabled = true;
        Assert.True(model.IsInteractionEnabled);
        Assert.Contains("controller interaction is on", model.StatusMessage, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void DragInstructionsYieldToTheLayerWarningUntilAPreviewFits()
    {
        VrOverlayViewModel model = CreateViewModel();
        var runtime = new StubOpenVrRuntime { MaximumOverlays = 1 };
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.True(model.BeginAdjustment());
        model.IsDragModeEnabled = true;

        model.Enabled = true;
        Assert.True(model.IsInteractionEnabled);
        Assert.Contains("only fits the calibration controls", model.StatusMessage, StringComparison.Ordinal);
        model.IsDragModeEnabled = false;
        Assert.Contains("only fits the calibration controls", model.StatusMessage, StringComparison.Ordinal);

        runtime.MaximumOverlays = 2;
        model.RefreshConnectionCommand.Execute(null);
        Assert.DoesNotContain("layer limit", model.StatusMessage, StringComparison.Ordinal);
        Assert.True(runtime.Frames.ContainsKey("PlotJumpInfo"));
    }

    [AvaloniaFact]
    public void SwitchingPreviewCategoriesKeepsASelectionWhilePanelsAreVisible()
    {
        VrOverlayViewModel model = CreateViewModel(SizingPreviewFactory);
        Assert.True(model.BeginAdjustment());
        model.SelectedCategory = "Status & utilities";
        Assert.Equal("PlotMiningFiregroups", model.SelectedOverlayName);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.SelectedOverlayName) && model.VisibleAdjustmentOverlays.Count > 0)
            {
                Assert.NotNull(model.SelectedOverlayName);
            }
        };

        model.SelectedCategory = "Exploration & navigation";
        Assert.Equal("PlotJumpInfo", model.SelectedOverlayName);
    }

    [AvaloniaFact]
    public void DisablingThePointerStopsTheRestOfTheQueuedClickBatch()
    {
        var button = new Button { Content = "Release pointer", ClickMode = ClickMode.Press };
        var window = new Window
        {
            Width = 240,
            Height = 120,
            Content = button,
        };
        var registry = new OverlayWindowRegistry();
        registry.Register(window, "PlotJumpInfo");
        try
        {
            window.Show();
            registry.SetPresentationVisual(window, button);
            VrOverlayViewModel model = CreateViewModel();
            model.Enabled = true;
            var runtime = new StubOpenVrRuntime();
            using var coordinator = new VrOverlayCoordinator(model, registry, runtime, _ => true);
            Assert.True(coordinator.ToggleInteraction());
            int clicks = 0;
            button.Click += (_, _) =>
            {
                clicks++;
                model.ToggleInteractionCommand.Execute(null);
            };
            for (int index = 0; index < 2; index++)
            {
                runtime.PointerEvents.Enqueue(
                    new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 20, 20)
                );
                runtime.PointerEvents.Enqueue(
                    new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 20, 20)
                );
            }

            coordinator.PollInteractionEvents();

            Assert.Equal(1, clicks);
            Assert.False(model.IsInteractionEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CalibrationPanelKeepsItsSizeWhenTheHostOffersAFullDesktopArea()
    {
        VrOverlayViewModel model = CreateViewModel();
        Assert.True(model.BeginAdjustment());
        using var session = new VrOverlayCalibrationSession();
        IReadOnlyList<VrOverlaySurface> surfaces = session.Refresh(model, null);
        Assert.All(surfaces, surface => Assert.Null(surface.Root.TryGetPlatformHandle()));
        VrOverlaySurface controls = Assert.Single(
            surfaces,
            surface => surface.PlotterName == VrOverlayCalibrationSession.ControlsPlotterName
        );
        Size originalSize = controls.RenderSource.Bounds.Size;
        Assert.Equal(712, originalSize.Width);

        // WayVR's XWayland bridge configures a mapped toplevel to its fallback size.
        Control content = Assert.IsType<Control>(controls.RenderSource, exactMatch: false);
        content.Measure(new Size(1920, 1080));
        content.Arrange(new Rect(0, 0, 1920, 1080));

        Assert.Equal(originalSize, controls.RenderSource.Bounds.Size);
    }

    [AvaloniaFact]
    public void CalibrationPublishesSampleAndHeadsetControlsWithoutMakingADesktopPanelVisible()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var registry = new OverlayWindowRegistry();
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, registry, runtime);
        Assert.True(model.BeginAdjustment());
        Assert.Collection(
            runtime.Frames.Keys.Order(),
            name => Assert.Equal("PlotAdjustVR", name),
            name => Assert.Equal("PlotJumpInfo", name)
        );
        Assert.Empty(registry.Snapshot());
        VrOverlayFrame sample = runtime.Frames["PlotJumpInfo"];
        Assert.Contains(sample.RgbaBytes.Where((_, index) => index % 4 == 3), alpha => alpha > 0);
        Assert.Equal(1f, runtime.LastAlpha);
        model.PlaceInFrontCommand.Execute(null);
        Assert.Equal(10, model.PositionZ);
        Assert.Equal(0, model.PositionY);
        Assert.Equal(8, model.Scale);
        Assert.Equal(0, runtime.ResetCount);
        model.CancelCommand.Execute(null);
        Assert.Empty(runtime.Frames);
        Assert.Equal(20, model.GetCalibration("PlotJumpInfo")!.Scale);
    }

    [AvaloniaTheory]
    [InlineData(15, 16, 16, false)]
    [InlineData(16, 16, 16, true)]
    [InlineData(16, int.MaxValue, 18, false)]
    public void CalibrationReservesRuntimeCapacityForItsControlsAndSample(
        int liveCount,
        int capacity,
        int expected,
        bool selectedIsLive
    )
    {
        string[] liveNames = OverlayLayoutCatalog
            .Supported.Select(definition => definition.Name)
            .Where(name => name != "PlotBioStatus" && (selectedIsLive || name != "PlotJumpInfo"))
            .OrderByDescending(name => name == "PlotJumpInfo")
            .Take(liveCount)
            .ToArray();
        var placements = liveNames
            .Append("PlotBioStatus")
            .Append("PlotJumpInfo")
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, _ => "left:0, top:0 { s: 5, p: <0, 0, 10>, r: <0, 0, 0>}");
        string data = Path.Combine(temporaryDirectory, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "plotters.json"), JsonSerializer.Serialize(placements));
        VrOverlayViewModel model = CreateViewModel();
        model.SetAvailableOverlays(["PlotJumpInfo"]);
        model.Enabled = true;
        var registry = new OverlayWindowRegistry();
        var windows = new List<Window>();
        try
        {
            foreach (string name in liveNames.Prepend("PlotBioStatus"))
            {
                var window = new Window
                {
                    Width = 20,
                    Height = 20,
                    WindowDecorations = WindowDecorations.None,
                    Content = new Border { Background = Brushes.Orange },
                };
                windows.Add(window);
                registry.Register(window, name);
                if (name != "PlotBioStatus")
                {
                    window.Show();
                }
            }
            var runtime = new StubOpenVrRuntime { MaximumOverlays = capacity };
            using var coordinator = new VrOverlayCoordinator(model, registry, runtime);
            Assert.Equal(liveCount, runtime.Frames.Count);
            Assert.True(model.BeginAdjustment());
            Assert.Equal(expected, runtime.Frames.Count);
            Assert.Contains("PlotAdjustVR", runtime.Frames.Keys);
            Assert.Contains("PlotJumpInfo", runtime.Frames.Keys);
            Assert.DoesNotContain("PlotBioStatus", runtime.Frames.Keys);
            model.CancelCommand.Execute(null);
            Assert.Equal(liveCount, runtime.Frames.Count);
            Assert.DoesNotContain("PlotAdjustVR", runtime.Frames.Keys);
        }
        finally
        {
            foreach (Window window in windows)
            {
                window.Close();
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlaceInFrontFailsWithoutChangingCalibrationWhenHeadTrackingIsUnavailable(bool enabled)
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = enabled;
        model.BeginAdjustment();
        using var coordinator = new VrOverlayCoordinator(
            model,
            new OverlayWindowRegistry(),
            new StubOpenVrRuntime { PoseAvailable = false }
        );
        model.PlaceInFrontCommand.Execute(null);
        Assert.Equal(3, model.PositionZ);
        Assert.Contains("tracked head pose", model.StatusMessage);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void VrCapturePreservesPanelColorAndAppliesHostOpacityOnce(bool combinedPresentation)
    {
        var panel = new Border { Background = new SolidColorBrush(Color.FromRgb(220, 50, 20)) };
        var window = new Window
        {
            Width = 40,
            Height = 20,
            WindowDecorations = WindowDecorations.None,
            Background = Brushes.Transparent,
            TransparencyBackgroundFallback = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Content = panel,
            Opacity = 0.5,
        };
        var registry = new OverlayWindowRegistry();
        registry.Register(window, "PlotJumpInfo");
        try
        {
            window.Show();
            if (combinedPresentation)
            {
                registry.SetPresentationVisual(window, panel);
            }

            VrOverlayViewModel viewModel = CreateViewModel();
            viewModel.Enabled = true;
            var runtime = new StubOpenVrRuntime();
            using var coordinator = new VrOverlayCoordinator(viewModel, registry, runtime, _ => true);

            VrOverlayFrame frame = Assert.IsType<VrOverlayFrame>(runtime.LastFrame);
            Assert.Equal(2, (double)frame.Width / frame.Height);
            int center = ((frame.Height / 2 * frame.Width) + frame.Width / 2) * 4;
            Assert.InRange(frame.RgbaBytes[center], 218, 222);
            Assert.InRange(frame.RgbaBytes[center + 1], 48, 52);
            Assert.InRange(frame.RgbaBytes[center + 2], 18, 22);
            Assert.InRange(frame.RgbaBytes[center + 3] / 255f * runtime.LastAlpha, 0.49f, 0.51f);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void ChangingEdvrInputSourceDisablesExistingInteractionUntilTheUserTogglesAgain()
    {
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);
        Assert.True(coordinator.ToggleInteraction());
        model.EdvrControllerInput = true;
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.False(runtime.InteractionEnabled);
    }

    [Fact]
    public void ResetOrientationUsesActiveRuntimeAndReportsResult()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(viewModel, new OverlayWindowRegistry(), runtime, _ => true);

        bool reset = coordinator.ResetOrientation();

        Assert.True(reset);
        Assert.Equal(1, runtime.ResetCount);
        Assert.Contains("Captured", viewModel.StatusMessage);
    }

    [Fact]
    public void ResetOrientationFailsClosedWhileVrIsDisabled()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(viewModel, new OverlayWindowRegistry(), runtime, _ => true);

        bool reset = coordinator.ResetOrientation();

        Assert.False(reset);
        Assert.Equal(0, runtime.ResetCount);
        Assert.Contains("Enable VR", viewModel.StatusMessage);
    }

    [Fact]
    public void SteamVrProfileUsesOpenVrCapabilityProbeInsteadOfProcessNames()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var inspectedProcesses = new List<string>();
        var runtime = new StubOpenVrRuntime();

        using var coordinator = new VrOverlayCoordinator(
            viewModel,
            new OverlayWindowRegistry(),
            runtime,
            processName =>
            {
                inspectedProcesses.Add(processName);
                return false;
            }
        );

        Assert.Empty(inspectedProcesses);
        Assert.Equal(1, runtime.ProbeCount);
        Assert.True(runtime.IsInitialized);
        Assert.Equal(VrOverlayConnectionState.Ready, viewModel.ConnectionState);
        Assert.Contains("Connected through", viewModel.ConnectionHeadline);
    }

    [Fact]
    public void MissingRuntimeReportsActionableWaitingState()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var runtime = new StubOpenVrRuntime
        {
            ProbeResult = VrRuntimeProbe.RuntimeUnavailable("SteamVR is not installed."),
        };

        using var coordinator = new VrOverlayCoordinator(viewModel, new OverlayWindowRegistry(), runtime, _ => false);

        Assert.False(runtime.IsInitialized);
        Assert.Equal(VrOverlayConnectionState.WaitingForRuntime, viewModel.ConnectionState);
        Assert.Contains("not installed", viewModel.ConnectionDetail);
    }

    [Fact]
    public void ConnectionRequestsSynchronizeOnceWhileDisablingStillShutsDown()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(viewModel, new OverlayWindowRegistry(), runtime, _ => true);

        Assert.Equal(1, runtime.ShutdownCount);

        viewModel.Enabled = true;
        Assert.Equal(1, runtime.ProbeCount);

        viewModel.SelectedPlatformProfile = viewModel.PlatformProfiles.Single(profile =>
            profile.Id == VrPlatformProfileCatalog.MetaAlvrProfileId
        );
        Assert.Equal(2, runtime.ProbeCount);

        viewModel.RuntimeProcessName = "custom-runtime";
        Assert.Equal(3, runtime.ProbeCount);

        viewModel.Scale = 12;
        Assert.Equal(4, runtime.ProbeCount);

        viewModel.Enabled = false;
        Assert.Equal(3, runtime.ShutdownCount);
    }

    [Fact]
    public void VrInteractionTogglesOpenVrInputAndReturnsToClickThroughWhenDisabled()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(viewModel, new OverlayWindowRegistry(), runtime, _ => true);

        Assert.True(coordinator.ToggleInteraction());
        Assert.True(coordinator.IsInteractionEnabled);
        Assert.True(runtime.InteractionEnabled);
        Assert.Contains("interaction is enabled", viewModel.StatusMessage);

        Assert.True(coordinator.ToggleInteraction());
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.False(runtime.InteractionEnabled);
        Assert.Equal(2, runtime.InteractionChangeCount);
        Assert.Contains("click-through", viewModel.StatusMessage);

        Assert.True(coordinator.ToggleInteraction());
        viewModel.Enabled = false;

        Assert.False(coordinator.IsInteractionEnabled);
        Assert.False(coordinator.ToggleInteraction());
        Assert.Contains("Enable and connect", viewModel.StatusMessage);
    }

    [AvaloniaFact]
    public void NativeResetEventCancelsCapturedUiBeforeLookingUpAnyPanel()
    {
        var button = new Button { Content = "Activate" };
        var window = new Window
        {
            Width = 240,
            Height = 120,
            Content = button,
        };
        var registry = new OverlayWindowRegistry();
        registry.Register(window, "PlotJumpInfo");
        try
        {
            window.Show();
            registry.SetPresentationVisual(window, button);
            VrOverlayViewModel viewModel = CreateViewModel();
            viewModel.Enabled = true;
            var runtime = new StubOpenVrRuntime();
            using var coordinator = new VrOverlayCoordinator(viewModel, registry, runtime, _ => true);
            Assert.True(coordinator.ToggleInteraction());
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 20, 20)
            );
            coordinator.PollInteractionEvents();
            Assert.True(button.IsPressed);
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(string.Empty, VrOverlayPointerEventKind.Reset, 0, 0)
            );
            coordinator.PollInteractionEvents();
            Assert.False(button.IsPressed);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CalibrationControlsHoldPoseWhilePointerIsCapturedAndRecenterAfterRelease()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var runtime = new StubOpenVrRuntime();
        using var router = new VrOverlayInputRouter();
        using var coordinator = new VrOverlayCoordinator(
            viewModel,
            new OverlayWindowRegistry(),
            runtime,
            _ => true,
            inputRouter: router
        );

        Assert.True(viewModel.BeginAdjustment());
        Assert.True(coordinator.IsInteractionEnabled);
        Assert.False(router.HasCapture);

        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonDown, 20, 20)
        );
        coordinator.PollInteractionEvents();
        Assert.True(router.HasCapture);
        int headPoseCallsWhileCaptured = runtime.HeadPoseCalls;
        viewModel.Scale = 12;
        Assert.Equal(headPoseCallsWhileCaptured, runtime.HeadPoseCalls);

        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonUp, 20, 20)
        );
        coordinator.PollInteractionEvents();
        Assert.False(router.HasCapture);
        viewModel.Scale = 13;
        Assert.True(runtime.HeadPoseCalls > headPoseCallsWhileCaptured);
    }

    [AvaloniaFact]
    public void CategoryPreviewPublishesAllCategoryPanelsAndDragModeMovesAndAdjustsDepth()
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data-drag");
        string factoryDirectory = Path.Combine(temporaryDirectory, "factory-drag");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(factoryDirectory);
        string factoryPath = Path.Combine(factoryDirectory, "plotters.json");
        File.WriteAllText(
            factoryPath,
            """
            {
              "PlotBioStatus": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}",
              "PlotBioSystem": "left:8, bottom:144 { s: 4, p: <-6, 0, 10>, r: <0, 0, 0>}"
            }
            """
        );
        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "drag-settings.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath)
        );
        viewModel.Enabled = true;

        long now = 1000;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(
            viewModel,
            new OverlayWindowRegistry(),
            runtime,
            _ => true,
            clock: () => now
        );

        Assert.True(viewModel.BeginAdjustment());
        viewModel.SelectedCategory = "Biology & surface";
        Assert.Contains("PlotAdjustVR", runtime.Frames.Keys);
        Assert.Contains("PlotBioStatus", runtime.Frames.Keys);
        Assert.Contains("PlotBioSystem", runtime.Frames.Keys);
        Assert.Equal("PlotBioStatus", viewModel.SelectedOverlayName);

        Assert.True(coordinator.IsInteractionEnabled);
        viewModel.IsDragModeEnabled = true;

        // Grabbing PlotBioSystem selects it and drags it right/up + pushes depth with wheel.
        double bioWidth = OverlayLayoutCatalog.GetRequired("PlotBioSystem").PreviewSize.Width;
        double bioHeight = runtime.Frames["PlotBioSystem"].PointerHeight;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioSystem",
                VrOverlayPointerEventKind.LeftButtonDown,
                bioWidth * 0.5,
                bioHeight * 0.5
            )
        );
        coordinator.PollInteractionEvents();
        Assert.Equal("PlotBioSystem", viewModel.SelectedOverlayName);

        double startX = viewModel.PositionX;
        double startY = viewModel.PositionY;
        double startZ = viewModel.PositionZ;
        now += 50;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotBioStatus", VrOverlayPointerEventKind.Reset, 0, 0)
        );
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioSystem",
                VrOverlayPointerEventKind.Move,
                bioWidth * 0.75,
                bioHeight * 0.25
            )
        );
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioSystem",
                VrOverlayPointerEventKind.Wheel,
                bioWidth * 0.75,
                bioHeight * 0.25,
                WheelY: 1
            )
        );
        coordinator.PollInteractionEvents();
        Assert.True(viewModel.PositionX > startX);
        Assert.True(viewModel.PositionY > startY);
        Assert.True(viewModel.PositionZ > startZ);

        // Intermediate move within <32 ms is throttled, while releasing applies the final drop position without throttling.
        double afterDragX = viewModel.PositionX;
        now += 10;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, bioWidth, bioHeight * 0.25)
        );
        coordinator.PollInteractionEvents();
        Assert.Equal(afterDragX, viewModel.PositionX, 4);

        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioSystem",
                VrOverlayPointerEventKind.LeftButtonUp,
                bioWidth,
                bioHeight * 0.25
            )
        );
        coordinator.PollInteractionEvents();
        double afterReleaseX = viewModel.PositionX;
        Assert.True(afterReleaseX > afterDragX);

        // Move after release does not keep dragging; same-coordinate release after an applied move does not double-apply.
        now += 50;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, bioWidth, bioHeight * 0.25)
        );
        coordinator.PollInteractionEvents();
        Assert.Equal(afterReleaseX, viewModel.PositionX, 4);

        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioSystem",
                VrOverlayPointerEventKind.LeftButtonDown,
                bioWidth * 0.5,
                bioHeight * 0.5
            )
        );
        now += 50;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, bioWidth * 0.75, bioHeight * 0.5)
        );
        coordinator.PollInteractionEvents();
        double singleMoveX = viewModel.PositionX;
        Assert.True(singleMoveX > afterReleaseX);
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioSystem",
                VrOverlayPointerEventKind.LeftButtonUp,
                bioWidth * 0.75,
                bioHeight * 0.5
            )
        );
        coordinator.PollInteractionEvents();
        Assert.Equal(singleMoveX, viewModel.PositionX, 4);

        // Changing selection or toggling interaction off clears an active drag so later moves cannot edit another panel.
        now += 50;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioSystem",
                VrOverlayPointerEventKind.LeftButtonDown,
                bioWidth * 0.5,
                bioHeight * 0.5
            )
        );
        coordinator.PollInteractionEvents();
        viewModel.SelectedOverlayName = "PlotBioStatus";
        double statusStartX = viewModel.PositionX;
        now += 50;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, bioWidth, bioHeight * 0.5)
        );
        coordinator.PollInteractionEvents();
        Assert.Equal(statusStartX, viewModel.PositionX, 4);

        // Disabling interaction during a drag clears drag state so head-pose tracking resumes.
        now += 50;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotBioStatus",
                VrOverlayPointerEventKind.LeftButtonDown,
                bioWidth * 0.5,
                bioHeight * 0.5
            )
        );
        coordinator.PollInteractionEvents();
        Assert.True(coordinator.ToggleInteraction());
        Assert.False(coordinator.IsInteractionEnabled);

        // Re-enable interaction, then simulate runtime self-shutdown on SessionLost: coordinator clears interaction state.
        Assert.True(coordinator.ToggleInteraction());
        Assert.True(coordinator.IsInteractionEnabled);
        runtime.SimulateSessionLostOnNextProbe = true;
        viewModel.RefreshConnectionCommand.Execute(null);
        Assert.False(coordinator.IsInteractionEnabled);
    }

    [AvaloniaFact]
    public void LowLayerCapacityPreservesControlsAndSelectedPreviewDuringCategoryCalibration()
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data-cap");
        string factoryDirectory = Path.Combine(temporaryDirectory, "factory-cap");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(factoryDirectory);
        string factoryPath = Path.Combine(factoryDirectory, "plotters.json");
        File.WriteAllText(
            factoryPath,
            """
            {
              "PlotBioStatus": "center:0, top:8 { s: 3.5, p: <0, 4.5, 11>, r: <0, 0, 0>}",
              "PlotBioSystem": "left:8, bottom:144 { s: 3.2, p: <-6, -0.5, 9.5>, r: <0, 0, 0>}"
            }
            """
        );
        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "ui-settings-cap.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath)
        );
        viewModel.Enabled = true;
        var runtime = new StubOpenVrRuntime { MaximumOverlays = 2 };
        using var coordinator = new VrOverlayCoordinator(viewModel, new OverlayWindowRegistry(), runtime);

        Assert.True(viewModel.BeginAdjustment());
        viewModel.SelectedCategory = "Biology & surface";
        viewModel.SelectedOverlayName = "PlotBioSystem";

        Assert.Equal(2, runtime.Frames.Count);
        Assert.True(runtime.Frames.ContainsKey(VrOverlayCalibrationSession.ControlsPlotterName));
        Assert.True(runtime.Frames.ContainsKey("PlotBioSystem"));
        Assert.False(runtime.Frames.ContainsKey("PlotBioStatus"));
    }

    [AvaloniaFact]
    public void VdxrCalibrationHonorsNativeLayerBudgetAndShowsOneSlotWarningWhenInteractionTakesCursorSlot()
    {
        string mailboxPath = Path.Combine(temporaryDirectory, "vdxr-budget", "frames.bin");
        long now = 100_000;
        using var runtime = new OpenXrOverlayRuntime(() => new OpenXrFrameBridge(mailboxPath, () => now), () => true);
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;

        using var coordinator = new VrOverlayCoordinator(viewModel, new OverlayWindowRegistry(), runtime);
        using (
            var file = new FileStream(
                mailboxPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete
            )
        )
        using (
            var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(
                file,
                null,
                OpenXrFramePacket.Capacity,
                System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None,
                leaveOpen: true
            )
        )
        using (System.IO.MemoryMappedFiles.MemoryMappedViewAccessor view = mapping.CreateViewAccessor())
        {
            // Ready state with 2 available overlay layers above Elite's projection layer (encoded as 3).
            view.Write(40, (uint)OpenXrLayerState.Ready);
            view.Write(44, 3u);
            view.Write(32, now);
        }

        using var inputFile = new FileStream(
            mailboxPath + OpenXrInputBridge.FileSuffix,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete
        );
        using var inputMapping = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(
            inputFile,
            null,
            4096,
            System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None,
            leaveOpen: true
        );
        using System.IO.MemoryMappedFiles.MemoryMappedViewAccessor inputView = inputMapping.CreateViewAccessor();
        inputView.Write(56, inputView.ReadUInt64(24));
        inputView.Write(40, 1u);
        inputView.Write(32, now);

        viewModel.RefreshConnectionCommand.Execute(null);
        Assert.True(runtime.IsInitialized);
        Assert.True(viewModel.BeginAdjustment());
        viewModel.SelectedOverlayName = "PlotJumpInfo";

        // Entering adjustment auto-enables controller interaction, taking one layer for the cursor, leaving 1 slot -> only PlotAdjustVR stays live + warning shown.
        Assert.True(coordinator.IsInteractionEnabled);
        Assert.Equal(1, runtime.MaximumOverlays);
        Assert.Contains("1 live overlays", viewModel.ConnectionDetail, StringComparison.Ordinal);
        Assert.Contains("only fits the calibration controls", viewModel.StatusMessage, StringComparison.Ordinal);

        // When only 1 overlay layer is free, disabling and attempting to re-enable controller interaction must fail instead of hiding PlotAdjustVR.
        Assert.True(coordinator.ToggleInteraction());
        using (
            var file = new FileStream(
                mailboxPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete
            )
        )
        using (
            var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(
                file,
                null,
                OpenXrFramePacket.Capacity,
                System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None,
                leaveOpen: true
            )
        )
        using (System.IO.MemoryMappedFiles.MemoryMappedViewAccessor view = mapping.CreateViewAccessor())
        {
            // 1 available overlay layer above Elite (encoded as 2).
            view.Write(44, 2u);
        }

        Assert.False(coordinator.ToggleInteraction());
        Assert.False(coordinator.IsInteractionEnabled);
        Assert.Equal(1, runtime.MaximumOverlays);
        Assert.Contains("two free composition layers", viewModel.StatusMessage, StringComparison.Ordinal);
        viewModel.RefreshConnectionCommand.Execute(null);
        Assert.Contains("1 live overlays", viewModel.ConnectionDetail, StringComparison.Ordinal);
        Assert.Contains("two free composition layers", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void ReplacingLivePlotterWithCalibrationPreviewFlushesQueuedPointerInput()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var registry = new OverlayWindowRegistry();
        var liveWindow = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Orange },
        };
        var runtime = new StubOpenVrRuntime();
        try
        {
            registry.Register(liveWindow, "PlotJumpInfo");
            liveWindow.Show();
            using var coordinator = new VrOverlayCoordinator(viewModel, registry, runtime);
            Assert.True(runtime.Frames.ContainsKey("PlotJumpInfo"));
            Assert.True(coordinator.ToggleInteraction());

            // Queue a click against the live PlotJumpInfo, then enter calibration which replaces it with a preview.
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 50, 50)
            );
            int beforeChanges = runtime.InteractionChangeCount;
            Assert.True(viewModel.BeginAdjustment());
            Assert.Empty(runtime.PointerEvents);
            Assert.Equal(beforeChanges, runtime.InteractionChangeCount);
            Assert.True(coordinator.IsInteractionEnabled);
        }
        finally
        {
            liveWindow.Close();
        }
    }

    [AvaloniaFact]
    public void SteadyLiveOverlaysDoNotResetVrPointerInteractionAcrossSynchronizeTicks()
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data-steady");
        string factoryDirectory = Path.Combine(temporaryDirectory, "factory-steady");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(factoryDirectory);
        string factoryPath = Path.Combine(factoryDirectory, "plotters.json");
        File.WriteAllText(
            factoryPath,
            """
            {
              "PlotBioStatus": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}",
              "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 2, 10>, r: <0, 0, 0>}"
            }
            """
        );
        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "steady-settings.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath)
        );
        viewModel.Enabled = true;
        var registry = new OverlayWindowRegistry();
        var liveWindow = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Orange },
        };
        var runtime = new StubOpenVrRuntime();
        using var router = new VrOverlayInputRouter();
        try
        {
            registry.Register(liveWindow, "PlotBioStatus");
            liveWindow.Show();
            using var coordinator = new VrOverlayCoordinator(
                viewModel,
                registry,
                runtime,
                _ => true,
                inputRouter: router
            );
            Assert.True(viewModel.BeginAdjustment());
            viewModel.SelectedOverlayName = "PlotJumpInfo";
            Assert.True(coordinator.IsInteractionEnabled);

            // Press and hold on PlotAdjustVR while a steady live overlay (PlotBioStatus) is also published.
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonDown, 20, 20)
            );
            coordinator.PollInteractionEvents();
            Assert.True(router.HasCapture);

            int interactionCallsBefore = runtime.InteractionChangeCount;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonUp, 20, 20)
            );

            // Repeated Synchronize ticks allocate fresh RegisteredOverlayWindow snapshots for liveWindow,
            // but must NOT treat the unchanged surface as replaced or flush queued pointer events.
            viewModel.RefreshConnectionCommand.Execute(null);
            viewModel.RefreshConnectionCommand.Execute(null);

            Assert.Equal(interactionCallsBefore, runtime.InteractionChangeCount);
            Assert.True(router.HasCapture);
            Assert.Single(runtime.PointerEvents);

            coordinator.PollInteractionEvents();
            Assert.False(router.HasCapture);
        }
        finally
        {
            liveWindow.Close();
        }
    }

    [AvaloniaFact]
    public void ReplacingUnrelatedOverlayPreservesActiveVrCaptureDragAndQueuedRelease()
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data-unrelated");
        string factoryDirectory = Path.Combine(temporaryDirectory, "factory-unrelated");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(factoryDirectory);
        string factoryPath = Path.Combine(factoryDirectory, "plotters.json");
        File.WriteAllText(
            factoryPath,
            """
            {
              "PlotBioStatus": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}",
              "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 2, 10>, r: <0, 0, 0>}"
            }
            """
        );
        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "unrelated-settings.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath)
        );
        viewModel.Enabled = true;
        var registry = new OverlayWindowRegistry();
        var bioWindow1 = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Orange },
        };
        var bioWindow2 = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Green },
        };
        var bioWindow3 = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Blue },
        };
        var runtime = new StubOpenVrRuntime();
        using var router = new VrOverlayInputRouter();
        long tickMs = 1000;
        try
        {
            registry.Register(bioWindow1, "PlotBioStatus");
            bioWindow1.Show();
            using var coordinator = new VrOverlayCoordinator(
                viewModel,
                registry,
                runtime,
                _ => true,
                inputRouter: router,
                clock: () => tickMs
            );
            Assert.True(viewModel.BeginAdjustment());
            viewModel.SelectedOverlayName = "PlotJumpInfo";
            Assert.True(coordinator.IsInteractionEnabled);

            // 0. A queued click on unchanged PlotAdjustVR BEFORE capture starts (including after a leading Reset) must not be swallowed when unrelated PlotBioStatus is replaced.
            int preCaptureInteractionChanges = runtime.InteractionChangeCount;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotBioStatus", VrOverlayPointerEventKind.Move, 10, 10)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(string.Empty, VrOverlayPointerEventKind.Reset, 0, 0)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.Move, 20, 20)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonDown, 20, 20)
            );
            var bioWindow0 = new Window
            {
                Width = 200,
                Height = 100,
                WindowDecorations = WindowDecorations.None,
                Content = new Border { Background = Brushes.Yellow },
            };
            try
            {
                registry.Register(bioWindow0, "PlotBioStatus");
                bioWindow0.Show();
                viewModel.RefreshConnectionCommand.Execute(null);
                bioWindow1.Close();
                Assert.Equal(preCaptureInteractionChanges, runtime.InteractionChangeCount);
                coordinator.PollInteractionEvents();
                Assert.True(router.HasCapture);
                Assert.Equal("PlotAdjustVR", router.CapturedPlotterName);
                runtime.PointerEvents.Enqueue(
                    new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonUp, 20, 20)
                );
                coordinator.PollInteractionEvents();
                Assert.False(router.HasCapture);
            }
            finally
            {
                bioWindow0.Close();
            }
            registry.Register(bioWindow2, "PlotBioStatus");
            bioWindow2.Show();
            viewModel.RefreshConnectionCommand.Execute(null);

            // 1. Active UI capture on PlotAdjustVR survives replacing unrelated PlotBioStatus, including its queued release.
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonDown, 20, 20)
            );
            coordinator.PollInteractionEvents();
            Assert.True(router.HasCapture);
            Assert.Equal("PlotAdjustVR", router.CapturedPlotterName);

            int interactionCallsBefore = runtime.InteractionChangeCount;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotBioStatus", VrOverlayPointerEventKind.Move, 10, 10)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotAdjustVR", VrOverlayPointerEventKind.LeftButtonUp, 20, 20)
            );

            registry.Register(bioWindow3, "PlotBioStatus");
            bioWindow3.Show();
            viewModel.RefreshConnectionCommand.Execute(null);
            bioWindow2.Close();

            Assert.Equal(interactionCallsBefore, runtime.InteractionChangeCount);
            Assert.True(router.HasCapture);
            Assert.Equal("PlotAdjustVR", router.CapturedPlotterName);

            coordinator.PollInteractionEvents();
            Assert.False(router.HasCapture);
            Assert.Null(router.CapturedPlotterName);

            // 2. Active drag on PlotJumpInfo preview survives replacing unrelated PlotBioStatus and applies queued release movement.
            viewModel.IsDragModeEnabled = true;
            double startX = viewModel.PositionX;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 100, 50)
            );
            coordinator.PollInteractionEvents();

            tickMs += 100;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotBioStatus", VrOverlayPointerEventKind.Reset, 0, 0)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 200, 50)
            );
            var bioWindow4 = new Window
            {
                Width = 200,
                Height = 100,
                WindowDecorations = WindowDecorations.None,
                Content = new Border { Background = Brushes.Purple },
            };
            try
            {
                registry.Register(bioWindow4, "PlotBioStatus");
                bioWindow4.Show();
                viewModel.RefreshConnectionCommand.Execute(null);
                bioWindow3.Close();

                coordinator.PollInteractionEvents();
                Assert.True(Math.Abs(viewModel.PositionX - startX) > 0.025);
            }
            finally
            {
                bioWindow4.Close();
            }

            // 3. Releasing a drag after the 32ms throttle window with the same coordinate (as SteamVR emits) must NOT apply the movement a second time.
            double dragStartX = viewModel.PositionX;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 100, 50)
            );
            coordinator.PollInteractionEvents();
            tickMs += 100;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.Move, 180, 50)
            );
            coordinator.PollInteractionEvents();
            double afterMoveX = viewModel.PositionX;
            Assert.True(Math.Abs(afterMoveX - dragStartX) > 0.025);

            tickMs += 100;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 180, 50)
            );
            coordinator.PollInteractionEvents();
            Assert.Equal(afterMoveX, viewModel.PositionX, 6);

            // 4. Subsequent moves (and throttled final drop) that hit the same UV coordinate against the panel's NEW pose MUST still apply.
            double continuedStartX = viewModel.PositionX;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonDown, 100, 50)
            );
            coordinator.PollInteractionEvents();
            tickMs += 100;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.Move, 150, 50)
            );
            coordinator.PollInteractionEvents();
            double afterFirstStepX = viewModel.PositionX;
            Assert.True(Math.Abs(afterFirstStepX - continuedStartX) > 0.025);

            // Next poll after the panel moved to its updated pose: hitting 150 again is another drag step.
            tickMs += 100;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.Move, 150, 50)
            );
            coordinator.PollInteractionEvents();
            double afterSecondStepX = viewModel.PositionX;
            Assert.True(Math.Abs(afterSecondStepX - afterFirstStepX) > 0.025);

            // Throttled move at 150 followed immediately by release at 150 must apply the final drop step.
            tickMs += 10;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.Move, 150, 50)
            );
            coordinator.PollInteractionEvents();
            Assert.Equal(afterSecondStepX, viewModel.PositionX, 6);

            tickMs += 5;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.LeftButtonUp, 150, 50)
            );
            coordinator.PollInteractionEvents();
            Assert.True(Math.Abs(viewModel.PositionX - afterSecondStepX) > 0.025);
        }
        finally
        {
            bioWindow1.Close();
            bioWindow2.Close();
            bioWindow3.Close();
        }
    }

    [AvaloniaFact]
    public void CoordinatorKeepsWiVRnSessionClosedUntilEliteStartsAndReleasesItOnGameExit()
    {
        bool gameRunning = false;
        var backend = new StubLinuxOpenXrBackend();
        var inspector = new LinuxVrRuntimeInspector(
            isLinux: () => true,
            getEnvironmentVariable: _ => null,
            readAllText: _ => null,
            fileExists: _ => false,
            isProcessRunning: name => name == "wivrn-server"
        );
        using var runtime = new LinuxOpenXrOverlayRuntime(
            VrPlatformProfileCatalog.WivrnOpenXrProfileId,
            backend,
            inspector,
            () => gameRunning
        );
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var registry = new OverlayWindowRegistry();

        using var coordinator = new VrOverlayCoordinator(model, registry, runtime);
        Assert.Equal(VrOverlayConnectionState.WaitingForRuntime, model.ConnectionState);
        Assert.Contains("Waiting for Elite Dangerous", model.ConnectionDetail, StringComparison.Ordinal);
        Assert.Equal(0, backend.CreateCalls);
        Assert.False(runtime.IsInitialized);

        // Starting Elite attaches overlays cleanly and allows controller interaction.
        gameRunning = true;
        model.RefreshConnectionCommand.Execute(null);
        Assert.Equal(VrOverlayConnectionState.Ready, model.ConnectionState);
        Assert.Equal(1, backend.CreateCalls);
        Assert.True(runtime.IsInitialized);
        Assert.True(coordinator.ToggleInteraction());
        Assert.True(coordinator.IsInteractionEnabled);

        // Exiting Elite immediately tears down the OpenXR session and resets interaction so WiVRn returns to lobby.
        gameRunning = false;
        model.RefreshConnectionCommand.Execute(null);
        Assert.Equal(VrOverlayConnectionState.WaitingForRuntime, model.ConnectionState);
        Assert.Equal(1, backend.DestroyCalls);
        Assert.False(runtime.IsInitialized);
        Assert.False(coordinator.IsInteractionEnabled);

        // Restarting Elite reconnects cleanly without the user toggling overlays off and back on.
        gameRunning = true;
        model.RefreshConnectionCommand.Execute(null);
        Assert.Equal(VrOverlayConnectionState.Ready, model.ConnectionState);
        Assert.Equal(2, backend.CreateCalls);
        Assert.True(runtime.IsInitialized);
    }

    [AvaloniaTheory]
    [InlineData("Combat & colonization", "PlotBuildCommodities")]
    [InlineData("Guardian", "PlotGuardianStatus")]
    [InlineData("Biology & surface", "PlotTrackTarget")]
    public void AdjustmentSamplesUseTheOverlayThemeAndTheirNaturalWidth(string category, string name)
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data-samples");
        string factoryPath = Path.Combine(temporaryDirectory, "samples-plotters.json");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(factoryPath, $$"""{ "{{name}}": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}" }""");
        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "samples-settings.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath)
        )
        {
            Enabled = true,
        };
        Assert.True(viewModel.BeginAdjustment());
        viewModel.SelectedCategory = category;
        using var session = new VrOverlayCalibrationSession();
        VrOverlaySurface surface = Assert.Single(
            session.Refresh(viewModel, pose: null),
            candidate => candidate.PlotterName == name
        );

        var panel = (Control)surface.RenderSource;
        Assert.True(panel.TryFindResource("RavenOverlayGuardianSurfaceBrush", out object? expected));
        Assert.True(panel.TryFindResource("RavenGuardianSurfaceBrush", out object? actual));
        Assert.Same(expected, actual);
        double shown = panel.Bounds.Width;
        panel.Measure(new Size(4096, 4096));
        Assert.True(shown >= panel.DesiredSize.Width - 0.5, $"{name} shows {shown} of {panel.DesiredSize.Width}.");
    }

    [AvaloniaFact]
    public void FssBodyFeedFitsInsideItsPanel()
    {
        const string name = "PlotFSS";
        Assert.True(OverlayRuntimePresentationFactory.TryCreate(name, out Control? presentation, out _));
        double width = OverlayLayoutCatalog.GetRequired(name).PreviewSize.Width;
        using var root = new OffscreenVrOverlayRoot(presentation!, width);
        root.SynchronizeLayout();

        Assert.All(
            presentation!.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible),
            control =>
            {
                Point? right = control.TranslatePoint(new Point(control.Bounds.Width, 0), root);
                Assert.True(right?.X <= width, $"{control.GetType().Name} ends at {right?.X} of {width}.");
            }
        );
    }

    [AvaloniaTheory]
    [InlineData(true, 100, true)]
    [InlineData(true, 350, false)]
    [InlineData(true, 1000, false)]
    [InlineData(false, 100, false)]
    public void QuickClickCarriesThePanelUntilTheNextClick(bool followsHands, int pressMs, bool carried)
    {
        const string name = "PlotJumpInfo";
        string dataDirectory = Path.Combine(temporaryDirectory, "data-carry");
        string factoryPath = Path.Combine(temporaryDirectory, "carry-plotters.json");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(
            factoryPath,
            """{ "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}" }"""
        );
        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "carry-settings.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath)
        );
        viewModel.Enabled = true;
        long now = 1000;
        var runtime = new StubOpenVrRuntime { FollowsHands = followsHands };
        using var coordinator = new VrOverlayCoordinator(
            viewModel,
            new OverlayWindowRegistry(),
            runtime,
            _ => true,
            clock: () => now
        );
        Assert.True(viewModel.BeginAdjustment());
        viewModel.SelectedOverlayName = name;
        viewModel.IsDragModeEnabled = true;
        void Send(VrOverlayPointerEventKind kind, double wheel = 0)
        {
            runtime.PointerEvents.Enqueue(new VrOverlayPointerEvent(name, kind, 20, 20, 0, wheel));
            coordinator.PollInteractionEvents();
        }

        Send(VrOverlayPointerEventKind.LeftButtonDown);
        now += pressMs;
        Send(VrOverlayPointerEventKind.LeftButtonUp);
        runtime.HandMovement = new System.Numerics.Vector3(0.2f, 0.1f, -0.3f);
        coordinator.PollInteractionEvents();
        Assert.Equal(carried ? 2 : 0, viewModel.PositionX, 3);
        Assert.Equal(carried ? 5 : 4, viewModel.PositionY, 3);
        Assert.Equal(carried ? 13 : 10, viewModel.PositionZ, 3);

        // The laser slipping off does not drop it, and scrolling asks for a longer reach.
        Send(VrOverlayPointerEventKind.Reset);
        Send(VrOverlayPointerEventKind.Wheel, 0.5);
        Assert.Equal(carried ? 0.025 : 0, runtime.LastReach, 4);

        Send(VrOverlayPointerEventKind.LeftButtonDown);
        Send(VrOverlayPointerEventKind.LeftButtonUp);
        double restX = viewModel.PositionX;
        if (carried)
        {
            runtime.HandMovement = new System.Numerics.Vector3(1, 1, 1);
            coordinator.PollInteractionEvents();
            Assert.Equal(restX, viewModel.PositionX);
        }
    }

    [AvaloniaFact]
    public void CarryEndsWhenSomethingElseMovesThePanel()
    {
        const string name = "PlotJumpInfo";
        long now = 1000;
        VrOverlayViewModel model = CreateViewModel(
            """{ "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}" }"""
        );
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime { FollowsHands = true };
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime, clock: () => now);
        Assert.True(model.BeginAdjustment());
        model.SelectedOverlayName = name;
        model.IsDragModeEnabled = true;
        void PickUp()
        {
            runtime.HandMovement = default;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(name, VrOverlayPointerEventKind.LeftButtonDown, 20, 20, Device: 5)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(name, VrOverlayPointerEventKind.LeftButtonUp, 20, 20, Device: 6)
            );
            coordinator.PollInteractionEvents();
            Assert.Equal(5u, runtime.LastClick?.Device);
            runtime.HandMovement = new System.Numerics.Vector3(0.1f, 0, 0);
            coordinator.PollInteractionEvents();
        }

        double before = model.PositionX;
        PickUp();
        Assert.Equal(before + 1, model.PositionX, 3);

        // A mode change, a reset or a typed number replaces the position. The hand must not write over it.
        model.PositionX = 7;
        runtime.HandMovement = new System.Numerics.Vector3(0.5f, 0, 0);
        coordinator.PollInteractionEvents();
        Assert.Equal(7, model.PositionX, 3);

        PickUp();
        Assert.Equal(8, model.PositionX, 3);
        Assert.True(coordinator.ResetOrientation());
        runtime.HandMovement = new System.Numerics.Vector3(0.5f, 0, 0);
        coordinator.PollInteractionEvents();
        Assert.Equal(8, model.PositionX, 3);
    }

    [AvaloniaTheory]
    [InlineData("Mode")]
    [InlineData("Fine edit")]
    [InlineData("Disconnect")]
    public void CarryCannotOverwriteCalibrationAfterAnInterruption(string interruption)
    {
        const string name = "PlotJumpInfo";
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime { FollowsHands = true };
        using var coordinator = new VrOverlayCoordinator(
            model,
            new OverlayWindowRegistry(),
            runtime,
            clock: () => 5000
        );
        Assert.True(model.BeginAdjustment());
        model.IsDragModeEnabled = true;
        runtime.PointerEvents.Enqueue(new(name, VrOverlayPointerEventKind.LeftButtonDown, 20, 20));
        runtime.PointerEvents.Enqueue(new(name, VrOverlayPointerEventKind.LeftButtonUp, 20, 20));
        coordinator.PollInteractionEvents();
        Assert.NotNull(runtime.LastClick);

        switch (interruption)
        {
            case "Mode":
                model.SelectedMode = "Flying";
                break;
            case "Fine edit":
                model.PositionX = 1.005;
                break;
            default:
                runtime.SimulateSessionLostOnNextProbe = true;
                break;
        }

        runtime.HandMovement = new System.Numerics.Vector3(0.1f, 0, 0);
        coordinator.PollInteractionEvents();
        if (interruption == "Disconnect")
        {
            Assert.False(model.IsInteractionEnabled);
        }
        else
        {
            Assert.Equal(interruption == "Mode" ? 1 : 1.005, model.PositionX, 3);
        }
    }

    [AvaloniaFact]
    public void AQuickClickSurvivesTimeSpentPublishingDuringTheSamePoll()
    {
        const string name = "PlotJumpInfo";
        VrOverlayViewModel model = CreateViewModel();
        model.Enabled = true;
        long now = 5000;
        var runtime = new StubOpenVrRuntime { FollowsHands = true };
        using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime, clock: () => now);
        Assert.True(model.BeginAdjustment());
        model.IsDragModeEnabled = true;
        model.CalibrationChanged += (_, _) => now += 100;
        runtime.PointerEvents.Enqueue(new(name, VrOverlayPointerEventKind.LeftButtonDown, 20, 20, AgeMs: 300));
        runtime.PointerEvents.Enqueue(new(name, VrOverlayPointerEventKind.Move, 100, 20, AgeMs: 100));
        runtime.PointerEvents.Enqueue(new(name, VrOverlayPointerEventKind.LeftButtonUp, 100, 20));
        coordinator.PollInteractionEvents();
        Assert.NotNull(runtime.LastClick);
    }

    [AvaloniaTheory]
    [InlineData(500, true, false)]
    [InlineData(100, true, true)]
    [InlineData(100, false, false)]
    public void PressLengthComesFromSteamVrWhenTheAppWasBusy(double heldMs, bool followsHands, bool carried)
    {
        const string name = "PlotJumpInfo";
        VrOverlayViewModel model = CreateViewModel(
            """{ "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}" }"""
        );
        model.Enabled = true;
        var runtime = new StubOpenVrRuntime { FollowsHands = followsHands };
        using var coordinator = new VrOverlayCoordinator(
            model,
            new OverlayWindowRegistry(),
            runtime,
            clock: () => 5000
        );
        Assert.True(model.BeginAdjustment());
        model.SelectedOverlayName = name;
        model.IsDragModeEnabled = true;

        // Both arrive in one poll: the press is older than the release by the time it was held.
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(name, VrOverlayPointerEventKind.LeftButtonDown, 20, 20, AgeMs: 40 + heldMs)
        );
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(name, VrOverlayPointerEventKind.LeftButtonUp, 20, 20, AgeMs: 40)
        );
        coordinator.PollInteractionEvents();
        double before = model.PositionX;
        runtime.HandMovement = new System.Numerics.Vector3(0.1f, 0, 0);
        coordinator.PollInteractionEvents();

        Assert.Equal(before + (carried ? 1 : 0), model.PositionX, 3);
        Assert.Equal(!followsHands, model.StatusMessage.Contains("Hold the trigger", StringComparison.Ordinal));
    }

    [Fact]
    public void CarriedPointStaysOnTheLaserAndReachesFurther()
    {
        var start = System.Numerics.Matrix4x4.CreateTranslation(0, 1, 0);
        var point = new System.Numerics.Vector3(0, 1, -1);

        static System.Numerics.Vector3 Move(
            System.Numerics.Matrix4x4 from,
            System.Numerics.Matrix4x4 to,
            System.Numerics.Vector3 spot,
            float reach
        ) => VrOverlayTransform.GetHandCarryMovement(from, to, spot, ref reach);

        // Pushing the hand 30 cm forward pushes the point 30 cm away.
        var pushed = System.Numerics.Matrix4x4.CreateTranslation(0, 1, -0.3f);
        Assert.Equal(-0.3f, Move(start, pushed, point, 0).Z, 4);

        // Turning the hand 90 degrees left swings the point around the hand.
        System.Numerics.Matrix4x4 turned = System.Numerics.Matrix4x4.CreateRotationY(MathF.PI / 2) * start;
        System.Numerics.Vector3 swung = point + Move(start, turned, point, 0);
        Assert.Equal(-1, swung.X, 4);
        Assert.Equal(0, swung.Z, 4);

        // Reach works along the same line and never pulls the point into the hand.
        Assert.Equal(-0.5f, Move(start, start, point, 0.5f).Z, 4);
        Assert.Equal(0.8f, Move(start, start, point, -5).Z, 4);

        // Scrolling far past the hand is not remembered, so the first step back moves the panel again.
        float limited = -5;
        _ = VrOverlayTransform.GetHandCarryMovement(start, start, point, ref limited);
        Assert.Equal(-0.8f, limited, 4);
    }

    [Fact]
    public void OpenVrPosesKeepTheirDirectionInRowVectorForm()
    {
        // A quarter turn left: OpenVR's forward (0, 0, -1) becomes (-1, 0, 0), then moved to (1, 2, 3).
        var pose = new Valve.VR.HmdMatrix34_t
        {
            m2 = 1,
            m5 = 1,
            m8 = -1,
            m3 = 1,
            m7 = 2,
            m11 = 3,
        };
        var forward = System.Numerics.Vector3.Transform(
            new System.Numerics.Vector3(0, 0, -1),
            OpenVrRuntime.ToRowVectorMatrix(pose)
        );
        Assert.Equal(new System.Numerics.Vector3(0, 2, 3), forward);
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(9)]
    public void DraggedPanelSettlesUnderTheLaserWhenSteamVrAnswersLate(int latePolls)
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data-late");
        string factoryPath = Path.Combine(temporaryDirectory, "late-plotters.json");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(
            factoryPath,
            """{ "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}" }"""
        );
        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "late-settings.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath)
        );
        viewModel.Enabled = true;
        long now = 1000;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(
            viewModel,
            new OverlayWindowRegistry(),
            runtime,
            _ => true,
            clock: () => now
        );
        Assert.True(viewModel.BeginAdjustment());
        viewModel.SelectedOverlayName = "PlotJumpInfo";
        viewModel.IsDragModeEnabled = true;
        double width = OverlayLayoutCatalog.GetRequired("PlotJumpInfo").PreviewSize.Width;
        double startX = viewModel.PositionX;
        double startY = viewModel.PositionY;

        // The hand grabs the middle, then moves 2 units right and 1 up and stays there.
        // Every event describes the panel as it was a few polls ago.
        var history = new List<(double X, double Y)>();
        void Point(VrOverlayPointerEventKind kind, double laserX, double laserY)
        {
            history.Add((viewModel.PositionX, viewModel.PositionY));
            (double panelX, double panelY) = history[Math.Max(0, history.Count - 1 - latePolls)];
            // The panel is redrawn at a new height once the drag starts, so aim at its current size.
            double height = runtime.Frames["PlotJumpInfo"].PointerHeight;
            double x = width / 2 + (laserX - panelX) / 4 * width;
            double y = height / 2 - (laserY - panelY) / 4 * width;
            runtime.PointerEvents.Enqueue(new VrOverlayPointerEvent("PlotJumpInfo", kind, x, y));
            coordinator.PollInteractionEvents();
            now += 16;
        }

        Point(VrOverlayPointerEventKind.LeftButtonDown, startX, startY);
        for (int poll = 0; poll < 180; poll++)
        {
            Point(VrOverlayPointerEventKind.Move, startX + 2, startY + 1);
            Assert.InRange(viewModel.PositionX, startX - 1, startX + 4);
            Assert.InRange(viewModel.PositionY, startY - 1, startY + 3);
        }

        Assert.Equal(startX + 2, viewModel.PositionX, 0.1);
        Assert.Equal(startY + 1, viewModel.PositionY, 0.1);
    }

    [AvaloniaFact]
    public void PlaceInFrontAndDragBatchPropertyUpdatesIntoSingleSynchronizePass()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        long now = 1000;
        var runtime = new StubOpenVrRuntime();
        using var coordinator = new VrOverlayCoordinator(
            viewModel,
            new OverlayWindowRegistry(),
            runtime,
            _ => true,
            clock: () => now
        );

        Assert.True(viewModel.BeginAdjustment());
        Assert.True(coordinator.IsInteractionEnabled);

        int beforePlace = runtime.CompleteFrameCount;
        viewModel.PlaceInFrontCommand.Execute(null);
        Assert.Equal(beforePlace + 1, runtime.CompleteFrameCount);

        viewModel.IsDragModeEnabled = true;
        double width = OverlayLayoutCatalog.GetRequired("PlotJumpInfo").PreviewSize.Width;
        double height = runtime.Frames["PlotJumpInfo"].PointerHeight;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent(
                "PlotJumpInfo",
                VrOverlayPointerEventKind.LeftButtonDown,
                width * 0.5,
                height * 0.5
            )
        );
        coordinator.PollInteractionEvents();

        int beforeDrag = runtime.CompleteFrameCount;
        now += 50;
        runtime.PointerEvents.Enqueue(
            new VrOverlayPointerEvent("PlotJumpInfo", VrOverlayPointerEventKind.Move, width * 0.75, height * 0.25)
        );
        coordinator.PollInteractionEvents();
        Assert.Equal(beforeDrag + 1, runtime.CompleteFrameCount);
    }

    [AvaloniaFact]
    public void SingleLayerCapacityReportsCalibrationStatusAndFailedInteractionEnableStaysDisabled()
    {
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var registry = new OverlayWindowRegistry();
        var liveWindow = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Orange },
        };
        var runtime = new StubOpenVrRuntime { MaximumOverlays = 1 };
        try
        {
            registry.Register(liveWindow, "PlotJumpInfo");
            liveWindow.Show();
            using var coordinator = new VrOverlayCoordinator(viewModel, registry, runtime);
            Assert.True(viewModel.BeginAdjustment());
            Assert.Single(runtime.Frames);
            Assert.True(runtime.Frames.ContainsKey(VrOverlayCalibrationSession.ControlsPlotterName));
            Assert.Equal(VrOverlayConnectionState.Ready, viewModel.ConnectionState);
            Assert.Contains("layer limit", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);

            // Surface replacement keeps interaction enabled. A later explicit
            // enable failure must still leave interaction disabled and report it.
            viewModel.CancelCommand.Execute(null);
            runtime.MaximumOverlays = 16;
            viewModel.RefreshConnectionCommand.Execute(null);
            Assert.True(coordinator.ToggleInteraction());
            Assert.True(coordinator.IsInteractionEnabled);

            runtime.FailNextSetInteractionTrue = true;
            Assert.True(viewModel.BeginAdjustment());
            Assert.True(coordinator.IsInteractionEnabled);
            Assert.True(coordinator.ToggleInteraction());
            Assert.False(coordinator.ToggleInteraction());
            Assert.False(coordinator.IsInteractionEnabled);
            Assert.Contains("Interaction rejected", viewModel.StatusMessage, StringComparison.Ordinal);

            // Outside calibration, an interaction rejection surfaces via HasDistinctRuntimeStatus
            // and survives steady-state connection polls until an explicit refresh or state change.
            viewModel.CancelCommand.Execute(null);
            viewModel.RefreshConnectionCommand.Execute(null);
            Assert.False(viewModel.HasDistinctRuntimeStatus);
            runtime.FailNextSetInteractionTrue = true;
            Assert.False(coordinator.ToggleInteraction());
            Assert.True(viewModel.HasDistinctRuntimeStatus);
            Assert.Contains("Interaction rejected", viewModel.StatusMessage, StringComparison.Ordinal);
            registry.SetUserVisibility("PlotBioStatus", false);
            Assert.True(viewModel.HasDistinctRuntimeStatus);
            Assert.Contains("Interaction rejected", viewModel.StatusMessage, StringComparison.Ordinal);
            viewModel.RefreshConnectionCommand.Execute(null);
            Assert.False(viewModel.HasDistinctRuntimeStatus);
        }
        finally
        {
            liveWindow.Close();
        }
    }

    [AvaloniaFact]
    public void CategoryPreviewResolvesUnselectedPanelsAgainstSelectedModeNotRuntimeMode()
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data-mode");
        string factoryDirectory = Path.Combine(temporaryDirectory, "factory-mode");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(factoryDirectory);
        string factoryPath = Path.Combine(factoryDirectory, "plotters.json");
        File.WriteAllText(
            factoryPath,
            """
            {
              "PlotJumpInfo": "center:0, top:8 { s: 4, p: <0, 1, 10>, r: <0, 0, 0>}",
              "PlotBioStatus": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}",
              "PlotBioSystem": "left:8, bottom:144 { s: 4, p: <-6, 0, 10>, r: <0, 0, 0>}"
            }
            """
        );
        var calibrationStore = new VrOverlayCalibrationStore(dataDirectory, factoryPath);
        calibrationStore.Save(
            "PlotBioSystem",
            new VrOverlayCalibration(4, new System.Numerics.Vector3(-2, 3, 9), System.Numerics.Vector3.Zero),
            mode: "Ship"
        );
        calibrationStore.Save(
            "PlotBioSystem",
            new VrOverlayCalibration(4, new System.Numerics.Vector3(5, -2, 8), System.Numerics.Vector3.Zero),
            mode: "testbuggy"
        );
        calibrationStore.Save(
            "PlotJumpInfo",
            new VrOverlayCalibration(4, new System.Numerics.Vector3(9, 2, 11), System.Numerics.Vector3.Zero),
            mode: "Ship"
        );

        var viewModel = new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "mode-settings.json")),
            calibrationStore
        );
        viewModel.Enabled = true;

        var registry = new OverlayWindowRegistry();
        var liveWindow = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Orange },
        };
        var runtime = new StubOpenVrRuntime();
        long now = 1000;
        try
        {
            registry.Register(liveWindow, "PlotJumpInfo");
            liveWindow.Show();
            using var coordinator = new VrOverlayCoordinator(
                viewModel,
                registry,
                runtime,
                _ => true,
                modeProvider: () => "Ship",
                clock: () => now
            );

            Assert.True(viewModel.BeginAdjustment());
            viewModel.SelectedCategory = "Biology & surface";
            viewModel.SelectedMode = "testbuggy";
            Assert.Equal("PlotBioStatus", viewModel.SelectedOverlayName);

            // Unselected category sample resolves against SelectedMode ("testbuggy"), while live panel uses runtimeMode ("Ship").
            Assert.Equal(5f, runtime.Calibrations["PlotBioSystem"].Position.X);
            Assert.Equal(-2f, runtime.Calibrations["PlotBioSystem"].Position.Y);
            Assert.Equal(9f, runtime.Calibrations["PlotJumpInfo"].Position.X);

            // Dragging the unselected sibling starts cleanly from its testbuggy placement without jumping to Ship.
            Assert.True(coordinator.IsInteractionEnabled);
            viewModel.IsDragModeEnabled = true;
            double width = OverlayLayoutCatalog.GetRequired("PlotBioSystem").PreviewSize.Width;
            double height = runtime.Frames["PlotBioSystem"].PointerHeight;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(
                    "PlotBioSystem",
                    VrOverlayPointerEventKind.LeftButtonDown,
                    width * 0.5,
                    height * 0.5
                )
            );
            coordinator.PollInteractionEvents();
            Assert.Equal("PlotBioSystem", viewModel.SelectedOverlayName);
            Assert.Equal(5, viewModel.PositionX);

            now += 50;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, width * 0.75, height * 0.5)
            );
            coordinator.PollInteractionEvents();
            Assert.True(viewModel.PositionX > 5);

            // Within a single pointer batch (all raycasted against the same pre-move pose),
            // Down(0.5) -> Move(0.6) -> throttled Move(0.7) -> Up(0.7) must move by 0.2 * Scale * DragFollow total,
            // not by 0.1 * Scale + 0.2 * Scale = 0.3 * Scale times that.
            viewModel.PositionX = 5;
            viewModel.PositionY = -2;
            now += 100;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(
                    "PlotBioSystem",
                    VrOverlayPointerEventKind.LeftButtonDown,
                    width * 0.5,
                    height * 0.5
                )
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, width * 0.6, height * 0.5)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, width * 0.7, height * 0.5)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(
                    "PlotBioSystem",
                    VrOverlayPointerEventKind.LeftButtonUp,
                    width * 0.7,
                    height * 0.5
                )
            );
            coordinator.PollInteractionEvents();
            Assert.Equal(5.2, viewModel.PositionX, 2);

            // Dragging right then releasing back at the grab origin within one batch must return to the start position.
            viewModel.PositionX = 5;
            now += 100;
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(
                    "PlotBioSystem",
                    VrOverlayPointerEventKind.LeftButtonDown,
                    width * 0.5,
                    height * 0.5
                )
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent("PlotBioSystem", VrOverlayPointerEventKind.Move, width * 0.6, height * 0.5)
            );
            runtime.PointerEvents.Enqueue(
                new VrOverlayPointerEvent(
                    "PlotBioSystem",
                    VrOverlayPointerEventKind.LeftButtonUp,
                    width * 0.5,
                    height * 0.5
                )
            );
            coordinator.PollInteractionEvents();
            Assert.Equal(5.0, viewModel.PositionX, 2);
        }
        finally
        {
            liveWindow.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, PointerArrival.QueuedDuringPublication)]
    [InlineData(true, PointerArrival.QueuedDuringPublication)]
    [InlineData(false, PointerArrival.StagedDuringPublication)]
    [InlineData(true, PointerArrival.StagedBeforeReplacement)]
    public void ClickOnUnchangedOverlaySurvivesArrivingDuringReplacementPublication(
        bool releaseAfterPublication,
        PointerArrival arrival
    )
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(
            Path.Combine(dataDirectory, "plotters.json"),
            """
            { "PlotBioSystem": "center:0, top:8 { s: 4, p: <0, 4, 10>, r: <0, 0, 0>}" }
            """
        );
        var backend = new StubLinuxOpenXrBackend();
        var inspector = new LinuxVrRuntimeInspector(
            isLinux: () => true,
            getEnvironmentVariable: _ => null,
            readAllText: _ => null,
            fileExists: _ => false,
            isProcessRunning: name => name == "wivrn-server"
        );
        using var runtime = new LinuxOpenXrOverlayRuntime(
            VrPlatformProfileCatalog.WivrnOpenXrProfileId,
            backend,
            inspector,
            () => true
        );
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var registry = new OverlayWindowRegistry();
        var replacedWindow = new Window
        {
            Width = 200,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Orange },
        };
        var button = new Button
        {
            Content = "Activate",
            ClickMode = ClickMode.Press,
            Width = 240,
            Height = 120,
            Template = new Avalonia.Controls.Templates.FuncControlTemplate<Button>(
                (_, _) => new Border { Background = Brushes.Blue }
            ),
        };
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        var unchangedWindow = new Window
        {
            Width = 240,
            Height = 120,
            WindowDecorations = WindowDecorations.None,
            Content = button,
        };
        try
        {
            registry.Register(replacedWindow, "PlotJumpInfo");
            registry.Register(unchangedWindow, "PlotBioSystem");
            replacedWindow.Show();
            unchangedWindow.Show();
            registry.SetPresentationVisual(unchangedWindow, button);
            using var coordinator = new VrOverlayCoordinator(viewModel, registry, runtime);
            Assert.True(coordinator.ToggleInteraction());

            ulong unchangedId = OpenXrFramePacket.GetOverlayId("PlotBioSystem");
            viewModel.SelectedOverlayName = "PlotJumpInfo";
            Assert.Contains(unchangedId, ReadPacketOverlayIds(backend.LastPacket!));
            IReadOnlyList<OpenXrPointerEvent> click =
            [
                new OpenXrPointerEvent(unchangedId, VrOverlayPointerEventKind.LeftButtonDown, 0.5f, 0.5f, 0, 0),
            ];
            if (!releaseAfterPublication)
            {
                click =
                [
                    .. click,
                    new OpenXrPointerEvent(unchangedId, VrOverlayPointerEventKind.LeftButtonUp, 0.5f, 0.5f, 0, 0),
                ];
            }
            if (arrival == PointerArrival.StagedBeforeReplacement)
            {
                // The replaced panel was hovered, while a new press on the unchanged
                // panel has been sampled but has not returned from xrEndFrame yet.
                backend.PendingPointerEvents =
                [
                    new OpenXrPointerEvent(
                        OpenXrFramePacket.GetOverlayId("PlotJumpInfo"),
                        VrOverlayPointerEventKind.Move,
                        0.5f,
                        0.5f,
                        0,
                        0
                    ),
                ];
                _ = runtime.PollPointerEvents();
                backend.StagedPointerEvents = click;
            }
            else
            {
                backend.OnPublish = () =>
                {
                    backend.OnPublish = null;
                    if (arrival == PointerArrival.StagedDuringPublication)
                    {
                        backend.StagedPointerEvents = click;
                    }
                    else
                    {
                        backend.PendingPointerEvents = click;
                    }
                };
            }

            Assert.True(viewModel.BeginAdjustment());
            Assert.Contains(unchangedId, ReadPacketOverlayIds(backend.LastPacket!));
            backend.CompleteNativeFrame();
            coordinator.PollInteractionEvents();
            if (releaseAfterPublication)
            {
                Assert.True(button.IsPressed);
                backend.PendingPointerEvents =
                [
                    new OpenXrPointerEvent(unchangedId, VrOverlayPointerEventKind.LeftButtonUp, 0.5f, 0.5f, 0, 0),
                ];
                coordinator.PollInteractionEvents();
            }
            Assert.Equal(1, clicks);
            Assert.False(button.IsPressed);
            Assert.True(coordinator.IsInteractionEnabled);
        }
        finally
        {
            replacedWindow.Close();
            unchangedWindow.Close();
        }
    }

    [AvaloniaFact]
    public void SurfaceReplacementRotatesOverlayIdWithoutResettingInteractionAndRejectsStaleEvents()
    {
        var backend = new StubLinuxOpenXrBackend();
        var inspector = new LinuxVrRuntimeInspector(
            isLinux: () => true,
            getEnvironmentVariable: _ => null,
            readAllText: _ => null,
            fileExists: _ => false,
            isProcessRunning: name => name == "wivrn-server"
        );
        using var runtime = new LinuxOpenXrOverlayRuntime(
            VrPlatformProfileCatalog.WivrnOpenXrProfileId,
            backend,
            inspector,
            () => true
        );
        VrOverlayViewModel viewModel = CreateViewModel();
        viewModel.Enabled = true;
        var registry = new OverlayWindowRegistry();
        double previewWidth = OverlayLayoutCatalog.GetRequired("PlotJumpInfo").PreviewSize.Width;
        var liveWindow = new Window
        {
            Width = previewWidth,
            Height = 120,
            WindowDecorations = WindowDecorations.None,
            Content = new Border { Background = Brushes.Orange },
        };
        try
        {
            registry.Register(liveWindow, "PlotJumpInfo");
            liveWindow.Show();
            using var coordinator = new VrOverlayCoordinator(viewModel, registry, runtime);
            Assert.True(coordinator.ToggleInteraction());

            ulong liveId = OpenXrFramePacket.GetOverlayId("PlotJumpInfo", 0);
            backend.OperationLog.Clear();

            // Entering calibration replaces the live PlotJumpInfo surface with a calibration preview.
            // Rotate PlotJumpInfo's ID without resetting the native interaction
            // generation, which could discard another panel's staged input.
            Assert.True(viewModel.BeginAdjustment());
            viewModel.IsDragModeEnabled = true;
            int lastPublishIndex = backend.OperationLog.LastIndexOf("Publish");
            Assert.True(lastPublishIndex >= 0);
            Assert.DoesNotContain("SetInteractionEnabled:True", backend.OperationLog);

            ulong previewId = OpenXrFramePacket.GetOverlayId("PlotJumpInfo", 1);
            Assert.NotEqual(liveId, previewId);
            Assert.NotNull(backend.LastPacket);
            Assert.Equal(
                [previewId, OpenXrFramePacket.GetOverlayId(VrOverlayCalibrationSession.ControlsPlotterName)],
                ReadPacketOverlayIds(backend.LastPacket)
            );
            Assert.DoesNotContain(liveId, ReadPacketOverlayIds(backend.LastPacket));

            // A stale in-flight press targeting the replaced live surface ID must never start a calibration drag.
            double initialX = viewModel.PositionX;
            backend.PendingPointerEvents =
            [
                new OpenXrPointerEvent(liveId, VrOverlayPointerEventKind.LeftButtonDown, 0.5f, 0.5f, 0, 0),
                new OpenXrPointerEvent(liveId, VrOverlayPointerEventKind.Move, 0.9f, 0.5f, 0, 0),
            ];
            coordinator.PollInteractionEvents();
            Assert.Equal(initialX, viewModel.PositionX);

            // Events carrying the replacement preview's rotated overlay ID work normally.
            backend.PendingPointerEvents =
            [
                new OpenXrPointerEvent(previewId, VrOverlayPointerEventKind.LeftButtonDown, 0.5f, 0.5f, 0, 0),
                new OpenXrPointerEvent(previewId, VrOverlayPointerEventKind.Move, 0.75f, 0.5f, 0, 0),
            ];
            coordinator.PollInteractionEvents();
            Assert.True(viewModel.PositionX > initialX);
        }
        finally
        {
            liveWindow.Close();
        }
    }

    private static ulong[] ReadPacketOverlayIds(byte[] packet)
    {
        uint count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(24));
        ulong[] ids = new ulong[count];
        for (int index = 0; index < count; index++)
        {
            ids[index] = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(
                packet.AsSpan(OpenXrFramePacket.HeaderBytes + index * OpenXrFramePacket.DescriptorBytes)
            );
        }

        return ids;
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private VrOverlayViewModel CreateViewModel(
        string? factoryContents = null,
        IReadOnlyList<VrPlatformProfile>? profiles = null
    )
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "data");
        string factoryDirectory = Path.Combine(temporaryDirectory, "factory");
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(factoryDirectory);
        string factoryPath = Path.Combine(factoryDirectory, "plotters.json");
        File.WriteAllText(
            factoryPath,
            factoryContents ?? "{\"PlotJumpInfo\":\"center:0, top:8 " + "{ s: 20, p: <1, 2, 3>, r: <4, 5, 6>}\"}"
        );
        return new VrOverlayViewModel(
            new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json")),
            new VrOverlayCalibrationStore(dataDirectory, factoryPath),
            profiles
        );
    }

    public enum PointerArrival
    {
        QueuedDuringPublication,
        StagedDuringPublication,
        StagedBeforeReplacement,
    }

    private sealed class StubOpenVrRuntime : IVrOverlayRuntime
    {
        public bool IsInitialized { get; private set; }

        public int MaximumOverlays { get; set; } = int.MaxValue;

        public int ResetCount { get; private set; }

        public int ProbeCount { get; private set; }

        public int ShutdownCount { get; private set; }

        public int CompleteFrameCount { get; private set; }

        public int InteractionChangeCount { get; private set; }

        public bool InteractionEnabled { get; private set; }

        public bool FailNextSetInteractionTrue { get; set; }

        public VrOverlayFrame? LastFrame { get; private set; }

        public float LastAlpha { get; private set; }

        public Queue<VrOverlayPointerEvent> PointerEvents { get; } = new();
        public Queue<VrControllerButtonEvent> ControllerButtonEvents { get; } = new();
        public bool VrShortcutsEnabled { get; private set; }
        public int SetVrShortcutsCalls { get; private set; }

        public Dictionary<string, VrOverlayFrame> Frames { get; } = [];

        public Dictionary<string, VrOverlayCalibration> Calibrations { get; } = [];

        public bool PoseAvailable { get; init; } = true;

        public int HeadPoseCalls { get; private set; }

        public bool TryGetHeadPose(out VrOverlayHeadPose? pose)
        {
            HeadPoseCalls++;
            pose = PoseAvailable ? new VrOverlayHeadPose(System.Numerics.Vector3.Zero, 0) : null;
            return PoseAvailable;
        }

        public bool FollowsHands { get; init; }
        public VrOverlayPointerEvent? LastClick { get; private set; }
        public System.Numerics.Vector3 HandMovement { get; set; }
        public float LastReach { get; private set; }

        public bool TryStartCarry(VrOverlayPointerEvent click)
        {
            LastClick = click;
            return FollowsHands;
        }

        public bool TryGetCarryMovement(ref float reach, out System.Numerics.Vector3 movement)
        {
            LastReach = reach;
            movement = HandMovement;
            return FollowsHands;
        }

        public VrRuntimeProbe ProbeResult { get; init; } = VrRuntimeProbe.Ready();

        public bool SimulateSessionLostOnNextProbe { get; set; }

        public VrRuntimeProbe Probe()
        {
            ProbeCount++;
            if (SimulateSessionLostOnNextProbe)
            {
                SimulateSessionLostOnNextProbe = false;
                IsInitialized = false;
                return VrRuntimeProbe.HeadsetUnavailable("Session lost.");
            }

            return ProbeResult;
        }

        public VrRuntimeResult Initialize()
        {
            IsInitialized = true;
            return VrRuntimeResult.Success("OpenVR is active.");
        }

        public VrRuntimeResult PublishOverlay(
            string plotterName,
            VrOverlayFrame frame,
            VrOverlayCalibration calibration,
            float alpha
        )
        {
            LastFrame = frame;
            LastAlpha = alpha;
            Frames[plotterName] = frame;
            Calibrations[plotterName] = calibration;
            return VrRuntimeResult.Success("Published.");
        }

        public VrRuntimeResult CompleteFrame()
        {
            CompleteFrameCount++;
            return VrRuntimeResult.Success("Completed.");
        }

        public void RemoveOverlay(string plotterName) => Frames.Remove(plotterName);

        public VrRuntimeResult SetInteractionEnabled(bool enabled)
        {
            InteractionChangeCount++;
            if (enabled && FailNextSetInteractionTrue)
            {
                FailNextSetInteractionTrue = false;
                InteractionEnabled = false;
                return VrRuntimeResult.Failure("Interaction rejected.");
            }

            InteractionEnabled = enabled;
            return VrRuntimeResult.Success(
                enabled ? "VR overlay controller interaction is enabled." : "VR overlays are click-through again."
            );
        }

        public IReadOnlyList<VrOverlayPointerEvent> PollPointerEvents()
        {
            var events = new List<VrOverlayPointerEvent>();
            while (PointerEvents.TryDequeue(out VrOverlayPointerEvent? pointerEvent))
            {
                events.Add(pointerEvent);
            }

            return events;
        }

        public void SetVrShortcutsEnabled(bool enabled)
        {
            VrShortcutsEnabled = enabled;
            SetVrShortcutsCalls++;
        }

        public IReadOnlyList<VrControllerButtonEvent> PollControllerButtons()
        {
            var events = new List<VrControllerButtonEvent>();
            while (ControllerButtonEvents.TryDequeue(out VrControllerButtonEvent? buttonEvent))
            {
                events.Add(buttonEvent);
            }

            return events;
        }

        public VrRuntimeResult ResetOrientation()
        {
            ResetCount++;
            return VrRuntimeResult.Success("Captured the current headset yaw as the overlay origin.");
        }

        public void Shutdown()
        {
            ShutdownCount++;
            IsInitialized = false;
        }

        public void Dispose()
        {
            Shutdown();
        }
    }

    private sealed class StubLinuxOpenXrBackend : ILinuxOpenXrOverlayBackend
    {
        public bool IsAvailable => true;
        public int CreateCalls { get; private set; }
        public int DestroyCalls { get; private set; }
        public List<string> OperationLog { get; } = [];
        public byte[]? LastPacket { get; private set; }
        public IReadOnlyList<OpenXrPointerEvent> PendingPointerEvents { get; set; } = [];
        public IReadOnlyList<OpenXrPointerEvent> StagedPointerEvents { get; set; } = [];
        public Action? OnPublish { get; set; }

        public LinuxOpenXrProbeOutcome Probe(string expectedRuntime) => new(LinuxOpenXrNativeStatus.Ok, 0, "Ready");

        public LinuxOpenXrCreateOutcome Create(string expectedRuntime)
        {
            CreateCalls++;
            return new(new nint(CreateCalls), LinuxOpenXrNativeStatus.Ok, 0, "Created");
        }

        public bool Publish(nint session, byte[] packet)
        {
            OperationLog.Add("Publish");
            LastPacket = packet;
            OnPublish?.Invoke();
            return true;
        }

        public LinuxOpenXrSessionStatus GetStatus(nint session) => new(LinuxOpenXrNativeStatus.Ok, 0, 0, 16, "Active");

        public bool TryGetHeadPose(nint session, uint expectedOriginRevision, out VrOverlayHeadPose? pose)
        {
            pose = new VrOverlayHeadPose(System.Numerics.Vector3.Zero, 0);
            return true;
        }

        public LinuxOpenXrInteractionOutcome SetInteractionEnabled(nint session, bool enabled)
        {
            OperationLog.Add($"SetInteractionEnabled:{enabled}");
            PendingPointerEvents = [];
            StagedPointerEvents = [];
            return new(true, 0, enabled ? "Interaction on." : "Interaction off.");
        }

        public void CompleteNativeFrame()
        {
            PendingPointerEvents = [.. PendingPointerEvents, .. StagedPointerEvents];
            StagedPointerEvents = [];
        }

        public IReadOnlyList<OpenXrPointerEvent> PollPointerEvents(nint session)
        {
            IReadOnlyList<OpenXrPointerEvent> events = PendingPointerEvents;
            PendingPointerEvents = [];
            return events;
        }

        public void Destroy(nint session) => DestroyCalls++;
    }

    [AvaloniaFact]
    public void CoordinatorPollsVrControllerButtonsToToggleInteractionAndCaptureWithoutPointerMode()
    {
        ShortcutCaptureSession.ResetForTesting();
        try
        {
            VrOverlayViewModel model = CreateViewModel();
            model.Enabled = true;
            var runtime = new StubOpenVrRuntime();
            using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);

            var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
            var vrInput = new VrControllerInputService(GlobalInputSettings.Default with { Bindings = bindings });
            vrInput.ActionTriggered += (_, args) =>
            {
                if (args.Action == GlobalInputAction.ToggleVrOverlayInteraction)
                {
                    coordinator.ToggleInteraction();
                }
            };

            // Attached without VR bindings: native VR shortcut polling stays off until capture or VR binding is active.
            coordinator.SetVrControllerInput(vrInput);
            Assert.False(runtime.VrShortcutsEnabled);

            object captureOwner = new();
            List<ControllerInputChange> captured = [];
            ShortcutCaptureSession.Begin(captureOwner, captured.Add);
            try
            {
                coordinator.PollInteractionEvents();
                Assert.True(runtime.VrShortcutsEnabled);

                runtime.ControllerButtonEvents.Enqueue(
                    new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true)
                );
                runtime.ControllerButtonEvents.Enqueue(
                    new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false)
                );
                coordinator.PollInteractionEvents();
                Assert.Equal(2, captured.Count);
                Assert.False(coordinator.IsInteractionEnabled);
            }
            finally
            {
                ShortcutCaptureSession.End(captureOwner);
            }

            // Bind VrLX to ToggleVrOverlayInteraction -> toggles ON while interaction was OFF, then OFF while ON.
            bindings[GlobalInputAction.ToggleVrOverlayInteraction] = "VrLX";
            vrInput.Update(GlobalInputSettings.Default with { Bindings = bindings });
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true)
            );
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false)
            );
            coordinator.PollInteractionEvents();
            Assert.True(coordinator.IsInteractionEnabled);

            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true)
            );
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false)
            );
            coordinator.PollInteractionEvents();
            Assert.False(coordinator.IsInteractionEnabled);

            // Detaching service clears polling cleanly.
            coordinator.SetVrControllerInput(null);
            Assert.False(runtime.VrShortcutsEnabled);
        }
        finally
        {
            ShortcutCaptureSession.ResetForTesting();
        }
    }

    [AvaloniaFact]
    public void CoordinatorClearsHeldVrStateWhenShortcutPollingStopsAndForwardsSessionLossToCapture()
    {
        ShortcutCaptureSession.ResetForTesting();
        try
        {
            VrOverlayViewModel model = CreateViewModel();
            model.Enabled = true;
            var runtime = new StubOpenVrRuntime();
            using var coordinator = new VrOverlayCoordinator(model, new OverlayWindowRegistry(), runtime);

            var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
            bindings[GlobalInputAction.ResetVr] = "VrLGrip VrLX";
            var vrInput = new VrControllerInputService(GlobalInputSettings.Default with { Bindings = bindings });
            List<GlobalInputActionTriggeredEventArgs> triggered = [];
            vrInput.ActionTriggered += (_, args) => triggered.Add(args);
            coordinator.SetVrControllerInput(vrInput);
            Assert.True(runtime.VrShortcutsEnabled);

            // Hold VrLGrip, remove the VR binding so polling stops, then re-add the binding and tap VrLX alone.
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLGrip, IsPressed: true)
            );
            coordinator.PollInteractionEvents();

            bindings[GlobalInputAction.ResetVr] = string.Empty;
            vrInput.Update(GlobalInputSettings.Default with { Bindings = bindings });
            coordinator.PollInteractionEvents();
            Assert.False(runtime.VrShortcutsEnabled);

            bindings[GlobalInputAction.ResetVr] = "VrLGrip VrLX";
            vrInput.Update(GlobalInputSettings.Default with { Bindings = bindings });
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true)
            );
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false)
            );
            coordinator.PollInteractionEvents();
            Assert.Empty(triggered);

            // Also verify UpdateVrShortcutsPollingState (triggered via ToggleInteraction) resets held state on disable.
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLGrip, IsPressed: true)
            );
            coordinator.PollInteractionEvents();
            bindings[GlobalInputAction.ResetVr] = string.Empty;
            vrInput.Update(GlobalInputSettings.Default with { Bindings = bindings });
            Assert.True(coordinator.ToggleInteraction());
            Assert.False(runtime.VrShortcutsEnabled);
            bindings[GlobalInputAction.ResetVr] = "VrLGrip VrLX";
            vrInput.Update(GlobalInputSettings.Default with { Bindings = bindings });
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true)
            );
            runtime.ControllerButtonEvents.Enqueue(
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false)
            );
            coordinator.PollInteractionEvents();
            Assert.Empty(triggered);

            // Losing the VR session mid-capture forwards a reset to the active ShortcutCaptureBox so held tokens clear.
            var captureBox = new SrvSurvey.Desktop.Controls.ShortcutCaptureBox { Chord = "ALT X" };
            captureBox.BeginCapture();
            try
            {
                runtime.ControllerButtonEvents.Enqueue(
                    new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true)
                );
                coordinator.PollInteractionEvents();
                Assert.Equal("VrLX", captureBox.Text);

                runtime.SimulateSessionLostOnNextProbe = true;
                model.RefreshConnectionCommand.Execute(null);
                Assert.True(captureBox.IsCapturing);
                Assert.NotEqual("VrLX", captureBox.Text);

                // Reconnect and capture VrRA -> commits only VrRA, not VrLX VrRA.
                model.RefreshConnectionCommand.Execute(null);
                runtime.ControllerButtonEvents.Enqueue(
                    new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: true)
                );
                runtime.ControllerButtonEvents.Enqueue(
                    new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: false)
                );
                coordinator.PollInteractionEvents();
                Assert.False(captureBox.IsCapturing);
                Assert.Equal("VrRA", captureBox.Chord);
            }
            finally
            {
                captureBox.CancelCapture();
            }
        }
        finally
        {
            ShortcutCaptureSession.ResetForTesting();
        }
    }
}
