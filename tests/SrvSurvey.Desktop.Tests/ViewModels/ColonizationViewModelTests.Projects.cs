using System.Globalization;
using System.Threading.Channels;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class ColonizationViewModelTests
{
    [Fact]
    public async Task ProjectsDisplayTheFacilityNameForALegacyBuildType()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("legacy", "Legacy Hub", 100) with { BuildType = "tellus" }], [], null, []),
        };
        using ColonizationViewModel model = await LocalScopeModel(client);

        Assert.Equal("Industrial Hub (tellus)", Assert.Single(model.Projects).TypeDescription);
    }

    [Fact]
    public async Task ProjectsPreserveExplorationHubLabelForSavedLegacyTellusBuild()
    {
        ColonizationProject explorationHub = Project("legacy-exp", "Legacy Exploration Hub", 9923) with
        {
            BuildType = "tellus",
            Commodities = new Dictionary<string, int> { ["geologicalequipment"] = 621, ["steel"] = 3547 },
        };
        var client = new StubRavenColonialClient { Workspace = new([explorationHub], [], null, []) };
        using ColonizationViewModel model = await LocalScopeModel(client);

        Assert.Equal("Exploration Hub (tellus)", Assert.Single(model.Projects).TypeDescription);
    }

    [Fact]
    public async Task TogglingShowUnaffiliatedProjectsPreservesLegacyTellusExplorationIdentityAcrossRefresh()
    {
        ColonizationProject explorationHub = Project("legacy-exp-toggle", "Legacy Exploration Hub", 25) with
        {
            BuildType = "tellus",
            MaximumRequired = 9500,
            Commodities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["geologicalequipment"] = 25,
            },
        };
        var client = new StubRavenColonialClient { Workspace = new([explorationHub], [], null, []) };
        using ColonizationViewModel model = await LocalScopeModel(client);

        client.Workspace = new(
            [
                explorationHub with
                {
                    BuildType = "tellus",
                    Commodities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["steel"] = 500 },
                },
            ],
            [],
            null,
            []
        );
        await model.RefreshAsync();
        Assert.Equal("Exploration Hub (tellus_e)", Assert.Single(model.Projects).TypeDescription);

        // Local workspace reinstall triggered by toggling Show unaffiliated projects must keep confirmed identity.
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        model.ShowUnaffiliatedProjectsInCurrentSystem = false;
        await model.RefreshAsync();

        Assert.Equal("Exploration Hub (tellus_e)", Assert.Single(model.Projects).TypeDescription);
    }

    /// <summary>Cancelling a retained-project read cannot replace an unsaved Show selection with server state.</summary>
    [Fact]
    public async Task CancelledRetainedProjectRefreshPreservesUnsavedSelectionForSave()
    {
        var clock = new AutoRefreshClock();
        StubRavenColonialClient client = LocalScopeClient();
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Visitor", null, 42);
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        await model.CurrentSystemPlanningTask;
        await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.BuildId == "visitor-live"));
        await model.CurrentSystemPlanningTask;
        model.Projects.Single(row => row.Project.BuildId == "own").IsShown = false;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.LoadProject = (_, token) =>
        {
            entered.TrySetResult();
            return new TaskCompletionSource<ColonizationProject?>().Task.WaitAsync(token);
        };
        model.IsAutoRefreshEnabled = true;
        (await clock.NextTickAsync()).SetResult();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.IsAutoRefreshEnabled = false;
        await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.Projects.Single(row => row.Project.BuildId == "own").IsShown);
        Assert.True(model.HasUnsavedProjectVisibility);
        client.LoadProject = null;
        await model.SaveProjectVisibilityAsync();
        Assert.Contains("own", client.LastSavedHiddenIds);
        Assert.False(model.Projects.Single(row => row.Project.BuildId == "own").IsShown);
    }

    private static StubRavenColonialClient LocalScopeClient()
    {
        ColonizationSystemRecord home = FilterPlanningSystem("Home", 1);
        ColonizationSystemRecord visitor = FilterPlanningSystem("Visitor", 42) with { Architect = "Someone Else" };
        ColonizationSystemRecord next = FilterPlanningSystem("Next", 43) with { Architect = "Someone Else" };
        ColonizationProject live = Project(
            "visitor-live",
            "Visitor Build",
            100,
            10,
            42,
            architectName: "Someone Else"
        ) with
        {
            SystemName = "Visitor",
        };
        visitor = visitor with
        {
            Sites =
            [
                .. visitor.Sites,
                new()
                {
                    Id = "live",
                    Name = live.BuildName,
                    BuildId = live.BuildId,
                    MarketId = 10,
                    Status = ColonizationSystemSiteStatus.Build,
                },
            ],
        };
        return new StubRavenColonialClient
        {
            Workspace = new([Project("own", "Own Build", 100) with { SystemName = "Home" }], [], null, []),
            DiscoveredPlanningSystems = [home],
            PlanningSystems = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Home"] = home,
                ["Visitor"] = visitor,
                ["Next"] = next,
            },
            SiteProjectResponse = live,
        };
    }

    private async Task<ColonizationViewModel> LocalScopeModel(StubRavenColonialClient client)
    {
        ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        return model;
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"AffiliatedBuildIds\":null}")]
    [InlineData("{\"AffiliatedSystemNames\":null}")]
    [InlineData("{\"RetainedProjects\":null}")]
    [InlineData("{\"RetainedProjects\":[null]}")]
    [InlineData("{\"RetainedProjects\":[{\"Project\":null}]}")]
    [InlineData("{\"RetainedProjects\":[{\"Project\":{}}]}")]
    public async Task MalformedLocalProjectCacheCannotCrashCommanderRestore(string value)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        await File.WriteAllTextAsync(path + ".local-projects.json", "{\"TEST CMDR\":" + value + "}");
        var store = new ColonizationSettingsStore(path);
        Assert.Null(store.LoadLocalProjects("Test Cmdr"));
        store.SaveLocalProjects("Other Cmdr", new ColonizationProjectScopeState { BrowseEnabled = true });
        Assert.True(store.LoadLocalProjects("Other Cmdr")!.BrowseEnabled);
    }

    [Fact]
    public async Task ReenablingRavenRestoresBrowsingInTheUnchangedCurrentSystem()
    {
        using ColonizationViewModel model = await LocalScopeModel(LocalScopeClient());
        model.UpdateSystemContext("Visitor", null, 42);
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        await model.CurrentSystemPlanningTask;
        Assert.Contains(model.Projects, project => project.SystemName == "Visitor");
        model.IsEnabled = false;
        model.IsEnabled = true;
        await model.RefreshAsync();
        await model.CurrentSystemPlanningTask;
        Assert.True(model.ShowUnaffiliatedProjectsInCurrentSystem);
        Assert.Contains(model.Projects, project => project.SystemName == "Visitor");
    }

    [Fact]
    public async Task FailedLocalRetentionSaveDoesNotDeleteTheLegacyPlansAndCanRetry()
    {
        StubRavenColonialClient client = LocalScopeClient();
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);
        store.SavePlannedSystems("Test Cmdr", [client.PlanningSystems!["Visitor"]]);
        Directory.CreateDirectory(path + ".local-projects.json");
        using ColonizationViewModel model = await LocalScopeModel(client);
        Assert.Contains(store.LoadPlannedSystems("Test Cmdr"), system => system.Name == "Visitor");
        Assert.Contains("could not be saved", model.StatusMessage);
        Directory.Delete(path + ".local-projects.json");
        await model.RefreshAsync();
        Assert.DoesNotContain(store.LoadPlannedSystems("Test Cmdr"), system => system.Name == "Visitor");
        model.IsEnabled = false;
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        Assert.Empty(model.Projects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedFocusedProjectRetentionRemainsVisibleAndRefreshCanRetry(bool planned)
    {
        StubRavenColonialClient client = LocalScopeClient();
        using ColonizationViewModel model = await LocalScopeModel(client);
        model.UpdateSystemContext("Visitor", null, 42);
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        await model.CurrentSystemPlanningTask;
        ColonizationProjectRowViewModel row = model.Projects.Single(row =>
            row.SystemName == "Visitor" && row.Project.IsPlanned == planned
        );
        string id = row.Project.BuildId;
        string cache = Path.Combine(directory, "ui.json.local-projects.json");
        File.Delete(cache);
        Directory.CreateDirectory(cache);
        await model.ToggleFocusProjectAsync(row);
        Assert.Contains(model.Projects, project => project.Project.BuildId == id && project.IsFocused);
        Assert.Contains("Local project tracking could not be saved", model.StatusMessage);
        model.UpdateSystemContext("Next", null, 43);
        await model.CurrentSystemPlanningTask;
        Assert.Contains(model.Projects, project => project.Project.BuildId == id && project.IsFocused);
        Directory.Delete(cache);
        await model.RefreshAsync();
        using ColonizationViewModel restarted = await LocalScopeModel(client);
        Assert.Contains(restarted.Projects, project => project.Project.BuildId == id && project.IsFocused);
    }

    [Fact]
    public async Task VisitingDoesNotLoadUnrelatedPlansUntilBrowsingIsEnabledAndTravelExpiresOnlyUnselectedData()
    {
        StubRavenColonialClient client = LocalScopeClient();
        var reads = new List<string>();
        client.LoadPlanningSystem = (name, _) =>
        {
            reads.Add(name);
            return Task.FromResult(client.PlanningSystems![name]);
        };
        using ColonizationViewModel model = await LocalScopeModel(client);
        Assert.False(model.ShowUnaffiliatedProjectsInCurrentSystem);
        reads.Clear();
        model.UpdateSystemContext("Visitor", null, 42);
        await model.CurrentSystemPlanningTask;
        Assert.Empty(reads);
        Assert.DoesNotContain(model.Projects, row => row.SystemName == "Visitor");
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        await model.CurrentSystemPlanningTask;
        Assert.Equal(["Visitor"], reads);
        Assert.Equal("Visitor", model.ProjectSystemFilter!.SystemName);
        Assert.Equal(ColonizationProjectBuildFilter.All, model.ProjectBuildFilter!.Value);
        Assert.Equal(2, model.VisibleProjects.Count);
        Assert.All(model.VisibleProjects, row => Assert.False(row.IsShown));
        ColonizationProjectRowViewModel live = model.Projects.Single(row => row.Project.BuildId == "visitor-live");
        live.IsShown = true;
        await model.ToggleFocusProjectAsync(
            model.Projects.Single(row => row.Project.IsPlanned && row.SystemName == "Visitor")
        );
        Assert.Empty(client.PrimaryProjectRequests);
        Assert.Empty(client.LinkRequests);
        model.UpdateSystemContext("Next", null, 43);
        await model.CurrentSystemPlanningTask;
        Assert.Contains(model.Projects, row => row.Project.BuildId == "visitor-live" && row.IsShown);
        Assert.Contains(model.Projects, row => row.SystemName == "Visitor" && row.IsFocused);
        Assert.Equal("Next", model.ProjectSystemFilter.SystemName);
        Assert.Single(model.VisibleProjects);
        model.ShowUnaffiliatedProjectsInCurrentSystem = false;
        Assert.DoesNotContain(model.Projects, row => row.SystemName == "Next");
        Assert.Contains(model.Projects, row => row.SystemName == "Visitor");
        using ColonizationViewModel restarted = await LocalScopeModel(client);
        Assert.False(restarted.ShowUnaffiliatedProjectsInCurrentSystem);
        Assert.Contains(restarted.Projects, row => row.Project.BuildId == "visitor-live" && row.IsShown);
        Assert.Contains(restarted.Projects, row => row.SystemName == "Visitor" && row.IsFocused);
        await restarted.ToggleFocusProjectAsync(restarted.Projects.Single(row => row.IsFocused));
        Assert.DoesNotContain(restarted.Projects, row => row.Project.IsPlanned && row.SystemName == "Visitor");
        restarted.Projects.Single(row => row.Project.BuildId == "visitor-live").IsShown = false;
        Assert.DoesNotContain(restarted.Projects, row => row.SystemName == "Visitor");
    }

    [Fact]
    public async Task SuccessfulRefreshCleansLegacyVisitedPlansButPreservesFocusAndApiAffiliatedSharedPlans()
    {
        StubRavenColonialClient client = LocalScopeClient();
        ColonizationSystemRecord shared = FilterPlanningSystem("Shared", 44) with { Architect = "Another Architect" };
        ColonizationSystemRecord focused = FilterPlanningSystem("Focused", 45) with { Architect = "Another Architect" };
        client.DiscoveredPlanningSystems = [.. client.DiscoveredPlanningSystems, shared];
        client.PlanningSystems!["Shared"] = shared;
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        store.SavePlannedSystems("Test Cmdr", [client.PlanningSystems["Visitor"], shared, focused]);
        store.SaveLocalProjectFocus("Test Cmdr", "plan:45:plan");
        using ColonizationViewModel model = await LocalScopeModel(client);
        Assert.DoesNotContain(model.Projects, row => row.SystemName == "Visitor");
        Assert.Contains(model.Projects, row => row.SystemName == "Shared" && row.Project.IsPlanned);
        Assert.Contains(model.Projects, row => row.SystemName == "Focused" && row.IsFocused);
        Assert.DoesNotContain(store.LoadPlannedSystems("Test Cmdr"), system => system.Name is "Visitor" or "Focused");
        Assert.Equal(
            "plan:45:plan",
            Assert.Single(store.LoadLocalProjects("Test Cmdr")!.RetainedProjects).Project.BuildId
        );
        await model.RefreshAsync();
        Assert.DoesNotContain(model.Projects, row => row.SystemName == "Visitor");
    }

    [Fact]
    public async Task FailedDiscoveryPreservesOldCacheAndTheNextSuccessfulRefreshCleansIt()
    {
        StubRavenColonialClient client = LocalScopeClient();
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        store.SavePlannedSystems("Test Cmdr", [client.PlanningSystems!["Visitor"]]);
        client.PlanningDiscoveryFailure = new HttpRequestException("offline discovery");
        using ColonizationViewModel model = await LocalScopeModel(client);
        Assert.Contains(store.LoadPlannedSystems("Test Cmdr"), system => system.Name == "Visitor");
        Assert.Contains("offline discovery", model.StatusMessage);
        client.PlanningDiscoveryFailure = null;
        await model.RefreshAsync();
        Assert.DoesNotContain(model.Projects, row => row.SystemName == "Visitor");
        Assert.DoesNotContain(store.LoadPlannedSystems("Test Cmdr"), system => system.Name == "Visitor");
    }

    [Theory]
    [InlineData("travel")]
    [InlineData("disable")]
    [InlineData("commander")]
    public async Task LateLocalSystemResponsesCannotPopulateAnotherSystemOrCommander(string transition)
    {
        StubRavenColonialClient client = LocalScopeClient();
        using ColonizationViewModel model = await LocalScopeModel(client);
        model.UpdateSystemContext("Visitor", null, 42);
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        client.LoadPlanningSystem = (name, _) =>
            name == "Visitor" ? response.Task : Task.FromResult(client.PlanningSystems![name]);
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        Task pending = model.CurrentSystemPlanningTask;
        if (transition == "travel")
        {
            model.UpdateSystemContext("Next", null, 43);
        }
        else if (transition == "disable")
        {
            model.ShowUnaffiliatedProjectsInCurrentSystem = false;
        }
        else
        {
            await model.SetCommanderAsync("Other Cmdr");
        }
        response.SetResult(client.PlanningSystems!["Visitor"]);
        await pending;
        await model.CurrentSystemPlanningTask;
        Assert.DoesNotContain(model.Projects, row => row.SystemName == "Visitor");
    }

    [Fact]
    public async Task DockedUnaffiliatedBuildIsTemporaryUnlessFocusedAndStillReportsDeliveriesAndCompletion()
    {
        StubRavenColonialClient client = LocalScopeClient();
        using ColonizationViewModel model = await LocalScopeModel(client);
        JournalEventEnvelope dock = Event(
            "Docked",
            """
            "MarketID":10,"SystemAddress":42,"StarSystem":"Visitor","StationName":"Orbital Construction Site: Visitor","StationServices":["colonisationcontribution"]
            """
        );
        model.ApplyJournalEvents([dock]);
        await model.SynchronizeLiveProjectsAsync([dock], true);
        ColonizationProjectRowViewModel row = model.Projects.Single(row => row.Project.BuildId == "visitor-live");
        Assert.False(model.ShowUnaffiliatedProjectsInCurrentSystem);
        Assert.False(row.IsShown);
        Assert.Contains(model.CommodityOverlay.Plan.Rows, commodity => commodity.Commodity == "steel");
        await model.ToggleFocusProjectAsync(row);
        Assert.Empty(client.PrimaryProjectRequests);
        JournalEventEnvelope delivery = Event(
            "ColonisationContribution",
            """
            "MarketID":10,"Contributions":[{"Name":"steel","Amount":100}]
            """
        );
        model.ApplyJournalEvents([delivery]);
        await model.SynchronizeLiveProjectsAsync([delivery], true);
        Assert.Equal("visitor-live", Assert.Single(client.Contributions).BuildId);
        Assert.Contains(client.ProjectUpdates, update => update.Commodities?.GetValueOrDefault("steel") == 0);
        JournalEventEnvelope complete = Event(
            "ColonisationConstructionDepot",
            """
            "MarketID":10,"ConstructionProgress":1,"ConstructionComplete":true,"Resources":[{"Name":"steel","RequiredAmount":100,"ProvidedAmount":100}]
            """
        );
        model.ApplyJournalEvents([complete]);
        await model.SynchronizeLiveProjectsAsync([complete], true);
        Assert.Equal(1, client.MarkCompleteCount);
        Assert.True(model.Projects.Single(project => project.Project.BuildId == "visitor-live").Project.IsComplete);
        model.ApplyJournalEvents([
            Event(
                "Undocked",
                """
                "MarketID":10
                """
            ),
        ]);
        model.UpdateSystemContext("Next", null, 43);
        Assert.Contains(model.Projects, project => project.Project.BuildId == "visitor-live" && project.IsFocused);
        Assert.Empty(client.LinkRequests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task UnfocusedDockedPreviewExpiresAndDisabledAccessCannotRepopulateProjects(
        bool disableAccess,
        bool failedAffiliations
    )
    {
        StubRavenColonialClient client = LocalScopeClient();
        if (failedAffiliations)
        {
            client.Failure = new HttpRequestException("offline commander affiliation");
        }
        using ColonizationViewModel model = await LocalScopeModel(client);
        JournalEventEnvelope dock = Event(
            "Docked",
            """
            "MarketID":10,"SystemAddress":42,"StarSystem":"Visitor","StationName":"Orbital Construction Site: Visitor","StationServices":["colonisationcontribution"]
            """
        );
        model.ApplyJournalEvents([dock]);
        await model.SynchronizeLiveProjectsAsync([dock], true);
        Assert.Contains(model.Projects, row => row.Project.BuildId == "visitor-live");
        if (disableAccess)
        {
            model.IsEnabled = false;
        }
        model.ApplyJournalEvents([
            Event(
                "Undocked",
                """
                "MarketID":10
                """
            ),
        ]);
        Assert.DoesNotContain(model.Projects, row => row.Project.BuildId == "visitor-live");
        if (disableAccess)
        {
            Assert.Empty(model.Projects);
            model.UpdateSystemContext("Next", null, 43);
            Assert.Empty(model.Projects);
        }
    }

    private static readonly string[] LoadingCarrierProjectIds =
    [
        "loading-a",
        "loading-b",
        "loading-hidden",
        "loading-other",
        "loading-complete",
        "loading-planned",
        "plan:42:loading",
    ];

    /// <summary>Known loading totals produce percentages and numeric sort values; an unknown total stays unavailable.</summary>
    [Theory]
    [InlineData(10_080, 10_080, "0% of 10,080", 0d)]
    [InlineData(10_080, 5_040, "50% of 10,080", 0.5d)]
    [InlineData(10_080, 0, "100% of 10,080", 1d)]
    [InlineData(0, 0, "Progress unavailable", 0d)]
    public void LoadingProjectsDisplayAndSortKnownProgress(int total, int remaining, string text, double progress)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var row = new ColonizationProjectRowViewModel(
                LoadingProject("loading", "Sol") with
                {
                    MaximumRequired = total,
                    RemainingRequired = remaining,
                },
                "Fleet Carrier loading",
                false,
                true,
                static (_, _) => { },
                static _ => Task.CompletedTask
            );
            Assert.Equal(text, row.ProgressText);
            Assert.Equal(progress, row.ProgressSortValue);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>Loading has its own active-project category, combines with system filters and retains cargo selections.</summary>
    [Fact]
    public async Task LoadingProjectsHaveTheirOwnFilterAndRetainSelectionsAcrossRefresh()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [
                    Project("build", "Construction", 500),
                    LoadingProject("loading-a", "Sol"),
                    LoadingProject("loading-b", "Achenar"),
                    LoadingProject("loading-complete", "Sol") with
                    {
                        IsComplete = true,
                    },
                    LoadingProject("planned", "Sol") with
                    {
                        IsPlanned = true,
                    },
                ],
                ["loading-b"],
                null,
                []
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects.Single(row => row.Project.BuildId == "loading-a").IsShoppingSelected = true;
        long needed = model.CommodityOverlay.Plan.TotalRemaining;
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option => option.Label == "Building");
        Assert.Equal(["build"], model.VisibleProjects.Select(row => row.Project.BuildId));

        ColonizationProjectBuildOption loading = Assert.Single(
            model.ProjectBuildOptions,
            option => option.Label == "Loading"
        );
        model.ProjectBuildFilter = loading;
        Assert.Equal(["loading-a", "loading-b"], model.VisibleProjects.Select(row => row.Project.BuildId).Order());
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(option => option.SystemName == "Sol");
        Assert.Equal("loading-a", Assert.Single(model.VisibleProjects).Project.BuildId);
        await model.RefreshAsync();
        Assert.Equal("Loading", model.ProjectBuildFilter.Label);
        Assert.Equal("loading-a", Assert.Single(model.VisibleProjects).Project.BuildId);
        Assert.Equal(needed, model.CommodityOverlay.Plan.TotalRemaining);
        Assert.False(model.Projects.Single(row => row.Project.BuildId == "loading-b").IsShown);
        Assert.True(model.Projects.Single(row => row.Project.BuildId == "loading-a").IsShoppingSelected);

        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option => option.Label == "Planning");
        Assert.Equal("planned", Assert.Single(model.VisibleProjects).Project.BuildId);
        model.ProjectSystemFilter = model.ProjectSystemOptions[0];
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option => option.Label == "All Projects");
        Assert.Equal(
            ["build", "loading-a", "loading-b", "loading-complete", "planned"],
            model.VisibleProjects.Select(row => row.Project.BuildId).Order()
        );
    }

    /// <summary>Both bulk actions apply checked carriers to shown Loading results, retaining plan and synthetic-ID guards.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadingProjectsSupportBulkCarrierActionsWithoutTouchingOtherCategories(bool link)
    {
        StubRavenColonialClient client = ProjectCarrierClient();
        client.Workspace = client.Workspace with
        {
            Projects =
            [
                .. client.Workspace.Projects,
                .. LoadingCarrierProjectIds.Select(id =>
                    LoadingProject(id, id == "loading-other" ? "Achenar" : "Sol") with
                    {
                        IsComplete = id == "loading-complete",
                        IsPlanned = id == "loading-planned",
                        LinkedFleetCarriers = link ? [] : [new() { MarketId = 42 }, new() { MarketId = 43 }],
                    }
                ),
            ],
            HiddenProjectIds = ["unchecked", "loading-hidden"],
        };
        using ColonizationViewModel model = await CreateProjectCarrierModelAsync(client);
        model.ProjectBuildFilter = Assert.Single(model.ProjectBuildOptions, option => option.Label == "Loading");
        model.CarrierSelection.SelectAllCommand.Execute(null);
        Assert.True(model.ShowProjectCarrierActions);
        Assert.True(model.LinkCarrierToSelectedProjectsCommand.CanExecute(null));
        Assert.True(model.UnlinkCarrierFromSelectedProjectsCommand.CanExecute(null));

        await ChangeProjectCarriersAsync(model, link);

        Assert.Equal(
            new[]
            {
                ("loading-a", 42L, link),
                ("loading-a", 43L, link),
                ("loading-b", 42L, link),
                ("loading-b", 43L, link),
            },
            client.ProjectCarrierRequests
        );
        foreach (string id in new[] { "loading-a", "loading-b" })
        {
            Assert.Equal(
                link ? new long[] { 42, 43 } : [],
                model
                    .Projects.Single(row => row.Project.BuildId == id)
                    .Project.LinkedFleetCarriers.Select(carrier => carrier.MarketId)
                    .Order()
            );
        }
        Assert.Equal(
            link ? "Carrier links added: 4. Failed: 0." : "Carrier links removed: 4. Failed: 0.",
            model.StatusMessage
        );
    }

    /// <summary>Creates a loading target with known remaining requirements and an ordinary, API-addressable build ID.</summary>
    private static ColonizationProject LoadingProject(string id, string system) =>
        Project(id, id, 10_080) with
        {
            BuildType = ColonizationProject.FleetCarrierLoadingBuildType,
            SystemName = system,
            SystemAddress = system == "Sol" ? 42 : 43,
            MaximumRequired = 10_080,
        };

    [Fact]
    public async Task CommanderPlanningDiscoveryIsIndependentOfPlayerLocation()
    {
        ColonizationSystemRecord remote = FilterPlanningSystem("Remote Colony", 47);
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("live", "Active", 100) with { SystemName = "Sol" }], [], null, []),
            DiscoveredPlanningSystems = [remote],
            PlanningSystems = new() { ["Remote Colony"] = remote },
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Achenar", null, 43);
        await model.RefreshAsync();
        ColonizationProjectRowViewModel plan = Assert.Single(model.Projects, row => row.Project.IsPlanned);
        Assert.Equal("Remote Colony", plan.SystemName);
        Assert.Contains("Test Cmdr", client.PlanningDiscoveryCommanders);
    }

    private static ColonizationSystemRecord FilterPlanningSystem(string name, long address) =>
        new()
        {
            Name = name,
            SystemAddress = address,
            Architect = "Test Cmdr",
            Sites =
            [
                new()
                {
                    Id = "plan",
                    Name = "Planned Port",
                    BuildType = "asteroid",
                    Status = ColonizationSystemSiteStatus.Plan,
                },
            ],
        };

    [Theory]
    [InlineData(null, ColonizationProjectBuildFilter.All)]
    [InlineData(null, ColonizationProjectBuildFilter.Building)]
    [InlineData(null, ColonizationProjectBuildFilter.Planning)]
    [InlineData("Sol", ColonizationProjectBuildFilter.All)]
    [InlineData("Sol", ColonizationProjectBuildFilter.Building)]
    [InlineData("Sol", ColonizationProjectBuildFilter.Planning)]
    [InlineData("Remote Colony", ColonizationProjectBuildFilter.All)]
    [InlineData("Remote Colony", ColonizationProjectBuildFilter.Building)]
    [InlineData("Remote Colony", ColonizationProjectBuildFilter.Planning)]
    public async Task UncheckSelectionUsesBothFiltersAndPreservesShoppingSelection(
        string? system,
        ColonizationProjectBuildFilter stage
    )
    {
        StubRavenColonialClient client = ProjectFilterClient();
        client.Workspace = client.Workspace with
        {
            Projects =
            [
                .. client.Workspace.Projects,
                Project("complete", "Completed Build", 0) with
                {
                    IsComplete = true,
                    SystemName = "Sol",
                },
            ],
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(option => option.SystemName == system);
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option => option.Value == stage);
        foreach (ColonizationProjectRowViewModel row in model.Projects)
        {
            row.IsShoppingSelected = true;
        }

        model.UncheckProjectSelection();
        model.UncheckProjectSelection();

        Assert.Equal(4, model.Projects.Count);
        Assert.All(
            model.Projects,
            row =>
            {
                bool shouldRemainShown = stage switch
                {
                    ColonizationProjectBuildFilter.Planning => !row.Project.IsPlanned,
                    ColonizationProjectBuildFilter.Building => row.Project.IsPlanned || row.Project.IsComplete,
                    _ => false,
                };
                Assert.Equal(shouldRemainShown || (system is not null && row.SystemName != system), row.IsShown);
                Assert.True(row.IsShoppingSelected);
            }
        );
        Assert.Equal(
            model.Projects.Any(row => !row.Project.IsPlanned && !row.IsShown),
            model.HasUnsavedProjectVisibility
        );
        Assert.Equal(0, client.SaveCount);
        await model.SaveProjectVisibilityAsync();
        Assert.Equal(
            model
                .Projects.Where(row => !row.Project.IsPlanned && !row.IsShown)
                .Select(row => row.Project.BuildId)
                .Order(),
            client.LastSavedHiddenIds.Order()
        );
    }

    [Theory]
    [InlineData(null, ColonizationProjectBuildFilter.All, 3)]
    [InlineData("Sol", ColonizationProjectBuildFilter.All, 1)]
    [InlineData("Sol", ColonizationProjectBuildFilter.Planning, 0)]
    [InlineData("Remote Colony", ColonizationProjectBuildFilter.Building, 1)]
    [InlineData("Remote Colony", ColonizationProjectBuildFilter.Planning, 1)]
    [InlineData(null, ColonizationProjectBuildFilter.Building, 2)]
    [InlineData(null, ColonizationProjectBuildFilter.Planning, 1)]
    public async Task ProjectFiltersCombineSystemAndStageWithoutChangingCargoSelection(
        string? system,
        ColonizationProjectBuildFilter stage,
        int expectedCount
    )
    {
        StubRavenColonialClient client = ProjectFilterClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        Assert.Equal("All Systems", model.ProjectSystemFilter!.Label);
        Assert.Equal("All Projects", model.ProjectBuildFilter!.Label);
        model.Projects[0].IsShoppingSelected = true;
        long needed = model.CommodityOverlay.Plan.TotalRemaining;
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(option => option.SystemName == system);
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option => option.Value == stage);
        Assert.Equal(expectedCount, model.VisibleProjects.Count);
        Assert.Equal(expectedCount == 0, model.HasNoMatchingProjects);
        Assert.Equal(3, model.Projects.Count);
        Assert.Equal(3, model.ProjectSystemOptions.Count);
        Assert.Equal(needed, model.CommodityOverlay.Plan.TotalRemaining);
        Assert.True(model.Projects[0].IsShoppingSelected);
        model.ProjectSystemFilter = null;
        model.ProjectBuildFilter = null;
        Assert.Equal(system, model.ProjectSystemFilter!.SystemName);
        Assert.Equal(stage, model.ProjectBuildFilter!.Value);
    }

    [Fact]
    public async Task ProjectFiltersSurviveRefreshIncludingMissingSystemsAndResetForCommanderChanges()
    {
        StubRavenColonialClient client = ProjectFilterClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(option => option.SystemName == "Remote Colony");
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option =>
            option.Value == ColonizationProjectBuildFilter.Planning
        );
        await model.RefreshAsync();
        Assert.True(Assert.Single(model.VisibleProjects).Project.IsPlanned);
        client.Workspace = client.Workspace with { Projects = [client.Workspace.Projects[0]] };
        client.PlanningSystems!["Remote Colony"] = FilterPlanningSystem("Remote Colony", 47) with { Sites = [] };
        await model.RefreshAsync();
        Assert.Equal("Remote Colony", model.ProjectSystemFilter.SystemName);
        Assert.Contains(model.ProjectSystemOptions, option => option.SystemName == "Remote Colony");
        Assert.Equal(ColonizationProjectBuildFilter.Planning, model.ProjectBuildFilter.Value);
        Assert.True(model.HasNoMatchingProjects);
        await model.SetCommanderAsync("Other Cmdr");
        Assert.Equal(ColonizationProjectBuildFilter.All, model.ProjectBuildFilter.Value);
        Assert.Null(model.ProjectSystemFilter.SystemName);
        Assert.Single(model.VisibleProjects);
        Assert.Empty(client.PlanningDiscoveryCommanders);
    }

    [Fact]
    public async Task FailedPlanningDiscoveryKeepsCachedPlansAndNewSnapshotsCanSupplyFallbackNeeds()
    {
        ColonizationSystemRecord remote = FilterPlanningSystem("Remote Colony", 47);
        var client = new StubRavenColonialClient
        {
            DiscoveredPlanningSystems = [remote],
            PlanningSystemFailure = new HttpRequestException("System read offline"),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        Assert.True(Assert.Single(model.Projects).Project.IsPlanned);
        client.PlanningDiscoveryFailure = new HttpRequestException("Discovery offline");
        await model.RefreshAsync();
        Assert.True(Assert.Single(model.Projects).Project.IsPlanned);
        Assert.Contains("could not be refreshed", model.StatusMessage);
    }

    [Fact]
    public async Task DisabledColonizationDiscardsDelayedCommanderPlanningDiscovery()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<ColonizationSystemRecord>>();
        var client = new StubRavenColonialClient { PlanningDiscoveryTask = pending.Task };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        Task refresh = model.SetCommanderAsync("Test Cmdr");
        Assert.Single(client.PlanningDiscoveryCommanders);
        model.IsEnabled = false;
        pending.SetResult([FilterPlanningSystem("Remote Colony", 47)]);
        await refresh;
        Assert.Empty(model.Projects);
    }

    private static StubRavenColonialClient ProjectFilterClient() =>
        new()
        {
            Workspace = new(
                [
                    Project("live-sol", "Sol Build", 100) with
                    {
                        SystemName = "Sol",
                        SystemAddress = 42,
                    },
                    Project("live-remote", "Remote Build", 200) with
                    {
                        SystemName = "Remote Colony",
                        SystemAddress = 47,
                    },
                ],
                [],
                null,
                []
            ),
            PlanningSystems = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Remote Colony"] = FilterPlanningSystem("Remote Colony", 47),
            },
        };

    [Theory]
    [InlineData("BuildName", "a,b,c,d", "d,c,b,a")]
    [InlineData("CarrierCoveragePercent", "c,a,d,b", "b,d,a,c")]
    [InlineData("ProgressSortValue", "a,c,d,b", "b,d,a,c")]
    [InlineData("TypeDescription", "b,c,d,a", "a,d,b,c")]
    [InlineData("SystemName", "b,d,a,c", "a,c,b,d")]
    public async Task ProjectHeadersToggleNumericAndGroupedAlphabeticalSorts(
        string column,
        string ascending,
        string descending
    )
    {
        using ColonizationViewModel model = Create(ProjectSortingClient());
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        Assert.Equal(["b", "d", "a", "c"], model.VisibleProjects.Select(row => row.Project.BuildId));
        Assert.Equal("↓", model.ProjectSortIndicators["ProgressSortValue"]);
        ColonizationProjectRowViewModel first = model.Projects[0];
        first.IsShown = false;
        first.IsShoppingSelected = true;

        model.SortProjectsCommand.Execute(column);

        Assert.Equal(ascending.Split(','), model.VisibleProjects.Select(row => row.Project.BuildId));
        Assert.Equal("↑", model.ProjectSortIndicators[column]);
        model.SortProjectsCommand.Execute(column);
        Assert.Equal(descending.Split(','), model.VisibleProjects.Select(row => row.Project.BuildId));
        Assert.Equal("↓", model.ProjectSortIndicators[column]);
        Assert.Equal(string.Empty, model.ProjectSortIndicators["Other"]);
        Assert.Same(first, model.Projects[0]);
        Assert.False(first.IsShown);
        Assert.True(first.IsShoppingSelected);
    }

    [Fact]
    public async Task ProjectSortingSurvivesFiltersAndProjectRefreshes()
    {
        StubRavenColonialClient client = ProjectSortingClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.SortProjectsCommand.Execute("BuildName");
        model.SortProjectsCommand.Execute("BuildName");
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(option => option.SystemName == "Sol");
        Assert.Equal(["c", "a"], model.VisibleProjects.Select(row => row.Project.BuildId));

        await model.RefreshAsync();

        Assert.Equal(["c", "a"], model.VisibleProjects.Select(row => row.Project.BuildId));
        Assert.Equal("↓", model.ProjectSortIndicators["BuildName"]);
        Assert.Equal(string.Empty, model.ProjectSortIndicators["ProgressSortValue"]);
        model.ProjectSystemFilter = model.ProjectSystemOptions[0];
        Assert.Equal(["d", "c", "b", "a"], model.VisibleProjects.Select(row => row.Project.BuildId));
    }

    /// <summary>Plans and missing totals sort at zero, while a loading project with known fulfilled needs sorts by its percentage.</summary>
    [Theory]
    [InlineData(true, "no_truss", 1_000, "active,unknown", 0d)]
    [InlineData(false, ColonizationProject.FleetCarrierLoadingBuildType, 1_000, "unknown,active", 1d)]
    [InlineData(false, "no_truss", 0, "active,unknown", 0d)]
    public async Task ProjectProgressSortingUsesKnownLoadingTotalsAndKeepsPlansAndMissingTotalsAtZero(
        bool planned,
        string type,
        int total,
        string order,
        double progress
    )
    {
        StubRavenColonialClient client = ProjectSortingClient();
        client.Workspace = client.Workspace with
        {
            Projects =
            [
                Project("unknown", "Unknown", 0) with
                {
                    IsPlanned = planned,
                    BuildType = type,
                    MaximumRequired = total,
                },
                Project("active", "Active", 900),
            ],
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");

        Assert.Equal(order.Split(','), model.VisibleProjects.Select(row => row.Project.BuildId));
        Assert.Equal(progress, model.Projects.Single(row => row.Project.BuildId == "unknown").ProgressSortValue);
    }

    [Fact]
    public async Task LoadedSortUpdatesForCarrierChangesEvenWhenDisplayedPercentagesAreEqual()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [
                    Project("a", "Alpha", 1_000_000),
                    Project("b", "Bravo", 1_000_000) with
                    {
                        Commodities = new() { ["water"] = 1_000_000 },
                    },
                ],
                [],
                null,
                [
                    new()
                    {
                        MarketId = 42,
                        Cargo = new() { ["steel"] = 1, ["water"] = 2 },
                    },
                    new()
                    {
                        MarketId = 43,
                        Cargo = new() { ["steel"] = 2, ["water"] = 1 },
                    },
                ]
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.SelectedPlanningCarrierMarketId = 42;
        model.SortProjectsCommand.Execute("CarrierCoveragePercent");
        Assert.Equal(["a", "b"], model.VisibleProjects.Select(row => row.Project.BuildId));
        Assert.All(model.Projects, row => Assert.Equal("0.00%", row.CarrierCoverageText));

        model.SelectedPlanningCarrierMarketId = 43;

        Assert.Equal(["b", "a"], model.VisibleProjects.Select(row => row.Project.BuildId));
        Assert.All(model.Projects, row => Assert.Equal("0.00%", row.CarrierCoverageText));
        IReadOnlyList<ColonizationProjectRowViewModel> rows = model.VisibleProjects;
        model.UpdateStatus(new EliteStatus());
        Assert.Same(rows, model.VisibleProjects);
    }

    private static StubRavenColonialClient ProjectSortingClient() =>
        new()
        {
            Workspace = new(
                [
                    Project("a", "Alpha", 900) with
                    {
                        BuildType = "zeta-type",
                        SystemName = "Sol",
                    },
                    Project("b", "bravo", 100) with
                    {
                        BuildType = "alpha-type",
                        SystemName = "Achenar",
                    },
                    Project("c", "Charlie", 9_000) with
                    {
                        MaximumRequired = 10_000,
                        BuildType = "alpha-type",
                        SystemName = "Sol",
                    },
                    Project("d", "delta", 500) with
                    {
                        BuildType = "beta-type",
                        SystemName = "Achenar",
                    },
                ],
                [],
                null,
                [
                    new()
                    {
                        MarketId = 42,
                        Cargo = new() { ["steel"] = 100 },
                    },
                ]
            ),
        };

    [Fact]
    public async Task AutoRefreshPollsEveryMinuteUpdatesShoppingAndStopsAfterOneHour()
    {
        var clock = new AutoRefreshClock();
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.IsAutoRefreshEnabled = true;
        Assert.False(model.IsAutoRefreshEnabled);
        model.IsEnabled = true;
        model.IsAutoRefreshEnabled = true;
        Assert.False(model.CanAutoRefresh);
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        model.UpdateSystemContext("Sol", null, 1);
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
            ])
        );
        await shopping.SearchAsync();
        shopping.Results[0].ToggleWishListCommand.Execute(null);
        Assert.Contains("Steel: 200", shopping.NeedsText);
        model.IsAutoRefreshEnabled = true;
        model.IsAutoRefreshEnabled = true;
        Assert.Equal(2, client.LoadCount);
        Assert.Equal(TimeSpan.FromHours(1), clock.Lifetime);
        TaskCompletionSource tick = await clock.NextTickAsync();
        Assert.Equal(TimeSpan.FromSeconds(60), clock.Interval);
        client.Workspace = ShoppingWorkspace(150);
        tick.SetResult();
        tick = await clock.NextTickAsync();
        Assert.Equal(3, client.LoadCount);
        Assert.Equal(150, model.Projects[0].Project.Commodities["steel"]);
        Assert.Contains("Steel: 50", shopping.NeedsText);
        Assert.Equal("Steel: 100", Assert.Single(Assert.Single(model.WishList.Stations).Children).Label);
        client.Workspace = ShoppingWorkspace(40);
        tick.SetResult();
        await clock.NextTickAsync();
        Assert.True(shopping.IsFullyPlanned);
        Assert.Equal("Steel: 40", Assert.Single(Assert.Single(model.WishList.Stations).Children).Label);
        clock.Expire();
        await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.IsAutoRefreshEnabled);
        Assert.Equal(4, client.LoadCount);
    }

    [Fact]
    public async Task AutoRefreshSkipsBusyRequestsAndCancelsSlowRequestsAtExpiry()
    {
        var clock = new AutoRefreshClock();
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        var response = new TaskCompletionSource<ColonizationCommanderProjects>();
        client.LoadWorkspace = _ => response.Task;
        Task manual = model.RefreshAsync();
        model.IsAutoRefreshEnabled = true;
        (await clock.NextTickAsync()).SetResult();
        TaskCompletionSource tick = await clock.NextTickAsync();
        Assert.Equal(2, client.LoadCount);
        response.SetResult(client.Workspace);
        await manual;
        client.LoadWorkspace = _ => new TaskCompletionSource<ColonizationCommanderProjects>().Task;
        tick.SetResult();
        await WaitForAsync(() => client.LoadCount == 3);
        Assert.True(model.IsBusy);
        clock.Expire();
        await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.IsBusy);
        Assert.False(model.IsAutoRefreshEnabled);
    }

    [Theory]
    [InlineData("toggle")]
    [InlineData("consent")]
    [InlineData("commander")]
    [InlineData("dispose")]
    public async Task AutoRefreshStopsOnSessionChangesAndDoesNotPersist(string stop)
    {
        var clock = new AutoRefreshClock();
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.IsAutoRefreshEnabled = true;
        await clock.NextTickAsync();
        switch (stop)
        {
            case "toggle":
                model.IsAutoRefreshEnabled = false;
                model.IsAutoRefreshEnabled = false;
                break;
            case "consent":
                model.IsEnabled = false;
                break;
            case "commander":
                await model.SetCommanderAsync("Other Cmdr");
                break;
            case "dispose":
                model.Dispose();
                model.IsAutoRefreshEnabled = true;
                Assert.False(model.CanAutoRefresh);
                break;
        }
        await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.IsAutoRefreshEnabled);
        using ColonizationViewModel reopened = Create(client);
        await reopened.SetCommanderAsync(model.CommanderName);
        Assert.False(reopened.IsAutoRefreshEnabled);
    }

    [Fact]
    public async Task AutoRefreshCanRestartAndSurvivesTransientApiFailures()
    {
        var clock = new AutoRefreshClock();
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.IsAutoRefreshEnabled = true;
        await clock.NextTickAsync();
        Task previous = model.AutoRefreshTask;
        model.IsAutoRefreshEnabled = false;
        model.IsAutoRefreshEnabled = true;
        await previous.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsAutoRefreshEnabled);
        client.Failure = new HttpRequestException("offline");
        (await clock.NextTickAsync()).SetResult();
        TaskCompletionSource tick = await clock.NextTickAsync();
        Assert.Contains("offline", model.StatusMessage);
        Assert.True(model.IsAutoRefreshEnabled);
        client.Failure = null;
        tick.SetResult();
        await clock.NextTickAsync();
        Assert.Equal(3, client.LoadCount);
        Assert.Contains("Loaded", model.StatusMessage);
        model.IsAutoRefreshEnabled = false;
        await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task MarketRefreshFetchesUpdatedNeedsBeforeQueryingBothMarketProviders()
    {
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        model.UpdateSystemContext("Sol", null, 1);
        var markets = new ColonizationShoppingViewModelTests.SearchStub([]);
        using ColonizationShoppingViewModel shopping = model.CreateShopping([model.Projects[0].Project], markets);
        client.Workspace = ShoppingWorkspace(100);
        await shopping.SearchAsync();
        Assert.Equal(2, client.LoadCount);
        Assert.Equal(100, Assert.Single(markets.LastQuery!.Needs).Required);
        client.Workspace = ShoppingWorkspace(75) with
        {
            Projects =
            [
                Project("one", "Planned Port", 75) with
                {
                    Commodities = new() { ["steel"] = 75, ["water"] = 20 },
                },
            ],
        };
        await shopping.SearchAsync();
        Assert.Equal(3, client.LoadCount);
        Assert.Equal(2, markets.Calls);
        Assert.Equal(75, markets.LastQuery.Needs.Single(need => need.Commodity == "steel").Required);
        Assert.Equal(20, markets.LastQuery.Needs.Single(need => need.Commodity == "water").Required);
        Assert.DoesNotContain("newly required", shopping.Warnings);
        client.Failure = new HttpRequestException("offline");
        await shopping.SearchAsync();
        Assert.Equal(2, markets.Calls);
        Assert.Contains("Refresh failed", shopping.Status);
        client.Failure = null;
        client.Workspace = ShoppingWorkspace(0);
        await shopping.SearchAsync();
        Assert.Empty(shopping.Needs);
        Assert.Empty(shopping.Results);
        Assert.Equal(2, markets.Calls);
        Assert.Contains("no remaining", shopping.Status);
        Assert.True(shopping.CanSearch);
        client.Workspace = ShoppingWorkspace(10);
        await shopping.SearchAsync();
        Assert.Equal(3, markets.Calls);
        Assert.Equal(10, Assert.Single(markets.LastQuery.Needs).Required);
    }

    [Fact]
    public async Task MarketRefreshSharesInFlightProjectLoadAndRejectsObsoleteSelections()
    {
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        model.UpdateSystemContext("Sol", null, 1);
        var markets = new ColonizationShoppingViewModelTests.SearchStub([]);
        using ColonizationShoppingViewModel shopping = model.CreateShopping([model.Projects[0].Project], markets);
        var response = new TaskCompletionSource<ColonizationCommanderProjects>();
        client.LoadWorkspace = _ => response.Task;
        Task projectRefresh = model.RefreshAsync();
        Task marketRefresh = shopping.SearchAsync();
        Assert.Equal(2, client.LoadCount);
        Assert.Equal(0, markets.Calls);
        response.SetResult(ShoppingWorkspace(120));
        await Task.WhenAll(projectRefresh, marketRefresh);
        Assert.Equal(120, Assert.Single(markets.LastQuery!.Needs).Required);
        response = new TaskCompletionSource<ColonizationCommanderProjects>();
        marketRefresh = shopping.SearchAsync();
        model.Projects[0].IsShoppingSelected = false;
        response.SetResult(ShoppingWorkspace(50));
        await marketRefresh;
        Assert.Equal(1, markets.Calls);
        Assert.False(shopping.CanSearch);
        Assert.False(shopping.IsBusy);
        model.IsEnabled = false;
        await shopping.SearchAsync();
        Assert.Equal(3, client.LoadCount);
        Assert.Equal(1, markets.Calls);
    }

    [Fact]
    public async Task WorkspaceIncludesCommanderLinkedPlannedAndBuildSites()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [
                    Project("plan", "Planned Port", 300, marketId: 0),
                    Project("build", "Building Port", 150, marketId: 1234),
                ],
                [],
                null,
                []
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        Assert.Equal(2, model.Projects.Count);
        Assert.Contains(model.Projects, row => row.Project.MarketId == 0);
        Assert.Contains(model.Projects, row => row.Project.MarketId == 1234);
        foreach (ColonizationProjectRowViewModel row in model.Projects)
        {
            row.IsShoppingSelected = true;
        }
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            model.Projects.Select(row => row.Project).ToArray(),
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal(450, Assert.Single(shopping.Needs).Need.Required);
    }

    internal static StubRavenColonialClient ShoppingClient(int remaining) =>
        new() { Workspace = ShoppingWorkspace(remaining) };

    internal static ColonizationCommanderProjects ShoppingWorkspace(int remaining) =>
        new([Project("one", "Planned Port", remaining)], [], null, []);

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate())
        {
            await Task.Delay(1, timeout.Token);
        }
    }

    internal sealed class AutoRefreshClock
    {
        private readonly Channel<TaskCompletionSource> ticks = Channel.CreateUnbounded<TaskCompletionSource>();
        private TaskCompletionSource expiry = new();
        public TimeSpan Interval { get; private set; }
        public TimeSpan Lifetime { get; private set; }

        public Task DelayAsync(TimeSpan duration, CancellationToken token)
        {
            var pending = new TaskCompletionSource();
            if (duration == TimeSpan.FromHours(1))
            {
                Lifetime = duration;
                expiry = pending;
            }
            else
            {
                Interval = duration;
                ticks.Writer.TryWrite(pending);
            }
            return pending.Task.WaitAsync(token);
        }

        public Task<TaskCompletionSource> NextTickAsync() =>
            ticks.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public void Expire() => expiry.SetResult();
    }
}
