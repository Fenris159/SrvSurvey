using System.Collections;
using Avalonia.Media;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class SystemSurveyViewModelTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-SystemSurveyViewModel-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void EmptyBiologyStateProvidesAStableNonNullBindingTarget()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();

        Assert.False(viewModel.HasBiologySurvey);
        Assert.Same(BiologySurveyViewModel.Empty, viewModel.BiologySurveyDisplay);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DssGroupsOutstandingRingsUnderTheirBodyUntilItsWorkIsComplete(bool bodyMappedFirst)
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.HighlightDssCandidates = false;
        viewModel.SkipRingsForDss = false;
        viewModel.ApplyUpdate([Parse(RingedBodyScan)], new EliteStatus());
        if (bodyMappedFirst)
        {
            viewModel.ApplyUpdate([DssComplete("Test 1", 1)], null);
        }

        SurveyBodyReferenceViewModel body = Assert.Single(viewModel.DssBodies);
        Assert.Equal("1", body.Name);
        Assert.Equal((true, true, true), (body.HasUnscannedRingA, body.HasUnscannedRingB, body.HasUnscannedRingC));

        viewModel.ApplyUpdate([DssComplete("Test 1 A Ring", 2)], null);
        body = Assert.Single(viewModel.DssBodies);
        Assert.Equal((false, true, true), (body.HasUnscannedRingA, body.HasUnscannedRingB, body.HasUnscannedRingC));

        viewModel.SkipRingsForDss = true;
        Assert.Equal(bodyMappedFirst ? 0 : 1, viewModel.DssBodies.Count);
        if (!bodyMappedFirst)
        {
            body = Assert.Single(viewModel.DssBodies);
            Assert.Equal(
                (false, false, false),
                (body.HasUnscannedRingA, body.HasUnscannedRingB, body.HasUnscannedRingC)
            );
        }

        viewModel.SkipRingsForDss = false;
        body = Assert.Single(viewModel.DssBodies);
        Assert.Equal((false, true, true), (body.HasUnscannedRingA, body.HasUnscannedRingB, body.HasUnscannedRingC));
        viewModel.ApplyUpdate([DssComplete("Test 1 B Ring", 3), DssComplete("Test 1 C Ring", 4)], null);
        Assert.Equal(bodyMappedFirst ? 0 : 1, viewModel.DssBodies.Count);
        if (!bodyMappedFirst)
        {
            body = Assert.Single(viewModel.DssBodies);
            Assert.Equal(
                (false, false, false),
                (body.HasUnscannedRingA, body.HasUnscannedRingB, body.HasUnscannedRingC)
            );
            viewModel.ApplyUpdate([DssComplete("Test 1", 1)], null);
        }

        Assert.Empty(viewModel.DssBodies);
    }

    private static JournalEventEnvelope DssComplete(string name, int id) =>
        Parse($$"""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"{{name}}","BodyID":{{id}}}""");

    private const string RingedBodyScan = """
        {"event":"Scan","ScanType":"Detailed","SystemAddress":42,"StarSystem":"Test",
         "BodyName":"Test 1","BodyID":1,"PlanetClass":"Rocky body","Landable":true,
         "Rings":[{"Name":"Test 1 A Ring","RingClass":"eRingClass_Rocky","InnerRad":100,"OuterRad":200},
                  {"Name":"Test 1 B Ring","RingClass":"eRingClass_Icy","InnerRad":300,"OuterRad":400},
                  {"Name":"Test 1 C Ring","RingClass":"eRingClass_Icy","InnerRad":500,"OuterRad":600}]}
        """;

    [Fact]
    public void EmptyBodyInformationProvidesAStableNonNullBindingTarget()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();

        Assert.False(viewModel.HasBodyInformation);
        Assert.Null(viewModel.BodyInformation);
        Assert.Same(BodyInformationViewModel.Empty, viewModel.BodyInformationDisplay);
    }

    [Fact]
    public void UseBioSignalRadiusInvertsSmallCanonnRadarCircles()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        Assert.True(viewModel.UseSmallCanonnRadarCircles);
        Assert.False(viewModel.UseBioSignalRadius);

        viewModel.UseBioSignalRadius = true;

        Assert.True(viewModel.UseBioSignalRadius);
        Assert.False(viewModel.UseSmallCanonnRadarCircles);

        viewModel.UseSmallCanonnRadarCircles = true;

        Assert.True(viewModel.UseSmallCanonnRadarCircles);
        Assert.False(viewModel.UseBioSignalRadius);

        // Setting the inverted option to false is a no-op until the small-circle
        // preference is enabled again through its own setter.
        viewModel.UseBioSignalRadius = false;
        Assert.False(viewModel.UseBioSignalRadius);
        Assert.True(viewModel.UseSmallCanonnRadarCircles);
    }

    [Fact]
    public void IdenticalEmptyUpdateRetainsPresentationAndDoesNotNotify()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        ExobiologySnapshot exobiology = ExobiologySnapshot.Empty with { ScannedBioEntryIds = ["bio-entry"] };
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}""")],
            new EliteStatus(),
            exobiology
        );
        IReadOnlyList<FssBodyRowViewModel> fssBodies = viewModel.FssBodies;
        IReadOnlyList<SurveyBodyReferenceViewModel> dssBodies = viewModel.DssBodies;
        IReadOnlyList<SurveyBodyReferenceViewModel> biologicalBodies = viewModel.BiologicalBodies;
        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => notifications.Add(eventArgs.PropertyName);

        viewModel.ApplyUpdate([], null, exobiology with { ScannedBioEntryIds = ["bio-entry"] });

        Assert.Same(fssBodies, viewModel.FssBodies);
        Assert.Same(dssBodies, viewModel.DssBodies);
        Assert.Same(biologicalBodies, viewModel.BiologicalBodies);
        Assert.Empty(notifications);
    }

    [Fact]
    public void ApplyUpdateRaisesStatusAfterSnapshotIsConsistent()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}""")],
            new EliteStatus { BodyName = "Test 1", Flags = StatusFlags.HasLatLong },
            ExobiologySnapshot.Empty
        );

        long? statusSeenAddress = null;
        long? exoSeenAddress = null;
        viewModel.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(SystemSurveyViewModel.CurrentStatus))
            {
                statusSeenAddress = viewModel.Snapshot.SystemAddress;
            }

            if (eventArgs.PropertyName == nameof(SystemSurveyViewModel.CurrentExobiology))
            {
                exoSeenAddress = viewModel.Snapshot.SystemAddress;
            }
        };

        viewModel.ApplyUpdate(
            [Parse("""{"event":"FSDJump","StarSystem":"Next","SystemAddress":99}""")],
            new EliteStatus { BodyName = "Next 1", Flags = StatusFlags.HasLatLong },
            ExobiologySnapshot.Empty with
            {
                ScannedBioEntryIds = ["entry-1"],
            }
        );

        Assert.Equal(99, statusSeenAddress);
        Assert.Equal(99, exoSeenAddress);
        Assert.Equal(99, viewModel.Snapshot.SystemAddress);
        Assert.Equal("Next 1", viewModel.CurrentStatus?.BodyName);
        Assert.Equal(["entry-1"], viewModel.CurrentExobiology.ScannedBioEntryIds);
    }

    [Fact]
    public void PriorScanEligibilityUsesLegacySurfaceModesAndPreferences()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}""")],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InSrv,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            }
        );

        Assert.True(viewModel.ShouldLoadPriorScans);

        viewModel.SetRepeatVisitBiologySuppression(true);
        Assert.True(viewModel.AreBiologyOverlaysSuppressedForRepeatVisit);
        Assert.False(viewModel.ShouldLoadPriorScans);
        viewModel.AutoHideBioPlotOnRepeat = false;
        Assert.False(viewModel.AreBiologyOverlaysSuppressedForRepeatVisit);
        Assert.True(viewModel.ShouldLoadPriorScans);

        viewModel.UseExternalData = false;
        Assert.False(viewModel.ShouldLoadPriorScans);
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = false;
        Assert.False(viewModel.ShouldLoadPriorScans);
        viewModel.AutoShowPriorScans = true;

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InMainShip,
                GuiFocus = GuiFocus.CommsPanel,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            }
        );
        Assert.True(viewModel.ShouldLoadPriorScans);

        viewModel.AutoHideSurfaceRadarWithoutLandingGear = true;
        Assert.False(viewModel.ShouldLoadPriorScans);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InMainShip | StatusFlags.LandingGearDown,
                GuiFocus = GuiFocus.CommsPanel,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            }
        );
        Assert.True(viewModel.ShouldLoadPriorScans);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InSrv,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            },
            null,
            EliteSrvTypes.Nomad
        );
        Assert.False(viewModel.ShouldLoadPriorScans);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InSrv | StatusFlags.LandingGearDown,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            },
            null,
            EliteSrvTypes.Nomad
        );
        Assert.True(viewModel.ShouldLoadPriorScans);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InSrv,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            },
            null,
            "testbuggy"
        );
        Assert.True(viewModel.ShouldLoadPriorScans);

        viewModel.AutoHideSurfaceRadarWithoutLandingGear = false;
        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.Supercruise,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            }
        );
        Assert.True(viewModel.ShouldLoadPriorScans);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.Docked,
                BodyName = "Test 1",
                PlanetRadius = 1_000_000,
            }
        );
        Assert.False(viewModel.ShouldLoadPriorScans);
    }

    [Fact]
    public void FssOverlayUsesLegacyModesAndForcedToggleSemantics()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}""")],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        Assert.True(viewModel.ShouldShowFssInfo);
        Assert.True(viewModel.ToggleFssInfoVisibility());
        Assert.False(viewModel.ShouldShowFssInfo);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.NoFocus });
        Assert.False(viewModel.ShouldShowFssInfo);
        Assert.True(viewModel.ToggleFssInfoVisibility());
        Assert.True(viewModel.ShouldShowFssInfo);
        Assert.True(viewModel.IsFssInfoForced);

        viewModel.ApplyUpdate([Parse("""{"event":"StartJump","JumpType":"Hyperspace"}""")], null);
        Assert.False(viewModel.ShouldShowFssInfo);

        viewModel.ApplyUpdate([Parse("""{"event":"Died"}""")], null);
        Assert.True(viewModel.ShouldShowFssInfo);

        viewModel.ApplyUpdate(
            [Parse("""{"event":"Music","MusicTrack":"GalaxyMap"}""")],
            new EliteStatus { Flags = StatusFlags.InMainShip }
        );
        Assert.True(viewModel.ShouldShowFssInfo);
    }

    [Fact]
    public void SystemStatusRequiresHonkAndSupportedFlightMode()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        var supercruise = new EliteStatus { Flags = StatusFlags.Supercruise | StatusFlags.InMainShip };
        viewModel.ApplyUpdate([Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}""")], supercruise);
        Assert.False(viewModel.ShouldShowSystemStatus);

        viewModel.UpdateCanonnSystemPoi(new CanonnSystemPoiResult("Test", []));
        Assert.True(viewModel.ShouldShowSystemStatus);

        viewModel.ApplyUpdate([Parse("""{"event":"FSSDiscoveryScan","SystemAddress":42,"BodyCount":3}""")], null);
        Assert.True(viewModel.ShouldShowSystemStatus);
        Assert.Equal("FSS 0% complete", viewModel.SystemStatusText);

        viewModel.ApplyUpdate([], new EliteStatus { Flags2 = StatusFlags2.InTaxi });
        Assert.False(viewModel.ShouldShowSystemStatus);
    }

    [Theory]
    [InlineData("testbuggy", false)]
    [InlineData("combat_multicrew_srv_01", false)]
    [InlineData("mev_rhino", false)]
    [InlineData("lander01", true)]
    public void FlightWarningExcludesGroundVehiclesButRetainsNomad(string srvType, bool expected)
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""), Parse(BodyInformationScan)],
            new EliteStatus { Flags = StatusFlags.InSrv | StatusFlags.HasLatLong, BodyName = "Test 1" },
            nextActiveSrvType: srvType
        );
        Assert.Equal(expected, viewModel.ShouldShowFlightWarning);
    }

    [Fact]
    public void FlightWarningMatchesLegacyGravityBodyAndModeRules()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""), Parse(BodyInformationScan)],
            new EliteStatus { Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong, BodyName = "Test 1" }
        );

        Assert.True(viewModel.ShouldShowFlightWarning);
        Assert.Equal("WARNING: SURFACE GRAVITY 1.20 g", viewModel.FlightWarningText);

        viewModel.AutoShowFlightWarnings = false;
        Assert.False(viewModel.ShouldShowFlightWarning);
        viewModel.AutoShowFlightWarnings = true;
        viewModel.HighGravityWarningLevel = 2;
        Assert.False(viewModel.ShouldShowFlightWarning);

        viewModel.HighGravityWarningLevel = 1;
        viewModel.ApplyUpdate(
            [],
            new EliteStatus { Flags = StatusFlags.InMainShip | StatusFlags.Supercruise, BodyName = "Test 1" }
        );
        Assert.False(viewModel.ShouldShowFlightWarning);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus { Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet, BodyName = "Test 1" }
        );
        Assert.False(viewModel.ShouldShowFlightWarning);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.InSrv,
                BodyName = "Test 1",
                GuiFocus = GuiFocus.RolePanel,
            }
        );
        Assert.False(viewModel.ShouldShowFlightWarning);
    }

    [Fact]
    public void FlightWarningDoesNotUsePostDssRetainedBody()
    {
        var now = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "flight-warning-dss-settings.json")),
            utcNow: () => now
        );
        var supercruiseStatus = new EliteStatus
        {
            Flags = StatusFlags.InMainShip | StatusFlags.Supercruise,
            Destination = new StatusDestination
            {
                System = 42,
                Body = 1,
                Name = "Test 1",
            },
        };

        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"timestamp":"2026-08-13T12:00:00Z","event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""
                ),
            ],
            supercruiseStatus
        );

        Assert.True(viewModel.IsWithinPostDssBiologyWindow);
        Assert.False(viewModel.ShouldShowFlightWarning);

        viewModel.ApplyUpdate(
            [],
            supercruiseStatus with
            {
                Flags = StatusFlags.InMainShip | StatusFlags.Supercruise | StatusFlags.HasLatLong,
                BodyName = "Test 1",
            }
        );

        Assert.True(viewModel.ShouldShowFlightWarning);
    }

    [Theory]
    [InlineData(10, 255, 215, 0, "Need more care with vertical thrust", false)]
    [InlineData(20, 255, 165, 0, "Easy to bounce or flip if you tap down-thrust", false)]
    [InlineData(40, 255, 69, 0, "Requires proper technique; hard impacts common", false)]
    [InlineData(80, 220, 20, 60, "Very unforgiving; small mistakes = hull damage or death", true)]
    public void FlightWarningUsesGravitySeverityPresentation(
        double surfaceGravity,
        byte red,
        byte green,
        byte blue,
        string expectedNote,
        bool expectedExtreme
    )
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(
                    $$"""{"event":"Scan","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"PlanetClass":"Rocky body","Landable":true,"SurfaceGravity":{{surfaceGravity}}}"""
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong, BodyName = "Test 1" }
        );

        ISolidColorBrush brush = Assert.IsType<Avalonia.Media.ISolidColorBrush>(
            viewModel.FlightWarningBrush,
            exactMatch: false
        );
        Assert.Equal(Avalonia.Media.Color.FromRgb(red, green, blue), brush.Color);
        Assert.Equal(expectedNote, viewModel.FlightWarningNote);
        Assert.Equal(expectedExtreme, viewModel.IsExtremeFlightWarning);
    }

    [Fact]
    public void PlanetSharingTheStarNameRemainsMappableAndDoesNotInterruptSurveyUpdates()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.HighlightDssCandidates = false;
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Leesti","SystemAddress":42}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Leesti","BodyID":0,"StarType":"K","StellarMass":1}"""
                ),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Leesti","BodyID":1,"PlanetClass":"Earthlike body","MassEM":1}"""
                ),
            ],
            new EliteStatus
            {
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Leesti",
                },
            }
        );

        Assert.Equal([0, 1], viewModel.Snapshot.Bodies.Select(body => body.BodyId));
        Assert.Equal("Leesti", Assert.Single(viewModel.DssBodies).Name);
        Assert.True(Assert.Single(viewModel.DssBodies).IsDestination);

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Leesti 1","BodyID":2,"PlanetClass":"Water world","MassEM":1}"""
                ),
            ],
            new EliteStatus
            {
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 0,
                    Name = "Leesti",
                },
            }
        );

        Assert.Equal(["Leesti", "1"], viewModel.DssBodies.Select(body => body.Name));
        Assert.All(viewModel.DssBodies, body => Assert.False(body.IsDestination));
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    public void KnownBodyAliasesKeepMappedRingsCompleteRegardlessOfBodyOrder(int mappedBodyId, int aliasBodyId)
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.SkipRingsForDss = false;
        viewModel.HighlightDssCandidates = false;
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Leesti","SystemAddress":42}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Leesti 1","BodyID":1,"PlanetClass":"Water world","MassEM":1,"Rings":[{"Name":"Leesti 1 A Ring"},{"Name":"Leesti 1 B Ring"}]}"""
                ),
                Parse(
                    $$"""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Leesti 1 A Ring","BodyID":{{mappedBodyId}}}"""
                ),
                Parse("""{"event":"Scan","SystemAddress":42,"BodyName":"Leesti 1 B Ring","BodyID":4}"""),
            ],
            null
        );
        SystemScanBodySnapshot mappedRing = viewModel.Snapshot.Bodies.Single(body => body.BodyId == mappedBodyId);
        SystemScanSnapshot known = viewModel.Snapshot with
        {
            Bodies = [mappedRing with { BodyId = aliasBodyId, IsDssComplete = false }],
        };

        Assert.True(viewModel.MergeKnownSystemData(known));

        SurveyBodyReferenceViewModel body = Assert.Single(viewModel.DssBodies);
        Assert.Equal("1", body.Name);
        Assert.Equal((false, true, false), (body.HasUnscannedRingA, body.HasUnscannedRingB, body.HasUnscannedRingC));
    }

    [Fact]
    public void DisplayFiltersBodiesAndBuildsDssAndSignalProgress()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse("""{"event":"FSSDiscoveryScan","SystemAddress":42,"BodyCount":3,"NonBodyCount":1}"""),
                Parse(TerraformableScan),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body","MassEM":0.01,"DistanceFromArrivalLS":50,"WasDiscovered":true,"WasMapped":true}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2},{"Type":"$SAA_SignalType_Geological;","Count":1}]}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Analyse","SystemAddress":42,"Body":2,"Genus":"$Genus_A;"}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 3","BodyID":3,"PlanetClass":"Sudarsky class II gas giant","MassEM":10,"WasDiscovered":true,"WasMapped":true}"""
                ),
            ],
            new EliteStatus
            {
                GuiFocus = GuiFocus.Fss,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.Equal(3, viewModel.FssBodies.Count);
        FssBodyRowViewModel terraformable = Assert.Single(viewModel.FssBodies, body => body.Name.Contains('1'));
        Assert.Contains("TERRAFORMABLE", terraformable.Markers);
        Assert.True(terraformable.IsDssCandidate);

        FssBodyRowViewModel signalBody = Assert.Single(viewModel.FssBodies, body => body.Name.Contains('2'));
        Assert.Equal(2, signalBody.BiologicalSignalCount);
        Assert.Equal(1, signalBody.AnalyzedBiologicalSignalCount);
        Assert.Equal(1, signalBody.GeologicalSignalCount);

        Assert.True(viewModel.ShouldShowLastFssBody);
        Assert.Equal("Test 3", viewModel.LastFssBodyName);
        Assert.Equal("Sudarsky class II gas giant", viewModel.LastFssBodyClass);
        Assert.Equal("0 LS", viewModel.LastFssBodyDistance);
        Assert.Equal("18.3 K CR", viewModel.LastFssScanValue);
        Assert.Equal("99.2 K CR", viewModel.LastFssMappedValue);
        Assert.False(viewModel.HasLastFssMarkers);
        Assert.False(viewModel.HasLastFssSignals);

        SurveyBodyReferenceViewModel dssBody = Assert.Single(viewModel.DssBodies);
        Assert.Equal("1", dssBody.Name);
        Assert.True(dssBody.IsDestination);
        Assert.Equal("1 biological signal remaining", viewModel.BiologicalHeading);
        Assert.Equal("2", Assert.Single(viewModel.BiologicalBodies).Name);
    }

    [Fact]
    public void ScanSummaryCountsOnlyScannedFssBodies()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse("""{"event":"FSSDiscoveryScan","SystemAddress":42,"BodyCount":4}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"K","StellarMass":1}"""
                ),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test B","BodyID":1,"StarType":"M","StellarMass":0.5}"""
                ),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A 1","BodyID":2,"PlanetClass":"Rocky body","MassEM":1}"""
                ),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test B 1","BodyID":3,"PlanetClass":"Icy body","MassEM":1}"""
                ),
                Parse("""{"event":"ScanBaryCentre","StarSystem":"Test","SystemAddress":42,"BodyID":4}"""),
                Parse("""{"event":"ScanBaryCentre","StarSystem":"Test","SystemAddress":42,"BodyID":5}"""),
                Parse("""{"event":"Scan","SystemAddress":42,"BodyName":"Test A Belt Cluster 1","BodyID":6}"""),
                Parse("""{"event":"Scan","SystemAddress":42,"BodyName":"Test A 1 A Ring","BodyID":7}"""),
                Parse("""{"event":"FSSAllBodiesFound","SystemAddress":42,"Count":4}"""),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        SystemScanBodySnapshot knownUnscannedBody = viewModel.Snapshot.Bodies.Single(body => body.BodyId == 3) with
        {
            BodyId = 8,
            Name = "Test C 1",
            ShortName = "C1",
            IsScanned = false,
        };
        Assert.True(viewModel.MergeKnownSystemData(viewModel.Snapshot with { Bodies = [knownUnscannedBody] }));

        Assert.Equal(9, viewModel.Snapshot.Bodies.Count);
        Assert.Equal(5, viewModel.Snapshot.FssBodyCount);
        Assert.True(knownUnscannedBody.CountsTowardFss);
        Assert.False(knownUnscannedBody.IsScanned);
        Assert.StartsWith("Scanned all 4 bodies · ", viewModel.ScanSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void FssBodiesPutUnmappedBodiesFirstAndSortEachGroupNaturally()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test B 10","BodyID":10,"PlanetClass":"Water world","MassEM":1,"WasDiscovered":true,"WasMapped":false}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test A 10","BodyID":11,"PlanetClass":"Water world","MassEM":1,"WasDiscovered":true,"WasMapped":false}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test A 2","BodyID":2,"PlanetClass":"Water world","MassEM":1,"WasDiscovered":true,"WasMapped":false}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test B 2","BodyID":3,"PlanetClass":"Water world","MassEM":1,"WasDiscovered":true,"WasMapped":false}"""
                ),
                Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test A 10","BodyID":11}"""),
                Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test B 2","BodyID":3}"""),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        Assert.Equal(["A2", "B10", "A10", "B2"], viewModel.FssBodies.Select(body => body.Name));
        Assert.Equal([false, false, true, true], viewModel.FssBodies.Select(body => body.IsSurfaceScanned));
    }

    [Fact]
    public void LastFssBodyVisibilityHonorsModeAndPreference()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""), Parse(TerraformableScan)],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        Assert.True(viewModel.HasLastFssBody);
        Assert.Equal("⚑ Test 1", viewModel.LastFssBodyName);
        Assert.Equal("TERRAFORMABLE · LANDABLE", viewModel.LastFssMarkers);
        Assert.True(viewModel.ShouldShowLastFssBody);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.NoFocus });
        Assert.False(viewModel.ShouldShowLastFssBody);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.Fss });
        viewModel.AutoShowLastFssBody = false;
        Assert.False(viewModel.ShouldShowLastFssBody);
    }

    [Fact]
    public void LastFssBodyPreservesPerSignalBiologyRewardBars()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Analyse","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_01_Name;","Species_Localised":"Aleoida Arcus","Variant":"$Codex_Ent_Aleoids_01_B_Name;","Variant_Localised":"Aleoida Arcus - Green"}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        Assert.True(viewModel.HasLastFssSignals);
        Assert.True(viewModel.HasLastFssBiologyRewards);
        Assert.Equal(2, viewModel.LastFssBiologyRewardBands.Count);
        Assert.Equal(7_252_500, viewModel.LastFssBiologyRewardBands[0].MinimumReward);
        Assert.Equal(0, viewModel.LastFssBiologyRewardBands[1].MinimumReward);
        Assert.Contains("7.25 M", viewModel.LastFssBiologyRewardText);
        Assert.DoesNotContain(" CR", viewModel.LastFssBiologyRewardText);
    }

    [Fact]
    public void SettingsImmediatelyRecalculateFilteredRows()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"PlanetClass":"Rocky body","MassEM":0.01,"WasDiscovered":true,"WasMapped":true}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );
        Assert.Empty(viewModel.FssBodies);

        viewModel.FssBodyValueFloor = 0;

        Assert.Single(viewModel.FssBodies);
    }

    [Fact]
    public void FssBodyScrollThresholdUpdatesHeightAndPersists()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => notifications.Add(eventArgs.PropertyName);

        Assert.Equal(4, viewModel.FssBodiesBeforeScrolling);
        Assert.Equal(148, viewModel.FssBodyListMaxHeight);

        viewModel.FssBodiesBeforeScrolling = 10;

        Assert.Equal(10, viewModel.FssBodiesBeforeScrolling);
        Assert.Equal(370, viewModel.FssBodyListMaxHeight);
        Assert.Contains(nameof(SystemSurveyViewModel.FssBodyListMaxHeight), notifications);
        Assert.Equal(
            10,
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"))
                .Load()
                .FssBodiesBeforeScrolling
        );

        viewModel.FssBodiesBeforeScrolling = 0;

        Assert.Equal(1, viewModel.FssBodiesBeforeScrolling);
        Assert.Equal(37, viewModel.FssBodyListMaxHeight);
    }

    [Fact]
    public void FssBodyRowsSeparateMarkersGeoAndBiologyOnOneStatusLine()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(TerraformableScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2},{"Type":"$SAA_SignalType_Geological;","Count":2}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        FssBodyRowViewModel row = Assert.Single(viewModel.FssBodies);

        Assert.True(row.IsLandable);
        Assert.Equal("TERRAFORMABLE", row.Markers);
        Assert.Equal("2 GEO", row.GeologicalSignalsText);
        Assert.Equal("2 GENERA", row.BiologicalSignalsText);
        Assert.True(row.ShowSeparatorBeforeGeologicalSignals);
        Assert.True(row.ShowSeparatorBeforeBiologicalSignals);
    }

    [Fact]
    public void BodyInformationUsesMapDestinationAndFormatsDetailedScan()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => notifications.Add(eventArgs.PropertyName);
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[500,0,0]}"""),
                Parse(BodyInformationScan),
                Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2},{"Type":"$SAA_SignalType_Geological;","Count":1}]}"""
                ),
            ],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.True(viewModel.ShouldShowBodyInfo);
        BodyInformationViewModel body = Assert.IsType<BodyInformationViewModel>(viewModel.BodyInformation);
        Assert.Same(body, viewModel.BodyInformationDisplay);
        Assert.Contains(nameof(SystemSurveyViewModel.BodyInformationDisplay), notifications);
        Assert.Equal("⚑ Test 1", body.Name);
        Assert.Equal("High metal content body", body.BodyClass);
        Assert.Equal("123 LS", body.Distance);
        Assert.Equal("TERRAFORMABLE · UNDISCOVERED", body.Markers);
        Assert.EndsWith(" CR", body.ScanValue);
        Assert.Empty(body.MappedValue);
        Assert.Equal("300 K", body.Temperature);
        Assert.Equal("1.200 g", body.Gravity);
        Assert.True(body.IsHighGravity);
        Assert.True(body.IsHighValue);
        Assert.Equal("0.0100 bar", body.Pressure);
        Assert.Equal("2 biological signals", body.BiologicalSignals);
        Assert.Equal("1 geological signal", body.GeologicalSignals);
        Assert.Equal("Minor silicate vapour geysers", body.Volcanism);
        Assert.Equal("Thin carbon dioxide", body.Atmosphere);
        Assert.Equal(2, body.AtmosphereComposition.Count);
        Assert.Equal("Carbon Dioxide", body.AtmosphereComposition[0].Name);
        Assert.Equal(2, body.Materials.Count);
        Assert.True(Assert.Single(body.Materials, material => material.Name == "Yttrium").IsRare);
        BodyRingRowViewModel ring = Assert.Single(body.Rings);
        Assert.Equal("A", ring.Name);
        Assert.Equal("Rocky", ring.RingClass);
    }

    [Fact]
    public void BodyInformationHonorsVisibilityAndToggleModes()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[500,0,0]}"""),
                Parse(BodyInformationScan),
            ],
            new EliteStatus
            {
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.False(viewModel.ShouldShowBodyInfo);
        Assert.True(viewModel.ToggleBodyInfoVisibility());
        Assert.True(viewModel.IsBodyInfoForced);
        Assert.True(viewModel.ShouldShowBodyInfo);
        Assert.True(viewModel.ToggleBodyInfoVisibility());
        Assert.False(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );
        viewModel.ShowFssInfoInSystemMap = true;
        Assert.False(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}""")],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.True(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong,
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.NotNull(viewModel.BodyInformation);
        Assert.True(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                GuiFocus = GuiFocus.ExternalPanel,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.NotNull(viewModel.BodyInformation);
        Assert.True(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                GuiFocus = GuiFocus.ExternalPanel,
                Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong,
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.NotNull(viewModel.BodyInformation);
        Assert.True(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                BodyName = "Test 1",
                Flags = StatusFlags.InMainShip | StatusFlags.Supercruise | StatusFlags.HasLatLong,
            }
        );
        Assert.True(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                BodyName = "Test 1",
                Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong | StatusFlags.HudInAnalysisMode,
            }
        );
        Assert.False(viewModel.ShouldShowBodyInfo);
        viewModel.ShowBodyInfoAtSurface = true;
        Assert.True(viewModel.ShouldShowBodyInfo);
    }

    [Theory]
    [InlineData(GuiFocus.Saa, false)]
    [InlineData(GuiFocus.ExternalPanel, false)]
    [InlineData(GuiFocus.ExternalPanel, true)]
    public void BodyInformationBubbleFilterIsIndependentOfDisabledBiologyPanels(GuiFocus focus, bool atSurface)
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.AutoShowBodyInfo = true;
        viewModel.AutoShowBioSystem = false;
        viewModel.AutoShowBioStatus = false;
        viewModel.AutoShowPriorScans = false;
        viewModel.AutoShowSurfaceRadar = false;
        viewModel.AutoShowMiniTrack = false;
        viewModel.HideBodyInfoInBubble = true;
        viewModel.BodyInfoBubbleSizeLy = 200;
        viewModel.ShowBodyInfoAtSurface = false;
        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[34.03125,11.21875,106.53125]}"""
                ),
                Parse(BodyInformationScan),
                Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""),
            ],
            new EliteStatus
            {
                GuiFocus = focus,
                Flags = StatusFlags.InMainShip | (atSurface ? StatusFlags.HasLatLong : StatusFlags.Supercruise),
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.NotNull(viewModel.BodyInformation);
        Assert.True(viewModel.IsWithinBodyInfoBubble);
        Assert.False(viewModel.ShouldShowBodyInfo);

        viewModel.HideBodyInfoInBubble = false;
        Assert.True(viewModel.ShouldShowBodyInfo);
        Assert.False(viewModel.AutoShowBioSystem);
        Assert.False(viewModel.AutoShowBioStatus);
        Assert.False(viewModel.AutoShowPriorScans);
        Assert.False(viewModel.AutoShowSurfaceRadar);
        Assert.False(viewModel.AutoShowMiniTrack);
    }

    [Fact]
    public void DssCompletionShowsBodyInformationForCompletedBody()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "body-info-dss-complete-ui-settings.json")),
            utcNow: () => now
        );
        var dssStatus = new EliteStatus
        {
            Flags = StatusFlags.InMainShip | StatusFlags.Supercruise,
            GuiFocus = GuiFocus.Saa,
            Destination = new StatusDestination
            {
                System = 42,
                Body = 1,
                Name = "Test 1",
            },
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[500,0,0]}"""),
                Parse(BodyInformationScan),
            ],
            dssStatus
        );

        Assert.Null(viewModel.BodyInformation);
        Assert.False(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"timestamp":"2026-07-25T12:00:00Z","event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""
                ),
            ],
            dssStatus
        );

        Assert.True(viewModel.ShouldShowBodyInfo);
        Assert.EndsWith("Test 1", viewModel.BodyInformation?.Name);
    }

    [Fact]
    public void BodyInformationMapPreviewUsesBaseAndConfiguredDurationOnlyInMap()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(
                Path.Combine(temporaryDirectory, "body-info-preview-duration-ui-settings.json")
            ),
            utcNow: () => now
        );
        var destination = new StatusDestination
        {
            System = 42,
            Body = 1,
            Name = "Test 1",
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[500,0,0]}"""),
                Parse(BodyInformationScan),
                Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""),
            ],
            new EliteStatus { GuiFocus = GuiFocus.ExternalPanel, Destination = destination }
        );

        now = now.AddMinutes(1);
        Assert.False(viewModel.RefreshTransientState());
        Assert.True(viewModel.ShouldShowBodyInfo);

        var systemMapStatus = new EliteStatus { GuiFocus = GuiFocus.SystemMap, Destination = destination };
        viewModel.ApplyUpdate([], systemMapStatus);
        now = now.AddSeconds(2);
        viewModel.ApplyUpdate([], systemMapStatus);
        now = now.AddSeconds(1.1);

        Assert.True(viewModel.RefreshTransientState());
        Assert.Null(viewModel.BodyInformation);
        Assert.False(viewModel.ShouldShowBodyInfo);

        viewModel.BodyInformationPreviewExtensionSeconds = 5;
        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.ExternalPanel, Destination = destination });
        viewModel.ApplyUpdate([], systemMapStatus);
        now = now.AddSeconds(7.9);

        Assert.False(viewModel.RefreshTransientState());
        Assert.True(viewModel.ShouldShowBodyInfo);

        now = now.AddSeconds(0.2);
        Assert.True(viewModel.RefreshTransientState());
        Assert.False(viewModel.ShouldShowBodyInfo);
    }

    [Fact]
    public void BodyInformationRequiresLegacyExactTargetMatch()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [Parse("""{"event":"Location","StarSystem":"Sol vicinity","SystemAddress":42,"StarPos":[100,0,0]}""")],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 9,
                    Name = "Sol vicinity 9",
                },
            }
        );

        Assert.Null(viewModel.BodyInformation);
        Assert.True(viewModel.IsWithinBodyInfoBubble);
        Assert.False(viewModel.ShouldShowBodyInfo);

        viewModel.HideBodyInfoInBubble = false;
        Assert.False(viewModel.ShouldShowBodyInfo);
    }

    [Fact]
    public void BodyInformationUsesNearbyBodyOutsideMapAndRejectsExternalTarget()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[500,0,0]}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body","MassEM":0.01,"Landable":true}"""
                ),
            ],
            new EliteStatus
            {
                Flags = StatusFlags.InMainShip | StatusFlags.Supercruise | StatusFlags.HasLatLong,
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 2,
                    Name = "Test 2",
                },
            }
        );

        Assert.EndsWith("Test 1", viewModel.BodyInformation?.Name);
        Assert.True(viewModel.ShouldShowBodyInfo);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.InMainShip | StatusFlags.Supercruise | StatusFlags.HasLatLong,
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 84,
                    Body = 2,
                    Name = "Elsewhere 2",
                },
            }
        );

        Assert.Null(viewModel.BodyInformation);
        Assert.False(viewModel.ShouldShowBodyInfo);
    }

    [Fact]
    public void BiologySurveyUsesSystemOverviewInMapModes()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Analyse","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_01_Name;","Species_Localised":"Aleoida Arcus","Variant":"$Codex_Ent_Aleoids_01_B_Name;","Variant_Localised":"Aleoida Arcus - Green"}"""
                ),
            ],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            },
            new ExobiologySnapshot(null, null, null, 0, [], 4)
        );

        Assert.True(viewModel.ShouldShowBioSystem);
        viewModel.SetRepeatVisitBiologySuppression(true);
        Assert.False(viewModel.ShouldShowBioSystem);
        viewModel.SetRepeatVisitBiologySuppression(false);
        BiologySurveyViewModel biology = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        Assert.True(biology.IsSystemOverview);
        Assert.True(biology.HasRadicoidaUnicaCount);
        Assert.Equal("Radicoida scans: 4", biology.RadicoidaUnicaCountText);
        Assert.Equal("1 of 2 biological signals analyzed", biology.ProgressText);
        BiologyBodyRowViewModel body = Assert.Single(biology.Bodies);
        Assert.True(body.IsDestination);
        Assert.Equal("High metal content body", body.BodySubtype);
        Assert.EndsWith("/Assets/Bodies/high-metal-content.png", body.BodyIconAssetPath, StringComparison.Ordinal);
        Assert.Equal(7_252_500, body.KnownReward);
        Assert.True(body.HasUnknownReward);
        Assert.Equal(body.SignalCount, body.RewardBands.Count);
        Assert.Equal(2, body.RewardBands.Count);
        Assert.Equal(7_252_500, body.RewardBands[0].MinimumReward);
        Assert.False(body.RewardBands[0].IsPrediction);
        Assert.True(body.RewardBands[0].ShouldDim);
        Assert.Equal(0, body.RewardBands[1].MinimumReward);
        Assert.False(body.RewardBands[1].IsPrediction);
        Assert.Equal("Known reward:\n7.25 M", biology.RewardSummary);
    }

    [Fact]
    public void BiologySurveyTemporarilyShowsNewMapSelectionPerSignalAndExtension()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "timed-ui-settings.json")),
            utcNow: () => now
        );
        var firstStatus = new EliteStatus
        {
            GuiFocus = GuiFocus.SystemMap,
            Destination = new StatusDestination
            {
                System = 42,
                Body = 1,
                Name = "Test 1",
            },
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2}]}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body","MassEM":0.1,"Landable":true}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":3}]}"""
                ),
            ],
            firstStatus
        );

        Assert.True(viewModel.BiologySurvey!.IsSystemOverview);
        Assert.False(viewModel.HasTimedBiologySelection);

        viewModel.ApplyUpdate(
            [],
            firstStatus with
            {
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 2,
                    Name = "Test 2",
                },
            }
        );

        Assert.True(viewModel.HasTimedBiologySelection);
        Assert.True(viewModel.BiologySurvey.IsBodyDetail);
        Assert.Equal("Test 2", viewModel.BiologySurvey.Heading);
        Assert.Equal(100, viewModel.TimedBiologySelectionProgressPercent);

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Scan","ScanType":"AutoScan","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body"}"""
                ),
            ],
            null
        );

        Assert.True(viewModel.HasTimedBiologySelection);
        Assert.True(viewModel.BiologySurvey.IsBodyDetail);

        now = now.AddSeconds(3);
        Assert.False(viewModel.RefreshTransientState());
        Assert.Equal(50, viewModel.TimedBiologySelectionProgressPercent);

        now = now.AddSeconds(3);
        Assert.True(viewModel.RefreshTransientState());
        Assert.False(viewModel.HasTimedBiologySelection);
        Assert.True(viewModel.BiologySurvey.IsSystemOverview);

        viewModel.BodyPredictionPreviewExtensionSeconds = 5;
        viewModel.ApplyUpdate([], firstStatus);

        Assert.True(viewModel.HasTimedBiologySelection);
        Assert.True(viewModel.BiologySurvey.IsBodyDetail);

        now = now.AddSeconds(8);
        Assert.False(viewModel.RefreshTransientState());
        Assert.True(viewModel.HasTimedBiologySelection);

        now = now.AddSeconds(1);
        Assert.True(viewModel.RefreshTransientState());
        Assert.False(viewModel.HasTimedBiologySelection);
        Assert.True(viewModel.BiologySurvey.IsSystemOverview);
    }

    [Fact]
    public void BiologySurveyCancelsTimedSelectionWhenMapCloses()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "cancel-timed-ui-settings.json")),
            utcNow: () => now
        );
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 0,
                    Name = "Test",
                },
            }
        );
        viewModel.ApplyUpdate(
            [],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );
        Assert.True(viewModel.HasTimedBiologySelection);

        viewModel.ApplyUpdate([], new EliteStatus { Flags = StatusFlags.Supercruise, GuiFocus = GuiFocus.NoFocus });

        Assert.False(viewModel.HasTimedBiologySelection);
        Assert.True(viewModel.BiologySurvey!.IsSystemOverview);
    }

    [Fact]
    public void BiologyBodyDetailRequiresNearBodyStatusOrPostDssGrace()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "body-transition-ui-settings.json")),
            utcNow: () => now
        );
        var nearBodyStatus = new EliteStatus
        {
            Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong,
            BodyName = "Test 1",
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            nearBodyStatus
        );

        Assert.True(viewModel.BiologySurvey!.IsBodyDetail);
        Assert.NotNull(viewModel.BiologyStatus);

        viewModel.ApplyUpdate([], nearBodyStatus with { Flags = StatusFlags.InMainShip });

        Assert.True(viewModel.BiologySurvey.IsSystemOverview);
        Assert.Null(viewModel.BiologyStatus);
        Assert.False(viewModel.ShouldShowBioSystem);
    }

    [Fact]
    public void BiologyBodyDetailIgnoresNearBodyWithoutBiologicalSignals()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"High metal content body","AtmosphereType":"CarbonDioxide","MassEM":0.1,"Landable":true}"""
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong, BodyName = "Test 2" }
        );

        BiologySurveyViewModel biology = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        Assert.True(biology.IsSystemOverview);
        Assert.Equal(1, Assert.Single(biology.Bodies).BodyId);
    }

    [Fact]
    public void DssCompletionIgnoresZeroSignalBodyAfterMultipleScans()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "zero-signal-dss-ui-settings.json")),
            utcNow: () => now
        );
        var zeroSignalBodyStatus = new EliteStatus
        {
            Flags = StatusFlags.InMainShip | StatusFlags.Supercruise,
            Destination = new StatusDestination
            {
                System = 42,
                Body = 2,
                Name = "Test 2",
            },
        };

        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"High metal content body","AtmosphereType":"CarbonDioxide","MassEM":0.1,"Landable":true}"""
                ),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2}]}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 3","BodyID":3,"PlanetClass":"Rocky body","AtmosphereType":"Ammonia","MassEM":0.2,"Landable":true}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 3","BodyID":3,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":3}]}"""
                ),
                Parse(
                    """{"timestamp":"2026-07-25T12:00:00Z","event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 2","BodyID":2}"""
                ),
            ],
            zeroSignalBodyStatus
        );

        Assert.True(viewModel.IsWithinPostDssBiologyWindow);
        BiologySurveyViewModel biology = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        Assert.True(biology.IsSystemOverview);
        Assert.Equal([1, 3], biology.Bodies.Select(body => body.BodyId));
        Assert.Equal("0 of 5 biological signals analyzed", biology.ProgressText);
    }

    [Fact]
    public void BiologyBodyDetailSurvivesDepartureOnlyForPostDssGraceWindow()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "body-dss-transition-ui-settings.json")),
            utcNow: () => now
        );
        var nearBodyStatus = new EliteStatus
        {
            Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong,
            BodyName = "Test 1",
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
                Parse(
                    """{"timestamp":"2026-07-25T12:00:00Z","event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""
                ),
            ],
            nearBodyStatus
        );

        viewModel.ApplyUpdate([], nearBodyStatus with { Flags = StatusFlags.InMainShip });

        Assert.True(viewModel.IsWithinPostDssBiologyWindow);
        Assert.True(viewModel.BiologySurvey!.IsBodyDetail);
        Assert.NotNull(viewModel.BiologyStatus);

        now = now.AddSeconds(121);

        Assert.True(viewModel.RefreshTransientState());
        Assert.True(viewModel.BiologySurvey.IsSystemOverview);
        Assert.Null(viewModel.BiologyStatus);
    }

    [Fact]
    public void DssCompletionShowsTargetBodyDetailDuringGraceWindowInSupercruise()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(
                Path.Combine(temporaryDirectory, "supercruise-dss-transition-ui-settings.json")
            ),
            utcNow: () => now
        );
        var supercruiseStatus = new EliteStatus
        {
            Flags = StatusFlags.InMainShip | StatusFlags.Supercruise,
            Destination = new StatusDestination
            {
                System = 42,
                Body = 1,
                Name = "Test 1",
            },
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            supercruiseStatus
        );

        Assert.True(viewModel.BiologySurvey!.IsSystemOverview);

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"timestamp":"2026-07-25T12:00:00Z","event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""
                ),
            ],
            supercruiseStatus
        );

        Assert.True(viewModel.IsWithinPostDssBiologyWindow);
        Assert.True(viewModel.BiologySurvey.IsBodyDetail);
        Assert.Equal("Test 1", viewModel.BiologySurvey.Heading);
        Assert.Equal("DSS Scan Complete\nExact Organisms Identified", viewModel.BiologySurvey.PredictionStatus);
        Assert.NotNull(viewModel.BiologyStatus);

        now = now.AddSeconds(121);

        Assert.True(viewModel.RefreshTransientState());
        Assert.True(viewModel.BiologySurvey.IsSystemOverview);
        Assert.Null(viewModel.BiologyStatus);
    }

    [Fact]
    public void PostDssSettingsImmediatelyRebuildBiologyPanels()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "live-dss-settings-ui-settings.json")),
            utcNow: () => now
        );
        var supercruiseStatus = new EliteStatus
        {
            Flags = StatusFlags.InMainShip | StatusFlags.Supercruise,
            Destination = new StatusDestination
            {
                System = 42,
                Body = 1,
                Name = "Test 1",
            },
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
                Parse(
                    """{"timestamp":"2026-07-25T12:00:00Z","event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""
                ),
            ],
            supercruiseStatus
        );

        Assert.True(viewModel.BiologySurvey!.IsBodyDetail);

        viewModel.KeepBioPlottersVisibleAfterDss = false;

        Assert.True(viewModel.BiologySurvey.IsSystemOverview);
        Assert.Null(viewModel.BiologyStatus);

        int visibilityChanges = 0;
        viewModel.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(SystemSurveyViewModel.ShouldShowBioStatus))
            {
                visibilityChanges++;
            }
        };

        viewModel.KeepBioPlottersVisibleAfterDss = true;

        Assert.True(viewModel.BiologySurvey.IsBodyDetail);
        Assert.NotNull(viewModel.BiologyStatus);
        Assert.True(visibilityChanges > 0);
        Assert.False(viewModel.ShouldShowBioStatus);

        viewModel.BioPlotterDssDurationSeconds = 0;

        Assert.True(viewModel.BiologySurvey.IsSystemOverview);
        Assert.Null(viewModel.BiologyStatus);

        visibilityChanges = 0;
        viewModel.BioPlotterDssDurationSeconds = 120;

        Assert.True(viewModel.BiologySurvey.IsBodyDetail);
        Assert.NotNull(viewModel.BiologyStatus);
        Assert.True(visibilityChanges > 0);
        Assert.False(viewModel.ShouldShowBioStatus);
    }

    [Fact]
    public void BiologySurveyShowsBodySamplesRewardsFootfallAndGeology()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        var scan = new BioSampleSnapshot(
            new SurfaceLocation(1, 2),
            150,
            "$Codex_Ent_Aleoids_Genus_Name;",
            "$Codex_Ent_Aleoids_01_Name;",
            "Active",
            2310101,
            "Test 1"
        );
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"Population":0}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"SAASignalsFound","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1},{"Type":"$SAA_SignalType_Geological;","Count":2}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
                Parse(
                    """{"event":"CodexEntry","SystemAddress":42,"BodyID":1,"EntryID":100,"Name_Localised":"Silicate Vapour Fumarole","SubCategory":"$Codex_SubCategory_Geology_and_Anomalies;"}"""
                ),
                Parse(
                    """{"event":"CodexEntry","SystemAddress":42,"BodyID":1,"EntryID":2310101,"Name_Localised":"Aleoida Arcus - Green","SubCategory":"$Codex_SubCategory_Organic_Structures;","Latitude":1,"Longitude":2,"IsNewEntry":true}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Log","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_01_Name;","Species_Localised":"Aleoida Arcus","Variant":"$Codex_Ent_Aleoids_01_B_Name;","Variant_Localised":"Aleoida Arcus - Green"}"""
                ),
                Parse(
                    """{"event":"Disembark","SystemAddress":42,"Body":"Test 1","BodyID":1,"OnPlanet":true,"OnStation":false}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss },
            new ExobiologySnapshot(null, scan, null, 0, [], 0)
        );

        Assert.True(viewModel.ShouldShowBioSystem);
        BiologySurveyViewModel biology = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        Assert.True(biology.IsBodyDetail);
        Assert.Equal("Test 1", biology.Heading);
        BiologyOrganismRowViewModel organism = Assert.Single(biology.Organisms);
        Assert.Equal("Aleoida Arcus - Green", organism.DisplayName);
        Assert.Equal("Arcus", organism.SpeciesName);
        Assert.Equal("Green", organism.VariantName);
        Assert.Equal("7.25 M CR", organism.RewardText);
        Assert.False(organism.IsGlobalRegionalFirst);
        Assert.True(organism.IsRegionalFirst);
        Assert.False(organism.IsHighlightedFirst);
        Assert.True(organism.IsCurrentSample);
        Assert.False(organism.ShouldDim);
        BiologyOrganismGroupViewModel organismGroup = Assert.Single(biology.OrganismGroups);
        Assert.Equal("Aleoida:", organismGroup.GenusLabel);
        Assert.False(organismGroup.IsGlobalRegionalFirst);
        Assert.True(organismGroup.IsRegionalFirst);
        Assert.Equal("Arcus", Assert.Single(organismGroup.Species).SpeciesName);
        Assert.Equal("First-footfall value: 36.26 M CR", biology.FirstFootfallRewardSummary);
        Assert.Equal(2, biology.GeologicalSignalCount);
        Assert.Equal("Silicate Vapour Fumarole", Assert.Single(biology.GeologicalSignals));

        viewModel.HideGeoCountInBioSystem = true;
        Assert.False(viewModel.BiologySurvey.HasGeologicalSignals);
        viewModel.HighlightRegionalFirsts = true;
        Assert.True(Assert.Single(viewModel.BiologySurvey.Organisms).IsHighlightedFirst);
    }

    [Fact]
    public void BiologySurveyMarksOnlyTheExactSameGenusSpeciesAsCurrent()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        var activeScan = new BioSampleSnapshot(
            new SurfaceLocation(1, 2),
            150,
            "$Codex_Ent_Aleoids_Genus_Name;",
            "$Codex_Ent_Aleoids_02_Name;",
            "Aleoida Coronamus - Lime",
            2310206,
            "Test 1"
        );
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Log","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_01_Name;","Species_Localised":"Aleoida Arcus","Variant":"$Codex_Ent_Aleoids_01_B_Name;","Variant_Localised":"Aleoida Arcus - Green"}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Log","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_02_Name;","Species_Localised":"Aleoida Coronamus","Variant":"$Codex_Ent_Aleoids_02_L_Name;","Variant_Localised":"Aleoida Coronamus - Lime"}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss },
            new ExobiologySnapshot(null, activeScan, null, 0, [], 0)
        );

        IReadOnlyList<BiologyOrganismRowViewModel> organisms = Assert
            .IsType<BiologySurveyViewModel>(viewModel.BiologySurvey)
            .Organisms;
        Assert.Equal(2, organisms.Count);
        Assert.False(Assert.Single(organisms, organism => organism.SpeciesName == "Arcus").IsCurrentSample);
        Assert.True(Assert.Single(organisms, organism => organism.SpeciesName == "Coronamus").IsCurrentSample);
    }

    [Fact]
    public void BiologySurveyClearsExternalFirstCandidateAfterJournalConfirmation()
    {
        ExobiologyReference? reference = ExobiologyReferenceCatalog
            .LoadEmbedded()
            .FindByDisplayName("Aleoida Coronamus - Lime");
        Assert.NotNull(reference);
        var globalRegionalCandidates = RegionalCodexCandidateCatalog.FromEntries([
            new(18, "Inner Orion Spur", reference.EntryId, reference.DisplayName ?? "Aleoida Coronamus - Lime"),
        ]);
        SystemSurveyViewModel viewModel = CreateViewModel(globalRegionalCandidates);
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );
        var previouslyDiscovered = new Dictionary<long, CommanderCodexFirst>
        {
            [reference.EntryId] = new(
                DateTimeOffset.Parse("2026-01-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                99,
                7
            ),
        };
        viewModel.UpdateCommanderCodexContext(
            new CommanderCodexData("fid", "Cmdr Test", 0, null, previouslyDiscovered),
            new CommanderCodexData("fid", "Cmdr Test", 18, "Inner Orion Spur", previouslyDiscovered),
            18
        );

        BiologyOrganismRowViewModel prediction = Assert.Single(viewModel.BiologySurvey!.Organisms);
        Assert.True(prediction.IsPrediction);
        Assert.True(prediction.IsGlobalRegionalFirst);

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"CodexEntry","SystemAddress":42,"BodyID":1,"EntryID":2310206,"Name_Localised":"Aleoida Coronamus - Lime","SubCategory":"$Codex_SubCategory_Organic_Structures;","Latitude":1,"Longitude":2,"IsNewEntry":false}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Log","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_02_Name;","Species_Localised":"Aleoida Coronamus","Variant":"$Codex_Ent_Aleoids_02_L_Name;","Variant_Localised":"Aleoida Coronamus - Lime"}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        BiologyOrganismRowViewModel confirmed = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.False(confirmed.IsPrediction);
        Assert.False(confirmed.IsGlobalRegionalFirst);
        Assert.False(confirmed.IsCommanderFirst);
        Assert.False(confirmed.IsRegionalFirst);
        Assert.False(confirmed.IsHighlightedFirst);
        Assert.False(Assert.Single(viewModel.BiologySurvey.OrganismGroups).IsGlobalRegionalFirst);
    }

    [Fact]
    public void BiologySurveyInfersCommanderAndRegionalFirstsFromLedgers()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
                Parse(
                    """{"event":"CodexEntry","SystemAddress":42,"BodyID":1,"EntryID":2310101,"Name_Localised":"Aleoida Arcus - Green","SubCategory":"$Codex_SubCategory_Organic_Structures;","Latitude":1,"Longitude":2}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Log","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_01_Name;","Species_Localised":"Aleoida Arcus","Variant":"$Codex_Ent_Aleoids_01_B_Name;","Variant_Localised":"Aleoida Arcus - Green"}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        BiologyOrganismRowViewModel unavailable = Assert.Single(viewModel.BiologySurvey!.Organisms);
        Assert.False(unavailable.IsGlobalRegionalFirst);
        Assert.False(unavailable.IsCommanderFirst);
        Assert.False(unavailable.IsRegionalFirst);

        var globalOtherLocation = new CommanderCodexData(
            "fid",
            "Cmdr Test",
            0,
            null,
            new Dictionary<long, CommanderCodexFirst>
            {
                [2310101] = new(
                    DateTimeOffset.Parse(
                        "2026-01-01T00:00:00Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    ),
                    99,
                    7
                ),
            }
        );
        var emptyRegional = new CommanderCodexData(
            "fid",
            "Cmdr Test",
            18,
            "Inner Orion Spur",
            new Dictionary<long, CommanderCodexFirst>()
        );
        viewModel.UpdateCommanderCodexContext(globalOtherLocation, emptyRegional);

        BiologyOrganismRowViewModel regional = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.False(regional.IsGlobalRegionalFirst);
        Assert.False(regional.IsCommanderFirst);
        Assert.True(regional.IsRegionalFirst);
        Assert.False(regional.IsHighlightedFirst);

        viewModel.HighlightRegionalFirsts = true;
        Assert.True(Assert.Single(viewModel.BiologySurvey.Organisms).IsHighlightedFirst);

        CommanderCodexData globalCurrentLocation = globalOtherLocation with
        {
            Firsts = new Dictionary<long, CommanderCodexFirst>
            {
                [2310101] = new(
                    DateTimeOffset.Parse(
                        "2026-01-01T00:00:00Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    ),
                    42,
                    1
                ),
            },
        };
        viewModel.UpdateCommanderCodexContext(globalCurrentLocation, emptyRegional);

        BiologyOrganismRowViewModel commander = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.False(commander.IsGlobalRegionalFirst);
        Assert.True(commander.IsCommanderFirst);
        Assert.False(commander.IsRegionalFirst);
        Assert.True(commander.IsHighlightedFirst);
    }

    [Fact]
    public void BiologySystemOverviewHighlightsKnownRegionalFirstCandidates()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    BodyInformationScan.Replace(
                        "\"WasDiscovered\":false",
                        "\"WasDiscovered\":true",
                        StringComparison.Ordinal
                    )
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Log","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_01_Name;","Species_Localised":"Aleoida Arcus","Variant":"$Codex_Ent_Aleoids_01_B_Name;","Variant_Localised":"Aleoida Arcus - Green"}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );
        Assert.True(Assert.Single(viewModel.Snapshot.Bodies).WasDiscovered);

        var globalOtherLocation = new CommanderCodexData(
            "fid",
            "Cmdr Test",
            0,
            null,
            new Dictionary<long, CommanderCodexFirst>
            {
                [2310101] = new(
                    DateTimeOffset.Parse(
                        "2026-01-01T00:00:00Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    ),
                    99,
                    7
                ),
            }
        );
        var emptyRegional = new CommanderCodexData(
            "fid",
            "Cmdr Test",
            18,
            "Inner Orion Spur",
            new Dictionary<long, CommanderCodexFirst>()
        );
        viewModel.UpdateCommanderCodexContext(globalOtherLocation, emptyRegional, 18);

        BiologySurveyViewModel overview = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        Assert.True(overview.IsSystemOverview);
        Assert.False(Assert.Single(Assert.Single(overview.Bodies).RewardBands).IsHighlighted);

        viewModel.HighlightRegionalFirsts = true;

        overview = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        Assert.True(Assert.Single(Assert.Single(overview.Bodies).RewardBands).IsHighlighted);

        viewModel.UpdateCommanderCodexContext(
            globalOtherLocation,
            emptyRegional with
            {
                Firsts = new Dictionary<long, CommanderCodexFirst>
                {
                    [2310101] = new(
                        DateTimeOffset.Parse(
                            "2026-02-01T00:00:00Z",
                            global::System.Globalization.CultureInfo.InvariantCulture
                        ),
                        88,
                        6
                    ),
                },
            },
            18
        );

        overview = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        Assert.False(Assert.Single(Assert.Single(overview.Bodies).RewardBands).IsHighlighted);
    }

    [Fact]
    public void BiologySystemOverviewHighlightsConfirmedGenusRegionalFirstCandidates()
    {
        ExobiologyReference? reference = ExobiologyReferenceCatalog
            .LoadEmbedded()
            .FindByDisplayName("Aleoida Coronamus - Lime");
        Assert.NotNull(reference);
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );
        viewModel.UpdateCommanderCodexContext(
            new CommanderCodexData(
                "fid",
                "Cmdr Test",
                0,
                null,
                new Dictionary<long, CommanderCodexFirst>
                {
                    [reference.EntryId] = new(
                        DateTimeOffset.Parse(
                            "2026-01-01T00:00:00Z",
                            global::System.Globalization.CultureInfo.InvariantCulture
                        ),
                        99,
                        7
                    ),
                }
            ),
            new CommanderCodexData(
                "fid",
                "Cmdr Test",
                18,
                "Inner Orion Spur",
                new Dictionary<long, CommanderCodexFirst>()
            ),
            18
        );

        BiologySurveyViewModel overview = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        BiologySignalRewardBandViewModel band = Assert.Single(Assert.Single(overview.Bodies).RewardBands);
        Assert.True(band.IsPrediction);
        Assert.False(band.IsHighlighted);

        viewModel.HighlightRegionalFirsts = true;

        overview = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        band = Assert.Single(Assert.Single(overview.Bodies).RewardBands);
        Assert.True(band.IsHighlighted);
    }

    [Fact]
    public void BiologySurveyHonorsNearBodySelectionPreference()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body","MassEM":0.1,"Landable":true}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus
            {
                Flags = StatusFlags.InMainShip,
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 2,
                    Name = "Test 2",
                },
            }
        );

        Assert.True(viewModel.BiologySurvey!.IsSystemOverview);
        Assert.False(viewModel.ShouldShowBioSystem);

        bool notifiedVisible = false;
        viewModel.PropertyChanged += (_, eventArgs) =>
        {
            if (
                eventArgs.PropertyName == nameof(SystemSurveyViewModel.ShouldShowBioSystem)
                && viewModel.ShouldShowBioSystem
            )
            {
                notifiedVisible = true;
            }
        };

        viewModel.DrawBodyBiosOnlyWhenNear = false;

        Assert.True(viewModel.BiologySurvey.IsBodyDetail);
        Assert.Equal("Test 2", viewModel.BiologySurvey.Heading);
        Assert.True(viewModel.ShouldShowBioSystem);
        Assert.True(notifiedVisible);
    }

    [Fact]
    public void BiologySurveyUsesTargetBodyDuringDssWhenNearBodyPreferenceIsEnabled()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        var destination = new StatusDestination
        {
            System = 42,
            Body = 2,
            Name = "Test 2",
        };
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body","MassEM":0.1,"Landable":true}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus
            {
                Flags = StatusFlags.InMainShip | StatusFlags.Supercruise,
                GuiFocus = GuiFocus.Saa,
                Destination = destination,
            }
        );

        Assert.True(viewModel.DrawBodyBiosOnlyWhenNear);
        Assert.True(viewModel.BiologySurvey!.IsBodyDetail);
        Assert.Equal("Test 2", viewModel.BiologySurvey.Heading);
        Assert.True(viewModel.ShouldShowBioSystem);

        viewModel.ApplyUpdate(
            [],
            new EliteStatus { Flags = StatusFlags.InMainShip | StatusFlags.Supercruise, Destination = destination }
        );

        Assert.True(viewModel.BiologySurvey.IsSystemOverview);
        Assert.True(viewModel.ShouldShowBioSystem);
    }

    [Fact]
    public void BiologySurveyShowsCanonnHintOnlyForNonlocalSelectedBody()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body","MassEM":0.1,"Landable":true}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus
            {
                Flags = StatusFlags.InMainShip,
                BodyName = "Test 1",
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 2,
                    Name = "Test 2",
                },
            }
        );
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = true;
        viewModel.DrawBodyBiosOnlyWhenNear = false;
        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [
                    new CanonnSurfaceBiologySignal(
                        "2",
                        "Aleoida Arcus - Green",
                        2310101,
                        new SurfaceCoordinate(1, 2),
                        false
                    ),
                ]
            )
        );

        Assert.Equal(2, viewModel.BiologySurvey!.SelectedBodyId);
        Assert.True(viewModel.HasCanonnBiologyHint);

        viewModel.ApplyUpdate([], new EliteStatus { Flags = StatusFlags.Supercruise });

        IReadOnlyList<BiologyBodyRowViewModel> rows = viewModel.BiologySurvey.Bodies;
        Assert.False(rows.Single(row => row.BodyId == 1).HasCanonnSignals);
        Assert.True(rows.Single(row => row.BodyId == 2).HasCanonnSignals);

        viewModel.UseExternalData = false;
        Assert.All(viewModel.BiologySurvey.Bodies, row => Assert.False(row.HasCanonnSignals));
        viewModel.UseExternalData = true;
        Assert.True(viewModel.BiologySurvey.Bodies.Single(row => row.BodyId == 2).HasCanonnSignals);

        viewModel.AutoShowPriorScans = false;
        Assert.All(viewModel.BiologySurvey.Bodies, row => Assert.False(row.HasCanonnSignals));
        viewModel.AutoShowPriorScans = true;
        Assert.True(viewModel.BiologySurvey.Bodies.Single(row => row.BodyId == 2).HasCanonnSignals);

        viewModel.ApplyUpdate([], new EliteStatus { Flags = StatusFlags.InMainShip, BodyName = "Test 2" });

        Assert.False(viewModel.HasCanonnBiologyHint);

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Different system",
                [new CanonnSurfaceBiologySignal("2", null, 2310101, new SurfaceCoordinate(1, 2), false)]
            )
        );
        Assert.False(viewModel.HasCanonnBiologyHint);
    }

    [Fact]
    public void CanonnSignalsWithAmbiguousBodySuffixRemainUnassigned()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test A 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test B 1","BodyID":2,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            null
        );
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = true;

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [new CanonnSurfaceBiologySignal("1", null, 2310101, new SurfaceCoordinate(1, 2), false)]
            )
        );

        Assert.Empty(viewModel.ConfirmedExternalBiologySignals);
    }

    [Fact]
    public void BiologySurveyShowsExactCriteriaPredictionsAndHonorsDisableSetting()
    {
        ExobiologyReference? reference = ExobiologyReferenceCatalog
            .LoadEmbedded()
            .FindByDisplayName("Aleoida Coronamus - Lime");
        Assert.NotNull(reference);
        var globalRegionalCandidates = RegionalCodexCandidateCatalog.FromEntries([
            new(18, "Inner Orion Spur", reference.EntryId, reference.DisplayName ?? "Aleoida Coronamus - Lime"),
        ]);
        SystemSurveyViewModel viewModel = CreateViewModel(globalRegionalCandidates);
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
            ],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        BiologySurveyViewModel systemSurvey = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        BiologyBodyRowViewModel bodySummary = Assert.Single(systemSurvey.Bodies);
        Assert.True(bodySummary.HasPredictedReward);
        BiologySignalRewardBandViewModel systemBand = Assert.Single(bodySummary.RewardBands);
        Assert.True(systemBand.IsPrediction);
        Assert.True(systemBand.MinimumReward > 0);
        Assert.True(systemBand.MaximumReward >= systemBand.MinimumReward);
        Assert.StartsWith("Estimated reward:", systemSurvey.RewardSummary);
        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.Fss });

        BiologySurveyViewModel bodySurvey = Assert.IsType<BiologySurveyViewModel>(viewModel.BiologySurvey);
        BiologyOrganismRowViewModel prediction = Assert.Single(bodySurvey.Organisms);
        Assert.Equal("Aleoida Coronamus - Lime", prediction.DisplayName);
        Assert.Equal("Aleoida", prediction.GenusName);
        Assert.Equal("Coronamus", prediction.SpeciesName);
        Assert.Equal("Lime", prediction.VariantName);
        Assert.True(prediction.IsPrediction);
        Assert.False(prediction.IsGenusIdentified);
        Assert.True(prediction.HasReward);
        Assert.False(bodySurvey.HasPredictionStatus);
        Assert.Equal("Test 1", bodySurvey.Heading);
        Assert.StartsWith("Estimated reward:\n", bodySurvey.RewardSummary);
        Assert.DoesNotContain(" CR", bodySurvey.RewardSummary);

        viewModel.UpdateCommanderCodexContext(
            new CommanderCodexData("fid", "Cmdr Test", 0, null, new Dictionary<long, CommanderCodexFirst>()),
            new CommanderCodexData(
                "fid",
                "Cmdr Test",
                18,
                "Inner Orion Spur",
                new Dictionary<long, CommanderCodexFirst>()
            ),
            18
        );
        prediction = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.True(prediction.IsGlobalRegionalFirst);
        Assert.False(prediction.IsCommanderFirst);
        Assert.False(prediction.IsRegionalFirst);
        Assert.True(prediction.IsHighlightedFirst);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.SystemMap });
        BiologySignalRewardBandViewModel candidateBand = Assert.Single(
            Assert.Single(viewModel.BiologySurvey.Bodies).RewardBands
        );
        Assert.True(candidateBand.IsPrediction);
        Assert.True(candidateBand.IsHighlighted);
        Assert.True(candidateBand.IsGlobalRegionalFirst);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.Fss });

        viewModel.DisableBioPredictions = true;

        BiologyOrganismRowViewModel genus = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.Equal("Aleoida", genus.DisplayName);
        Assert.False(genus.IsPrediction);
        Assert.True(genus.IsGenusIdentified);
        Assert.Equal("Reward pending identification", viewModel.BiologySurvey.RewardSummary);
    }

    [Fact]
    public void BiologySurveyUsesCanonnNonCommanderScanAsPrediction()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = true;
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );

        Assert.All(Assert.Single(viewModel.BiologySurvey!.Bodies).RewardBands, band => Assert.True(band.IsPrediction));

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [
                    new CanonnSurfaceBiologySignal(
                        "1",
                        "Aleoida Coronamus - Lime",
                        2310206,
                        new SurfaceCoordinate(1, 2),
                        false
                    ),
                ]
            )
        );

        BiologyBodyRowViewModel bodyRow = Assert.Single(viewModel.BiologySurvey.Bodies);
        BiologySignalRewardBandViewModel band = Assert.Single(bodyRow.RewardBands);
        Assert.True(band.IsPrediction);
        Assert.Equal(6_284_600, band.MinimumReward);
        Assert.Equal(band.MinimumReward, band.MaximumReward);
        Assert.True(bodyRow.HasPredictedReward);
        Assert.StartsWith("Estimated reward:", viewModel.BiologySurvey.RewardSummary);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.Fss });

        BiologyOrganismRowViewModel organism = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.Equal("Aleoida Coronamus - Lime", organism.DisplayName);
        Assert.True(organism.IsPrediction);
        Assert.Equal(6_284_600, organism.Reward);
    }

    [Fact]
    public void BiologySurveyUsesCanonnCommanderScanAsConfirmedSolid()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = true;
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );

        Assert.All(Assert.Single(viewModel.BiologySurvey!.Bodies).RewardBands, band => Assert.True(band.IsPrediction));

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [
                    new CanonnSurfaceBiologySignal(
                        "1",
                        "Aleoida Coronamus - Lime",
                        2310206,
                        new SurfaceCoordinate(1, 2),
                        true
                    ),
                ]
            )
        );

        BiologySignalRewardBandViewModel band = Assert.Single(
            Assert.Single(viewModel.BiologySurvey.Bodies).RewardBands
        );
        Assert.False(band.IsPrediction);
        Assert.Equal(6_284_600, band.MinimumReward);
        Assert.Equal(band.MinimumReward, band.MaximumReward);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.Fss });

        BiologyOrganismRowViewModel organism = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.Equal("Aleoida Coronamus - Lime", organism.DisplayName);
        Assert.False(organism.IsPrediction);
        Assert.Equal(6_284_600, organism.Reward);
    }

    [Fact]
    public void BiologySurveyKeepsLocalOrganicScanConfirmedWhenCanonnReportsUnscanned()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = true;
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
                Parse(
                    """{"event":"CodexEntry","SystemAddress":42,"BodyID":1,"EntryID":2310206,"Name_Localised":"Aleoida Coronamus - Lime","SubCategory":"$Codex_SubCategory_Organic_Structures;","Latitude":1,"Longitude":2}"""
                ),
                Parse(
                    """{"event":"ScanOrganic","ScanType":"Log","SystemAddress":42,"Body":1,"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida","Species":"$Codex_Ent_Aleoids_02_Name;","Species_Localised":"Aleoida Coronamus","Variant":"$Codex_Ent_Aleoids_02_L_Name;","Variant_Localised":"Aleoida Coronamus - Lime"}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );

        BiologySignalRewardBandViewModel beforeCanonn = Assert.Single(
            Assert.Single(viewModel.BiologySurvey!.Bodies).RewardBands
        );
        Assert.False(beforeCanonn.IsPrediction);

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [
                    new CanonnSurfaceBiologySignal(
                        "1",
                        "Aleoida Coronamus - Lime",
                        2310206,
                        new SurfaceCoordinate(1, 2),
                        false
                    ),
                ]
            )
        );

        BiologySignalRewardBandViewModel afterCanonn = Assert.Single(
            Assert.Single(viewModel.BiologySurvey.Bodies).RewardBands
        );
        Assert.False(afterCanonn.IsPrediction);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.Fss });
        BiologyOrganismRowViewModel organism = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.False(organism.IsPrediction);
    }

    [Fact]
    public void BiologySurveyUpgradesCanonnPredictionToCommanderScanOnSameEntry()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = true;
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [
                    new CanonnSurfaceBiologySignal(
                        "1",
                        "Aleoida Coronamus - Lime",
                        2310206,
                        new SurfaceCoordinate(1, 2),
                        false
                    ),
                ]
            )
        );
        Assert.True(Assert.Single(Assert.Single(viewModel.BiologySurvey!.Bodies).RewardBands).IsPrediction);

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [
                    new CanonnSurfaceBiologySignal(
                        "1",
                        "Aleoida Coronamus - Lime",
                        2310206,
                        new SurfaceCoordinate(1, 2),
                        true
                    ),
                ]
            )
        );

        BiologySignalRewardBandViewModel band = Assert.Single(
            Assert.Single(viewModel.BiologySurvey.Bodies).RewardBands
        );
        Assert.False(band.IsPrediction);
    }

    [Fact]
    public void BiologySurveyMergesCanonnSignalOntoLocalGenusOnlyOrganism()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.UseExternalData = true;
        viewModel.AutoShowPriorScans = true;
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );

        viewModel.UpdateCanonnSystemPoi(
            new CanonnSystemPoiResult(
                "Test",
                [
                    new CanonnSurfaceBiologySignal(
                        "1",
                        "Aleoida Coronamus - Lime",
                        2310206,
                        new SurfaceCoordinate(1, 2),
                        true
                    ),
                ]
            )
        );

        BiologySignalRewardBandViewModel band = Assert.Single(
            Assert.Single(viewModel.BiologySurvey!.Bodies).RewardBands
        );
        Assert.False(band.IsPrediction);
        Assert.Equal(6_284_600, band.MinimumReward);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.Fss });
        BiologyOrganismRowViewModel organism = Assert.Single(viewModel.BiologySurvey.Organisms);
        Assert.Equal("Aleoida Coronamus - Lime", organism.DisplayName);
        Assert.False(organism.IsPrediction);
    }

    [Fact]
    public void BiologySystemKeepsAlternativePredictionPipsBeyondSignalCount()
    {
        var criteria = new BiologyCriteriaCatalog([
            new BiologyCriteriaNode("Aleoida", "Arcus", "Yellow", [], [], false, null),
            new BiologyCriteriaNode("Bacterium", "Acies", "Lime", [], [], false, null),
        ]);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(
                Path.Combine(temporaryDirectory, "alternative-prediction-pips-ui-settings.json")
            ),
            biologyCriteria: criteria
        );
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0]}"""),
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":0,"StarType":"L","StellarMass":1,"Radius":695700000,"SurfaceTemperature":5000}"""
                ),
                Parse(PredictableAleoidaScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );

        BiologyBodyRowViewModel body = Assert.Single(viewModel.BiologySurvey!.Bodies);

        Assert.Equal(1, body.SignalCount);
        Assert.Equal(2, body.RewardBands.Count);
        Assert.All(body.RewardBands, band => Assert.True(band.IsPrediction));
        Assert.Single(body.SignalRewardBands);
        Assert.Single(body.AlternativeRewardBands);
        Assert.True(body.HasAlternativeRewardBands);
    }

    [Fact]
    public void BiologySystemPreservesSpoihaaeAlternativeGenusPipParity()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Location","StarSystem":"Spoihaae QY-Y d1-267","SystemAddress":9182513942803,"StarPos":[-9648.8125,-1474.8125,19577.9375]}"""
                ),
                Parse(
                    """{"event":"Scan","ScanType":"Detailed","BodyName":"Spoihaae QY-Y d1-267","BodyID":0,"StarSystem":"Spoihaae QY-Y d1-267","SystemAddress":9182513942803,"StarType":"F","StellarMass":1.2,"Radius":695700000,"SurfaceTemperature":6500,"SemiMajorAxis":0}"""
                ),
                Parse(
                    """{"event":"FSSBodySignals","BodyName":"Spoihaae QY-Y d1-267 7 d","BodyID":55,"SystemAddress":9182513942803,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":3}]}"""
                ),
                Parse(SpoihaaeBody7DScan),
                Parse(
                    """{"event":"FSSBodySignals","BodyName":"Spoihaae QY-Y d1-267 7 e","BodyID":56,"SystemAddress":9182513942803,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":3}]}"""
                ),
                Parse(SpoihaaeBody7EScan),
            ],
            new EliteStatus { GuiFocus = GuiFocus.SystemMap }
        );

        IReadOnlyList<BiologyBodyRowViewModel> bodies = viewModel.BiologySurvey!.Bodies;
        Assert.Equal(2, bodies.Count);
        AssertBodyPipParity(bodies.Single(body => body.BodyId == 55), 16_074_600, 1_849_000);
        AssertBodyPipParity(bodies.Single(body => body.BodyId == 56), 15_225_600, 1_000_000);
    }

    private static void AssertBodyPipParity(
        BiologyBodyRowViewModel body,
        long expectedMaximumReward,
        long expectedOverflowMaximum
    )
    {
        Assert.Equal(3, body.SignalCount);
        Assert.Equal(4, body.RewardBands.Count);
        Assert.Equal(3, body.SignalRewardBands.Count());
        BiologySignalRewardBandViewModel overflow = Assert.Single(body.AlternativeRewardBands);
        Assert.True(body.HasAlternativeRewardBands);
        Assert.Equal(4_352_400, body.MinimumReward);
        Assert.Equal(expectedMaximumReward, body.MaximumReward);
        Assert.Equal(1_000_000, overflow.MinimumReward);
        Assert.Equal(expectedOverflowMaximum, overflow.MaximumReward);
        Assert.True(overflow.IsPrediction);
    }

    [Fact]
    public void FssTuningStateMatchesLegacyScanAndIndicatorTransitions()
    {
        var now = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero);
        var viewModel = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json")),
            utcNow: () => now
        );
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse("""{"event":"FSSDiscoveryScan","SystemAddress":42,"BodyCount":4}"""),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":1,"StarType":"K","Parents":[{"Star":0}]}"""
                ),
            ],
            null
        );

        Assert.Equal(FssTuningDetectionState.Waiting, viewModel.FssTuningState);
        Assert.Equal("⏳", viewModel.FssTuningIndicator);
        FssTuningCaptureRequest waiting = Assert.IsType<FssTuningCaptureRequest>(
            viewModel.CreateFssTuningCaptureRequest()
        );
        viewModel.ApplyFssTuningAnalysis(
            waiting.Revision,
            new FssTuningAnalysis(FssTuningDetectionState.White, new FssPixelRegion(1, 1, 1, 1), 30, 0, null)
        );
        Assert.Equal(FssTuningDetectionState.White, viewModel.FssTuningState);
        Assert.Equal("⏳", viewModel.FssTuningIndicator);

        now = now.AddMilliseconds(300);
        viewModel.RefreshTransientState();
        Assert.False(viewModel.HasFssTuningIndicator);

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test 1","BodyID":2,"PlanetClass":"Rocky body","Parents":[{"Star":0}]}"""
                ),
            ],
            null
        );
        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test 2","BodyID":3,"PlanetClass":"Rocky body","Parents":[{"Star":0}]}"""
                ),
            ],
            null
        );
        Assert.Equal(FssTuningDetectionState.Skipped, viewModel.FssTuningState);
        FssTuningCaptureRequest skipped = Assert.IsType<FssTuningCaptureRequest>(
            viewModel.CreateFssTuningCaptureRequest()
        );

        viewModel.ApplyUpdate(
            [
                Parse(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test 2 A Ring","BodyID":4,"PlanetClass":"Rocky body","Parents":[{"Planet":2},{"Ring":3}]}"""
                ),
            ],
            null
        );
        Assert.Equal(skipped.Revision, viewModel.CreateFssTuningCaptureRequest()?.Revision);

        viewModel.ApplyFssTuningAnalysis(
            skipped.Revision,
            new FssTuningAnalysis(FssTuningDetectionState.Yellow, new FssPixelRegion(1, 1, 1, 1), 30, 8, null)
        );
        now = now.AddMilliseconds(300);
        viewModel.RefreshTransientState();
        Assert.Equal("📡", viewModel.FssTuningIndicator);

        viewModel.ApplyUpdate([], new EliteStatus { GuiFocus = GuiFocus.NoFocus });
        Assert.Equal(FssTuningDetectionState.None, viewModel.FssTuningState);
        Assert.Null(viewModel.CreateFssTuningCaptureRequest());
    }

    [Fact]
    public void FssTuningCapabilityStatusIsOnlyShownWhileEnabled()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.UpdateFssTuningDetectorStatus("Wayland capture unavailable.");

        Assert.True(viewModel.HasFssTuningDetectorStatus);
        viewModel.FssTuningDetectorEnabled = false;
        Assert.False(viewModel.HasFssTuningDetectorStatus);
        Assert.False(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"))
                .Load()
                .FssTuningDetector.Enabled
        );
    }

    [Fact]
    public void GuiFocusOverridesPhysicalModeForSurveyVisibility()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse("""{"event":"FSSDiscoveryScan","SystemAddress":42,"BodyCount":1,"NonBodyCount":0}"""),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus
            {
                Flags = StatusFlags.InMainShip | StatusFlags.Supercruise,
                GuiFocus = GuiFocus.InternalPanel,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );

        Assert.False(viewModel.ShouldShowBodyInfo);
        Assert.False(viewModel.ShouldShowBioSystem);
        Assert.False(viewModel.ShouldShowSystemStatus);
    }

    [Fact]
    public void ActiveBuildProjectsSuppressLegacySurveyOverlayGroup()
    {
        SystemSurveyViewModel viewModel = CreateViewModel();
        viewModel.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}"""),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}"""
                ),
            ],
            new EliteStatus
            {
                GuiFocus = GuiFocus.SystemMap,
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Test 1",
                },
            }
        );
        viewModel.SuppressForActiveBuildProjects = true;

        Assert.True(viewModel.ShouldShowBodyInfo);
        Assert.True(viewModel.ShouldShowBioSystem);

        viewModel.SetActiveBuildProjects(true);

        Assert.False(viewModel.ShouldShowBodyInfo);
        Assert.False(viewModel.ShouldShowBioSystem);
        Assert.True(viewModel.ShouldSuppressForActiveBuildProjects);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private SystemSurveyViewModel CreateViewModel(RegionalCodexCandidateCatalog? regionalCodexCandidates = null)
    {
        return new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json")),
            regionalCodexCandidates: regionalCodexCandidates
        );
    }

    private static JournalEventEnvelope Parse(string json)
    {
        bool success = JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? journalEvent, out string? error);
        Assert.True(success, error);
        return Assert.IsType<JournalEventEnvelope>(journalEvent);
    }

    private const string TerraformableScan = """
        {
          "event":"Scan",
          "ScanType":"Detailed",
          "SystemAddress":42,
          "BodyName":"Test 1",
          "BodyID":1,
          "TerraformState":"Terraformable",
          "PlanetClass":"High metal content body",
          "MassEM":1.2,
          "DistanceFromArrivalLS":100,
          "Landable":true,
          "WasDiscovered":false,
          "WasMapped":false
        }
        """;

    private const string BodyInformationScan = """
        {
          "event":"Scan",
          "ScanType":"Detailed",
          "StarSystem":"Test",
          "SystemAddress":42,
          "BodyName":"Test 1",
          "BodyID":1,
          "DistanceFromArrivalLS":123.4,
          "TerraformState":"Terraformable",
          "PlanetClass":"High metal content body",
          "Atmosphere":"thin carbon dioxide atmosphere",
          "AtmosphereType":"CarbonDioxide",
          "AtmosphereComposition":[
            {"Name":"CarbonDioxide","Percent":99.0},
            {"Name":"SulphurDioxide","Percent":1.0}
          ],
          "Volcanism":"minor silicate vapour geysers volcanism",
          "MassEM":1.2,
          "Radius":6000000,
          "SurfaceGravity":12.0,
          "SurfaceTemperature":300,
          "SurfacePressure":1000,
          "Landable":true,
          "Materials":[
            {"Name":"iron","Percent":20.0},
            {"Name":"yttrium","Percent":1.0}
          ],
          "Rings":[
            {"Name":"Test 1 A Ring","RingClass":"eRingClass_Rocky","InnerRad":1,"OuterRad":2}
          ],
          "WasDiscovered":false,
          "WasMapped":false,
          "WasFootfalled":false
        }
        """;

    private const string PredictableAleoidaScan = """
        {
          "event":"Scan",
          "ScanType":"Detailed",
          "StarSystem":"Test",
          "SystemAddress":42,
          "BodyName":"Test 1",
          "BodyID":1,
          "Parents":[{"Star":0}],
          "DistanceFromArrivalLS":500,
          "PlanetClass":"Rocky body",
          "Atmosphere":"thin carbon dioxide atmosphere",
          "AtmosphereType":"CarbonDioxide",
          "AtmosphereComposition":[
            {"Name":"CarbonDioxide","Percent":100}
          ],
          "Volcanism":"",
          "MassEM":0.1,
          "Radius":6000000,
          "SurfaceGravity":2,
          "SurfaceTemperature":185,
          "SurfacePressure":3000,
          "SemiMajorAxis":100000,
          "Landable":true,
          "Materials":[{"Name":"Iron","Percent":20}]
        }
        """;

    private const string SpoihaaeBody7DScan = """
        {
          "event":"Scan",
          "ScanType":"Detailed",
          "BodyName":"Spoihaae QY-Y d1-267 7 d",
          "BodyID":55,
          "Parents":[{"Null":54},{"Planet":48},{"Star":0}],
          "StarSystem":"Spoihaae QY-Y d1-267",
          "SystemAddress":9182513942803,
          "DistanceFromArrivalLS":1696.060364,
          "PlanetClass":"Rocky body",
          "Atmosphere":"thin carbon dioxide atmosphere",
          "AtmosphereType":"CarbonDioxide",
          "AtmosphereComposition":[
            {"Name":"CarbonDioxide","Percent":99.009911},
            {"Name":"SulphurDioxide","Percent":0.990099}
          ],
          "Volcanism":"",
          "SurfaceGravity":0.727877,
          "SurfaceTemperature":161.964722,
          "SurfacePressure":1041.205200,
          "Landable":true,
          "Materials":[
            {"Name":"iron","Percent":19.515636},
            {"Name":"sulphur","Percent":19.145538},
            {"Name":"carbon","Percent":16.099415},
            {"Name":"nickel","Percent":14.760810},
            {"Name":"phosphorus","Percent":10.307120},
            {"Name":"chromium","Percent":8.776830},
            {"Name":"germanium","Percent":5.661762},
            {"Name":"arsenic","Percent":2.532017},
            {"Name":"niobium","Percent":1.333790},
            {"Name":"tin","Percent":1.169078},
            {"Name":"technetium","Percent":0.697996}
          ],
          "SemiMajorAxis":5678971.827030
        }
        """;

    private const string SpoihaaeBody7EScan = """
        {
          "event":"Scan",
          "ScanType":"Detailed",
          "BodyName":"Spoihaae QY-Y d1-267 7 e",
          "BodyID":56,
          "Parents":[{"Null":54},{"Planet":48},{"Star":0}],
          "StarSystem":"Spoihaae QY-Y d1-267",
          "SystemAddress":9182513942803,
          "DistanceFromArrivalLS":1696.087102,
          "PlanetClass":"Rocky body",
          "Atmosphere":"thin carbon dioxide atmosphere",
          "AtmosphereType":"CarbonDioxide",
          "AtmosphereComposition":[
            {"Name":"CarbonDioxide","Percent":99.009911},
            {"Name":"SulphurDioxide","Percent":0.990099}
          ],
          "Volcanism":"",
          "SurfaceGravity":0.681229,
          "SurfaceTemperature":160.884781,
          "SurfacePressure":912.025330,
          "Landable":true,
          "Materials":[
            {"Name":"iron","Percent":19.078423},
            {"Name":"sulphur","Percent":18.716614},
            {"Name":"carbon","Percent":15.738734},
            {"Name":"nickel","Percent":14.430120},
            {"Name":"phosphorus","Percent":10.076207},
            {"Name":"manganese","Percent":7.879194},
            {"Name":"germanium","Percent":5.534920},
            {"Name":"zinc","Percent":5.184801},
            {"Name":"antimony","Percent":1.170493},
            {"Name":"tin","Percent":1.142887},
            {"Name":"tungsten","Percent":1.047597}
          ],
          "SemiMajorAxis":6911848.187447
        }
        """;

    /// <summary>Flight status must not replace unchanged lists bound by the survey overlay panels.</summary>
    [Theory]
    [InlineData("Fss")]
    [InlineData("LastFssRewards")]
    [InlineData("Dss")]
    [InlineData("BiologicalBodies")]
    [InlineData("BiologyBodies")]
    [InlineData("OrganismGroups")]
    [InlineData("Signals")]
    [InlineData("Materials")]
    [InlineData("Atmosphere")]
    [InlineData("Rings")]
    public void OverlayRefreshRetainsUnchangedSurveyRows(string list)
    {
        SystemSurveyViewModel model = CreateViewModel();
        var status = new EliteStatus
        {
            BodyName = "Test 1",
            Flags = StatusFlags.HasLatLong,
            PlanetRadius = 6000000,
            Heading = 90,
            GuiFocus = list == "BiologyBodies" ? GuiFocus.SystemMap : GuiFocus.NoFocus,
        };
        model.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse(BodyInformationScan),
                Parse(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                ),
            ],
            status
        );
        if (list != "Dss")
        {
            model.ApplyUpdate(
                [Parse("""{"event":"SAAScanComplete","SystemAddress":42,"BodyName":"Test 1","BodyID":1}""")],
                null
            );
        }

        object before = ReadOverlayRows(model, list);
        Assert.NotEmpty(Assert.IsType<IEnumerable>(before, exactMatch: false));
        model.ApplyUpdate([], status with { Heading = 180 });
        Assert.Same(before, ReadOverlayRows(model, list));
        Assert.Equal(180, model.CurrentStatus!.Heading);
    }

    private static object ReadOverlayRows(SystemSurveyViewModel model, string list) =>
        list switch
        {
            "Fss" => model.FssBodies,
            "LastFssRewards" => model.LastFssBiologyRewardBands,
            "Dss" => model.DssBodies,
            "BiologicalBodies" => model.BiologicalBodies,
            "BiologyBodies" => model.BiologySurveyDisplay.Bodies,
            "OrganismGroups" => model.BiologySurveyDisplay.OrganismGroups,
            "Signals" => model.BiologyStatus!.Signals,
            "Materials" => model.BodyInformationDisplay.Materials,
            "Atmosphere" => model.BodyInformationDisplay.AtmosphereComposition,
            "Rings" => model.BodyInformationDisplay.Rings,
            _ => throw new ArgumentOutOfRangeException(nameof(list)),
        };
}
