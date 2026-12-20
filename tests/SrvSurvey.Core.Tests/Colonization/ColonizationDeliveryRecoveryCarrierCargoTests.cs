using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Tests.Colonization;

public sealed partial class ColonizationDeliveryRecoveryTests
{
    [Fact]
    public async Task FailedCarrierLookupCannotAuthorizeReplayingAnUnconfirmedDeposit()
    {
        RecordingRavenClient client = CarrierClient(85);
        store.SavePendingCargoAdjustments([
            new("Test Cmdr|F123|True", 42, new() { ["steel"] = 10 }, null, null, Attempted: true, OutcomeUnknown: true),
        ]);
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        recovery.ReplaceWorkspace([], []);
        client.GateGetFleetCarrier = new();
        client.GateGetFleetCarrier.SetException(
            new RavenColonialServiceException(System.Net.HttpStatusCode.TooManyRequests, "lookup", null)
        );
        await recovery.FlushFleetCarrierCargoAsync();
        client.GateGetFleetCarrier = null;
        await recovery.FlushFleetCarrierCargoAsync();

        Assert.Empty(client.FleetCarrierAdjustments);
        Assert.True(Assert.Single(store.LoadPendingCargoAdjustments()).OutcomeUnknown);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task ProjectCarrierAcceptsTransfersOnlyWhileCommanderAndCarrierShareAnActiveBuild(
        bool retry,
        int attempts
    )
    {
        RecordingRavenClient client = CarrierClient(75);
        if (retry)
        {
            client.AdjustmentFailures.Enqueue(
                new RavenColonialServiceException(System.Net.HttpStatusCode.TooManyRequests, "cargo", null)
            );
        }
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        ColonizationProject build = Project("build", "Port", 100) with
        {
            Commanders = new()
            {
                ["Owner"] = [],
                ["Other"] = [],
                ["TEST CMDR"] = [],
            },
            LinkedFleetCarriers = [new() { MarketId = 42, Name = "ABC-123" }],
        };
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        recovery.ReplaceWorkspace([build], []);
        client.FleetCarrierResponse!.Cargo["liquid oxygen"] = 100;
        await ApplyAndSynchronizeAsync(
            recovery,
            CarrierDock(),
            Event(
                "CargoTransfer",
                """
                "Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"},
                             {"Type":"liquidoxygen","Count":10,"Direction":"tocarrier"}]
                """
            )
        );
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        await recovery.FlushFleetCarrierCargoAsync();
        Assert.Equal(85, client.FleetCarrierResponse.Cargo["steel"]);
        Assert.Equal(110, client.FleetCarrierResponse.Cargo["liquid oxygen"]);
        Assert.Empty(recovery.FleetCarriers);
        await UpdateMarketAsync(recovery, LinkedCarrierMarket(50));
        Assert.Equal(0, client.ReplaceCargoCount);

        recovery.ReplaceWorkspace(
            [
                build with
                {
                    Commanders = new() { ["Owner"] = [] },
                },
                build with
                {
                    BuildId = "other",
                    LinkedFleetCarriers = [],
                },
            ],
            []
        );
        await ApplyAndSynchronizeAsync(recovery, SquadronBankEvent(3, false));
        recovery.ReplaceWorkspace([build with { IsComplete = true }], []);
        await ApplyAndSynchronizeAsync(recovery, SquadronBankEvent(4, false));
        Assert.Equal(attempts, client.FleetCarrierAdjustments.Count);
    }

    [Theory]
    [InlineData(true, 85)]
    [InlineData(false, 65)]
    public async Task OlderMarketCannotUndoAcknowledgedTransferEvenWhenForced(bool deposit, int expected)
    {
        RecordingRavenClient client = CarrierClient(75);
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        MarketSnapshot market = LinkedCarrierMarket(75);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        await ApplyAndSynchronizeAsync(
            recovery,
            CarrierDock(),
            SquadronBankEvent(10, deposit) with
            {
                Timestamp = market.Timestamp.AddSeconds(1),
            }
        );

        await UpdateMarketAsync(recovery, market);
        await recovery.SyncFleetCarrierCargoAsync(force: true);
        Assert.Equal(0, client.ReplaceCargoCount);
        Assert.Equal(expected, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.Equal(expected, recovery.LocalCarrierCargo.GetQuantity(Carrier(75), "steel"));

        await UpdateMarketAsync(recovery, LinkedCarrierMarket(92) with { Timestamp = market.Timestamp.AddSeconds(2) });
        Assert.Equal(92, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Theory]
    [InlineData(true, 85)]
    [InlineData(false, 65)]
    public async Task RestartWhileDockedRejectsMarketOlderThanJournalMovement(bool deposit, int stock)
    {
        RecordingRavenClient client = CarrierClient(stock);
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        MarketSnapshot market = LinkedCarrierMarket(75);
        JournalEventEnvelope[] history =
        [
            CarrierDock(),
            SquadronBankEvent(10, deposit) with
            {
                Timestamp = market.Timestamp.AddSeconds(1),
            },
        ];
        recovery.ApplyJournalEvents(history, null);
        await recovery.SynchronizeLiveEventsAsync(history, allowPublishing: false);
        await UpdateMarketAsync(recovery, market);
        Assert.Empty(client.FleetCarrierAdjustments);
        Assert.Equal(0, client.ReplaceCargoCount);
        Assert.Equal(stock, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Theory]
    [InlineData(true, 85, false)]
    [InlineData(false, 65, false)]
    [InlineData(true, 85, true)]
    public async Task DisembarkPreservesOnlyEarlierShipTransfers(bool deposit, int expected, bool statusFirst)
    {
        RecordingRavenClient client = CarrierClient(75);
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        recovery.ApplyJournalEvents([CarrierDock()], null);
        MarketSnapshot market = LinkedCarrierMarket(75);
        recovery.UpdateMarket(market);
        recovery.UpdateStatus(new EliteStatus { Flags2 = StatusFlags2.OnFoot });
        if (statusFirst)
        {
            recovery.ApplyJournalEvents([], null);
            recovery.UpdateStatus(new EliteStatus { Flags2 = StatusFlags2.OnFoot });
        }
        await ApplyAndSynchronizeAsync(
            recovery,
            SquadronBankEvent(10, deposit) with
            {
                Timestamp = market.Timestamp.AddSeconds(1),
            },
            Event("Disembark", "\"OnStation\":true,\"SRV\":false") with
            {
                Timestamp = market.Timestamp.AddSeconds(2),
            },
            SquadronBankEvent(3, false) with
            {
                Timestamp = market.Timestamp.AddSeconds(3),
            }
        );

        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(expected, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.Equal(expected, recovery.LocalCarrierCargo.GetQuantity(Carrier(75), "steel"));
    }

    [Fact]
    public async Task ShipTransfersSurviveSeparateDisembarkAndEmbarkPollsDuringRavenRecovery()
    {
        RecordingRavenClient client = CarrierClient(75);
        client.AdjustmentFailures.Enqueue(
            new RavenColonialServiceException(System.Net.HttpStatusCode.TooManyRequests, "cargo", null)
        );
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        recovery.ApplyJournalEvents([CarrierDock()], null);
        recovery.UpdateStatus(new EliteStatus { Flags2 = StatusFlags2.OnFoot });
        await ApplyAndSynchronizeAsync(recovery, SquadronBankEvent(10, true));
        Assert.Equal(10, Assert.Single(store.LoadPendingCargoAdjustments()).Delta["steel"]);

        await ApplyAndSynchronizeAsync(recovery, Event("Disembark", "\"OnStation\":true,\"SRV\":false"));
        await ApplyAndSynchronizeAsync(recovery, SquadronBankEvent(8, true));
        await ApplyAndSynchronizeAsync(recovery, Event("Embark", "\"OnStation\":true,\"SRV\":false"));
        await recovery.FlushFleetCarrierCargoAsync();
        await ApplyAndSynchronizeAsync(recovery, SquadronBankEvent(3, false));

        Assert.Equal(42, recovery.CurrentDock?.MarketId);
        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(82, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.Equal([10, 10, -3], client.FleetCarrierAdjustments.Select(item => item.Changes["steel"]));
    }

    [Theory]
    [InlineData(true, 40, 85, 95)]
    [InlineData(false, 60, 65, 55)]
    public async Task SquadronSnapshotBeforeJournalCountsOnlyOneTransfer(bool deposit, int ship, int carrier, int next)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope transfer = SquadronBankEvent(10, deposit);
        cargo.Reset(ShipCargo(ship).CreateSnapshot());
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);

        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(transfer);
        await recovery.SynchronizeLiveEventsAsync([transfer], true, cargo, cargoActivity: true);
        Assert.Equal(ship, cargo.CreateSnapshot()!.GetCount("steel"));
        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(carrier, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);

        JournalEventEnvelope repeat = transfer with { Timestamp = transfer.Timestamp!.Value.AddSeconds(1) };
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(repeat);
        await recovery.SynchronizeLiveEventsAsync([repeat], true, cargo, cargoActivity: true);
        Assert.Equal(next, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Theory]
    [InlineData(false, 10, 5)]
    [InlineData(false, 10)]
    [InlineData(true, 15)]
    public async Task SquadronSnapshotCoversDelayedTransfersOfTheSameCommodity(bool undock, params int[] amounts)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        cargo.Reset(ShipCargo(35).CreateSnapshot());
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);

        JournalEventEnvelope[] batch = amounts.Select(count => SquadronBankEvent(count, true)).ToArray();
        foreach (JournalEventEnvelope entry in batch)
        {
            recovery.PrepareSquadronCargoTransferSnapshot(cargo);
            cargo.Apply(entry);
        }
        if (undock)
        {
            batch = [.. batch, Event("Undocked", "")];
        }
        recovery.ApplyJournalEvents(batch, null);
        await recovery.SynchronizeLiveEventsAsync(batch, true, cargo, cargoActivity: true);
        Assert.Equal(35, cargo.CreateSnapshot()!.GetCount("steel"));
        Assert.Equal(15, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    [Fact]
    public async Task OnFootEmptyCompanionBeforeDisembarkFallsBackToJournalTransferAmount()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope transfer = SquadronBankEvent(10, true);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(transfer);
        cargo.Reset(new CargoSnapshot(transfer.Timestamp!.Value.AddSeconds(2), "Cargo", "Ship", 0, []));
        recovery.UpdateStatus(new EliteStatus { Flags2 = StatusFlags2.OnFoot });
        recovery.ApplyJournalEvents([transfer], null);

        await recovery.SynchronizeLiveEventsAsync([transfer], true, cargo, cargoActivity: true);

        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        Assert.Equal(85, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.False(cargo.HasShipBaseline);

        JournalEventEnvelope disembark = Event("Disembark", "\"OnStation\":true,\"SRV\":false") with
        {
            Timestamp = transfer.Timestamp.Value.AddSeconds(3),
        };
        cargo.Apply(disembark);
        recovery.ApplyJournalEvents([disembark], null);
        await recovery.SynchronizeLiveEventsAsync([disembark], true, cargo, cargoActivity: true);

        Assert.Single(client.FleetCarrierAdjustments);
    }

    [Theory]
    [InlineData(40, 10)]
    [InlineData(35, 15)]
    public async Task RepeatedFullCargoEventsInOnePollPreserveFirstBaselineForMatchingTransfer(
        int secondCount,
        int expectedAdjustment
    )
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:05Z", System.Globalization.CultureInfo.InvariantCulture);
        JournalEventEnvelope firstCargo = Event(
            "Cargo",
            "\"Vessel\":\"Ship\",\"Inventory\":[{\"Name\":\"steel\",\"Count\":40}]"
        ) with
        {
            Timestamp = t0,
        };
        JournalEventEnvelope secondCargo = Event(
            "Cargo",
            $"\"Vessel\":\"Ship\",\"Inventory\":[{{\"Name\":\"steel\",\"Count\":{secondCount}}}]"
        ) with
        {
            Timestamp = t0.AddSeconds(1),
        };
        JournalEventEnvelope transfer = SquadronBankEvent(10, true) with { Timestamp = t0 };
        cargo.Apply(firstCargo);
        cargo.Apply(secondCargo);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(transfer);
        JournalEventEnvelope[] batch = [firstCargo, secondCargo, transfer];
        recovery.ApplyJournalEvents(batch, null);

        await recovery.SynchronizeLiveEventsAsync(batch, true, cargo, cargoActivity: true);

        Assert.Equal(expectedAdjustment, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        Assert.Equal(secondCount, cargo.CreateSnapshot()!.GetCount("steel"));
    }

    [Fact]
    public async Task OnFootEmptySnapshotRetainsEarlierPublishedCoverageForDelayedTransfer()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var cargo = new CargoInventoryState();
        cargo.Reset(
            new CargoSnapshot(
                t0,
                "Cargo",
                "Ship",
                30,
                [new CargoItem("steel", "Steel", 10, 0), new CargoItem("copper", "Copper", 20, 0)]
            )
        );
        cargo.Reset(
            new CargoSnapshot(t0.AddSeconds(1), "Cargo", "Ship", 20, [new CargoItem("copper", "Copper", 20, 0)])
        );
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        recovery.UpdateStatus(new EliteStatus { Flags2 = StatusFlags2.OnFoot });
        cargo.Reset(new CargoSnapshot(t0.AddSeconds(2), "Cargo", "Ship", 0, []));
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        Assert.False(cargo.HasShipBaseline);
        Assert.Single(client.FleetCarrierAdjustments);

        JournalEventEnvelope transfer = SquadronBankEvent(10, true) with { Timestamp = t0.AddSeconds(1) };
        JournalEventEnvelope disembark = Event("Disembark", "\"OnStation\":true,\"SRV\":false") with
        {
            Timestamp = t0.AddSeconds(3),
        };
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(transfer);
        cargo.Apply(disembark);
        recovery.ApplyJournalEvents([transfer, disembark], null);
        await recovery.SynchronizeLiveEventsAsync([transfer, disembark], true, cargo, cargoActivity: true);

        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(85, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task EmbarkTransferAndFreshShipSnapshotInOnePollEstablishBaselineForNextSnapshot()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(0);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:05Z", System.Globalization.CultureInfo.InvariantCulture);
        JournalEventEnvelope embark = Event("Embark", "\"OnStation\":true,\"SRV\":false") with { Timestamp = t0 };
        JournalEventEnvelope transfer = SquadronBankEvent(10, true) with { Timestamp = t0.AddSeconds(1) };
        cargo.Apply(embark);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(transfer);
        cargo.Reset(new CargoSnapshot(t0.AddSeconds(2), "Cargo", "Ship", 40, [new CargoItem("steel", "Steel", 40, 0)]));
        recovery.ApplyJournalEvents([embark, transfer], null);

        await recovery.SynchronizeLiveEventsAsync([embark, transfer], true, cargo, cargoActivity: true);

        Assert.True(cargo.HasShipBaseline);
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        cargo.Reset(new CargoSnapshot(t0.AddSeconds(3), "Cargo", "Ship", 30, [new CargoItem("steel", "Steel", 30, 0)]));
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);

        Assert.Equal([10, 10], client.FleetCarrierAdjustments.Select(item => item.Changes["steel"]));
        Assert.Equal(95, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task SuccessiveSnapshotsOfSameCommodityKeepIndividualCoverageAndTimeBounds()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        cargo.Reset(new CargoSnapshot(t0.AddSeconds(2), "Cargo", "Ship", 40, [new CargoItem("steel", "Steel", 40, 0)]));
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        cargo.Reset(new CargoSnapshot(t0.AddSeconds(4), "Cargo", "Ship", 35, [new CargoItem("steel", "Steel", 35, 0)]));
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        Assert.Equal([10, 5], client.FleetCarrierAdjustments.Select(item => item.Changes["steel"]));

        JournalEventEnvelope laterSmall = SquadronBankEvent(5, true) with { Timestamp = t0.AddSeconds(3) };
        JournalEventEnvelope earlierLarge = SquadronBankEvent(10, true) with { Timestamp = t0.AddSeconds(1) };
        foreach (JournalEventEnvelope entry in new[] { laterSmall, earlierLarge })
        {
            recovery.PrepareSquadronCargoTransferSnapshot(cargo);
            cargo.Apply(entry);
        }
        recovery.ApplyJournalEvents([laterSmall, earlierLarge], null);
        await recovery.SynchronizeLiveEventsAsync([laterSmall, earlierLarge], true, cargo, cargoActivity: true);

        Assert.Equal(35, cargo.CreateSnapshot()!.GetCount("steel"));
        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Equal(90, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task PendingSnapshotOnAnotherCommodityDoesNotDuplicatePublishedTransferOnUndock()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var cargo = new CargoInventoryState();
        cargo.Reset(
            new CargoSnapshot(
                t0,
                "Cargo",
                "Ship",
                70,
                [new CargoItem("steel", "Steel", 50, 0), new CargoItem("copper", "Copper", 20, 0)]
            )
        );
        cargo.Reset(
            new CargoSnapshot(
                t0.AddSeconds(1),
                "Cargo",
                "Ship",
                60,
                [new CargoItem("steel", "Steel", 40, 0), new CargoItem("copper", "Copper", 20, 0)]
            )
        );
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        JournalEventEnvelope copperCargo = Event(
            "Cargo",
            "\"Vessel\":\"Ship\",\"Inventory\":[{\"Name\":\"steel\",\"Count\":40},{\"Name\":\"copper\",\"Count\":15}]"
        ) with
        {
            Timestamp = t0.AddSeconds(2),
        };
        JournalEventEnvelope steelTransfer = SquadronBankEvent(10, true) with { Timestamp = t0.AddSeconds(1) };
        JournalEventEnvelope undocked = Event("Undocked", "") with { Timestamp = t0.AddSeconds(3) };
        cargo.Apply(copperCargo);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(steelTransfer);
        cargo.Apply(undocked);
        JournalEventEnvelope[] batch = [copperCargo, steelTransfer, undocked];
        recovery.ApplyJournalEvents(batch, null);
        await recovery.SynchronizeLiveEventsAsync(batch, true, cargo, cargoActivity: true);

        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(85, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task DisembarkEmbarkAndFreshShipSnapshotInOnePollEstablishNewBaseline()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:05Z", System.Globalization.CultureInfo.InvariantCulture);
        JournalEventEnvelope transfer = SquadronBankEvent(10, true) with { Timestamp = t0 };
        JournalEventEnvelope disembark = Event("Disembark", "\"OnStation\":true,\"SRV\":false") with
        {
            Timestamp = t0.AddSeconds(1),
        };
        JournalEventEnvelope embark = Event("Embark", "\"OnStation\":true,\"SRV\":false") with
        {
            Timestamp = t0.AddSeconds(2),
        };
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(transfer);
        cargo.Apply(disembark);
        cargo.Apply(embark);
        cargo.Reset(new CargoSnapshot(t0.AddSeconds(3), "Cargo", "Ship", 40, [new CargoItem("steel", "Steel", 40, 0)]));
        JournalEventEnvelope[] batch = [transfer, disembark, embark];
        recovery.ApplyJournalEvents(batch, null);

        await recovery.SynchronizeLiveEventsAsync(batch, true, cargo, cargoActivity: true);

        Assert.True(cargo.HasShipBaseline);
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        cargo.Reset(new CargoSnapshot(t0.AddSeconds(4), "Cargo", "Ship", 30, [new CargoItem("steel", "Steel", 30, 0)]));
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);

        Assert.Equal([10, 10], client.FleetCarrierAdjustments.Select(item => item.Changes["steel"]));
        Assert.Equal(95, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstCompanionSnapshotAfterSkippedTransferUsesJournalTransferAmount(bool onFoot)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        var cargo = new CargoInventoryState();
        JournalEventEnvelope transfer = SquadronBankEvent(10, true);
        // Simulate AwaitFreshProviderCargoSnapshot skipping transfer capture before Cargo.json initializes state.
        cargo.Reset(
            new CargoSnapshot(
                transfer.Timestamp!.Value.AddSeconds(1),
                "Cargo",
                "Ship",
                onFoot ? 0 : 40,
                onFoot ? [] : [new CargoItem("steel", "Steel", 40, 0)]
            )
        );
        if (onFoot)
        {
            recovery.UpdateStatus(new EliteStatus { Flags2 = StatusFlags2.OnFoot });
        }
        recovery.ApplyJournalEvents([transfer], null);

        await recovery.SynchronizeLiveEventsAsync([transfer], true, cargo, cargoActivity: true);

        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        Assert.Equal(85, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task PreTransferPostEmbarkSnapshotDoesNotDuplicateTransferOnLaterSnapshot()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(0);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:05Z", System.Globalization.CultureInfo.InvariantCulture);
        JournalEventEnvelope embark = Event("Embark", "\"OnStation\":true,\"SRV\":false") with { Timestamp = t0 };
        JournalEventEnvelope transfer = SquadronBankEvent(10, true) with { Timestamp = t0.AddSeconds(2) };
        cargo.Apply(embark);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(transfer);
        // Delayed pre-transfer Cargo.json from t1 (after embark t0, before transfer t2) showing 50.
        cargo.Reset(new CargoSnapshot(t0.AddSeconds(1), "Cargo", "Ship", 50, [new CargoItem("steel", "Steel", 50, 0)]));
        recovery.ApplyJournalEvents([embark, transfer], null);

        await recovery.SynchronizeLiveEventsAsync([embark, transfer], true, cargo, cargoActivity: true);

        Assert.False(cargo.HasShipBaseline);
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        cargo.Reset(new CargoSnapshot(t0.AddSeconds(3), "Cargo", "Ship", 40, [new CargoItem("steel", "Steel", 40, 0)]));
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);

        Assert.True(cargo.HasShipBaseline);
        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(85, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task FrozenTransferRecordsResidualSnapshotMovementForDelayedSecondTransfer()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:05Z", System.Globalization.CultureInfo.InvariantCulture);
        JournalEventEnvelope first = SquadronBankEvent(10, true) with { Timestamp = t0 };
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(first);
        cargo.Reset(new CargoSnapshot(t0.AddSeconds(1), "Cargo", "Ship", 35, [new CargoItem("steel", "Steel", 35, 0)]));
        recovery.ApplyJournalEvents([first], null);

        await recovery.SynchronizeLiveEventsAsync([first], true, cargo, cargoActivity: true);
        Assert.Equal(15, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        JournalEventEnvelope delayed = SquadronBankEvent(5, true) with { Timestamp = t0.AddSeconds(1) };
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(delayed);
        recovery.ApplyJournalEvents([delayed], null);
        await recovery.SynchronizeLiveEventsAsync([delayed], true, cargo, cargoActivity: true);

        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(35, cargo.CreateSnapshot()!.GetCount("steel"));
        Assert.Equal(90, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task UndockingAndRepeatedSnapshotsBoundRetainedSnapshotHistory()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(100);
        var t0 = DateTimeOffset.Parse("2026-07-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 1; i <= 35; i++)
        {
            cargo.Reset(
                new CargoSnapshot(
                    t0.AddSeconds(i),
                    "Cargo",
                    "Ship",
                    100 - i,
                    [new CargoItem("steel", "Steel", 100 - i, 0)]
                )
            );
        }
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        Assert.Equal(35, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        JournalEventEnvelope undocked = Event("Undocked", "") with { Timestamp = t0.AddSeconds(40) };
        cargo.Apply(undocked);
        recovery.ApplyJournalEvents([undocked], null);
        await recovery.SynchronizeLiveEventsAsync([undocked], true, cargo, cargoActivity: true);

        // Settled movements were retired on Undocked, so a later transfer applies cleanly.
        JournalEventEnvelope later = SquadronBankEvent(2, true) with
        {
            Timestamp = t0.AddSeconds(35),
        };
        Assert.True(cargo.Apply(later));
        Assert.Equal(63, cargo.CreateSnapshot()!.GetCount("steel"));
    }

    private static readonly JournalEventEnvelope SteelBuy = Event(
        "MarketBuy",
        "\"MarketID\":42,\"Type\":\"Steel\",\"Count\":5"
    );

    /// <summary>Seeds known Frontier stock even when Raven explicitly returned a null cargo map.</summary>
    [Fact]
    public async Task CapiSeedRecoversANullRavenManifestWithoutFailingInventoryConversion()
    {
        RecordingRavenClient client = CarrierClient(75);
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { Cargo = null! };
        client.Workspace = new([], [], null, [client.FleetCarrierResponse]);
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "key", carrierSync: true);

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 90));

        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.Equal(90, client.LastReplacement!["steel"]);
        Assert.Equal(90, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Theory]
    [InlineData(false, false, 95)]
    [InlineData(true, false, 50)]
    [InlineData(false, true, 95)]
    [InlineData(true, true, 50)]
    public async Task JournalComparisonAcceptsNewerCapiWhenDockedElsewhere(bool elsewhere, bool squadron, int expected)
    {
        ColonizationDeliveryRecovery recovery = Create(CarrierClient(75));
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 100);
        if (squadron)
        {
            snapshot = snapshot with { SquadronCarrier = snapshot.Carrier, Carrier = null };
        }
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        recovery.ApplyJournalEvents(
            [CarrierDock(squadron), SteelBuy with { Timestamp = snapshot.FetchedAt.AddSeconds(1) }],
            null
        );
        var carrier = new ColonizationFleetCarrier { MarketId = 42, Name = "ABC-123" };
        Assert.Equal(95, recovery.LocalCarrierCargo.GetQuantity(carrier, "steel"));
        if (elsewhere)
        {
            recovery.ApplyJournalEvents(
                [
                    Event("Undocked", ""),
                    Event(
                        "Docked",
                        "\"MarketID\":99,\"SystemAddress\":20,\"StarSystem\":\"Test\",\"StationName\":\"Galileo\",\"StationType\":\"Coriolis\""
                    ),
                ],
                null
            );
        }
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot newer = LinkedCarrierCapiSnapshot(true, 50) with
        {
            FetchedAt = snapshot.FetchedAt.AddSeconds(2),
            CarrierFetchedAt = snapshot.FetchedAt.AddSeconds(2),
            LastStation = elsewhere ? "Galileo" : "ABC-123",
        };
        if (squadron)
        {
            newer = newer with
            {
                SquadronCarrier = newer.Carrier,
                SquadronCarrierFetchedAt = newer.CarrierFetchedAt,
                Carrier = null,
            };
        }
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(newer);
        Assert.Equal(expected, recovery.LocalCarrierCargo.GetQuantity(carrier, "steel"));
    }

    /// <summary>Market snapshots replace linked carrier cargo only after opt-in, once per market snapshot unless forced.</summary>
    [Fact]
    public async Task MarketSyncReplacesLinkedCarrierCargoOnlyWhenEnabled()
    {
        RecordingRavenClient client = CarrierClient(75);
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { DisplayName = "Supply carrier" };
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key");
        recovery.ApplyJournalEvents([CarrierDock(stationName: "Supply carrier ABC-123")], null);
        MarketSnapshot market = LinkedCarrierMarket(80, "Supply carrier ABC-123");

        await UpdateMarketAsync(recovery, market);
        await recovery.SyncFleetCarrierCargoAsync(force: true);
        Assert.False(recovery.CanSyncFleetCarrierCargo);
        Assert.Equal(0, client.ReplaceCargoCount);

        recovery.FleetCarrierCargoSyncEnabled = true;
        await UpdateMarketAsync(recovery, market with { Timestamp = market.Timestamp.AddSeconds(1) });

        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.Equal(80, client.LastReplacement?["steel"]);
        Assert.Equal(
            [
                ColonizationDeliveryNoticeKind.CarrierCargoChecking,
                ColonizationDeliveryNoticeKind.CarrierCargoUpdating,
                ColonizationDeliveryNoticeKind.CarrierCargoUpdated,
            ],
            observer.FleetCarrierStatuses.Select(notice => notice.Kind)
        );
        Assert.Equal(
            new ColonizationDeliveryNotice(
                ColonizationDeliveryNoticeKind.CarrierCargoUpdated,
                "Supply carrier",
                Count: 1
            ),
            observer.FleetCarrierStatuses[^1]
        );
        Assert.Equal([true, false], observer.BusyChanges);
        Assert.Null(observer.PendingCargo[^1]);
        Assert.Equal(80, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);

        await recovery.SyncFleetCarrierCargoAsync(force: false);
        Assert.Equal(1, client.ReplaceCargoCount);
        client.FleetCarrierResponse = client.FleetCarrierResponse with { Cargo = new() { ["steel"] = 80 } };
        await recovery.SyncFleetCarrierCargoAsync(force: true);
        Assert.Equal(ColonizationDeliveryNoticeKind.CarrierCargoCurrent, observer.FleetCarrierStatuses[^1].Kind);
    }

    /// <summary>Reports a carrier Raven does not know and a market synchronization failure.</summary>
    [Fact]
    public async Task MarketSyncReportsMissingCarrierAndFailures()
    {
        RecordingRavenClient client = CarrierClient(75);
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        client.FleetCarrierResponse = null;

        await UpdateMarketAsync(recovery, LinkedCarrierMarket(80));
        Assert.Equal(ColonizationDeliveryNoticeKind.CarrierNotOnRaven, observer.FleetCarrierStatuses[^1].Kind);

        client.FleetCarrierResponse = Carrier(75);
        client.ReplaceCargo = _ => throw new HttpRequestException("replace unavailable");
        await recovery.SyncFleetCarrierCargoAsync(force: true);

        Assert.Equal(
            new ColonizationDeliveryNotice(
                ColonizationDeliveryNoticeKind.CarrierCargoNotUpdated,
                Detail: "replace unavailable"
            ),
            observer.FleetCarrierStatuses[^1]
        );
        Assert.Equal(75, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    /// <summary>Journal market and transfer events adjust linked carriers in order only after opt-in and while live.</summary>
    [Fact]
    public async Task AdjustsLinkedCarrierFromLiveCargoEventsOnlyAfterOptIn()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            Cargo = new Dictionary<string, int> { ["steel"] = 75, ["water"] = 10 },
        };
        var client = new RecordingRavenClient
        {
            Workspace = new([], [], null, [carrier]),
            FleetCarrierResponse = carrier,
        };
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key");
        recovery.ApplyJournalEvents([CarrierDock()], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });

        await recovery.SynchronizeLiveEventsAsync([SteelBuy], allowPublishing: true);
        Assert.Empty(client.FleetCarrierAdjustments);

        recovery.FleetCarrierCargoSyncEnabled = true;
        IReadOnlyList<ColonizationDeliveryNotice> notices = await recovery.SynchronizeLiveEventsAsync(
            [
                SteelBuy,
                Event("MarketSell", "\"MarketID\":42,\"Type\":\"Water\",\"Count\":2"),
                Event(
                    "CargoTransfer",
                    """
                    "Transfers":[
                      {"Type":"Steel","Count":4,"Direction":"tocarrier"},
                      {"Type":"Water","Count":3,"Direction":"toship"}]
                    """
                ),
            ],
            allowPublishing: true
        );

        Assert.Collection(
            client.FleetCarrierAdjustments,
            call => Assert.Equal(-5, call.Changes["steel"]),
            call => Assert.Equal(2, call.Changes["water"]),
            call =>
            {
                Assert.Equal(4, call.Changes["steel"]);
                Assert.Equal(-3, call.Changes["water"]);
            }
        );
        Assert.Contains(
            notices,
            notice => notice is { Kind: ColonizationDeliveryNoticeKind.CarrierCargoAdjusted, Name: "CargoTransfer" }
        );
        Assert.Null(observer.PendingCargo[^1]);

        await recovery.SynchronizeLiveEventsAsync([SteelBuy], allowPublishing: false);
        Assert.Equal(3, client.FleetCarrierAdjustments.Count);
    }

    [Fact]
    public async Task FirstTransferToAnEmptyLinkedCarrierUpdatesRavenAndLocalInventory()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            Cargo = [],
        };
        var client = new RecordingRavenClient
        {
            Workspace = new([], [], null, [carrier]),
            FleetCarrierResponse = carrier,
        };
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "key", carrierSync: true);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        await ApplyAndSynchronizeAsync(
            recovery,
            Event(
                "Docked",
                """
                "MarketID":42,"SystemAddress":7268829636017,"StarSystem":"Katta","StationName":"ABC-123","StationType":"FleetCarrier"
                """
            )
        );

        await recovery.SynchronizeLiveEventsAsync(
            [
                Event(
                    "CargoTransfer",
                    """
                    "Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}]
                    """
                ),
            ],
            allowPublishing: true
        );

        Assert.Equal(10, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.Equal(42, Assert.Single(client.FleetCarrierAdjustments).MarketId);
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>Journal deltas recorded during a market baseline wait and replay after the absolute replacement.</summary>
    [Fact]
    public async Task QueuesJournalCargoDeltasUntilMarketBaselineCompletes()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var entered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75);
        client.GateGetFleetCarrier = gate;
        client.EnteredGetFleetCarrier = entered;
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });

        Task marketSync = UpdateMarketAsync(recovery, LinkedCarrierMarket(80));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        IReadOnlyList<ColonizationDeliveryNotice> notices = await recovery.SynchronizeLiveEventsAsync(
            [SteelBuy with { Timestamp = LinkedCarrierMarket(80).Timestamp.AddSeconds(1) }],
            allowPublishing: true
        );
        Assert.Empty(client.FleetCarrierAdjustments);
        Assert.Equal(
            new ColonizationDeliveryNotice(ColonizationDeliveryNoticeKind.CarrierCargoQueued, Count: 1),
            Assert.Single(notices)
        );

        gate.SetResult(true);
        await marketSync;

        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.Equal(-5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        Assert.Equal(ColonizationDeliveryNoticeKind.CarrierCargoUpdated, observer.FleetCarrierStatuses[^1].Kind);
    }

    /// <summary>A failed replay of queued baseline deltas is retained and reported.</summary>
    [Fact]
    public async Task QueuedBaselineReplayFailureIsRetained()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var entered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75);
        client.GateGetFleetCarrier = gate;
        client.EnteredGetFleetCarrier = entered;
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        Task marketSync = UpdateMarketAsync(recovery, LinkedCarrierMarket(75));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        await recovery.SynchronizeLiveEventsAsync(
            [SteelBuy with { Timestamp = LinkedCarrierMarket(80).Timestamp.AddSeconds(1) }],
            allowPublishing: true
        );
        client.AdjustmentFailures.Enqueue(new HttpRequestException("replay unavailable"));

        gate.SetResult(true);
        await marketSync;

        Assert.Contains(
            observer.FleetCarrierStatuses,
            notice =>
                notice
                == new ColonizationDeliveryNotice(
                    ColonizationDeliveryNoticeKind.QueuedCarrierCargoRetained,
                    Detail: "replay unavailable"
                )
        );
        Assert.Equal(-5, Assert.Single(store.LoadPendingCargoAdjustments()).Delta["steel"]);
    }

    /// <summary>An empty local carrier cache loads Raven's baseline when docking.</summary>
    [Fact]
    public async Task LoadsServerCargoBaselineWhenDockedLinkedCarrierCacheIsEmpty()
    {
        var local = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            Cargo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        };
        var client = new RecordingRavenClient
        {
            Workspace = new([], [], null, [local]),
            FleetCarrierResponse = local with { Cargo = new Dictionary<string, int> { ["aluminium"] = 50 } },
        };
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);

        IReadOnlyList<ColonizationDeliveryNotice> notices = await ApplyAndSynchronizeAsync(recovery, CarrierDock());

        Assert.Equal(50, Assert.Single(recovery.FleetCarriers).Cargo["aluminium"]);
        Assert.Equal(
            new ColonizationDeliveryNotice(ColonizationDeliveryNoticeKind.CarrierBaselineLoaded, "ABC-123"),
            Assert.Single(notices)
        );

        await recovery.SynchronizeLiveEventsAsync([CarrierDock()], allowPublishing: true);
        Assert.Equal(1, client.GetFleetCarrierCount);
    }

