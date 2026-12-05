using SrvSurvey.Core.Combat;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class CombatViewModelTests : IDisposable
{
    [Theory]
    [InlineData(6, "0/6", false)]
    [InlineData(3, "3/6", false)]
    [InlineData(0, "6/6", true)]
    public void MassacreRowsShowCompletedKillsOutOfRequiredTotal(int remaining, string text, bool complete)
    {
        var row = new MassacreMissionViewModel(new(123, "Giver", "Enemy", null, 6, remaining));
        Assert.Equal(text, row.ProgressText);
        Assert.Equal(complete, row.IsComplete);
    }

    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-combat-vm-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public async Task FootCombatMatchesLegacyWarAltitudeAndVehicleGates()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowFootCombat = true;

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:00:00Z","event":"ApproachSettlement","Name":"Test Base","StationFaction":{"FactionState":"War"}}
                    """
                ),
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:01:00Z","event":"FactionKillBond","Reward":17361}
                    """
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InSrv, Altitude = 50 },
            processHistoricalProgress: true
        );

        Assert.True(viewModel.ShouldShowFootCombat);
        Assert.Equal("Test Base", viewModel.SettlementName);
        Assert.Equal("TEST BASE", viewModel.SettlementHeader);
        Assert.Equal(1, viewModel.FootCombatKills);
        Assert.Equal("17,361 CR", viewModel.FootCombatBonds);

        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.InSrv,
                GuiFocus = GuiFocus.InternalPanel,
                Altitude = 50,
            },
            processHistoricalProgress: true
        );
        Assert.False(viewModel.ShouldShowFootCombat);

        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus { Flags = StatusFlags.InSrv, Altitude = 100 },
            processHistoricalProgress: true
        );
        Assert.False(viewModel.ShouldShowFootCombat);

        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus { Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet, Altitude = 50 },
            processHistoricalProgress: true
        );
        Assert.True(viewModel.ShouldShowFootCombat);
        Assert.Equal(0, viewModel.FootCombatKills);

        await viewModel.ApplyUpdateAsync(
            [Parse("""{"event":"Music","MusicTrack":"SystemMap"}""")],
            null,
            processHistoricalProgress: true
        );
        Assert.False(viewModel.ShouldShowFootCombat);

        await viewModel.ApplyUpdateAsync(
            [Parse("""{"event":"Music","MusicTrack":"Exploration"}""")],
            null,
            processHistoricalProgress: true
        );
        Assert.True(viewModel.ShouldShowFootCombat);
    }

    [Fact]
    public async Task HistoricalBootstrapDoesNotRecountFootOrMissionProgress()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowFootCombat = true;
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "Drew", true, new CombatSnapshot([Mission(123, remaining: 4)]));

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:00:00Z","event":"ApproachSettlement","Name":"Test Base","StationFaction":{"FactionState":"CivilWar"}}
                    """
                ),
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:01:00Z","event":"FactionKillBond","Reward":17361}
                    """
                ),
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:02:00Z","event":"Bounty","VictimFaction":"Enemy"}
                    """
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InSrv, Altitude = 50 },
            processHistoricalProgress: false
        );

        Assert.Equal(0, viewModel.FootCombatKills);
        Assert.Equal(4, Assert.Single(viewModel.MassacreMissions).Remaining);
        Assert.Same(viewModel.MassacreMissions, viewModel.MassacreMissions);
    }

    [Fact]
    public async Task EmptyCombatProfilesRecoverPreviouslyIgnoredMissionsWithoutRecountingSavedProgress()
    {
        CombatViewModel fresh = CreateViewModel();
        fresh.AutoShowMassacreMissions = true;
        fresh.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        JournalEventEnvelope[] history =
        [
            Parse("""{"event":"LoadGame","Ship":"federation_corvette"}"""),
            Parse(
                """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
            ),
            Parse(
                """{"timestamp":"2026-11-08T09:00:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
            ),
        ];
        var status = new EliteStatus { Flags = StatusFlags.InMainShip };
        await fresh.ApplyUpdateAsync(history, status, processHistoricalProgress: false);
        Assert.Equal("1/3", Assert.Single(fresh.MassacreMissions).ProgressText);

        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        CombatViewModel reopened = CreateViewModel();
        reopened.LoadProfile("F123", "Drew", true, saved.Data!.Combat);
        await reopened.ApplyUpdateAsync(history, status, processHistoricalProgress: false);
        Assert.Equal("1/3", Assert.Single(reopened.MassacreMissions).ProgressText);
    }

    [Fact]
    public async Task MixedVehicleReplayCreditsOnlyBondsEarnedInTheShip()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"event":"LoadGame","Ship":"federation_corvette"}"""),
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
                Parse(
                    """{"timestamp":"2026-11-08T09:00:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
                Parse("""{"event":"Disembark","SRV":false}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:01:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
                Parse("""{"event":"Embark","SRV":true}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:02:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
                Parse("""{"event":"DockSRV"}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:03:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
                Parse("""{"event":"Disembark","SRV":false}"""),
            ],
            new EliteStatus { Flags2 = StatusFlags2.OnFoot },
            processHistoricalProgress: true
        );

        Assert.Equal("2/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        await viewModel.ApplyUpdateAsync([], new EliteStatus { Flags = StatusFlags.InMainShip }, true);
        Assert.True(viewModel.ShouldShowMassacreMissions);
        Assert.Equal("2/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
    }

    [Theory]
    [InlineData("ExplorationSuit_Class5")]
    [InlineData("TacticalSuit_Class3")]
    [InlineData("UtilitySuit_Class4")]
    [InlineData("FlightSuit")]
    public async Task SuitLoadReplayKeepsGroundBondsOutOfShipMissions(string suit)
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.AutoShowFootCombat = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        await viewModel.ApplyUpdateAsync(
            [
                Parse($$"""{"event":"LoadGame","Ship":"{{suit}}"}"""),
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
                Parse("""{"event":"ApproachSettlement","Name":"Test Base","StationFaction":{"FactionState":"War"}}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:00:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":17000}"""
                ),
            ],
            new EliteStatus { Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet, Altitude = 50 },
            processHistoricalProgress: true
        );

        Assert.Equal("0/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        Assert.Equal(1, viewModel.FootCombatKills);
        Assert.Equal("17,000 CR", viewModel.FootCombatBonds);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(3, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
    }

    [Fact]
    public async Task KnownNomadLaunchRemainsGroundCombatWhileAConventionalFighterEarnsShipCredit()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.AutoShowFootCombat = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"event":"LoadGame","Ship":"federation_corvette"}"""),
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
                Parse("""{"event":"DockSRV","SRVType":"lander01","ID":44}"""),
                Parse("""{"event":"LaunchFighter","ID":45,"PlayerControlled":true}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:00:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
                Parse("""{"event":"DockFighter","ID":45}"""),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: true
        );
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"event":"LaunchFighter","ID":44,"PlayerControlled":true}"""),
                Parse("""{"event":"ApproachSettlement","Name":"Test Base","StationFaction":{"FactionState":"War"}}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:01:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":17000}"""
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InSrv, Altitude = 50 },
            processHistoricalProgress: true
        );

        Assert.Equal("1/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        Assert.Equal(1, viewModel.FootCombatKills);
        Assert.Equal("17,000 CR", viewModel.FootCombatBonds);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(2, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstNomadLaunchUsesLatestSrvStatusWithoutChangingEarlierFighterCredit(bool retainStatus)
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.AutoShowFootCombat = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        var srvStatus = new EliteStatus
        {
            Flags = StatusFlags.InSrv,
            Altitude = 50,
            Timestamp = new DateTimeOffset(2026, 11, 8, 9, 1, 1, TimeSpan.Zero),
        };
        if (retainStatus)
        {
            await viewModel.ApplyUpdateAsync([], srvStatus, processHistoricalProgress: true);
        }
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"timestamp":"2026-11-08T08:00:00Z","event":"LoadGame","Ship":"federation_corvette"}"""),
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
                Parse(
                    """{"timestamp":"2026-11-08T09:00:00Z","event":"LaunchFighter","ID":45,"PlayerControlled":true}"""
                ),
                Parse(
                    """{"timestamp":"2026-11-08T09:00:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
                Parse("""{"timestamp":"2026-11-08T09:00:20Z","event":"DockFighter","ID":45}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:00:40Z","event":"LaunchFighter","ID":44,"PlayerControlled":true}"""
                ),
                Parse("""{"event":"ApproachSettlement","Name":"Test Base","StationFaction":{"FactionState":"War"}}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:01:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":17000}"""
                ),
            ],
            retainStatus ? null : srvStatus,
            processHistoricalProgress: true
        );

        Assert.Equal("1/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        Assert.Equal(1, viewModel.FootCombatKills);
        Assert.Equal("17,000 CR", viewModel.FootCombatBonds);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(2, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task NomadLaunchAndStatusCanArriveInEitherPollOrderBeforeTheGroundBond(
        bool statusFirst,
        bool timestampAvailable
    )
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.AutoShowFootCombat = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"timestamp":"2026-11-08T08:00:00Z","event":"LoadGame","Ship":"federation_corvette"}"""),
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
                Parse("""{"event":"ApproachSettlement","Name":"Test Base","StationFaction":{"FactionState":"War"}}"""),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: true
        );
        var srvStatus = new EliteStatus
        {
            Flags = StatusFlags.InSrv,
            Altitude = 50,
            Timestamp = timestampAvailable ? new DateTimeOffset(2026, 11, 8, 9, 0, 0, TimeSpan.Zero) : default,
        };
        if (statusFirst)
        {
            await viewModel.ApplyUpdateAsync([], srvStatus, processHistoricalProgress: true);
        }
        await viewModel.ApplyUpdateAsync(
            [Parse("""{"timestamp":"2026-11-08T09:00:01Z","event":"LaunchFighter","ID":44,"PlayerControlled":true}""")],
            null,
            processHistoricalProgress: true
        );
        if (!statusFirst)
        {
            await viewModel.ApplyUpdateAsync([], srvStatus, processHistoricalProgress: true);
        }
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-11-08T09:01:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":17000}"""
                ),
            ],
            null,
            processHistoricalProgress: true
        );

        Assert.Equal("0/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        Assert.Equal(1, viewModel.FootCombatKills);
        Assert.Equal("17,000 CR", viewModel.FootCombatBonds);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(3, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
    }

    [Fact]
    public async Task LaterStatusConfirmationRetainsNomadIdentityForTheNextLaunch()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"event":"LoadGame","Ship":"federation_corvette"}"""),
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
                Parse("""{"event":"LaunchFighter","ID":44,"PlayerControlled":true}"""),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: true
        );
        await viewModel.ApplyUpdateAsync([], new EliteStatus { Flags = StatusFlags.InSrv }, true);
        await viewModel.ApplyUpdateAsync(
            [Parse("""{"event":"DockFighter","ID":44}""")],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            true
        );
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"event":"LaunchFighter","ID":44,"PlayerControlled":true}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:01:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":17000}"""
                ),
            ],
            null,
            processHistoricalProgress: true
        );

        Assert.Equal("0/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(3, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(null)]
    public async Task CachedSrvStatusCannotPoisonAFighterAfterDocking(int? statusMinute)
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"event":"LoadGame","Ship":"federation_corvette"}"""),
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            true
        );
        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.InSrv,
                Timestamp = statusMinute is { } minute
                    ? new DateTimeOffset(2026, 11, 8, 9, minute, 0, TimeSpan.Zero)
                    : default,
            },
            true
        );
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"timestamp":"2026-11-08T09:01:00Z","event":"DockSRV","SRVType":"testbuggy","ID":7}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:02:00Z","event":"LaunchFighter","ID":45,"PlayerControlled":true}"""
                ),
                Parse(
                    """{"timestamp":"2026-11-08T09:03:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
            ],
            null,
            true
        );
        Assert.Equal("1/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus
            {
                Flags = StatusFlags.InFighter,
                Timestamp = new DateTimeOffset(2026, 11, 8, 9, 4, 0, TimeSpan.Zero),
            },
            true
        );
        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"timestamp":"2026-11-08T09:05:00Z","event":"DockFighter","ID":45}"""),
                Parse(
                    """{"timestamp":"2026-11-08T09:06:00Z","event":"LaunchFighter","ID":45,"PlayerControlled":true}"""
                ),
                Parse(
                    """{"timestamp":"2026-11-08T09:07:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
            ],
            new EliteStatus
            {
                Flags = StatusFlags.InFighter,
                Timestamp = new DateTimeOffset(2026, 11, 8, 9, 8, 0, TimeSpan.Zero),
            },
            true
        );
        Assert.Equal("2/3", Assert.Single(viewModel.MassacreMissions).ProgressText);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(1, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
    }

    [Fact]
    public async Task ConflictMassacreAppearsFromBootstrapAndRetainsBondTrackingAfterReload()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        var flightStatus = new EliteStatus { Flags = StatusFlags.InMainShip };
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"event":"MissionAccepted","Faction":"Fire Lotus Coalition","Name":"Mission_Massacre_Conflict_CivilWar","TargetFaction":"Sorbago Mastopolos Mining Inc","KillCount":81,"MissionID":1070754782}"""
                ),
            ],
            flightStatus,
            processHistoricalProgress: false
        );

        Assert.True(viewModel.ShouldShowMassacreMissions);
        Assert.Equal("0/81", Assert.Single(viewModel.MassacreMissions).ProgressText);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        CombatViewModel reopened = CreateViewModel();
        reopened.LoadProfile("F123", "Drew", true, saved.Data!.Combat);
        await reopened.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-11-08T09:10:00Z","event":"FactionKillBond","VictimFaction":"Sorbago Mastopolos Mining Inc","Reward":1000}"""
                ),
            ],
            flightStatus,
            processHistoricalProgress: false
        );
        Assert.Equal("0/81", Assert.Single(reopened.MassacreMissions).ProgressText);
        await reopened.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-11-08T09:10:00Z","event":"FactionKillBond","VictimFaction":"Sorbago Mastopolos Mining Inc","Reward":1000}"""
                ),
            ],
            flightStatus,
            processHistoricalProgress: true
        );

        Assert.True(reopened.ShouldShowMassacreMissions);
        Assert.Equal("1/81", Assert.Single(reopened.MassacreMissions).ProgressText);
        saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(80, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
    }

    [Fact]
    public async Task SurfaceBondsDoNotPersistSpaceMissionProgressDuringShipFlight()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);
        var flightStatus = new EliteStatus { Flags = StatusFlags.InMainShip };
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-11-08T09:02:08Z","event":"MissionAccepted","Faction":"Fire Lotus Coalition","Name":"Mission_Massacre_Conflict_CivilWar","TargetFaction":"Sorbago Mastopolos Mining Inc","KillCount":81,"MissionID":1070754782}"""
                ),
                Parse(
                    """{"timestamp":"2026-11-08T09:50:51Z","event":"ApproachSettlement","Name":"Ren Horticultural Biosphere","StationFaction":{"FactionState":"War"}}"""
                ),
                Parse(
                    """{"timestamp":"2026-11-08T09:53:11Z","event":"FactionKillBond","VictimFaction":"Sorbago Mastopolos Mining Inc","Reward":70217}"""
                ),
            ],
            flightStatus,
            processHistoricalProgress: true
        );

        Assert.Equal("0/81", Assert.Single(viewModel.MassacreMissions).ProgressText);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        CombatViewModel reopened = CreateViewModel();
        reopened.LoadProfile("F123", "Drew", true, saved.Data!.Combat);
        Assert.Equal("0/81", Assert.Single(reopened.MassacreMissions).ProgressText);
    }

    [Theory]
    [InlineData(StatusFlags.None, StatusFlags2.OnFoot, true, "0/3")]
    [InlineData(StatusFlags.InSrv, StatusFlags2.None, true, "0/3")]
    [InlineData(StatusFlags.InFighter, StatusFlags2.None, true, "1/3")]
    [InlineData(StatusFlags.None, StatusFlags2.None, true, "0/3")]
    [InlineData(StatusFlags.InMainShip, StatusFlags2.None, false, "0/3")]
    public async Task CombatBondsHonorMissionTrackingAndVehicleContext(
        StatusFlags flags,
        StatusFlags2 flags2,
        bool trackingEnabled,
        string progress
    )
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":3,"MissionID":1}"""
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: true
        );
        viewModel.AutoShowMassacreMissions = trackingEnabled;
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-11-08T09:10:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":1000}"""
                ),
            ],
            new EliteStatus { Flags = flags, Flags2 = flags2 },
            processHistoricalProgress: true
        );

        Assert.Equal(progress, Assert.Single(viewModel.MassacreMissions).ProgressText);
    }

    [Fact]
    public async Task MassacreProgressPersistsAndMatchesLegacyModes()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "Drew", true, CombatSnapshot.Empty);

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:00:00Z","event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":2,"Expiry":"2026-07-26T01:00:00Z","MissionID":123}
                    """
                ),
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:01:00Z","event":"Bounty","VictimFaction":"Enemy"}
                    """
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip | StatusFlags.Supercruise },
            processHistoricalProgress: true
        );

        Assert.True(viewModel.ShouldShowMassacreMissions);
        Assert.Equal(1, Assert.Single(viewModel.MassacreMissions).Remaining);
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(1, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);

        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus { Flags = StatusFlags.Landed | StatusFlags.InMainShip },
            processHistoricalProgress: true
        );
        Assert.False(viewModel.ShouldShowMassacreMissions);

        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus { GuiFocus = GuiFocus.ExternalPanel },
            processHistoricalProgress: true
        );
        Assert.True(viewModel.ShouldShowMassacreMissions);
    }

    [Fact]
    public async Task BuildSuppressionPreferenceDoesNotGateFootCombatIntent()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowFootCombat = true;
        viewModel.SuppressForActiveBuildProjects = true;
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:00:00Z","event":"ApproachSettlement","Name":"Test Base","StationFaction":{"FactionState":"War"}}
                    """
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InSrv, Altitude = 50 },
            processHistoricalProgress: true
        );
        Assert.True(viewModel.ShouldShowFootCombat);

        viewModel.SuppressForActiveBuildProjects = false;
        Assert.True(viewModel.ShouldShowFootCombat);
        viewModel.SuppressForActiveBuildProjects = true;
        Assert.True(viewModel.ShouldShowFootCombat);
    }

    [Fact]
    public async Task SixKillMissionProgressContinuesWhileTheColonySuppressionPreferenceIsEnabled()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.SuppressForActiveBuildProjects = true;
        viewModel.LoadProfile("F123", "Test", true, CombatSnapshot.Empty);
        var ship = new EliteStatus { Flags = StatusFlags.InMainShip };
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"event":"MissionAccepted","Name":"Mission_Massacre","Faction":"Giver","TargetFaction":"Enemy","KillCount":6,"MissionID":123}"""
                ),
            ],
            ship,
            processHistoricalProgress: true
        );
        Assert.Equal("0/6", Assert.Single(viewModel.MassacreMissions).ProgressText);
        await viewModel.ApplyUpdateAsync([Parse("""{"event":"Bounty","VictimFaction":"Other"}""")], ship, true);
        Assert.Equal("0/6", Assert.Single(viewModel.MassacreMissions).ProgressText);
        for (int completed = 1; completed <= 6; completed++)
        {
            await viewModel.ApplyUpdateAsync([Parse("""{"event":"Bounty","VictimFaction":"Enemy"}""")], ship, true);
            MassacreMissionViewModel row = Assert.Single(viewModel.MassacreMissions);
            Assert.Equal($"{completed}/6", row.ProgressText);
            Assert.Equal(completed == 6, row.IsComplete);
            Assert.True(viewModel.ShouldShowMassacreMissions);
        }
        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal(0, Assert.Single(saved.Data!.Combat.MassacreMissions).Remaining);
        await viewModel.ApplyUpdateAsync([Parse("""{"event":"MissionCompleted","MissionID":123}""")], ship, true);
        Assert.Empty(viewModel.MassacreMissions);
    }

    [Fact]
    public async Task DisabledLegacyTestSettingDoesNotStartMissionTracking()
    {
        CombatViewModel viewModel = CreateViewModel();

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """
                    {"timestamp":"2026-07-25T01:00:00Z","event":"MissionAccepted","Faction":"Giver","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":2,"MissionID":123}
                    """
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: true
        );

        Assert.Empty(viewModel.MassacreMissions);
        Assert.False(viewModel.ShouldShowMassacreMissions);
    }

    [Fact]
    public async Task EnablingMassacreTrackingMidSessionBackfillsStackedMissionsAndCountsNextKillsWithoutDoubleCounting()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":501}""",
                """{"timestamp":"2026-12-03T18:02:00Z","event":"MissionAccepted","Faction":"Giver B","Name":"Mission_MassacreWing","TargetFaction":"Crimson Pirates","KillCount":12,"MissionID":502}""",
                """{"timestamp":"2026-12-03T18:10:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":501,"Name":"Mission_Massacre_name"},{"MissionID":502,"Name":"Mission_MassacreWing_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        CombatViewModel viewModel = CreateViewModel(() => [journalDirectory]);
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);
        var flightStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2)),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3)),
            ],
            flightStatus,
            processHistoricalProgress: true
        );
        Assert.Empty(viewModel.MassacreMissions);
        Assert.False(viewModel.ShouldShowMassacreMissions);

        viewModel.AutoShowMassacreMissions = true;
        await viewModel.WaitForPendingBackfillAsync();

        Assert.True(viewModel.ShouldShowMassacreMissions);
        Assert.Equal(["2/10", "2/12"], viewModel.MassacreMissions.Select(mission => mission.ProgressText));

        await viewModel.ApplyUpdateAsync(
            [ParseAt(journal2Lines[4], journal2Name, ByteOffsetOfLine(journal2Lines, 4))],
            flightStatus,
            processHistoricalProgress: true
        );
        Assert.Equal(["3/10", "3/12"], viewModel.MassacreMissions.Select(mission => mission.ProgressText));

        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        Assert.Equal([7, 9], saved.Data!.Combat.MassacreMissions.Select(mission => mission.Remaining));
    }

    [Fact]
    public async Task MissionsSnapshotBackfillsPriorSessionMassacreMissionsWithoutDoubleCountingCurrentSessionKills()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":601}""",
                """{"timestamp":"2026-12-03T18:10:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
                """{"timestamp":"2026-12-03T18:11:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":601,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);
        var flightStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        CombatViewModel viewModel = CreateViewModel(() => [journalDirectory]);
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);
        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2)),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3)),
            ],
            flightStatus,
            processHistoricalProgress: false
        );

        Assert.True(viewModel.ShouldShowMassacreMissions);
        Assert.Equal("3/10", Assert.Single(viewModel.MassacreMissions).ProgressText);

        CommanderProfileLoadResult saved = await new CommanderProfileStore(temporaryDirectory).LoadAsync("F123", true);
        CombatViewModel reopened = CreateViewModel(() => [journalDirectory]);
        reopened.LoadProfile("F123", "CMDR Test", true, saved.Data!.Combat);
        await reopened.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2)),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3)),
            ],
            flightStatus,
            processHistoricalProgress: false
        );
        Assert.Equal("3/10", Assert.Single(reopened.MassacreMissions).ProgressText);
    }

    [Fact]
    public async Task MassacreOverlayRemainsVisibleWhilePilotingAShipLaunchedFighter()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "CMDR Test", true, new CombatSnapshot([Mission(701, remaining: 4)]));

        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus { Flags = StatusFlags.InFighter },
            processHistoricalProgress: true
        );
        Assert.True(viewModel.ShouldShowMassacreMissions);

        await viewModel.ApplyUpdateAsync(
            [],
            new EliteStatus { Flags = StatusFlags.InSrv },
            processHistoricalProgress: true
        );
        Assert.False(viewModel.ShouldShowMassacreMissions);
    }

    [Fact]
    public async Task BootstrapCountsNewMissionKillsWithoutRecountingPreviouslyPersistedMissions()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(801, "Giver A", "Enemy", null, 5, 4)])
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":6,"MissionID":802}"""
                ),
                Parse(
                    """{"timestamp":"2026-12-04T18:02:00Z","event":"MissionAccepted","Faction":"Giver B","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":6,"MissionID":803}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Enemy"}"""),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(801L, "1/5"), (802L, "0/6"), (803L, "1/6")],
            viewModel.MassacreMissions.OrderBy(m => m.MissionId).Select(m => (m.MissionId, m.ProgressText))
        );
    }

    [Fact]
    public async Task EnablingBeforeFirstJournalBatchDoesNotDoubleCountBootstrapKills()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":901}""",
                """{"timestamp":"2026-12-03T18:10:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":901,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        CombatViewModel viewModel = CreateViewModel(() => [journalDirectory]);
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);
        viewModel.AutoShowMassacreMissions = true;
        await viewModel.WaitForPendingBackfillAsync();

        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2), journal2),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
                ParseAt(journal2Lines[4], journal2Name, ByteOffsetOfLine(journal2Lines, 4), journal2),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: false
        );

        Assert.Equal("3/10", Assert.Single(viewModel.MassacreMissions).ProgressText);
    }

    [Fact]
    public async Task SynchronouslyCompletingEnableBackfillDoesNotBlockSubsequentUpdates()
    {
        string emptyJournals = Path.Combine(temporaryDirectory, "empty-journals");
        Directory.CreateDirectory(emptyJournals);
        CombatViewModel viewModel = CreateViewModel(() => [emptyJournals]);
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);

        await viewModel.ApplyUpdateAsync(
            [Parse("""{"timestamp":"2026-12-04T18:00:00Z","event":"Music","MusicTrack":"Exploration"}""")],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: true
        );

        viewModel.AutoShowMassacreMissions = true;
        await viewModel.WaitForPendingBackfillAsync();

        Task update = viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":4,"MissionID":951}"""
                ),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: true
        );
        Assert.Same(update, await Task.WhenAny(update, Task.Delay(TimeSpan.FromSeconds(5))));
        await update;
        Assert.Equal("0/4", Assert.Single(viewModel.MassacreMissions).ProgressText);
    }

    [Fact]
    public async Task DisablingMassacreTrackingDuringMissionsBackfillStillAppliesUnrelatedBatchEvents()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":10,"MissionID":961}""",
            ]
        );
        CombatViewModel? viewModel = null;
        viewModel = CreateViewModel(() =>
        {
            viewModel!.AutoShowMassacreMissions = false;
            return [journalDirectory];
        });
        viewModel.AutoShowFootCombat = true;
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":961,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}"""
                ),
                Parse(
                    """{"timestamp":"2026-12-04T18:01:00Z","event":"ApproachSettlement","Name":"War Base","StationFaction":{"FactionState":"War"}}"""
                ),
                Parse(
                    """{"timestamp":"2026-12-04T18:02:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":15000}"""
                ),
            ],
            new EliteStatus { Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet, Altitude = 25 },
            processHistoricalProgress: true
        );

        Assert.Empty(viewModel.MassacreMissions);
        Assert.True(viewModel.ShouldShowFootCombat);
        Assert.Equal("War Base", viewModel.SettlementName);
        Assert.Equal(1, viewModel.FootCombatKills);
        Assert.Equal("15,000 CR", viewModel.FootCombatBonds);
    }

    [Fact]
    public async Task BootstrapDoesNotLetLaterSavedMissionReserveKillsBeforeAcceptance()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(972, "Giver A", "Enemy", null, 5, 3)])
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":5,"MissionID":971}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:02:00Z","event":"Bounty","VictimFaction":"Enemy"}"""),
                Parse(
                    """{"timestamp":"2026-12-04T18:03:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":5,"MissionID":972}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:04:00Z","event":"Bounty","VictimFaction":"Enemy"}"""),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(971L, "2/5"), (972L, "2/5")],
            viewModel.MassacreMissions.Select(mission => (mission.MissionId, mission.ProgressText))
        );
    }

    [Fact]
    public async Task BootstrapUsesReplayTimeRemainingSoCompletedSavedMissionReservesItsFinalKill()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(981, "Giver A", "Enemy", null, 2, 0)])
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":2,"MissionID":981}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:02:00Z","event":"Bounty","VictimFaction":"Enemy"}"""),
                Parse(
                    """{"timestamp":"2026-12-04T18:03:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":3,"MissionID":982}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:04:00Z","event":"Bounty","VictimFaction":"Enemy"}"""),
                Parse("""{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Enemy"}"""),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(981L, "2/2"), (982L, "1/3")],
            viewModel.MassacreMissions.Select(mission => (mission.MissionId, mission.ProgressText))
        );
    }

    [Fact]
    public async Task ReEnablingDuringSnapshotBackfillAwaitsReplacementBeforeKillsAndDoesNotResurrectCompletedMission()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals-toggle");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":991}""",
                """{"timestamp":"2026-12-03T18:02:00Z","event":"MissionAccepted","Faction":"Giver B","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":992}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":991,"Name":"Mission_Massacre_name"},{"MissionID":992,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:06:00Z","event":"MissionCompleted","MissionID":992}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        bool toggled = false;
        CombatViewModel? viewModel = null;
        viewModel = CreateViewModel(() =>
        {
            if (!toggled)
            {
                toggled = true;
                viewModel!.AutoShowMassacreMissions = false;
                viewModel.AutoShowMassacreMissions = true;
            }

            return [journalDirectory];
        });
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [Parse("""{"timestamp":"2026-12-04T17:59:00Z","event":"Music","MusicTrack":"Exploration"}""")],
            shipStatus,
            processHistoricalProgress: true
        );

        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2), journal2),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
                ParseAt(journal2Lines[4], journal2Name, ByteOffsetOfLine(journal2Lines, 4), journal2),
            ],
            shipStatus,
            processHistoricalProgress: true
        );
        await viewModel.WaitForPendingBackfillAsync();

        MassacreMissionViewModel remaining = Assert.Single(viewModel.MassacreMissions);
        Assert.Equal(991, remaining.MissionId);
        Assert.Equal("1/10", remaining.ProgressText);
    }

    [Fact]
    public async Task BootstrapReconstructsPreExistingMissionBoundaryCountSoNewerSameGiverMissionDoesNotStealFinalKill()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals-boundary");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":993}""",
                """{"timestamp":"2026-12-03T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
                """{"timestamp":"2026-12-03T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":993,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:01:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:02:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:03:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":994}""",
            """{"timestamp":"2026-12-04T18:04:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        CombatViewModel viewModel = CreateViewModel(() => [journalDirectory]);
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(993, "Giver A", "Crimson Pirates", null, 5, 1)])
        );

        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2), journal2),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
                ParseAt(journal2Lines[4], journal2Name, ByteOffsetOfLine(journal2Lines, 4), journal2),
                ParseAt(journal2Lines[5], journal2Name, ByteOffsetOfLine(journal2Lines, 5), journal2),
                ParseAt(journal2Lines[6], journal2Name, ByteOffsetOfLine(journal2Lines, 6), journal2),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(993L, "5/5"), (994L, "0/5")],
            viewModel.MassacreMissions.OrderBy(m => m.MissionId).Select(m => (m.MissionId, m.ProgressText))
        );
    }

    [Fact]
    public async Task PartialHistoricalBatchesPreserveSettlementContextAgainstShipConflictBonds()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"timestamp":"2026-12-04T18:00:00Z","event":"LoadGame","Ship":"federation_corvette"}"""),
                Parse(
                    """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":5,"MissionID":995}"""
                ),
                Parse(
                    """{"timestamp":"2026-12-04T18:02:00Z","event":"ApproachSettlement","Name":"War Base","StationFaction":{"FactionState":"War"}}"""
                ),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:03:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":15000}"""
                ),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        Assert.Equal("0/5", Assert.Single(viewModel.MassacreMissions).ProgressText);
    }

    [Fact]
    public async Task ReEnablingDuringHistoricalSnapshotBackfillPreservesSubsequentBountyCredit()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals-hist-toggle");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":996}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":996,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        bool toggled = false;
        CombatViewModel? viewModel = null;
        viewModel = CreateViewModel(() =>
        {
            if (!toggled)
            {
                toggled = true;
                viewModel!.AutoShowMassacreMissions = false;
                viewModel.AutoShowMassacreMissions = true;
            }

            return [journalDirectory];
        });
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [ParseAt(journal2Lines[0], journal2Name, ByteOffsetOfLine(journal2Lines, 0), journal2)],
            shipStatus,
            processHistoricalProgress: false
        );

        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2), journal2),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
            ],
            shipStatus,
            processHistoricalProgress: false
        );
        await viewModel.WaitForPendingBackfillAsync();

        MassacreMissionViewModel recovered = Assert.Single(viewModel.MassacreMissions);
        Assert.Equal(996, recovered.MissionId);
        Assert.Equal("1/10", recovered.ProgressText);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task BootstrapWithBothSavedMissionsNeverCreditsNewerSameGiverMissionFalsely(
        bool splitAfterMissions,
        bool includeJournalDirectories
    )
    {
        string journalDirectory = Path.Combine(
            temporaryDirectory,
            $"journals-saved-both-{splitAfterMissions}-{includeJournalDirectories}"
        );
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":993}""",
                """{"timestamp":"2026-12-03T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
                """{"timestamp":"2026-12-03T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":993,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:01:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:02:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:03:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":994}""",
            """{"timestamp":"2026-12-04T18:04:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        CombatViewModel viewModel = CreateViewModel(includeJournalDirectories ? () => [journalDirectory] : null);
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([
                new MassacreMissionSnapshot(993, "Giver A", "Crimson Pirates", null, 5, 0),
                new MassacreMissionSnapshot(994, "Giver A", "Crimson Pirates", null, 5, 5),
            ])
        );
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };
        JournalEventEnvelope missions = ParseAt(
            journal2Lines[2],
            journal2Name,
            ByteOffsetOfLine(journal2Lines, 2),
            journal2
        );
        JournalEventEnvelope[] remaining =
        [
            ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
            ParseAt(journal2Lines[4], journal2Name, ByteOffsetOfLine(journal2Lines, 4), journal2),
            ParseAt(journal2Lines[5], journal2Name, ByteOffsetOfLine(journal2Lines, 5), journal2),
            ParseAt(journal2Lines[6], journal2Name, ByteOffsetOfLine(journal2Lines, 6), journal2),
        ];

        if (splitAfterMissions)
        {
            await viewModel.ApplyUpdateAsync([missions], shipStatus, processHistoricalProgress: false);
            await viewModel.ApplyUpdateAsync(remaining, shipStatus, processHistoricalProgress: false);
        }
        else
        {
            await viewModel.ApplyUpdateAsync([missions, .. remaining], shipStatus, processHistoricalProgress: false);
        }

        Assert.Equal(
            [(993L, "5/5"), (994L, "0/5")],
            viewModel.MassacreMissions.OrderBy(m => m.MissionId).Select(m => (m.MissionId, m.ProgressText))
        );
    }

    [Fact]
    public async Task SplitBootstrapAfterMissionsPreservesReconstructedBoundaryForUnsavedNewerMission()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals-split-unsaved");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":993}""",
                """{"timestamp":"2026-12-03T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
                """{"timestamp":"2026-12-03T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":993,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:01:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:02:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:03:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":994}""",
            """{"timestamp":"2026-12-04T18:04:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        CombatViewModel viewModel = CreateViewModel(() => [journalDirectory]);
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(993, "Giver A", "Crimson Pirates", null, 5, 1)])
        );
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2), journal2)],
            shipStatus,
            processHistoricalProgress: false
        );
        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
                ParseAt(journal2Lines[4], journal2Name, ByteOffsetOfLine(journal2Lines, 4), journal2),
                ParseAt(journal2Lines[5], journal2Name, ByteOffsetOfLine(journal2Lines, 5), journal2),
                ParseAt(journal2Lines[6], journal2Name, ByteOffsetOfLine(journal2Lines, 6), journal2),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(993L, "5/5"), (994L, "0/5")],
            viewModel.MassacreMissions.OrderBy(m => m.MissionId).Select(m => (m.MissionId, m.ProgressText))
        );
    }

    [Fact]
    public async Task ReEnablingDuringHistoricalSnapshotBackfillPreservesKillsAcrossSubsequentHistoricalBatches()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals-hist-toggle-next-batch");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":996}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":996,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        bool toggled = false;
        CombatViewModel? viewModel = null;
        viewModel = CreateViewModel(() =>
        {
            if (!toggled)
            {
                toggled = true;
                viewModel!.AutoShowMassacreMissions = false;
                viewModel.AutoShowMassacreMissions = true;
            }

            return [journalDirectory];
        });
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile("F123", "CMDR Test", true, CombatSnapshot.Empty);
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [ParseAt(journal2Lines[0], journal2Name, ByteOffsetOfLine(journal2Lines, 0), journal2)],
            shipStatus,
            processHistoricalProgress: false
        );
        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2), journal2),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
            ],
            shipStatus,
            processHistoricalProgress: false
        );
        await viewModel.WaitForPendingBackfillAsync();

        await viewModel.ApplyUpdateAsync(
            [ParseAt(journal2Lines[4], journal2Name, ByteOffsetOfLine(journal2Lines, 4), journal2)],
            shipStatus,
            processHistoricalProgress: false
        );

        MassacreMissionViewModel recovered = Assert.Single(viewModel.MassacreMissions);
        Assert.Equal(996, recovered.MissionId);
        Assert.Equal("2/10", recovered.ProgressText);
    }

    [Fact]
    public async Task BootstrapDoesNotBlockOrdinaryBountyProgressBehindUnreconstructedConflictMission()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([
                new MassacreMissionSnapshot(997, "Giver A", "Enemy", null, 5, 5, "Mission_Massacre_Conflict_War"),
                new MassacreMissionSnapshot(998, "Giver A", "Enemy", null, 5, 5, "Mission_Massacre"),
            ])
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":5,"MissionID":998}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:02:00Z","event":"Bounty","VictimFaction":"Enemy"}"""),
            ],
            new EliteStatus { Flags = StatusFlags.InMainShip },
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(997L, "0/5"), (998L, "1/5")],
            viewModel.MassacreMissions.OrderBy(m => m.MissionId).Select(m => (m.MissionId, m.ProgressText))
        );
    }

    [Fact]
    public async Task BootstrapWithOnlyOlderMissionSavedAndUnavailableJournalProtectsUnsavedNewerMissionFromFalseCredit()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(993, "Giver A", "Crimson Pirates", null, 5, 0)])
        );
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":993,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:01:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}"""),
                Parse("""{"timestamp":"2026-12-04T18:02:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}"""),
                Parse(
                    """{"timestamp":"2026-12-04T18:03:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":994}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:04:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}"""),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(993L, "5/5"), (994L, "0/5")],
            viewModel.MassacreMissions.OrderBy(m => m.MissionId).Select(m => (m.MissionId, m.ProgressText))
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse("""{"timestamp":"2026-12-04T18:05:00Z","event":"MissionCompleted","MissionID":993}"""),
                Parse("""{"timestamp":"2026-12-04T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}"""),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        MassacreMissionViewModel remaining = Assert.Single(viewModel.MassacreMissions);
        Assert.Equal(994, remaining.MissionId);
        Assert.Equal("1/5", remaining.ProgressText);
    }

    [Fact]
    public async Task EnableBackfillSyncPreservesSavedMissionsAsAcceptanceOrderAnchors()
    {
        string journalDirectory = Path.Combine(temporaryDirectory, "journals-backfill-anchor");
        Directory.CreateDirectory(journalDirectory);
        string journal1 = Path.Combine(journalDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(journalDirectory, "Journal.2026-12-04T180000.01.log");
        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":988}""",
                """{"timestamp":"2026-12-03T18:02:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
                """{"timestamp":"2026-12-03T18:03:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":989}""",
            ]
        );
        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":988,"Name":"Mission_Massacre_name"},{"MissionID":989,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:01:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        await File.WriteAllTextAsync(
            journal2,
            string.Join('\n', journal2Lines) + '\n',
            new System.Text.UTF8Encoding(false)
        );
        string journal2Name = Path.GetFileName(journal2);

        CombatViewModel viewModel = CreateViewModel(() => [journalDirectory]);
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(989, "Giver A", "Crimson Pirates", null, 5, 5)])
        );
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [ParseAt(journal2Lines[0], journal2Name, ByteOffsetOfLine(journal2Lines, 0), journal2)],
            shipStatus,
            processHistoricalProgress: false
        );

        viewModel.AutoShowMassacreMissions = false;
        viewModel.AutoShowMassacreMissions = true;
        await viewModel.WaitForPendingBackfillAsync();

        await viewModel.ApplyUpdateAsync(
            [
                ParseAt(journal2Lines[2], journal2Name, ByteOffsetOfLine(journal2Lines, 2), journal2),
                ParseAt(journal2Lines[3], journal2Name, ByteOffsetOfLine(journal2Lines, 3), journal2),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(988L, "2/5"), (989L, "0/5")],
            viewModel.MassacreMissions.Select(m => (m.MissionId, m.ProgressText))
        );
    }

    [Fact]
    public async Task SnapshotCompletedMissionReleasesGiverReservationForSubsequentNewerMission()
    {
        CombatViewModel viewModel = CreateViewModel();
        viewModel.AutoShowMassacreMissions = true;
        viewModel.LoadProfile(
            "F123",
            "CMDR Test",
            true,
            new CombatSnapshot([new MassacreMissionSnapshot(993, "Giver A", "Crimson Pirates", null, 5, 0)])
        );
        var shipStatus = new EliteStatus { Flags = StatusFlags.InMainShip };

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":993,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}"""
                ),
                Parse("""{"timestamp":"2026-12-04T18:01:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}"""),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    """{"timestamp":"2026-12-04T19:00:02Z","event":"Missions","Active":[],"Complete":[{"MissionID":993,"Name":"Mission_Massacre_name"}],"Failed":[]}"""
                ),
                Parse(
                    """{"timestamp":"2026-12-04T19:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":994}"""
                ),
                Parse("""{"timestamp":"2026-12-04T19:02:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}"""),
            ],
            shipStatus,
            processHistoricalProgress: false
        );

        Assert.Equal(
            [(993L, "5/5"), (994L, "1/5")],
            viewModel.MassacreMissions.OrderBy(m => m.MissionId).Select(m => (m.MissionId, m.ProgressText))
        );
    }

    private CombatViewModel CreateViewModel(Func<IReadOnlyList<string>>? journalDirectories = null)
    {
        Directory.CreateDirectory(temporaryDirectory);
        return new CombatViewModel(
            new CombatSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json")),
            new CommanderProfileStore(temporaryDirectory),
            journalDirectories: journalDirectories
        );
    }

    private static JournalEventEnvelope ParseAt(string json, string fileName, long offset, string? filePath = null) =>
        Parse(json) with
        {
            SourceRecordIdentity = $"{fileName}:{offset}",
            SourceJournalPath = filePath,
        };

    private static long ByteOffsetOfLine(string[] lines, int targetIndex)
    {
        long offset = 0;
        for (int index = 0; index < targetIndex; index++)
        {
            offset += System.Text.Encoding.UTF8.GetByteCount(lines[index]) + 1;
        }

        return offset;
    }

    private static MassacreMissionSnapshot Mission(long missionId, int remaining)
    {
        return new MassacreMissionSnapshot(
            missionId,
            "Giver",
            "Enemy",
            DateTimeOffset.Parse("2026-07-26T01:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            5,
            remaining
        );
    }

    private static JournalEventEnvelope Parse(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? value, out string? error), error);
        return value!;
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}
