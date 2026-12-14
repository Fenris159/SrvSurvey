using System.Net;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Tests.Colonization;

public sealed partial class ColonizationDeliveryRecoveryTests
{
    /// <summary>The recovery interface protects an uploading delivery from replay or dismissal until it finishes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveContributionCannotBeReconciledBeforeAcknowledgement(bool reject)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new RecordingRavenClient
        {
            Workspace = new([Project("build-1", "Port", 100, 10, 20)], [], null, []),
            ContributionGate = gate.Task,
        };
        if (reject)
        {
            client.ContributionFailures.Enqueue(
                new RavenColonialServiceException(HttpStatusCode.TooManyRequests, "contribute", "retry later")
            );
        }
        ColonizationDeliveryRecovery recovery = Create(client);
        JournalEventEnvelope contribution = Contribution(25);
        Task<IReadOnlyList<ColonizationDeliveryNotice>> upload = ApplyAndSynchronizeAsync(recovery, contribution);
        string[] selected = [contribution.RawJson];

        Assert.False(recovery.CanReconcileContributions);
        Assert.Null(await recovery.RetryVerifiedContributionsAsync(selected));
        recovery.DismissVerifiedContributions(selected);
        Assert.Single(recovery.GetPendingContributions());
        Assert.Single(client.Contributions);

        gate.SetResult();
        await upload;

