using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class ColonizationViewModelTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-colonization-view-model-tests",
        Guid.NewGuid().ToString("N")
    );

    /// <summary>A commander switch loads the next key before the next projects, so nothing is signed in between.</summary>
    [Fact]
    public async Task RavenIdentityNeverPairsOneCommanderWithAnothersKey()
    {
        ColonizationViewModel viewModel = Create(new StubRavenColonialClient());
        viewModel.SetCommanderProfile("F123", true, "first-key");
        await viewModel.SetCommanderAsync("First Cmdr");
        Assert.Equal(new RavenCommanderIdentity("First Cmdr", "first-key"), viewModel.GetRavenIdentity("First Cmdr"));

        viewModel.SetCommanderProfile("F456", true, "second-key");
        Assert.Null(viewModel.GetRavenIdentity("Second Cmdr"));

        await viewModel.SetCommanderAsync("Second Cmdr");
        Assert.Equal(
            new RavenCommanderIdentity("Second Cmdr", "second-key"),
            viewModel.GetRavenIdentity("Second Cmdr")
        );
        viewModel.SetCommanderProfile("F456", true, null);
        Assert.Null(viewModel.GetRavenIdentity("Second Cmdr"));
    }

    [Fact]
    public async Task DoesNotFetchWithoutExplicitConsent()
    {
        var client = new StubRavenColonialClient();
        ColonizationViewModel viewModel = Create(client);

        await viewModel.SetCommanderAsync("Test Cmdr");

        Assert.False(viewModel.IsEnabled);
        Assert.Equal(0, client.LoadCount);
        Assert.False(viewModel.RefreshCommand.CanExecute(null));
        Assert.Contains("off", viewModel.StatusMessage);
    }

    [Fact]
    public async Task LoadsProjectsAndCalculatesSelectedCargoTrips()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [Project("shown", "Port", remaining: 300), Project("hidden", "Hub", remaining: 100)],
                ["hidden"],
                "shown",
                []
            ),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.ApplyJournalEvents([Event("Loadout", "\"CargoCapacity\":128")]);

        await viewModel.SetCommanderAsync("Test Cmdr");

        Assert.Equal(1, client.LoadCount);
        Assert.Equal(2, viewModel.Projects.Count);
        Assert.True(viewModel.Projects.Single(row => row.Project.BuildId == "shown").IsFocused);
        Assert.False(viewModel.Projects.Single(row => row.Project.BuildId == "hidden").IsShown);
        Assert.Equal("Cargo required: 300 | 3 trips in current ship", viewModel.ProjectSummary);
    }

    [Fact]
    public async Task SavesProjectSelectionOnlyOnExplicitSave()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("build-1", "Port", remaining: 100)], [], null, []),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");

        viewModel.Projects[0].IsShown = false;

        Assert.True(viewModel.HasUnsavedProjectVisibility);
        Assert.Equal(0, client.SaveCount);

        await viewModel.SaveProjectVisibilityAsync();

        Assert.Equal(1, client.SaveCount);
        Assert.Equal(["build-1"], client.LastSavedHiddenIds);
        Assert.False(viewModel.HasUnsavedProjectVisibility);
    }

    [Fact]
    public async Task SetsAndClearsPrimaryProjectThroughLegacyEndpoint()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("build-1", "Port", remaining: 100)], [], null, []),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");

        await viewModel.ToggleFocusProjectAsync(viewModel.Projects[0]);

        Assert.Equal("build-1", Assert.Single(client.PrimaryProjectRequests));
        Assert.True(Assert.Single(viewModel.Projects).IsFocused);

        await viewModel.ToggleFocusProjectAsync(viewModel.Projects[0]);

        Assert.Equal(2, client.PrimaryProjectRequests.Count);
        Assert.Null(client.PrimaryProjectRequests[1]);
        Assert.False(Assert.Single(viewModel.Projects).IsFocused);
    }

    [Fact]
    public void ProjectsLiveConstructionDepotIntoResourceRows()
    {
        ColonizationViewModel viewModel = Create(new StubRavenColonialClient());

        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":10,"SystemAddress":20,"StarSystem":"Test",
                "StationName":"Orbital Construction Site: Hope",
                "StationServices":["colonisationcontribution"]
                """
            ),
            Event(
                "ColonisationConstructionDepot",
                """
                "MarketID":10,"ConstructionProgress":0.25,
                "ResourcesRequired":[
                  {"Name":"$steel_name;","Name_Localised":"Steel","RequiredAmount":100,"ProvidedAmount":25,"Payment":5000},
                  {"Name":"$water_name;","Name_Localised":"Water","RequiredAmount":10,"ProvidedAmount":9,"Payment":600}
                ]
                """
            ),
        ]);

        Assert.Equal("Orbital Construction Site: Hope", viewModel.ConstructionTitle);
        Assert.Equal(2, viewModel.ConstructionResources.Count);
        Assert.Equal("Steel", viewModel.ConstructionResources[0].Name);
        Assert.Equal("75 remaining", viewModel.ConstructionResources[0].RemainingText);
        Assert.Contains("76 cargo remaining", viewModel.ConstructionStatus);
    }

    [Fact]
    public void ProjectsLiveColonisationShipAfterStartingAlreadyDocked()
    {
        ColonizationViewModel viewModel = Create(new StubRavenColonialClient());

        viewModel.ApplyJournalEvents([
            Event(
                "Location",
                """
                "Docked":true,"MarketID":10,"SystemAddress":20,"StarSystem":"Test",
                "StationName":"System Colonisation Ship Example Site",
                "StationServices":["dock","colonisationcontribution"]
                """
            ),
            Event(
                "ColonisationConstructionDepot",
                """
                "MarketID":10,"ConstructionProgress":0.25,
                "ResourcesRequired":[{"Name":"$steel_name;","RequiredAmount":100,"ProvidedAmount":25}]
                """
            ),
        ]);

        Assert.Equal("System Colonisation Ship Example Site", viewModel.ConstructionTitle);
        Assert.Single(viewModel.ConstructionResources);
        Assert.Contains("75 cargo remaining", viewModel.ConstructionStatus);
    }

    [Fact]
    public async Task FeedsConsentedLiveContextIntoProjectEditor()
    {
        ColonizationViewModel viewModel = Create(new StubRavenColonialClient());
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.UpdateSystemContext("Test", new GalacticCoordinate(1, 2, 3));

        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":10,"SystemAddress":20,"StarSystem":"Test",
                "StationName":"Orbital Construction Site: Hope",
                "StationServices":["colonisationcontribution"]
                """
            ),
            Event(
                "ColonisationConstructionDepot",
                """
                "MarketID":10,"ConstructionProgress":0.25,
                "ResourcesRequired":[
                  {"Name":"$steel_name;","Name_Localised":"Steel","RequiredAmount":100,"ProvidedAmount":25,"Payment":5000}
                ]
                """
            ),
        ]);

        Assert.True(viewModel.ProjectEditor.CanPrepare);
        Assert.True(viewModel.ProjectEditor.PrepareCommand.CanExecute(null));
    }

    [Fact]
    public async Task ProjectEditorUsesTheLandedBodyInsteadOfTheMiningBodyId()
    {
        string layout = ColonizationBuildCatalog.LoadEmbedded().FindByBuildType("no_truss")!.Layouts[1];
        var client = new StubRavenColonialClient
        {
            SystemSitesResponse =
            [
                new ColonizationSystemSite
                {
                    Id = "site-1",
                    Name = "Hope",
                    BodyNumber = 9,
                    BuildType = layout,
                    Status = ColonizationSystemSiteStatus.Plan,
                },
            ],
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.UpdateSystemContext("Peralta", new GalacticCoordinate(1, 2, 3));
        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":10,"SystemAddress":20,"StarSystem":"Peralta","Body":"Peralta 4 a","BodyID":12,
                "StationName":"Orbital Construction Site: Hope",
                "StationServices":["colonisationcontribution"]
                """
            ),
            Event(
                "ColonisationConstructionDepot",
                """
                "MarketID":10,"ConstructionProgress":0.25,
                "ResourcesRequired":[
                  {"Name":"$steel_name;","Name_Localised":"Steel","RequiredAmount":100,"ProvidedAmount":25,"Payment":5000}
                ]
                """
            ),
        ]);

        await viewModel.ProjectEditor.PrepareAsync();

        Assert.Equal("12", viewModel.ProjectEditor.BodyNumberText);
        Assert.Equal("Peralta 4 a", viewModel.ProjectEditor.BodyName);

        viewModel.ApplyJournalEvents([Event("SupercruiseEntry", string.Empty)]);

        Assert.Equal("9", viewModel.ProjectEditor.BodyNumberText);
        Assert.Equal(string.Empty, viewModel.ProjectEditor.BodyName);
    }

    [Fact]
    public async Task ProjectEditorDoesNotReuseBodyFromPreviousCommander()
    {
        var client = new StubRavenColonialClient();
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("First Cmdr");
        viewModel.UpdateSystemContext("Peralta", new GalacticCoordinate(1, 2, 3));
        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":10,"SystemAddress":20,"StarSystem":"Peralta","Body":"Peralta 4 a","BodyID":12,
                "StationName":"Orbital Construction Site: Hope","StationServices":["colonisationcontribution"]
                """
            ),
            Event(
                "ColonisationConstructionDepot",
                """
                "MarketID":10,"ConstructionProgress":0.25,
                "ResourcesRequired":[{"Name":"$steel_name;","Name_Localised":"Steel","RequiredAmount":100,"ProvidedAmount":25,"Payment":5000}]
                """
            ),
        ]);
        await viewModel.ProjectEditor.PrepareAsync();
        Assert.Equal("12", viewModel.ProjectEditor.BodyNumberText);

        await viewModel.SetCommanderAsync("Second Cmdr");
        await viewModel.ProjectEditor.PrepareAsync();

        Assert.Equal("-1", viewModel.ProjectEditor.BodyNumberText);
        Assert.Equal(string.Empty, viewModel.ProjectEditor.BodyName);
    }

    [Fact]
    public async Task ProjectEditorDoesNotReuseBodyAfterSystemChangesWithoutJumpEvent()
    {
        var client = new StubRavenColonialClient();
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.UpdateSystemContext("Peralta", new GalacticCoordinate(1, 2, 3));
        viewModel.ApplyJournalEvents([Event("Location", "\"Body\":\"Peralta 4 a\",\"BodyID\":12")]);

        viewModel.UpdateSystemContext("Other System", new GalacticCoordinate(4, 5, 6));
        viewModel.UpdateSystemContext("Peralta", new GalacticCoordinate(1, 2, 3));
        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":10,"SystemAddress":20,"StarSystem":"Peralta",
                "StationName":"Orbital Construction Site: Hope","StationServices":["colonisationcontribution"]
                """
            ),
            Event(
                "ColonisationConstructionDepot",
                """
                "MarketID":10,"ConstructionProgress":0.25,
                "ResourcesRequired":[{"Name":"$steel_name;","Name_Localised":"Steel","RequiredAmount":100,"ProvidedAmount":25,"Payment":5000}]
                """
            ),
        ]);
        await viewModel.ProjectEditor.PrepareAsync();

        Assert.Equal("-1", viewModel.ProjectEditor.BodyNumberText);
        Assert.Equal(string.Empty, viewModel.ProjectEditor.BodyName);
    }

    [Fact]
    public async Task FeedsConsentedCommanderAndAddressIntoSystemEditor()
    {
        ColonizationViewModel viewModel = Create(new StubRavenColonialClient());
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.SetCommanderProfile("F123", isOdyssey: true, apiKey: "secret");
        viewModel.UpdateSystemContext("Test System", new GalacticCoordinate(1, 2, 3), systemAddress: 42);

        Assert.True(viewModel.SystemEditor.CanLoad);
        Assert.True(viewModel.SystemEditor.LoadCommand.CanExecute(null));
        Assert.Equal("Test System", viewModel.SystemEditor.SystemTitle);
    }

    [Fact]
    public async Task LiveConstructionEventsSynchronizeLegacyProjectMutations()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [
                    Project(
                        "build-1",
                        "Port",
                        remaining: 100,
                        marketId: 10,
                        systemAddress: 20,
                        factionName: "Old faction"
                    ),
                ],
                [],
                null,
                []
            ),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        JournalEventEnvelope[] events = new[]
        {
            Event(
                "Docked",
                """
                "MarketID":10,"SystemAddress":20,"StarSystem":"Test System",
                "StationName":"Orbital Construction Site: Hope",
                "StationFaction":{"Name":"New faction"},
                "StationServices":["colonisationcontribution"]
                """
            ),
            Event(
                "ColonisationContribution",
                """
                "MarketID":10,
                "Contributions":[{"Name":"$steel_name;","Amount":25}]
                """
            ),
            Event(
                "ColonisationConstructionDepot",
                """
                "MarketID":10,"ConstructionProgress":0.25,
                "ResourcesRequired":[
                  {"Name":"$steel_name;","Name_Localised":"Steel","RequiredAmount":100,"ProvidedAmount":25,"Payment":5000}
                ]
                """
            ),
        };
        viewModel.ApplyJournalEvents(events);

        await viewModel.SynchronizeLiveProjectsAsync(events, allowPublishing: true);

        Assert.Equal(2, client.ProjectUpdates.Count);
        Assert.Equal("New faction", client.ProjectUpdates[0].FactionName);
        Assert.Equal(75, client.ProjectUpdates[1].Commodities!["steel"]);
        ContributionCall contribution = Assert.Single(client.Contributions);
        Assert.Equal("build-1", contribution.BuildId);
        Assert.Equal("Test Cmdr", contribution.CommanderName);
        Assert.Equal(25, contribution.Commodities["steel"]);
        Assert.Equal(75, Assert.Single(viewModel.Projects).Project.RemainingRequired);
        Assert.Contains("Updated Raven remaining cargo after contribution", viewModel.StatusMessage);
    }

    [Fact]
    public async Task BeaconArchitectUpdateRequiresLiveEventAndSavedKey()
    {
        var client = new StubRavenColonialClient();
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.UpdateSystemContext("Test System", new GalacticCoordinate(1, 2, 3), systemAddress: 42);
        JournalEventEnvelope beacon = Event("ColonisationBeaconDeployed", string.Empty);

        await viewModel.SynchronizeLiveProjectsAsync([beacon], allowPublishing: false);
        Assert.Empty(client.SystemUpdates);

        await viewModel.SynchronizeLiveProjectsAsync([beacon], allowPublishing: true);
        Assert.Empty(client.SystemUpdates);
        Assert.Contains("no saved API key", viewModel.StatusMessage);
    }

    [Fact]
    public async Task DockedLocationRepairsSiteAndPersistsRepeatGuard()
    {
        var client = new StubRavenColonialClient
        {
            SystemSitesResponse =
            [
                new ColonizationSystemSite
                {
                    Id = "&4310842115",
                    Name = "Gold Enterprise",
                    Status = ColonizationSystemSiteStatus.Complete,
                },
            ],
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.SetCommanderProfile("F123", true, "secret-key");
        await viewModel.SetCommanderAsync("Test Cmdr");
        JournalEventEnvelope location = Event(
            "Location",
            """
            "Docked":true,"MarketID":4310842115,
            "SystemAddress":123456789,"StarSystem":"Test System",
            "StationName":"Gold Enterprise","StationType":"Dodec"
            """
        );

        await viewModel.SynchronizeLiveProjectsAsync([location], allowPublishing: true);
        await viewModel.SynchronizeLiveProjectsAsync([location], allowPublishing: true);

        Assert.Equal(1, client.SystemSiteLoadCount);
        SystemSitePatchCall patch = Assert.Single(client.SystemSitePatches);
        Assert.Equal("123456789", patch.SystemNameOrAddress);
        Assert.Equal("&4310842115", patch.SiteId);
        Assert.Equal(4_310_842_115, patch.Patch.MarketId);
        Assert.Null(patch.Patch.Name);
        Assert.Equal("secret-key", patch.ApiKey);
        Assert.Contains("Repaired Raven Market Info", viewModel.StatusMessage);

        var reloadedClient = new StubRavenColonialClient { SystemSitesResponse = client.SystemSitesResponse };
        ColonizationViewModel reloaded = Create(reloadedClient);
        reloaded.IsEnabled = true;
        reloaded.SetCommanderProfile("F123", true, "secret-key");
        await reloaded.SetCommanderAsync("Test Cmdr");

        await reloaded.SynchronizeLiveProjectsAsync([location], allowPublishing: true);

        Assert.Equal(0, reloadedClient.SystemSiteLoadCount);
        Assert.Empty(reloadedClient.SystemSitePatches);
    }

    /// <summary>
    /// Clearing a recovered repair warning preserves unrelated status messages.
    /// </summary>
    [Fact]
    public async Task SiteRepairRecoveryPreservesUnrelatedStatus()
    {
        (ColonizationViewModel viewModel, StubRavenColonialClient client, JournalEventEnvelope docked) =
            await CreateFailedSiteRepairAsync();
        viewModel.ReportLinkFailure("unrelated link failure");
        Assert.Contains("server unavailable", viewModel.StatusMessage);

        await viewModel.SynchronizeLiveProjectsAsync([docked], allowPublishing: true);

        Assert.DoesNotContain("server unavailable", viewModel.StatusMessage);
        Assert.Contains("unrelated link failure", viewModel.StatusMessage);
        Assert.Empty(client.SystemSitePatches);
    }

    [Fact]
    public async Task DockingPermissionRefreshesActiveCommanderProjectsAfterLegacyDelay()
    {
        var delays = new List<TimeSpan>();
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("build-1", "Port", remaining: 100)], [], null, []),
        };
        using ColonizationViewModel viewModel = Create(
            client,
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            }
        );
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        Assert.Equal(1, client.LoadCount);

        await viewModel.SynchronizeLiveProjectsAsync(
            [Event("DockingGranted", "\"StationName\":\"Regular port\"")],
            allowPublishing: true
        );

        Assert.Equal([TimeSpan.FromSeconds(4)], delays);
        Assert.Equal(2, client.LoadCount);
    }

    [Fact]
    public async Task ConstructionSiteDockingPermissionRefreshesWithoutExistingProject()
    {
        var client = new StubRavenColonialClient();
        using ColonizationViewModel viewModel = Create(client, (_, _) => Task.CompletedTask);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        Assert.Empty(viewModel.Projects);

        await viewModel.SynchronizeLiveProjectsAsync(
            [Event("DockingGranted", "\"StationName\":\"Orbital Construction Site: Hope\"")],
            allowPublishing: true
        );

        Assert.Equal(2, client.LoadCount);
    }

    [Fact]
    public async Task DockingPermissionDoesNotRefreshDuringBootstrapOrAtUnrelatedPort()
    {
        int delays = 0;
        var client = new StubRavenColonialClient();
        using ColonizationViewModel viewModel = Create(
            client,
            (_, _) =>
            {
                delays++;
                return Task.CompletedTask;
            }
        );
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        JournalEventEnvelope granted = Event("DockingGranted", "\"StationName\":\"Regular port\"");

        await viewModel.SynchronizeLiveProjectsAsync([granted], allowPublishing: false);
        await viewModel.SynchronizeLiveProjectsAsync([granted], allowPublishing: true);

        Assert.Equal(0, delays);
        Assert.Equal(1, client.LoadCount);
    }

    [Fact]
    public async Task RefreshFailureKeepsExistingProjectRows()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("build-1", "Port", remaining: 100)], [], null, []),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        client.Failure = new HttpRequestException("offline");

        await viewModel.RefreshAsync();

        Assert.Single(viewModel.Projects);
        Assert.Contains("offline", viewModel.StatusMessage);
    }

    [Fact]
    public async Task OfflineFirstRunKeepsImportedColonizationCache()
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "F123-colony.json"),
            """
            {
              "cmdr": "Test Cmdr",
              "primaryBuildId": "cached-build",
              "hiddenIDs": [],
              "projects": [
                {
                  "buildId": "cached-build",
                  "buildType": "no_truss",
                  "buildName": "Cached port",
                  "systemName": "Cached System",
                  "maxNeed": 1000,
                  "sumNeed": 300,
                  "commodities": {"steel": 300}
                }
              ],
              "linkedFCs": {}
            }
            """
        );
        var client = new StubRavenColonialClient { Failure = new HttpRequestException("offline") };
        var viewModel = new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")),
            client,
            ColonizationBuildCatalog.LoadEmbedded(),
            new CommanderProfileStore(directory),
            new LegacyColonizationProfileStore(directory)
        );
        viewModel.IsEnabled = true;
        viewModel.SetCommanderProfile("F123", true, apiKey: null);

        await viewModel.SetCommanderAsync("Test Cmdr");

        ColonizationProjectRowViewModel project = Assert.Single(viewModel.Projects);
        Assert.Equal("cached-build", project.Project.BuildId);
        Assert.True(project.IsFocused);
        Assert.Equal("Cargo required: 300", viewModel.ProjectSummary);
        Assert.Contains("offline", viewModel.StatusMessage);
        Assert.Equal(1, client.LoadCount);
    }

    [Fact]
    public async Task FeedsProjectsCarriersAndShipCargoIntoOverlay()
    {
        ColonizationProject project = Project("build-1", "Port", remaining: 100) with
        {
            Commodities = new Dictionary<string, int> { ["steel"] = 100 },
            LinkedFleetCarriers = [new ColonizationProjectFleetCarrier { MarketId = 42 }],
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [project],
                [],
                null,
                [
                    new ColonizationFleetCarrier
                    {
                        MarketId = 42,
                        Name = "ABC-123",
                        Cargo = new Dictionary<string, int> { ["steel"] = 60 },
                    },
                ]
            ),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;

        await viewModel.SetCommanderAsync("Test Cmdr");
        await viewModel.UpdateCargoAsync(
            new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "Ship", 25, [new CargoItem("steel", "Steel", 25, 0)])
        );

        ColonizationCommodityPlanRow row = Assert.Single(viewModel.CommodityOverlay.Plan.Rows);
        Assert.Equal(25, row.InShip);
        Assert.Equal(60, row.OnFleetCarriers);
    }

    [Fact]
    public async Task MultipleGameWindowsClearAndRejectAmbiguousShipCargo()
    {
        ColonizationProject project = Project("build-1", "Port", remaining: 100) with
        {
            Commodities = new Dictionary<string, int> { ["steel"] = 100 },
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([project], [], null, []),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.ShipCargoPublishingEnabled = true;
        viewModel.SetCommanderProfile("F123", true, "secret-key");
        viewModel.ApplyJournalEvents([Event("Loadout", "\"Ship\":\"python\",\"CargoCapacity\":192")]);
        await viewModel.SetCommanderAsync("Test Cmdr");
        var cargo = new CargoSnapshot(
            DateTimeOffset.UtcNow,
            "Cargo",
            "Ship",
            25,
            [new CargoItem("steel", "Steel", 25, 0)]
        );
        await viewModel.UpdateCargoAsync(cargo);
        Assert.Equal(25, Assert.Single(viewModel.CommodityOverlay.Plan.Rows).InShip);
        Assert.Equal(1, client.PublishShipCount);

        viewModel.SetSharedCargoSuppressed(true);
        await viewModel.UpdateCargoAsync(cargo with { Timestamp = cargo.Timestamp.AddSeconds(1) });

        Assert.True(viewModel.SharedCargoSuppressed);
        Assert.Equal(0, Assert.Single(viewModel.CommodityOverlay.Plan.Rows).InShip);
        Assert.Equal(1, client.PublishShipCount);
        Assert.Contains("multiple Elite windows", viewModel.ShipCargoPublishingStatus);
    }

    [Fact]
    public async Task PublishesOptedInShipCargoForVisibleProjects()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("build-1", "Port", remaining: 100)], [], null, []),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.ShipCargoPublishingEnabled = true;
        viewModel.SetCommanderProfile("F123", true, "secret-key");
        viewModel.ApplyJournalEvents([
            Event("Loadout", "\"Ship\":\"python\",\"ShipName\":\"Raven One\",\"CargoCapacity\":192"),
        ]);
        await viewModel.SetCommanderAsync("Test Cmdr");

        await viewModel.UpdateCargoAsync(
            new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "Ship", 27, [new CargoItem("steel", "Steel", 27, 0)])
        );

        Assert.Equal(1, client.PublishShipCount);
        ColonizationCurrentShip ship = Assert.IsType<ColonizationCurrentShip>(client.LastPublishedShip);
        Assert.Equal("Test Cmdr", ship.CommanderName);
        Assert.Equal("Raven One", ship.Name);
        Assert.Equal("python", ship.Type);
        Assert.Equal(192, ship.MaximumCargo);
        Assert.Equal(27, ship.Cargo["steel"]);
        Assert.Contains("Published", viewModel.ShipCargoPublishingStatus);

        await viewModel.UpdateCargoAsync(
            new CargoSnapshot(
                DateTimeOffset.UtcNow.AddSeconds(1),
                "MarketSell",
                "Ship",
                26,
                [new CargoItem("steel", "Steel", 26, 0)]
            ),
            publishCurrentShipCargo: false
        );

        Assert.Equal(26, Assert.Single(viewModel.CommodityOverlay.Plan.Rows).InShip);
        Assert.Equal(1, client.PublishShipCount);
    }

    /// <summary>Publishes only opted-in commander cargo even when every build is hidden or no builds are loaded.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PublishesShipCargoOnlyWhenOptedInRegardlessOfProjectVisibility(int projectCount)
    {
        ColonizationProject[] projects = Enumerable
            .Range(0, projectCount)
            .Select(index => Project($"hidden-{index}", $"Port {index}", remaining: 100))
            .ToArray();
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                projects,
                projects.Select(project => project.BuildId).ToArray(),
                null,
                []
            ),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.SetCommanderProfile("F123", true, "secret-key");
        viewModel.ApplyJournalEvents([Event("Loadout", "\"Ship\":\"python\",\"CargoCapacity\":192")]);
        await viewModel.SetCommanderAsync("Test Cmdr");
        var cargo = new CargoSnapshot(
            DateTimeOffset.UtcNow,
            "Cargo",
            "Ship",
            1,
            [new CargoItem("steel", "Steel", 1, 0)]
        );

        await viewModel.UpdateCargoAsync(cargo);
        Assert.Equal(0, client.PublishShipCount);

        viewModel.ShipCargoPublishingEnabled = true;
        await viewModel.UpdateCargoAsync(cargo with { Timestamp = cargo.Timestamp.AddSeconds(1) });

        Assert.Equal(1, client.PublishShipCount);
        Assert.Equal("Test Cmdr", client.LastPublishedShip!.CommanderName);
        Assert.Equal(1, client.LastPublishedShip.Cargo["steel"]);
        Assert.Contains("Published", viewModel.ShipCargoPublishingStatus);
        Assert.Equal(projectCount, viewModel.Projects.Count);
        Assert.All(viewModel.Projects, project => Assert.False(project.IsShown));
        Assert.Empty(viewModel.CommodityOverlay.Plan.Rows);

        viewModel.ShipCargoPublishingEnabled = false;
        await viewModel.UpdateCargoAsync(cargo with { Timestamp = cargo.Timestamp.AddSeconds(2) });

        Assert.Equal(1, client.PublishShipCount);
    }

    /// <summary>Keeps Raven consent, credentials, commander identity, and ship readiness required independently of builds.</summary>
    [Theory]
    [InlineData(false, true, true, true, "Enable Raven Colonial")]
    [InlineData(true, false, true, true, "Save a Raven API key")]
    [InlineData(true, true, false, true, "Load a commander profile")]
    [InlineData(true, true, true, false, "Loadout")]
    public async Task DoesNotPublishShipCargoWithoutReadyCommanderAndShip(
        bool ravenEnabled,
        bool hasApiKey,
        bool hasCommander,
        bool hasShip,
        string expectedStatus
    )
    {
        var client = new StubRavenColonialClient { Workspace = new ColonizationCommanderProjects([], [], null, []) };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = ravenEnabled;
        viewModel.ShipCargoPublishingEnabled = true;
        viewModel.SetCommanderProfile("F123", true, hasApiKey ? "secret-key" : null);
        if (hasShip)
        {
            viewModel.ApplyJournalEvents([Event("Loadout", "\"Ship\":\"python\",\"CargoCapacity\":192")]);
        }
        if (hasCommander)
        {
            await viewModel.SetCommanderAsync("Test Cmdr");
        }

        await viewModel.UpdateCargoAsync(
            new CargoSnapshot(DateTimeOffset.UtcNow, "Cargo", "Ship", 1, [new CargoItem("steel", "Steel", 1, 0)])
        );

        Assert.Equal(0, client.PublishShipCount);
        Assert.Contains(expectedStatus, viewModel.ShipCargoPublishingStatus);
    }

    [Fact]
    public async Task FeedsPostDockMarketStockIntoOverlay()
    {
        ColonizationProject project = Project("build-1", "Port", remaining: 100) with
        {
            Commodities = new Dictionary<string, int> { ["steel"] = 100 },
            LinkedFleetCarriers = [new ColonizationProjectFleetCarrier { MarketId = 42 }],
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [project],
                [],
                null,
                [
                    new ColonizationFleetCarrier
                    {
                        MarketId = 42,
                        Cargo = new Dictionary<string, int> { ["steel"] = 80 },
                    },
                ]
            ),
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.ApplyJournalEvents([
            Event("Loadout", "\"CargoCapacity\":64"),
            Event(
                "Docked",
                """
                "MarketID":900,"SystemAddress":20,"StarSystem":"Test",
                "StationName":"Supply Station","StationServices":["commodities"]
                """
            ),
        ]);
        await viewModel.UpdateMarketAsync(
            new MarketSnapshot(
                DateTimeOffset.Parse("2026-07-24T12:00:01Z", global::System.Globalization.CultureInfo.InvariantCulture),
                "Market",
                900,
                "Supply Station",
                "Coriolis",
                string.Empty,
                "Test",
                [
                    new MarketItem(
                        1,
                        "$Steel_Name;",
                        "Steel",
                        "$MARKET_category_metals;",
                        "Metals",
                        1,
                        1,
                        1,
                        1,
                        0,
                        50,
                        0,
                        true,
                        false,
                        false
                    ),
                ]
            )
        );

        ColonizationCommodityPlanRow row = Assert.Single(viewModel.CommodityOverlay.Plan.Rows);
        Assert.True(row.IsAvailableAtCurrentMarket);
        Assert.True(row.CanCompleteFleetCarrierLoad);
    }

    [Fact]
    public async Task SavesCommanderKeyWithoutExposingItInStatus()
    {
        var client = new StubRavenColonialClient();
        ColonizationViewModel viewModel = Create(client);
        viewModel.SetCommanderProfile("F123", isOdyssey: true, apiKey: null);
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.RavenApiKey = "secret-key";

        await viewModel.SaveRavenApiKeyAsync();

        var store = new CommanderProfileStore(directory);
        CommanderProfileLoadResult profile = await store.LoadAsync("F123", isOdyssey: true);
        Assert.Equal("secret-key", profile.Data?.RavenColonialApiKey);
        Assert.True(viewModel.HasStoredRavenApiKey);
        Assert.Equal(1, client.ValidateApiKeyCount);
        Assert.DoesNotContain("secret-key", viewModel.RavenCredentialStatus);
    }

    [Fact]
    public async Task RefusesRavenKeyOwnedByDifferentCommander()
    {
        var client = new StubRavenColonialClient { ValidatedCommanderName = "Other Cmdr" };
        var store = new CommanderProfileStore(directory);
        await store.SaveRavenColonialApiKeyAsync("F123", "Test Cmdr", isOdyssey: true, "existing-key");
        string profilePath = Assert.Single(Directory.GetFiles(directory, "*.json"));
        byte[] originalBytes = await File.ReadAllBytesAsync(profilePath);
        ColonizationViewModel viewModel = Create(client);
        viewModel.SetCommanderProfile("F123", isOdyssey: true, apiKey: "existing-key");
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.RavenApiKey = "wrong-key";

        await viewModel.SaveRavenApiKeyAsync();

        CommanderProfileLoadResult profile = await store.LoadAsync("F123", isOdyssey: true);
        Assert.Equal("existing-key", profile.Data?.RavenColonialApiKey);
        Assert.True(viewModel.HasStoredRavenApiKey);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(profilePath));
        Assert.Contains("Other Cmdr", viewModel.RavenCredentialStatus);
        Assert.Contains("Test Cmdr", viewModel.RavenCredentialStatus);
        Assert.DoesNotContain("wrong-key", viewModel.RavenCredentialStatus);
    }

    [Fact]
    public async Task SyncsLinkedCarrierOnlyAfterExplicitOptIn()
    {
        ColonizationProject project = Project("build-1", "Port", remaining: 100) with
        {
            Commodities = new Dictionary<string, int> { ["steel"] = 100 },
            LinkedFleetCarriers = [new ColonizationProjectFleetCarrier { MarketId = 42 }],
        };
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            DisplayName = "Supply carrier",
            Cargo = new Dictionary<string, int> { ["steel"] = 75 },
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([project], [], null, [carrier]),
            FleetCarrierResponse = carrier,
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.SetCommanderProfile("F123", isOdyssey: true, apiKey: "secret-key");
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":42,"SystemAddress":20,"StarSystem":"Test",
                "StationName":"Supply carrier ABC-123","StationType":"FleetCarrier",
                "StationServices":["commodities"]
                """
            ),
        ]);
        var market = new MarketSnapshot(
            DateTimeOffset.Parse("2026-07-24T12:00:01Z", global::System.Globalization.CultureInfo.InvariantCulture),
            "Market",
            42,
            "Supply carrier ABC-123",
            "FleetCarrier",
            "all",
            "Test",
            [
                new MarketItem(
                    1,
                    "$Steel_Name;",
                    "Steel",
                    "$MARKET_category_metals;",
                    "Metals",
                    1,
                    1,
                    1,
                    1,
                    0,
                    80,
                    0,
                    true,
                    false,
                    false
                ),
            ]
        );

        await viewModel.UpdateMarketAsync(market);
        Assert.Equal(0, client.ReplaceCargoCount);

        viewModel.FleetCarrierCargoSyncEnabled = true;
        await viewModel.UpdateMarketAsync(market with { Timestamp = market.Timestamp.AddSeconds(1) });

        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.Equal(80, client.LastReplacement?["steel"]);
        Assert.Contains("Updated 1 cargo", viewModel.FleetCarrierSyncStatus);
        Assert.False(viewModel.CommodityOverlay.HasPendingCargo);
    }

    [Fact]
    public async Task AdjustsLinkedCarrierFromLiveCargoEventsOnlyAfterOptIn()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            Cargo = new Dictionary<string, int> { ["steel"] = 75, ["water"] = 10 },
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([], [], null, [carrier]),
            FleetCarrierResponse = carrier,
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.SetCommanderProfile("F123", isOdyssey: true, apiKey: "secret-key");
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":42,"SystemAddress":20,"StarSystem":"Test",
                "StationName":"ABC-123","StationType":"FleetCarrier",
                "StationServices":["commodities"]
                """
            ),
        ]);
        viewModel.UpdateStatus(new EliteStatus { Flags = StatusFlags.InMainShip });
        JournalEventEnvelope bought = Event("MarketBuy", "\"MarketID\":42,\"Type\":\"Steel\",\"Count\":5");

        await viewModel.SynchronizeLiveProjectsAsync([bought], allowPublishing: true);
        Assert.Empty(client.FleetCarrierAdjustments);

        viewModel.FleetCarrierCargoSyncEnabled = true;
        await viewModel.SynchronizeLiveProjectsAsync(
            [
                bought,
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
        Assert.Contains("CargoTransfer", viewModel.StatusMessage);
        Assert.False(viewModel.CommodityOverlay.HasPendingCargo);

        await viewModel.SynchronizeLiveProjectsAsync([bought], allowPublishing: false);
        Assert.Equal(3, client.FleetCarrierAdjustments.Count);
    }

    [Fact]
    public async Task SeedsCapiManifestOncePerSessionThenIgnoresLaterSnapshots()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "ABC-123",
            Cargo = new Dictionary<string, int> { ["steel"] = 75 },
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([], [], null, [carrier]),
            FleetCarrierResponse = carrier,
        };
        ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        viewModel.SetCommanderProfile("F123", isOdyssey: true, apiKey: "secret-key");
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.FleetCarrierCargoSyncEnabled = true;

        await viewModel.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 90));
        Assert.Equal(1, client.ReplaceCargoCount);
        Assert.Equal(90, client.LastReplacement?["steel"]);

        await viewModel.SeedLinkedCarrierCargoFromCapiAsync(LinkedCarrierCapiSnapshot(isDocked: false, steel: 40));
        Assert.Equal(1, client.ReplaceCargoCount);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Replays a failed docking lookup with immediate retry delays and a known active system.
    /// </summary>
    private async Task<(
        ColonizationViewModel ViewModel,
        StubRavenColonialClient Client,
        JournalEventEnvelope Docked
    )> CreateFailedSiteRepairAsync(bool provideSystemContext = true)
    {
        var client = new StubRavenColonialClient();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            client.SystemSiteFailures.Enqueue(new HttpRequestException("server unavailable for system 20"));
        }
        ColonizationViewModel viewModel = Create(client, (_, _) => Task.CompletedTask);
        viewModel.IsEnabled = true;
        viewModel.SetCommanderProfile("F123", true, "secret-key");
        await viewModel.SetCommanderAsync("Test Cmdr");
        if (provideSystemContext)
        {
            viewModel.UpdateSystemContext("Failing System", null, 20);
        }
        JournalEventEnvelope docked = Event(
            "Docked",
            """
            "MarketID":4310999999,"SystemAddress":20,"StarSystem":"Failing System",
            "StationName":"Dampier Gateway","StationType":"Outpost"
            """
        );
        viewModel.ApplyJournalEvents([docked]);
        await viewModel.SynchronizeLiveProjectsAsync([docked], allowPublishing: true);
        Assert.Contains("server unavailable", viewModel.StatusMessage);
        return (viewModel, client, docked);
    }

    internal ColonizationViewModel Create(
        StubRavenColonialClient client,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null
    )
    {
        return new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")),
            client,
            ColonizationBuildCatalog.LoadEmbedded(),
            new CommanderProfileStore(directory),
            delayAsync: delayAsync
        );
    }

    private static MarketSnapshot LinkedCarrierMarket(int stock, string stationName = "ABC-123")
    {
        return new MarketSnapshot(
            DateTimeOffset.Parse("2026-07-24T12:00:01Z", global::System.Globalization.CultureInfo.InvariantCulture),
            "Market",
            42,
            stationName,
            "FleetCarrier",
            "all",
            "Test",
            [
                new MarketItem(
                    1,
                    "$Steel_Name;",
                    "Steel",
                    "$commodity_metals;",
                    "Metals",
                    0,
                    100,
                    100,
                    1,
                    0,
                    stock,
                    0,
                    true,
                    false,
                    false
                ),
            ]
        );
    }

    private static FrontierAccountSnapshot LinkedCarrierCapiSnapshot(bool isDocked, int steel)
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-09-18T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        var carrier = new FrontierCarrierSnapshot(
            "ABC-123",
            "ABC-123",
            "Test",
            "NormalOperation",
            "All",
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            [],
            [new FrontierInventorySnapshot("Commodity", "Steel", steel, 0)],
            [],
            [],
            [],
            [],
            Market: new FrontierMarketSnapshot(42, "ABC-123", "FleetCarrier", [], [], [], [], [], [], fetchedAt)
        );
        return new FrontierAccountSnapshot(
            "Test Cmdr",
            0,
            0,
            isDocked,
            true,
            "Test",
            "ABC-123",
            null,
            [],
            [],
            [],
            carrier,
            fetchedAt,
            CarrierFetchedAt: fetchedAt
        );
    }

    private static ColonizationProject Project(
        string id,
        string name,
        int remaining,
        long marketId = 0,
        long systemAddress = 0,
        string? factionName = null,
        string? architectName = null
    )
    {
        return new ColonizationProject
        {
            BuildId = id,
            BuildType = "no_truss",
            BuildName = name,
            SystemName = "Test System",
            MarketId = marketId,
            SystemAddress = systemAddress,
            FactionName = factionName,
            ArchitectName = architectName,
            MaximumRequired = 1_000,
            RemainingRequired = remaining,
            Commodities = new Dictionary<string, int> { ["steel"] = remaining },
        };
    }

    private static JournalEventEnvelope Event(string eventName, string properties)
    {
        string propertySuffix = string.IsNullOrWhiteSpace(properties) ? string.Empty : "," + properties;
        string json = $$"""
            {"timestamp":"2026-07-24T12:00:00Z","event":"{{eventName}}"{{propertySuffix}}}
            """;
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? result, out string? error), error);
        return result!;
    }

    internal sealed partial class StubRavenColonialClient : IRavenColonialClient, IRavenColonialPlanningSystemReader
    {
        public IReadOnlyList<ColonizationSystemRecord> DiscoveredPlanningSystems { get; set; } = [];

        public Task<IReadOnlyList<ColonizationSystemRecord>>? PlanningDiscoveryTask { get; set; }

        public Func<
            string,
            CancellationToken,
            Task<IReadOnlyList<ColonizationSystemRecord>>
        >? LoadPlanningDiscovery { get; set; }

        public Exception? PlanningDiscoveryFailure { get; set; }

        public List<string> PlanningDiscoveryCommanders { get; } = [];

        public Task<IReadOnlyList<ColonizationSystemRecord>> GetCommanderPlanningSystemsAsync(
            string commander,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            PlanningDiscoveryCommanders.Add(commander);
            return LoadPlanningDiscovery?.Invoke(commander, cancellationToken)
                ?? PlanningDiscoveryTask
                ?? (
                    PlanningDiscoveryFailure is null
                        ? Task.FromResult(DiscoveredPlanningSystems)
                        : Task.FromException<IReadOnlyList<ColonizationSystemRecord>>(PlanningDiscoveryFailure)
                );
        }

        public ColonizationCommanderProjects Workspace { get; set; } = new([], [], null, []);

        public Exception? Failure { get; set; }

        /// <summary>Controls commander workspace responses and their completion order during profile changes.</summary>
        public Func<string, Task<ColonizationCommanderProjects>>? LoadWorkspace { get; set; }

        /// <summary>Controls absolute cargo replacement while journal transactions arrive concurrently.</summary>
        public Func<
            IReadOnlyDictionary<string, int>,
            Task<IReadOnlyDictionary<string, int>>
        >? ReplaceCargo { get; set; }

        /// <summary>Injects ordered relative cargo failures to test retained writes and safe retries.</summary>
        public Queue<Exception> AdjustmentFailures { get; } = new();

        /// <summary>Holds a relative cargo response while a newer market snapshot reconciles the pending write.</summary>
        public Task<IReadOnlyDictionary<string, int>>? AdjustmentResponseTask { get; set; }

        /// <summary>Injects contribution failures to distinguish definite rejection from uncertain credit.</summary>
        public Queue<Exception> ContributionFailures { get; } = new();

        /// <summary>Delays delivery acknowledgement while profile ownership or checkbox selection changes.</summary>
        public Task? ContributionResponseTask { get; set; }

        /// <summary>Records cancellation forwarded from journal monitoring to the delivery request.</summary>
        public CancellationToken LastContributionCancellation { get; private set; }

        public string? ValidatedCommanderName { get; set; } = "Test Cmdr";

        public TaskCompletionSource<string?>? ApiKeyValidation { get; set; }

        public int LoadCount { get; private set; }

        public int SaveCount { get; private set; }

        public int ValidateApiKeyCount { get; private set; }

        public int ReplaceCargoCount { get; private set; }

        public int GetFleetCarrierCount { get; private set; }

        public int PublishCarrierCount { get; private set; }

        public int PublishShipCount { get; private set; }

        public List<FleetCarrierAdjustmentCall> FleetCarrierAdjustments { get; } = [];

        public int SiteProjectLoadCount { get; private set; }

        public int SystemSiteLoadCount { get; private set; }

        public int MarkCompleteCount { get; private set; }

        public List<ColonizationProjectUpdate> ProjectUpdates { get; } = [];

        public List<ContributionCall> Contributions { get; } = [];

        public List<string?> PrimaryProjectRequests { get; } = [];

        public List<LinkCall> LinkRequests { get; } = [];

        public List<LinkCall> UnlinkRequests { get; } = [];

        public List<SystemUpdateCall> SystemUpdates { get; } = [];

        public Task<ColonizationSystemRecord>? SystemPublishTask { get; set; }

        public List<SystemSitePatchCall> SystemSitePatches { get; } = [];

        public Queue<Exception> SystemSiteFailures { get; } = new();

        /// <summary>Records the systems queried during dock repair to detect retries leaking across contexts.</summary>
        public List<string> SystemSiteRequests { get; } = [];

        /// <summary>Delays site retrieval to test repair warnings arriving after the commander leaves the system.</summary>
        public Task<IReadOnlyList<ColonizationSystemSite>>? SystemSiteResponseTask { get; set; }

        /// <summary>Injects a site repair failure without altering unrelated project or cargo responses.</summary>
        public Exception? SystemSitePatchFailure { get; set; }

        /// <summary>Injects completion failures so tests can verify completion is retried without duplicate deliveries.</summary>
        public Queue<Exception> ProjectCompletionFailures { get; } = new();

        public IReadOnlyList<ColonizationSystemSite> SystemSitesResponse { get; set; } = [];
        public Dictionary<string, ColonizationSystemRecord>? PlanningSystems { get; set; }
        public Task<ColonizationSystemRecord>? PlanningSystemTask { get; set; }
        public Func<string, CancellationToken, Task<ColonizationSystemRecord>>? LoadPlanningSystem { get; set; }
        public HttpRequestException? PlanningSystemFailure { get; set; }

        public ColonizationCurrentShip? LastPublishedShip { get; private set; }

        public ColonizationFleetCarrier? FleetCarrierResponse { get; set; }

        public ColonizationFleetCarrierRegistration? LastCarrierRegistration { get; private set; }

        public ColonizationProject? SiteProjectResponse { get; set; }

        public IReadOnlyDictionary<string, int>? LastReplacement { get; private set; }

        public IReadOnlyList<string> LastSavedHiddenIds { get; private set; } = [];

        /// <summary>Returns a controllable commander workspace for refresh and profile-switch regressions.</summary>
        public Task<ColonizationCommanderProjects> GetCommanderProjectsAsync(
            string commanderName,
            CancellationToken cancellationToken = default
        )
        {
            LoadCount++;
            if (LoadWorkspace is not null)
            {
                return LoadWorkspace(commanderName).WaitAsync(cancellationToken);
            }
            return Failure is null
                ? Task.FromResult(Workspace)
                : Task.FromException<ColonizationCommanderProjects>(Failure);
        }

        public Task<string?> GetCommanderByApiKeyAsync(string apiKey, CancellationToken cancellationToken = default)
        {
            ValidateApiKeyCount++;
            return ApiKeyValidation?.Task ?? Task.FromResult(ValidatedCommanderName);
        }

        public Task<IReadOnlyList<string>> SaveHiddenProjectIdsAsync(
            string commanderName,
            IEnumerable<string> hiddenProjectIds,
            CancellationToken cancellationToken = default
        )
        {
            SaveCount++;
            LastSavedHiddenIds = hiddenProjectIds.ToArray();
            return Task.FromResult(LastSavedHiddenIds);
        }

        /// <summary>Controls retained-project reads for cancellation and selection-preservation regressions.</summary>
        public Func<string, CancellationToken, Task<ColonizationProject?>>? LoadProject { get; set; }

        public Task<ColonizationProject?> GetProjectAsync(string buildId, CancellationToken cancellationToken = default)
        {
            if (LoadProject is not null)
            {
                return LoadProject(buildId, cancellationToken);
            }
            return Task.FromResult(
                Workspace.Projects.FirstOrDefault(project => project.BuildId == buildId)
                    ?? (SiteProjectResponse?.BuildId == buildId ? SiteProjectResponse : null)
            );
        }

        public Task<ColonizationProject?> GetProjectAsync(
            long systemAddress,
            long marketId,
            CancellationToken cancellationToken = default
        )
        {
            SiteProjectLoadCount++;
            return Task.FromResult(SiteProjectResponse);
        }

        /// <summary>Applies supplied metadata and commodity fields to the fake project without altering omitted fields.</summary>
        public Task<ColonizationProject> UpdateProjectAsync(
            ColonizationProjectUpdate update,
            CancellationToken cancellationToken = default
        )
        {
            ProjectUpdates.Add(update);
            ColonizationProject source =
                Workspace.Projects.FirstOrDefault(project =>
                    string.Equals(project.BuildId, update.BuildId, StringComparison.OrdinalIgnoreCase)
                )
                ?? (
                    SiteProjectResponse is { } site
                    && string.Equals(site.BuildId, update.BuildId, StringComparison.OrdinalIgnoreCase)
                        ? site
                        : null
                )
                ?? new ColonizationProject
                {
                    BuildId = update.BuildId,
                    BuildName = update.BuildId,
                    Commodities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                };
            Dictionary<string, int> commodities = new(source.Commodities, StringComparer.OrdinalIgnoreCase);
            if (update.Commodities is not null)
            {
                foreach (KeyValuePair<string, int> pair in update.Commodities)
                {
                    commodities[pair.Key] = pair.Value;
                }
            }

            int remaining = update.Commodities is null
                ? source.RemainingRequired
                : commodities.Values.Sum(value => Math.Max(0, value));
            ColonizationProject updated = source with
            {
                BodyNumber = update.BodyNumber ?? source.BodyNumber,
                BodyName = update.BodyName ?? source.BodyName,
                FactionName = update.FactionName ?? source.FactionName,
                MaximumRequired = update.MaximumRequired ?? source.MaximumRequired,
                RemainingRequired = remaining,
                Commodities = commodities,
            };
            if (Workspace.Projects.Any(project => project.BuildId == updated.BuildId))
            {
                Workspace = Workspace with
                {
                    Projects = Workspace
                        .Projects.Select(project => project.BuildId == updated.BuildId ? updated : project)
                        .ToArray(),
                };
            }

            if (
                SiteProjectResponse is not null
                && string.Equals(SiteProjectResponse.BuildId, updated.BuildId, StringComparison.OrdinalIgnoreCase)
            )
            {
                SiteProjectResponse = updated;
            }

            return Task.FromResult(updated);
        }

        /// <summary>
        /// Records completion attempts and supplies queued failures to exercise retry behavior.
        /// </summary>
        public Task MarkProjectCompleteAsync(string buildId, CancellationToken cancellationToken = default)
        {
            MarkCompleteCount++;
            return ProjectCompletionFailures.TryDequeue(out Exception? failure)
                ? Task.FromException(failure)
                : Task.CompletedTask;
        }

        /// <summary>Records attempted delivery uploads and injects controlled failures for recovery tests.</summary>
        public Task ContributeToProjectAsync(
            string buildId,
            string commanderName,
            IReadOnlyDictionary<string, int> contributions,
            CancellationToken cancellationToken = default
        )
        {
            LastContributionCancellation = cancellationToken;
            Contributions.Add(new ContributionCall(buildId, commanderName, contributions));
            return ContributionFailures.TryDequeue(out Exception? failure)
                ? Task.FromException(failure)
                : ContributionResponseTask ?? Task.CompletedTask;
        }

        public Task SetPrimaryProjectAsync(
            string commanderName,
            string? buildId,
            CancellationToken cancellationToken = default
        )
        {
            PrimaryProjectRequests.Add(buildId);
            return Task.CompletedTask;
        }

        public Task LinkCommanderAsync(
            string buildId,
            string commanderName,
            CancellationToken cancellationToken = default
        )
        {
            LinkRequests.Add(new LinkCall(buildId, commanderName));
            return Task.CompletedTask;
        }

        public Task UnlinkCommanderAsync(
            string buildId,
            string commanderName,
            CancellationToken cancellationToken = default
        )
        {
            UnlinkRequests.Add(new LinkCall(buildId, commanderName));
            return Task.CompletedTask;
        }

        /// <summary>
        /// Records lookup targets and supplies controlled failures or pending responses for recovery tests.
        /// </summary>
        public Task<IReadOnlyList<ColonizationSystemSite>> GetSystemSitesAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        )
        {
            SystemSiteLoadCount++;
            SystemSiteRequests.Add(systemNameOrAddress);
            return SystemSiteResponseTask
                ?? (
                    SystemSiteFailures.TryDequeue(out Exception? failure)
                        ? Task.FromException<IReadOnlyList<ColonizationSystemSite>>(failure)
                        : Task.FromResult(SystemSitesResponse)
                );
        }

        public Task<string?> GetSystemArchitectAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        )
        {
            return Task.FromResult<string?>(null);
        }

        public Task<ColonizationSystemRecord> GetSystemAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) =>
            LoadPlanningSystem?.Invoke(systemNameOrAddress, cancellationToken)
            ?? PlanningSystemTask
            ?? (
                PlanningSystemFailure is not null
                    ? Task.FromException<ColonizationSystemRecord>(PlanningSystemFailure)
                    : Task.FromResult(
                        PlanningSystems?.GetValueOrDefault(systemNameOrAddress)
                            ?? new ColonizationSystemRecord
                            {
                                Name = systemNameOrAddress,
                                SystemAddress = 42,
                                Sites = SystemSitesResponse.ToList(),
                            }
                    )
            );

        public Task<ColonizationSystemRecord> ImportSystemBodiesAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationSystemRecord> UpdateSystemSitesAsync(
            string systemNameOrAddress,
            ColonizationSystemSiteUpdate update,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            SystemUpdates.Add(new SystemUpdateCall(systemNameOrAddress, update, apiKey));
            return SystemPublishTask
                ?? Task.FromResult(
                    new ColonizationSystemRecord
                    {
                        SystemAddress = 42,
                        Name = systemNameOrAddress,
                        Architect = update.Architect,
                        Sites = update.UpdatedSites,
                    }
                );
        }

        /// <summary>
        /// Records site patch attempts and can fail them independently of successful site lookups.
        /// </summary>
        public Task PatchSystemSiteAsync(
            string systemNameOrAddress,
            string siteId,
            ColonizationSystemSitePatch patch,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            SystemSitePatches.Add(new SystemSitePatchCall(systemNameOrAddress, siteId, patch, apiKey));
            return SystemSitePatchFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }

        public Task<ColonizationProject?> CreateProjectAsync(
            ColonizationProjectCreate project,
            CancellationToken cancellationToken = default
        )
        {
            return Task.FromResult<ColonizationProject?>(null);
        }

        public TaskCompletionSource<bool>? GateGetFleetCarrier { get; set; }

        public ManualResetEventSlim? EnteredGetFleetCarrier { get; set; }

        public async Task<ColonizationFleetCarrier?> GetFleetCarrierAsync(
            long marketId,
            CancellationToken cancellationToken = default
        )
        {
            GetFleetCarrierCount++;
            EnteredGetFleetCarrier?.Set();
            if (GateGetFleetCarrier is not null)
            {
                await GateGetFleetCarrier.Task.WaitAsync(cancellationToken);
            }

            return FleetCarrierResponse;
        }

        public Task<ColonizationFleetCarrier> PublishFleetCarrierAsync(
            ColonizationFleetCarrierRegistration carrier,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            PublishCarrierCount++;
            LastCarrierRegistration = carrier;
            return Task.FromResult(
                FleetCarrierResponse
                    ?? new()
                    {
                        MarketId = carrier.MarketId,
                        Name = carrier.Name,
                        DisplayName = carrier.DisplayName,
                    }
            );
        }

        /// <summary>Returns a controllable replacement result to reproduce concurrent carrier baseline writes.</summary>
        public Task<IReadOnlyDictionary<string, int>> ReplaceFleetCarrierCargoAsync(
            long marketId,
            IReadOnlyDictionary<string, int> cargo,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            ReplaceCargoCount++;
            LastReplacement = cargo;
            if (ReplaceCargo is not null)
            {
                return ReplaceCargo(cargo);
            }
            var updated = new Dictionary<string, int>(
                FleetCarrierResponse?.Cargo ?? [],
                StringComparer.OrdinalIgnoreCase
            );
            foreach (KeyValuePair<string, int> pair in cargo)
            {
                updated[pair.Key] = pair.Value;
            }

            return Task.FromResult<IReadOnlyDictionary<string, int>>(updated);
        }

        /// <summary>Records relative cargo adjustments and injects transport or service failures for reconciliation tests.</summary>
        public Task<IReadOnlyDictionary<string, int>> AdjustFleetCarrierCargoAsync(
            long marketId,
            IReadOnlyDictionary<string, int> cargoChanges,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            FleetCarrierAdjustments.Add(
                new FleetCarrierAdjustmentCall(
                    marketId,
                    new Dictionary<string, int>(cargoChanges, StringComparer.OrdinalIgnoreCase)
                )
            );
            if (AdjustmentFailures.TryDequeue(out Exception? failure))
            {
                return Task.FromException<IReadOnlyDictionary<string, int>>(failure);
            }
            if (AdjustmentResponseTask is { } response)
            {
                return response;
            }
            var updated = new Dictionary<string, int>(
                FleetCarrierResponse?.Cargo ?? [],
                StringComparer.OrdinalIgnoreCase
            );
            foreach (KeyValuePair<string, int> pair in cargoChanges)
            {
                updated[pair.Key] = Math.Max(0, updated.GetValueOrDefault(pair.Key) + pair.Value);
            }

            if (FleetCarrierResponse is not null)
            {
                FleetCarrierResponse = FleetCarrierResponse with { Cargo = updated };
            }

            return Task.FromResult<IReadOnlyDictionary<string, int>>(updated);
        }

        public Task PublishCurrentShipAsync(
            ColonizationCurrentShip ship,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            PublishShipCount++;
            LastPublishedShip = ship;
            return Task.CompletedTask;
        }
    }

    internal sealed record ContributionCall(
        string BuildId,
        string CommanderName,
        IReadOnlyDictionary<string, int> Commodities
    );

    internal sealed record LinkCall(string BuildId, string CommanderName);

    internal sealed record SystemUpdateCall(
        string SystemNameOrAddress,
        ColonizationSystemSiteUpdate Update,
        string ApiKey
    );

    internal sealed record SystemSitePatchCall(
        string SystemNameOrAddress,
        string SiteId,
        ColonizationSystemSitePatch Patch,
        string ApiKey
    );

    internal sealed record FleetCarrierAdjustmentCall(long MarketId, IReadOnlyDictionary<string, int> Changes);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConsentCycleKeepsSelectedPlansAndShoppingListUntilAuthoritativeRefresh(bool edit)
    {
        var clock = new PlanningSaveClock();
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.MarketSearchFactory = () =>
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
            ]);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        if (edit)
        {
            model.SystemEditor.Sites[0].Name = "Unsaved local plan";
        }
        ColonizationProjectRowViewModel plan = Assert.Single(model.Projects, row => row.Project.IsPlanned);
        string id = plan.Project.BuildId;
        string name = plan.BuildName;
        plan.IsShoppingSelected = true;
        model.SelectedWorkspaceTabIndex = 1;
        await model.MarketSearchWorkspace!.SearchAsync();
        model.MarketSearchWorkspace.Results[0].AvailableSupplies[0].ToggleWishListCommand.Execute(null);
        long quantity = Assert.Single(model.MarketSearchWorkspace.CaptureState().WishList).Quantity;
        Task pending = model.PlannedSystemsSaveTask;
        model.IsEnabled = false;
        Assert.Empty(model.Projects);
        Assert.False(model.CanSearchMarkets);
        client.LoadPlanningSystem = (_, _) =>
            Task.FromException<ColonizationSystemRecord>(new HttpRequestException("Planning is offline"));
        model.IsEnabled = true;
        await model.RefreshAsync();
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Contains(id, store.LoadShopping("Test Cmdr")!.ProjectIds);
        ColonizationProjectRowViewModel restored = Assert.Single(model.Projects, row => row.Project.IsPlanned);
        Assert.Equal(name, restored.BuildName);
        Assert.True(restored.IsShoppingSelected);
        Assert.Equal(quantity, Assert.Single(model.MarketSearchWorkspace.CaptureState().WishList).Quantity);
        Assert.Equal(quantity, Assert.Single(store.LoadShopping("Test Cmdr")!.Search!.WishList).Quantity);
        client.LoadPlanningSystem = (_, _) =>
            Task.FromResult(new ColonizationSystemRecord { Name = "Sol", SystemAddress = 42 });
        await model.RefreshAsync();
        Assert.Empty(store.LoadShopping("Test Cmdr")!.ProjectIds);
        Assert.Null(model.MarketSearchWorkspace);
        Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned);
        clock.ReleaseAll();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(store.LoadPlannedSystems("Test Cmdr"));
    }

    [Fact]
    public async Task PlannedFocusTracksCatalogNeedsAndCarrierCargoWithoutPublishingSyntheticBuild()
    {
        StubRavenColonialClient client = FocusClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.RefreshAsync();
        ColonizationProjectRowViewModel plan = model.Projects.Single(row => row.Project.IsPlanned);
        plan.IsShown = false;

        Assert.Equal("Make Focus", plan.FocusActionLabel);
        Assert.True(plan.ToggleFocusCommand.CanExecute(null));
        await model.ToggleFocusProjectAsync(plan);

        ColonizationProjectRowViewModel focused = model.Projects.Single(row => row.Project.IsPlanned);
        Assert.True(focused.IsFocused);
        Assert.Equal("FOCUS", focused.FocusLabel);
        Assert.Equal("Clear Focus", focused.FocusActionLabel);
        Assert.False(model.Projects.Single(row => !row.Project.IsPlanned).IsFocused);
        Assert.Contains("Test Project (Plan)", model.CommodityOverlay.Plan.Title);
        ColonizationCommodityPlanRow steel = model.CommodityOverlay.Plan.Rows.Single(row => row.Commodity == "steel");
        Assert.Equal(plan.Project.Commodities["steel"], steel.Needed);
        Assert.Equal(85, steel.OnFleetCarriers);
        model.SelectedPlanningCarrierMarketId = 99;
        Assert.Equal(60, model.CommodityOverlay.Plan.Rows.Single(row => row.Commodity == "steel").OnFleetCarriers);
        model.SelectedPlanningCarrierMarketId = 100;
        Assert.Equal(25, model.CommodityOverlay.Plan.Rows.Single(row => row.Commodity == "steel").OnFleetCarriers);
        Assert.Empty(client.PrimaryProjectRequests);
    }

    [Fact]
    public async Task PlannedFocusSurvivesRefreshTravelRestartAndCommanderChanges()
    {
        StubRavenColonialClient client = FocusClient();
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.IsPlanned));
            await model.RefreshAsync();
            Assert.True(model.Projects.Single(row => row.Project.IsPlanned).IsFocused);
            model.UpdateSystemContext("Achenar", null, 43);
            await model.RefreshAsync();
            Assert.True(model.Projects.Single(row => row.Project.IsPlanned).IsFocused);
        }
        using ColonizationViewModel reopened = Create(client);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.True(reopened.Projects.Single(row => row.Project.IsPlanned).IsFocused);
        await reopened.SetCommanderAsync("Other Cmdr");
        Assert.False(reopened.Projects.Single(row => row.Project.IsPlanned).IsFocused);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.True(reopened.Projects.Single(row => row.Project.IsPlanned).IsFocused);
        Assert.Empty(client.PrimaryProjectRequests);
    }

    [Fact]
    public async Task ClearingPlannedFocusRestoresShowAggregateAndCanSwitchBackToLiveFocus()
    {
        StubRavenColonialClient client = FocusClient();
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.IsPlanned));
            await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.IsPlanned));
            Assert.DoesNotContain(model.Projects, row => row.IsFocused);
            Assert.Equal(
                model.Projects.Sum(row => row.Project.RemainingRequired),
                model.CommodityOverlay.Plan.TotalRemaining
            );
        }
        using ColonizationViewModel reopened = Create(client);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.DoesNotContain(reopened.Projects, row => row.IsFocused);
        await reopened.ToggleFocusProjectAsync(reopened.Projects.Single(row => row.Project.IsPlanned));
        await reopened.ToggleFocusProjectAsync(reopened.Projects.Single(row => !row.Project.IsPlanned));
        Assert.Equal("active", Assert.Single(client.PrimaryProjectRequests));
        Assert.Equal("active", Assert.Single(reopened.Projects, row => row.IsFocused).Project.BuildId);
        Assert.Equal(100, reopened.CommodityOverlay.Plan.TotalRemaining);
        await reopened.ToggleFocusProjectAsync(reopened.Projects.Single(row => row.IsFocused));
        Assert.Null(client.PrimaryProjectRequests[1]);
        Assert.DoesNotContain(reopened.Projects, row => row.IsFocused);
    }

    [Fact]
    public async Task FailedLocalFocusSaveKeepsThePreviousFocus()
    {
        StubRavenColonialClient client = FocusClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        string path = Path.Combine(directory, "ui.json");
        File.Delete(path);
        Directory.CreateDirectory(path);
        await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.IsPlanned));
        Assert.Equal("active", Assert.Single(model.Projects, row => row.IsFocused).Project.BuildId);
        Assert.Contains("could not be saved", model.StatusMessage);
        Assert.False(model.IsBusy);
        Assert.Empty(client.PrimaryProjectRequests);
    }

    private static StubRavenColonialClient FocusClient() =>
        new()
        {
            Workspace = new(
                [Project("active", "Active", 100) with { SystemName = "Sol" }],
                [],
                "active",
                [
                    new()
                    {
                        MarketId = 99,
                        Name = "AAA-111",
                        Cargo = new() { ["steel"] = 60 },
                    },
                    new()
                    {
                        MarketId = 100,
                        Name = "BBB-222",
                        Cargo = new() { ["steel"] = 25 },
                    },
                ]
            ),
            PlanningSystems = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Sol"] = new()
                {
                    Name = "Sol",
                    SystemAddress = 42,
                    Architect = "Test Cmdr",
                    Sites =
                    [
                        new()
                        {
                            Id = "planned",
                            Name = "Test Project",
                            BuildType = "asteroid",
                            Status = ColonizationSystemSiteStatus.Plan,
                        },
                    ],
                },
                ["Achenar"] = new() { Name = "Achenar", SystemAddress = 43 },
            },
        };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarketCarrierSelectionMirrorsUseCarrierAndPersists(bool useDifference)
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [Project("one", "Port", 100)],
                [],
                null,
                [
                    new()
                    {
                        MarketId = 42,
                        Name = "AAA-111",
                        Cargo = new() { ["steel"] = 60 },
                    },
                ]
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        using ColonizationShoppingViewModel search = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        search.UseCarrierDifference = useDifference;
        search.SelectedCarrier = search.CarrierOptions.Single(carrier => carrier.MarketId == 42);
        Assert.Equal(42, model.SelectedPlanningCarrierMarketId);
        Assert.Equal(
            42,
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")).LoadPlanningCarrier("Test Cmdr")
        );
        model.SelectedPlanningCarrierMarketId = 0;
        Assert.Equal(0, search.SelectedCarrier.MarketId);
        Assert.Equal(useDifference, search.UseCarrierDifference);
    }

    [Fact]
    public async Task CurrentSystemPlannedSitesAppearAsProjectsAndSupplyMarketNeeds()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("one", "Active", 100) with { SystemName = "Sol" }], [], null, []),
            SystemSitesResponse =
            [
                new()
                {
                    Id = "planned",
                    Name = "Test Project",
                    BuildType = "asteroid",
                    Status = ColonizationSystemSiteStatus.Plan,
                },
            ],
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.RefreshAsync();
        ColonizationProjectRowViewModel plan = Assert.Single(
            model.Projects,
            row => row.BuildName == "Test Project (Plan)"
        );
        Assert.True(plan.Project.RemainingRequired > 0);
        Assert.StartsWith("~", plan.ProgressText);
        Assert.Contains("catalog", plan.ProjectPreviewHint);
        Assert.NotEmpty(plan.Project.Commodities);
        plan.IsShoppingSelected = true;
        model.SelectedWorkspaceTabIndex = 1;
        Assert.NotEmpty(model.MarketSearchWorkspace!.VisibleNeeds);
        Assert.Contains(plan.Project.BuildId, model.MarketSearchWorkspace.ProjectIds);
    }

    [Fact]
    public async Task PlannedShoppingListAndOverlayChoiceSurviveTravelRestartAndCommanderChanges()
    {
        var home = new ColonizationSystemRecord
        {
            Name = "Sol",
            SystemAddress = 42,
            Architect = "Test Cmdr",
            Bodies = [],
            Sites =
            [
                new()
                {
                    Id = "p",
                    Name = "Test Project",
                    BuildType = "asteroid",
                    Status = ColonizationSystemSiteStatus.Plan,
                },
            ],
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new([], [], null, []),
            LoadPlanningDiscovery = (commander, _) =>
                Task.FromResult<IReadOnlyList<ColonizationSystemRecord>>(commander == "Test Cmdr" ? [home] : []),
            PlanningSystems = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Sol"] = home,
                ["Achenar"] = new() { Name = "Achenar", SystemAddress = 43 },
            },
        };
        long quantity;
        using (ColonizationViewModel model = Create(client))
        {
            model.MarketSearchFactory = () =>
                new ColonizationShoppingViewModelTests.SearchStub([
                    ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
                ]);
            model.IsEnabled = true;
            model.SetCommanderProfile("F123", true, "test-key");
            await model.SetCommanderAsync("Test Cmdr");
            model.UpdateSystemContext("Sol", null, 42);
            ColonizationProjectRowViewModel plan = Assert.Single(model.Projects);
            plan.IsShoppingSelected = true;
            plan.IsShown = false;
            Assert.False(model.HasUnsavedProjectVisibility);
            model.SelectedWorkspaceTabIndex = 1;
            ColonizationShoppingViewModel shopping = model.MarketSearchWorkspace!;
            await shopping.SearchAsync();
            shopping.Results[0].AvailableSupplies[0].ToggleWishListCommand.Execute(null);
            quantity = Assert.Single(shopping.CaptureState().WishList).Quantity;
            model.UpdateSystemContext("Achenar", null, 43);
            await model.RefreshAsync();
            Assert.Equal("Test Project (Plan)", Assert.Single(model.Projects).BuildName);
            Assert.Equal(quantity, Assert.Single(shopping.CaptureState().WishList).Quantity);
        }
        using ColonizationViewModel reopened = Create(client);
        reopened.IsEnabled = true;
        reopened.SetCommanderProfile("F123", true, "test-key");
        await reopened.SetCommanderAsync("Test Cmdr");
        ColonizationProjectRowViewModel restored = Assert.Single(reopened.Projects);
        Assert.True(restored.IsShoppingSelected);
        Assert.False(restored.IsShown);
        reopened.SelectedWorkspaceTabIndex = 1;
        Assert.Equal(quantity, Assert.Single(reopened.MarketSearchWorkspace!.CaptureState().WishList).Quantity);
        await reopened.SetCommanderAsync("Other Cmdr");
        Assert.Empty(reopened.Projects);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.Equal("Test Project (Plan)", Assert.Single(reopened.Projects).BuildName);
        Assert.Equal(0, client.SaveCount);
    }

    [Fact]
    public async Task SystemEditorPlanChangesUpdateNeedsWithoutPublishingAndReadFailuresKeepThePlan()
    {
        var home = new ColonizationSystemRecord
        {
            Name = "Sol",
            SystemAddress = 42,
            Architect = "Test Cmdr",
            Bodies = [],
            Sites =
            [
                new()
                {
                    Id = "p",
                    Name = "Test Project",
                    BuildType = "asteroid",
                    Status = ColonizationSystemSiteStatus.Plan,
                },
            ],
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new([], [], null, []),
            PlanningSystems = new() { ["Sol"] = home, ["42"] = home },
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "Edited plan";
        Assert.Equal("Edited plan (Plan)", Assert.Single(model.Projects).BuildName);
        model.SystemEditor.Sites[0].Status = ColonizationSystemSiteStatus.Complete;
        Assert.Empty(model.Projects);
        model.SystemEditor.Sites[0].Status = ColonizationSystemSiteStatus.Plan;
        client.PlanningSystemFailure = new HttpRequestException("Offline");
        await model.RefreshAsync();
        Assert.Equal("Edited plan (Plan)", Assert.Single(model.Projects).BuildName);
        model.SystemEditor.Sites.Clear();
        Assert.Empty(model.Projects);
        Assert.Empty(client.SystemUpdates);
    }

    [Fact]
    public async Task DisablingColonizationDiscardsAnObsoletePlannedSiteRead()
    {
        var pending = new TaskCompletionSource<ColonizationSystemRecord>();
        var client = new StubRavenColonialClient
        {
            Workspace = new([], [], null, []),
            PlanningSystemTask = pending.Task,
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        Task refresh = model.RefreshAsync();
        model.IsEnabled = false;
        pending.SetResult(
            new()
            {
                Name = "Sol",
                SystemAddress = 42,
                Sites =
                [
                    new()
                    {
                        Id = "p",
                        Name = "Late plan",
                        BuildType = "asteroid",
                        Status = ColonizationSystemSiteStatus.Plan,
                    },
                ],
            }
        );
        await refresh;
        Assert.Empty(model.Projects);
    }

    [Fact]
    public void PlannedProjectPreferencesRejectMalformedCacheAndPreserveCommanderScopes()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "plans-ui.json");
        var store = new ColonizationSettingsStore(path);
        Assert.Empty(store.LoadPlannedSystems("Test Cmdr"));
        store.SaveHiddenPlannedProjects("First Cmdr", ["plan:42:first"]);
        File.WriteAllText(path + ".plans.json", "{\"TEST CMDR\":\"invalid\"}");
        Assert.Empty(store.LoadPlannedSystems("Test Cmdr"));
        store.SavePlannedSystems("Test Cmdr", [new() { Name = "Sol", SystemAddress = 42 }]);
        Assert.Equal("Sol", Assert.Single(store.LoadPlannedSystems("test cmdr")).Name);
        Assert.Empty(store.LoadPlannedSystems("Other Cmdr"));
        File.WriteAllText(
            path,
            "{\"Colonization\":{\"HiddenPlannedProjects\":{\"TEST CMDR\":[null,4,\"\",\"plan:42:p\"]}}}"
        );
        Assert.Equal("plan:42:p", Assert.Single(store.LoadHiddenPlannedProjects("test cmdr")));
        store.SaveHiddenPlannedProjects("Other Cmdr", ["plan:42:q"]);
        Assert.Equal("plan:42:q", Assert.Single(store.LoadHiddenPlannedProjects("Other Cmdr")));
        Assert.Equal("plan:42:p", Assert.Single(store.LoadHiddenPlannedProjects("Test Cmdr")));
    }
}
