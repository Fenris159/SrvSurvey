using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class PriorScansOverlayViewModelTests : IDisposable
{
    private const string Species = "$Codex_Ent_Aleoids_01_Name;";
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-PriorScansOverlay-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public async Task LoadsCurrentSystemOnceAndRecalculatesSurfaceNavigation()
    {
        SystemSurveyViewModel survey = CreateSurvey();
        var client = new StubClient(new CanonnSystemPoiResult("Test", [Signal("1", 0, 0.01), Signal("2", 0, 0.02)]));
        using PriorScansOverlayViewModel viewModel = CreateViewModel(survey, client);

        await viewModel.RefreshAsync();

        Assert.True(viewModel.ShouldShow);
        Assert.Equal("Test 1", viewModel.BodyName);
        Assert.Equal("HEADING 090°", viewModel.HeadingText);
        PriorScanSpeciesViewModel species = Assert.Single(viewModel.Species);
        Assert.Equal("Aleoida Arcus - Green", species.DisplayName);
        Assert.True(species.HasTooSteepApproach);
        Assert.StartsWith("-", species.ApproachText);
        PriorScanTargetViewModel target = Assert.Single(species.Targets);
        Assert.Equal(0, target.RelativeBearingDegrees, 6);
        Assert.Equal("175 m", target.DistanceText);
        Assert.Single(viewModel.RadarTargets);
        Assert.Equal(1, client.CallCount);
        Assert.Equal("CMDR Test", client.CommanderName);

        survey.ApplyUpdate([], SurfaceStatus(heading: 0));
        await viewModel.RefreshAsync();

        Assert.Equal(1, client.CallCount);
        Assert.Equal(90, Assert.Single(Assert.Single(viewModel.Species).Targets).RelativeBearingDegrees, 6);
    }

    [Fact]
    public async Task StatusOnlyUpdatesRecalculateHeadingWithoutReloadingCanonn()
    {
        SystemSurveyViewModel survey = CreateSurvey();
        var client = new StubClient(new CanonnSystemPoiResult("Test", [Signal("1", 0, 0.01)]));
        using PriorScansOverlayViewModel viewModel = CreateViewModel(survey, client);
        await viewModel.RefreshAsync();
        Assert.Equal(1, client.CallCount);
        Assert.Equal(0, Assert.Single(Assert.Single(viewModel.Species).Targets).RelativeBearingDegrees, 6);

        survey.ApplyUpdate([], SurfaceStatus(heading: 180));
        await viewModel.RefreshAsync();

        Assert.Equal(1, client.CallCount);
        // Target lies east (bearing 90°); heading 180° → relative bearing 270°.
        Assert.Equal(270, Assert.Single(Assert.Single(viewModel.Species).Targets).RelativeBearingDegrees, 6);
        Assert.Equal("HEADING 180°", viewModel.HeadingText);
    }

    [Fact]
    public async Task LandingGearPreferenceSuppressesFlightButNotSupercruise()
    {
        SystemSurveyViewModel survey = CreateSurvey();
        var client = new StubClient(new CanonnSystemPoiResult("Test", [Signal("1", 0, 0.01)]));
        using PriorScansOverlayViewModel viewModel = CreateViewModel(survey, client);
        await viewModel.RefreshAsync();
        Assert.True(viewModel.ShouldShow);

        survey.AutoHideSurfaceRadarWithoutLandingGear = true;
        survey.ApplyUpdate([], ShipStatus(landingGearDown: false));
        Assert.False(viewModel.ShouldShow);

        survey.ApplyUpdate([], ShipStatus(landingGearDown: true));
        Assert.True(viewModel.ShouldShow);

        survey.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InMainShip | StatusFlags.Supercruise,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            }
        );
        Assert.True(viewModel.ShouldShow);
    }

    [Fact]
    public async Task PreferencesFilterRowsAndControlRadarPresentation()
    {
        SystemSurveyViewModel survey = CreateSurvey();
        var client = new StubClient(new CanonnSystemPoiResult("Test", [Signal("1", 0, 0.01)]));
        using PriorScansOverlayViewModel viewModel = CreateViewModel(survey, client);

        await viewModel.RefreshAsync();
        Assert.True(viewModel.ShouldShow);
        Assert.True(viewModel.UseSmallRadarCircles);

        survey.SkipPriorScansLowValue = true;
        survey.PriorScanMinimumValue = 8_000_000;
        Assert.Empty(viewModel.Species);
        Assert.False(viewModel.ShouldShow);

        survey.SkipPriorScansLowValue = false;
        survey.ShowCanonnSignalsOnRadar = false;
        survey.UseSmallCanonnRadarCircles = false;
        Assert.Single(viewModel.Species);
        Assert.False(viewModel.ShouldShow);
        Assert.False(viewModel.UseSmallRadarCircles);
    }

    [Fact]
    public async Task NetworkFailureIsContainedAndReported()
    {
        SystemSurveyViewModel survey = CreateSurvey();
        var client = new StubClient(new HttpRequestException("offline"));
        using PriorScansOverlayViewModel viewModel = CreateViewModel(survey, client);

        await viewModel.RefreshAsync();
        await viewModel.RefreshAsync();

        Assert.False(viewModel.ShouldShow);
        Assert.Empty(viewModel.Species);
        Assert.Contains("offline", viewModel.StatusText);
        Assert.Equal(1, client.CallCount);
    }

    [Fact]
    public async Task HideOwnSignalsIncludesHistoricalNonDeathSamples()
    {
        SystemSurveyViewModel survey = CreateSurvey();
        survey.HideOwnCanonnSignals = true;
        var client = new StubClient(new CanonnSystemPoiResult("Test", [Signal("1", 0, 0.01)]));
        var currentSurface = new SystemSurfaceBodySnapshot(
            1,
            "Test 1",
            1_000_000,
            null,
            new Dictionary<string, IReadOnlyList<SurfaceCoordinate>>(),
            [
                new SurfaceBioScan(
                    new SurfaceCoordinate(0, 0.01),
                    150,
                    "$Codex_Ent_Aleoids_Genus_Name;",
                    Species,
                    "Abandoned",
                    2310101,
                    "Test 1"
                ),
            ]
        );
        using PriorScansOverlayViewModel viewModel = CreateViewModel(survey, client, () => currentSurface);

        await viewModel.RefreshAsync();

        Assert.Empty(viewModel.Species);
        Assert.False(viewModel.ShouldShow);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private SystemSurveyViewModel CreateSurvey()
    {
        var survey = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"))
        );
        survey.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"PlanetClass":"Rocky body","Radius":1000000}"""
                ),
            ],
            SurfaceStatus(heading: 90)
        );
        return survey;
    }

    private static PriorScansOverlayViewModel CreateViewModel(
        SystemSurveyViewModel survey,
        ICanonnSystemPoiClient client,
        Func<SystemSurfaceBodySnapshot?>? currentSurfaceProvider = null
    )
    {
        return new PriorScansOverlayViewModel(
            survey,
            client,
            new ExobiologyReferenceCatalog([
                new ExobiologyReference(
                    2310101,
                    "$Codex_Ent_Aleoids_01_B_Name;",
                    Species,
                    "Aleoida Arcus - Green",
                    7_252_500,
                    HudCategory: "Biology"
                ),
            ]),
            () => "CMDR Test",
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.Windows),
            currentSurfaceProvider
        );
    }

    private static EliteStatus SurfaceStatus(int heading)
    {
        return new EliteStatus
        {
            Flags = StatusFlags.HasLatLong | StatusFlags.InSrv,
            BodyName = "Test 1",
            PlanetRadius = 1_000_000,
            Heading = heading,
            Altitude = 1_000,
        };
    }

    private static EliteStatus ShipStatus(bool landingGearDown)
    {
        return new EliteStatus
        {
            Flags =
                StatusFlags.HasLatLong
                | StatusFlags.InMainShip
                | (landingGearDown ? StatusFlags.LandingGearDown : StatusFlags.None),
            BodyName = "Test 1",
            PlanetRadius = 1_000_000,
        };
    }

    private static CanonnSurfaceBiologySignal Signal(string body, double latitude, double longitude)
    {
        return new CanonnSurfaceBiologySignal(
            body,
            "Aleoida Arcus - Green",
            2310101,
            new SurfaceCoordinate(latitude, longitude),
            false
        );
    }

    private static JournalEventEnvelope Parse(string json)
    {
        bool success = JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? journalEvent, out string? error);
        Assert.True(success, error);
        return Assert.IsType<JournalEventEnvelope>(journalEvent);
    }

    private sealed class StubClient : ICanonnSystemPoiClient
    {
        private readonly CanonnSystemPoiResult? result;
        private readonly Exception? exception;

        public StubClient(CanonnSystemPoiResult result)
        {
            this.result = result;
        }

        public StubClient(Exception exception)
        {
            this.exception = exception;
        }

        public int CallCount { get; private set; }

        public string? CommanderName { get; private set; }

        public Task<CanonnSystemPoiResult> GetAsync(
            string systemName,
            string commanderName,
            CancellationToken cancellationToken = default
        )
        {
            CallCount++;
            CommanderName = commanderName;
            return exception is null ? Task.FromResult(result!) : Task.FromException<CanonnSystemPoiResult>(exception);
        }
    }

    /// <summary>Unchanged surface telemetry keeps the nested species rows and radar collections alive.</summary>
    [Fact]
    public async Task OverlayRefreshRetainsUnchangedPriorScanRows()
    {
        SystemSurveyViewModel survey = CreateSurvey();
        var client = new StubClient(new CanonnSystemPoiResult("Test", [Signal("1", 0, 0.01)]));
        using PriorScansOverlayViewModel model = CreateViewModel(survey, client);
        await model.RefreshAsync();
        IReadOnlyList<PriorScanSpeciesViewModel> species = model.Species;
        IReadOnlyList<PriorScanRadarTargetViewModel> radar = model.RadarTargets;
        IReadOnlyList<PriorScanSurfaceMarkerViewModel> surface = model.SurfaceMarkers;
        Assert.NotEmpty(species);
        survey.ApplyUpdate([], SurfaceStatus(heading: 90));
        await model.RefreshAsync();
        Assert.Same(species, model.Species);
        Assert.Same(radar, model.RadarTargets);
        Assert.Same(surface, model.SurfaceMarkers);
    }
}
