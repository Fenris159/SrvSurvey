using System.Globalization;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class CommanderProfileViewModelTests
{
    /// <summary>Verifies the partial-profile notice survives cached opens and clears when a full profile returns.</summary>
    [Fact]
    public async Task ProfileWarningFollowsTheDisplayedSnapshot()
    {
        const string warning = "Showing partial Frontier website data.";
        FrontierAccountSnapshot partial = CreateSnapshot(DateTimeOffset.UnixEpoch) with { ProfileWarning = warning };
        var account = new StubAccountService(new FrontierAccountState(true, partial, DateTimeOffset.UnixEpoch));
        using var viewModel = new CommanderProfileViewModel(account, () => DateTimeOffset.UnixEpoch);

        await viewModel.OpenAsync();

        Assert.True(viewModel.HasProfileWarning);
        Assert.Equal(warning, viewModel.ProfileWarning);
        account.SetState(
            new FrontierAccountState(true, partial with { ProfileWarning = string.Empty }, DateTimeOffset.UnixEpoch)
        );
        await viewModel.OpenAsync();
        Assert.False(viewModel.HasProfileWarning);
        Assert.Equal(string.Empty, viewModel.ProfileWarning);
    }

    /// <summary>Cached current flags cannot survive a refresh as a second marker beside the selected ship.</summary>
    [Fact]
    public async Task OwnedFleetRefreshUsesOneCurrentShipDespiteStaleCachedFlags()
    {
        FrontierAccountSnapshot cached = CreateSnapshot(DateTimeOffset.UtcNow);
        FrontierShipSnapshot original = cached.CurrentShip!;
        FrontierShipSnapshot selected = original with { Id = 8, Name = "New ship", Type = "Python" };
        FrontierAccountSnapshot refreshed = cached with
        {
            CurrentShip = selected,
            Ships = [original, selected],
            FetchedAt = cached.FetchedAt.AddMinutes(1),
        };
        var account = new StubAccountService(new FrontierAccountState(true, cached, cached.FetchedAt), refreshed);
        using var model = new CommanderProfileViewModel(account);
        await model.OpenAsync();
        Assert.Equal(original.Name, Assert.Single(model.Ships, ship => ship.Status == "CURRENT").Name);
        IReadOnlyList<FrontierShipRowViewModel> previous = model.Ships;

        await model.RefreshAsync();

        Assert.NotSame(previous, model.Ships);
        Assert.Equal(2, model.Ships.Count);
        Assert.Equal("New ship", Assert.Single(model.Ships, ship => ship.Status == "CURRENT").Name);
        Assert.Equal("New ship · Python", model.CurrentShipDescription);
        Assert.Same(model.Ships, model.Ships);
        Assert.True(original.IsCurrent);
        account.SetState(new FrontierAccountState(true, refreshed, refreshed.FetchedAt));
        await model.OpenAsync();
        Assert.Equal("New ship", Assert.Single(model.Ships, ship => ship.Status == "CURRENT").Name);
    }

    /// <summary>Known IDs override cached flags, while incomplete caches never manufacture multiple current ships.</summary>
    [Theory]
    [InlineData(8L, true, false, "Second")]
    [InlineData(null, true, true, "Surveyor")]
    [InlineData(null, false, false, null)]
    [InlineData(999L, true, true, null)]
    public async Task OwnedFleetCurrentMarkersRespectAvailableShipIdentity(
        long? currentId,
        bool firstCurrent,
        bool secondCurrent,
        string? expected
    )
    {
        FrontierAccountSnapshot original = CreateSnapshot(DateTimeOffset.UtcNow);
        FrontierShipSnapshot first = original.CurrentShip! with { IsCurrent = firstCurrent };
        FrontierShipSnapshot second = first with { Id = 8, Name = "Second", IsCurrent = secondCurrent };
        FrontierAccountSnapshot cached = original with
        {
            CurrentShip = currentId is not null ? second with { Id = currentId } : null,
            Ships = [first, second],
        };
        using var model = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, cached, cached.FetchedAt))
        );
        await model.OpenAsync();

        Assert.Equal(2, model.Ships.Count);
        FrontierShipRowViewModel[] marked = model.Ships.Where(ship => ship.Status == "CURRENT").ToArray();
        if (expected is null)
        {
            Assert.Empty(marked);
        }
        else
        {
            Assert.Equal(expected, Assert.Single(marked).Name);
        }
    }

    /// <summary>Verifies every supported pledge resolves to its bundled emblem and assigned color.</summary>
    [Theory]
    [InlineData("Aisling Duval", "aisling-duval", "#0099FF")]
    [InlineData("Archon Delaine", "archon-delaine", "#FF0000")]
    [InlineData("A. Lavigny-Duval", "arissa-lavigny-duval", "#7F00FF")]
    [InlineData("Arissa Lavigny-Duval", "arissa-lavigny-duval", "#7F00FF")]
    [InlineData(" arissa lavigny duval ", "arissa-lavigny-duval", "#7F00FF")]
    [InlineData("Denton Patreus", "denton-patreus", "#00FFFF")]
    [InlineData("Edmund Mahon", "edmund-mahon", "#019C00")]
    [InlineData("Felicia Winters", "felicia-winters", "#FFC400")]
    [InlineData("Li Yong-Rui", "li-yong-rui", "#33D688")]
    [InlineData("Pranav Antal", "pranav-antal", "#FFFF00")]
    [InlineData("Yuri Grom", "yuri-grom", "#FF8000")]
    [InlineData("Zachary Hudson", "zachary-hudson", "#FF0000")]
    [InlineData("Zemina Torval", "zemina-torval", "#0040FF")]
    [InlineData("Jerome Archer", "jerome-archer", "#DF1DE4")]
    [InlineData("Nakato Kaine", "nakato-kaine", "#A3F127")]
    [InlineData("Future Power", null, null)]
    [InlineData("", null, null)]
    public async Task PowerplayCardUsesThePledgedPowersBundledEmblem(string power, string? emblem, string? color)
    {
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UnixEpoch) with
        {
            Ranks = [],
            Powerplay = new(power, 160, 1260198, DateTimeOffset.UnixEpoch),
        };
        using var model = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await model.OpenAsync();

        FrontierRankCardViewModel card = Assert.Single(model.Ranks);
        string expected = emblem is null
            ? "Assets/Frontier/Ranks/powerplay/rank-1.png"
            : $"Assets/Frontier/Powers/{emblem}.png";
        Assert.Equal("avares://SrvSurvey.Desktop/" + expected, card.IconPath);
        Assert.Equal(emblem is not null, card.HasIconTint);
        Assert.Equal(color, card.IconTint);
    }

    /// <summary>Verifies badge boundaries through large ranks while retaining the actual numeric rank.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(19, 1)]
    [InlineData(20, 2)]
    [InlineData(39, 2)]
    [InlineData(40, 3)]
    [InlineData(59, 3)]
    [InlineData(60, 4)]
    [InlineData(79, 4)]
    [InlineData(80, 5)]
    [InlineData(99, 5)]
    [InlineData(100, 5)]
    [InlineData(160, 5)]
    [InlineData(int.MaxValue, 5)]
    [InlineData(null, null)]
    public async Task PowerplayRankBadgeUsesTwentyRankBandsWithoutCappingTheDisplayedRank(int? rank, int? badge)
    {
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UnixEpoch) with
        {
            Ranks = [],
            Powerplay = new("Jerome Archer", rank, null, DateTimeOffset.UnixEpoch),
        };
        using var model = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await model.OpenAsync();

        FrontierRankCardViewModel card = Assert.Single(model.Ranks);
        Assert.Equal(badge.HasValue, card.HasRankBadge);
        Assert.Equal(
            badge is { } tier
                ? $"avares://SrvSurvey.Desktop/Assets/Frontier/Ranks/powerplay/rank-{tier}.png"
                : string.Empty,
            card.RankBadgeIconPath
        );
        Assert.Equal(rank is { } level ? $"Rank {level:N0}" : "Rank unavailable", card.RankText);
        Assert.Equal(card.RankText, card.Detail);
        Assert.False(card.HasMerits);
        Assert.Equal(string.Empty, card.MeritsText);
    }

    /// <summary>Verifies modern membership replaces legacy zero and follows newer account-matched journal updates.</summary>
    [Fact]
    public async Task ModernPowerplayCardReplacesLegacyZeroAndTracksNewerLocalEvents()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-10-23T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            Ranks = [new("power", "Powerplay", 0, "None")],
            Powerplay = new("A. Lavigny-Duval", 160, 1260198, fetchedAt.AddHours(-1)),
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, fetchedAt))
        );
        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);

        FrontierRankCardViewModel card = Assert.Single(viewModel.Ranks);
        Assert.Equal("A. Lavigny-Duval", card.Name);
        Assert.Contains("Rank 160", card.Detail);
        Assert.Contains("1,260,198 merits", card.Detail);
        Assert.Contains("Frontier journal", card.Source);
        Assert.True(card.HasDetail);
        Assert.Same(viewModel.Ranks, viewModel.Ranks);

        viewModel.UpdateJournalPowerplay(
            "F123",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-10-23T10:00:00Z","event":"PowerplayLeave"}
                    """
                ),
            ]
        );
        Assert.Equal(card, Assert.Single(viewModel.Ranks));

        viewModel.UpdateJournalPowerplay(
            "F456",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-10-23T13:00:00Z","event":"PowerplayLeave"}
                    """
                ),
            ]
        );
        Assert.Equal(card, Assert.Single(viewModel.Ranks));

        viewModel.UpdateJournalPowerplay(
            "F123",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-10-23T13:00:00Z","event":"PowerplayRank","Power":"A. Lavigny-Duval","Rank":161}
                    """
                ),
            ]
        );
        card = Assert.Single(viewModel.Ranks);
        Assert.Contains("Rank 161", card.Detail);
        Assert.Contains("1,260,198 merits", card.Detail);
        Assert.Contains("Local journal", card.Source);
        Assert.Same(viewModel.Ranks, viewModel.Ranks);

        viewModel.UpdateJournalPowerplay(
            "F123",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-10-23T14:00:00Z","event":"PowerplayLeave","Power":"A. Lavigny-Duval"}
                    """
                ),
            ]
        );
        card = Assert.Single(viewModel.Ranks);
        Assert.Equal("Unpledged", card.Name);
        Assert.False(card.HasDetail);
        Assert.False(card.HasRankBadge);
        Assert.False(card.HasMerits);
    }

    /// <summary>Verifies unknown status stays distinct from unpledged and local updates remain scoped to the active commander.</summary>
    [Fact]
    public async Task PowerplayUnknownDoesNotClaimUnpledgedAndLocalStatusIsScopedToTheJournalAccount()
    {
        DateTimeOffset fetchedAt = DateTimeOffset.UtcNow;
        FrontierAccountSnapshot first = CreateSnapshot(fetchedAt) with
        {
            Ranks = [new("power", "Powerplay", 0, "None")],
        };
        FrontierAccountSnapshot second = first with { CommanderName = "Second", CommanderId = 456 };
        var account = new StubAccountService(new FrontierAccountState(false, null, null));
        account.SetStateForCommander("F123", new FrontierAccountState(true, first, fetchedAt));
        account.SetStateForCommander("F456", new FrontierAccountState(true, second, fetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);
        viewModel.UpdateJournalPowerplay(null, []);
        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);
        Assert.Equal("Unavailable", Assert.Single(viewModel.Ranks).Name);

        viewModel.UpdateJournalPowerplay(
            "F123",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-10-23T13:00:00Z","event":"PowerplayJoin","Power":"Aisling Duval"}
                    """
                ),
            ]
        );
        FrontierRankCardViewModel card = Assert.Single(viewModel.Ranks);
        Assert.Equal("Aisling Duval", card.Name);
        Assert.Equal("Rank unavailable", card.Detail);

        await viewModel.SelectCommanderAsync(FrontierCommanderSelectionOption.Available("F456", "Second"));
        Assert.Equal("Unavailable", Assert.Single(viewModel.Ranks).Name);
        viewModel.UpdateJournalPowerplay(
            "F123",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-10-23T14:00:00Z","event":"Powerplay","Power":"A. Lavigny-Duval","Rank":160,"Merits":1260198}
                    """
                ),
            ]
        );
        Assert.Equal("Unavailable", Assert.Single(viewModel.Ranks).Name);

        await viewModel.SelectCommanderAsync(viewModel.CommanderSelectionOptions.Single(option => option.IsAutomatic));
        Assert.Equal("A. Lavigny-Duval", Assert.Single(viewModel.Ranks).Name);
        await viewModel.SetCommanderContextAsync("F456", "Second", refreshIfOpen: true);
        Assert.Equal("Unavailable", Assert.Single(viewModel.Ranks).Name);
    }

    /// <summary>Verifies a linked-commander catalog warning remains visible after account activation.</summary>
    [Fact]
    public async Task CatalogWarningSurvivesCommanderActivation()
    {
        var account = new StubAccountService(new FrontierAccountState(false, null, null));
        var catalog = new CommanderProfileCatalog(
            Path.Combine(Path.GetTempPath(), $"SrvSurvey-catalog-{Guid.NewGuid():N}"),
            () => throw new IOException("Journal catalog unavailable")
        );
        using var viewModel = new CommanderProfileViewModel(account, profileCatalog: catalog);

        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: false);

        Assert.Contains("Journal catalog unavailable", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ClearsOldSnapshotBeforeChangingViewedCommander()
    {
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UtcNow);
        var account = new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);
        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);
        Assert.Same(snapshot, viewModel.Snapshot);
        FrontierAccountSnapshot? snapshotWhenIdentityChanged = snapshot;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CommanderProfileViewModel.IsViewingJournalCommander))
            {
                snapshotWhenIdentityChanged = viewModel.Snapshot;
            }
        };

        await viewModel.SelectCommanderAsync(FrontierCommanderSelectionOption.Available("F456", "Other"));

        Assert.Null(snapshotWhenIdentityChanged);
    }

    [Fact]
    public async Task OlderCommanderActivationCannotClearNewerProfileAfterDeferredCancellation()
    {
        FrontierAccountSnapshot latest = CreateSnapshot(DateTimeOffset.UtcNow) with { CommanderName = "Latest" };
        var account = new StubAccountService(new FrontierAccountState(true, latest, latest.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        account.StateRequested = token =>
        {
            if (!token.CanBeCanceled)
            {
                return;
            }

            registration = token.Register(() =>
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            });
        };
        try
        {
            await viewModel.SetCommanderContextAsync("F1", "First", false);
            viewModel.LoadAutomatically();
            Task older = viewModel.SetCommanderContextAsync("F2", "Second", false);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await viewModel.SetCommanderContextAsync("F3", "Latest", true);
            Assert.Same(latest, viewModel.Snapshot);
            release.Set();
            await older;
            Assert.Same(latest, viewModel.Snapshot);
            Assert.Equal("F3", account.ActiveFrontierId);
        }
        finally
        {
            release.Set();
            await registration.DisposeAsync();
        }
    }

    [Fact]
    public async Task UnlinkedStateShowsConnectionExperienceWithoutFetching()
    {
        var account = new StubAccountService(new FrontierAccountState(false, null, null));
        using var viewModel = new CommanderProfileViewModel(account);

        await viewModel.OpenAsync();

        Assert.True(viewModel.IsUnlinked);
        Assert.False(viewModel.IsLinked);
        Assert.False(viewModel.HasSnapshot);
        Assert.Equal(0, account.RefreshCount);
    }

    [Fact]
    public async Task JournalCommanderUpdatesAutomaticSelectionWhenLinkedAccountDiscoveryFails()
    {
        var account = new StubAccountService(new FrontierAccountState(false, null, null))
        {
            LinkedCommandersRequested = _ => throw new InvalidOperationException("Secure storage unavailable"),
        };
        using var viewModel = new CommanderProfileViewModel(account);

        await viewModel.SetCommanderContextAsync("F472567", "Fenris Nihilus", refreshIfOpen: false);

        Assert.Equal("Automatic · Fenris Nihilus (F472567)", viewModel.SelectedCommanderOption?.DisplayName);
        Assert.Equal("F472567", viewModel.SelectedCommanderOption?.FrontierId);
    }

    [Fact]
    public void AuthorizationCallbackIsForwardedForWindowActivation()
    {
        var account = new StubAccountService(new FrontierAccountState(false, null, null));
        using var viewModel = new CommanderProfileViewModel(account);
        int received = 0;
        viewModel.AuthorizationCallbackReceived += (_, _) => received++;

        account.RaiseAuthorizationCallbackReceived();

        Assert.Equal(1, received);
    }

    [Fact]
    public async Task CachedSnapshotProjectsCompactCommanderAndCarrierRows()
    {
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UtcNow);
        var account = new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);

        await viewModel.OpenAsync();

        Assert.True(viewModel.IsLinked);
        Assert.Equal("Fenris", viewModel.CommanderName);
        Assert.Contains("1,000", viewModel.Balance);
        Assert.Equal("Surveyor · Cobra Mk III", viewModel.CurrentShipDescription);
        Assert.Equal("Sol · Galileo", viewModel.CurrentLocation);
        Assert.Equal("Raven's Rest · RAV-001", viewModel.CarrierTitle);
        Assert.Single(viewModel.Ships);
        Assert.Single(viewModel.CarrierCargo);
        Assert.Single(viewModel.CarrierBuyOrders);
        Assert.Equal("Not For Sale", Assert.Single(viewModel.CarrierCapacityRows).Category);
        Assert.Contains("24,000", viewModel.CarrierCapacityHeader);
        Assert.Single(viewModel.CommanderReputation);
        Assert.EndsWith("/Ranks/exploration/rank-9.png", Assert.Single(viewModel.Ranks).IconPath);
        Assert.EndsWith("/Factions/federation.png", viewModel.FactionIconPath);
        Assert.Single(viewModel.MarketCommodities);
        Assert.Single(viewModel.ShipyardShips);
        Assert.Single(viewModel.ShipyardModules);
        FrontierCommunityGoalCardViewModel goal = Assert.Single(viewModel.CommunityGoals);
        Assert.Equal(50, goal.Progress);
        Assert.Contains("250", goal.PlayerContribution);
        Assert.Equal("Trade delivery", goal.Activity);
        Assert.Equal("Sol · Galileo", goal.Location);
        Assert.Equal("5,000 / 10,000", goal.ProgressText);
        Assert.True(goal.HasBriefing);
        Assert.Equal(0, account.RefreshCount);
    }

    [Fact]
    public async Task SnapshotProjectionCollectionsKeepStableIdentityBetweenReads()
    {
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UtcNow);
        var account = new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);
        await viewModel.OpenAsync();

        Assert.Same(viewModel.Ranks, viewModel.Ranks);
        Assert.Same(viewModel.CurrentShipValueRows, viewModel.CurrentShipValueRows);
        Assert.Same(viewModel.CurrentShipConditionRows, viewModel.CurrentShipConditionRows);
        Assert.Same(viewModel.CurrentShipModules, viewModel.CurrentShipModules);
        Assert.Same(viewModel.CurrentShipLivery, viewModel.CurrentShipLivery);
        Assert.Same(viewModel.CurrentShipLaunchBays, viewModel.CurrentShipLaunchBays);
        Assert.Same(viewModel.Ships, viewModel.Ships);
        Assert.Same(viewModel.CarrierCapacityRows, viewModel.CarrierCapacityRows);
        Assert.Same(viewModel.CarrierCargo, viewModel.CarrierCargo);
        Assert.Same(viewModel.CarrierLocker, viewModel.CarrierLocker);
        Assert.Same(viewModel.CarrierSellOrders, viewModel.CarrierSellOrders);
        Assert.Same(viewModel.CarrierBuyOrders, viewModel.CarrierBuyOrders);
        Assert.Same(viewModel.CarrierOperations, viewModel.CarrierOperations);
        Assert.Same(viewModel.CarrierFinances, viewModel.CarrierFinances);
        Assert.Same(viewModel.CarrierServiceTaxation, viewModel.CarrierServiceTaxation);
        Assert.Same(viewModel.CarrierCrew, viewModel.CarrierCrew);
        Assert.Same(viewModel.CarrierItinerary, viewModel.CarrierItinerary);
        Assert.Same(viewModel.CarrierReputation, viewModel.CarrierReputation);
        Assert.Same(viewModel.CommanderReputation, viewModel.CommanderReputation);
        Assert.Same(viewModel.MarketCommodities, viewModel.MarketCommodities);
        Assert.Same(viewModel.MarketEconomies, viewModel.MarketEconomies);
        Assert.Same(viewModel.ShipyardShips, viewModel.ShipyardShips);
        Assert.Same(viewModel.ShipyardModules, viewModel.ShipyardModules);
        Assert.Same(viewModel.CommunityGoals, viewModel.CommunityGoals);

        IReadOnlyList<FrontierRankCardViewModel> priorRanks = viewModel.Ranks;
        FrontierAccountSnapshot refreshed = CreateSnapshot(snapshot.FetchedAt.AddMinutes(1));
        account.SetState(new FrontierAccountState(true, refreshed, refreshed.FetchedAt));
        await viewModel.OpenAsync();

        Assert.NotSame(priorRanks, viewModel.Ranks);
    }

    [Fact]
    public async Task CachedRawGoalFieldsUpgradeWithoutNetworkRefresh()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-30T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt);
        FrontierCommunityGoalSnapshot cachedGoal = Assert.Single(snapshot.CommunityGoals!) with
        {
            Description = string.Empty,
            System = string.Empty,
            Market = string.Empty,
            CurrentTotal = 0,
            TargetTotal = null,
            ActivityType = string.Empty,
            HasPlayerContributionData = false,
            HasContributorData = false,
            DataPoints =
            [
                new("goal.starsystem_name", "Carcosa"),
                new("goal.market_name", "Robardin Rock"),
                new("goal.activityType", "tradelist"),
                new("goal.qty", "1971753"),
                new("goal.target_qty", "34500000"),
                new("goal.bulletin", "Colonia Council calls on pilots.\n\n- Cargo rack reward"),
            ],
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(
                new FrontierAccountState(true, snapshot with { CommunityGoals = [cachedGoal] }, fetchedAt)
            ),
            () => fetchedAt
        );

        await viewModel.OpenAsync();

        FrontierCommunityGoalCardViewModel goal = Assert.Single(viewModel.CommunityGoals);
        Assert.Equal("Robardin Rock", goal.Market);
        Assert.Equal("Carcosa", goal.System);
        Assert.Equal("Trade delivery", goal.Activity);
        Assert.Equal("1,971,753 / 34,500,000", goal.ProgressText);
        Assert.Equal("5.72% complete", goal.ProgressPercent);
        Assert.Contains("Cargo rack reward", goal.Briefing);
        Assert.Equal("Personal progress not supplied by Frontier or local journals", goal.PlayerContribution);
    }

    [Fact]
    public async Task JournalReputationPopulatesCommanderWithoutFleetCarrier()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-29T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            Carrier = null,
            CommanderReputation = [],
            CommanderReputationFetchedAt = null,
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();

        viewModel.UpdateJournalReputation(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-07-29T12:05:00Z","event":"Reputation","Empire":25.5,"Federation":91,"Independent":100,"Alliance":-12}
                    """
                ),
            ]
        );

        Assert.Null(viewModel.Carrier);
        Assert.Equal(3, viewModel.CommanderReputation.Count);
        Assert.Equal("91%", viewModel.CommanderReputation.Single(item => item.Faction == "Federation").Score);

        viewModel.UpdateJournalReputation("Another Commander", []);

        Assert.Empty(viewModel.CommanderReputation);
    }

    [Fact]
    public async Task OlderJournalReputationDoesNotOverrideNewerCapiData()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-29T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with { Carrier = null };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();

        viewModel.UpdateJournalReputation(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-07-29T11:00:00Z","event":"Reputation","Federation":10}
                    """
                ),
            ]
        );

        Assert.Equal("100%", Assert.Single(viewModel.CommanderReputation).Score);
    }

    [Fact]
    public async Task JournalCarrierJumpRequestOverridesOlderCapiAndCancellationClearsIt()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-09-12T15:50:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            Carrier = CreateSnapshot(fetchedAt).Carrier! with { CurrentJump = "None" },
            CarrierFetchedAt = fetchedAt,
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T15:57:43Z","event":"CarrierJumpRequest","CarrierID":3710879232,"SystemName":"Honoto","Body":"Honoto","DepartureTime":"2026-09-12T16:14:10Z"}
                    """
                ),
            ]
        );

        Assert.Equal("Honoto", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T15:58:15Z","event":"CarrierJumpCancelled","CarrierID":3710879232}
                    """
                ),
            ]
        );

        Assert.Equal("None plotted", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);
    }

    [Fact]
    public async Task JournalCarrierJumpCompletionClearsOnlyTheMatchingCarrierRequest()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-09-12T15:50:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with { CarrierFetchedAt = fetchedAt };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();
        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T15:57:43Z","event":"CarrierJumpRequest","CarrierID":3710879232,"SystemName":"Honoto","DepartureTime":"2026-09-12T16:14:10Z"}
                    """
                ),
            ]
        );

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T16:14:12Z","event":"CarrierJump","MarketID":123,"StarSystem":"Elsewhere"}
                    """
                ),
            ]
        );
        Assert.Equal("Honoto", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T16:14:15Z","event":"CarrierJump","MarketID":3710879232,"StarSystem":"Honoto"}
                    """
                ),
            ]
        );
        Assert.Equal("None plotted", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);
    }

    [Fact]
    public async Task CarrierLocationClearsARequestedJumpOnlyAfterItsDepartureTime()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-09-12T15:50:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with { CarrierFetchedAt = fetchedAt };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();
        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T15:57:43Z","event":"CarrierJumpRequest","CarrierID":3710879232,"SystemName":"Honoto","DepartureTime":"2026-09-12T16:14:10Z"}
                    """
                ),
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T16:00:00Z","event":"CarrierLocation","CarrierID":3710879232,"StarSystem":"LTT 4428"}
                    """
                ),
            ]
        );
        Assert.Equal("Honoto", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T16:14:15Z","event":"CarrierLocation","CarrierID":3710879232,"StarSystem":"Honoto"}
                    """
                ),
            ]
        );
        Assert.Equal("None plotted", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);
    }

    [Fact]
    public async Task NewerCapiCarrierJumpWinsOverOlderJournalState()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-09-12T15:50:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            Carrier = CreateSnapshot(fetchedAt).Carrier! with { CurrentJump = "Achenar" },
            CarrierFetchedAt = fetchedAt,
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T15:49:00Z","event":"CarrierJumpCancelled","CarrierID":3710879232}
                    """
                ),
            ]
        );

        Assert.Equal("Achenar", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);
    }

    [Fact]
    public async Task PersonalJournalJumpDoesNotOverwriteSquadronCurrentJump()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-09-12T15:50:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            SquadronCarrier = CreateSnapshot(fetchedAt).Carrier! with { CurrentJump = "Achenar", Callsign = "SQD-001" },
            SquadronCarrierFetchedAt = fetchedAt,
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();
        viewModel.SetCarrierWorkspaceKind(CarrierWorkspaceKind.Squadron);

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T15:57:43Z","event":"CarrierJumpRequest","CarrierID":3710879232,"SystemName":"Honoto","DepartureTime":"2026-09-12T16:14:10Z"}
                    """
                ),
            ]
        );

        Assert.Equal("Achenar", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);
    }

    [Fact]
    public async Task JournalJumpAppliesToSquadronWhenCarrierIdMatches()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-09-12T15:50:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierCarrierSnapshot squadron = CreateSnapshot(fetchedAt).Carrier! with
        {
            CurrentJump = "Achenar",
            Callsign = "SQD-001",
            DataPoints = [new FrontierDataPointSnapshot("squadron.squadronCarrier.market.id", "3710879232")],
        };
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            SquadronCarrier = squadron,
            SquadronCarrierFetchedAt = fetchedAt,
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();
        viewModel.SetCarrierWorkspaceKind(CarrierWorkspaceKind.Squadron);

        viewModel.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"2026-09-12T15:57:43Z","event":"CarrierJumpRequest","CarrierID":3710879232,"SystemName":"Honoto","DepartureTime":"2026-09-12T16:14:10Z"}
                    """
                ),
            ]
        );

        Assert.Equal("Honoto", viewModel.CarrierOperations.Single(row => row.Label == "Current jump").Value);
    }

    [Fact]
    public async Task JournalAddsPersonalGoalProgressWithoutLosingInaraDetails()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-31T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierCommunityGoalSnapshot accountGoal = Assert.Single(CreateSnapshot(fetchedAt).CommunityGoals!) with
        {
            Description = "Expanded global briefing",
            PlayerContribution = 0,
            PlayerPercentile = null,
            Bonus = 0,
            HasPlayerContributionData = false,
            Contributors = 2_913,
            TierReached = "Tier 0 / 1",
            HasContributorData = true,
            DataPoints = [new("inara.fetchedAt", fetchedAt.ToString("O"))],
        };
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            CommunityGoals = [accountGoal],
            CommunityGoalsFetchedAt = fetchedAt,
            InaraCommunityGoalsFetchedAt = fetchedAt,
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await viewModel.OpenAsync();

        viewModel.UpdateJournalCommunityGoals(
            "Fenris",
            [
                ParseJournalEvent(
                    """
                    {
                      "timestamp":"2026-07-31T12:05:00Z",
                      "event":"CommunityGoal",
                      "CurrentGoals":[
                        {
                          "CGID":6,
                          "Title":"Deliver medicines",
                          "SystemName":"Sol",
                          "MarketName":"Galileo",
                          "Expiry":"2026-08-02T12:00:00Z",
                          "IsComplete":false,
                          "CurrentTotal":6000,
                          "PlayerContribution":325,
                          "NumContributors":3000,
                          "TierReached":"Tier 1",
                          "PlayerPercentileBand":25,
                          "Bonus":2000000
                        }
                      ]
                    }
                    """
                ),
            ]
        );

        FrontierCommunityGoalCardViewModel goal = Assert.Single(viewModel.CommunityGoals);
        Assert.Equal("Expanded global briefing", goal.Briefing);
        Assert.Equal("6,000 / 10,000", goal.ProgressText);
        Assert.Equal("325 contributed", goal.PlayerContribution);
        Assert.Contains("Top 25%", goal.PlayerStanding);
        Assert.Equal("3,000 commanders", goal.Contributors);
        Assert.Equal("Tier 1", goal.Tier);
        Assert.True(goal.HasSourceStatus);
        Assert.Contains("Inara", goal.SourceStatus);

        viewModel.UpdateJournalCommunityGoals("Another Commander", []);

        goal = Assert.Single(viewModel.CommunityGoals);
        Assert.Equal("Personal progress not supplied by Frontier or local journals", goal.PlayerContribution);
        Assert.Equal("2,913 commanders", goal.Contributors);
        Assert.Equal("Tier 0 / 1", goal.Tier);
    }

    [Fact]
    public async Task HistoricalJournalProgressSupplementsCompletedInaraGoal()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-31T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierCommunityGoalSnapshot accountGoal = Assert.Single(CreateSnapshot(fetchedAt).CommunityGoals!) with
        {
            Id = null,
            Title = "Vista Genomics Exobiology Initiative",
            ExpiresAt = DateTimeOffset.Parse(
                "2026-07-09T10:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            ),
            IsComplete = true,
            PlayerContribution = 0,
            PlayerPercentile = null,
            Bonus = 0,
            HasPlayerContributionData = false,
            DataPoints =
            [
                new("inara.sourceOnly", "true"),
                new("inara.fetchedAt", fetchedAt.ToString("O")),
                new("inara.lastUpdate", "2026-07-09T10:10:00Z"),
            ],
        };
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            CommunityGoals = [accountGoal],
            CommunityGoalsFetchedAt = fetchedAt,
        };
        FrontierCommunityGoalSnapshot historyGoal = accountGoal with
        {
            Id = 850,
            PlayerContribution = 2,
            PlayerPercentile = 100,
            Bonus = 45_000_000,
            HasPlayerContributionData = true,
            DataPoints = [new("journal.communityGoalTimestamp", "2026-07-23T06:54:24Z")],
        };
        var history = new StubCommunityGoalHistoryReader(
            new CommunityGoalJournalHistoryReadResult([historyGoal], string.Empty)
        );
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt)),
            communityGoalHistoryReader: history
        );

        await viewModel.SetCommanderContextAsync("F472567", "Fenris", refreshIfOpen: false);
        await viewModel.OpenAsync();

        FrontierCommunityGoalCardViewModel goal = Assert.Single(viewModel.CommunityGoals);
        Assert.Equal("2 contributed", goal.PlayerContribution);
        Assert.Contains("Top 100%", goal.PlayerStanding);
        Assert.Contains("45,000,000 CR", goal.PlayerStanding);
        Assert.Contains("Global goal supplied by Inara", goal.SourceStatus);
        Assert.Contains("Personal progress restored from local journals", goal.SourceStatus);
        Assert.Equal("F472567", history.RequestedFrontierId);
    }

    [Fact]
    public async Task CompletedGoalsArePresentedNewestFirst()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-31T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        FrontierCommunityGoalSnapshot template = Assert.Single(CreateSnapshot(fetchedAt).CommunityGoals!);
        FrontierCommunityGoalSnapshot Completed(string title, string lastUpdate) =>
            template with
            {
                Id = null,
                Title = title,
                IsComplete = true,
                ExpiresAt = DateTimeOffset
                    .Parse(lastUpdate, global::System.Globalization.CultureInfo.InvariantCulture)
                    .AddHours(1),
                DataPoints = [new("inara.lastUpdate", lastUpdate)],
            };
        FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
        {
            CommunityGoals =
            [
                Completed("Distant Worlds III", "2026-03-27T14:00:00Z"),
                Completed("Newest completion", "2026-07-23T10:00:00Z"),
                Completed("Middle completion", "2026-06-18T09:00:00Z"),
            ],
        };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );

        await viewModel.OpenAsync();

        Assert.Equal(
            ["Newest completion", "Middle completion", "Distant Worlds III"],
            viewModel.CommunityGoals.Select(goal => goal.Title)
        );
    }

    [Fact]
    public async Task PaneExpansionStateIsCachedAndIsolatedAcrossTabs()
    {
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UtcNow);
        var account = new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);
        await viewModel.OpenAsync();
        var profileNotifications = new List<string?>();
        viewModel.PropertyChanged += (_, args) => profileNotifications.Add(args.PropertyName);

        FrontierPaneStateViewModel ownedFleet = viewModel.PaneStates.CommanderOwnedFleet;
        FrontierPaneStateViewModel currentShipCargo = viewModel.PaneStates.CurrentShipCargo;
        FrontierPaneStateViewModel carrierCargo = viewModel.PaneStates.CarrierStoredCargo;
        Assert.NotSame(ownedFleet, currentShipCargo);
        Assert.NotSame(currentShipCargo, carrierCargo);

        ownedFleet.IsExpanded = false;

        Assert.False(ownedFleet.IsExpanded);
        Assert.True(currentShipCargo.IsExpanded);
        Assert.True(carrierCargo.IsExpanded);
        Assert.Empty(profileNotifications);

        currentShipCargo.IsExpanded = false;

        Assert.False(currentShipCargo.IsExpanded);
        Assert.True(carrierCargo.IsExpanded);
        Assert.Empty(profileNotifications);

        FrontierPaneStateViewModel goalPane = Assert.Single(viewModel.CommunityGoals).PaneState;
        goalPane.IsExpanded = true;
        Assert.Same(goalPane, Assert.Single(viewModel.CommunityGoals).PaneState);

        FrontierAccountSnapshot refreshed = CreateSnapshot(snapshot.FetchedAt.AddMinutes(1));
        account.SetState(new FrontierAccountState(true, refreshed, refreshed.FetchedAt));
        await viewModel.OpenAsync();

        Assert.False(ownedFleet.IsExpanded);
        Assert.False(currentShipCargo.IsExpanded);
        Assert.True(carrierCargo.IsExpanded);
        Assert.Same(goalPane, Assert.Single(viewModel.CommunityGoals).PaneState);
        Assert.True(goalPane.IsExpanded);
    }

    [Fact]
    public void LocalCompanionInventoryIsProjectedAndSuppressedWhenAmbiguous()
    {
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(false, null, null))
        );
        var timestamp = DateTimeOffset.Parse(
            "2026-07-29T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        var cargo = new CargoSnapshot(timestamp, "Cargo", "Ship", 3, [new CargoItem("gold", "Gold", 3, 1)]);
        var locker = new ShipLockerSnapshot(
            timestamp,
            "ShipLocker",
            [
                new ShipLockerItem("Components", "microelectrode", "Microelectrode", 4),
                new ShipLockerItem("Items", "healthmonitor", "Health Monitor", 2),
                new ShipLockerItem("Data", "opinionpolls", "Opinion Polls", 1),
            ]
        );

        viewModel.UpdateLocalInventory(cargo, locker, isSuppressed: false);

        Assert.Equal("Gold", Assert.Single(viewModel.CurrentShipCargo).Name);
        Assert.Contains("stolen", Assert.Single(viewModel.CurrentShipCargo).Detail);
        Assert.Equal(3, viewModel.CurrentShipLocker.Count);
        Assert.Equal(
            ["Items", "Components", "Data"],
            viewModel.CurrentShipLockerGroups.Select(group => group.Category)
        );
        IReadOnlyList<FrontierLocalInventoryRowViewModel> cargoRows = viewModel.CurrentShipCargo;
        IReadOnlyList<FrontierLocalInventoryRowViewModel> lockerRows = viewModel.CurrentShipLocker;
        var inventoryNotifications = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => inventoryNotifications.Add(eventArgs.PropertyName);
        viewModel.UpdateLocalInventory(cargo, locker, isSuppressed: false);
        Assert.Same(cargoRows, viewModel.CurrentShipCargo);
        Assert.Same(lockerRows, viewModel.CurrentShipLocker);
        Assert.Empty(inventoryNotifications);

        FrontierLockerCategoryViewModel lockerGroup = viewModel.CurrentShipLockerGroups[0];
        Assert.False(lockerGroup.IsExpanded);
        lockerGroup.ToggleCommand.Execute(null);
        Assert.True(lockerGroup.IsExpanded);
        viewModel.UpdateLocalInventory(cargo, locker, isSuppressed: false);
        Assert.Same(
            lockerGroup,
            viewModel.CurrentShipLockerGroups.Single(group => group.Category == lockerGroup.Category)
        );
        ShipLockerSnapshot refreshedLocker = locker with { Timestamp = locker.Timestamp.AddSeconds(1) };
        viewModel.UpdateLocalInventory(cargo, refreshedLocker, isSuppressed: false);
        FrontierLockerCategoryViewModel rebuiltLockerGroup = viewModel.CurrentShipLockerGroups.Single(group =>
            group.Category == lockerGroup.Category
        );
        Assert.NotSame(lockerGroup, rebuiltLockerGroup);
        Assert.True(rebuiltLockerGroup.IsExpanded);
        Assert.Equal("Microelectrode", viewModel.CurrentShipLocker.Single(item => item.Category == "Components").Name);
        Assert.Contains("updated", viewModel.LocalInventoryStatus);

        viewModel.UpdateLocalInventory(cargo, locker, isSuppressed: true);

        Assert.Empty(viewModel.CurrentShipCargo);
        Assert.Empty(viewModel.CurrentShipLocker);
        Assert.Contains("multiple Elite windows", viewModel.LocalInventoryStatus);
    }

    [Fact]
    public async Task CommanderSwitchSelectsSavedProfileAndClearsLocalInventory()
    {
        FrontierAccountSnapshot first = CreateSnapshot(DateTimeOffset.UtcNow) with { CommanderId = 123 };
        FrontierAccountSnapshot second = CreateSnapshot(DateTimeOffset.UtcNow.AddMinutes(1)) with
        {
            CommanderName = "Second",
            CommanderId = 456,
            Credits = 2_000,
        };
        var account = new StubAccountService(new FrontierAccountState(false, null, null));
        account.SetStateForCommander("F123", new FrontierAccountState(true, first, first.FetchedAt));
        account.SetStateForCommander("F456", new FrontierAccountState(true, second, second.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);

        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);
        viewModel.UpdateLocalInventory(
            new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "Ship", 1, [new CargoItem("gold", "Gold", 1, 0)]),
            null,
            isSuppressed: false
        );
        Assert.Equal("Fenris", viewModel.CommanderName);
        Assert.True(viewModel.HasCurrentShipCargo);

        await viewModel.SetCommanderContextAsync("F456", "Second", refreshIfOpen: true);

        Assert.Equal("Second", viewModel.CommanderName);
        Assert.Contains("2,000", viewModel.Balance);
        Assert.False(viewModel.HasCurrentShipCargo);
        Assert.Equal("F456", account.ActiveFrontierId);

        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);

        Assert.Equal("Fenris", viewModel.CommanderName);
        Assert.Equal("F123", account.ActiveFrontierId);
    }

    [Fact]
    public async Task ManualCommanderSelectionOverridesConsoleWithoutMixingJournalInventory()
    {
        DateTimeOffset fetchedAt = DateTimeOffset.UtcNow;
        FrontierAccountSnapshot first = CreateSnapshot(fetchedAt) with { CommanderId = 123 };
        FrontierAccountSnapshot second = CreateSnapshot(fetchedAt) with
        {
            CommanderName = "Second",
            CommanderId = 456,
            Credits = 2_000,
        };
        var account = new StubAccountService(new FrontierAccountState(false, null, null));
        account.SetStateForCommander("F123", new FrontierAccountState(true, first, first.FetchedAt));
        account.SetStateForCommander("F456", new FrontierAccountState(true, second, second.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);
        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);
        viewModel.UpdateLocalInventory(
            new CargoSnapshot(fetchedAt, "Cargo", "Ship", 1, [new CargoItem("gold", "Gold", 1, 0)]),
            null,
            isSuppressed: false
        );

        Assert.Equal(2, viewModel.CommanderSelectionOptions.Count);
        Assert.True(viewModel.SelectedCommanderOption!.IsAutomatic);
        Assert.True(viewModel.HasCurrentShipCargo);
        Assert.DoesNotContain(
            viewModel.CommanderSelectionOptions,
            option => option.FrontierId == "F123" && !option.IsAutomatic
        );

        FrontierCommanderSelectionOption secondOption = Assert.Single(
            viewModel.CommanderSelectionOptions,
            option => option.FrontierId == "F456" && !option.IsAutomatic
        );
        await viewModel.SelectCommanderAsync(secondOption);

        Assert.False(viewModel.IsAutomaticCommanderSelection);
        Assert.Equal("F456", account.ActiveFrontierId);
        Assert.Equal("Second", viewModel.CommanderName);
        Assert.False(viewModel.HasCurrentShipCargo);
        Assert.Contains("different Frontier account", viewModel.LocalInventoryStatus);

        FrontierCommanderSelectionOption automatic = Assert.Single(
            viewModel.CommanderSelectionOptions,
            option => option.IsAutomatic
        );
        await viewModel.SelectCommanderAsync(automatic);

        Assert.True(viewModel.IsAutomaticCommanderSelection);
        Assert.Equal("F123", account.ActiveFrontierId);
        Assert.Equal("Fenris", viewModel.CommanderName);
        Assert.True(viewModel.HasCurrentShipCargo);
    }

    [Fact]
    public async Task JournalOnlyCommanderCanBeSelectedForFrontierConnectionWithoutChangingJournalCommander()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-selector-{Guid.NewGuid():N}");
        string journals = Path.Combine(root, "journals");
        string otherJournals = Path.Combine(root, "other-journals");
        Directory.CreateDirectory(journals);
        Directory.CreateDirectory(otherJournals);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-09-12T120000.01.log"),
                """
                {"timestamp":"2026-09-12T12:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-09-12T12:00:01Z","event":"Commander","Name":"Second","FID":"F456"}

                """
            );
            await File.WriteAllTextAsync(
                Path.Combine(otherJournals, "Journal.2026-09-12T120000.02.log"),
                """
                {"timestamp":"2026-09-12T12:00:00Z","event":"Commander","Name":"Third","FID":"F789"}

                """
            );
            var account = new StubAccountService(new FrontierAccountState(false, null, null));
            using var viewModel = new CommanderProfileViewModel(
                account,
                profileCatalog: new CommanderProfileCatalog(Path.Combine(root, "profiles"), [journals, otherJournals])
            );
            await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);

            Assert.Contains(viewModel.CommanderSelectionOptions, option => option.FrontierId == "F789");

            FrontierCommanderSelectionOption second = Assert.Single(
                viewModel.CommanderSelectionOptions,
                option => option.FrontierId == "F456"
            );
            await viewModel.SelectCommanderAsync(second);

            Assert.Equal("F456", account.ActiveFrontierId);
            Assert.Equal("Fenris (F123)", viewModel.DetectedCommanderDescription);
            Assert.False(viewModel.IsViewingJournalCommander);
            Assert.True(viewModel.IsUnlinked);
            Assert.True(viewModel.ConnectCommand.CanExecute(null));

            await viewModel.SelectCommanderAsync(
                viewModel.CommanderSelectionOptions.Single(option => option.IsAutomatic)
            );
            Assert.Equal("F123", account.ActiveFrontierId);
            Assert.True(viewModel.IsViewingJournalCommander);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ManualCommanderSelectionSurvivesJournalCommanderDetection()
    {
        DateTimeOffset fetchedAt = DateTimeOffset.UtcNow;
        FrontierAccountSnapshot first = CreateSnapshot(fetchedAt) with { CommanderId = 123 };
        FrontierAccountSnapshot second = CreateSnapshot(fetchedAt) with { CommanderName = "Second", CommanderId = 456 };
        var account = new StubAccountService(new FrontierAccountState(false, null, null));
        account.SetStateForCommander("F123", new FrontierAccountState(true, first, first.FetchedAt));
        account.SetStateForCommander("F456", new FrontierAccountState(true, second, second.FetchedAt));
        using var viewModel = new CommanderProfileViewModel(account);
        await viewModel.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);
        FrontierCommanderSelectionOption secondOption = Assert.Single(
            viewModel.CommanderSelectionOptions,
            option => option.FrontierId == "F456" && !option.IsAutomatic
        );
        await viewModel.SelectCommanderAsync(secondOption);

        await viewModel.SetCommanderContextAsync("F789", "Third", refreshIfOpen: true);

        Assert.False(viewModel.IsAutomaticCommanderSelection);
        Assert.Equal("F456", account.ActiveFrontierId);
        Assert.Equal("Second", viewModel.CommanderName);
        Assert.Contains("Third (F789)", viewModel.CommanderSelectionDescription);
    }

    [Fact]
    public async Task CurrentShipSeparatesLiveryAndGroupsLocalizedModuleLoadout()
    {
        DateTimeOffset fetchedAt = DateTimeOffset.UtcNow;
        FrontierAccountSnapshot original = CreateSnapshot(fetchedAt);
        FrontierShipSnapshot ship = original.CurrentShip! with
        {
            Paintwork = 62_060,
            Modules =
            [
                new FrontierShipModuleSnapshot(
                    "MainEngines",
                    101,
                    "Int_Engine_Size2_Class1_Name",
                    "Standard propulsion system for ships.",
                    9_000,
                    false,
                    99,
                    true,
                    1,
                    "Felicity Farseer",
                    "engine_tuned",
                    3,
                    ["drag_drives"],
                    string.Empty
                ),
                new FrontierShipModuleSnapshot(
                    "PaintJob",
                    102,
                    "PaintJob_PantherMkII_03_02_Name",
                    "PaintJob_PantherMkII_03_02_Info",
                    0,
                    false,
                    100,
                    true,
                    1,
                    string.Empty,
                    string.Empty,
                    null,
                    [],
                    string.Empty
                ),
                new FrontierShipModuleSnapshot(
                    "Decal1",
                    103,
                    "Decal_SquadronLogo_Dynamic_Name",
                    "Decal_SquadronLogo_Dynamic_Info",
                    0,
                    false,
                    100,
                    true,
                    1,
                    string.Empty,
                    string.Empty,
                    null,
                    [],
                    string.Empty
                ),
            ],
            DataPoints =
            [
                new FrontierDataPointSnapshot("ship.modules.MainEngines.module.name", "int_engine_size2_class1"),
                new FrontierDataPointSnapshot("ship.modules.PaintJob.module.name", "PaintJob_PantherMkII_03_02"),
                new FrontierDataPointSnapshot("ship.modules.Decal1.module.name", "Decal_SquadronLogo_Dynamic"),
            ],
        };
        FrontierAccountSnapshot snapshot = original with { CurrentShip = ship, Ships = [ship] };
        using var viewModel = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );

        await viewModel.OpenAsync();

        FrontierShipModuleRowViewModel module = Assert.Single(viewModel.CurrentShipModules);
        Assert.Equal("Thrusters", module.Name);
        Assert.Equal("2E", module.ClassRating);
        Assert.Equal("Core Internal", module.Group);
        Assert.True(module.HasEngineering);
        FrontierShipModuleGroupViewModel moduleGroup = Assert.Single(viewModel.CurrentShipModuleGroups);
        Assert.True(moduleGroup.IsExpanded);
        moduleGroup.ToggleCommand.Execute(null);
        Assert.False(moduleGroup.IsExpanded);
        viewModel.UpdateLocalInventory(null, null, isSuppressed: false);
        Assert.Same(moduleGroup, Assert.Single(viewModel.CurrentShipModuleGroups));
        Assert.False(moduleGroup.IsExpanded);
        Assert.Equal(2, viewModel.CurrentShipLivery.Count);
        Assert.All(viewModel.CurrentShipLivery, item => Assert.DoesNotContain("_", item.Name));
        Assert.Equal("Squadron Logo", viewModel.CurrentShipLivery.Single(item => item.Category == "Decal").Name);
        Assert.Equal("6%", viewModel.CurrentShipPaintwork);
        Assert.DoesNotContain(viewModel.CurrentShipConditionRows, item => item.Label == "Paintwork");
    }

    [Fact]
    public async Task OpeningStaleLinkedProfileRefreshesOnlyOncePerViewSession()
    {
        FrontierAccountSnapshot stale = CreateSnapshot(DateTimeOffset.UtcNow.AddHours(-1));
        FrontierAccountSnapshot refreshed = CreateSnapshot(DateTimeOffset.UtcNow);
        var account = new StubAccountService(new FrontierAccountState(true, stale, stale.FetchedAt), refreshed);
        using var viewModel = new CommanderProfileViewModel(account);

        await viewModel.OpenAsync();
        await viewModel.OpenAsync();

        Assert.Equal(1, account.RefreshCount);
        Assert.Equal(refreshed.FetchedAt, viewModel.Snapshot!.FetchedAt);
    }

    [Fact]
    public async Task ManualProfileRefreshForcesFreshCarrierData()
    {
        FrontierAccountSnapshot cached = CreateSnapshot(DateTimeOffset.UtcNow);
        FrontierAccountSnapshot refreshed = CreateSnapshot(cached.FetchedAt.AddMinutes(1));
        var account = new StubAccountService(new FrontierAccountState(true, cached, cached.FetchedAt), refreshed);
        var pending = new TaskCompletionSource<FrontierAccountSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        account.PendingRefresh = pending.Task;
        using var viewModel = new CommanderProfileViewModel(account);
        await viewModel.OpenAsync();

        viewModel.RefreshCommand.Execute(null);
        Assert.True(SpinWait.SpinUntil(() => account.RefreshCount == 1, TimeSpan.FromSeconds(3)));
        Assert.True(account.LastForceCarrierRefresh);

        pending.SetResult(refreshed);
        Assert.True(SpinWait.SpinUntil(() => !viewModel.IsBusy, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task CommanderCardNavigationSelectsProfileOutsideCategoryList()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-navigation-{Guid.NewGuid():N}");
        try
        {
            var profile = new CommanderProfileViewModel(
                new StubAccountService(new FrontierAccountState(false, null, null))
            );
            using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "journals"),
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "profile"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithFrontierProfile(profile)
            );

            await main.ShowProfileAsync();

            Assert.True(main.IsProfileSelected);
            Assert.Null(main.SelectedNavigation);
            Assert.False(main.IsOverviewSelected);

            main.SelectedNavigation = main.NavigationItems.Single(item => item.Key == "exploration");

            Assert.False(main.IsProfileSelected);
            Assert.True(main.IsExplorationSelected);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LinkedCarrierCargoUpdatesOnlyTheMatchingCommanderAndCallsign()
    {
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UtcNow);
        using var profile = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await profile.OpenAsync();
        var carrier = new SrvSurvey.Core.Colonization.ColonizationFleetCarrier
        {
            Name = snapshot.Carrier!.Callsign,
            Cargo = new() { ["platinum"] = 42 },
        };
        profile.UpdateLinkedFleetCarriers("Someone else", [carrier]);
        Assert.DoesNotContain(profile.CarrierCargo, c => c.Name == "platinum");
        profile.UpdateLinkedFleetCarriers(snapshot.CommanderName, [carrier with { Name = "OTHER" }]);
        Assert.DoesNotContain(profile.CarrierCargo, c => c.Name == "platinum");
        profile.UpdateLinkedFleetCarriers(snapshot.CommanderName, [carrier]);
        Assert.Equal("42", Assert.Single(profile.CarrierCargo).Quantity);
        profile.UpdateLinkedFleetCarriers(
            snapshot.CommanderName,
            [carrier with { Cargo = new() { ["platinum"] = 47 } }]
        );
        Assert.Equal("47", Assert.Single(profile.CarrierCargo).Quantity);
        Assert.Contains("RavenColonial", profile.CarrierCargoSource);
        Assert.Equal(snapshot.Carrier.CapacityFree, profile.Carrier!.CapacityFree);
        profile.UpdateLinkedFleetCarriers(null, []);
        Assert.DoesNotContain(profile.CarrierCargo, c => c.Name == "platinum");
    }

    [Fact]
    public async Task SquadronWorkspaceUsesLinkedCargoWhenCallsignMatches()
    {
        FrontierCarrierSnapshot squadron = CreateSnapshot(DateTimeOffset.UtcNow).Carrier! with
        {
            Callsign = "SQD-001",
            Cargo = [new FrontierInventorySnapshot("Cargo", "Tritium", 1, 0)],
        };
        FrontierAccountSnapshot snapshot = CreateSnapshot(DateTimeOffset.UtcNow) with
        {
            SquadronCarrier = squadron,
            SquadronCarrierFetchedAt = DateTimeOffset.UtcNow,
        };
        using var profile = new CommanderProfileViewModel(
            new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt))
        );
        await profile.OpenAsync();
        profile.SetCarrierWorkspaceKind(CarrierWorkspaceKind.Squadron);
        Assert.Contains("Frontier squadron", profile.CarrierCargoSource);

        profile.UpdateLinkedFleetCarriers(
            snapshot.CommanderName,
            [
                new SrvSurvey.Core.Colonization.ColonizationFleetCarrier
                {
                    MarketId = 42,
                    Name = "SQD-001",
                    Cargo = new() { ["steel"] = 85 },
                },
            ]
        );

        Assert.Equal("85", Assert.Single(profile.CarrierCargo).Quantity);
        Assert.Equal("steel", Assert.Single(profile.CarrierCargo).Name);
        Assert.Contains("Linked squadron cargo", profile.CarrierCargoSource);
    }

    [Fact]
    public async Task SlowFrontierRefreshDoesNotBlockLocalJournalStartup()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-carrier-startup-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-09-06T120000.01.log"),
                """{"timestamp":"2026-09-06T12:00:00Z","event":"LoadGame","Commander":"Fenris","FID":"F123","Odyssey":true}"""
                    + "\n"
            );
            FrontierAccountSnapshot stale = CreateSnapshot(DateTimeOffset.UtcNow.AddHours(-1));
            FrontierAccountSnapshot refreshed = CreateSnapshot(DateTimeOffset.UtcNow);
            var account = new StubAccountService(new FrontierAccountState(true, stale, stale.FetchedAt), refreshed);
            var pending = new TaskCompletionSource<FrontierAccountSnapshot>();
            account.PendingRefresh = pending.Task;
            var profile = new CommanderProfileViewModel(account);
            using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "profile"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithFrontierProfile(profile)
            );
            await main.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("F123", main.FrontierId);
            Assert.True(profile.IsBusy);
            Assert.Equal(1, account.RefreshCount);
            pending.SetResult(refreshed);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Verifies startup loads linked carrier data without opening the card or repeating a completed refresh.</summary>
    [Fact]
    public async Task StartupLoadsLinkedCarrierWithoutOpeningCommanderCardAndDoesNotRepeatRefresh()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-carrier-startup-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-09-06T120000.01.log"),
                """{"timestamp":"2026-09-06T12:00:00Z","event":"LoadGame","Commander":"Fenris","FID":"F123","Odyssey":true}"""
                    + "\n"
            );
            FrontierAccountSnapshot stale = CreateSnapshot(DateTimeOffset.UtcNow.AddHours(-1));
            FrontierAccountSnapshot refreshed = CreateSnapshot(DateTimeOffset.UtcNow);
            var account = new StubAccountService(new FrontierAccountState(true, stale, stale.FetchedAt), refreshed);
            var profile = new CommanderProfileViewModel(account);
            using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "profile"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithFrontierProfile(profile)
            );
            await main.RefreshAsync();
            Assert.False(main.IsProfileSelected);
            Assert.NotNull(profile.Carrier);
            Assert.Equal(refreshed.FetchedAt, profile.Snapshot!.FetchedAt);
            await main.RefreshAsync();
            Assert.Equal(1, account.RefreshCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Verifies the production journal projection supplies reputation and Powerplay status without carrier data.</summary>
    [Fact]
    public async Task MainJournalRefreshSuppliesReputationWhenCarrierIsAbsent()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-reputation-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-29T120000.01.log"),
                """
                {"timestamp":"2026-07-29T12:00:00Z","event":"Commander","Name":"Fenris","FID":"F123"}
                {"timestamp":"2026-07-29T12:00:01Z","event":"LoadGame","Commander":"Fenris","Odyssey":true}
                {"timestamp":"2026-07-29T12:05:00Z","event":"Reputation","Empire":25.5,"Federation":91,"Independent":100,"Alliance":-12}
                {"timestamp":"2026-07-29T12:05:01Z","event":"Powerplay","Power":"A. Lavigny-Duval","Rank":160,"Merits":1260198}

                """
            );
            var fetchedAt = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            FrontierAccountSnapshot snapshot = CreateSnapshot(fetchedAt) with
            {
                Carrier = null,
                CommanderReputation = [],
                CommanderReputationFetchedAt = null,
            };
            var account = new StubAccountService(new FrontierAccountState(true, snapshot, snapshot.FetchedAt));
            var profile = new CommanderProfileViewModel(account);
            await profile.OpenAsync();
            using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "profile"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithFrontierProfile(profile)
            );

            await main.ShowProfileAsync();
            await main.RefreshAsync();

            Assert.Equal("F123", account.ActiveFrontierId);
            Assert.Null(profile.Carrier);
            Assert.Equal(3, profile.CommanderReputation.Count);
            Assert.Equal("91%", profile.CommanderReputation.Single(item => item.Faction == "Federation").Score);
            FrontierRankCardViewModel powerplay = profile.Ranks.Single(rank => rank.Category == "Powerplay");
            Assert.Equal("A. Lavigny-Duval", powerplay.Name);
            Assert.Contains("Rank 160", powerplay.Detail);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>Verifies the production journal projection updates and clears the displayed carrier jump as events arrive.</summary>
    [Fact]
    public async Task MainJournalRefreshUpdatesAndClearsCurrentCarrierJumpImmediately()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-carrier-jump-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-09-12T150000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-09-12T15:00:00Z","event":"Commander","Name":"Fenris","FID":"F123"}
                {"timestamp":"2026-09-12T15:00:01Z","event":"LoadGame","Commander":"Fenris","FID":"F123","Odyssey":true}
                {"timestamp":"2026-09-12T15:57:43Z","event":"CarrierJumpRequest","CarrierID":3710879232,"SystemName":"Honoto","Body":"Honoto","DepartureTime":"2026-09-12T16:14:10Z"}

                """
            );
            var fetchedAt = DateTimeOffset.Parse(
                "2026-09-12T15:50:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            FrontierAccountSnapshot cached = CreateSnapshot(fetchedAt) with
            {
                Carrier = CreateSnapshot(fetchedAt).Carrier! with { CurrentJump = string.Empty },
                CarrierFetchedAt = fetchedAt,
            };
            var profile = new CommanderProfileViewModel(
                new StubAccountService(new FrontierAccountState(true, cached, cached.FetchedAt))
            );
            await profile.OpenAsync();
            using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "profile"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithFrontierProfile(profile)
            );

            await main.RefreshAsync();
            Assert.Equal("Honoto", profile.CarrierOperations.Single(row => row.Label == "Current jump").Value);

            await File.AppendAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-09-12T15:58:15Z","event":"CarrierJumpCancelled","CarrierID":3710879232}

                """
            );
            await main.RefreshAsync();

            Assert.Equal("None plotted", profile.CarrierOperations.Single(row => row.Label == "Current jump").Value);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    internal static FrontierAccountSnapshot CreateSnapshot(DateTimeOffset fetchedAt)
    {
        var ship = new FrontierShipSnapshot(
            7,
            "Cobra Mk III",
            "Surveyor",
            "SRV-07",
            "Sol",
            "Galileo",
            250_000,
            true,
            100,
            100
        );
        var carrier = new FrontierCarrierSnapshot(
            "RAV-001",
            "Raven's Rest",
            "Colonia",
            "Normal Operation",
            "All",
            5_000_000,
            100_000,
            200_000,
            300_000,
            400_000,
            500_000,
            900,
            1000,
            24000,
            [new FrontierCapacitySnapshot("Cargo Not For Sale", 1000)],
            [new FrontierInventorySnapshot("Cargo", "Tritium", 10, 500_000)],
            [],
            [],
            [new FrontierMarketOrderSnapshot("Commodity", "Gold", 10, 5, 1000, false)],
            ["Refuel"]
        );
        return new FrontierAccountSnapshot(
            "Fenris",
            1000,
            0,
            true,
            true,
            "Sol",
            "Galileo",
            ship,
            [new FrontierRankSnapshot("explore", "Exploration", 8, "Elite")],
            [ship],
            ["Horizons"],
            carrier,
            fetchedAt,
            LastSystemDetails: new FrontierLocationSnapshot(1, 2, "Sol", "Federation", "Pilots Federation", []),
            LastStationDetails: new FrontierLocationSnapshot(
                3,
                2,
                "Galileo",
                "Federation",
                "Pilots Federation",
                ["Shipyard", "Market"]
            ),
            Market: new FrontierMarketSnapshot(
                3,
                "Galileo",
                "Starport",
                [],
                [],
                [],
                [],
                [],
                [new FrontierCommoditySnapshot(4, "Metals", "Gold", "Legal", 100, 90, 95, 2, 3, 50, 200, [])],
                fetchedAt
            ),
            Shipyard: new FrontierShipyardSnapshot(
                3,
                "Galileo",
                "Starport",
                [],
                [],
                [],
                [],
                [],
                [new FrontierOutfittingModuleSnapshot(4, "Utility", "Heat Sink Launcher", 3_500, string.Empty, 7)],
                [new FrontierShipForSaleSnapshot(5, "Sidewinder", 32_000, string.Empty, -1)],
                fetchedAt
            ),
            CommunityGoals:
            [
                new FrontierCommunityGoalSnapshot(
                    6,
                    "Deliver medicines",
                    "Support the relief effort.",
                    "Deliver Basic Medicines",
                    "Global reward",
                    "Sol",
                    "Galileo",
                    fetchedAt.AddDays(2),
                    false,
                    5_000,
                    10_000,
                    250,
                    40,
                    "Tier 2",
                    25,
                    1_500_000,
                    10,
                    false,
                    DataPoints: [],
                    ActivityType: "tradelist",
                    HasPlayerContributionData: true,
                    HasContributorData: true
                ),
            ],
            CommanderReputation: [new FrontierReputationSnapshot("Federation", 100)],
            CommanderReputationFetchedAt: fetchedAt
        );
    }

    internal static JournalEventEnvelope ParseJournalEvent(string json)
    {
        Assert.True(
            JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? journalEvent, out string? error),
            error
        );
        return Assert.IsType<JournalEventEnvelope>(journalEvent);
    }

    internal sealed class StubAccountService : IFrontierAccountService
    {
        private FrontierAccountState state;
        private readonly FrontierAccountSnapshot? refreshed;
        private readonly Dictionary<string, FrontierAccountState> commanderStates = new(
            StringComparer.OrdinalIgnoreCase
        );

        public StubAccountService(FrontierAccountState state, FrontierAccountSnapshot? refreshed = null)
        {
            this.state = state;
            this.refreshed = refreshed;
        }

        public int RefreshCount { get; private set; }
        public bool LastForceCarrierRefresh { get; private set; }
        public Task<FrontierAccountSnapshot>? PendingRefresh { get; set; }
        public Action<CancellationToken>? StateRequested { get; set; }
        public Func<CancellationToken, IReadOnlyList<FrontierLinkedCommander>>? LinkedCommandersRequested { get; set; }

        public event EventHandler? AuthorizationCallbackReceived;

        public string? ActiveFrontierId { get; private set; }

        public string? ActiveCommanderName { get; private set; }

        public void SetActiveCommander(string? frontierId, string? commanderName)
        {
            ActiveFrontierId = frontierId;
            ActiveCommanderName = commanderName;
        }

        public void SetState(FrontierAccountState value)
        {
            state = value;
        }

        public void SetStateForCommander(string frontierId, FrontierAccountState value)
        {
            commanderStates[frontierId] = value;
        }

        public Task<IReadOnlyList<FrontierLinkedCommander>> GetLinkedCommandersAsync(
            CancellationToken cancellationToken = default
        )
        {
            if (LinkedCommandersRequested is not null)
            {
                return Task.FromResult(LinkedCommandersRequested(cancellationToken));
            }

            IReadOnlyList<FrontierLinkedCommander> linked = commanderStates
                .Where(pair => pair.Value.IsLinked)
                .Select(pair => new FrontierLinkedCommander(pair.Key, pair.Value.Snapshot?.CommanderName ?? pair.Key))
                .ToArray();
            return Task.FromResult(linked);
        }

        public Task<FrontierAccountState> GetStateAsync(CancellationToken cancellationToken = default)
        {
            StateRequested?.Invoke(cancellationToken);
            return Task.FromResult(
                ActiveFrontierId is not null
                && commanderStates.TryGetValue(ActiveFrontierId, out FrontierAccountState? scoped)
                    ? scoped
                    : state
            );
        }

        public Task<FrontierAccountSnapshot> ConnectAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task CancelConnectionAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<FrontierAccountSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
        {
            return RefreshAsync(forceCarrierRefresh: false, cancellationToken);
        }

        public Task<FrontierAccountSnapshot> RefreshAsync(
            bool forceCarrierRefresh,
            CancellationToken cancellationToken = default
        )
        {
            LastForceCarrierRefresh = forceCarrierRefresh;
            RefreshCount++;
            if (PendingRefresh is not null)
            {
                return PendingRefresh.WaitAsync(cancellationToken);
            }

            return Task.FromResult(
                refreshed ?? state.Snapshot ?? throw new InvalidOperationException("No snapshot configured.")
            );
        }

        public Task UnlinkAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public void Dispose() { }

        public void RaiseAuthorizationCallbackReceived()
        {
            AuthorizationCallbackReceived?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class StubCommunityGoalHistoryReader(CommunityGoalJournalHistoryReadResult result)
        : ICommunityGoalJournalHistoryReader
    {
        public string? RequestedFrontierId { get; private set; }

        public Task<CommunityGoalJournalHistoryReadResult> ReadAsync(
            string frontierId,
            CancellationToken cancellationToken = default
        )
        {
            RequestedFrontierId = frontierId;
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task ProjectedModulesResolveTheirOwnLegacyMetadata()
    {
        DateTimeOffset at = DateTimeOffset.UnixEpoch;
        FrontierAccountSnapshot baseline = CreateSnapshot(at);
        FrontierShipSnapshot old = baseline.CurrentShip! with
        {
            DataPoints = [new("ship.modules.mainengines.module.name", "int_engine_size2_class1")],
        };
        FrontierShipSnapshot stored = old with
        {
            Id = 8,
            Type = "Python",
            Modules = [new("Main Engines", 1, "Legacy thrusters", "", 1, false, 100, true, 1, "", "", null, [])],
            DataPoints = [new("ship.modules.mainengines.module.name", "int_engine_size5_class5")],
        };
        FrontierAccountSnapshot cached = baseline with { CurrentShip = old, Ships = [old, stored] };
        using var model = new CommanderProfileViewModel(new StubAccountService(new(true, cached, at)), () => at);
        await model.SetCommanderContextAsync("F123", "Fenris", true);
        model.UpdateJournalState("F123", [ReconciliationEvents(1)[3]]);
        Assert.Equal("5A", Assert.Single(model.CurrentShipModules).ClassRating);
    }

    [Fact]
    public async Task TimestamplessCarrierEventsCannotSupersedeObservedJumps()
    {
        DateTimeOffset at = DateTimeOffset.UnixEpoch;
        FrontierAccountSnapshot cached = CreateSnapshot(at) with { CarrierFetchedAt = at };
        using var model = new CommanderProfileViewModel(
            new StubAccountService(new(true, cached, at)),
            () => at.AddDays(1)
        );
        await model.OpenAsync();
        model.UpdateJournalCarrierJump("Fenris", [ReconciliationEvents(1)[2]]);
        model.UpdateJournalCarrierJump(
            "Fenris",
            [ParseJournalEvent("""{"event":"CarrierJumpRequest","CarrierID":111,"SystemName":"Unobserved"}""")]
        );
        Assert.Equal("Achenar", model.CarrierOperations.Single(row => row.Label == "Current jump").Value);
        model.UpdateJournalCarrierJump(
            "Fenris",
            [
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:00:02Z","event":"CarrierJumpCancelled","CarrierID":111}"""
                ),
            ]
        );
        Assert.Equal("None plotted", model.CarrierOperations.Single(row => row.Label == "Current jump").Value);
    }

    [Fact]
    public async Task UnknownJournalShipIdHasOnePendingFleetRowUntilCapiIdentifiesIt()
    {
        DateTimeOffset at = DateTimeOffset.UnixEpoch;
        FrontierAccountSnapshot cached = CreateSnapshot(at);
        FrontierShipSnapshot known = cached.CurrentShip! with { Id = 8, Type = "Anaconda", Name = "New Anaconda" };
        FrontierAccountSnapshot fresh = cached with
        {
            FetchedAt = at.AddSeconds(2),
            CurrentShip = known,
            Ships = [cached.CurrentShip, known],
        };
        using var model = new CommanderProfileViewModel(new StubAccountService(new(true, cached, at), fresh), () => at);
        await model.SetCommanderContextAsync("F123", "Fenris", true);
        model.UpdateJournalState(
            "F123",
            [ParseJournalEvent("""{"timestamp":"1970-01-01T00:00:01Z","event":"ShipyardBuy","ShipType":"anaconda"}""")]
        );
        Assert.Null(model.CurrentShip!.Id);
        Assert.Equal("Anaconda", Assert.Single(model.Ships, row => row.Status == "CURRENT").Name);
        Assert.Equal("2 ships", model.FleetCount);
        await model.RefreshAsync();
        Assert.Equal(8, model.CurrentShip.Id);
        Assert.Equal("New Anaconda", Assert.Single(model.Ships, row => row.Status == "CURRENT").Name);
        Assert.Equal("2 ships", model.FleetCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewRegressionUncachedCommanderCannotKeepThePreviousJournalShip(bool linked)
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        FrontierAccountSnapshot cached = CreateSnapshot(start);
        var account = new StubAccountService(new(true, cached, start));
        account.SetStateForCommander("F123", new(true, cached, start));
        account.SetStateForCommander("F456", new(linked, null, null));
        account.PendingRefresh = Task.FromException<FrontierAccountSnapshot>(new HttpRequestException("Offline"));
        using var model = new CommanderProfileViewModel(account, () => start);
        await model.SetCommanderContextAsync("F123", "Fenris", true);
        model.UpdateJournalState(
            "F123",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"1970-01-01T00:00:01Z","event":"Loadout","Ship":"python","ShipID":8,"Modules":[{"Slot":"MainEngines","Item":"int_engine_size5_class5"}]}
                    """
                ),
            ]
        );
        Assert.Single(model.CurrentShipModules);
        await model.SelectCommanderAsync(FrontierCommanderSelectionOption.Available("F456", "Second"));
        Assert.Null(model.Snapshot);
        Assert.False(model.IsViewingJournalCommander);
        Assert.Null(model.CurrentShip);
        Assert.Empty(model.CurrentShipModules);
        Assert.Empty(model.CurrentShipModuleGroups);
        Assert.Equal("—", model.CurrentShipDescription);
        await model.SelectCommanderAsync(model.CommanderSelectionOptions.Single(option => option.IsAutomatic));
        Assert.Equal(8, model.CurrentShip!.Id);
        Assert.Single(model.CurrentShipModules);
    }

    [Fact]
    public async Task ReviewRegressionDetectedCommanderChangeInvalidatesAManuallySelectedShipsRows()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        FrontierAccountSnapshot cached = CreateSnapshot(start);
        var account = new StubAccountService(new(true, cached, start));
        account.SetStateForCommander("F123", new(true, cached, start));
        using var model = new CommanderProfileViewModel(account, () => start);
        await model.SetCommanderContextAsync("F123", "Fenris", true);
        model.UpdateJournalState(
            "F123",
            [
                ParseJournalEvent(
                    """
                    {"timestamp":"1970-01-01T00:00:01Z","event":"Loadout","Ship":"python","ShipID":8,"Modules":[{"Slot":"MainEngines","Item":"int_engine_size5_class5"}]}
                    """
                ),
            ]
        );
        Assert.Single(model.CurrentShipModules);
        Assert.Equal("Python", Assert.Single(model.Ships, ship => ship.Status == "CURRENT").Name);
        await model.SelectCommanderAsync(FrontierCommanderSelectionOption.Available("F123", "Fenris"));
        await model.SetCommanderContextAsync("F456", "Second", false);
        Assert.False(model.IsViewingJournalCommander);
        Assert.Equal(7, model.CurrentShip!.Id);
        Assert.Empty(model.CurrentShipModules);
        Assert.Empty(model.CurrentShipModuleGroups);
        Assert.Equal("Surveyor", Assert.Single(model.Ships, ship => ship.Status == "CURRENT").Name);
    }

    [Fact]
    public async Task ReviewRegressionSameCommanderRestartCanResumeTheOwnShipAfterCrew()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        FrontierAccountSnapshot cached = CreateSnapshot(start);
        using var model = new CommanderProfileViewModel(new StubAccountService(new(true, cached, start)), () => start);
        await model.SetCommanderContextAsync("F123", "Fenris", true);
        model.UpdateJournalState(
            "F123",
            [
                ReconciliationEvents(1)[3],
                ParseJournalEvent("""{"timestamp":"1970-01-01T00:00:02Z","event":"JoinACrew"}"""),
            ]
        );
        model.UpdateJournalState(
            "F123",
            [
                ParseJournalEvent("""{"timestamp":"1970-01-01T00:00:03Z","event":"Fileheader"}"""),
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:00:04Z","event":"Commander","Name":"Fenris","FID":"F123"}"""
                ),
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:00:05Z","event":"LoadGame","Commander":"Fenris","FID":"F123","Ship":"python","ShipID":7}"""
                ),
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:00:06Z","event":"Loadout","Ship":"python","ShipID":7,"ShipName":"Returned ship","Modules":[{"Slot":"MainEngines","Item":"int_engine_size5_class5"}]}"""
                ),
            ],
            "Fenris"
        );
        Assert.Equal(7, model.CurrentShip!.Id);
        Assert.Contains("Returned ship", model.CurrentShipDescription);
        Assert.Single(model.CurrentShipModules);
    }

    internal static readonly string[] CommanderFactionDisplayOrder = ["Federation", "Empire", "Alliance"];
    private static readonly string[] NavalFactions = ["Federation", "Empire"];
    private static readonly string[] NavalRankNames = ["Rear Admiral", "Duke"];

    [Fact]
    public async Task JournalRefreshDeliversRankProgressAndPromotionsToTheCommanderCards()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-rank-refresh-{Guid.NewGuid():N}");
        string journals = Path.Combine(root, "journals");
        Directory.CreateDirectory(journals);
        string journal = Path.Combine(journals, "Journal.2026-11-08T000000.01.log");
        FrontierAccountSnapshot snapshot = RankProgressSnapshot();
        using var profile = new CommanderProfileViewModel(
            new StubAccountService(new(true, snapshot, snapshot.FetchedAt))
        );
        try
        {
            await File.WriteAllTextAsync(
                journal,
                """
                {"timestamp":"2026-11-08T00:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-11-08T00:00:01Z","event":"Commander","FID":"F123","Name":"Fenris"}
                {"timestamp":"2026-11-08T00:00:02Z","event":"LoadGame","Commander":"Fenris","FID":"F123","Ship":"federation_corvette","Odyssey":true}
                {"timestamp":"2026-11-08T00:00:03Z","event":"Rank","Combat":6}
                {"timestamp":"2026-11-08T00:00:04Z","event":"Progress","Combat":10.5}
                """ + "\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            )
            {
                SettingsFrontierId = "F123",
            };
            await profile.SetCommanderContextAsync("F123", "Fenris", false);
            await profile.OpenAsync();
            await using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithFrontierProfile(profile)
            );
            await main.RefreshAsync();
            Assert.Equal(10.5, profile.Ranks.Single(rank => rank.Category == "Combat").ProgressValue);
            await File.AppendAllTextAsync(
                journal,
                """{"timestamp":"2026-11-08T00:00:05Z","event":"Progress","Combat":35.5}""" + "\n"
            );
            await main.RefreshAsync();
            Assert.Equal(35.5, profile.Ranks.Single(rank => rank.Category == "Combat").ProgressValue);
            await File.AppendAllTextAsync(
                journal,
                """{"timestamp":"2026-11-08T00:00:06Z","event":"Promotion","Combat":7}""" + "\n"
            );
            await main.RefreshAsync();
            FrontierRankCardViewModel promoted = profile.Ranks.Single(rank => rank.Category == "Combat");
            Assert.Equal("Deadly", promoted.Name);
            Assert.Equal("Progress unavailable", promoted.ProgressText);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task NavalRanksRemainAvailableWithoutOptionalReputation()
    {
        using var culture = new RankProgressCultureScope();
        FrontierAccountSnapshot snapshot = RankProgressSnapshot() with { CommanderReputation = [], Carrier = null };
        using var model = new CommanderProfileViewModel(
            new StubAccountService(new(true, snapshot, snapshot.FetchedAt))
        );
        await model.SetCommanderContextAsync("F123", "Fenris", false);
        await model.OpenAsync();

        Assert.Equal(NavalFactions, model.CommanderReputation.Select(row => row.Faction));
        Assert.Equal(NavalRankNames, model.CommanderReputation.Select(row => row.NavalRank!.Name));
        Assert.All(model.CommanderReputation, row => Assert.Equal("Unavailable", row.Score));
    }

    [Fact]
    public async Task AttributedJournalRanksFillCategoriesMissingFromCapi()
    {
        FrontierAccountSnapshot snapshot = RankProgressSnapshot() with
        {
            Ranks = [new("combat", "Combat", 6, "Dangerous")],
        };
        using var model = new CommanderProfileViewModel(
            new StubAccountService(new(true, snapshot, snapshot.FetchedAt))
        );
        await model.SetCommanderContextAsync("F123", "Fenris", false);
        await model.OpenAsync();
        model.UpdateJournalState(
            "F123",
            [
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:01:00Z","event":"Rank","Soldier":2,"Exobiologist":7}"""
                ),
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:02:00Z","event":"Progress","Soldier":12.5,"Exobiologist":25}"""
                ),
            ]
        );

        Assert.Equal("Rookie", model.PilotRanks.Single(row => row.Category == "Mercenary").Name);
        Assert.Equal(12.5, model.PilotRanks.Single(row => row.Category == "Mercenary").ProgressValue);
        Assert.Equal("Geneticist", model.PilotRanks.Single(row => row.Category == "Exobiology").Name);
        Assert.Equal(25, model.PilotRanks.Single(row => row.Category == "Exobiology").ProgressValue);
    }

    [Fact]
    public async Task RankProgressCannotLeakAcrossCommanderBoundaries()
    {
        using var culture = new RankProgressCultureScope();
        FrontierAccountSnapshot snapshot = RankProgressSnapshot();
        using var model = new CommanderProfileViewModel(
            new StubAccountService(new(true, snapshot, snapshot.FetchedAt))
        );
        await model.SetCommanderContextAsync("F123", "Fenris", false);
        await model.OpenAsync();
        SupplyRankProgress(model);
        model.UpdateJournalState(
            "F123",
            [
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:04:00Z","event":"Commander","FID":"F456","Name":"Other"}"""
                ),
                ParseJournalEvent("""{"timestamp":"1970-01-01T00:05:00Z","event":"Progress","Combat":99}"""),
            ]
        );
        Assert.Equal(37.625, model.Ranks.Single(rank => rank.Category == "Combat").ProgressValue);
        await model.SetCommanderContextAsync("F456", "Other", false);
        await model.SetCommanderContextAsync("F123", "Fenris", false);
        await model.OpenAsync();
        Assert.Equal("Progress unavailable", model.Ranks.Single(rank => rank.Category == "Combat").ProgressText);
        model.UpdateJournalState(
            "F123",
            [
                ParseJournalEvent("""{"timestamp":"1970-01-01T00:06:00Z","event":"Rank","Combat":6}"""),
                ParseJournalEvent("""{"timestamp":"1970-01-01T00:07:00Z","event":"Progress","Combat":10.5}"""),
            ]
        );
        Assert.Equal("10.5%", model.Ranks.Single(rank => rank.Category == "Combat").ProgressText);
        model.UpdateJournalState(
            "F123",
            [ParseJournalEvent("""{"timestamp":"1970-01-01T00:08:00Z","event":"Promotion","Combat":7}""")]
        );
        FrontierRankCardViewModel promoted = model.Ranks.Single(rank => rank.Category == "Combat");
        Assert.Equal("Deadly", promoted.Name);
        Assert.Equal("Progress unavailable", promoted.ProgressText);
    }

    internal static FrontierAccountSnapshot RankProgressSnapshot() =>
        CreateSnapshot(DateTimeOffset.UnixEpoch) with
        {
            Ranks =
            [
                new("combat", "Combat", 6, "Dangerous"),
                new("trade", "Trade", 13, "Elite V"),
                new("explore", "Exploration", 8, "Elite"),
                new("soldier", "Mercenary", 2, "Rookie"),
                new("exobiologist", "Exobiology", 7, "Geneticist"),
                new("cqc", "CQC", 0, "Helpless"),
                new("federation", "Federation", 12, "Rear Admiral"),
                new("empire", "Empire", 12, "Duke"),
            ],
            Powerplay = new("A. Lavigny-Duval", 161, 1_263_182, DateTimeOffset.UnixEpoch),
            CommanderReputation =
            [
                new("Alliance", 75),
                new("Independent", -1),
                new("Other", 10),
                new("Empire", 75),
                new("Federation", 74),
            ],
        };

    internal static void SupplyRankProgress(CommanderProfileViewModel model) =>
        model.UpdateJournalState(
            "F123",
            [
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:01:00Z","event":"Rank","Combat":6,"Trade":13,"Explore":8,"Soldier":2,"Exobiologist":7,"Federation":12,"Empire":12}"""
                ),
                ParseJournalEvent(
                    """{"timestamp":"1970-01-01T00:02:00Z","event":"Progress","Combat":37.625,"Trade":0,"Explore":4.35,"Soldier":12.5,"Exobiologist":0,"Federation":37,"Empire":82}"""
                ),
            ]
        );

    internal sealed class RankProgressCultureScope : IDisposable
    {
        private readonly CultureInfo previous = CultureInfo.CurrentCulture;

        public RankProgressCultureScope()
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
