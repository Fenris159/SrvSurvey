using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class SurfaceMiningResourcePresentationTests
{
    [AvaloniaTheory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(21)]
    public void ResourcesFillTwoColumnsAndKeepOverflowAccessible(int count)
    {
        SurfaceMiningOverlayViewModel viewModel = OverlayEditorPreviewFactories.CreateSurfaceMining();
        using SurfaceMiningViewModel mining = viewModel.SurfaceMining;
        mining.Detection.Enabled = true;
        SurfaceRadarMarkerViewModel[] examples = mining.Resources.Select(resource => resource.Marker).ToArray();
        mining.InstallEditorPreview(
            mining.RadarMarkers.Where(marker => marker.Kind == SurfaceRadarMarkerKind.MiningRig).ToArray(),
            Enumerable.Range(0, count).Select(index => examples[index % examples.Length]).ToArray()
        );
        var service = new RavenThemeService(
            Assert.IsType<Application>(Application.Current, exactMatch: false),
            new ThemePreferenceStore(
                Path.Combine(Path.GetTempPath(), $"SrvSurvey-mining-theme-{Guid.NewGuid():N}.json")
            )
        );
        Assert.True(OverlayThemePresetCatalog.TryGet("Monochrome Companion", out OverlayThemePreset? preset));
        service.ApplyOverlayTheme(new LegacyOverlayTheme(preset.Colors, true, null));
        var window = new SurfaceMiningOverlayWindow(viewModel);
        try
        {
            OverlayThemeResources.Apply(window);
            window.Show();
            using WriteableBitmap? frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Border[] cells = window
                .GetVisualDescendants()
                .OfType<Border>()
                .Where(border => border.Classes.Contains("resource"))
                .ToArray();
            Assert.Equal(count, cells.Length);
            Point first = cells[0].TranslatePoint(default, window)!.Value;
            Point second = cells[1].TranslatePoint(default, window)!.Value;
            Point third = cells[2].TranslatePoint(default, window)!.Value;
            Assert.Equal(first.Y, second.Y);
            Assert.True(second.X > first.X);
            Assert.Equal(first.X, third.X);
            Assert.True(third.Y > first.Y);
            Assert.Equal(cells[0].Bounds.Width, cells[1].Bounds.Width);
            DirectionalChevronControl[] chevrons = cells
                .Select(cell =>
                    Assert.Single(
                        cell.GetVisualDescendants().OfType<SrvSurvey.Desktop.Controls.DirectionalChevronControl>()
                    )
                )
                .ToArray();
            Assert.True(chevrons[0].IsFar);
            Assert.False(chevrons[1].IsFar);
            Assert.NotEqual(chevrons[0].Stroke, chevrons[1].Stroke);
            ScrollViewer scroll = Assert.Single(window.GetVisualDescendants().OfType<ScrollViewer>());
            if (count == 21)
            {
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            }
            TextBlock cargo = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == mining.CargoText
            );
            TextBlock status = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == mining.Detection.SlotsText
            );
            IEnumerable<Border> rigs = window
                .GetVisualDescendants()
                .OfType<Border>()
                .Where(border => border.Classes.Contains("rig"));
            Assert.All(
                rigs,
                rig =>
                    Assert.True(
                        rig.TranslatePoint(default, window)!.Value.Y + rig.Bounds.Height
                            <= status.TranslatePoint(default, window)!.Value.Y
                    )
            );
            Assert.True(status.TranslatePoint(default, window)!.Value.Y + status.Bounds.Height <= first.Y);
            ProgressBar[] progressBars = window.GetVisualDescendants().OfType<ProgressBar>().ToArray();
            Assert.Equal(2, progressBars.Length);
            ProgressBar rhinoProgress = Assert.Single(progressBars, bar => bar.Name == "RhinoCargoProgressBar");
            ProgressBar shipProgress = Assert.Single(progressBars, bar => bar.Name == "ShipCargoProgressBar");
            StackPanel shipTracker = Assert.Single(
                window.GetVisualDescendants().OfType<StackPanel>(),
                panel => panel.Name == "ShipCargoTracker"
            );
            TextBlock shipCargo = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Name == "ShipCargoTextBlock"
            );
            Assert.True(shipTracker.IsVisible);
            Assert.Equal(mining.ShipCargoText, shipCargo.Text);
            Assert.Equal(mining.ShipCargoProgressMaximum, shipProgress.Maximum);
            Assert.Equal(mining.ShipCargoProgressValue, shipProgress.Value);
            Assert.True(
                cargo.TranslatePoint(default, window)!.Value.Y + cargo.Bounds.Height
                    <= rhinoProgress.TranslatePoint(default, window)!.Value.Y
            );
            Assert.True(
                rhinoProgress.TranslatePoint(default, window)!.Value.Y + rhinoProgress.Bounds.Height
                    <= shipCargo.TranslatePoint(default, window)!.Value.Y
            );
            Assert.True(
                shipCargo.TranslatePoint(default, window)!.Value.Y + shipCargo.Bounds.Height
                    <= shipProgress.TranslatePoint(default, window)!.Value.Y
            );
            Assert.True(
                shipProgress.TranslatePoint(default, window)!.Value.Y + shipProgress.Bounds.Height
                    <= window.Bounds.Height
            );
            string? output = Environment.GetEnvironmentVariable("SRVSURVEY_OVERLAY_RENDER_OUTPUT");
            if (!string.IsNullOrWhiteSpace(output))
            {
                Directory.CreateDirectory(output);
                using FileStream stream = File.Create(Path.Combine(output, $"mining-resources-{count}.png"));
                frame.Save(stream, PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            window.Close();
            service.ApplyOverlayTheme(LegacyOverlayThemeStore.CreateDefault());
        }
    }

    [AvaloniaFact]
    public async Task ShipCargoTrackerStaysHiddenWithoutShipCapacityAndAppearsWhenTracking()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"SrvSurvey-mining-ship-cargo-{Guid.NewGuid():N}");
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(directory));
        var scanState = new SystemScanState();
        scanState.Apply(ParseEvent("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""));
        scanState.Apply(
            ParseEvent(
                """{"event":"Scan","StarSystem":"Test","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Radius":1000000,"PlanetClass":"Rocky body"}"""
            )
        );
        SystemScanSnapshot snapshot = scanState.CreateSnapshot();
        var session = new SurfaceSurveySessionContext("F123", "Test", "Test", 42, null);
        var rhinoStatus = new EliteStatus
        {
            Flags = StatusFlags.InSrv | StatusFlags.HasLatLong,
            BodyName = "Test 1",
            PlanetRadius = 1_000_000,
        };
        await mining.ApplyUpdateAsync(session, snapshot, rhinoStatus, "mev_rhino");

        var window = new SurfaceMiningOverlayWindow(
            new SurfaceMiningOverlayViewModel(mining, OverlayPlatformCapabilities.DetectCurrent())
        );
        try
        {
            OverlayThemeResources.Apply(window);
            window.Show();
            Assert.NotNull(window.CaptureRenderedFrame());

            StackPanel shipTracker = Assert.Single(
                window.GetVisualDescendants().OfType<StackPanel>(),
                panel => panel.Name == "ShipCargoTracker"
            );
            ProgressBar rhinoProgress = Assert.Single(
                window.GetVisualDescendants().OfType<ProgressBar>(),
                bar => bar.Name == "RhinoCargoProgressBar"
            );
            ProgressBar shipProgress = Assert.Single(
                window.GetVisualDescendants().OfType<ProgressBar>(),
                bar => bar.Name == "ShipCargoProgressBar"
            );
            TextBlock shipCargo = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Name == "ShipCargoTextBlock"
            );

            Assert.False(mining.HasShipCargoTracker);
            Assert.False(shipTracker.IsVisible);
            Assert.False(shipProgress.IsEffectivelyVisible);
            Assert.True(rhinoProgress.IsEffectivelyVisible);

            await mining.ApplyUpdateAsync(
                new SurfaceMiningApplyUpdateRequest
                {
                    Session = session,
                    Snapshot = snapshot,
                    CurrentStatus = rhinoStatus,
                    SrvType = "mev_rhino",
                    JournalEvents =
                    [
                        ParseEvent("""{"event":"Loadout","CargoCapacity":512}"""),
                        ParseEvent("""{"event":"Cargo","Vessel":"Ship","Count":20}"""),
                        ParseEvent("""{"event":"LaunchSRV","SRVType":"mev_rhino"}"""),
                        ParseEvent(
                            """{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":24,"Direction":"toship"}]}"""
                        ),
                    ],
                }
            );
            Assert.NotNull(window.CaptureRenderedFrame());

            Assert.True(mining.HasShipCargoTracker);
            Assert.True(shipTracker.IsVisible);
            Assert.True(shipProgress.IsEffectivelyVisible);
            Assert.Equal("Ship cargo: 44 of 512", shipCargo.Text);
            Assert.Equal(512, shipProgress.Maximum);
            Assert.Equal(44, shipProgress.Value);
            Assert.True(
                rhinoProgress.TranslatePoint(default, window)!.Value.Y + rhinoProgress.Bounds.Height
                    <= shipCargo.TranslatePoint(default, window)!.Value.Y
            );
            Assert.True(
                shipProgress.TranslatePoint(default, window)!.Value.Y + shipProgress.Bounds.Height
                    <= window.Bounds.Height
            );
        }
        finally
        {
            window.Close();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static JournalEventEnvelope ParseEvent(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? envelope, out _));
        return envelope!;
    }
}
