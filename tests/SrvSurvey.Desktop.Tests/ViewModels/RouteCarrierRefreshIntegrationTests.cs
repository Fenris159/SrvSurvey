using System.ComponentModel;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Routes;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.Tests.ProfileSync;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class RouteCarrierRefreshIntegrationTests
{
    [Theory]
    [InlineData("failure")]
    [InlineData("unchanged")]
    [InlineData("unlinked")]
    [InlineData("busy")]
    [InlineData("other commander")]
    [InlineData("success")]
    public async Task RouteRefreshReportsWhetherTheProductionProfileActuallyRefreshed(string outcome)
    {
        using var root = new ProfileSyncTestRoot();
        var service = new AccountService { Outcome = outcome };
        using var profile = new CommanderProfileViewModel(service);
        await using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithAppDataPaths(root.Paths).WithFrontierProfile(profile)
        );
        await profile.SetCommanderContextAsync("F1", "CMDR", refreshIfOpen: true);
        await profile.OpenAsync();
        var store = new FollowRouteStore(root.Paths.DataDirectory, FollowRouteKind.FleetCarrier);
        await store.SaveAsAsync(
            new FollowRouteDocument(
                "F1",
                store.GetPath("F1"),
                true,
                false,
                0,
                [new("A", 1, new(0, 0, 0), null, false, false), new("B", 2, new(100, 0, 0), null, false, false)],
                Kind: FollowRouteKind.FleetCarrier
            ),
            "Refresh test"
        );
        await main.FleetCarrierRoute.UpdateContextAsync("F1", "A", 1, null);
        Assert.True(main.FleetCarrierRoute.HasRoute);
        if (outcome == "other commander")
        {
            await profile.SelectCommanderAsync(FrontierCommanderSelectionOption.Available("F2", "Other"));
        }
        var release = new TaskCompletionSource<FrontierAccountSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        Task pending = Task.CompletedTask;
        if (outcome == "busy")
        {
            service.PendingRefresh = release.Task;
            pending = profile.RefreshAsync();
            Assert.True(profile.IsBusy);
        }
        try
        {
            await main.FleetCarrierRoute.RefreshAsync();
            if (outcome == "success")
            {
                Assert.Contains("recalculated", main.FleetCarrierRoute.StatusMessage);
                Assert.NotSame(service.Snapshot, profile.Snapshot);
            }
            else
            {
                Assert.Contains("could not be refreshed", main.FleetCarrierRoute.StatusMessage);
                Assert.DoesNotContain("recalculated", main.FleetCarrierRoute.StatusMessage);
            }
            Assert.Equal(1, main.FleetCarrierRoute.ReachedCount);
            Assert.Equal("B", main.FleetCarrierRoute.NextHopName);
        }
        finally
        {
            release.TrySetResult(service.Snapshot);
            await pending;
        }
    }

    [Fact]
    public async Task ProfileRefreshPushesUpdatedCarrierIdentityAndReconcilesDeferredArrivals()
    {
        DateTimeOffset origin = DateTimeOffset.UtcNow;
        FrontierAccountSnapshot cachedWithoutSquadron = FrontierCapiSnapshotParser.Parse(
            """{"commander":{"name":"CMDR","rank":{}},"ships":[]}""",
            """{"name":{"callsign":"T2X-58F"},"currentStarSystem":"A","fuel":913,"capacity":{"freeSpace":20000,"cargoNotForSale":4049},"cargo":[]}""",
            origin
        ) with
        {
            CarrierFetchedAt = origin,
        };
        FrontierCarrierSnapshot squadronCarrier = FrontierCapiSnapshotParser
            .ParseSquadronEndpoint(
                """{"squadronCarrier":{"name":{"callsign":"SQU-002"},"currentStarSystem":"A","fuel":900,"capacity":{"freeSpace":50000,"cargoNotForSale":5000},"cargo":[]}}""",
                origin.AddMinutes(1)
            )
            .Carrier!;
        FrontierAccountSnapshot refreshedWithSquadron = cachedWithoutSquadron with
        {
            FetchedAt = origin.AddMinutes(1),
            SquadronCarrier = squadronCarrier,
            SquadronCarrierFetchedAt = origin.AddMinutes(1),
        };

        using var root = new ProfileSyncTestRoot();
        var service = new AccountService
        {
            Outcome = "success",
            Snapshot = cachedWithoutSquadron,
            RefreshedSnapshot = refreshedWithSquadron,
        };
        using var profile = new CommanderProfileViewModel(service);
        await using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithAppDataPaths(root.Paths).WithFrontierProfile(profile)
        );
        await profile.SetCommanderContextAsync("F1", "CMDR", refreshIfOpen: false);
        await profile.OpenAsync();

        var library = new FollowRouteStore(root.Paths.DataDirectory, FollowRouteKind.FleetCarrier);
        FollowRouteHop[] hops =
        [
            new("A", 1, new(0, 0, 0), null, false, false),
            new("B", 2, new(100, 0, 0), null, false, false),
            new("C", 3, new(250, 0, 0), null, false, false),
        ];
        await library
            .ForCarrier(FollowRouteCarrierKind.Personal)
            .SaveAsAsync(
                new FollowRouteDocument(
                    "F1",
                    library.GetPath("F1"),
                    true,
                    false,
                    0,
                    hops,
                    Kind: FollowRouteKind.FleetCarrier,
                    CarrierKind: FollowRouteCarrierKind.Personal
                ),
                "Personal trip"
            );
        await library
            .ForCarrier(FollowRouteCarrierKind.Squadron)
            .SaveAsAsync(
                new FollowRouteDocument(
                    "F1",
                    library.GetPath("F1"),
                    true,
                    false,
                    0,
                    hops,
                    Kind: FollowRouteKind.FleetCarrier,
                    CarrierKind: FollowRouteCarrierKind.Squadron
                ),
                "Squadron trip"
            );

        await main.FleetCarrierRoute.UpdateContextAsync("F1", "A", 1, null);
        await main.SquadronCarrierRoute.UpdateContextAsync("F1", "A", 1, null);

        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"timestamp":"2026-12-01T12:15:00Z","event":"CarrierJump","Docked":true,"StationName":"SQU-002","StationType":"FleetCarrier","MarketID":3705241099,"StarSystem":"B","SystemAddress":2}""",
                out JournalEventEnvelope? squadronJump,
                out string? error
            ),
            error
        );
        await main.FleetCarrierRoute.ApplyJournalEventsAsync([squadronJump!]);
        await main.SquadronCarrierRoute.ApplyJournalEventsAsync([squadronJump!]);
        Assert.Equal(1, main.FleetCarrierRoute.ReachedCount);
        Assert.Equal(1, main.SquadronCarrierRoute.ReachedCount);

        var squadronAdvanced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSquadronPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (
                e.PropertyName == nameof(RouteWorkspaceViewModel.ReachedCount)
                && main.SquadronCarrierRoute.ReachedCount == 2
            )
            {
                squadronAdvanced.TrySetResult();
            }
        }
        main.SquadronCarrierRoute.PropertyChanged += OnSquadronPropertyChanged;
        try
        {
            await profile.RefreshAsync();
            if (main.SquadronCarrierRoute.ReachedCount < 2)
            {
                await squadronAdvanced.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            main.SquadronCarrierRoute.PropertyChanged -= OnSquadronPropertyChanged;
        }

        Assert.Equal(2, main.SquadronCarrierRoute.ReachedCount);
        Assert.Equal("C", main.SquadronCarrierRoute.NextHopName);
        Assert.Equal(1, main.FleetCarrierRoute.ReachedCount);
        Assert.Equal("B", main.FleetCarrierRoute.NextHopName);
    }

    private sealed class AccountService : IFrontierAccountService
    {
        public required string Outcome { get; init; }
        public Task<FrontierAccountSnapshot>? PendingRefresh { get; set; }
        public FrontierAccountSnapshot Snapshot { get; init; } =
            new("CMDR", 0, 0, false, true, "A", "", null, [], [], [], null, DateTimeOffset.UtcNow);
        public FrontierAccountSnapshot? RefreshedSnapshot { get; init; }

        public event EventHandler? AuthorizationCallbackReceived
        {
            add
            { /* This fixture does not emit authorization callbacks. */
            }
            remove
            { /* This fixture does not emit authorization callbacks. */
            }
        }

        public void SetActiveCommander(string? frontierId, string? commanderName) { }

        public Task<IReadOnlyList<FrontierLinkedCommander>> GetLinkedCommandersAsync(
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<FrontierLinkedCommander>>([]);

        public Task<FrontierAccountState> GetStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FrontierAccountState(Outcome != "unlinked", Snapshot, Snapshot.FetchedAt));

        public Task<FrontierAccountSnapshot> RefreshAsync(CancellationToken cancellationToken = default) =>
            RefreshAsync(false, cancellationToken);

        public Task<FrontierAccountSnapshot> RefreshAsync(
            bool forceCarrierRefresh,
            CancellationToken cancellationToken = default
        )
        {
            if (PendingRefresh is not null)
            {
                return PendingRefresh;
            }
            if (Outcome == "failure")
            {
                return Task.FromException<FrontierAccountSnapshot>(new IOException("Carrier refresh unavailable"));
            }
            FrontierAccountSnapshot result =
                Outcome == "success"
                    ? RefreshedSnapshot ?? Snapshot with { FetchedAt = Snapshot.FetchedAt.AddMinutes(1) }
                    : Snapshot;
            return Task.FromResult(result);
        }

        public Task<FrontierAccountSnapshot> ConnectAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CancelConnectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UnlinkAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose() { }
    }
}
