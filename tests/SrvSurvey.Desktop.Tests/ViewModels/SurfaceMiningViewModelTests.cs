using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Mining;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class SurfaceMiningViewModelTests : IDisposable
{
    private static readonly string[] ExpectedResourceNames = ["helium", "helium", "thortveitite"];
    private static readonly double[] ExpectedResourceDistances = [150, 2_350, 149];
    private static readonly bool[] ExpectedResourceNearStates = [false, false, true];
    private readonly string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-mining-{Guid.NewGuid():N}");
    private static SurfaceSurveySessionContext Session => new("F123", "Test", "Test", 42, null);

    // At this body radius, .001 degrees of latitude is 17.5 m.
    [Fact]
    public async Task NhoePickupClearsOnlyTheNearestRigInReach()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root)) { UseNhoeRigs = true };
        Task MoveTo(double latitude) =>
            mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = latitude }, "mev_rhino");
        await MoveTo(0);
        await mining.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103));
        await mining.ApplyNhoeRigAsync(new(2500, 10, 677351322, 0x105));
        Assert.Single(mining.Rigs, rig => rig.IsSet);
        SurfaceCoordinate first = mining.Rigs[0].Marker!.Location;
        await MoveTo(.02);
        await mining.ApplyNhoeRigAsync(new(7000, 20, 1588410310, 0x103));
        Assert.Equal(2, mining.Rigs.Count(rig => rig.IsSet));
        Assert.Equal(first, mining.Rigs[0].Marker!.Location);

        // A rig nobody tracked, picked up out of reach of both markers.
        await MoveTo(.01);
        await mining.ApplyNhoeRigAsync(new(8000, 99, 138697363, 0x107));
        Assert.Equal(2, mining.Rigs.Count(rig => rig.IsSet));

        // Position decides, even when the object ID points at the other rig.
        await MoveTo(.0215);
        await mining.ApplyNhoeRigAsync(new(9000, 10, 138697363, 0x107));
        Assert.Equal(1, Assert.Single(mining.Rigs, rig => rig.IsSet).Number);

        // A marker restored from disk has no object ID to match.
        using var reloaded = new SurfaceMiningViewModel(new SystemSurfaceStore(root)) { UseNhoeRigs = true };
        await reloaded.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .0015 }, "mev_rhino");
        Assert.False(Assert.Single(reloaded.Rigs, rig => rig.IsSet).CanCollect);
        await reloaded.ApplyNhoeRigAsync(new(9500, 77, 138697363, 0x107));
        Assert.DoesNotContain(reloaded.Rigs, rig => rig.IsSet);
    }

    // Elite accepted two rigs 55 m apart, and gave the second one the object ID of a rig already gone.
    [Theory]
    [InlineData(20)]
    [InlineData(10)]
    public async Task NhoeMarksEveryDropAtOnceEvenBesideAnotherMarker(ulong secondObject)
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root)) { UseNhoeRigs = true };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .00315 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(9000, secondObject, 1588410310, 0x103));
        Assert.Equal(2, mining.Rigs.Count(rig => rig.IsSet));
        SurfaceCoordinate second = mining.Rigs[1].Marker!.Location;

        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .006 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(20000, secondObject, 677351322, 0x105));
        Assert.Equal(2, mining.Rigs.Count(rig => rig.IsSet));
        Assert.Equal(second, mining.Rigs[1].Marker!.Location);

        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .0042 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(30000, secondObject, 138697363, 0x107));
        Assert.Equal(1, Assert.Single(mining.Rigs, rig => rig.IsSet).Number);
    }

    // SrvSurvey can start after a rig is dropped but before it finishes unpacking, so it never sees Spawned.
    [Theory]
    [InlineData(null, 1, 0)]
    [InlineData(0d, 1, 0)]
    [InlineData(.0029, 1, 1)]
    [InlineData(.0058, 2, 1)]
    public async Task NhoeUnpackWithoutADropAddsAMarkerOnlyWhenNoneIsNearby(
        double? savedLatitude,
        int unpacked,
        int afterPickup
    )
    {
        var store = new SystemSurfaceStore(root);
        if (savedLatitude is { } latitude)
        {
            using var earlier = new SurfaceMiningViewModel(store);
            EliteStatus parked = Status() with { Latitude = latitude };
            await earlier.ApplyUpdateAsync(Session, Snapshot(), parked, "mev_rhino");
            Assert.True(await earlier.ToggleRigAsync(1));
        }
        using var mining = new SurfaceMiningViewModel(store) { UseNhoeRigs = true };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(1000, 10, 677351322, 0x105));
        Assert.Equal(unpacked, mining.Rigs.Count(rig => rig.IsSet));

        // Out of reach of every marker, only a rig linked by its object ID can still be cleared.
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .02 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(9000, 10, 138697363, 0x107));
        Assert.Equal(afterPickup, mining.Rigs.Count(rig => rig.IsSet));
    }

    [Fact]
    public async Task NhoeUnpackLinksTheRigBesideTheRhinoWhenTwoMarkersAreNearby()
    {
        var store = new SystemSurfaceStore(root);
        EliteStatus besideSecond = Status() with { Latitude = .00315 };
        using (var earlier = new SurfaceMiningViewModel(store) { UseNhoeRigs = true })
        {
            await earlier.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
            await earlier.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103));
            await earlier.ApplyUpdateAsync(Session, Snapshot(), besideSecond, "mev_rhino");
            await earlier.ApplyNhoeRigAsync(new(9000, 20, 1588410310, 0x103));
        }
        using var mining = new SurfaceMiningViewModel(store) { UseNhoeRigs = true };
        await mining.ApplyUpdateAsync(Session, Snapshot(), besideSecond, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(10000, 20, 677351322, 0x105));
        Assert.Equal(2, mining.Rigs.Count(rig => rig.IsSet));

        // Out of reach of both, only the linked object ID can choose the marker.
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .02 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(20000, 20, 138697363, 0x107));
        Assert.Equal(1, Assert.Single(mining.Rigs, rig => rig.IsSet).Number);
    }

    [Fact]
    public async Task NhoeUnpackKeepsTheLinkOfARigThatIsAlreadyTracked()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root)) { UseNhoeRigs = true };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .00315 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(9000, 20, 1588410310, 0x103));
        await mining.ApplyNhoeRigAsync(new(10000, 30, 677351322, 0x105));

        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .02 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(20000, 20, 138697363, 0x107));
        Assert.Equal(1, Assert.Single(mining.Rigs, rig => rig.IsSet).Number);
    }

    [Fact]
    public async Task NhoeUnpackMarksARigWhoseReusedObjectIdWasDroppedWithNoFreeSlot()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root)) { UseNhoeRigs = true };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103));
        for (int number = 2; number <= 6; number++)
        {
            await mining.ToggleRigAsync(number);
        }
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .02 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(9000, 10, 1588410310, 0x103));
        await mining.ToggleRigAsync(2);

        await mining.ApplyNhoeRigAsync(new(20000, 10, 677351322, 0x105));

        Assert.All(mining.Rigs, rig => Assert.True(rig.IsSet));
        Assert.InRange(mining.Rigs[1].Marker!.DistanceMeters, 0, 10);
    }

    [Fact]
    public async Task NhoePickupClearsTheLinkedRigAfterLeavingTheRhino()
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store) { UseNhoeRigs = true };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103));
        EliteStatus outside = Status() with { Flags = StatusFlags.HasLatLong };
        await mining.ApplyUpdateAsync(Session, Snapshot(), outside, null);
        await mining.ApplyNhoeRigAsync(new(2000, 99, 138697363, 0x107));
        Assert.NotEmpty((await store.LoadBodyAsync(mining.DetectionContext!)).Snapshot!.Bookmarks);
        await mining.ApplyNhoeRigAsync(new(3000, 10, 138697363, 0x107));
        Assert.Empty((await store.LoadBodyAsync(mining.DetectionContext!)).Snapshot!.Bookmarks);
    }

    [Fact]
    public async Task NhoePickupStillClearsTheDroppedRigAfterDrivingOutOfReach()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root)) { UseNhoeRigs = true };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .01 }, "mev_rhino");
        await mining.ApplyNhoeRigAsync(new(4000, 10, 138697363, 0x107));
        Assert.DoesNotContain(mining.Rigs, rig => rig.IsSet);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoordinateOrHeadingMotionFreezesAdditionsAndRemovals(bool translate)
    {
        var clock = new TestClock();
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root), detectionTimeProvider: clock);
        mining.Detection.Enabled = true;
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        clock.Advance(1);
        await mining.ToggleRigAsync(1);
        SurfaceCoordinate location = mining.Rigs[0].Marker!.Location;
        MiningBarState[] wrong =
        [
            MiningBarState.Absent,
            MiningBarState.Unknown,
            MiningBarState.Unknown,
            MiningBarState.Present,
            MiningBarState.Unknown,
            MiningBarState.Unknown,
        ];
        for (int i = 1; i <= 8; i++)
        {
            clock.Advance(.5);
            EliteStatus moved = translate ? Status() with { Latitude = .0001 * i } : Status() with { Heading = i * 10 };
            await mining.ApplyUpdateAsync(Session, Snapshot(), moved, "mev_rhino");
            await mining.ApplyDetectedRigsAsync(wrong, mining.DetectionContext!, mining.Detection.Settings);
            Assert.True(mining.Rigs[0].IsSet);
            Assert.Equal(location, mining.Rigs[0].Marker!.Location);
            Assert.False(mining.Rigs[3].IsSet);
        }
        clock.Advance(.5);
        await mining.ApplyDetectedRigsAsync(wrong, mining.DetectionContext!, mining.Detection.Settings);
        Assert.True(mining.Rigs[0].IsSet);
        Assert.False(mining.Rigs[3].IsSet);
        clock.Advance(.5);
        MiningBarState[] corrected =
        [
            MiningBarState.Present,
            MiningBarState.Present,
            MiningBarState.Unknown,
            MiningBarState.Absent,
            MiningBarState.Unknown,
            MiningBarState.Unknown,
        ];
        await mining.ApplyDetectedRigsAsync(corrected, mining.DetectionContext!, mining.Detection.Settings);
        Assert.Equal(location, mining.Rigs[0].Marker!.Location);
        Assert.True(mining.Rigs[1].IsSet);
        Assert.False(mining.Rigs[3].IsSet);
    }

    [Fact]
    public async Task DetectedRigsPersistImmediatelyKeepTheirLocationAndClearOnlyAfterSustainedEmpty()
    {
        var clock = new TestClock();
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store, detectionTimeProvider: clock);
        mining.Detection.Enabled = true;
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        clock.Advance(1);
        async Task Apply(MiningBarState first, MiningBarState second)
        {
            IReadOnlyList<MiningBarState> states = mining.Detection.Apply(
                new(
                    [
                        first,
                        second,
                        MiningBarState.Unknown,
                        MiningBarState.Unknown,
                        MiningBarState.Unknown,
                        MiningBarState.Unknown,
                    ],
                    0,
                    0
                )
            );
            await mining.ApplyDetectedRigsAsync(states, mining.DetectionContext!, mining.Detection.Settings);
        }
        await Apply(MiningBarState.Present, MiningBarState.Present);
        Assert.True(mining.Rigs[0].IsSet);
        Assert.True(mining.Rigs[1].IsSet);
        SurfaceCoordinate original = mining.Rigs[0].Marker!.Location;
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .01 }, "mev_rhino");
        await Apply(MiningBarState.Present, MiningBarState.Present);
        Assert.Equal(original, mining.Rigs[0].Marker!.Location);
        await Apply(MiningBarState.Absent, MiningBarState.Unknown);
        for (int i = 0; i < 5; i++)
        {
            clock.Advance(.5);
            await Apply(MiningBarState.Absent, MiningBarState.Unknown);
        }
        Assert.True(mining.Rigs[0].IsSet);
        await Apply(MiningBarState.Unknown, MiningBarState.Unknown);
        clock.Advance(1);
        await Apply(MiningBarState.Absent, MiningBarState.Unknown);
        for (int i = 0; i < 5; i++)
        {
            clock.Advance(.5);
            await Apply(MiningBarState.Absent, MiningBarState.Unknown);
        }
        Assert.True(mining.Rigs[0].IsSet);
        clock.Advance(.5);
        await Apply(MiningBarState.Absent, MiningBarState.Unknown);
        Assert.False(mining.Rigs[0].IsSet);
        Assert.True(mining.Rigs[1].IsSet);
        using var reloaded = new SurfaceMiningViewModel(store);
        await reloaded.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.False(reloaded.Rigs[0].IsSet);
        Assert.True(reloaded.Rigs[1].IsSet);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task DetectionDoesNotWriteWhenDisabledCalibratingOrContextChanged(
        bool enabled,
        bool calibrating,
        bool changedContext
    )
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        mining.Detection.Enabled = enabled;
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        SystemSurfaceContext context = mining.DetectionContext!;
        mining.Detection.IsCalibrating = calibrating;
        if (changedContext)
        {
            await mining.ApplyUpdateAsync(Session with { FrontierId = "F456" }, Snapshot(), Status(), "mev_rhino");
        }

        await mining.ApplyDetectedRigsAsync(
            Enumerable.Repeat(MiningBarState.Present, 6).ToArray(),
            context,
            mining.Detection.Settings
        );
        Assert.All(mining.Rigs, rig => Assert.False(rig.IsSet));
    }

    private sealed class TestClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => ticks;

        internal void Advance(double seconds) => ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }

    [Fact]
    public async Task NamedResourcesTrackEveryLocationWithoutBiologyOrRigSlots()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        SurfaceRadarMarkerViewModel Resource(
            string name,
            double distance,
            double bearing = 20,
            SurfaceRadarMarkerKind kind = SurfaceRadarMarkerKind.Bookmark
        ) =>
            new()
            {
                Name = name,
                Kind = kind,
                DistanceMeters = distance,
                RelativeBearingDegrees = bearing,
                Location = new(0, distance / 1_000_000 * 180 / Math.PI),
                IsActive = false,
            };
        SurfaceRadarMarkerViewModel[] bookmarks =
        [
            Resource("thortveitite", 149),
            Resource("helium", 2_350),
            Resource("helium", 150),
            Resource("#1", 12),
            Resource("$Codex_Ent_Bacterial_Genus_Name;", 45),
            Resource("Bacterium", 45),
            Resource("organic", 50, kind: SurfaceRadarMarkerKind.ActiveSample),
        ];
        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status(),
            "mev_rhino",
            mapPresentation: new SurfaceMiningMapPresentation(bookmarks)
        );
        Assert.Equal(ExpectedResourceNames, mining.Resources.Select(resource => resource.Name));
        Assert.Equal(ExpectedResourceDistances, mining.Resources.Select(resource => resource.Marker.DistanceMeters));
        Assert.Equal(ExpectedResourceNearStates, mining.Resources.Select(resource => resource.IsNear));
        Assert.All(mining.Rigs, rig => Assert.False(rig.IsSet));
        Assert.All(
            mining.Resources,
            resource =>
            {
                Assert.True(resource.Marker.IsActive);
                Assert.Equal(70, resource.Marker.RadiusMeters);
                Assert.Contains(resource.Marker, mining.RadarMarkers);
            }
        );
        IReadOnlyList<MiningResourceViewModel> original = mining.Resources;
        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status(),
            "mev_rhino",
            mapPresentation: new SurfaceMiningMapPresentation(bookmarks)
        );
        Assert.Same(original, mining.Resources);

        await mining.ToggleRigAsync(1);
        Assert.Equal(3, mining.Resources.Count);
        Assert.True(mining.Rigs[0].IsSet);
        Assert.True(JournalEventEnvelope.TryParse("""{"event":"DockSRV"}""", out JournalEventEnvelope? dock, out _));
        await mining.ClearRigsOnShipBoardingAsync([dock!], Session.FrontierId);
        Assert.Equal(3, mining.Resources.Count);
        Assert.All(mining.Rigs, rig => Assert.False(rig.IsSet));

        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status(),
            "mev_rhino",
            mapPresentation: new SurfaceMiningMapPresentation([Resource("helium", 10, 270)])
        );
        MiningResourceViewModel updated = Assert.Single(mining.Resources);
        Assert.True(updated.IsNear);
        Assert.Equal("10 m", updated.DistanceText);
        Assert.Equal(270, updated.Bearing);

        await mining.ApplyUpdateAsync(
            null,
            Snapshot(),
            Status(),
            "mev_rhino",
            mapPresentation: new SurfaceMiningMapPresentation(bookmarks)
        );
        Assert.Empty(mining.Resources);
        Assert.False(mining.HasResources);
    }

    [Theory]
    [InlineData(3999, false)]
    [InlineData(4001, true)]
    [InlineData(4499, true)]
    public async Task RigRangeWarningUsesFarthestRigAndClearsOnReturn(double distance, bool expected)
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.False(mining.ShouldShowRigWarning);
        await mining.ToggleRigAsync(1);
        // The saved rig is 7 m behind the cockpit; vehicle centre is 4 m behind.
        EliteStatus moved = Status() with
        {
            Latitude = (distance - 3) / 1_000_000 * 180 / Math.PI,
        };
        await mining.ApplyUpdateAsync(Session, Snapshot(), moved, "mev_rhino");
        await mining.ToggleRigAsync(2);
        Assert.InRange(mining.Rigs[0].Marker!.DistanceMeters, distance - .01, distance + .01);
        Assert.True(mining.Rigs[1].CanCollect);
        Assert.Equal(expected, mining.ShouldShowRigWarning);
        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status() with
            {
                Latitude = moved.Latitude / 2,
            },
            "mev_rhino"
        );
        Assert.False(mining.ShouldShowRigWarning);
        await mining.ApplyUpdateAsync(Session, Snapshot(), moved, "mev_rhino");
        await mining.ToggleRigAsync(1);
        Assert.False(mining.ShouldShowRigWarning);
    }

    [Theory]
    [InlineData("mev_rhino", true, false, true)]
    [InlineData("testbuggy", true, false, false)]
    [InlineData("combat_multicrew_srv_01", true, false, false)]
    [InlineData("lander01", true, false, false)]
    [InlineData("mev_rhino", false, true, false)]
    [InlineData("mev_rhino", true, true, false)]
    [InlineData("mev_rhino", false, false, false)]
    public async Task RigRangeWarningIsExclusiveToAboardRhino(string srvType, bool inSrv, bool onFoot, bool expected)
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        EliteStatus moved = Status() with
        {
            Latitude = .25,
            Flags = StatusFlags.HasLatLong | (inSrv ? StatusFlags.InSrv : StatusFlags.InMainShip),
            Flags2 = onFoot ? StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet : 0,
        };
        await mining.ApplyUpdateAsync(Session, Snapshot(), moved, srvType);
        Assert.Equal(expected, mining.ShouldShowRigWarning);
        await mining.ApplyUpdateAsync(null, Snapshot(), moved, srvType);
        Assert.False(mining.ShouldShowRigWarning);
    }

    [Theory]
    [InlineData(true, "mev_rhino", 4499, 2)]
    [InlineData(true, "mev_rhino", 4501, 1)]
    [InlineData(false, "mev_rhino", 4501, 2)]
    [InlineData(true, "testbuggy", 4501, 2)]
    public async Task DrivingTheRhinoPastTheRigLimitClearsOnlyTheRigsLeftBehind(
        bool autoClear,
        string srvType,
        double distance,
        int remaining
    )
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store) { AutoClearRigsOnShipBoarding = autoClear };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .1 }, "mev_rhino");
        await mining.ToggleRigAsync(2);
        // The saved rig is 7 m behind the cockpit; vehicle centre is 4 m behind.
        EliteStatus moved = Status() with
        {
            Latitude = (distance - 3) / 1_000_000 * 180 / Math.PI,
        };
        await mining.ApplyUpdateAsync(Session, Snapshot(), moved, srvType);

        using var reloaded = new SurfaceMiningViewModel(store) { AutoClearRigsOnShipBoarding = false };
        await reloaded.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Equal(remaining, reloaded.Rigs.Count(rig => rig.IsSet));
        Assert.True(reloaded.Rigs[1].IsSet);
    }

    [Fact]
    public async Task RigDroppedWhileLostRigsAreClearingTakesAFreedSlot()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root)) { UseNhoeRigs = true };
        for (int number = 1; number <= 6; number++)
        {
            EliteStatus parked = Status() with { Latitude = number * .01 };
            await mining.ApplyUpdateAsync(Session, Snapshot(), parked, "mev_rhino");
            Assert.True(await mining.ToggleRigAsync(number));
        }

        Task drop = Task.CompletedTask;
        await DriveOutOfRangeAsync(
            mining,
            () => mining.Rigs.All(rig => rig.IsSet),
            () => drop = mining.ApplyNhoeRigAsync(new(1000, 10, 1588410310, 0x103))
        );
        await drop;

        MiningRigViewModel rig = Assert.Single(mining.Rigs, rig => rig.IsSet);
        Assert.InRange(rig.Marker!.DistanceMeters, 0, 10);
    }

    [Fact]
    public async Task FailureWhileClearingLostRigsKeepsOnlyTheMarkersStillOnDisk()
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .01 }, "mev_rhino");
        await mining.ToggleRigAsync(2);
        string path = (await store.LoadBodyAsync(mining.DetectionContext!)).Path;

        await DriveOutOfRangeAsync(mining, () => !mining.Rigs[0].IsSet, () => File.WriteAllText(path, "{"));

        Assert.StartsWith("Rig locations could not be cleared", mining.StatusText, StringComparison.Ordinal);
        Assert.Equal(2, Assert.Single(mining.Rigs, rig => rig.IsSet).Number);
    }

    /// <summary>Drives past the rig limit and runs an action at the first refresh that matches a condition.</summary>
    private static async Task DriveOutOfRangeAsync(SurfaceMiningViewModel mining, Func<bool> condition, Action action)
    {
        bool ran = false;
        mining.PropertyChanged += (_, _) =>
        {
            if (!ran && condition())
            {
                ran = true;
                action();
            }
        };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = .4 }, "mev_rhino");
        Assert.True(ran);
    }

    [Fact]
    public async Task RigShortcutPersistsOffsetLocationAndTogglesOnlyItsSlot()
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.True(mining.ShouldShow);
        Assert.Equal(6, mining.Rigs.Count);
        Assert.All(mining.Rigs, rig => Assert.False(rig.IsSet));
        Assert.True(await mining.ToggleRigAsync(1));
        Assert.True(await mining.ToggleRigAsync(6));
        MiningRigViewModel rig = Assert.Single(mining.Rigs, rig => rig.Number == 1);
        Assert.True(rig.CanCollect);
        Assert.InRange(rig.Marker!.DistanceMeters, 2.99, 3.01);
        Assert.InRange(SurfaceNavigation.GetDistance(new(0, 0), rig.Marker.Location, 1_000_000), 6.99, 7.01);
        Assert.Equal(78, rig.Marker.RadiusMeters);
        IReadOnlyList<MiningRigViewModel> rows = mining.Rigs;
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Same(rows, mining.Rigs);

        using var reloaded = new SurfaceMiningViewModel(store);
        await reloaded.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Equal(2, reloaded.Rigs.Count(rig => rig.IsSet));
        Assert.True(await reloaded.ToggleRigAsync(1));
        Assert.False(reloaded.Rigs[0].IsSet);
        Assert.True(reloaded.Rigs[5].IsSet);
        await reloaded.ApplyUpdateAsync(Session with { FrontierId = "F456" }, Snapshot(), Status(), "mev_rhino");
        Assert.All(reloaded.Rigs, rig => Assert.False(rig.IsSet));
    }

    [Theory]
    [InlineData("mev_rhino", true, true)]
    [InlineData("MEV_RHINO", true, true)]
    [InlineData("testbuggy", true, false)]
    [InlineData("mev_rhino", false, false)]
    [InlineData(null, true, false)]
    public async Task AutomaticVisibilityAndShortcutsRequireActiveRhino(string? srv, bool inSrv, bool expected)
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        EliteStatus status = Status() with
        {
            Flags = StatusFlags.HasLatLong | (inSrv ? StatusFlags.InSrv : StatusFlags.None),
        };
        await mining.ApplyUpdateAsync(Session, Snapshot(), status, srv);
        Assert.Equal(expected, mining.ShouldShow);
        Assert.Equal(expected, await mining.ToggleRigAsync(2));
        await mining.ApplyUpdateAsync(null, Snapshot(), status, srv);
        Assert.False(mining.ShouldShow);
        Assert.Empty(mining.RadarMarkers);
    }

    [Theory]
    [InlineData("mev_rhino", true, 0, true)]
    [InlineData("mev_rhino", true, 1, false)]
    [InlineData("mev_rhino", true, 2, false)]
    [InlineData("mev_rhino", true, 3, false)]
    [InlineData("mev_rhino", true, 4, false)]
    [InlineData("mev_rhino", true, 9, false)]
    [InlineData("mev_rhino", false, 0, false)]
    [InlineData("testbuggy", true, 0, false)]
    [InlineData(null, true, 0, false)]
    public async Task HudAnalysisRequiresRhinoCockpitWithoutAnOpenPanel(
        string? srv,
        bool inSrv,
        int focus,
        bool expected
    )
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        EliteStatus status = Status() with
        {
            Flags = StatusFlags.HasLatLong | (inSrv ? StatusFlags.InSrv : StatusFlags.None),
            GuiFocus = (GuiFocus)focus,
        };
        await mining.ApplyUpdateAsync(Session, Snapshot(), status, srv);
        Assert.Equal(expected, mining.CanDetectRigs);
        await mining.ApplyUpdateAsync(null, Snapshot(), status, srv);
        Assert.False(mining.CanDetectRigs);
    }

    [Fact]
    public async Task DisembarkedRhinoRemainsTrackableAndRigPlacementRequiresBeingAboard()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        Assert.False(mining.HasRhinoTracker);
        var parked = new SurfaceRadarMarkerViewModel
        {
            Kind = SurfaceRadarMarkerKind.Srv,
            Name = "SRV",
            Location = new(0, 0),
            DistanceMeters = 100,
            RelativeBearingDegrees = 270,
        };
        EliteStatus onFoot = Status() with
        {
            Flags = StatusFlags.HasLatLong,
            Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet,
        };
        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            onFoot,
            null,
            new SurfaceMiningMapPresentation([parked]),
            parkedSrvType: "mev_rhino"
        );
        Assert.True(mining.ShouldShow);
        Assert.True(mining.HasRhinoTracker);
        Assert.Equal(270, mining.RhinoBearing);
        Assert.Same(parked, mining.RhinoMarker);
        Assert.Contains(parked, mining.RadarMarkers);
        // On foot the observer is the player, without the 4 m cockpit offset.
        Assert.InRange(mining.Rigs[0].Marker!.DistanceMeters, 6.99, 7.01);
        Assert.False(await mining.ToggleRigAsync(1));
        Assert.True(mining.Rigs[0].IsSet);

        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status(),
            "mev_rhino",
            new SurfaceMiningMapPresentation([parked])
        );
        Assert.True(mining.ShouldShow);
        Assert.False(mining.HasRhinoTracker);
        Assert.DoesNotContain(parked, mining.RadarMarkers);
        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            onFoot,
            null,
            new SurfaceMiningMapPresentation([parked]),
            parkedSrvType: "testbuggy"
        );
        Assert.False(mining.ShouldShow);
        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            onFoot,
            null,
            new SurfaceMiningMapPresentation([]),
            parkedSrvType: "mev_rhino"
        );
        Assert.False(mining.ShouldShow);
    }

    [Theory]
    [InlineData(4.9, "COLLECT")]
    [InlineData(5.1, "TOO CLOSE")]
    [InlineData(77.9, "TOO CLOSE")]
    [InlineData(78.1, "TRACKED")]
    public async Task RigProximityUsesVehicleCenterAndLegacyThresholds(double distance, string expected)
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        // Rig is 7 m south of the cockpit; observer center is another 4 m behind its cockpit.
        double latitude = (distance - 3) / 1_000_000 * 180 / Math.PI;
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Latitude = latitude }, "mev_rhino");
        Assert.Equal(expected, mining.Rigs[0].Status);
    }

    [Fact]
    public async Task CargoUsesSrvInventoryAndNeverSubstitutesShipCargo()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        var cargo = new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "SRV", 36, []);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status() with { Cargo = 12 }, "mev_rhino", cargo: cargo);
        Assert.Equal("Cargo capacity: 36 of 72", mining.CargoText);
        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status() with
            {
                Cargo = 13,
            },
            "mev_rhino",
            cargo: cargo with
            {
                Vessel = "Ship",
                Count = 400,
            }
        );
        Assert.Equal(13, mining.CargoUsed);
    }

    [Theory]
    [InlineData("""{"event":"Embark","SRV":false,"Taxi":false,"Multicrew":false}""", true)]
    [InlineData("""{"event":"DockSRV","SRVType":"mev_rhino"}""", true)]
    [InlineData("""{"event":"Embark","SRV":true}""", false)]
    [InlineData("""{"event":"Embark","SRV":false,"Taxi":true}""", false)]
    [InlineData("""{"event":"Embark","SRV":false,"Multicrew":true}""", false)]
    [InlineData("""{"event":"Embark"}""", false)]
    [InlineData("""{"event":"Disembark","SRV":true}""", false)]
    public async Task ReturningToOwnShipClearsEverySavedRig(string json, bool expectedCleared)
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        for (int number = 1; number <= 6; number++)
        {
            Assert.True(await mining.ToggleRigAsync(number));
        }

        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? boarding, out _));
        Assert.Equal(expectedCleared, await mining.ClearRigsOnShipBoardingAsync([boarding!], Session.FrontierId));
        // Re-entering the Rhino and reopening the store must not restore destroyed rigs.
        using var reopened = new SurfaceMiningViewModel(store);
        await reopened.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Equal(expectedCleared ? 0 : 6, reopened.Rigs.Count(rig => rig.IsSet));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BoardingClearPreferencePersistsAndControlsRigCleanup(bool enabled)
    {
        var store = new SystemSurfaceStore(root);
        var settings = new SrvSurvey.Desktop.Configuration.SurfaceMiningSettingsStore(Path.Combine(root, "ui.json"));
        using (var mining = new SurfaceMiningViewModel(store, settings))
        {
            Assert.True(mining.AutoClearRigsOnShipBoarding);
            mining.AutoClearRigsOnShipBoarding = enabled;
        }

        using var reopened = new SurfaceMiningViewModel(store, settings);
        Assert.Equal(enabled, reopened.AutoClearRigsOnShipBoarding);
        await reopened.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await reopened.ToggleRigAsync(1);
        Assert.True(
            JournalEventEnvelope.TryParse("""{"event":"DockSRV"}""", out JournalEventEnvelope? boarding, out _)
        );
        Assert.Equal(enabled, await reopened.ClearRigsOnShipBoardingAsync([boarding!], Session.FrontierId));
        using var reloaded = new SurfaceMiningViewModel(store, settings);
        await reloaded.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Equal(!enabled, reloaded.Rigs[0].IsSet);
    }

    [Theory]
    [InlineData("""{"event":"SendText","Message":"---"}""", true)]
    [InlineData("""{"event":"SendText","Message":"  ---  "}""", true)]
    [InlineData("""{"event":"SendText","Message":"--helium"}""", false)]
    [InlineData("""{"event":"SendText","Message":"----"}""", false)]
    [InlineData("""{"event":"ReceiveText","Message":"---"}""", false)]
    [InlineData("""{"event":"SendText","Message":123}""", false)]
    public async Task ChatClearIsExplicitAndIndependentOfBoardingPreference(string json, bool expectedCleared)
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store) { AutoClearRigsOnShipBoarding = false };
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        for (int number = 1; number <= 6; number++)
        {
            await mining.ToggleRigAsync(number);
        }

        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? command, out _));
        Assert.Equal(expectedCleared, await mining.ClearRigsFromChatAsync([command!], Session.FrontierId));
        using var reopened = new SurfaceMiningViewModel(store);
        await reopened.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Equal(expectedCleared ? 0 : 6, reopened.Rigs.Count(rig => rig.IsSet));
    }

    [Fact]
    public async Task ChatClearCannotUseAnotherCommanderOrPreviousBodyContext()
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"event":"SendText","Message":"---"}""",
                out JournalEventEnvelope? command,
                out _
            )
        );
        Assert.False(await mining.ClearRigsFromChatAsync([command!], "F456"));
        Assert.True(mining.Rigs[0].IsSet);
        await mining.ApplyUpdateAsync(null, Snapshot(), new EliteStatus(), null);
        Assert.False(await mining.ClearRigsFromChatAsync([command!], Session.FrontierId));
        using var reopened = new SurfaceMiningViewModel(store);
        await reopened.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.True(reopened.Rigs[0].IsSet);
    }

    [Fact]
    public async Task ShipBoardingCannotClearAnotherCommandersRigLocations()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        Assert.True(
            JournalEventEnvelope.TryParse("""{"event":"DockSRV"}""", out JournalEventEnvelope? boarding, out _)
        );
        Assert.False(await mining.ClearRigsOnShipBoardingAsync([boarding!], "F456"));
        Assert.True(mining.Rigs[0].IsSet);
    }

    [Fact]
    public async Task ShipBoardingClearsRigsWhenStatusLosesSurfaceContextFirst()
    {
        var store = new SystemSurfaceStore(root);
        using var mining = new SurfaceMiningViewModel(store);
        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        await mining.ToggleRigAsync(1);
        await mining.ApplyUpdateAsync(null, Snapshot(), new EliteStatus(), null);
        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"event":"Embark","SRV":false}""",
                out JournalEventEnvelope? boarding,
                out _
            )
        );
        Assert.True(await mining.ClearRigsOnShipBoardingAsync([boarding!], Session.FrontierId));
        using var reopened = new SurfaceMiningViewModel(store);
        await reopened.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.All(reopened.Rigs, rig => Assert.False(rig.IsSet));
    }

    [Fact]
    public async Task ActiveMineMapShowsTheFourNearestSavedDepositsAndItsSplatGeometry()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        var center = new SurfaceCoordinate(0, 0);
        MineMapMarker Marker(string material, double bearing, double distance) =>
            new()
            {
                Material = material,
                Location = MineMapService.GetDestination(center, bearing, distance, 1_000_000),
            };
        MineMapMarker marker = Marker("Ruby", 0, 50) with
        {
            RigCount = 4,
            SplatBoundary =
            [
                MineMapService.GetDestination(center, 0, 100, 1_000_000),
                MineMapService.GetDestination(center, 90, 100, 1_000_000),
                MineMapService.GetDestination(center, 180, 100, 1_000_000),
            ],
            SuggestedRigLocations = [MineMapService.GetDestination(center, 45, 40, 1_000_000)],
        };
        var map = new MineMapSurvey
        {
            SystemAddress = 42,
            BodyId = 1,
            PlanetRadiusMeters = 1_000_000,
            Center = center,
            LocationRadiusMeters = 1_000,
            Markers =
            [
                Marker("Sixth", 300, 600),
                Marker("Fourth", 180, 400),
                marker,
                Marker("Third", 120, 300),
                Marker("Fifth", 240, 500),
                Marker("Second", 60, 200),
            ],
        };

        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Empty(mining.Resources);

        await mining.ApplyMineMapSurveyAsync(map);

        SurfaceRadarPathViewModel boundary = Assert.Single(mining.SplatBoundaries);
        Assert.True(boundary.IsClosed);
        Assert.Equal(3, boundary.Points.Count);
        Assert.Single(mining.SuggestedRigLocations);
        Assert.Equal(4, mining.RadarScale);
        Assert.Equal(["Ruby [4]", "Second", "Third", "Fourth"], mining.Resources.Select(resource => resource.Name));
        Assert.Equal(4, mining.Resources.Count);
        Assert.True(
            mining
                .Resources.Select(resource => resource.Marker.DistanceMeters)
                .SequenceEqual(mining.Resources.Select(resource => resource.Marker.DistanceMeters).Order())
        );
        Assert.Contains(mining.RadarMarkers, candidate => candidate.Name == "Ruby");
        await mining.ApplyMineMapSurveyAsync(
            map with
            {
                Markers = map
                    .Markers.Select(saved => saved.Id == marker.Id ? saved with { RigCount = 2 } : saved)
                    .ToArray(),
            }
        );
        Assert.Equal("Ruby [2]", mining.Resources[0].Name);
    }

    [Fact]
    public async Task CompactRadarZoomsCloserToSuggestedRigLocationsAndResetsOutsideTheirWorkingArea()
    {
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        var center = new SurfaceCoordinate(0, 0);
        MineMapSurvey MapWithSuggestion(double distanceMeters) =>
            new()
            {
                SystemAddress = 42,
                BodyId = 1,
                PlanetRadiusMeters = 1_000_000,
                Center = center,
                LocationRadiusMeters = 1_000,
                Markers =
                [
                    new MineMapMarker
                    {
                        Material = "Ruby",
                        Location = center,
                        SplatBoundary =
                        [
                            MineMapService.GetDestination(center, 0, 100, 1_000_000),
                            MineMapService.GetDestination(center, 120, 100, 1_000_000),
                            MineMapService.GetDestination(center, 240, 100, 1_000_000),
                        ],
                        SuggestedRigLocations = [MineMapService.GetDestination(center, 0, distanceMeters, 1_000_000)],
                    },
                ],
            };

        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status(),
            "mev_rhino",
            mapPresentation: new SurfaceMiningMapPresentation(ActiveSurvey: MapWithSuggestion(10))
        );
        Assert.Equal(6, mining.RadarScale);

        await mining.ApplyUpdateAsync(
            Session,
            Snapshot(),
            Status(),
            "mev_rhino",
            mapPresentation: new SurfaceMiningMapPresentation(ActiveSurvey: MapWithSuggestion(150))
        );
        Assert.Equal(1, mining.RadarScale);

        await mining.ApplyUpdateAsync(Session, Snapshot(), Status(), "mev_rhino");
        Assert.Equal(1, mining.RadarScale);
    }

    [Fact]
    public async Task ShipCargoTrackerFollowsRhinoDeployTransfersOnFootClearAndRefresh()
    {
        const string launchRhinoJson = """{"event":"LaunchSRV","SRVType":"mev_rhino"}""";
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        SystemScanSnapshot snapshot = Snapshot();
        EliteStatus inShip = Status() with { Flags = StatusFlags.InMainShip | StatusFlags.HasLatLong };
        EliteStatus onFoot = Status() with
        {
            Flags = StatusFlags.HasLatLong,
            Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet,
        };

        Assert.False(mining.HasShipCargoTracker);
        Assert.Equal(0, mining.ShipCargoUsed);
        Assert.Equal(0, mining.ShipCargoCapacity);
        Assert.Equal(1, mining.ShipCargoProgressMaximum);
        Assert.Equal(0, mining.ShipCargoProgressValue);
        Assert.Equal("Ship cargo: 0 of 0", mining.ShipCargoText);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = inShip,
                JournalEvents =
                [
                    ParseEvent("""{"event":"Loadout","CargoCapacity":512}"""),
                    ParseEvent("""{"event":"Cargo","Vessel":"Ship","Count":20}"""),
                ],
            }
        );
        Assert.False(mining.HasShipCargoTracker);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = Status(),
                SrvType = "mev_rhino",
                Cargo = new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "SRV", 10, []),
                JournalEvents = [ParseEvent(launchRhinoJson)],
            }
        );
        Assert.True(mining.HasShipCargoTracker);
        Assert.Equal(20, mining.ShipCargoUsed);
        Assert.Equal(512, mining.ShipCargoCapacity);
        Assert.Equal(512, mining.ShipCargoProgressMaximum);
        Assert.Equal(20, mining.ShipCargoProgressValue);
        Assert.Equal("Ship cargo: 20 of 512", mining.ShipCargoText);
        Assert.Equal("Cargo capacity: 10 of 72", mining.CargoText);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = Status(),
                SrvType = "mev_rhino",
                JournalEvents =
                [
                    ParseEvent(
                        """{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":40,"Direction":"toship"},{"Type":"gold","Count":6,"Direction":"tosrv"}]}"""
                    ),
                ],
            }
        );
        Assert.Equal(54, mining.ShipCargoUsed);
        Assert.Equal(54, mining.ShipCargoProgressValue);
        Assert.Equal("Ship cargo: 54 of 512", mining.ShipCargoText);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = onFoot,
                ParkedSrvType = "mev_rhino",
                JournalEvents = [ParseEvent("""{"event":"Disembark","SRV":true}""")],
            }
        );
        Assert.True(mining.HasShipCargoTracker);
        Assert.Equal(54, mining.ShipCargoUsed);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = Status(),
                SrvType = "mev_rhino",
                JournalEvents =
                [
                    ParseEvent("""{"event":"Embark","SRV":true}"""),
                    ParseEvent(
                        """{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":500,"Direction":"toship"}]}"""
                    ),
                ],
            }
        );
        Assert.Equal(554, mining.ShipCargoUsed);
        Assert.Equal(512, mining.ShipCargoProgressValue);
        Assert.Equal("Ship cargo: 554 of 512", mining.ShipCargoText);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = inShip,
                JournalEvents = [ParseEvent("""{"event":"DockSRV","SRVType":"mev_rhino"}""")],
            }
        );
        Assert.False(mining.HasShipCargoTracker);
        Assert.Equal(0, mining.ShipCargoUsed);
        Assert.Equal(0, mining.ShipCargoCapacity);
        Assert.Equal(1, mining.ShipCargoProgressMaximum);
        Assert.Equal(0, mining.ShipCargoProgressValue);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = inShip,
                Cargo = new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "Ship", 80, []),
                JournalEvents = [ParseEvent("""{"event":"Loadout","CargoCapacity":720}""")],
            }
        );
        Assert.False(mining.HasShipCargoTracker);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = Status(),
                SrvType = "mev_rhino",
                JournalEvents = [ParseEvent(launchRhinoJson)],
            }
        );
        Assert.True(mining.HasShipCargoTracker);
        Assert.Equal(80, mining.ShipCargoUsed);
        Assert.Equal(720, mining.ShipCargoCapacity);
        Assert.Equal(720, mining.ShipCargoProgressMaximum);
        Assert.Equal(80, mining.ShipCargoProgressValue);
        Assert.Equal("Ship cargo: 80 of 720", mining.ShipCargoText);

        mining.InstallEditorPreview([]);
        Assert.True(mining.HasShipCargoTracker);
        Assert.Equal(128, mining.ShipCargoUsed);
        Assert.Equal(512, mining.ShipCargoCapacity);
        Assert.Equal("Ship cargo: 128 of 512", mining.ShipCargoText);

        await mining.ApplyUpdateAsync(
            new SurfaceMiningApplyUpdateRequest
            {
                Session = Session,
                Snapshot = snapshot,
                CurrentStatus = inShip,
                JournalEvents = [ParseEvent("""{"event":"Embark","SRV":false,"Taxi":false,"Multicrew":false}""")],
            }
        );
        Assert.False(mining.HasShipCargoTracker);
        Assert.Equal(0, mining.ShipCargoUsed);
        Assert.Equal(0, mining.ShipCargoCapacity);
    }

    private static JournalEventEnvelope ParseEvent(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? envelope, out _));
        return envelope!;
    }

    internal static EliteStatus Status() =>
        new()
        {
            Flags = StatusFlags.InSrv | StatusFlags.HasLatLong,
            BodyName = "Test 1",
            PlanetRadius = 1_000_000,
        };

    internal static SystemScanSnapshot Snapshot()
    {
        var state = new SystemScanState();
        foreach (
            string? json in new[]
            {
                """{"event":"Location","StarSystem":"Test","SystemAddress":42}""",
                """{"event":"Scan","StarSystem":"Test","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Radius":1000000,"PlanetClass":"Rocky body"}""",
            }
        )
        {
            Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? envelope, out _));
            state.Apply(envelope!);
        }

        return state.CreateSnapshot();
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