    /// <summary>A missing or failed dock baseline is retried on the next dock.</summary>
    [Fact]
    public async Task FailedDockBaselineAllowsRetryWhenServerCarrierIsMissing()
    {
        var local = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            Cargo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        };
        var client = new RecordingRavenClient { Workspace = new([], [], null, [local]) };
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        JournalEventEnvelope docked = CarrierDock();

        await ApplyAndSynchronizeAsync(recovery, docked);
        Assert.Equal(1, client.GetFleetCarrierCount);
        Assert.Empty(Assert.Single(recovery.FleetCarriers).Cargo);

        client.GateGetFleetCarrier = new TaskCompletionSource<bool>();
        client.GateGetFleetCarrier.SetException(new HttpRequestException("baseline unavailable"));
        AssertNotice(
            await recovery.SynchronizeLiveEventsAsync([docked], allowPublishing: true),
            ColonizationDeliveryNoticeKind.CarrierBaselineNotLoaded
        );

        client.GateGetFleetCarrier = null;
        client.FleetCarrierResponse = local with { Cargo = new Dictionary<string, int> { ["aluminium"] = 50 } };
        await recovery.SynchronizeLiveEventsAsync([docked], allowPublishing: true);

        Assert.Equal(3, client.GetFleetCarrierCount);
        Assert.Equal(50, Assert.Single(recovery.FleetCarriers).Cargo["aluminium"]);
    }

    /// <summary>A CAPI seed nested inside a market baseline cannot replay queued deltas early.</summary>
    [Fact]
    public async Task DoesNotReplayQueuedCargoDeltasWhenCapiSeedOverlapsMarketBaseline()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var entered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75);
        client.GateGetFleetCarrier = gate;
        client.EnteredGetFleetCarrier = entered;
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });

        Task marketSync = UpdateMarketAsync(recovery, LinkedCarrierMarket(80));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        await recovery.SynchronizeLiveEventsAsync(
            [SteelBuy with { Timestamp = LinkedCarrierMarket(80).Timestamp.AddSeconds(1) }],
            allowPublishing: true
        );
        Assert.Empty(client.FleetCarrierAdjustments);

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 90));
        Assert.Empty(client.FleetCarrierAdjustments);

        gate.SetResult(true);
        await marketSync;
        Assert.Equal(-5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>A stale CAPI manifest is not seeded while the journal shows the commander docked at the carrier.</summary>
    [Fact]
    public async Task DoesNotSeedStaleCapiManifestWhileJournalDockedAtLinkedCarrier()
    {
        RecordingRavenClient client = CarrierClient(75);
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 90));

        Assert.Equal(0, client.ReplaceCargoCount);
        Assert.Equal(75, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    /// <summary>Seeds each linked carrier from CAPI once per session and ignores later snapshots.</summary>
    [Fact]
    public async Task SeedsCapiManifestOncePerSessionThenIgnoresLaterSnapshots()
    {
        RecordingRavenClient client = CarrierClient(75);
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(null);
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 90));
        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.Equal(90, client.LastReplacement?["steel"]);
        ColonizationDeliveryNotice seeded = observer.FleetCarrierStatuses[^1];
        Assert.Equal(ColonizationDeliveryNoticeKind.CapiCargoSeeded, seeded.Kind);
        Assert.Equal(42, seeded.Count);
        Assert.Equal(90, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 40));
        Assert.Equal(1, client.ReplaceCargoCount);
    }

    /// <summary>An accepted CAPI refresh reconciles aliases while leaving commodities outside its update alone.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptedCapiStockClearsRavenAliasesEvenWhenTheLargestStoredCountAlreadyMatches(
        bool hasUnlistedStock
    )
    {
        RecordingRavenClient client = CarrierClient(75);
        client.FleetCarrierResponse = client.FleetCarrierResponse! with
        {
            Cargo = new() { ["liquid oxygen"] = 75, ["liquidoxygen"] = 60 },
        };
        if (hasUnlistedStock)
        {
            client.FleetCarrierResponse.Cargo["steel"] = 20;
        }
        IReadOnlyDictionary<string, int>? written = null;
        client.ReplaceCargo = cargo =>
        {
            written = cargo;
            return Task.FromResult(cargo);
        };
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ReplaceWorkspace([], [client.FleetCarrierResponse]);
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 75);
        snapshot = snapshot with
        {
            Carrier = snapshot.Carrier! with { Cargo = [new("Cargo", "Liquid oxygen", 75, 0)] },
        };
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);
        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.NotNull(written);
        Assert.Equal(75, written["liquidoxygen"]);
        Assert.Equal(0, written["liquid oxygen"]);
        Assert.False(written.ContainsKey("steel"));
    }

    /// <summary>A matching CAPI manifest marks the carrier seeded without a write; a failed seed is reported.</summary>
    [Fact]
    public async Task CapiSeedSkipsMatchingManifestAndReportsFailure()
    {
        RecordingRavenClient client = CarrierClient(90);
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 90));
        Assert.Equal(0, client.ReplaceCargoCount);

        recovery.SetCommander("Other Cmdr");
        recovery.SetCommander("Test Cmdr");
        LoadWorkspace(recovery, CarrierClient(75));
        client.ReplaceCargo = _ => throw new HttpRequestException("seed unavailable");
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 90));

        Assert.Equal(
            new ColonizationDeliveryNotice(
                ColonizationDeliveryNoticeKind.CapiCargoSeedNotApplied,
                Detail: "seed unavailable"
            ),
            observer.FleetCarrierStatuses[^1]
        );
    }

    /// <summary>A squadron market buy queued behind a baseline is not applied again from the inverted ship difference.</summary>
    [Fact]
    public async Task QueuedSquadronMarketBuyDoesNotAlsoApplyInvertedShipCargoDiff()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var entered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        client.GateGetFleetCarrier = gate;
        client.EnteredGetFleetCarrier = entered;
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ReplaceWorkspace([], [client.FleetCarrierResponse! with { Cargo = [] }]);
        JournalEventEnvelope dock = CarrierDock(squadron: true, stationName: "SQD-001");
        recovery.ApplyJournalEvents([dock], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        CargoInventoryState cargo = ShipCargo(0);
        cargo.Apply(SteelBuy);

        Task dockSync = recovery.SynchronizeLiveEventsAsync([dock], true);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        await recovery.SynchronizeLiveEventsAsync(
            [SteelBuy with { Timestamp = LinkedCarrierMarket(80).Timestamp.AddSeconds(1) }],
            true,
            cargo,
            cargoActivity: true
        );
        Assert.Empty(client.FleetCarrierAdjustments);

        gate.SetResult(true);
        await dockSync;

        Assert.Equal(-5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>Squadron carrier detection follows the journal commander through later commander activation.</summary>
    [Fact]
    public void StartupSquadronDetectionSurvivesCommanderActivationAfterJournalReplay()
    {
        ColonizationDeliveryRecovery recovery = Create(CarrierClient(10, "SQD-001"));
        recovery.SetCommander(null);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], "Test Cmdr");
        recovery.SetCommander("Test Cmdr");
        Assert.Equal(42, recovery.DetectedSquadronCarrierMarketId);

        recovery.ApplyJournalEvents([], "Other Cmdr");
        recovery.SetCommander("Other Cmdr");
        Assert.Null(recovery.DetectedSquadronCarrierMarketId);
    }

    /// <summary>Squadron carriers use the inverted ship cargo difference instead of transfer journal deltas.</summary>
    [Fact]
    public async Task AdjustsLinkedSquadronCarrierFromShipCargoDiffNotTransferJournal()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "SQD-001",
            Cargo = new Dictionary<string, int> { ["steel"] = 75, ["water"] = 10 },
        };
        var client = new RecordingRavenClient
        {
            Workspace = new([], [], null, [carrier]),
            FleetCarrierResponse = carrier,
        };
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope transfer = Event(
            "CargoTransfer",
            """
            "Transfers":[
              {"Type":"Steel","Count":10,"Direction":"tocarrier"},
              {"Type":"Water","Count":3,"Direction":"toship"}]
            """
        );
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        Assert.True(cargo.HasPreservedSnapshot);
        Assert.True(cargo.Apply(transfer));

        IReadOnlyList<ColonizationDeliveryNotice> notices = await recovery.SynchronizeLiveEventsAsync(
            [transfer],
            true,
            cargo,
            cargoActivity: true
        );

        FleetCarrierAdjustmentCall adjustment = Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(10, adjustment.Changes["steel"]);
        Assert.Equal(-3, adjustment.Changes["water"]);
        Assert.Contains(
            notices,
            notice =>
                notice is { Kind: ColonizationDeliveryNoticeKind.CarrierCargoAdjusted, Name: "squadron cargo diff" }
        );
        Assert.False(cargo.HasPreservedSnapshot);
        ColonizationFleetCarrier updated = Assert.Single(recovery.FleetCarriers);
        Assert.Equal(85, updated.Cargo["steel"]);
        Assert.Equal(7, updated.Cargo["water"]);
    }

    /// <summary>A squadron market buy suppresses the next ship difference once; a later transfer still adjusts.</summary>
    [Fact]
    public async Task SkipsSquadronCargoDiffAfterMarketBuyAlreadyAdjustedCarrier()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        CargoInventoryState cargo = ShipCargo(0);
        cargo.Apply(SteelBuy);

        await recovery.SynchronizeLiveEventsAsync([SteelBuy], true, cargo, cargoActivity: true);

        Assert.Equal(-5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);

        JournalEventEnvelope transfer = Event(
            "CargoTransfer",
            """ "Transfers":[{"Type":"Steel","Count":4,"Direction":"tocarrier"}] """
        );
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        Assert.True(cargo.HasPreservedSnapshot);
        Assert.True(cargo.Apply(transfer));
        await recovery.SynchronizeLiveEventsAsync([transfer], true, cargo, cargoActivity: true);

        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Equal(4, client.FleetCarrierAdjustments[1].Changes["steel"]);
    }

    /// <summary>A transfer captured after a market buy in the same poll is still sent.</summary>
    [Fact]
    public async Task SendsSquadronTransferDiffWhenMarketBuyAndTransferShareAPoll()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope transfer = Event(
            "CargoTransfer",
            """ "Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}] """
        );
        Assert.True(cargo.Apply(SteelBuy));
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        Assert.True(cargo.Apply(transfer));
        Assert.Equal(45, cargo.CreateSnapshot()!.GetCount("steel"));

        await recovery.SynchronizeLiveEventsAsync([SteelBuy, transfer], true, cargo, cargoActivity: true);

        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Equal(-5, client.FleetCarrierAdjustments[0].Changes["steel"]);
        Assert.Equal(10, client.FleetCarrierAdjustments[1].Changes["steel"]);
    }

    /// <summary>Multiple transfers in one poll keep the first captured baseline.</summary>
    [Fact]
    public async Task CapturesFirstSquadronBaselineAcrossMultipleTransfersInOnePoll()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope first = Event(
            "CargoTransfer",
            """ "Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}] """
        );
        JournalEventEnvelope second = Event(
            "CargoTransfer",
            """ "Transfers":[{"Type":"Steel","Count":5,"Direction":"tocarrier"}] """
        );
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        Assert.True(cargo.Apply(first));
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        Assert.True(cargo.Apply(second));
        Assert.Equal(35, cargo.CreateSnapshot()!.GetCount("steel"));

        await recovery.SynchronizeLiveEventsAsync([first, second], true, cargo, cargoActivity: true);

        Assert.Equal(15, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>Without ship cargo, squadron transfers fall back to journal deltas.</summary>
    [Fact]
    public async Task FallsBackToJournalTransfersForSquadronWhenShipCargoDiffUnavailable()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });

        await recovery.SynchronizeLiveEventsAsync(
            [
                Event(
                    "CargoTransfer",
                    """
                    "Transfers":[
                      {"Type":"Steel","Count":4,"Direction":"tocarrier"},
                      {"Type":"Water","Count":3,"Direction":"toship"}]
                    """
                ),
            ],
            allowPublishing: true,
            cargoInventory: null,
            cargoActivity: false
        );

        FleetCarrierAdjustmentCall adjustment = Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(4, adjustment.Changes["steel"]);
        Assert.Equal(-3, adjustment.Changes["water"]);
    }

    /// <summary>A journal fallback consumes the preserved snapshot so the next ship difference does not duplicate it.</summary>
    [Fact]
    public async Task SkipsDuplicateSquadronDiffWhenFallbackRunsBeforeSnapshotReplay()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope transfer = Event(
            "CargoTransfer",
            """ "Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}] """
        );
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        Assert.True(cargo.Apply(transfer));

        await recovery.SynchronizeLiveEventsAsync(
            [transfer],
            allowPublishing: true,
            cargoInventory: cargo,
            cargoActivity: true,
            preferShipCargoDiffForSquadron: false
        );

        Assert.Single(client.FleetCarrierAdjustments);
        Assert.False(cargo.HasPreservedSnapshot);

        cargo.Reset(
            new CargoSnapshot(
                DateTimeOffset.Parse("2026-07-24T12:00:01Z", System.Globalization.CultureInfo.InvariantCulture),
                "Cargo",
                "Ship",
                40,
                [new CargoItem("steel", "Steel", 40, 0)]
            )
        );
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: false);

        Assert.Single(client.FleetCarrierAdjustments);
    }

    /// <summary>Squadron differences are dropped when synchronization is off, the dock is not a linked squadron carrier, or publishing is paused.</summary>
    [Fact]
    public async Task SquadronDiffIsDiscardedOutsideALinkedSquadronDock()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        CargoInventoryState cargo = ShipCargo(50);
        cargo.CaptureBeforeSnapshot();

        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        Assert.False(cargo.HasPreservedSnapshot);

        recovery.ApplyJournalEvents([CarrierDock(stationName: "SQD-001")], null);
        cargo.CaptureBeforeSnapshot();
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        Assert.False(cargo.HasPreservedSnapshot);

        cargo.CaptureBeforeSnapshot();
        await recovery.SynchronizeLiveEventsAsync([], allowPublishing: false, cargo);
        Assert.False(cargo.HasPreservedSnapshot);
        Assert.Empty(client.FleetCarrierAdjustments);
    }

    /// <summary>A squadron difference arriving during a baseline is queued without a journal time.</summary>
    [Fact]
    public async Task QueuesSquadronDiffDuringBaseline()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var entered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        client.GateGetFleetCarrier = gate;
        client.EnteredGetFleetCarrier = entered;
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ReplaceWorkspace([], [client.FleetCarrierResponse! with { Cargo = [] }]);
        JournalEventEnvelope dock = CarrierDock(squadron: true, stationName: "SQD-001");
        recovery.ApplyJournalEvents([dock], null);
        CargoInventoryState cargo = ShipCargo(50);
        Task dockSync = recovery.SynchronizeLiveEventsAsync([dock], true);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(Event("CargoTransfer", """ "Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}] """));

        IReadOnlyList<ColonizationDeliveryNotice> notices = await recovery.SynchronizeLiveEventsAsync(
            [],
            true,
            cargo,
            cargoActivity: true
        );
        gate.SetResult(true);
        await dockSync;

        Assert.Equal(
            new ColonizationDeliveryNotice(ColonizationDeliveryNoticeKind.SquadronCargoQueued, Count: 1),
            Assert.Single(notices)
        );
        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>Publishes the docked carrier, links it, and replaces its cargo from a fresh market.</summary>
    [Fact]
    public async Task PublishesCurrentCarrierAndThenReconcilesFreshMarket()
    {
        RecordingRavenClient client = CarrierClient(75);
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { DisplayName = "Supply carrier" };
        client.Workspace = new([], [], null, []);
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key");
        recovery.ApplyJournalEvents(
            [Event("ReceiveText", "\"From\":\"Supply carrier | ABC-123\""), CarrierDock()],
            null
        );
        recovery.UpdateMarket(LinkedCarrierMarket(80));

        await recovery.PublishCurrentFleetCarrierAsync();

        Assert.Equal(1, client.PublishCarrierCount);
        Assert.Equal(42, client.LastCarrierRegistration?.MarketId);
        Assert.Equal("ABC-123", client.LastCarrierRegistration?.Name);
        Assert.Equal("Supply carrier", client.LastCarrierRegistration?.DisplayName);
        Assert.Null(client.LastCarrierRegistration?.Cargo);
        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.Equal(80, client.LastReplacement?["steel"]);
        Assert.Equal(80, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.Equal(
            [
                new ColonizationDeliveryNotice(ColonizationDeliveryNoticeKind.CarrierPublishing, "ABC-123"),
                new ColonizationDeliveryNotice(
                    ColonizationDeliveryNoticeKind.CarrierPublishedCargoUpdated,
                    "Supply carrier",
                    Count: 1
                ),
            ],
            observer.FleetCarrierStatuses
        );
        Assert.Equal([true, false], observer.BusyChanges);
    }

    /// <summary>Publishing reports stale markets, already-current cargo, a failed registration, and a failed cargo replacement.</summary>
    [Fact]
    public async Task PublishReportsEachCarrierOutcome()
    {
        RecordingRavenClient client = CarrierClient(80);
        client.Workspace = new([], [], null, []);
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key");
        await recovery.PublishCurrentFleetCarrierAsync();
        Assert.Equal(0, client.PublishCarrierCount);

        recovery.ApplyJournalEvents([CarrierDock()], null);
        await recovery.PublishCurrentFleetCarrierAsync();
        Assert.Equal(
            ColonizationDeliveryNoticeKind.CarrierPublishedAwaitingMarket,
            observer.FleetCarrierStatuses[^1].Kind
        );

        recovery.UpdateMarket(LinkedCarrierMarket(80));
        await recovery.PublishCurrentFleetCarrierAsync();
        Assert.Equal(
            ColonizationDeliveryNoticeKind.CarrierPublishedCargoCurrent,
            observer.FleetCarrierStatuses[^1].Kind
        );

        recovery.UpdateMarket(LinkedCarrierMarket(60));
        client.ReplaceCargo = _ => throw new HttpRequestException("replace unavailable");
        await recovery.PublishCurrentFleetCarrierAsync();
        Assert.Equal(
            new ColonizationDeliveryNotice(
                ColonizationDeliveryNoticeKind.CarrierLinkedCargoNotUpdated,
                Detail: "replace unavailable"
            ),
            observer.FleetCarrierStatuses[^1]
        );

        var failing = new RecordingRavenClient { PublishFailure = new HttpRequestException("publish unavailable") };
        ColonizationDeliveryRecovery failingRecovery = Create(failing, apiKey: "secret-key");
        failingRecovery.ApplyJournalEvents([CarrierDock()], null);
        await failingRecovery.PublishCurrentFleetCarrierAsync();
        Assert.Equal(ColonizationDeliveryNoticeKind.CarrierNotPublished, observer.FleetCarrierStatuses[^1].Kind);
    }

    /// <summary>
    /// Recognizes an acknowledged transfer by physical inventory even when Raven renames its commodity key.
    /// </summary>
    [Fact]
    public async Task ConfirmedCargoWriteIsNotReplayedWhenRavenChangesTheCommodityAlias()
    {
        RecordingRavenClient client = CarrierClient(80, "SQD-001");
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { Cargo = new() { ["liquidoxygen"] = 75 } };
        store.SavePendingCargoAdjustments([
            new(
                "Test Cmdr|F123|True",
                42,
                new() { ["liquidoxygen"] = -5 },
                now.AddSeconds(-10),
                new() { ["liquid oxygen"] = 80 },
                Attempted: true,
                OutcomeUnknown: true
            ),
        ]);
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        recovery.ApplyJournalEvents([Event("Undocked", "")], null);
        await recovery.RetryPendingWritesAsync();
        Assert.Empty(client.FleetCarrierAdjustments);
        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(75, Assert.Single(recovery.FleetCarriers).Cargo["liquidoxygen"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedFullManifestMustPostdateBothJournalAndLocalObservation(bool journalTimeNewer)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 75);
        now = snapshot.FetchedAt.AddSeconds(journalTimeNewer ? -1 : 1);
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(false) with
        {
            Timestamp = snapshot.FetchedAt.AddSeconds(journalTimeNewer ? 1 : -1),
        };
        cargo.Apply(market);
        await recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);
        recovery.ApplyJournalEvents([Event("Undocked", "")], null);

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);

        Assert.Equal(0, client.ReplaceCargoCount);
        Assert.Single(store.LoadPendingCargoAdjustments());
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot fresh = LinkedCarrierCapiSnapshot(false, 70) with
        {
            FetchedAt = snapshot.FetchedAt.AddSeconds(2),
            CarrierFetchedAt = snapshot.FetchedAt.AddSeconds(2),
        };
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(fresh);
        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(70, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedFullManifestCannotRetireAnUndatedBankMovement(bool legacyRecord)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 75);
        now = snapshot.FetchedAt.AddSeconds(1);
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope bank = SquadronBankEvent(5, toCarrier: true);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(bank);
        await recovery.SynchronizeLiveEventsAsync([bank], true, cargo, cargoActivity: true);
        ColonizationPendingCargoAdjustment pending = Assert.Single(store.LoadPendingCargoAdjustments());
        Assert.Null(pending.RecordedAt);
        if (legacyRecord)
        {
            store.SavePendingCargoAdjustments([pending with { ObservedAt = null }]);
            recovery = SquadronRecovery(client);
        }
        recovery.ApplyJournalEvents([Event("Undocked", "")], null);
        snapshot = snapshot with { Carrier = null, SquadronCarrier = snapshot.Carrier };

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);

        Assert.Equal(0, client.ReplaceCargoCount);
        Assert.Single(store.LoadPendingCargoAdjustments());
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot fresh = LinkedCarrierCapiSnapshot(false, 80);
        fresh = fresh with
        {
            Carrier = null,
            SquadronCarrier = fresh.Carrier,
            FetchedAt = now.AddSeconds(1),
            SquadronCarrierFetchedAt = now.AddSeconds(1),
        };
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(fresh);
        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(80, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task FullManifestCannotOvertakeARetainedCargoRetryInFlight()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 85);
        store.SavePendingCargoAdjustments([
            new(
                "Test Cmdr|F123|True",
                42,
                new() { ["steel"] = 10 },
                snapshot.FetchedAt.AddSeconds(-1),
                null,
                Attempted: false,
                OutcomeUnknown: false
            ),
        ]);
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        recovery.ApplyJournalEvents([Event("Undocked", "")], null);
        var response = new TaskCompletionSource<IReadOnlyDictionary<string, int>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        client.AdjustmentResponseTask = response.Task;
        Task retry = recovery.RetryPendingWritesAsync();
        try
        {
            Assert.Single(client.FleetCarrierAdjustments);

            await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);

            Assert.Equal(0, client.ReplaceCargoCount);
        }
        finally
        {
            response.TrySetResult(new Dictionary<string, int> { ["steel"] = 85 });
            await retry.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(85, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task FailedFullManifestReplacementRetainsUncertainCargoForTheNextRefresh()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 70);
        now = snapshot.FetchedAt.AddSeconds(-2);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(false) with { Timestamp = snapshot.FetchedAt.AddSeconds(-1) };
        cargo.Apply(market);
        await recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);
        recovery.ApplyJournalEvents([Event("Undocked", "")], null);
        client.ReplaceCargo = _ =>
            Task.FromException<IReadOnlyDictionary<string, int>>(new HttpRequestException("offline"));

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);

        Assert.True(Assert.Single(store.LoadPendingCargoAdjustments()).OutcomeUnknown);
        client.ReplaceCargo = null;
        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);
        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(70, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Fact]
    public async Task TransactionsQueuedDuringFullManifestRecoveryReplayAfterItsAcknowledgement()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 80);
        now = snapshot.FetchedAt.AddSeconds(-2);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(false) with { Timestamp = snapshot.FetchedAt.AddSeconds(-1) };
        cargo.Apply(market);
        await recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);
        recovery.ApplyJournalEvents([Event("Undocked", "")], null);
        client.ReplaceCargo = async replacement =>
        {
            recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
            JournalEventEnvelope next = SquadronMarketEvent(false) with
            {
                Timestamp = snapshot.FetchedAt.AddSeconds(1),
            };
            cargo.Apply(next);
            await recovery.SynchronizeLiveEventsAsync([next], true, cargo, cargoActivity: true);
            client.FleetCarrierResponse = client.FleetCarrierResponse! with
            {
                Cargo = new Dictionary<string, int>(replacement),
            };
            return replacement;
        };

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);

        Assert.Equal(75, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Empty(store.LoadPendingCargoAdjustments());
    }

    [Fact]
    public async Task FullManifestCannotOvertakeARelativeCargoWriteInFlight()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        var response = new TaskCompletionSource<IReadOnlyDictionary<string, int>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        client.AdjustmentResponseTask = response.Task;
        now = LinkedCarrierCapiSnapshot(false, 80).FetchedAt.AddSeconds(-2);
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(false);
        cargo.Apply(market);
        Task writing = recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);
        try
        {
            Assert.Single(client.FleetCarrierAdjustments);
            recovery.ApplyJournalEvents([Event("Undocked", "")], null);

            await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(false, 80));

            Assert.Equal(0, client.ReplaceCargoCount);
        }
        finally
        {
            response.TrySetResult(new Dictionary<string, int> { ["steel"] = 70 });
            await writing.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Empty(store.LoadPendingCargoAdjustments());
    }

    [Theory]
    [InlineData(false, 75)]
    [InlineData(true, 75)]
    [InlineData(false, 0)]
    public async Task AcceptedFullSquadronManifestReconcilesUncertainAndDependentWrites(bool alreadySeeded, int total)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        client.ReplaceCargo = replacement =>
        {
            client.FleetCarrierResponse = client.FleetCarrierResponse! with { Cargo = new(replacement) };
            return Task.FromResult(replacement);
        };
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, total);
        now = snapshot.FetchedAt.AddSeconds(1);
        if (alreadySeeded)
        {
            recovery.ApplyJournalEvents([Event("Undocked", "")], null);
            await recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(false, 75));
            recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        }
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(sell: false) with
        {
            Timestamp = snapshot.FetchedAt.AddSeconds(1),
        };
        cargo.Apply(market);
        await recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);
        JournalEventEnvelope bank = SquadronBankEvent(5, toCarrier: true);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(bank);
        await recovery.SynchronizeLiveEventsAsync([bank], true, cargo, cargoActivity: true);
        Assert.Equal(2, store.LoadPendingCargoAdjustments().Count);
        recovery.ApplyJournalEvents([Event("Undocked", "")], null);
        snapshot = snapshot with
        {
            Carrier = null,
            SquadronCarrier = snapshot.Carrier,
            FetchedAt = snapshot.FetchedAt.AddSeconds(2),
            SquadronCarrierFetchedAt = snapshot.FetchedAt.AddSeconds(2),
        };

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);

        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(total, Assert.Single(recovery.FleetCarriers).Cargo.GetValueOrDefault("steel"));
        Assert.Equal(1, client.ReplaceCargoCount);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        JournalEventEnvelope next = SquadronMarketEvent(sell: true) with
        {
            Timestamp = snapshot.FetchedAt.AddSeconds(1),
        };
        cargo.Apply(next);
        await recovery.SynchronizeLiveEventsAsync([next], true, cargo, cargoActivity: true);
        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Empty(store.LoadPendingCargoAdjustments());
        Assert.Equal(total + 5, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SquadronManifestCannotRetireAnUncoveredWrite(bool stillDocked)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        global::SrvSurvey.Core.Frontier.FrontierAccountSnapshot snapshot = LinkedCarrierCapiSnapshot(false, 75);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(false) with
        {
            Timestamp = snapshot.FetchedAt.AddSeconds(stillDocked ? -1 : 1),
        };
        cargo.Apply(market);
        await recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);
        if (!stillDocked)
        {
            recovery.ApplyJournalEvents([Event("Undocked", "")], null);
        }
        snapshot = snapshot with { SquadronCarrier = snapshot.Carrier, Carrier = null };

        await recovery.SeedLinkedCarrierCargoFromCapiAsync(snapshot);

        Assert.True(Assert.Single(store.LoadPendingCargoAdjustments()).OutcomeUnknown);
        Assert.Equal(0, client.ReplaceCargoCount);
    }

    /// <summary>Count-only journal cargo must not replay a purchase or sale already retained for Raven.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SquadronMarketMovementIsConsumedBeforeTheNextCountOnlyCargo(bool sell)
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(sell);
        cargo.Apply(market);
        await recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);

        JournalEventEnvelope countOnly = Event("Cargo", $"\"Vessel\":\"Ship\",\"Count\":{(sell ? 5 : 15)}");
        Assert.False(cargo.Apply(countOnly));
        await recovery.SynchronizeLiveEventsAsync([countOnly], true, cargo, cargoActivity: true);

        Assert.Equal(sell ? 5 : -5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>Transfers and market transactions count once in either order, with or without Cargo.json.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task SquadronBankAndMarketMovementDoNotDependOnPollOrder(
        bool bankFirst,
        bool sell,
        bool companionSnapshot
    )
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope bank = SquadronBankEvent(5, toCarrier: false);
        JournalEventEnvelope market = SquadronMarketEvent(sell);
        JournalEventEnvelope[] batch = bankFirst ? [bank, market] : [market, bank];
        foreach (JournalEventEnvelope journalEvent in batch)
        {
            if (journalEvent.EventName == "CargoTransfer")
            {
                recovery.PrepareSquadronCargoTransferSnapshot(cargo);
            }
            cargo.Apply(journalEvent);
        }
        if (companionSnapshot)
        {
            cargo.Reset(cargo.CreateSnapshot());
        }

        await recovery.SynchronizeLiveEventsAsync(batch, true, cargo, cargoActivity: true);
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);

        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Equal(-5, client.FleetCarrierAdjustments[1].Changes["steel"]);
        Assert.Equal(sell ? 75 : 65, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    /// <summary>Several bank and market actions preserve one bank baseline and exclude every market delta.</summary>
    [Fact]
    public async Task SquadronInterleavedBankAndMarketMovementsAreReconciledOnce()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope[] batch =
        [
            SquadronBankEvent(3, toCarrier: true),
            SquadronMarketEvent(sell: false),
            SquadronBankEvent(4, toCarrier: false),
            SquadronMarketEvent(sell: true),
        ];
        foreach (JournalEventEnvelope journalEvent in batch)
        {
            if (journalEvent.EventName == "CargoTransfer")
            {
                recovery.PrepareSquadronCargoTransferSnapshot(cargo);
            }
            cargo.Apply(journalEvent);
        }

        await recovery.SynchronizeLiveEventsAsync(batch, true, cargo, cargoActivity: true);

        Assert.Equal(3, client.FleetCarrierAdjustments.Count);
        Assert.Equal(-1, client.FleetCarrierAdjustments[^1].Changes["steel"]);
        Assert.Equal(74, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    /// <summary>A lost market acknowledgement must not cause a second adjustment from a ship snapshot.</summary>
    [Fact]
    public async Task SquadronUnconfirmedMarketMovementIsNotRetainedTwice()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(10);
        JournalEventEnvelope market = SquadronMarketEvent(sell: false);
        cargo.Apply(market);

        await recovery.SynchronizeLiveEventsAsync([market], true, cargo, cargoActivity: true);
        await recovery.SynchronizeLiveEventsAsync([Event("Cargo", "\"Count\":15")], true, cargo, cargoActivity: true);

        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(-5, Assert.Single(store.LoadPendingCargoAdjustments()).Delta["steel"]);
    }

    /// <summary>Ship snapshots still recover bank movement when the journal omits the transfer event.</summary>
    [Fact]
    public async Task SquadronSnapshotOnlyBankMovementStillAdjustsRaven()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        CargoInventoryState cargo = ShipCargo(50);
        CargoSnapshot snapshot = ShipCargo(40).CreateSnapshot()!;
        cargo.Reset(snapshot);

        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);
        await recovery.SynchronizeLiveEventsAsync([], true, cargo, cargoActivity: true);

        Assert.Equal(10, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>A market snapshot cannot replace a squadron manifest that also includes bank storage.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SquadronMarketStockCannotReplaceCombinedCargo(bool force)
    {
        RecordingRavenClient client = CarrierClient(176, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        recovery.UpdateMarket(LinkedCarrierMarket(0, "SQD-001"));

        await recovery.SyncFleetCarrierCargoAsync(force);

        Assert.False(recovery.CanSyncFleetCarrierCargo);
        Assert.Equal(0, client.ReplaceCargoCount);
        Assert.Equal(176, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    /// <summary>Linking a squadron carrier preserves its cargo even if a fresh commodity market is open.</summary>
    [Fact]
    public async Task PublishingSquadronCarrierDoesNotReplaceCargoFromMarket()
    {
        RecordingRavenClient client = CarrierClient(176, "SQD-001");
        ColonizationDeliveryRecovery recovery = SquadronRecovery(client);
        recovery.UpdateMarket(LinkedCarrierMarket(0, "SQD-001"));

        await recovery.PublishCurrentFleetCarrierAsync();

        Assert.Equal(0, client.ReplaceCargoCount);
        Assert.Contains(
            observer.FleetCarrierStatuses,
            notice => notice.Kind == ColonizationDeliveryNoticeKind.SquadronCarrierPublished
        );
    }

    /// <summary>Desktop projects cargo before docking context, so the first dock-and-transfer poll must also freeze.</summary>
    [Fact]
    public async Task SquadronTransferCaptureSurvivesDockingContextArrivingLaterInThePoll()
    {
        RecordingRavenClient client = CarrierClient(75, "SQD-001");
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        CargoInventoryState cargo = ShipCargo(50);
        JournalEventEnvelope bank = SquadronBankEvent(5, toCarrier: false);
        JournalEventEnvelope market = SquadronMarketEvent(sell: true);
        recovery.PrepareSquadronCargoTransferSnapshot(cargo);
        cargo.Apply(bank);
        cargo.Apply(market);
        cargo.Reset(cargo.CreateSnapshot());
        JournalEventEnvelope[] batch = [CarrierDock(squadron: true, stationName: "SQD-001"), bank, market];
        recovery.ApplyJournalEvents(batch, null);

        await recovery.SynchronizeLiveEventsAsync(batch, true, cargo, cargoActivity: true);

        Assert.Equal(75, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
    }

    /// <summary>Creates a linked squadron dock with a verified main-ship context.</summary>
    private ColonizationDeliveryRecovery SquadronRecovery(RecordingRavenClient client)
    {
        ColonizationDeliveryRecovery recovery = Create(client, apiKey: "secret-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock(squadron: true, stationName: "SQD-001")], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        return recovery;
    }

    private static JournalEventEnvelope SquadronMarketEvent(bool sell) =>
        Event(sell ? "MarketSell" : "MarketBuy", "\"MarketID\":42,\"Type\":\"Steel\",\"Count\":5");

    private static JournalEventEnvelope SquadronBankEvent(int count, bool toCarrier) =>
        Event(
            "CargoTransfer",
            $$"""
            "Transfers":[{"Type":"Steel","Count":{{count}},"Direction":"{{(toCarrier ? "tocarrier" : "toship")}}"}]
            """
        );
}
