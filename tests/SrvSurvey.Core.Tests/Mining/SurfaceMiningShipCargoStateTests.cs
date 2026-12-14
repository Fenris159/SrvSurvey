using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Mining;

namespace SrvSurvey.Core.Tests.Mining;

public sealed class SurfaceMiningShipCargoStateTests
{
    private const string Loadout512Json = """{"event":"Loadout","CargoCapacity":512}""";
    private const string LaunchRhinoJson = """{"event":"LaunchSRV","SRVType":"mev_rhino"}""";
    private const string DockSrvJson = """{"event":"DockSRV","SRVType":"mev_rhino"}""";
    private const string TransferToShip16Json =
        """{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":16,"Direction":"toship"}]}""";

    [Fact]
    public void RhinoLaunchTracksRememberedShipCapacityTransfersAndRefreshCycle()
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents(null);
        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);
        Assert.Equal(0, state.TrackedUsed);

        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":24}"""),
            Parse(LaunchRhinoJson),
            Parse("""{"event":"Cargo","Vessel":"SRV","Count":12}"""),
        ]);

        Assert.True(state.IsTracking);
        Assert.Equal(512, state.TrackedCapacity);
        Assert.Equal(24, state.TrackedUsed);

        state.ApplyJournalEvent(
            Parse(
                """{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":36,"Direction":"ToShip"},{"Type":"ruby","Count":10,"Direction":"toship"}]}"""
            )
        );
        Assert.Equal(70, state.TrackedUsed);

        state.ApplyJournalEvent(
            Parse("""{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":6,"Direction":"tosrv"}]}""")
        );
        Assert.Equal(64, state.TrackedUsed);

        state.ApplyJournalEvent(Parse("""{"event":"Disembark","SRV":true}"""));
        state.ApplyJournalEvent(Parse("""{"event":"Embark","SRV":true}"""));
        Assert.True(state.IsTracking);
        Assert.Equal(512, state.TrackedCapacity);
        Assert.Equal(64, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(DockSrvJson));
        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);
        Assert.Equal(0, state.TrackedUsed);

        state.ApplyJournalEvents([
            Parse("""{"event":"Loadout","CargoCapacity":720}"""),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":40}"""),
            Parse("""{"event":"LaunchSRV","SRVType":"MEV_RHINO"}"""),
        ]);

        Assert.True(state.IsTracking);
        Assert.Equal(720, state.TrackedCapacity);
        Assert.Equal(40, state.TrackedUsed);
    }

    [Fact]
    public void CargoEventSupportsCountInventoryArrayMissingVesselAndDeployedShipSync()
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse(
                """{"event":"Cargo","Vessel":"Ship","Inventory":[{"Name":"gold","Count":12},{"Name":"ruby","Count":8},{"Name":"bad","Count":-3}]}"""
            ),
            Parse(LaunchRhinoJson),
        ]);
        Assert.Equal(20, state.TrackedUsed);

        state.ApplyJournalEvent(Parse("""{"event":"Cargo","Count":99}"""));
        Assert.Equal(20, state.TrackedUsed);

        state.ApplyJournalEvent(Parse("""{"event":"Cargo","Vessel":"Ship","Count":25}"""));
        Assert.Equal(25, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(DockSrvJson));
        state.ApplyJournalEvent(
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":-5,"Inventory":[{"Name":"gold","Count":9}]}""")
        );
        state.ApplyJournalEvent(Parse("""{"event":"Cargo","Vessel":"Ship"}"""));
        state.ApplyJournalEvent(Parse("""{"event":"Cargo","Vessel":"SRV","Count":44}"""));
        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.Equal(9, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(DockSrvJson));
        state.ApplyJournalEvent(Parse("""{"event":"Cargo","Inventory":[]}"""));
        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.Equal(0, state.TrackedUsed);
    }

    [Fact]
    public void TransfersHandleClampingOverflowMalformedPayloadsAndCarrierDirection()
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse("""{"event":"Loadout","CargoCapacity":64}"""),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":50}"""),
            Parse(
                """{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":10,"Direction":"tocarrier"},{"Type":"gold","Count":5,"Direction":"toship"},{"Type":"gold","Count":3,"Direction":"tosrv"}]}"""
            ),
            Parse(LaunchRhinoJson),
        ]);
        Assert.Equal(42, state.TrackedUsed);

        state.ApplyJournalEvent(Parse("""{"event":"CargoTransfer"}"""));
        state.ApplyJournalEvent(
            Parse(
                """{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":0,"Direction":"toship"},{"Type":"gold","Count":5,"Direction":"tocarrier"},{"Type":"gold","Count":5,"Direction":"other"}]}"""
            )
        );
        Assert.Equal(42, state.TrackedUsed);

        state.ApplyJournalEvent(
            Parse("""{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":40,"Direction":"toship"}]}""")
        );
        Assert.Equal(82, state.TrackedUsed);

        state.ApplyJournalEvent(
            Parse("""{"event":"CargoTransfer","Transfers":[{"Type":"gold","Count":200,"Direction":"tosrv"}]}""")
        );
        Assert.Equal(0, state.TrackedUsed);
    }

    [Theory]
    [InlineData("""{"event":"Embark","SRV":false,"Taxi":false,"Multicrew":false}""", false)]
    [InlineData("""{"event":"Embark","SRV":false}""", false)]
    [InlineData("""{"event":"Embark","SRV":true}""", true)]
    [InlineData("""{"event":"Embark","SRV":false,"Taxi":true}""", true)]
    [InlineData("""{"event":"Embark","SRV":false,"Multicrew":true}""", true)]
    [InlineData("""{"event":"Embark"}""", true)]
    [InlineData("""{"event":"Disembark","SRV":true}""", true)]
    [InlineData("""{"event":"Music","MusicTrack":"Exploration"}""", true)]
    [InlineData("""{"event":"Music","MusicTrack":"MainMenu"}""", false)]
    public void EmbarkDisembarkAndMusicFollowOwnShipBoardingRules(string eventJson, bool expectedTracking)
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":18}"""),
            Parse(LaunchRhinoJson),
            Parse(eventJson),
        ]);

        Assert.Equal(expectedTracking, state.IsTracking);
        Assert.Equal(expectedTracking ? 512 : null, state.TrackedCapacity);
        Assert.Equal(expectedTracking ? 18 : 0, state.TrackedUsed);
    }

    [Theory]
    [InlineData("DockSRV")]
    [InlineData("SRVDestroyed")]
    [InlineData("SupercruiseEntry")]
    [InlineData("FSDJump")]
    [InlineData("CarrierJump")]
    [InlineData("Docked")]
    [InlineData("Shutdown")]
    public void DepartureAndBoardingEventsClearTrackingWhilePreservingShipState(string eventName)
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":32}"""),
            Parse(LaunchRhinoJson),
            Parse(TransferToShip16Json),
            Parse($$"""{"event":"{{eventName}}"}"""),
        ]);

        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);
        Assert.Equal(0, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.True(state.IsTracking);
        Assert.Equal(512, state.TrackedCapacity);
        Assert.Equal(48, state.TrackedUsed);
    }

    [Theory]
    [InlineData("Died")]
    [InlineData("Resurrect")]
    public void DeathAndResurrectClearTrackingAndResetCargoUsed(string eventName)
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":32}"""),
            Parse(LaunchRhinoJson),
            Parse($$"""{"event":"{{eventName}}"}"""),
        ]);

        Assert.False(state.IsTracking);
        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.True(state.IsTracking);
        Assert.Equal(512, state.TrackedCapacity);
        Assert.Equal(0, state.TrackedUsed);
    }

    [Theory]
    [InlineData("Fileheader")]
    [InlineData("LoadGame")]
    [InlineData("Commander")]
    [InlineData("JoinACrew")]
    [InlineData("QuitACrew")]
    public void SessionResetEventsClearBothKnownAndTrackedState(string eventName)
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":32}"""),
            Parse(LaunchRhinoJson),
            Parse($$"""{"event":"{{eventName}}"}"""),
        ]);

        Assert.False(state.IsTracking);
        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);
        Assert.Equal(0, state.TrackedUsed);
    }

    [Theory]
    [InlineData("ShipyardSwap")]
    [InlineData("ShipyardBuy")]
    [InlineData("ShipyardNew")]
    [InlineData("ModuleBuy")]
    [InlineData("ModuleSell")]
    [InlineData("ModuleSwap")]
    [InlineData("ModuleStore")]
    [InlineData("ModuleRetrieve")]
    [InlineData("FetchRemoteModule")]
    [InlineData("MassModuleStore")]
    [InlineData("SellShipOnRebuy")]
    public void OutfittingAndShipSwapEventsInvalidateCapacityUntilNextLoadout(string eventName)
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse($$"""{"event":"{{eventName}}"}"""),
            Parse(LaunchRhinoJson),
        ]);

        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);
    }

    [Theory]
    [InlineData("""{"event":"Loadout","CargoCapacity":0}""")]
    [InlineData("""{"event":"Loadout","CargoCapacity":-8}""")]
    [InlineData("""{"event":"Loadout"}""")]
    [InlineData("""{"event":"Loadout","CargoCapacity":"512"}""")]
    public void NonPositiveOrMissingLoadoutCapacityClearsKnownCapacity(string loadoutJson)
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([Parse(Loadout512Json), Parse(loadoutJson), Parse(LaunchRhinoJson)]);

        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);
    }

    [Theory]
    [InlineData("""{"event":"LaunchSRV","SRVType":"testbuggy"}""")]
    [InlineData("""{"event":"LaunchSRV","SRVType":"combat_multicrew_srv_01"}""")]
    [InlineData("""{"event":"LaunchSRV"}""")]
    public void LaunchingNonRhinoSrvClearsActiveTrackingWithoutLosingShipState(string launchJson)
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse("""{"event":"Cargo","Vessel":"Ship","Count":14}"""),
            Parse(LaunchRhinoJson),
            Parse(launchJson),
        ]);

        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);
        Assert.Equal(0, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.True(state.IsTracking);
        Assert.Equal(512, state.TrackedCapacity);
        Assert.Equal(14, state.TrackedUsed);
    }

    [Fact]
    public void ShipSideDeltaEventsUpdateKnownCargoOnlyWhileNotDeployedInRhino()
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvents([
            Parse(Loadout512Json),
            Parse("""{"event":"MarketBuy","Count":20}"""),
            Parse("""{"event":"BuyDrones","Count":10}"""),
            Parse("""{"event":"CollectCargo"}"""),
            Parse("""{"event":"MiningRefined"}"""),
            Parse("""{"event":"LaunchDrone"}"""),
            Parse("""{"event":"MarketSell","Count":5}"""),
            Parse("""{"event":"EjectCargo","Count":2}"""),
            Parse("""{"event":"SellDrones","Count":3}"""),
            Parse("""{"event":"SearchAndRescue","Count":1}"""),
            Parse("""{"event":"CargoDepot","UpdateType":"Collect","Count":6}"""),
            Parse("""{"event":"CargoDepot","UpdateType":"Deliver","Count":4}"""),
            Parse("""{"event":"CargoDepot","UpdateType":"WingUpdate","Count":9}"""),
            Parse("""{"event":"MissionCompleted","CommodityReward":[{"Name":"gold","Count":3}]}"""),
            Parse("""{"event":"MissionCompleted"}"""),
            Parse("""{"event":"ColonisationContribution","Contributions":[{"Name":"steel","Amount":2}]}"""),
            Parse("""{"event":"Synthesis","Name":"Limpet Basic"}"""),
            Parse("""{"event":"Synthesis","Name":"SRV Refuel"}"""),
            Parse("""{"event":"Synthesis"}"""),
            Parse("""{"event":"Scan"}"""),
            Parse(LaunchRhinoJson),
        ]);

        // 20 + 10 + 1 + 1 - 1 - 5 - 2 - 3 - 1 + 6 - 4 + 3 - 2 + 4 = 27
        Assert.Equal(27, state.TrackedUsed);

        state.ApplyJournalEvents([
            Parse("""{"event":"CollectCargo"}"""),
            Parse("""{"event":"EjectCargo","Count":5}"""),
            Parse("""{"event":"Synthesis","Name":"Limpet Basic"}"""),
        ]);
        Assert.Equal(27, state.TrackedUsed);
    }

    [Fact]
    public void CompanionCargoAndStatusSeedShipCargoOnlyWhenNotDeployedInRhino()
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyJournalEvent(Parse(Loadout512Json));
        state.ApplyStatus(null);
        state.ApplyStatus(new EliteStatus { Flags = StatusFlags.InSrv, Cargo = 10 });
        state.ApplyStatus(new EliteStatus { Flags = StatusFlags.InMainShip, Cargo = double.NaN });
        state.ApplyStatus(new EliteStatus { Flags = StatusFlags.InMainShip, Cargo = -2 });
        state.ApplyStatus(new EliteStatus { Flags = StatusFlags.InMainShip, Cargo = 15 });
        state.ApplyStatus(new EliteStatus { Flags = StatusFlags.InMainShip, Cargo = 99 });

        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.Equal(15, state.TrackedUsed);

        state.ApplyCompanionCargo(new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "Ship", 400, []));
        state.ApplyStatus(new EliteStatus { Flags = StatusFlags.InMainShip, Cargo = 400 });
        Assert.Equal(15, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(DockSrvJson));
        state.ApplyCompanionCargo(null);
        state.ApplyCompanionCargo(new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "SRV", 72, []));
        state.ApplyCompanionCargo(new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "Ship", 88, []));
        state.ApplyJournalEvent(Parse(LaunchRhinoJson));
        Assert.Equal(88, state.TrackedUsed);
    }

    [Fact]
    public void ActiveSrvFallbackNeverInventsCapacityAndRespectsJournalClear()
    {
        var state = new SurfaceMiningShipCargoState();
        state.ApplyActiveSrvFallback(true);
        Assert.False(state.IsTracking);
        Assert.Null(state.TrackedCapacity);

        state.ApplyJournalEvents([Parse(Loadout512Json), Parse("""{"event":"Cargo","Vessel":"Ship","Count":20}""")]);
        state.ApplyActiveSrvFallback(true);
        Assert.True(state.IsTracking);
        Assert.Equal(512, state.TrackedCapacity);
        Assert.Equal(20, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(TransferToShip16Json));
        state.ApplyActiveSrvFallback(true);
        Assert.Equal(36, state.TrackedUsed);

        state.ApplyJournalEvent(Parse(DockSrvJson));
        state.ApplyActiveSrvFallback(true);
        Assert.False(state.IsTracking);

        state.ApplyActiveSrvFallback(false);
        state.ApplyActiveSrvFallback(true);
        Assert.True(state.IsTracking);
        Assert.Equal(36, state.TrackedUsed);
    }

    private static JournalEventEnvelope Parse(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? envelope, out _));
        return envelope!;
    }
}
