using System.Globalization;
using System.Net;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class ColonizationViewModelTests
{
    private DateTimeOffset recoveryTime = DateTimeOffset.UtcNow;

    /// <summary>Linking squadron cargo explains its sync sources without suggesting a market-only replacement.</summary>
    [Fact]
    public void SquadronPublishMessageDescribesManifestAndLiveCargoSync()
    {
        string message = ColonizationDeliveryMessages.Describe(
            new ColonizationDeliveryNotice(ColonizationDeliveryNoticeKind.SquadronCarrierPublished, "SQD-001")
        );

        Assert.Contains("SQD-001", message);
        Assert.Contains("Frontier manifests and live cargo movements", message);
    }

    /// <summary>Loads the replacement commander automatically after the obsolete request releases its busy ownership.</summary>
    [Fact]
    public async Task CommanderSwitchQueuesReplacementRefresh()
    {
        var gate = new TaskCompletionSource<ColonizationCommanderProjects>();
        var client = new StubRavenColonialClient
        {
            LoadWorkspace = name =>
                name == "Old"
                    ? gate.Task
                    : Task.FromResult(new ColonizationCommanderProjects([Project("new", "Port", 100)], [], null, [])),
        };
        using ColonizationViewModel vm = Create(client);
        vm.IsEnabled = true;
        Task old = vm.SetCommanderAsync("Old");
        await vm.SetCommanderAsync("New");
        gate.SetResult(new([], [], null, []));
        await old;
        Assert.Equal("New", vm.CommanderName);
        Assert.Equal("new", Assert.Single(vm.Projects).Project.BuildId);
        Assert.Equal(2, client.LoadCount);
    }

    /// <summary>Never stores or applies a key validated for an invalidated profile.</summary>
    [Fact]
    public async Task KeyValidationCannotMigrateToReplacementProfile()
    {
        var gate = new TaskCompletionSource<string?>();
        var client = new StubRavenColonialClient { ApiKeyValidation = gate };
        using ColonizationViewModel vm = Create(client);
        await vm.SetCommanderAsync("Test Cmdr");
        vm.SetCommanderProfile("F123", true, null);
        vm.RavenApiKey = "old-key";
        Task save = vm.SaveRavenApiKeyAsync();
        vm.SetCommanderProfile("F456", false, "new-key");
        gate.SetResult("Test Cmdr");
        await save;
        CommanderProfileLoadResult profile = await new CommanderProfileStore(directory).LoadAsync("F456", false);
        Assert.NotEqual("old-key", profile.Data?.RavenColonialApiKey);
        Assert.Equal("new-key", vm.RavenApiKey);
    }

    /// <summary>Attributes a market transaction to its event-time dock despite a later undock in the same poll.</summary>
    [Fact]
    public async Task SynchronizesCargoBeforeBatchUndock()
    {
        StubRavenColonialClient client = CarrierClient();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        JournalEventEnvelope[] batch =
        [
            CarrierDock(),
            Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5"),
            Event("Undocked", "\"StationName\":\"ABC-123\""),
        ];
        vm.ApplyJournalEvents(batch);
        await vm.SynchronizeLiveProjectsAsync(batch, true);
        Assert.Equal(-5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
    }

    /// <summary>Reconciles a consumed squadron difference after failure instead of silently losing it.</summary>
    [Fact]
    public async Task RetainsFailedSquadronCargoAdjustment()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(
            new RavenColonialServiceException(HttpStatusCode.TooManyRequests, "adjust", "unavailable")
        );
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock(squadron: true)]);
        var cargo = new CargoInventoryState();
        cargo.Apply(Event("Cargo", "\"Inventory\":[{\"Name\":\"steel\",\"Count\":10}]"));
        cargo.GetDiff();
        cargo.CaptureBeforeSnapshot();
        cargo.Apply(
            Event("CargoTransfer", "\"Transfers\":[{\"Type\":\"steel\",\"Count\":5,\"Direction\":\"tocarrier\"}]")
        );
        await vm.SynchronizeLiveProjectsAsync([], true, cargo, true);
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true, cargo, true);
        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Equal(105, client.FleetCarrierResponse!.Cargo["steel"]);
    }

    /// <summary>Does not repeat an ambiguous cargo write when the server already contains its expected result.</summary>
    [Fact]
    public async Task ReconcilesAlreadyAppliedCargoWithoutDuplicating()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(new HttpRequestException("response lost"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        await vm.SynchronizeLiveProjectsAsync(
            [Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5")],
            true
        );
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { Cargo = new() { ["steel"] = 95 } };
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(95, vm.LinkedFleetCarriers[0].Cargo["steel"]);
    }

    /// <summary>Queues a market transaction while carrier publication installs its absolute cargo baseline.</summary>
    [Fact]
    public async Task PublicationDoesNotOverwriteConcurrentBuy()
    {
        StubRavenColonialClient client = CarrierClient();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        vm.FleetCarrierCargoSyncEnabled = false;
        await vm.UpdateMarketAsync(LinkedCarrierMarket(80));
        vm.FleetCarrierCargoSyncEnabled = true;
        var entered = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        client.ReplaceCargo = async cargo =>
        {
            entered.SetResult();
            await gate.Task;
            client.FleetCarrierResponse = client.FleetCarrierResponse! with
            {
                Cargo = cargo.ToDictionary(pair => pair.Key, pair => pair.Value),
            };
            return client.FleetCarrierResponse.Cargo;
        };
        Task publish = vm.PublishCurrentFleetCarrierAsync();
        await entered.Task;
        await vm.SynchronizeLiveProjectsAsync(
            [
                Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5") with
                {
                    Timestamp = LinkedCarrierMarket(80).Timestamp.AddSeconds(1),
                },
            ],
            true
        );
        Assert.Empty(client.FleetCarrierAdjustments);
        gate.SetResult();
        await publish;
        Assert.Equal(75, client.FleetCarrierResponse!.Cargo["steel"]);
    }

    /// <summary>Warns about a matched row that cannot be repaired because it lacks its persisted ID.</summary>
    [Fact]
    public async Task MissingRepairIdentityIsReported()
    {
        var client = new StubRavenColonialClient
        {
            SystemSitesResponse = [new() { Name = "Port", Status = ColonizationSystemSiteStatus.Complete }],
        };
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UpdateSystemContext("Test", null, 20);
        JournalEventEnvelope dock = Event(
            "Docked",
            "\"MarketID\":4300000123,\"SystemAddress\":20,\"StarSystem\":\"Test\",\"StationName\":\"Port\",\"StationType\":\"Outpost\""
        );
        vm.ApplyJournalEvents([dock]);
        await vm.SynchronizeLiveProjectsAsync([dock], true);
        Assert.Contains("no persisted ID", vm.StatusMessage);
        Assert.Empty(client.SystemSitePatches);
    }

    /// <summary>Retries a rejected contribution even when the next poll contains no new journal events.</summary>
    [Fact]
    public async Task RetriesRetainedContributionOnIdlePoll()
    {
        ColonizationProject project = Project("build", "Port", 100) with { MarketId = 42 };
        var client = new StubRavenColonialClient { Workspace = new([project], [], null, []) };
        client.ContributionFailures.Enqueue(
            new RavenColonialServiceException(HttpStatusCode.TooManyRequests, "contribute", "unavailable")
        );
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        JournalEventEnvelope contribution = Event(
            "ColonisationContribution",
            "\"MarketID\":42,\"Contributions\":[{\"Name\":\"steel\",\"Amount\":5}]"
        );
        await vm.SynchronizeLiveProjectsAsync([contribution], true);
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Equal(2, client.Contributions.Count);
    }

    /// <summary>Retains an uncertain contribution without blindly duplicating credit after a lost response.</summary>
    [Fact]
    public async Task DoesNotBlindlyReplayUncertainContribution()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("build", "Port", 100) with { MarketId = 42 }], [], null, []),
        };
        client.ContributionFailures.Enqueue(new HttpRequestException("response lost"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        await vm.SynchronizeLiveProjectsAsync(
            [
                Event(
                    "ColonisationContribution",
                    "\"MarketID\":42,\"Contributions\":[{\"Name\":\"steel\",\"Amount\":5}]"
                ),
            ],
            true
        );
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.Contributions);
        Assert.Contains("uncertain", vm.StatusMessage);
    }

    /// <summary>Repairs body metadata independently of an already-correct project faction.</summary>
    [Fact]
    public async Task DockingRepairsBodyMetadata()
    {
        ColonizationProject project = Project("build", "Port", 100) with
        {
            MarketId = 42,
            FactionName = "Faction",
            BodyNumber = -1,
            BodyName = "Unknown",
        };
        var client = new StubRavenColonialClient { Workspace = new([project], [], null, []) };
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UpdateSystemContext("Test", null, 20);
        JournalEventEnvelope dock = Event(
            "Docked",
            "\"MarketID\":42,\"SystemAddress\":20,\"StarSystem\":\"Test\",\"StationName\":\"Orbital Construction Site: Port\",\"StationFaction\":{\"Name\":\"Faction\"},\"BodyID\":2,\"Body\":\"Test A 2\",\"StationServices\":[\"colonisationcontribution\"]"
        );
        vm.ApplyJournalEvents([dock]);
        await vm.SynchronizeLiveProjectsAsync([dock], true);
        ColonizationProjectUpdate update = Assert.Single(client.ProjectUpdates);
        Assert.Equal(2, update.BodyNumber);
        Assert.Equal("Test A 2", update.BodyName);
    }

    /// <summary>Retains delivery credit across restart and retries only after the user confirms Raven did not record it.</summary>
    [Fact]
    public async Task ReconcilesUncertainContributionAfterRestart()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("build", "Port", 100) with { MarketId = 42 }], [], null, []),
        };
        client.ContributionFailures.Enqueue(new HttpRequestException("lost reply"));
        using (ColonizationViewModel first = await CreateRecoveryAsync(client))
        {
            await first.SynchronizeLiveProjectsAsync(
                [
                    Event(
                        "ColonisationContribution",
                        "\"MarketID\":42,\"Contributions\":[{\"Name\":\"steel\",\"Amount\":5}]"
                    ),
                ],
                true
            );
            Assert.True(first.HasUncertainContributions);
            Assert.Contains("5 units", first.PendingContributionSummary);
        }
        using ColonizationViewModel restarted = await CreateRecoveryAsync(client);
        Assert.True(restarted.HasUncertainContributions);
        Assert.Single(restarted.UnconfirmedContributions).IsSelected = true;
        await restarted.RetryUnconfirmedContributionsAsync();
        Assert.Equal(2, client.Contributions.Count);
        Assert.False(restarted.HasUncertainContributions);
        Assert.Empty(restarted.PendingContributionSummary);
        using ColonizationViewModel afterAcknowledgement = await CreateRecoveryAsync(client);
        Assert.False(afterAcknowledgement.HasUncertainContributions);
    }

    /// <summary>Keeps server failures uncertain and allows verification to dismiss acknowledged credit without replay.</summary>
    [Fact]
    public async Task DismissesVerifiedContributionWithoutDuplicateCredit()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("build", "Port", 100) with { MarketId = 42 }], [], null, []),
        };
        client.ContributionFailures.Enqueue(
            new RavenColonialServiceException(HttpStatusCode.InternalServerError, "contribute", "failed after commit")
        );
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        await vm.SynchronizeLiveProjectsAsync(
            [
                Event(
                    "ColonisationContribution",
                    "\"MarketID\":42,\"Contributions\":[{\"Name\":\"steel\",\"Amount\":5}]"
                ),
            ],
            true
        );
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.Contributions);
        Assert.True(vm.HasUncertainContributions);
        Assert.Single(vm.UnconfirmedContributions).IsSelected = true;
        vm.DismissConfirmedContributions();
        Assert.False(vm.HasUncertainContributions);
        using ColonizationViewModel restarted = await CreateRecoveryAsync(client);
        Assert.Empty(restarted.PendingContributionSummary);
    }

    /// <summary>Does not let another commander reconcile or upload the originating profile's retained delivery.</summary>
    [Fact]
    public async Task PendingDeliveriesStayWithOriginalCommander()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("build", "Port", 100) with { MarketId = 42 }], [], null, []),
        };
        client.ContributionFailures.Enqueue(new HttpRequestException("lost reply"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        await vm.SynchronizeLiveProjectsAsync(
            [
                Event(
                    "ColonisationContribution",
                    "\"MarketID\":42,\"Contributions\":[{\"Name\":\"steel\",\"Amount\":5}]"
                ),
            ],
            true
        );
        await vm.SetCommanderAsync("Another Cmdr");
        Assert.False(vm.HasUncertainContributions);
        Assert.Empty(vm.PendingContributionSummary);
        await vm.RetryUnconfirmedContributionsAsync();
        vm.DismissConfirmedContributions();
        Assert.Single(client.Contributions);
        await vm.SetCommanderAsync("Test Cmdr");
        Assert.True(vm.HasUncertainContributions);
    }

    /// <summary>Processes later transactions in order only after reconciling an earlier uncertain cargo write.</summary>
    [Fact]
    public async Task CargoAdjustmentsDoNotOvertakeUncertainWrites()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(new HttpRequestException("reply lost"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        await vm.SynchronizeLiveProjectsAsync(
            [
                Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5"),
                Event("MarketSell", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":2"),
            ],
            true
        );
        Assert.Single(client.FleetCarrierAdjustments);
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { Cargo = new() { ["steel"] = 95 } };
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Equal(2, client.FleetCarrierAdjustments.Count);
        Assert.Equal(97, client.FleetCarrierResponse.Cargo["steel"]);
    }

    /// <summary>Uses a newer market baseline to reconcile a concurrent server change without guessing whether a failed delta applied.</summary>
    [Fact]
    public async Task MarketRefreshReconcilesUncertainCargo()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(new HttpRequestException("reply lost"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        await vm.SynchronizeLiveProjectsAsync(
            [Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5")],
            true
        );
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { Cargo = new() { ["steel"] = 90 } };
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Contains("changed concurrently", vm.StatusMessage);
        await vm.UpdateMarketAsync(LinkedCarrierMarket(90) with { Timestamp = recoveryTime.AddSeconds(1) });
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(90, vm.LinkedFleetCarriers[0].Cargo["steel"]);
    }

    /// <summary>Uses journal transfer deltas when a squadron batch ends undocked, consuming the aggregate difference to prevent a later duplicate.</summary>
    [Fact]
    public async Task SquadronTransferUsesEventTimeDockBeforeUndock()
    {
        StubRavenColonialClient client = CarrierClient();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        var cargo = new CargoInventoryState();
        cargo.Apply(Event("Cargo", "\"Inventory\":[{\"Name\":\"steel\",\"Count\":10}]"));
        cargo.GetDiff();
        cargo.CaptureBeforeSnapshot();
        JournalEventEnvelope transfer = Event(
            "CargoTransfer",
            "\"Transfers\":[{\"Type\":\"steel\",\"Count\":5,\"Direction\":\"tocarrier\"}]"
        );
        cargo.Apply(transfer);
        JournalEventEnvelope[] events =
        [
            CarrierDock(squadron: true),
            transfer,
            Event("Undocked", "\"StationName\":\"ABC-123\""),
        ];
        vm.ApplyJournalEvents(events);
        await vm.SynchronizeLiveProjectsAsync(events, true, cargo, true);
        Assert.Equal(5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        Assert.Empty(cargo.GetDiff());
    }

    /// <summary>Does not replay an uncertain cargo write against an unchanged count, and recovers it safely across restart.</summary>
    [Fact]
    public async Task RetainsUncertainCargoAcrossRestart()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(new HttpRequestException("reply lost"));
        using (ColonizationViewModel vm = await CreateRecoveryAsync(client))
        {
            vm.ApplyJournalEvents([CarrierDock()]);
            await vm.SynchronizeLiveProjectsAsync(
                [Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5")],
                true
            );
            recoveryTime = recoveryTime.AddSeconds(6);
            await vm.SynchronizeLiveProjectsAsync([], true);
            Assert.Single(client.FleetCarrierAdjustments);
            Assert.Contains("uncertain", vm.StatusMessage);
        }
        using ColonizationViewModel restarted = await CreateRecoveryAsync(client);
        await restarted.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.FleetCarrierAdjustments);
        client.FleetCarrierResponse = client.FleetCarrierResponse! with { Cargo = new() { ["steel"] = 95 } };
        recoveryTime = recoveryTime.AddSeconds(6);
        await restarted.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.FleetCarrierAdjustments);
        Assert.Equal(95, restarted.LinkedFleetCarriers[0].Cargo["steel"]);
        Assert.Empty(
            new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).LoadPendingCargoAdjustments()
        );
    }

    /// <summary>Preserves definitely rejected cargo updates across multiple failures before accepting their eventual acknowledgement.</summary>
    [Fact]
    public async Task RetriesRepeatedCargoRejectionsWithoutLosingDelta()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(
            new RavenColonialServiceException(HttpStatusCode.TooManyRequests, "adjust", "rate limit")
        );
        client.AdjustmentFailures.Enqueue(
            new RavenColonialServiceException(HttpStatusCode.TooManyRequests, "adjust", "rate limit")
        );
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        await vm.SynchronizeLiveProjectsAsync(
            [Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5")],
            true
        );
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Contains("remain pending", vm.StatusMessage);
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Equal(3, client.FleetCarrierAdjustments.Count);
        Assert.Equal(95, client.FleetCarrierResponse!.Cargo["steel"]);
    }

    /// <summary>Propagates the journal monitor's cancellation token to the actual delivery upload.</summary>
    [Fact]
    public async Task ContributionUploadUsesMonitorCancellation()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("build", "Port", 100) with { MarketId = 42 }], [], null, []),
        };
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        using var cancellation = new CancellationTokenSource();
        await vm.SynchronizeLiveProjectsAsync(
            [
                Event(
                    "ColonisationContribution",
                    "\"MarketID\":42,\"Contributions\":[{\"Name\":\"steel\",\"Amount\":5}]"
                ),
            ],
            true,
            cancellationToken: cancellation.Token
        );
        Assert.Equal(cancellation.Token, client.LastContributionCancellation);
    }

    /// <summary>Reconciles by journal event time regardless of whether the processing clock runs ahead or behind.</summary>
    [Theory]
    [InlineData(-86400, -1, false)]
    [InlineData(86400, -1, false)]
    [InlineData(-86400, 1, true)]
    [InlineData(86400, 1, true)]
    public async Task CargoReconciliationUsesJournalTime(int clockOffset, int eventOffset, bool retained)
    {
        MarketSnapshot market = LinkedCarrierMarket(95);
        recoveryTime = market.Timestamp.AddSeconds(clockOffset);
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(new HttpRequestException("reply lost"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        JournalEventEnvelope buy = Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5") with
        {
            Timestamp = market.Timestamp.AddSeconds(eventOffset),
        };
        await vm.SynchronizeLiveProjectsAsync([buy], true);
        var store = new ColonizationSettingsStore(Path.Combine(directory, "recovery.json"));
        Assert.Equal(buy.Timestamp, Assert.Single(store.LoadPendingCargoAdjustments()).RecordedAt);
        await vm.UpdateMarketAsync(market);
        Assert.Equal(retained ? 1 : 0, store.LoadPendingCargoAdjustments().Count);
    }

    /// <summary>Keeps undated journal adjustments instead of assuming the local processing clock is their event time.</summary>
    [Fact]
    public async Task UndatedCargoIsNotRetiredByMarketTime()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(new HttpRequestException("reply lost"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        await vm.SynchronizeLiveProjectsAsync(
            [Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5") with { Timestamp = null }],
            true
        );
        await vm.UpdateMarketAsync(LinkedCarrierMarket(95) with { Timestamp = recoveryTime.AddSeconds(1) });
        DateTimeOffset? recordedAt = Assert
            .Single(
                new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).LoadPendingCargoAdjustments()
            )
            .RecordedAt;
        Assert.Null(recordedAt);
    }

    /// <summary>Preserves each queued transaction’s time for recovery and retires only the events covered by a later baseline.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedCargoPreservesEachEventTime(bool missingTime)
    {
        StubRavenColonialClient client = CarrierClient();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        vm.FleetCarrierCargoSyncEnabled = false;
        MarketSnapshot market = LinkedCarrierMarket(80);
        await vm.UpdateMarketAsync(market);
        vm.FleetCarrierCargoSyncEnabled = true;
        var gate = new TaskCompletionSource<IReadOnlyDictionary<string, int>>();
        client.ReplaceCargo = _ => gate.Task;
        Task publish = vm.PublishCurrentFleetCarrierAsync();
        JournalEventEnvelope first = Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5") with
        {
            Timestamp = market.Timestamp.AddSeconds(10),
        };
        JournalEventEnvelope second = Event("MarketSell", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":2") with
        {
            Timestamp = missingTime ? null : market.Timestamp.AddSeconds(20),
        };
        await vm.SynchronizeLiveProjectsAsync([first, second], true);
        client.AdjustmentFailures.Enqueue(new HttpRequestException("reply lost"));
        gate.SetResult(new Dictionary<string, int> { ["steel"] = 80 });
        await publish;
        var store = new ColonizationSettingsStore(Path.Combine(directory, "recovery.json"));
        Assert.Collection(
            store.LoadPendingCargoAdjustments(),
            pending =>
            {
                Assert.Equal(first.Timestamp, pending.RecordedAt);
                Assert.Equal(-5, pending.Delta["steel"]);
            },
            pending =>
            {
                Assert.Equal(second.Timestamp, pending.RecordedAt);
                Assert.Equal(2, pending.Delta["steel"]);
            }
        );
        client.ReplaceCargo = null;
        await vm.UpdateMarketAsync(market with { Timestamp = market.Timestamp.AddSeconds(15) });
        Assert.Equal(second.Timestamp, Assert.Single(store.LoadPendingCargoAdjustments()).RecordedAt);
    }

    /// <summary>Does not retire aggregate squadron differences by an unrelated local clock when their event time is unknown.</summary>
    [Fact]
    public async Task UndatedSquadronDiffRemainsPendingAfterMarketRefresh()
    {
        StubRavenColonialClient client = CarrierClient();
        client.AdjustmentFailures.Enqueue(new HttpRequestException("reply lost"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock(squadron: true)]);
        var cargo = new CargoInventoryState();
        cargo.Apply(Event("Cargo", "\"Inventory\":[{\"Name\":\"steel\",\"Count\":10}]"));
        cargo.GetDiff();
        cargo.CaptureBeforeSnapshot();
        cargo.Apply(
            Event("CargoTransfer", "\"Transfers\":[{\"Type\":\"steel\",\"Count\":5,\"Direction\":\"tocarrier\"}]")
        );
        await vm.SynchronizeLiveProjectsAsync([], true, cargo, true);
        await vm.UpdateMarketAsync(LinkedCarrierMarket(105) with { Timestamp = recoveryTime.AddSeconds(1) });
        DateTimeOffset? recordedAt = Assert
            .Single(
                new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).LoadPendingCargoAdjustments()
            )
            .RecordedAt;
        Assert.Null(recordedAt);
    }

    /// <summary>A baseline waits for an in-flight write, preserving its transport error and allowing later reconciliation.</summary>
    [Fact]
    public async Task LateCargoFailureDoesNotReplaceTransportError()
    {
        StubRavenColonialClient client = CarrierClient();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);
        var gate = new TaskCompletionSource<IReadOnlyDictionary<string, int>>();
        client.AdjustmentResponseTask = gate.Task;
        Task update = vm.SynchronizeLiveProjectsAsync(
            [Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5")],
            true
        );
        Assert.Single(client.FleetCarrierAdjustments);
        await vm.UpdateMarketAsync(LinkedCarrierMarket(95) with { Timestamp = recoveryTime.AddSeconds(1) });
        Assert.Single(
            new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).LoadPendingCargoAdjustments()
        );
        Assert.Equal(0, client.ReplaceCargoCount);
        gate.SetException(new HttpRequestException("original transport failure"));
        await update;
        Assert.Contains("original transport failure", vm.StatusMessage);
        Assert.DoesNotContain("index", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        await vm.UpdateMarketAsync(LinkedCarrierMarket(95) with { Timestamp = recoveryTime.AddSeconds(2) });
        Assert.Empty(
            new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).LoadPendingCargoAdjustments()
        );
    }

    /// <summary>Creates an enabled profile with a controllable retry clock.</summary>
    private async Task<ColonizationViewModel> CreateRecoveryAsync(StubRavenColonialClient client)
    {
        var vm = new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")),
            client,
            commanderProfileStore: new CommanderProfileStore(directory),
            utcNow: () => recoveryTime
        );
        vm.IsEnabled = true;
        vm.SetCommanderProfile("F123", true, "key");
        await vm.SetCommanderAsync("Test Cmdr");
        vm.FleetCarrierCargoSyncEnabled = true;
        return vm;
    }

    /// <summary>Provides a linked carrier with matching local and server baselines.</summary>
    private static StubRavenColonialClient CarrierClient()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            Cargo = new() { ["steel"] = 100 },
        };
        return new StubRavenColonialClient { Workspace = new([], [], null, [carrier]), FleetCarrierResponse = carrier };
    }

    /// <summary>Produces a personal or squadron carrier docking event for recovery simulations.</summary>
    private static JournalEventEnvelope CarrierDock(bool squadron = false) =>
        Event(
            "Docked",
            $"\"MarketID\":42,\"SystemAddress\":20,\"StarSystem\":\"Test\",\"StationName\":\"ABC-123\",\"StationType\":\"FleetCarrier\",\"StationServices\":[\"commodities\"{(squadron ? ",\"squadronBank\"" : "")}] "
        );

    [Theory]
    [InlineData("{\"Colonization\":[]}")]
    [InlineData("{\"Colonization\":{\"HiddenPlannedProjects\":[]}}")]
    [InlineData("{\"Colonization\":{\"HiddenPlannedProjects\":42}}")]
    [InlineData("{\"Colonization\":{\"HiddenPlannedProjects\":{\"TEST CMDR\":{}}}}")]
    public void KiloReviewMalformedHiddenPlansAreOptional(string json)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        File.WriteAllText(path, json);
        Assert.Empty(new ColonizationSettingsStore(path).LoadHiddenPlannedProjects("Test Cmdr"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KiloReviewAcknowledgedLiveFocusSurvivesLocalWriteFailure(bool fromPlan)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        client.Workspace = client.Workspace with
        {
            Projects = [.. client.Workspace.Projects, Project("second", "Second", 200) with { SystemName = "Sol" }],
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        if (fromPlan)
        {
            await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.IsPlanned));
        }
        string path = Path.Combine(directory, "ui.json");
        File.Delete(path);
        Directory.CreateDirectory(path);
        await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.BuildId == "second"));
        Assert.Equal("second", client.PrimaryProjectRequests[^1]);
        Assert.Equal("second", Assert.Single(model.Projects, row => row.IsFocused).Project.BuildId);
        Assert.Equal(200, model.CommodityOverlay.Plan.TotalRemaining);
        Assert.Contains("could not be saved", model.StatusMessage);
    }

    [Fact]
    public async Task KiloReviewRemovingTheSelectedPlanRetiresMarketSearch()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.MarketSearchFactory = () => new ColonizationShoppingViewModelTests.SearchStub([]);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        model.Projects.Single(row => row.Project.IsPlanned).IsShoppingSelected = true;
        model.SelectedWorkspaceTabIndex = 1;
        ColonizationShoppingViewModel search = model.MarketSearchWorkspace!;
        Assert.NotNull(search);
        model.SystemEditor.SiteRemovalConfirmationRequested += _ => Task.FromResult(true);
        model.SystemEditor.Sites.Single().IsSelectedForRemoval = true;
        await model.SystemEditor.RemoveSelectedSitesAsync();
        Assert.False(model.CanSearchMarkets);
        Assert.Null(model.MarketSearchWorkspace);
        Assert.False(search.CanSearch);
        Assert.Empty(
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")).LoadShopping("Test Cmdr")!.ProjectIds
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KiloReviewEditorEnrichmentPreservesShoppingAllocations(bool statusUpdate)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        ColonizationSystemRecord home = client.PlanningSystems!["Sol"];
        client.PlanningSystems["Sol"] = home with
        {
            Sites =
            [
                .. home.Sites,
                new()
                {
                    Id = "complete",
                    Name = "Existing Port",
                    BuildType = "asteroid",
                    Status = ColonizationSystemSiteStatus.Complete,
                },
            ],
        };
        using ColonizationViewModel model = Create(client);
        model.MarketSearchFactory = () =>
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
            ]);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        model.Projects.Single(row => row.Project.IsPlanned).IsShoppingSelected = true;
        model.SelectedWorkspaceTabIndex = 1;
        ColonizationShoppingViewModel search = model.MarketSearchWorkspace!;
        await search.SearchAsync();
        search.Results[0].AvailableSupplies[0].ToggleWishListCommand.Execute(null);
        long quantity = Assert.Single(search.CaptureState().WishList).Quantity;
        Assert.Equal(2, model.SystemEditor.Sites.Count);
        Assert.True(model.SystemEditor.CanEdit);
        if (statusUpdate)
        {
            model.SystemEditor.UpdateStatus(
                new()
                {
                    Destination = new()
                    {
                        System = 42,
                        Body = 2,
                        Name = "Existing Port",
                    },
                }
            );
        }
        else
        {
            model.SystemEditor.ApplyJournalEvents([
                Event(
                    "Docked",
                    "\"SystemAddress\":42,\"StarSystem\":\"Sol\",\"StationName\":\"Existing Port\",\"MarketID\":500,\"StationType\":\"StationAsteroid\",\"BodyID\":2"
                ),
            ]);
        }
        Assert.Equal(quantity, Assert.Single(model.MarketSearchWorkspace!.CaptureState().WishList).Quantity);
        Assert.Equal(
            quantity,
            Assert
                .Single(
                    new ColonizationSettingsStore(Path.Combine(directory, "ui.json"))
                        .LoadShopping("Test Cmdr")!
                        .Search!.WishList
                )
                .Quantity
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KiloReviewBufferedReadsDoNotUndoLocalPlanChanges(bool remove)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        client.Workspace = client.Workspace with
        {
            Projects = [.. client.Workspace.Projects, Project("remote", "Remote", 10) with { SystemName = "Achenar" }],
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        var entered = new TaskCompletionSource();
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        client.LoadPlanningSystem = (name, token) =>
        {
            if (name == "Sol")
            {
                return Task.FromResult(client.PlanningSystems!["Sol"]);
            }
            entered.TrySetResult();
            return response.Task.WaitAsync(token);
        };
        Task refresh = model.RefreshAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (remove)
        {
            model.SystemEditor.SiteRemovalConfirmationRequested += _ => Task.FromResult(true);
            model.SystemEditor.Sites.Single().IsSelectedForRemoval = true;
            await model.SystemEditor.RemoveSelectedSitesAsync();
        }
        else
        {
            model.SystemEditor.Sites[0].Name = "Newest local plan";
        }
        response.SetResult(new() { Name = "Achenar", SystemAddress = 43 });
        await refresh;
        if (remove)
        {
            Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned);
        }
        else
        {
            Assert.Equal(
                "Newest local plan (Plan)",
                Assert.Single(model.Projects, row => row.Project.IsPlanned).BuildName
            );
        }
    }

    [Fact]
    public async Task KiloReviewCancelledPlanningRefreshKeepsUnsavedShowSelection()
    {
        var clock = new AutoRefreshClock();
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects.Single(row => !row.Project.IsPlanned).IsShown = false;
        var entered = new TaskCompletionSource();
        client.LoadPlanningSystem = (_, token) =>
        {
            entered.TrySetResult();
            return new TaskCompletionSource<ColonizationSystemRecord>().Task.WaitAsync(token);
        };
        model.IsAutoRefreshEnabled = true;
        (await clock.NextTickAsync()).SetResult();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.IsAutoRefreshEnabled = false;
        await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.Projects.Single(row => !row.Project.IsPlanned).IsShown);
        Assert.True(model.HasUnsavedProjectVisibility);
        await model.SaveProjectVisibilityAsync();
        Assert.Contains("active", client.LastSavedHiddenIds);
    }

    private static StubRavenColonialClient ReviewPlanningClient()
    {
        StubRavenColonialClient client = FocusClient();
        client.DiscoveredPlanningSystems = client.PlanningSystems!.Values.ToArray();
        client.LoadPlanningSystem = (identifier, _) =>
            Task.FromResult(
                client.PlanningSystems.GetValueOrDefault(identifier)
                    ?? client.PlanningSystems.Values.Single(system =>
                        system.SystemAddress.ToString(CultureInfo.InvariantCulture) == identifier
                    )
            );
        return client;
    }

    [Fact]
    public async Task KiloReviewEditorPreservesUnspecifiedLegacyStatus()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        ColonizationSystemRecord home = client.PlanningSystems!["Sol"];
        client.PlanningSystems["Sol"] = home with
        {
            Sites =
            [
                new()
                {
                    Id = "legacy",
                    Name = "Existing Port",
                    BuildType = "asteroid",
                    MarketId = 500,
                },
            ],
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        Assert.False(Assert.Single(model.SystemEditor.Sites).ToSite().HasExplicitStatus);
        Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned);
    }

    /// <summary>Requires an explicit choice, updates button availability, and treats unchecked actions as no-ops.</summary>
    [Fact]
    public async Task DeliveryRecoveryRequiresSelection()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        Assert.All(vm.UnconfirmedContributions, row => Assert.False(row.IsSelected));
        Assert.False(vm.RetryUnconfirmedContributionsCommand.CanExecute(null));
        Assert.False(vm.DismissConfirmedContributionsCommand.CanExecute(null));
        await vm.RetryUnconfirmedContributionsAsync();
        vm.DismissConfirmedContributions();
        Assert.Empty(client.Contributions);
        Assert.Equal(3, vm.UnconfirmedContributions.Count);

        ColonizationPendingContributionRowViewModel row = vm.UnconfirmedContributions[0];
        var propertyChanges = new List<string?>();
        row.PropertyChanged += (_, args) => propertyChanges.Add(args.PropertyName);
        int commandChanges = 0;
        vm.RetryUnconfirmedContributionsCommand.CanExecuteChanged += (_, _) => commandChanges++;
        row.IsSelected = true;
        row.IsSelected = true;
        Assert.True(vm.RetryUnconfirmedContributionsCommand.CanExecute(null));
        Assert.True(vm.DismissConfirmedContributionsCommand.CanExecute(null));
        Assert.Equal(1, commandChanges);
        Assert.Equal([nameof(row.IsSelected)], propertyChanges);
        row.IsSelected = false;
        Assert.False(vm.RetryUnconfirmedContributionsCommand.CanExecute(null));
        Assert.False(vm.DismissConfirmedContributionsCommand.CanExecute(null));
        Assert.Equal(2, commandChanges);
    }

    /// <summary>Retries only checked journal deliveries and persists unchecked identical cargo independently.</summary>
    [Fact]
    public async Task RetriesOnlySelectedDeliveries()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UnconfirmedContributions[0].IsSelected = true;
        vm.UnconfirmedContributions[2].IsSelected = true;
        await vm.RetryUnconfirmedContributionsAsync();
        Assert.Equal(["build-a", "build-c"], client.Contributions.Select(call => call.BuildId));
        ColonizationPendingContributionRowViewModel remaining = Assert.Single(vm.UnconfirmedContributions);
        Assert.Equal("delivery-b", remaining.EventId);
        Assert.False(remaining.IsSelected);
        Assert.True(vm.HasUncertainContributions);
        Assert.Contains("5 units", remaining.Summary);
        using ColonizationViewModel restarted = await CreateRecoveryAsync(client);
        Assert.Equal("delivery-b", Assert.Single(restarted.UnconfirmedContributions).EventId);
        Assert.False(restarted.UnconfirmedContributions[0].IsSelected);
        Assert.False(restarted.RetryUnconfirmedContributionsCommand.CanExecute(null));
    }

    /// <summary>Dismisses selected records locally, leaving all other deliveries available after restart.</summary>
    [Fact]
    public async Task DismissesOnlySelectedDeliveries()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UnconfirmedContributions[1].IsSelected = true;
        vm.DismissConfirmedContributions();
        Assert.Empty(client.Contributions);
        Assert.Equal(["delivery-a", "delivery-c"], vm.UnconfirmedContributions.Select(row => row.EventId));
        using ColonizationViewModel restarted = await CreateRecoveryAsync(client);
        Assert.Equal(2, restarted.UnconfirmedContributions.Count);
        foreach (ColonizationPendingContributionRowViewModel row in restarted.UnconfirmedContributions)
        {
            row.IsSelected = true;
        }
        restarted.DismissConfirmedContributions();
        Assert.False(restarted.HasUncertainContributions);
        Assert.Empty(restarted.UnconfirmedContributions);
        Assert.Empty(client.Contributions);
    }

    /// <summary>A second lost response retains just the selected delivery and requires fresh verification before another attempt.</summary>
    [Fact]
    public async Task AmbiguousRetryRequiresNewSelection()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        client.ContributionFailures.Enqueue(new HttpRequestException("lost response again"));
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UnconfirmedContributions[0].IsSelected = true;
        await vm.RetryUnconfirmedContributionsAsync();
        Assert.Single(client.Contributions);
        Assert.Equal(3, vm.UnconfirmedContributions.Count);
        Assert.All(vm.UnconfirmedContributions, row => Assert.False(row.IsSelected));
        Assert.Contains("remain pending", vm.StatusMessage);
        await vm.RetryUnconfirmedContributionsAsync();
        recoveryTime = recoveryTime.AddSeconds(6);
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.Contributions);
        using ColonizationViewModel restarted = await CreateRecoveryAsync(client);
        Assert.Equal(3, restarted.UnconfirmedContributions.Count);
    }

    /// <summary>Prevents a second retry or local dismissal while an earlier selected delivery is awaiting acknowledgement.</summary>
    [Fact]
    public async Task RecoveryCannotOverlapDeliveryUpload()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ContributionResponseTask = gate.Task;
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UnconfirmedContributions[0].IsSelected = true;
        Task retry = vm.RetryUnconfirmedContributionsAsync();
        try
        {
            Assert.False(vm.CanSelectUnconfirmedContributions);
            vm.UnconfirmedContributions[1].IsSelected = true;
            Assert.False(vm.RetryUnconfirmedContributionsCommand.CanExecute(null));
            Assert.False(vm.DismissConfirmedContributionsCommand.CanExecute(null));
            await vm.RetryUnconfirmedContributionsAsync();
            vm.DismissConfirmedContributions();
            await vm.SynchronizeLiveProjectsAsync([], true);
            Assert.Equal(3, vm.UnconfirmedContributions.Count);
            Assert.Single(client.Contributions);
        }
        finally
        {
            gate.TrySetResult();
            await retry;
        }
        Assert.True(vm.CanSelectUnconfirmedContributions);
        Assert.Equal(2, vm.UnconfirmedContributions.Count);
    }

    /// <summary>Never carries checkbox authority into another commander or a replacement Frontier profile.</summary>
    [Fact]
    public async Task DeliverySelectionIsScopedToActiveProfile()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        ColonizationPendingContributionRowViewModel oldRow = vm.UnconfirmedContributions[0];
        oldRow.IsSelected = true;
        await vm.SetCommanderAsync("Another Cmdr");
        Assert.Empty(vm.UnconfirmedContributions);
        oldRow.IsSelected = false;
        oldRow.IsSelected = true;
        vm.DismissConfirmedContributions();
        await vm.RetryUnconfirmedContributionsAsync();
        await vm.SetCommanderAsync("Test Cmdr");
        Assert.All(vm.UnconfirmedContributions, row => Assert.False(row.IsSelected));
        vm.UnconfirmedContributions[0].IsSelected = true;
        vm.SetCommanderProfile("F456", true, "key");
        Assert.Empty(vm.UnconfirmedContributions);
        vm.SetCommanderProfile("F123", true, "key");
        Assert.All(vm.UnconfirmedContributions, row => Assert.False(row.IsSelected));
        Assert.Empty(client.Contributions);
    }

    /// <summary>Stops a selected batch after a profile switch without marking its unsent deliveries safe for replay.</summary>
    [Fact]
    public async Task ProfileSwitchStopsRemainingSelectedRetries()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ContributionResponseTask = gate.Task;
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        foreach (ColonizationPendingContributionRowViewModel row in vm.UnconfirmedContributions)
        {
            row.IsSelected = true;
        }
        Task retry = vm.RetryUnconfirmedContributionsAsync();
        await vm.SetCommanderAsync("Another Cmdr");
        gate.SetResult();
        await retry;
        Assert.Single(client.Contributions);
        Assert.Empty(vm.UnconfirmedContributions);
        await vm.SetCommanderAsync("Test Cmdr");
        Assert.Equal(2, vm.UnconfirmedContributions.Count);
        Assert.All(vm.UnconfirmedContributions, row => Assert.False(row.IsSelected));
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.Single(client.Contributions);
    }

    /// <summary>Honors consent changes: local dismissal remains available, while selected uploads are prohibited.</summary>
    [Fact]
    public async Task DisabledIntegrationBlocksSelectedRetry()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UnconfirmedContributions[0].IsSelected = true;
        vm.IsEnabled = false;
        Assert.False(vm.RetryUnconfirmedContributionsCommand.CanExecute(null));
        await vm.RetryUnconfirmedContributionsAsync();
        Assert.Empty(client.Contributions);
        Assert.True(vm.DismissConfirmedContributionsCommand.CanExecute(null));
        vm.DismissConfirmedContributions();
        Assert.Equal(2, vm.UnconfirmedContributions.Count);
    }

    /// <summary>Preserves an explicit checkbox choice across idle refreshes without automatically checking new deliveries.</summary>
    [Fact]
    public async Task IdleRecoveryPreservesDeliverySelection()
    {
        StubRavenColonialClient client = SeedUnconfirmedDeliveries();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.UnconfirmedContributions[1].IsSelected = true;
        await vm.SynchronizeLiveProjectsAsync([], true);
        Assert.True(vm.UnconfirmedContributions[1].IsSelected);
        Assert.False(vm.UnconfirmedContributions[0].IsSelected);
        Assert.False(vm.UnconfirmedContributions[2].IsSelected);
        Assert.Empty(client.Contributions);
    }

    /// <summary>Creates distinct journal identities, including identical cargo, in the normal persisted recovery store.</summary>
    private StubRavenColonialClient SeedUnconfirmedDeliveries()
    {
        new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).SavePendingContributions([
            new("Test Cmdr|F123|True", "build-a", "Test Cmdr", new() { ["steel"] = 5 }, "delivery-a", true),
            new("Test Cmdr|F123|True", "build-a", "Test Cmdr", new() { ["steel"] = 5 }, "delivery-b", true),
            new("Test Cmdr|F123|True", "build-c", "Test Cmdr", new() { ["titanium"] = 10 }, "delivery-c", true),
        ]);
        return new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [
                    Project("build-a", "Port A", 100),
                    Project("build-c", "Port C", 100) with
                    {
                        Commodities = new() { ["titanium"] = 100 },
                    },
                ],
                [],
                null,
                []
            ),
        };
    }

    /// <summary>A discarded workspace recovers its personal or squadron cargo from the durable outbox.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapturedCargoReopensFromDiskWithoutHavingSentAnHttpRequest(bool squadron)
    {
        StubRavenColonialClient client = CarrierClient();
        using (ColonizationViewModel vm = await CreateRecoveryAsync(client))
        {
            vm.ApplyJournalEvents([CarrierDock(squadron)]);
            vm.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
            JournalEventEnvelope transfer = Event(
                "CargoTransfer",
                "\"Transfers\":[{\"Type\":\"steel\",\"Count\":5,\"Direction\":\"tocarrier\"}]"
            );
            CargoInventoryState? cargo = null;
            if (squadron)
            {
                cargo = new CargoInventoryState();
                cargo.Apply(Event("Cargo", "\"Inventory\":[{\"Name\":\"steel\",\"Count\":50}]"));
                cargo.GetDiff();
                vm.PrepareSquadronCargoTransferSnapshot(cargo);
                cargo.Apply(transfer);
            }
            IReadOnlyList<ColonizationPendingCargoAdjustment>? captured = vm.CaptureLiveCarrierCargo(
                [transfer],
                "Test Cmdr",
                "F123",
                true,
                cargo,
                true,
                true
            );
            Assert.Single(captured!);
            Assert.Empty(client.FleetCarrierAdjustments);
            var disk = new ColonizationSettingsStore(Path.Combine(directory, "recovery.json"));
            Assert.False(Assert.Single(disk.LoadPendingCargoAdjustments()).Attempted);
            // Discard the workspace without a shutdown drain, as when the process stops unexpectedly.
        }

        using ColonizationViewModel restarted = await CreateRecoveryAsync(client);
        await restarted.FlushFleetCarrierCargoAsync(CancellationToken.None);
        await restarted.FlushFleetCarrierCargoAsync(CancellationToken.None);

        Assert.Equal(5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        Assert.Empty(
            new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).LoadPendingCargoAdjustments()
        );
    }

    /// <summary>Early capture rejects a mismatched commander, Frontier identity, or galaxy without persisting cargo.</summary>
    [Theory]
    [InlineData("Someone Else", "F123", true)]
    [InlineData("Test Cmdr", "F456", true)]
    [InlineData("Test Cmdr", "F123", false)]
    public async Task EarlyCargoCaptureCannotAdoptAnotherProfile(string commander, string frontierId, bool odyssey)
    {
        StubRavenColonialClient client = CarrierClient();
        using ColonizationViewModel vm = await CreateRecoveryAsync(client);
        vm.ApplyJournalEvents([CarrierDock()]);

        Assert.Null(
            vm.CaptureLiveCarrierCargo(
                [Event("MarketBuy", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5")],
                commander,
                frontierId,
                odyssey,
                null,
                true,
                true
            )
        );

        Assert.Empty(client.FleetCarrierAdjustments);
        Assert.Empty(
            new ColonizationSettingsStore(Path.Combine(directory, "recovery.json")).LoadPendingCargoAdjustments()
        );
    }
}
