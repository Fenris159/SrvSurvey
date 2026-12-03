using System.Globalization;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Routes;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class DedicatedCarrierIdentityTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Origin = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-carrier-identity-{Guid.NewGuid():N}"
    );
    private readonly List<RouteWorkspaceViewModel> workspaces = [];
    private DateTimeOffset now = Origin;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameDestinationWithoutIdentityCannotAdvanceEitherDedicatedCarrier(bool saved)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(saved);
        JournalEventEnvelope[] requests = [Request(1, "FleetCarrier"), Request(2, "SquadronCarrier")];
        fc.ApplyFleetCarrierJumpEvents(requests);
        sc.ApplyFleetCarrierJumpEvents(requests);
        Assert.Equal("B", fc.NextHopName);
        Assert.Equal("B", sc.NextHopName);
        JournalEventEnvelope arrival = Event("CarrierJump", "\"StarSystem\":\"B\",\"StationType\":\"FleetCarrier\"");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal(FleetCarrierJumpCountdownKind.Scheduled, fc.CarrierJumpKind);
        Assert.Equal(FleetCarrierJumpCountdownKind.Scheduled, sc.CarrierJumpKind);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RemoteLocationAdvancesOnlyItsCarrierForSavedAndWorkingRoutes(bool saved, bool squadron)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(saved);
        JournalEventEnvelope[] requests = [Request(1, "FleetCarrier"), Request(2, "SquadronCarrier")];
        await fc.ApplyJournalEventsAsync(requests);
        await sc.ApplyJournalEventsAsync(requests);
        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
        now = Origin.AddMinutes(16);
        JournalEventEnvelope unrelated = Event(
            "CarrierLocation",
            "\"CarrierID\":999,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\""
        );
        await fc.ApplyJournalEventsAsync([unrelated]);
        await sc.ApplyJournalEventsAsync([unrelated]);
        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
        long id = squadron ? 2 : 1;
        string type = squadron ? "SquadronCarrier" : "FleetCarrier";
        JournalEventEnvelope arrival = Event(
            "CarrierLocation",
            $"\"CarrierID\":{id},\"CarrierType\":\"{type}\",\"StarSystem\":\"B\""
        );
        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        RouteWorkspaceViewModel own = squadron ? sc : fc;
        RouteWorkspaceViewModel other = squadron ? fc : sc;
        Assert.Equal(2, own.ReachedCount);
        Assert.Equal("C", own.NextHopName);
        Assert.Equal(FleetCarrierJumpCountdownKind.PostJumpCooldown, own.CarrierJumpKind);
        Assert.Equal(1, other.ReachedCount);
        Assert.Equal("B", other.NextHopName);
        await own.ApplyJournalEventsAsync([arrival]);
        Assert.Equal(2, own.ReachedCount);
    }

    [Theory]
    [InlineData("\"MarketID\":1", false)]
    [InlineData("\"CarrierID\":2", true)]
    [InlineData("\"CarrierType\":\"FleetCarrier\"", false)]
    [InlineData("\"CarrierType\":\"SquadronCarrier\"", true)]
    [InlineData("\"Callsign\":\"own-001\"", false)]
    [InlineData("\"Callsign\":\"SQU-002\"", true)]
    [InlineData("\"StationName\":\"OWN-001\"", false)]
    [InlineData("\"StationName\":\"squ-002\"", true)]
    public async Task PositiveIdentityAdvancesOnlyItsOwnRouteAndCountdown(string identity, bool squadron)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync();
        JournalEventEnvelope arrival = Event("CarrierJump", identity + ",\"StarSystem\":\"B\"");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        RouteWorkspaceViewModel own = squadron ? sc : fc;
        RouteWorkspaceViewModel other = squadron ? fc : sc;
        Assert.Equal(2, own.ReachedCount);
        Assert.Equal(1, other.ReachedCount);
        Assert.Equal(FleetCarrierJumpCountdownKind.PostJumpCooldown, own.CarrierJumpKind);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, other.CarrierJumpKind);
    }

    [Theory]
    [InlineData("\"MarketID\":1,\"StationName\":\"OTH-999\"")]
    [InlineData("\"MarketID\":2,\"Callsign\":\"OWN-001\"")]
    [InlineData("\"MarketID\":1,\"CarrierType\":\"SquadronCarrier\"")]
    [InlineData("\"CarrierType\":\"FleetCarrier\",\"StationName\":\"SQU-002\"")]
    [InlineData("\"CarrierType\":\"SquadronCarrier\",\"Callsign\":\"OWN-001\"")]
    [InlineData("\"MarketID\":999")]
    [InlineData("\"CarrierType\":\"UnknownCarrier\"")]
    [InlineData("\"StationName\":\"OTH-999\"")]
    public async Task UnrelatedOrContradictoryIdentityCannotChangeEitherCarrier(string identity)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync();
        JournalEventEnvelope arrival = Event("CarrierJump", identity + ",\"StarSystem\":\"B\"");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, fc.CarrierJumpKind);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, sc.CarrierJumpKind);
    }

    [Theory]
    [InlineData("FleetCarrier", false)]
    [InlineData("SquadronCarrier", true)]
    public async Task ExplicitKnownTypeCanIdentifyAnArrivalWithoutCapiOrPriorStats(string type, bool squadron)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(knownIdentities: false);
        JournalEventEnvelope arrival = Event("CarrierJump", $"\"CarrierType\":\"{type}\",\"StarSystem\":\"B\"");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        Assert.Equal(squadron ? 1 : 2, fc.ReachedCount);
        Assert.Equal(squadron ? 2 : 1, sc.ReachedCount);
    }

    [Theory]
    [InlineData("\"MarketID\":1")]
    [InlineData("\"Callsign\":\"OWN-001\"")]
    [InlineData("\"StationName\":\"OWN-001\"")]
    public async Task ATypeCannotClaimTheOtherKnownCarrierWhenItsOwnIdentityIsUnknown(string identity)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(knownIdentities: false);
        JournalEventEnvelope personal = Event(
            "CarrierStats",
            "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"Callsign\":\"OWN-001\""
        );
        fc.ApplyFleetCarrierJumpEvents([personal]);
        sc.ApplyFleetCarrierJumpEvents([personal]);
        JournalEventEnvelope arrival = Event(
            "CarrierJump",
            identity + ",\"CarrierType\":\"SquadronCarrier\",\"StarSystem\":\"B\""
        );

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, fc.CarrierJumpKind);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, sc.CarrierJumpKind);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"CarrierType\":\"UnknownCarrier\"")]
    public async Task AnUnidentifiedOrUnsupportedRequestCannotTeachCarrierOwnership(string identity)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(knownIdentities: false);
        JournalEventEnvelope request = Event(
            "CarrierJumpRequest",
            $"\"CarrierID\":999,\"SystemName\":\"B\",\"DepartureTime\":\"{Origin.AddMinutes(15):O}\"" + identity
        );
        fc.ApplyFleetCarrierJumpEvents([request]);
        sc.ApplyFleetCarrierJumpEvents([request]);
        JournalEventEnvelope arrival = Event("CarrierJump", "\"MarketID\":999,\"StarSystem\":\"B\"");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, fc.CarrierJumpKind);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, sc.CarrierJumpKind);
    }

    [Theory]
    [InlineData("scheduled")]
    [InlineData("canceled")]
    [InlineData("stale")]
    public async Task ARequestWithoutArrivalIdentityCannotAuthorizeProgressOrCountdownChanges(string scenario)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync();
        JournalEventEnvelope request = Request(1, "FleetCarrier");
        fc.ApplyFleetCarrierJumpEvents([request]);
        sc.ApplyFleetCarrierJumpEvents([request]);
        if (scenario == "canceled")
        {
            now = Origin.AddSeconds(1);
            JournalEventEnvelope cancellation = Event("CarrierJumpCancelled", "\"CarrierID\":1");
            fc.ApplyFleetCarrierJumpEvents([cancellation]);
            sc.ApplyFleetCarrierJumpEvents([cancellation]);
        }
        else if (scenario == "stale")
        {
            now = Origin.AddHours(1);
            fc.RefreshCarrierJumpCountdown();
            sc.RefreshCarrierJumpCountdown();
        }
        FleetCarrierJumpCountdownKind personalKind = fc.CarrierJumpKind;
        FleetCarrierJumpCountdownKind squadronKind = sc.CarrierJumpKind;
        JournalEventEnvelope arrival = Event("CarrierJump", "\"StarSystem\":\"B\"");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal(personalKind, fc.CarrierJumpKind);
        Assert.Equal(squadronKind, sc.CarrierJumpKind);
    }

    [Theory]
    [InlineData("CarrierJump")]
    [InlineData("CarrierLocation")]
    public async Task AnAmbiguousArrivalCannotMoveOrDebitEitherCarrierFuelSnapshot(string eventName)
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync();
        PrepareFuelOriginsAndRequests(fc, sc);
        now = Origin.AddMinutes(16);
        JournalEventEnvelope arrival = Event(eventName, "\"StarSystem\":\"B\",\"StarPos\":[100,0,0]");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);
        fc.PrepareCarrierSearch();
        sc.PrepareCarrierSearch();

        Assert.Equal("A", Field(fc, "source"));
        Assert.Equal("A", Field(sc, "source"));
        Assert.Equal("700", Field(fc, "fuel_loaded"));
        Assert.Equal("900", Field(sc, "fuel_loaded"));
        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
    }

    [Theory]
    [InlineData("CarrierJump", "\"MarketID\":1", false, true)]
    [InlineData("CarrierJump", "\"CarrierType\":\"SquadronCarrier\"", true, true)]
    [InlineData("CarrierJump", "\"Callsign\":\"OWN-001\"", false, true)]
    [InlineData("CarrierJump", "\"StationName\":\"SQU-002\"", true, true)]
    [InlineData("CarrierLocation", "\"CarrierID\":1", false, true)]
    [InlineData("CarrierLocation", "\"CarrierType\":\"SquadronCarrier\"", true, true)]
    [InlineData("CarrierLocation", "\"Callsign\":\"OWN-001\"", false, true)]
    [InlineData("CarrierLocation", "\"StationName\":\"SQU-002\"", true, true)]
    [InlineData("CarrierJump", "\"CarrierType\":\"SquadronCarrier\"", true, false)]
    [InlineData("CarrierJump", "\"Callsign\":\"OWN-001\"", false, false)]
    [InlineData("CarrierLocation", "\"CarrierType\":\"SquadronCarrier\"", true, false)]
    [InlineData("CarrierLocation", "\"StationName\":\"SQU-002\"", true, false)]
    public async Task PositiveMovementIdentityChangesOnlyItsOwnLocationAndFuel(
        string eventName,
        string identity,
        bool squadron,
        bool scheduled
    )
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync();
        PrepareFuelOriginsAndRequests(fc, sc, scheduled);
        now = Origin.AddMinutes(16);
        JournalEventEnvelope arrival = Event(eventName, identity + ",\"StarSystem\":\"B\",\"StarPos\":[100,0,0]");

        await fc.ApplyJournalEventsAsync([arrival]);
        await sc.ApplyJournalEventsAsync([arrival]);
        fc.PrepareCarrierSearch();
        sc.PrepareCarrierSearch();

        RouteWorkspaceViewModel own = squadron ? sc : fc;
        RouteWorkspaceViewModel other = squadron ? fc : sc;
        Assert.Equal("B", Field(own, "source"));
        Assert.NotEqual(squadron ? "900" : "700", Field(own, "fuel_loaded"));
        Assert.Equal("A", Field(other, "source"));
        Assert.Equal(squadron ? "700" : "900", Field(other, "fuel_loaded"));
    }

    private void PrepareFuelOriginsAndRequests(
        RouteWorkspaceViewModel fc,
        RouteWorkspaceViewModel sc,
        bool scheduled = true
    )
    {
        now = Origin.AddSeconds(1);
        JournalEventEnvelope[] locations =
        [
            Event("CarrierLocation", "\"CarrierID\":1,\"StarSystem\":\"A\",\"StarPos\":[0,0,0]"),
            Event("CarrierLocation", "\"CarrierID\":2,\"StarSystem\":\"A\",\"StarPos\":[0,0,0]"),
        ];
        fc.ApplyFleetCarrierJumpEvents(locations);
        sc.ApplyFleetCarrierJumpEvents(locations);
        fc.PrepareCarrierSearch();
        sc.PrepareCarrierSearch();
        Assert.Equal("A", Field(fc, "source"));
        Assert.Equal("A", Field(sc, "source"));
        Assert.Equal("700", Field(fc, "fuel_loaded"));
        Assert.Equal("900", Field(sc, "fuel_loaded"));
        if (scheduled)
        {
            JournalEventEnvelope[] requests = [Request(1, "FleetCarrier"), Request(2, "SquadronCarrier")];
            fc.ApplyFleetCarrierJumpEvents(requests);
            sc.ApplyFleetCarrierJumpEvents(requests);
        }
    }

    private static string Field(RouteWorkspaceViewModel workspace, string key) =>
        workspace.SpanshSearch!.Fields.Single(field => field.Definition.Key == key).Value;

    [Fact]
    public async Task FirstBatchMovementUsesTheReplayedIdentityBeforeTheWorkspaceHasAFuelSnapshot()
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(knownIdentities: false);
        JournalEventEnvelope[] stats = KnownCarrierStats();
        now = Origin.AddSeconds(1);
        JournalEventEnvelope[] locations =
        [
            Event("CarrierLocation", "\"CarrierID\":1,\"StarSystem\":\"A\",\"StarPos\":[0,0,0]"),
            Event("CarrierLocation", "\"CarrierID\":2,\"StarSystem\":\"A\",\"StarPos\":[0,0,0]"),
        ];
        now = Origin.AddMinutes(16);
        JournalEventEnvelope arrival = Event(
            "CarrierJump",
            "\"Callsign\":\"OWN-001\",\"StarSystem\":\"B\",\"StarPos\":[100,0,0]"
        );
        JournalEventEnvelope[] batch = [.. stats, .. locations, arrival];

        await fc.ApplyJournalEventsAsync(batch);
        await sc.ApplyJournalEventsAsync(batch);
        fc.PrepareCarrierSearch();
        sc.PrepareCarrierSearch();

        Assert.Equal("B", Field(fc, "source"));
        Assert.NotEqual("700", Field(fc, "fuel_loaded"));
        Assert.Equal("A", Field(sc, "source"));
        Assert.Equal("900", Field(sc, "fuel_loaded"));
        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);
    }

    [Fact]
    public async Task LateLoadedCapiBaselineIdentifiesDockedCarrierJumpWithoutReopeningWorkspace()
    {
        FrontierAccountSnapshot? snapshot = null;
        var library = new FollowRouteStore(directory, FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel fc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );
        RouteWorkspaceViewModel sc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Squadron,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );
        var copied = new List<string>();
        fc.SetClipboardWriter(text =>
        {
            copied.Add(text);
            return Task.CompletedTask;
        });
        await fc.SetAutoCopyAsync(true);

        // FrontierProfile.LoadAutomatically completes after UpdateContextAsync without reopening RouteWindow.
        snapshot = CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: false);
        now = Origin.AddMinutes(16);
        JournalEventEnvelope dockedJump = Event(
            "CarrierJump",
            "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"MarketID\":3705241088,\"StarSystem\":\"B\",\"SystemAddress\":2"
        );

        await fc.ApplyJournalEventsAsync([dockedJump]);
        await sc.ApplyJournalEventsAsync([dockedJump]);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal("B", sc.NextHopName);

        await fc.UpdateStatusAsync(new EliteStatus { GuiFocus = GuiFocus.GalaxyMap });
        Assert.Equal("C", Assert.Single(copied));

        // Subsequent untyped CarrierLocation for the same CarrierID also advances only the personal itinerary.
        now = Origin.AddMinutes(36);
        JournalEventEnvelope remoteArrival = Event(
            "CarrierLocation",
            "\"CarrierID\":3705241088,\"StarSystem\":\"C\",\"SystemAddress\":3"
        );
        await fc.ApplyJournalEventsAsync([remoteArrival]);
        await sc.ApplyJournalEventsAsync([remoteArrival]);

        Assert.Equal(3, fc.ReachedCount);
        Assert.True(fc.IsComplete);
        Assert.Equal(1, sc.ReachedCount);
    }

    [Fact]
    public async Task TypedCarrierLocationAtLoginTeachesCarrierIdentityForLaterUntypedArrivals()
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(
            saved: true,
            knownIdentities: false
        );
        JournalEventEnvelope[] loginLocations =
        [
            Event(
                "CarrierLocation",
                "\"CarrierType\":\"FleetCarrier\",\"CarrierID\":3701,\"StarSystem\":\"A\",\"SystemAddress\":1,\"BodyID\":0"
            ),
            Event(
                "CarrierLocation",
                "\"CarrierType\":\"SquadronCarrier\",\"CarrierID\":3702,\"StarSystem\":\"A\",\"SystemAddress\":1,\"BodyID\":0"
            ),
        ];
        fc.ApplyFleetCarrierJumpEvents(loginLocations);
        sc.ApplyFleetCarrierJumpEvents(loginLocations);

        now = Origin.AddMinutes(1);
        JournalEventEnvelope[] untypedStatsAndRequests =
        [
            Event("CarrierStats", "\"CarrierID\":3701,\"Callsign\":\"T2X-58F\",\"FuelLevel\":913"),
            Event(
                "CarrierJumpRequest",
                $"\"CarrierID\":3701,\"SystemName\":\"B\",\"DepartureTime\":\"{Origin.AddMinutes(16):O}\""
            ),
        ];
        await fc.ApplyJournalEventsAsync(untypedStatsAndRequests);
        await sc.ApplyJournalEventsAsync(untypedStatsAndRequests);
        Assert.Equal(FleetCarrierJumpCountdownKind.Scheduled, fc.CarrierJumpKind);
        Assert.Equal(FleetCarrierJumpCountdownKind.None, sc.CarrierJumpKind);

        now = Origin.AddMinutes(16);
        JournalEventEnvelope personalJump = Event(
            "CarrierJump",
            "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"MarketID\":3701,\"StarSystem\":\"B\",\"SystemAddress\":2"
        );
        await fc.ApplyJournalEventsAsync([personalJump]);
        await sc.ApplyJournalEventsAsync([personalJump]);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal("B", sc.NextHopName);

        JournalEventEnvelope squadronLocation = Event(
            "CarrierLocation",
            "\"CarrierID\":3702,\"StarSystem\":\"B\",\"SystemAddress\":2"
        );
        await fc.ApplyJournalEventsAsync([squadronLocation]);
        await sc.ApplyJournalEventsAsync([squadronLocation]);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal(2, sc.ReachedCount);
        Assert.Equal("C", sc.NextHopName);

        JournalEventEnvelope friendJump = Event(
            "CarrierJump",
            "\"Docked\":true,\"StationName\":\"FRD-999\",\"StationType\":\"FleetCarrier\",\"MarketID\":9999,\"StarSystem\":\"C\",\"SystemAddress\":3"
        );
        await fc.ApplyJournalEventsAsync([friendJump]);
        await sc.ApplyJournalEventsAsync([friendJump]);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal(2, sc.ReachedCount);
    }

    [Fact]
    public async Task UnrelatedTypedCarrierLocationCannotReplaceKnownCarrierIdentityWithoutStatsOrCapi()
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(
            saved: true,
            knownIdentities: false
        );
        JournalEventEnvelope[] requests = [Request(1, "FleetCarrier"), Request(2, "SquadronCarrier")];
        await fc.ApplyJournalEventsAsync(requests);
        await sc.ApplyJournalEventsAsync(requests);

        now = Origin.AddMinutes(16);
        JournalEventEnvelope unrelated = Event(
            "CarrierLocation",
            "\"CarrierID\":999,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
        );
        await fc.ApplyJournalEventsAsync([unrelated]);
        await sc.ApplyJournalEventsAsync([unrelated]);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);

        // A contradictory ID claiming the other known carrier's ID or contradicting CAPI cannot teach ownership.
        FrontierAccountSnapshot capi = CreateCapiSnapshot(
            personalCallsign: "T2X-58F",
            squadronCallsign: "SQU-002",
            includeIds: true
        );
        var library = new FollowRouteStore(Path.Combine(directory, "capi-isolation"), FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel capiFc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => capi
        );
        capiFc.ApplyFleetCarrierJumpEvents([
            Event("CarrierStats", "\"CarrierID\":3705241099,\"CarrierType\":\"FleetCarrier\""),
            Event("CarrierStats", "\"CarrierID\":9999999999,\"CarrierType\":\"FleetCarrier\""),
            Event("Docked", "\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"MarketID\":9999999999"),
        ]);
        await capiFc.ApplyJournalEventsAsync([
            Event("CarrierLocation", "\"CarrierID\":9999999999,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\""),
            Event("CarrierLocation", "\"CarrierID\":3705241099,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\""),
        ]);
        Assert.Equal(1, capiFc.ReachedCount);
    }

    [Fact]
    public async Task OnFootCarrierJumpUsesAboardCarrierIdentityAndRejectsUnrelatedOrUndockedJumps()
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(saved: true);
        JournalEventEnvelope[] embarkPersonal =
        [
            Event("Docked", "\"StationName\":\"OWN-001\",\"StationType\":\"FleetCarrier\",\"MarketID\":1"),
            Event(
                "Disembark",
                "\"OnStation\":true,\"OnPlanet\":false,\"StationName\":\"OWN-001\",\"StationType\":\"FleetCarrier\",\"MarketID\":1"
            ),
        ];
        fc.ApplyFleetCarrierJumpEvents(embarkPersonal);
        sc.ApplyFleetCarrierJumpEvents(embarkPersonal);

        now = Origin.AddMinutes(16);
        // On-foot jump followed by Undocked in the same poll batch must still attribute the jump to OWN-001.
        JournalEventEnvelope[] onFootJumpAndUndock =
        [
            Event("CarrierJump", "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"B\",\"SystemAddress\":2"),
            Event("Undocked", "\"StationName\":\"OWN-001\",\"MarketID\":1"),
        ];
        await fc.ApplyJournalEventsAsync(onFootJumpAndUndock);
        await sc.ApplyJournalEventsAsync(onFootJumpAndUndock);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal("B", sc.NextHopName);

        // Once undocked, an unidentified CarrierJump must not advance either carrier.
        now = Origin.AddMinutes(36);
        JournalEventEnvelope undockedJump = Event(
            "CarrierJump",
            "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"C\",\"SystemAddress\":3"
        );
        await fc.ApplyJournalEventsAsync([undockedJump]);
        await sc.ApplyJournalEventsAsync([undockedJump]);
        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);

        // Riding a friend's carrier on foot must not advance either workspace.
        JournalEventEnvelope[] aboardFriend =
        [
            Event(
                "Location",
                "\"Docked\":false,\"OnFoot\":true,\"StationName\":\"OTH-999\",\"StationType\":\"FleetCarrier\",\"MarketID\":999,\"StarSystem\":\"A\""
            ),
            Event("CarrierJump", "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"B\",\"SystemAddress\":2"),
        ];
        await fc.ApplyJournalEventsAsync(aboardFriend);
        await sc.ApplyJournalEventsAsync(aboardFriend);
        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);

        // Logging in on foot aboard the squadron carrier advances only the squadron itinerary.
        JournalEventEnvelope[] aboardSquadron =
        [
            Event(
                "Location",
                "\"Docked\":false,\"OnFoot\":true,\"StationName\":\"SQU-002\",\"StationType\":\"SquadronCarrier\",\"MarketID\":2,\"StarSystem\":\"A\""
            ),
            Event("Embark", "\"OnStation\":true,\"OnPlanet\":false"),
            Event("CarrierJump", "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"B\",\"SystemAddress\":2"),
        ];
        await fc.ApplyJournalEventsAsync(aboardSquadron);
        await sc.ApplyJournalEventsAsync(aboardSquadron);
        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal(2, sc.ReachedCount);
        Assert.Equal("C", sc.NextHopName);

        // Flying in space or disembarking on a planet clears aboard carrier state.
        JournalEventEnvelope[] leaveCarrier =
        [
            Event(
                "Location",
                "\"Docked\":false,\"StationName\":\"SQU-002\",\"StationType\":\"SquadronCarrier\",\"MarketID\":2,\"StarSystem\":\"B\""
            ),
            Event("CarrierJump", "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"C\",\"SystemAddress\":3"),
            Event("Docked", "\"StationName\":\"SQU-002\",\"StationType\":\"SquadronCarrier\",\"MarketID\":2"),
            Event("Disembark", "\"OnStation\":false,\"OnPlanet\":true"),
            Event("CarrierJump", "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"C\",\"SystemAddress\":3"),
            Event("Docked", "\"StationName\":\"SQU-002\",\"StationType\":\"SquadronCarrier\",\"MarketID\":2"),
            Event("Disembark", "\"OnStation\":true,\"StationType\":\"Coriolis\",\"MarketID\":77"),
            Event("CarrierJump", "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"C\",\"SystemAddress\":3"),
        ];
        await sc.ApplyJournalEventsAsync(leaveCarrier);
        Assert.Equal(2, sc.ReachedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedCarrierRouteWithUnsavedProgressOrAutoCopyStillAdvancesAndRetainsProgress(
        bool unsavedStartWaypoint
    )
    {
        var library = new FollowRouteStore(directory, FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel fc = await CreateAsync(library, FollowRouteCarrierKind.Personal, saved: false);
        if (unsavedStartWaypoint)
        {
            // Saved route starts unreached (-1) with AutoCopy off; user checks hop #1 and AutoCopy in workspace.
            fc.SetProgressThrough(0, false);
        }
        fc.AutoCopy = false;
        fc.SaveAsName = "PersonalTrip";
        await fc.ConfirmSaveAsAsync();

        if (unsavedStartWaypoint)
        {
            fc.SetProgressThrough(0, true);
        }
        fc.AutoCopy = true;
        Assert.True(fc.IsDirty);
        Assert.Equal("B", fc.NextHopName);

        var copied = new List<string>();
        fc.SetClipboardWriter(text =>
        {
            copied.Add(text);
            return Task.CompletedTask;
        });
        fc.ApplyFleetCarrierJumpEvents(KnownCarrierStats());

        now = Origin.AddMinutes(16);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"OWN-001\",\"StationType\":\"FleetCarrier\",\"MarketID\":1,\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
        ]);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
        Assert.True(fc.AutoCopy);
        await fc.UpdateStatusAsync(new EliteStatus { GuiFocus = GuiFocus.GalaxyMap });
        Assert.Equal("C", Assert.Single(copied));

        // Pausing the route in the workspace without saving must prevent further automatic advancement.
        fc.IsActive = false;
        now = Origin.AddMinutes(36);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"OWN-001\",\"StationType\":\"FleetCarrier\",\"MarketID\":1,\"StarSystem\":\"C\",\"SystemAddress\":3"
            ),
        ]);
        Assert.Equal(2, fc.ReachedCount);
        Assert.False(fc.IsActive);

        // Restoring the workspace from disk must retain the advanced waypoint #2 instead of reverting to #1.
        await fc.FlushWorkspaceAsync();
        RouteWorkspaceViewModel restarted = new(
            new FollowRouteService(library.ForCarrier(FollowRouteCarrierKind.Personal)),
            new RouteNameImporter(new Resolver()),
            new Routes(),
            new RouteWorkspaceOptions(
                FollowRouteKind.FleetCarrier,
                UtcNow: () => now,
                DedicatedCarrier: FollowRouteCarrierKind.Personal
            )
        );
        workspaces.Add(restarted);
        await restarted.UpdateContextAsync("F1", "B", 2, null);
        Assert.Equal(2, restarted.ReachedCount);
        Assert.True(restarted.AutoCopy);
    }

    [Fact]
    public async Task ConflictingCarrierLocationCannotPoisonPersonalFuelOrAdvanceBothCarrierRoutes()
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(
            saved: true,
            knownIdentities: false
        );
        JournalEventEnvelope[] squadronRequest = [Request(2, "SquadronCarrier")];
        await fc.ApplyJournalEventsAsync(squadronRequest);
        await sc.ApplyJournalEventsAsync(squadronRequest);

        now = Origin.AddMinutes(16);
        JournalEventEnvelope[] conflictingAndUntyped =
        [
            Event("CarrierLocation", "\"CarrierID\":2,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\""),
            Event("CarrierStats", "\"CarrierID\":2,\"Callsign\":\"SQU-002\",\"FuelLevel\":700"),
            Event("CarrierLocation", "\"CarrierID\":2,\"StarSystem\":\"B\",\"SystemAddress\":2"),
        ];
        await fc.ApplyJournalEventsAsync(conflictingAndUntyped);
        await sc.ApplyJournalEventsAsync(conflictingAndUntyped);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal("B", fc.NextHopName);
        Assert.Contains("Refresh to load fuel data", fc.CarrierFuelSummary);
        Assert.Equal(2, sc.ReachedCount);
        Assert.Equal("C", sc.NextHopName);

        // Even if a mislabeled location arrives before CAPI loads, applying CAPI reconciles learned IDs.
        var capiLibrary = new FollowRouteStore(Path.Combine(directory, "capi-reconcile"), FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel capiFc = await CreateAsync(capiLibrary, FollowRouteCarrierKind.Personal, saved: true);
        capiFc.ApplyFleetCarrierJumpEvents([
            Event("CarrierLocation", "\"CarrierID\":3705241099,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"A\""),
        ]);
        await capiFc.ApplyCarrierAccountSnapshotAsync(
            CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: true)
        );
        now = Origin.AddMinutes(20);
        await capiFc.ApplyJournalEventsAsync([
            Event("CarrierLocation", "\"CarrierID\":3705241099,\"StarSystem\":\"B\",\"SystemAddress\":2"),
        ]);
        Assert.Equal(1, capiFc.ReachedCount);
    }

    [Fact]
    public async Task AuthoritativeCarrierStatsCorrectsMislabeledBootstrapCarrierLocation()
    {
        (RouteWorkspaceViewModel fc, RouteWorkspaceViewModel sc) = await CreatePairAsync(
            saved: true,
            knownIdentities: false
        );
        JournalEventEnvelope[] mislabeledBootstrap =
        [
            Event("CarrierLocation", "\"CarrierID\":2,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"A\""),
        ];
        fc.ApplyFleetCarrierJumpEvents(mislabeledBootstrap);
        sc.ApplyFleetCarrierJumpEvents(mislabeledBootstrap);

        now = Origin.AddMinutes(1);
        JournalEventEnvelope[] authoritativeStats =
        [
            Event(
                "CarrierStats",
                "\"CarrierID\":2,\"CarrierType\":\"SquadronCarrier\",\"Callsign\":\"SQU-002\",\"FuelLevel\":700"
            ),
        ];
        await fc.ApplyJournalEventsAsync(authoritativeStats);
        await sc.ApplyJournalEventsAsync(authoritativeStats);

        now = Origin.AddMinutes(16);
        JournalEventEnvelope[] untypedArrival =
        [
            Event("CarrierLocation", "\"CarrierID\":2,\"StarSystem\":\"B\",\"SystemAddress\":2"),
        ];
        await fc.ApplyJournalEventsAsync(untypedArrival);
        await sc.ApplyJournalEventsAsync(untypedArrival);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal("B", fc.NextHopName);
        Assert.Contains("Refresh to load fuel data", fc.CarrierFuelSummary);
        Assert.Equal(2, sc.ReachedCount);
        Assert.Equal("C", sc.NextHopName);
    }

    [Fact]
    public async Task LiveArrivalSerializesBehindInFlightDeferredProfileReconciliation()
    {
        FrontierAccountSnapshot capi = CreateCapiSnapshot(
            personalCallsign: "T2X-58F",
            squadronCallsign: "SQU-002",
            includeIds: false
        );
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var library = new FollowRouteStore(
                Path.Combine(directory, $"serialize-{attempt}"),
                FollowRouteKind.FleetCarrier
            );
            await library
                .ForCarrier(FollowRouteCarrierKind.Personal)
                .SaveAsAsync(
                    new FollowRouteDocument(
                        "F1",
                        library.GetPath("F1"),
                        true,
                        false,
                        0,
                        [
                            new("A", 1, new(0, 0, 0), null, false, false),
                            new("B", 2, new(100, 0, 0), null, false, false),
                            new("C", 3, new(250, 0, 0), null, false, false),
                            new("D", 4, new(400, 0, 0), null, false, false),
                        ],
                        Kind: FollowRouteKind.FleetCarrier,
                        CarrierKind: FollowRouteCarrierKind.Personal
                    ),
                    "Serialized"
                );
            FrontierAccountSnapshot? snapshot = null;
            var routes = new Routes();
            var fc = new RouteWorkspaceViewModel(
                new FollowRouteService(library.ForCarrier(FollowRouteCarrierKind.Personal)),
                new RouteNameImporter(new Resolver()),
                routes,
                new RouteWorkspaceOptions(
                    FollowRouteKind.FleetCarrier,
                    UtcNow: () => now,
                    PlannerClient: routes,
                    CarrierSnapshotSource: () => snapshot,
                    DedicatedCarrier: FollowRouteCarrierKind.Personal
                )
            );
            workspaces.Add(fc);
            await fc.UpdateContextAsync("F1", "A", 1, new(0, 0, 0));

            now = Origin.AddMinutes(16);
            JournalEventEnvelope deferredB = Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"MarketID\":3705241088,\"StarSystem\":\"B\",\"SystemAddress\":2"
            );
            await fc.ApplyJournalEventsAsync([deferredB]);
            Assert.Equal(1, fc.ReachedCount);

            now = Origin.AddMinutes(36);
            JournalEventEnvelope liveC = Event(
                "CarrierLocation",
                "\"CarrierID\":3705241088,\"StarSystem\":\"C\",\"SystemAddress\":3"
            );
            snapshot = capi;
            Task reconcile = fc.ApplyCarrierAccountSnapshotAsync(capi);
            Task liveArrival = fc.ApplyJournalEventsAsync([liveC]);
            await Task.WhenAll(reconcile, liveArrival);

            Assert.Equal(3, fc.ReachedCount);
            Assert.Equal("D", fc.NextHopName);
        }
    }

    [Fact]
    public async Task OlderDeferredArrivalCannotAdvanceRouteAfterNewerLiveArrival()
    {
        var library = new FollowRouteStore(Path.Combine(directory, "out-of-order"), FollowRouteKind.FleetCarrier);
        await library
            .ForCarrier(FollowRouteCarrierKind.Personal)
            .SaveAsAsync(
                new FollowRouteDocument(
                    "F1",
                    library.GetPath("F1"),
                    true,
                    false,
                    0,
                    [
                        new("A", 1, new(0, 0, 0), null, false, false),
                        new("B", 2, new(100, 0, 0), null, false, false),
                        new("C", 3, new(250, 0, 0), null, false, false),
                        new("D", 4, new(400, 0, 0), null, false, false),
                    ],
                    Kind: FollowRouteKind.FleetCarrier,
                    CarrierKind: FollowRouteCarrierKind.Personal
                ),
                "OutOfOrder"
            );
        FrontierAccountSnapshot? snapshot = null;
        var routes = new Routes();
        var fc = new RouteWorkspaceViewModel(
            new FollowRouteService(library.ForCarrier(FollowRouteCarrierKind.Personal)),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(
                FollowRouteKind.FleetCarrier,
                UtcNow: () => now,
                PlannerClient: routes,
                CarrierSnapshotSource: () => snapshot,
                DedicatedCarrier: FollowRouteCarrierKind.Personal
            )
        );
        workspaces.Add(fc);
        await fc.UpdateContextAsync("F1", "A", 1, new(0, 0, 0));

        // Older unresolved arrival at C arrives first (no CarrierType, no CarrierID, callsign only).
        now = Origin.AddMinutes(10);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"StarSystem\":\"C\",\"SystemAddress\":3"
            ),
        ]);
        Assert.Equal(1, fc.ReachedCount);

        // Newer explicitly identified arrival at B advances the route from A -> B.
        now = Origin.AddMinutes(20);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierLocation",
                "\"CarrierID\":3705241088,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
        ]);
        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);

        // Later CAPI load identifies T2X-58F, but the older C event must not advance past B.
        snapshot = CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: true);
        await fc.ApplyCarrierAccountSnapshotAsync(snapshot);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
    }

    [Fact]
    public async Task TransientSaveFailureRetainsDeferredArrivalForLaterRetry()
    {
        string routeRoot = Path.Combine(directory, "retry-save");
        var library = new FollowRouteStore(routeRoot, FollowRouteKind.FleetCarrier);
        FrontierAccountSnapshot? snapshot = null;
        RouteWorkspaceViewModel fc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );

        now = Origin.AddMinutes(16);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"MarketID\":3705241088,\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
        ]);
        Assert.Equal(1, fc.ReachedCount);

        FrontierAccountSnapshot capi = CreateCapiSnapshot(
            personalCallsign: "T2X-58F",
            squadronCallsign: "SQU-002",
            includeIds: false
        );
        snapshot = capi;
        string savedPath = fc.LoadedSavedRoutePath!;
        string progressPath = Path.Combine(
            Path.GetDirectoryName(savedPath)!,
            ".workspaces",
            FollowRouteCarrierKind.Personal.ToString(),
            "Progress",
            Path.GetFileName(savedPath)
        );
        string backupPath = progressPath + ".bak";
        if (File.Exists(progressPath))
        {
            File.Move(progressPath, backupPath);
        }
        Directory.CreateDirectory(progressPath);
        try
        {
            await fc.ApplyCarrierAccountSnapshotAsync(capi);
            Assert.Contains("could not be saved", fc.StatusMessage);
            Assert.Equal(1, fc.ReachedCount);
        }
        finally
        {
            Directory.Delete(progressPath);
            if (File.Exists(backupPath))
            {
                File.Move(backupPath, progressPath);
            }
        }

        // Once storage recovers, retrying reconciliation applies the still-queued arrival.
        await fc.ApplyCarrierAccountSnapshotAsync(capi);
        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
    }

    [Fact]
    public async Task RefreshedCapiSnapshotAddsSquadronIdentityAfterCachedSnapshotOmittedIt()
    {
        FrontierAccountSnapshot cachedWithoutSquadron = CreateCapiSnapshot(
            personalCallsign: "T2X-58F",
            squadronCallsign: "SQU-002",
            includeIds: false
        ) with
        {
            SquadronCarrier = null,
            SquadronCarrierFetchedAt = null,
        };
        FrontierAccountSnapshot? snapshot = cachedWithoutSquadron;
        var library = new FollowRouteStore(directory, FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel fc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );
        RouteWorkspaceViewModel sc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Squadron,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );

        // Automatic refresh completes and adds the squadron carrier to the active snapshot.
        snapshot = CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: false);
        now = Origin.AddMinutes(16);
        JournalEventEnvelope squadronJump = Event(
            "CarrierJump",
            "\"Docked\":true,\"StationName\":\"SQU-002\",\"StationType\":\"FleetCarrier\",\"MarketID\":3705241099,\"StarSystem\":\"B\",\"SystemAddress\":2"
        );
        await fc.ApplyJournalEventsAsync([squadronJump]);
        await sc.ApplyJournalEventsAsync([squadronJump]);

        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal("B", fc.NextHopName);
        Assert.Equal(2, sc.ReachedCount);
        Assert.Equal("C", sc.NextHopName);
    }

    [Fact]
    public async Task DeferredCarrierArrivalReconcilesWhenIdentityArrivesLaterAndDiscardsUnrelatedJumps()
    {
        FrontierAccountSnapshot? snapshot = null;
        var library = new FollowRouteStore(directory, FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel fc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );
        RouteWorkspaceViewModel sc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Squadron,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );

        // Jump arrives BEFORE CAPI finishes loading; neither workspace can attribute it yet.
        now = Origin.AddMinutes(16);
        JournalEventEnvelope friendJump = Event(
            "CarrierJump",
            "\"Docked\":true,\"StationName\":\"FRD-999\",\"StationType\":\"FleetCarrier\",\"MarketID\":9999,\"StarSystem\":\"B\",\"SystemAddress\":2"
        );
        JournalEventEnvelope personalJump = Event(
            "CarrierJump",
            "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"MarketID\":3705241088,\"StarSystem\":\"B\",\"SystemAddress\":2"
        );
        await fc.ApplyJournalEventsAsync([friendJump, personalJump]);
        await sc.ApplyJournalEventsAsync([friendJump, personalJump]);
        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal(1, sc.ReachedCount);

        // CAPI loads moments later without another jump event; only the matching personal carrier advances.
        snapshot = CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: false);
        await fc.ApplyCarrierAccountSnapshotAsync(snapshot);
        await sc.ApplyCarrierAccountSnapshotAsync(snapshot);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
        Assert.Equal(1, sc.ReachedCount);
        Assert.Equal("B", sc.NextHopName);

        // Subsequent untyped CarrierLocation for the learned MarketID advances personal to completion.
        now = Origin.AddMinutes(36);
        JournalEventEnvelope personalLocation = Event(
            "CarrierLocation",
            "\"CarrierID\":3705241088,\"StarSystem\":\"C\",\"SystemAddress\":3"
        );
        await fc.ApplyJournalEventsAsync([personalLocation]);
        await sc.ApplyJournalEventsAsync([personalLocation]);
        Assert.Equal(3, fc.ReachedCount);
        Assert.True(fc.IsComplete);
        Assert.Equal(1, sc.ReachedCount);

        // A pending arrival on an unsaved/dirty route also reconciles via RefreshAsync, while ResetAsync clears stale pending jumps.
        FrontierAccountSnapshot? refreshSnapshot = null;
        var refreshLibrary = new FollowRouteStore(
            Path.Combine(directory, "refresh-reconcile"),
            FollowRouteKind.FleetCarrier
        );
        RouteWorkspaceViewModel refreshFc = await CreateAsync(
            refreshLibrary,
            FollowRouteCarrierKind.Personal,
            saved: false,
            carrierSnapshotSource: () => refreshSnapshot
        );
        await refreshFc.ApplyJournalEventsAsync([personalJump]);
        Assert.Equal(1, refreshFc.ReachedCount);
        refreshSnapshot = snapshot;
        await refreshFc.RefreshAsync();
        Assert.Equal(2, refreshFc.ReachedCount);

        // Resetting or pausing clears queued unresolved arrivals so stale jumps never fire after reset.
        FrontierAccountSnapshot? resetSnapshot = null;
        var resetLibrary = new FollowRouteStore(
            Path.Combine(directory, "reset-reconcile"),
            FollowRouteKind.FleetCarrier
        );
        RouteWorkspaceViewModel resetFc = await CreateAsync(
            resetLibrary,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => resetSnapshot
        );
        await resetFc.ApplyJournalEventsAsync([personalJump]);
        await resetFc.ResetAsync();
        resetFc.SetProgressThrough(0, true);
        resetSnapshot = snapshot;
        await resetFc.ApplyCarrierAccountSnapshotAsync(snapshot);
        Assert.Equal(1, resetFc.ReachedCount);
    }

    [Fact]
    public async Task OnFootCarrierLocationAndCarrierJumpCoalesceFuelWithoutDoubleDebit()
    {
        FrontierAccountSnapshot capi = FrontierCapiSnapshotParser.Parse(
            """{"commander":{"name":"Commander","rank":{}},"ships":[]}""",
            """{"id":1,"name":{"callsign":"OWN-001"},"currentStarSystem":"A","fuel":1000,"capacity":{"freeSpace":24000,"cargoNotForSale":1000},"cargo":[{"commodity":"tritium","qty":500}]}""",
            Origin
        ) with
        {
            CarrierFetchedAt = Origin,
        };
        var library = new FollowRouteStore(directory, FollowRouteKind.FleetCarrier);
        await library
            .ForCarrier(FollowRouteCarrierKind.Personal)
            .SaveAsAsync(
                new FollowRouteDocument(
                    "F1",
                    library.GetPath("F1"),
                    true,
                    false,
                    0,
                    [
                        new("A", 1, new(0, 0, 0), null, false, false),
                        new("B", 2, new(100, 0, 0), null, false, false),
                        new("C", 3, new(250, 0, 0), null, false, false),
                    ],
                    Kind: FollowRouteKind.FleetCarrier,
                    CarrierKind: FollowRouteCarrierKind.Personal
                ),
                "Coalesced"
            );
        var routes = new Routes();
        var fc = new RouteWorkspaceViewModel(
            new FollowRouteService(library.ForCarrier(FollowRouteCarrierKind.Personal)),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(
                FollowRouteKind.FleetCarrier,
                UtcNow: () => now,
                PlannerClient: routes,
                CarrierSnapshotSource: () => capi,
                DedicatedCarrier: FollowRouteCarrierKind.Personal
            )
        );
        workspaces.Add(fc);
        await fc.UpdateContextAsync("F1", "A", 1, new(0, 0, 0));
        fc.ApplyFleetCarrierJumpEvents([
            Event("Docked", "\"StationName\":\"OWN-001\",\"StationType\":\"FleetCarrier\",\"MarketID\":1"),
            Event(
                "Disembark",
                "\"OnStation\":true,\"OnPlanet\":false,\"StationName\":\"OWN-001\",\"StationType\":\"FleetCarrier\",\"MarketID\":1"
            ),
        ]);

        now = Origin.AddMinutes(15);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierLocation",
                "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
        ]);
        now = Origin.AddMinutes(15).AddSeconds(1);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierJump",
                "\"Docked\":false,\"OnFoot\":true,\"StarSystem\":\"B\",\"SystemAddress\":2,\"StarPos\":[100,0,0]"
            ),
        ]);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Contains("Depot: 981 t", fc.CarrierFuelSummary);
    }

    [Fact]
    public async Task ProvisionalCarrierLocationDoesNotDropRealPersonalArrivalBeforeCapiLoads()
    {
        FrontierAccountSnapshot? snapshot = null;
        var library = new FollowRouteStore(Path.Combine(directory, "provisional-defer"), FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel fc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );

        // Provisional personal CarrierLocation for unrelated ID 999 at A arrives before CAPI or stats.
        fc.ApplyFleetCarrierJumpEvents([
            Event("CarrierLocation", "\"CarrierID\":999,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"A\""),
        ]);

        // Real personal carrier (ID 3705241088) arrives at B with a matching CarrierType.
        now = Origin.AddMinutes(16);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierLocation",
                "\"CarrierID\":3705241088,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
            Event(
                "CarrierLocation",
                "\"CarrierID\":3705241099,\"CarrierType\":\"SquadronCarrier\",\"StarSystem\":\"C\",\"SystemAddress\":3"
            ),
        ]);
        Assert.Equal(1, fc.ReachedCount);

        // Once CAPI confirms ID 3705241088, the provisional conflict clears and B reconciles (while Squadron C stays ignored).
        snapshot = CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: true);
        await fc.ApplyCarrierAccountSnapshotAsync(snapshot);

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
    }

    [Fact]
    public async Task StaleCarrierAccountSnapshotIsSkippedWhenSnapshotChangesWhileWaiting()
    {
        FrontierAccountSnapshot oldSnapshot = CreateCapiSnapshot(
            personalCallsign: "OLD-001",
            squadronCallsign: "OSQ-002",
            includeIds: true
        );
        FrontierAccountSnapshot? currentSnapshot = null;
        var library = new FollowRouteStore(Path.Combine(directory, "stale-snapshot"), FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel fc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => currentSnapshot
        );

        now = Origin.AddMinutes(16);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"OLD-001\",\"StationType\":\"FleetCarrier\",\"MarketID\":3705241088,\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
        ]);
        Assert.Equal(1, fc.ReachedCount);

        // Commander switches away before the previously captured snapshot reaches ApplyCarrierAccountSnapshotAsync.
        await fc.ApplyCarrierAccountSnapshotAsync(oldSnapshot);
        Assert.Equal(1, fc.ReachedCount);
        Assert.DoesNotContain("OLD-001", fc.CarrierFuelSummary);

        // Applying a newer snapshot still succeeds when it matches the active source.
        FrontierAccountSnapshot newSnapshot = CreateCapiSnapshot(
            personalCallsign: "NEW-001",
            squadronCallsign: "NSQ-002",
            includeIds: true
        );
        currentSnapshot = newSnapshot;
        await fc.ApplyCarrierAccountSnapshotAsync(newSnapshot);
        Assert.Contains("NEW-001", fc.CarrierFuelSummary);
        Assert.Equal(1, fc.ReachedCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmedAheadCarrierArrivalAppliesAfterEarlierUnresolvedStopResolves(bool saved)
    {
        FrontierAccountSnapshot capiWithoutIds = CreateCapiSnapshot(
            personalCallsign: "T2X-58F",
            squadronCallsign: "SQU-002",
            includeIds: false
        );
        FrontierAccountSnapshot? snapshot = capiWithoutIds;
        var library = new FollowRouteStore(
            Path.Combine(directory, $"ahead-arrival-{saved}"),
            FollowRouteKind.FleetCarrier
        );
        var routes = new Routes();
        var fc = new RouteWorkspaceViewModel(
            new FollowRouteService(library.ForCarrier(FollowRouteCarrierKind.Personal)),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(
                FollowRouteKind.FleetCarrier,
                UtcNow: () => now,
                PlannerClient: routes,
                CarrierSnapshotSource: () => snapshot,
                DedicatedCarrier: FollowRouteCarrierKind.Personal
            )
        );
        workspaces.Add(fc);
        await fc.UpdateContextAsync("F1", "A", 1, new(0, 0, 0));
        await fc.ImportNamesAsync(["A", "B", "C", "D"]);
        fc.SetProgressThrough(0, true);
        await fc.FlushWorkspaceAsync();
        if (saved)
        {
            fc.SaveAsName = "FourHop";
            await fc.ConfirmSaveAsAsync();
        }
        await fc.ApplyCarrierAccountSnapshotAsync(capiWithoutIds);

        // Stop B arrives as an untyped CarrierLocation before the personal CarrierID is known.
        now = Origin.AddMinutes(16);
        await fc.ApplyJournalEventsAsync([
            Event("CarrierLocation", "\"CarrierID\":3705241088,\"StarSystem\":\"B\",\"SystemAddress\":2"),
        ]);
        Assert.Equal(1, fc.ReachedCount);
        Assert.Equal("B", fc.NextHopName);

        // Stop C arrives as a callsign-confirmed CarrierJump (without MarketID) while B is still unresolved.
        now = Origin.AddMinutes(36);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"StarSystem\":\"C\",\"SystemAddress\":3"
            ),
        ]);
        Assert.Equal(1, fc.ReachedCount);

        // An unrelated journal event runs reconciliation before the ID arrives and must not drop C.
        now = Origin.AddMinutes(37);
        await fc.ApplyJournalEventsAsync([
            Event("Docked", "\"StationName\":\"Jameson Memorial\",\"StationType\":\"Orbis\""),
        ]);
        Assert.Equal(1, fc.ReachedCount);

        // Once CAPI supplies CarrierID 3705241088, both B and C apply in sequence.
        snapshot = CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: true);
        await fc.ApplyCarrierAccountSnapshotAsync(snapshot);

        Assert.Equal(3, fc.ReachedCount);
        Assert.Equal("D", fc.NextHopName);

        // When the earlier unresolved B belonged to a different carrier, reconciling drops both B and the ahead C.
        var rejectedLibrary = new FollowRouteStore(
            Path.Combine(directory, $"ahead-rejected-{saved}"),
            FollowRouteKind.FleetCarrier
        );
        FrontierAccountSnapshot? rejectedSnapshot = capiWithoutIds;
        var rejectedFc = new RouteWorkspaceViewModel(
            new FollowRouteService(rejectedLibrary.ForCarrier(FollowRouteCarrierKind.Personal)),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(
                FollowRouteKind.FleetCarrier,
                UtcNow: () => now,
                PlannerClient: routes,
                CarrierSnapshotSource: () => rejectedSnapshot,
                DedicatedCarrier: FollowRouteCarrierKind.Personal
            )
        );
        workspaces.Add(rejectedFc);
        await rejectedFc.UpdateContextAsync("F1", "A", 1, new(0, 0, 0));
        await rejectedFc.ImportNamesAsync(["A", "B", "C", "D"]);
        rejectedFc.SetProgressThrough(0, true);
        await rejectedFc.FlushWorkspaceAsync();
        await rejectedFc.ApplyCarrierAccountSnapshotAsync(capiWithoutIds);

        now = Origin.AddMinutes(50);
        await rejectedFc.ApplyJournalEventsAsync([
            Event("CarrierLocation", "\"CarrierID\":9999,\"StarSystem\":\"B\",\"SystemAddress\":2"),
            Event(
                "CarrierJump",
                "\"Docked\":true,\"StationName\":\"T2X-58F\",\"StationType\":\"FleetCarrier\",\"StarSystem\":\"C\",\"SystemAddress\":3"
            ),
        ]);
        rejectedSnapshot = CreateCapiSnapshot(
            personalCallsign: "T2X-58F",
            squadronCallsign: "SQU-002",
            includeIds: true
        );
        await rejectedFc.ApplyCarrierAccountSnapshotAsync(rejectedSnapshot);

        Assert.Equal(1, rejectedFc.ReachedCount);
        Assert.Equal("B", rejectedFc.NextHopName);
    }

    [Fact]
    public async Task UntypedCarrierStatsCannotPromoteProvisionalCarrierLocationToConfirmedOwnership()
    {
        FrontierAccountSnapshot? snapshot = null;
        var library = new FollowRouteStore(
            Path.Combine(directory, "untyped-provisional"),
            FollowRouteKind.FleetCarrier
        );
        RouteWorkspaceViewModel fc = await CreateAsync(
            library,
            FollowRouteCarrierKind.Personal,
            saved: true,
            carrierSnapshotSource: () => snapshot
        );

        // Without CAPI, a mislabeled CarrierLocation for squadron ID 2 followed by untyped CarrierStats must stay provisional.
        fc.ApplyFleetCarrierJumpEvents([
            Event("CarrierLocation", "\"CarrierID\":3705241099,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"A\""),
            Event("CarrierStats", "\"CarrierID\":3705241099,\"Callsign\":\"SQU-002\",\"FuelLevel\":700"),
        ]);

        // A real personal CarrierLocation for ID 1 arrives before CAPI loads; it must be queued rather than dropped.
        now = Origin.AddMinutes(16);
        await fc.ApplyJournalEventsAsync([
            Event(
                "CarrierLocation",
                "\"CarrierID\":3705241088,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
        ]);
        Assert.Equal(1, fc.ReachedCount);

        // Loading CAPI confirms personal ID 3705241088 and squadron ID 3705241099, reconciling the deferred arrival.
        snapshot = CreateCapiSnapshot(personalCallsign: "T2X-58F", squadronCallsign: "SQU-002", includeIds: true);
        await fc.ApplyCarrierAccountSnapshotAsync(snapshot);
        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);

        // Also verify untyped CarrierJumpRequest cannot promote a provisional location; later typed CarrierStats corrects it.
        var statsLibrary = new FollowRouteStore(
            Path.Combine(directory, "untyped-request-provisional"),
            FollowRouteKind.FleetCarrier
        );
        RouteWorkspaceViewModel fc2 = await CreateAsync(statsLibrary, FollowRouteCarrierKind.Personal, saved: true);
        fc2.ApplyFleetCarrierJumpEvents([
            Event("CarrierLocation", "\"CarrierID\":2,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"A\""),
            Event(
                "CarrierJumpRequest",
                $"\"CarrierID\":2,\"SystemName\":\"B\",\"DepartureTime\":\"{Origin.AddMinutes(30):O}\""
            ),
        ]);
        now = Origin.AddMinutes(31);
        await fc2.ApplyJournalEventsAsync([
            Event(
                "CarrierLocation",
                "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
            ),
        ]);
        Assert.Equal(1, fc2.ReachedCount);

        now = Origin.AddMinutes(32);
        await fc2.ApplyJournalEventsAsync([
            Event(
                "CarrierStats",
                "\"CarrierID\":2,\"CarrierType\":\"SquadronCarrier\",\"Callsign\":\"SQU-002\",\"FuelLevel\":700"
            ),
            Event(
                "CarrierStats",
                "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"Callsign\":\"OWN-001\",\"FuelLevel\":800"
            ),
        ]);
        Assert.Equal(2, fc2.ReachedCount);
        Assert.Equal("C", fc2.NextHopName);
    }

    [Fact]
    public async Task ConcurrentMetadataEditsPreserveCommittedSavedArrivalProgress()
    {
        var library = new FollowRouteStore(
            Path.Combine(directory, "concurrent-metadata"),
            FollowRouteKind.FleetCarrier
        );
        RouteWorkspaceViewModel fc = await CreateAsync(library, FollowRouteCarrierKind.Personal, saved: true);
        fc.ApplyFleetCarrierJumpEvents(KnownCarrierStats());
        string savedPath = fc.LoadedSavedRoutePath!;

        // 1. ApplyExternalNotes and ApplyExternalFavorite replace loadedRoute while ApplyArrivalAsync is awaiting persistence.
        var gate = new QueuedSynchronizationContext();
        SynchronizationContext? previous = SynchronizationContext.Current;
        try
        {
            now = Origin.AddMinutes(16);
            Task arrivalTask = StartOnContext(
                gate,
                previous,
                () =>
                    fc.ApplyJournalEventsAsync([
                        Event(
                            "CarrierLocation",
                            "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
                        ),
                    ])
            );
            await gate.WaitForPendingAsync();

            fc.ApplyExternalNotes(savedPath, "External note during arrival");
            fc.ApplyExternalFavorite(savedPath, true);

            gate.ReleaseAll();
            await arrivalTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            gate.ReleaseAll();
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal(2, fc.ReachedCount);
        Assert.Equal("C", fc.NextHopName);
        Assert.Equal("External note during arrival", fc.RouteNotesPreview);
        Assert.True(fc.CreateSnapshot()!.IsFavorite);

        // 2. SaveNotesAsync completes while the next arrival is awaiting persistence, preserving both arrival and saved notes.
        gate.Reset();
        try
        {
            now = Origin.AddMinutes(36);
            Task arrivalTask = StartOnContext(
                gate,
                previous,
                () =>
                    fc.ApplyJournalEventsAsync([
                        Event(
                            "CarrierLocation",
                            "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"C\",\"SystemAddress\":3"
                        ),
                    ])
            );
            await gate.WaitForPendingAsync();

            fc.NotesDraft = "Saved note during arrival";
            await fc.SaveNotesAsync();

            gate.ReleaseAll();
            await arrivalTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            gate.ReleaseAll();
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal(3, fc.ReachedCount);
        Assert.True(fc.IsComplete);
        Assert.Equal("Saved note during arrival", fc.RouteNotesPreview);

        await fc.FlushWorkspaceAsync();
        RouteWorkspaceViewModel restarted = new(
            new FollowRouteService(library.ForCarrier(FollowRouteCarrierKind.Personal)),
            new RouteNameImporter(new Resolver()),
            new Routes(),
            new RouteWorkspaceOptions(
                FollowRouteKind.FleetCarrier,
                UtcNow: () => now,
                DedicatedCarrier: FollowRouteCarrierKind.Personal
            )
        );
        workspaces.Add(restarted);
        await restarted.UpdateContextAsync("F1", "C", 3, null);
        Assert.Equal(3, restarted.ReachedCount);
        Assert.Equal("Saved note during arrival", restarted.RouteNotesPreview);

        // 3. Reverse interleaving: SaveNotesAsync awaits persistence while an arrival completes first.
        var reverseLibrary = new FollowRouteStore(
            Path.Combine(directory, "concurrent-metadata-reverse"),
            FollowRouteKind.FleetCarrier
        );
        RouteWorkspaceViewModel reverseFc = await CreateAsync(
            reverseLibrary,
            FollowRouteCarrierKind.Personal,
            saved: true
        );
        reverseFc.ApplyFleetCarrierJumpEvents(KnownCarrierStats());
        reverseFc.NotesDraft = "Saved note across arrival";
        var reverseGate = new QueuedSynchronizationContext();
        try
        {
            Task saveNotesTask = StartOnContext(reverseGate, previous, reverseFc.SaveNotesAsync);
            await reverseGate.WaitForPendingAsync();

            now = Origin.AddMinutes(50);
            await reverseFc.ApplyJournalEventsAsync([
                Event(
                    "CarrierLocation",
                    "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"StarSystem\":\"B\",\"SystemAddress\":2"
                ),
            ]);

            reverseGate.ReleaseAll();
            await saveNotesTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            reverseGate.ReleaseAll();
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal(2, reverseFc.ReachedCount);
        Assert.Equal("C", reverseFc.NextHopName);
        Assert.Equal("Saved note across arrival", reverseFc.RouteNotesPreview);
        Assert.False(reverseFc.IsDirty);
    }

    [Fact]
    public async Task ManualProgressEditDuringPersistedArrivalRetainsCommittedBaselineForLaterSavedArrivals()
    {
        var store = new FollowRouteStore(Path.Combine(directory, "stale-batch-baseline"), FollowRouteKind.Standard);
        var routes = new Routes();
        var model = new RouteWorkspaceViewModel(
            new FollowRouteService(store),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(FollowRouteKind.Standard, UtcNow: () => now)
        );
        workspaces.Add(model);
        await model.UpdateContextAsync("F1", "A", 1, null);
        await model.ImportNamesAsync(["A", "B", "C", "D"]);
        model.SetProgressThrough(0, true);
        model.SaveAsName = "StandardTrip";
        await model.ConfirmSaveAsAsync();

        var bCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int committedArrivals = 0;
        model.BeforeApplyingCommittedSavedArrivalAsync = async arrival =>
        {
            Interlocked.Increment(ref committedArrivals);
            if (arrival.ReachedIndex == 1)
            {
                bCommitted.TrySetResult();
                await releaseB.Task;
            }
        };
        try
        {
            now = Origin.AddMinutes(10);
            Task arrivalTask = model.ApplyJournalEventsAsync([
                Event("FSDJump", "\"StarSystem\":\"B\",\"SystemAddress\":2"),
                Event("FSDJump", "\"StarSystem\":\"C\",\"SystemAddress\":3"),
            ]);
            await bCommitted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // User manually checks B after B's arrival save has committed, before its continuation applies.
            model.SetProgressThrough(1, true);

            releaseB.TrySetResult();
            await arrivalTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            model.BeforeApplyingCommittedSavedArrivalAsync = null;
            releaseB.TrySetResult();
        }

        // Batch stops after B without persisting C from the stale batch, while the committed baseline matches B (not dirty).
        Assert.Equal(1, committedArrivals);
        Assert.Equal(2, model.ReachedCount);
        Assert.Equal("C", model.NextHopName);
        Assert.False(model.IsDirty);

        // Next live C arrival must persist to the saved library route rather than running as an unsaved draft.
        now = Origin.AddMinutes(20);
        await model.ApplyJournalEventsAsync([Event("FSDJump", "\"StarSystem\":\"C\",\"SystemAddress\":3")]);
        Assert.Equal(3, model.ReachedCount);
        Assert.Equal("D", model.NextHopName);
        Assert.False(model.IsDirty);

        // Reloading the saved route explicitly must preserve C's persisted progress.
        await model.LoadSavedRouteAsync(Path.GetFileName(model.LoadedSavedRoutePath!), isLegacy: false);
        Assert.Equal(3, model.ReachedCount);
        Assert.Equal("D", model.NextHopName);
    }

    [Fact]
    public async Task SwitchingToIdenticalSavedRouteDuringPersistedArrivalDoesNotCorruptNewRouteBaseline()
    {
        var store = new FollowRouteStore(Path.Combine(directory, "switch-identical-route"), FollowRouteKind.Standard);
        var routes = new Routes();
        var model = new RouteWorkspaceViewModel(
            new FollowRouteService(store),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(FollowRouteKind.Standard, UtcNow: () => now)
        );
        workspaces.Add(model);
        await model.UpdateContextAsync("F1", "A", 1, null);
        await model.ImportNamesAsync(["A", "B", "C", "D"]);
        model.SetProgressThrough(0, true);
        model.SaveAsName = "FirstTrip";
        await model.ConfirmSaveAsAsync();
        string firstFileName = Path.GetFileName(model.LoadedSavedRoutePath!);

        model.SaveAsName = "SecondTrip";
        await model.ConfirmSaveAsAsync();
        string secondFileName = Path.GetFileName(model.LoadedSavedRoutePath!);

        await model.LoadSavedRouteAsync(firstFileName, isLegacy: false);

        var bCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.BeforeApplyingCommittedSavedArrivalAsync = async arrival =>
        {
            if (arrival.ReachedIndex == 1)
            {
                bCommitted.TrySetResult();
                await releaseB.Task;
            }
        };
        try
        {
            now = Origin.AddMinutes(10);
            Task arrivalTask = model.ApplyJournalEventsAsync([
                Event("FSDJump", "\"StarSystem\":\"B\",\"SystemAddress\":2"),
            ]);
            await bCommitted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Switch to another saved route that shares the exact same hops while FirstTrip's B arrival awaits continuation.
            await model.LoadSavedRouteAsync(secondFileName, isLegacy: false);

            releaseB.TrySetResult();
            await arrivalTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            model.BeforeApplyingCommittedSavedArrivalAsync = null;
            releaseB.TrySetResult();
        }

        // SecondTrip must keep its own untouched baseline (only A reached, not dirty).
        Assert.Equal(secondFileName, Path.GetFileName(model.LoadedSavedRoutePath!));
        Assert.Equal(1, model.ReachedCount);
        Assert.Equal("B", model.NextHopName);
        Assert.False(model.IsDirty);
    }

    [Fact]
    public async Task ReloadingReplacedRouteAtSameFilenameDuringPersistedArrivalDoesNotCorruptNewRouteBaseline()
    {
        var store = new FollowRouteStore(Path.Combine(directory, "reused-filename-route"), FollowRouteKind.Standard);
        var routes = new Routes();
        var model = new RouteWorkspaceViewModel(
            new FollowRouteService(store),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(FollowRouteKind.Standard, UtcNow: () => now)
        );
        workspaces.Add(model);
        await model.UpdateContextAsync("F1", "A", 1, null);
        await model.ImportNamesAsync(["A", "B", "C", "D"]);
        model.SetProgressThrough(0, true);
        model.SaveAsName = "StandardTrip";
        await model.ConfirmSaveAsAsync();
        string fileName = Path.GetFileName(model.LoadedSavedRoutePath!);

        var bCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.BeforeApplyingCommittedSavedArrivalAsync = async arrival =>
        {
            if (arrival.ReachedIndex == 1)
            {
                bCommitted.TrySetResult();
                await releaseB.Task;
            }
        };
        try
        {
            now = Origin.AddMinutes(10);
            Task arrivalTask = model.ApplyJournalEventsAsync([
                Event("FSDJump", "\"StarSystem\":\"B\",\"SystemAddress\":2"),
            ]);
            await bCommitted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Externally replace the saved JSON at the same filename with [A, X, Y, D] at progress A and reload it.
            FollowRouteLoadResult committed = await store.LoadNamedAsync("F1", fileName, isLegacy: false);
            Assert.NotNull(committed.Route);
            await store.SaveAsync(
                committed.Route with
                {
                    Hops =
                    [
                        new FollowRouteHop("A", 1, null, null, false, false),
                        new FollowRouteHop("X", 20, null, null, false, false),
                        new FollowRouteHop("Y", 21, null, null, false, false),
                        new FollowRouteHop("D", 4, null, null, false, false),
                    ],
                    LastReachedIndex = 0,
                    IsActive = true,
                }
            );
            await model.LoadSavedRouteAsync(fileName, isLegacy: false);

            releaseB.TrySetResult();
            await arrivalTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            model.BeforeApplyingCommittedSavedArrivalAsync = null;
            releaseB.TrySetResult();
        }

        // The reloaded [A, X, Y, D] route must stay at progress A (not falsely marked reached at X).
        Assert.Equal(1, model.ReachedCount);
        Assert.Equal("X", model.NextHopName);
        Assert.False(model.IsDirty);

        // Next live X arrival must persist to disk rather than running as an unsaved draft against a fabricated baseline.
        now = Origin.AddMinutes(20);
        await model.ApplyJournalEventsAsync([Event("FSDJump", "\"StarSystem\":\"X\",\"SystemAddress\":20")]);
        Assert.Equal(2, model.ReachedCount);
        Assert.Equal("Y", model.NextHopName);
        Assert.False(model.IsDirty);

        await model.LoadSavedRouteAsync(fileName, isLegacy: false);
        Assert.Equal(2, model.ReachedCount);
        Assert.Equal("Y", model.NextHopName);
    }

    [Fact]
    public async Task AutoCopyPreferenceSaveDuringPersistedArrivalRetainsCommittedArrivalAndPreference()
    {
        var store = new FollowRouteStore(Path.Combine(directory, "autocopy-during-arrival"), FollowRouteKind.Standard);
        var routes = new Routes();
        var model = new RouteWorkspaceViewModel(
            new FollowRouteService(store),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(FollowRouteKind.Standard, UtcNow: () => now)
        );
        workspaces.Add(model);
        await model.UpdateContextAsync("F1", "A", 1, null);
        await model.ImportNamesAsync(["A", "B", "C", "D"]);
        model.SetProgressThrough(0, true);
        model.SaveAsName = "AutoCopyTrip";
        await model.ConfirmSaveAsAsync();
        string fileName = Path.GetFileName(model.LoadedSavedRoutePath!);
        Assert.True(model.AutoCopy);

        // 1. Interleave DisableAutoCopyForCompetingRouteAsync() while B arrival holds arrivalLock.
        var bCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.BeforeApplyingCommittedSavedArrivalAsync = async arrival =>
        {
            if (arrival.ReachedIndex == 1)
            {
                bCommitted.TrySetResult();
                await releaseB.Task;
            }
        };
        try
        {
            now = Origin.AddMinutes(10);
            Task arrivalTask = model.ApplyJournalEventsAsync([
                Event("FSDJump", "\"StarSystem\":\"B\",\"SystemAddress\":2"),
            ]);
            await bCommitted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Task disableTask = model.DisableAutoCopyForCompetingRouteAsync();
            Assert.False(disableTask.IsCompleted);

            releaseB.TrySetResult();
            await Task.WhenAll(arrivalTask, disableTask).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            model.BeforeApplyingCommittedSavedArrivalAsync = null;
            releaseB.TrySetResult();
        }

        Assert.Equal(2, model.ReachedCount);
        Assert.Equal("C", model.NextHopName);
        Assert.False(model.AutoCopy);
        Assert.False(model.IsDirty);

        // Reload immediately after B + DisableAutoCopy to verify both reached B and AutoCopy=false persisted to disk.
        await model.LoadSavedRouteAsync(fileName, isLegacy: false);
        Assert.Equal(2, model.ReachedCount);
        Assert.Equal("C", model.NextHopName);
        Assert.False(model.AutoCopy);

        // 2. Interleave SetAutoCopyAsync(true) while C arrival holds arrivalLock.
        var cCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseC = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.BeforeApplyingCommittedSavedArrivalAsync = async arrival =>
        {
            if (arrival.ReachedIndex == 2)
            {
                cCommitted.TrySetResult();
                await releaseC.Task;
            }
        };
        try
        {
            now = Origin.AddMinutes(20);
            Task arrivalTask = model.ApplyJournalEventsAsync([
                Event("FSDJump", "\"StarSystem\":\"C\",\"SystemAddress\":3"),
            ]);
            await cCommitted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Task<bool> enableTask = model.SetAutoCopyAsync(true);
            Assert.False(enableTask.IsCompleted);

            releaseC.TrySetResult();
            await Task.WhenAll(arrivalTask, enableTask).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await enableTask);
        }
        finally
        {
            model.BeforeApplyingCommittedSavedArrivalAsync = null;
            releaseC.TrySetResult();
        }

        Assert.Equal(3, model.ReachedCount);
        Assert.Equal("D", model.NextHopName);
        Assert.True(model.AutoCopy);
        Assert.False(model.IsDirty);

        // Reload immediately after C + SetAutoCopy to verify both reached C and AutoCopy=true persisted to disk.
        await model.LoadSavedRouteAsync(fileName, isLegacy: false);
        Assert.Equal(3, model.ReachedCount);
        Assert.Equal("D", model.NextHopName);
        Assert.True(model.AutoCopy);

        // 3. Reverse interleaving: SetAutoCopyAsync(false) holds arrivalLock while D arrival arrives.
        var prefSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePref = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.BeforeApplyingSavedAutoCopyPreferenceAsync = async _ =>
        {
            prefSaved.TrySetResult();
            await releasePref.Task;
        };
        try
        {
            Task<bool> disableTask = model.SetAutoCopyAsync(false);
            await prefSaved.Task.WaitAsync(TimeSpan.FromSeconds(10));

            now = Origin.AddMinutes(30);
            Task arrivalTask = model.ApplyJournalEventsAsync([
                Event("FSDJump", "\"StarSystem\":\"D\",\"SystemAddress\":4"),
            ]);
            Assert.False(arrivalTask.IsCompleted);

            releasePref.TrySetResult();
            await Task.WhenAll(disableTask, arrivalTask).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await disableTask);
        }
        finally
        {
            model.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
            releasePref.TrySetResult();
        }

        Assert.Equal(4, model.ReachedCount);
        Assert.False(model.AutoCopy);
        Assert.False(model.IsDirty);

        await model.LoadSavedRouteAsync(fileName, isLegacy: false);
        Assert.Equal(4, model.ReachedCount);
        Assert.False(model.AutoCopy);
    }

    [Fact]
    public async Task CompetingAutoCopyDisableDuringExternalMetadataUpdateRetainsSavedTrackingEditsAndMetadata()
    {
        var store = new FollowRouteStore(
            Path.Combine(directory, "competing-autocopy-metadata"),
            FollowRouteKind.Standard
        );
        var routes = new Routes();
        var model = new RouteWorkspaceViewModel(
            new FollowRouteService(store),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(FollowRouteKind.Standard, UtcNow: () => now)
        );
        workspaces.Add(model);
        await model.UpdateContextAsync("F1", "A", 1, null);
        await model.ImportNamesAsync(["A", "B", "C", "D"]);
        model.SetProgressThrough(0, true);
        model.SaveAsName = "PauseAndFavorite";
        await model.ConfirmSaveAsAsync();
        string path = model.LoadedSavedRoutePath!;
        string fileName = Path.GetFileName(path);
        Assert.True(model.IsActive);
        Assert.True(model.AutoCopy);

        // User pauses the active saved route (pending tracking edit), then a competing route disables AutoCopy
        // while an external favorite/notes metadata replacement runs before the save continuation applies.
        model.IsActive = false;
        model.BeforeApplyingSavedAutoCopyPreferenceAsync = _ =>
        {
            model.ApplyExternalFavorite(path, isFavorite: true);
            model.ApplyExternalNotes(path, "Concurrent external note");
            return Task.CompletedTask;
        };
        try
        {
            await model.DisableAutoCopyForCompetingRouteAsync();
        }
        finally
        {
            model.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
        }

        Assert.False(model.IsActive);
        Assert.False(model.AutoCopy);
        Assert.Equal("Concurrent external note", model.RouteNotesPreview);
        Assert.False(model.IsDirty);

        await model.LoadSavedRouteAsync(fileName, isLegacy: false);
        Assert.False(model.IsActive);
        Assert.False(model.AutoCopy);

        // A newer draft progress edit made while SetAutoCopyAsync awaits persistence must not be reverted
        // and must notify two-way AutoCopy bindings.
        List<string?> changedProperties = [];
        model.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        model.BeforeApplyingSavedAutoCopyPreferenceAsync = _ =>
        {
            model.SetProgressThrough(1, true);
            return Task.CompletedTask;
        };
        try
        {
            Assert.True(await model.SetAutoCopyAsync(true));
        }
        finally
        {
            model.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
        }

        Assert.Equal(2, model.ReachedCount);
        Assert.True(model.AutoCopy);
        Assert.True(model.IsDirty);
        Assert.Contains(nameof(RouteWorkspaceViewModel.AutoCopy), changedProperties);

        // A competing-route disable that runs concurrently with pausing must also notify AutoCopy bindings.
        await model.LoadSavedRouteAsync(fileName, isLegacy: false);
        model.IsActive = true;
        await model.SaveAsync();
        Assert.True(model.AutoCopy);
        Assert.True(model.IsActive);
        changedProperties.Clear();
        model.BeforeApplyingSavedAutoCopyPreferenceAsync = _ =>
        {
            model.IsActive = false;
            return Task.CompletedTask;
        };
        try
        {
            await model.DisableAutoCopyForCompetingRouteAsync();
        }
        finally
        {
            model.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
        }

        Assert.False(model.IsActive);
        Assert.False(model.AutoCopy);
        Assert.Contains(nameof(RouteWorkspaceViewModel.AutoCopy), changedProperties);
    }

    private static Task StartOnContext(
        SynchronizationContext target,
        SynchronizationContext? restore,
        Func<Task> action
    )
    {
        SynchronizationContext.SetSynchronizationContext(target);
        try
        {
            return action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(restore);
        }
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> queue = new();
        private readonly Lock sync = new();
        private TaskCompletionSource? arrived;
        private bool passthrough;

        public override void Post(SendOrPostCallback d, object? state)
        {
            TaskCompletionSource? signal = null;
            bool dispatchImmediately;
            lock (sync)
            {
                dispatchImmediately = passthrough;
                if (!dispatchImmediately)
                {
                    queue.Enqueue((d, state));
                    signal = arrived;
                    arrived = null;
                }
            }
            if (dispatchImmediately)
            {
                ThreadPool.QueueUserWorkItem(_ => d(state));
                return;
            }
            signal?.TrySetResult();
        }

        public void Reset()
        {
            lock (sync)
            {
                passthrough = false;
            }
        }

        public Task WaitForPendingAsync()
        {
            lock (sync)
            {
                if (queue.Count > 0)
                {
                    return Task.CompletedTask;
                }
                arrived ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        public void ReleaseAll()
        {
            List<(SendOrPostCallback Callback, object? State)> pending = [];
            lock (sync)
            {
                passthrough = true;
                while (queue.Count > 0)
                {
                    pending.Add(queue.Dequeue());
                }
            }
            foreach ((SendOrPostCallback callback, object? state) in pending)
            {
                callback(state);
            }
        }
    }

    private async Task<(RouteWorkspaceViewModel Personal, RouteWorkspaceViewModel Squadron)> CreatePairAsync(
        bool saved = false,
        bool knownIdentities = true
    )
    {
        var library = new FollowRouteStore(directory, FollowRouteKind.FleetCarrier);
        RouteWorkspaceViewModel fc = await CreateAsync(library, FollowRouteCarrierKind.Personal, saved);
        RouteWorkspaceViewModel sc = await CreateAsync(library, FollowRouteCarrierKind.Squadron, saved);
        if (knownIdentities)
        {
            JournalEventEnvelope[] stats = KnownCarrierStats();
            fc.ApplyFleetCarrierJumpEvents(stats);
            sc.ApplyFleetCarrierJumpEvents(stats);
        }
        return (fc, sc);
    }

    private static FrontierAccountSnapshot CreateCapiSnapshot(
        string personalCallsign,
        string squadronCallsign,
        bool includeIds
    )
    {
        string personalId = includeIds ? "\"market\":{\"id\":\"3705241088\"}," : string.Empty;
        string squadronId = includeIds ? "\"market\":{\"id\":\"3705241099\"}," : string.Empty;
        FrontierAccountSnapshot baseline = FrontierCapiSnapshotParser.Parse(
            """{"commander":{"name":"Commander","rank":{}},"ships":[]}""",
            $$$"""{"name":{"callsign":"{{{personalCallsign}}}"},{{{personalId}}}"currentStarSystem":"A","fuel":913,"capacity":{"freeSpace":20000,"cargoNotForSale":4049},"cargo":[{"commodity":"tritium","qty":4049}]}""",
            Origin
        );
        FrontierCarrierSnapshot squadron = FrontierCapiSnapshotParser
            .ParseSquadronEndpoint(
                $$$"""{"squadronCarrier":{"name":{"callsign":"{{{squadronCallsign}}}"},{{{squadronId}}}"currentStarSystem":"A","fuel":900,"capacity":{"freeSpace":50000,"cargoNotForSale":5000},"cargo":[]}}""",
                Origin
            )
            .Carrier!;
        return baseline with
        {
            SquadronCarrier = squadron,
            CarrierFetchedAt = Origin,
            SquadronCarrierFetchedAt = Origin,
        };
    }

    private JournalEventEnvelope[] KnownCarrierStats() =>
        [
            Event(
                "CarrierStats",
                "\"CarrierID\":1,\"CarrierType\":\"FleetCarrier\",\"Callsign\":\"OWN-001\",\"FuelLevel\":700,\"SpaceUsage\":{\"TotalCapacity\":25000,\"FreeSpace\":24000}"
            ),
            Event(
                "CarrierStats",
                "\"CarrierID\":2,\"CarrierType\":\"SquadronCarrier\",\"Callsign\":\"SQU-002\",\"FuelLevel\":900,\"SpaceUsage\":{\"TotalCapacity\":60000,\"FreeSpace\":50000}"
            ),
        ];

    private async Task<RouteWorkspaceViewModel> CreateAsync(
        FollowRouteStore library,
        FollowRouteCarrierKind kind,
        bool saved,
        Func<FrontierAccountSnapshot?>? carrierSnapshotSource = null
    )
    {
        var routes = new Routes();
        var model = new RouteWorkspaceViewModel(
            new FollowRouteService(library.ForCarrier(kind)),
            new RouteNameImporter(new Resolver()),
            routes,
            new RouteWorkspaceOptions(
                FollowRouteKind.FleetCarrier,
                UtcNow: () => now,
                PlannerClient: routes,
                CarrierSnapshotSource: carrierSnapshotSource,
                DedicatedCarrier: kind
            )
        );
        workspaces.Add(model);
        await model.UpdateContextAsync("F1", "A", 1, null);
        await model.ImportNamesAsync(["A", "B", "C"]);
        model.SetProgressThrough(0, true);
        await model.FlushWorkspaceAsync();
        if (saved)
        {
            model.SaveAsName = kind.ToString();
            await model.ConfirmSaveAsAsync();
        }
        return model;
    }

    private JournalEventEnvelope Request(long carrierId, string type) =>
        Event(
            "CarrierJumpRequest",
            $"\"CarrierID\":{carrierId},\"CarrierType\":\"{type}\",\"SystemName\":\"B\",\"DepartureTime\":\"{Origin.AddMinutes(15):O}\""
        );

    private JournalEventEnvelope Event(string name, string fields)
    {
        JsonObject json = JsonNode.Parse("{" + fields + "}")!.AsObject();
        json["event"] = name;
        json["timestamp"] = now.ToString("O", CultureInfo.InvariantCulture);
        Assert.True(
            JournalEventEnvelope.TryParse(json.ToJsonString(), out JournalEventEnvelope? entry, out string? error),
            error
        );
        return entry!;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (RouteWorkspaceViewModel model in workspaces)
        {
            await model.FlushWorkspaceAsync();
            model.SpanshSearch?.Dispose();
        }
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    private sealed class Resolver : IStarSystemResolver
    {
        public Task<IReadOnlyList<StarSystemReference>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<StarSystemReference>>([]);
    }

    private sealed class Routes : ISpanshRouteClient, ISpanshPlannerClient
    {
        public Task<SpanshRouteReference> SubmitAsync(
            SpanshPlannerRequest request,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(new SpanshRouteReference(Guid.Empty, request.Planner.Kind));

        public Task<IReadOnlyList<FollowRouteHop>> GetRouteAsync(
            SpanshRouteReference route,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<FollowRouteHop>>([]);
    }
}