        Assert.True(recovery.CanReconcileContributions);
        Assert.Single(client.Contributions);
        if (reject)
        {
            Assert.False(Assert.Single(recovery.GetPendingContributions()).OutcomeUnknown);
        }
        else
        {
            Assert.Empty(recovery.GetPendingContributions());
        }
    }

    /// <summary>Explicit recovery protects the sending delivery from overlapping retries and dismissal.</summary>
    [Fact]
    public async Task VerifiedRetryCannotOverlapAnotherRetryOrDismissItsDelivery()
    {
        var client = new RecordingRavenClient
        {
            Workspace = new([Project("build-1", "Port", 100, 10, 20)], [], null, []),
        };
        client.ContributionFailures.Enqueue(new HttpRequestException("lost acknowledgement"));
        ColonizationDeliveryRecovery recovery = Create(client);
        JournalEventEnvelope contribution = Contribution(25);
        await ApplyAndSynchronizeAsync(recovery, contribution);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ContributionGate = gate.Task;
        string[] selected = [contribution.RawJson];
        Task<IReadOnlyList<ColonizationDeliveryNotice>?> first = recovery.RetryVerifiedContributionsAsync(selected);

        Assert.Null(await recovery.RetryVerifiedContributionsAsync(selected));
        recovery.DismissVerifiedContributions(selected);
        Assert.Single(recovery.GetPendingContributions());
        Assert.Equal(2, client.Contributions.Count);

        gate.SetResult();
        AssertNotice((await first)!, ColonizationDeliveryNoticeKind.RemainingUpdatedAfterContribution);
        Assert.Empty(recovery.GetPendingContributions());
        Assert.True(recovery.CanReconcileContributions);
    }

    /// <summary>Disabling integration rejects verified upload while leaving confirmed-credit dismissal available.</summary>
    [Fact]
    public async Task DisabledIntegrationCannotRetryVerifiedContribution()
    {
        var client = new RecordingRavenClient
        {
            Workspace = new([Project("build-1", "Port", 100, 10, 20)], [], null, []),
        };
        client.ContributionFailures.Enqueue(new HttpRequestException("lost acknowledgement"));
        ColonizationDeliveryRecovery recovery = Create(client);
        JournalEventEnvelope contribution = Contribution(25);
        await ApplyAndSynchronizeAsync(recovery, contribution);
        recovery.IsEnabled = false;

        Assert.Null(await recovery.RetryVerifiedContributionsAsync([contribution.RawJson]));
        Assert.Single(client.Contributions);
        Assert.Single(recovery.GetPendingContributions());
        recovery.DismissVerifiedContributions([contribution.RawJson]);
        Assert.Empty(recovery.GetPendingContributions());
    }

    /// <summary>Project results from a superseded profile cannot be linked, installed, or used to credit its journal delivery.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SupersededProjectLookupCannotPublishForReplacementProfile(bool contribution, bool profileOnly)
    {
        var gate = new TaskCompletionSource<ColonizationProject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new RecordingRavenClient { SiteProjectResponseTask = gate.Task };
        ColonizationDeliveryRecovery recovery = Create(client);
        JournalEventEnvelope[] events = contribution ? [Contribution(25)] : [ConstructionDock()];
        recovery.UpdateSystemContext("Test System", 20, positionChanged: false);
        Task<IReadOnlyList<ColonizationDeliveryNotice>> synchronization = ApplyAndSynchronizeAsync(recovery, events);
        if (profileOnly)
        {
            recovery.SetProfile("F456", true, null);
        }
        else
        {
            recovery.SetCommander("Other Cmdr");
        }
        ColonizationProject replacement = Project("replacement", "New port", 50, 30, 40);
        recovery.ReplaceWorkspace([replacement], []);

        gate.SetResult(Project("old-build", "Old port", 100, 10, 20, architectName: recovery.CommanderName));

        Assert.Empty(await synchronization);
        Assert.Empty(client.LinkRequests);
        Assert.Empty(client.Contributions);
        Assert.Empty(recovery.GetPendingContributions());
        Assert.Equal(replacement, Assert.Single(recovery.Projects));
    }

    /// <summary>A late metadata or remaining-requirements acknowledgement never repopulates the replacement workspace.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededProjectPatchCannotRepopulateReplacementWorkspace(bool depot)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new RecordingRavenClient
        {
            Workspace = new([Project("old-build", "Old port", 100, 10, 20)], [], null, []),
            UpdateProjectGate = gate.Task,
        };
        ColonizationDeliveryRecovery recovery = Create(client);
        JournalEventEnvelope journalEvent = depot ? Depot(100, 25) : ConstructionDock("Builders");
        Task<IReadOnlyList<ColonizationDeliveryNotice>> synchronization = ApplyAndSynchronizeAsync(
            recovery,
            journalEvent
        );
        recovery.SetCommander("Other Cmdr");
        ColonizationProject replacement = Project("replacement", "New port", 50, 30, 40);
        recovery.ReplaceWorkspace([replacement], []);

        gate.SetResult();

        Assert.Empty(await synchronization);
        Assert.Equal(replacement, Assert.Single(recovery.Projects));
        Assert.Equal(0, observer.ProjectChanges);
    }

    /// <summary>A completed old delivery retires its recovery record without publishing requirements into a new profile.</summary>
    [Fact]
    public async Task SupersededContributionAcknowledgementRetiresOnlyItsOriginatingRecord()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new RecordingRavenClient
        {
            Workspace = new([Project("old-build", "Old port", 100, 10, 20)], [], null, []),
            ContributionGate = gate.Task,
        };
        ColonizationDeliveryRecovery recovery = Create(client);
        Task<IReadOnlyList<ColonizationDeliveryNotice>> synchronization = ApplyAndSynchronizeAsync(
            recovery,
            Contribution(25)
        );
        recovery.SetCommander("Other Cmdr");
        ColonizationProject replacement = Project("replacement", "New port", 50, 30, 40);
        recovery.ReplaceWorkspace([replacement], []);

        gate.SetResult();

        Assert.Empty(await synchronization);
        Assert.Equal("Test Cmdr", Assert.Single(client.Contributions).CommanderName);
        Assert.Empty(client.ProjectUpdates);
        Assert.True(Assert.Single(store.LoadPendingContributions()).CreditAcknowledged);
        Assert.Equal(replacement, Assert.Single(recovery.Projects));
    }

    /// <summary>Equivalent empty and trimmed credentials preserve the owner of in-flight work.</summary>
    [Theory]
    [InlineData(null, null, "", "")]
    [InlineData(null, null, "  ", "  ")]
    [InlineData("F123", "key", " F123 ", " key ")]
    public void EquivalentNormalizedProfileDoesNotInvalidateWork(
        string? id,
        string? key,
        string? equivalentId,
        string? equivalentKey
    )
    {
        ColonizationDeliveryRecovery recovery = Create(CarrierClient());
        recovery.SetProfile(id, true, key);
        int version = recovery.ProfileVersion;

        recovery.SetProfile(equivalentId, true, equivalentKey);

        Assert.Equal(version, recovery.ProfileVersion);
    }

    /// <summary>A superseded baseline cannot update the replacement profile or release its queued transactions.</summary>
    [Theory]
    [InlineData("market lookup", false)]
    [InlineData("market replace", false)]
    [InlineData("dock", false)]
    [InlineData("capi", false)]
    [InlineData("publish", false)]
    [InlineData("market lookup", true)]
    public async Task SupersededCargoBaselineDoesNotReleaseReplacementProfile(string operation, bool changeCommander)
    {
        var oldGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var enteredLookup = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75);
        if (operation == "dock")
        {
            client.Workspace = client.Workspace with { FleetCarriers = [Carrier(0) with { Cargo = [] }] };
        }
        ColonizationDeliveryRecovery recovery = Create(client, "old-key", carrierSync: true);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        Task oldBaseline;
        if (operation is "market lookup" or "dock")
        {
            client.GateGetFleetCarrier = oldGate;
            client.EnteredGetFleetCarrier = enteredLookup;
            if (operation == "dock")
            {
                oldBaseline = ApplyAndSynchronizeAsync(recovery, CarrierDock());
            }
            else
            {
                recovery.ApplyJournalEvents([CarrierDock()], null);
                oldBaseline = UpdateMarketAsync(recovery, LinkedCarrierMarket(80));
            }
            Assert.True(enteredLookup.Wait(TimeSpan.FromSeconds(5)));
        }
        else if (operation == "publish")
        {
            client.PublishCarrierTask = WaitForRegistrationAsync();
            recovery.ApplyJournalEvents([CarrierDock()], null);
            recovery.UpdateMarket(LinkedCarrierMarket(80));
            oldBaseline = recovery.PublishCurrentFleetCarrierAsync();
        }
        else
        {
            client.ReplaceCargo = async cargo =>
            {
                oldEntered.SetResult(true);
                await oldGate.Task;
                return cargo;
            };
            if (operation == "capi")
            {
                oldBaseline = recovery.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(false, 80));
            }
            else
            {
                recovery.ApplyJournalEvents([CarrierDock()], null);
                oldBaseline = UpdateMarketAsync(recovery, LinkedCarrierMarket(80));
            }
            await oldEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        recovery.SetProfile("F456", true, "new-key");
        if (changeCommander)
        {
            recovery.SetCommander("Replacement Cmdr");
        }
        client.Workspace = client.Workspace with { FleetCarriers = [Carrier(75)] };
        LoadWorkspace(recovery, client);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        client.ReplaceCargo = null;
        var newGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GateGetFleetCarrier = newGate;
        client.EnteredGetFleetCarrier = enteredLookup;
        enteredLookup.Reset();
        Task newBaseline = UpdateMarketAsync(recovery, LinkedCarrierMarket(90));
        Assert.True(enteredLookup.Wait(TimeSpan.FromSeconds(5)));
        await recovery.SynchronizeLiveEventsAsync(
            [SteelBuy with { Timestamp = LinkedCarrierMarket(90).Timestamp.AddSeconds(1) }],
            true
        );
        int notifications = observer.FleetCarrierStatuses.Count;
        int busyNotifications = observer.BusyChanges.Count;
        int pendingNotifications = observer.PendingCargo.Count;
        oldGate.SetResult(true);
        await oldBaseline;

        Assert.Equal(75, Assert.Single(recovery.FleetCarriers).Cargo["steel"]);
        Assert.Empty(client.FleetCarrierAdjustments);
        Assert.Equal(notifications, observer.FleetCarrierStatuses.Count);
        Assert.Equal(busyNotifications, observer.BusyChanges.Count);
        Assert.Equal(pendingNotifications, observer.PendingCargo.Count);

        newGate.SetResult(true);
        await newBaseline;
        Assert.Equal(-5, Assert.Single(client.FleetCarrierAdjustments).Changes["steel"]);
        Assert.Equal(90, client.LastReplacement?["steel"]);

        async Task<ColonizationFleetCarrier> WaitForRegistrationAsync()
        {
            await oldGate.Task;
            return Carrier(80);
        }
    }

    /// <summary>Only covered transactions at or before a successful market snapshot retire; newer and undated deltas survive.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task QueuedCargoReconcilesPerCommodityAndEventTime(bool failReplacement, bool atSnapshotTime)
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var entered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75);
        client.GateGetFleetCarrier = gate;
        client.EnteredGetFleetCarrier = entered;
        if (failReplacement)
        {
            client.ReplaceCargo = _ => throw new HttpRequestException("baseline unavailable");
        }
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        MarketSnapshot market = LinkedCarrierMarket(80);
        Task baseline = UpdateMarketAsync(recovery, market);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        JournalEventEnvelope oldTransfer = Event(
            "CargoTransfer",
            "\"Transfers\":[{\"Type\":\"Steel\",\"Count\":4,\"Direction\":\"tocarrier\"},{\"Type\":\"Water\",\"Count\":3,\"Direction\":\"tocarrier\"}]"
        ) with
        {
            Timestamp = atSnapshotTime ? market.Timestamp : market.Timestamp.AddSeconds(-1),
        };
        JournalEventEnvelope newBuy = SteelBuy with { Timestamp = market.Timestamp.AddSeconds(1) };
        JournalEventEnvelope undatedSell = Event("MarketSell", "\"MarketID\":42,\"Type\":\"Steel\",\"Count\":2") with
        {
            Timestamp = null,
        };
        await recovery.SynchronizeLiveEventsAsync([oldTransfer, newBuy, undatedSell], true);
        Assert.Empty(client.FleetCarrierAdjustments);

        gate.SetResult(true);
        await baseline;

        Assert.Equal(
            failReplacement ? 1 : -3,
            client.FleetCarrierAdjustments.Sum(call => call.Changes.GetValueOrDefault("steel"))
        );
        Assert.Equal(3, client.FleetCarrierAdjustments.Sum(call => call.Changes.GetValueOrDefault("water")));
        Assert.Empty(store.LoadPendingCargoAdjustments());
    }

    /// <summary>Switching away from a pending operation resets its UI state without waiting for a new baseline.</summary>
    [Fact]
    public async Task ProfileSwitchClearsBusyStateBeforeSupersededBaselineReturns()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var entered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75);
        client.GateGetFleetCarrier = gate;
        client.EnteredGetFleetCarrier = entered;
        ColonizationDeliveryRecovery recovery = Create(client, "key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        Task old = UpdateMarketAsync(recovery, LinkedCarrierMarket(80));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(observer.BusyChanges[^1]);

        recovery.SetProfile("F456", true, "replacement-key");
        Assert.False(observer.BusyChanges[^1]);
        Assert.Null(observer.PendingCargo[^1]);
        int busyChanges = observer.BusyChanges.Count;
        gate.SetResult(true);
        await old;
        Assert.Equal(busyChanges, observer.BusyChanges.Count);
    }

    /// <summary>All unsent queued transactions stay durable for their original owner across a switch during relative replay.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileSwitchDuringQueuedReplayRetainsLaterWrites(bool failFirstReplay)
    {
        var baselineGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replayGate = new TaskCompletionSource<IReadOnlyDictionary<string, int>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        using var entered = new ManualResetEventSlim(false);
        using var replayEntered = new ManualResetEventSlim(false);
        RecordingRavenClient client = CarrierClient(75);
        client.GateGetFleetCarrier = baselineGate;
        client.EnteredGetFleetCarrier = entered;
        client.AdjustmentResponseTask = replayGate.Task;
        client.EnteredAdjustment = replayEntered;
        ColonizationDeliveryRecovery recovery = Create(client, "old-key", carrierSync: true);
        recovery.ApplyJournalEvents([CarrierDock()], null);
        recovery.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        MarketSnapshot market = LinkedCarrierMarket(80);
        Task oldBaseline = UpdateMarketAsync(recovery, market);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        JournalEventEnvelope later = Event("MarketSell", "\"MarketID\":42,\"Type\":\"Steel\",\"Count\":2") with
        {
            Timestamp = market.Timestamp.AddSeconds(2),
        };
        await recovery.SynchronizeLiveEventsAsync(
            [SteelBuy with { Timestamp = market.Timestamp.AddSeconds(1) }, later],
            true
        );
        baselineGate.SetResult(true);
        Assert.True(replayEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, store.LoadPendingCargoAdjustments().Count);
        recovery.SetProfile("F456", true, "new-key");
        LoadWorkspace(recovery, client);
        var newGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GateGetFleetCarrier = newGate;
        entered.Reset();
        Task newBaseline = UpdateMarketAsync(recovery, LinkedCarrierMarket(90));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        int notices = observer.FleetCarrierStatuses.Count;
        int pendingChanges = observer.PendingCargo.Count;
        if (failFirstReplay)
        {
            replayGate.SetException(new HttpRequestException("old replay unavailable"));
        }
        else
        {
            replayGate.SetResult(new Dictionary<string, int> { ["steel"] = 75 });
        }
        await oldBaseline;
        Assert.Equal(notices, observer.FleetCarrierStatuses.Count);
        Assert.Equal(pendingChanges, observer.PendingCargo.Count);
        ColonizationPendingCargoAdjustment retained = Assert.Single(
            store.LoadPendingCargoAdjustments(),
            item => item.RecordedAt == later.Timestamp
        );
        Assert.Equal("Test Cmdr|F123|True", retained.Owner);
        Assert.False(retained.Attempted);
        Assert.Equal(2, retained.Delta["steel"]);
        Assert.Single(client.FleetCarrierAdjustments);
        client.AdjustmentResponseTask = null;
        newGate.SetResult(true);
        await newBaseline;
    }
}
