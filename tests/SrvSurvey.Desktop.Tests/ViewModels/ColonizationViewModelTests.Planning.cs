using SrvSurvey.Core.Colonization;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class ColonizationViewModelTests
{
    [Fact]
    public async Task PlanningEditsUpdateNeedsImmediatelyButPersistOnlyAfterEditingSettles()
    {
        var clock = new PlanningSaveClock();
        using ColonizationViewModel model = Create(ReviewPlanningClient(), clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        string path = Path.Combine(directory, "ui.json.plans.json");
        string before = await File.ReadAllTextAsync(path);
        for (int index = 0; index < 20; index++)
        {
            model.SystemEditor.Sites[0].Name = "Port " + index;
        }
        Assert.Equal("Port 19 (Plan)", Assert.Single(model.Projects, row => row.Project.IsPlanned).BuildName);
        Assert.Equal(before, await File.ReadAllTextAsync(path));
        clock.ReleaseAll();
        await model.PlannedSystemsSaveTask.WaitAsync(TimeSpan.FromSeconds(5));
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal("Port 19", Assert.Single(store.LoadPlannedSystems("Test Cmdr")).Sites[0].Name);
    }

    [Theory]
    [InlineData("commander")]
    [InlineData("consent")]
    [InlineData("dispose")]
    public async Task PlanningEditsFlushBeforeSessionChangesAndRejectLateSaves(string change)
    {
        var clock = new PlanningSaveClock();
        using ColonizationViewModel model = Create(ReviewPlanningClient(), clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "Retained local edit";
        Task pending = model.PlannedSystemsSaveTask;
        switch (change)
        {
            case "commander":
                await model.SetCommanderAsync("Other Cmdr");
                break;
            case "consent":
                model.IsEnabled = false;
                break;
            case "dispose":
                model.Dispose();
                break;
        }
        string path = Path.Combine(directory, "ui.json.plans.json");
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal("Retained local edit", Assert.Single(store.LoadPlannedSystems("Test Cmdr")).Sites[0].Name);
        string flushed = await File.ReadAllTextAsync(path);
        clock.ReleaseAll();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(flushed, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task PlanningSaveFailureIsReportedAndLaterEditsCanRetry()
    {
        var clock = new PlanningSaveClock();
        using ColonizationViewModel model = Create(ReviewPlanningClient(), clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "First edit";
        string path = Path.Combine(directory, "ui.json.plans.json");
        File.Delete(path);
        Directory.CreateDirectory(path);
        clock.ReleaseAll();
        await model.PlannedSystemsSaveTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("planned site requirements could not be saved", model.StatusMessage);
        Directory.Delete(path);
        model.SystemEditor.Sites[0].Name = "Retried edit";
        clock.ReleaseAll();
        await model.PlannedSystemsSaveTask.WaitAsync(TimeSpan.FromSeconds(5));
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal("Retried edit", Assert.Single(store.LoadPlannedSystems("Test Cmdr")).Sites[0].Name);
    }

    [Fact]
    public async Task ProjectRefreshImmediatelySavesPendingLocalEdits()
    {
        var clock = new PlanningSaveClock();
        using ColonizationViewModel model = Create(ReviewPlanningClient(), clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "Newest local edit";
        Task pending = model.PlannedSystemsSaveTask;
        await model.RefreshAsync();
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal("Newest local edit", Assert.Single(store.LoadPlannedSystems("Test Cmdr")).Sites[0].Name);
        clock.ReleaseAll();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class PlanningSaveClock
    {
        private readonly List<TaskCompletionSource> pending = [];

        public Task DelayAsync(TimeSpan duration, CancellationToken token)
        {
            Assert.Equal(TimeSpan.FromMilliseconds(500), duration);
            Assert.True(token.CanBeCanceled);
            var completion = new TaskCompletionSource();
            pending.Add(completion);
            // An uncooperative delay must not publish a superseded commander or edit.
            return completion.Task;
        }

        public void ReleaseAll()
        {
            foreach (TaskCompletionSource completion in pending)
            {
                completion.TrySetResult();
            }
        }
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, false, 1)]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 0)]
    [InlineData(false, true, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 0)]
    [InlineData(true, true, 1)]
    [InlineData(true, true, 2)]
    public async Task LocalPlanningChangesPreserveOtherSystemsDuringFullRefresh(
        bool duringWorkspace,
        bool remove,
        int jumps
    )
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        ColonizationSystemRecord remote = FilterPlanningSystem("Remote Colony", 47);
        client.PlanningSystems![remote.Name] = remote;
        client.DiscoveredPlanningSystems = [remote];
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        await model.SystemEditor.LoadAsync();
        remote = remote with { Sites = [remote.Sites[0] with { Name = "Updated Remote Plan" }] };
        var workspace = new TaskCompletionSource<ColonizationCommanderProjects>();
        var remoteEntered = new TaskCompletionSource();
        var remoteResponse = new TaskCompletionSource<ColonizationSystemRecord>();
        client.LoadWorkspace = _ => duringWorkspace ? workspace.Task : Task.FromResult(client.Workspace);
        client.LoadPlanningSystem = (name, _) =>
        {
            if (name == "Remote Colony")
            {
                remoteEntered.TrySetResult();
                return remoteResponse.Task;
            }
            return Task.FromResult(client.PlanningSystems[name]);
        };
        Task refresh = model.RefreshAsync();
        if (!duringWorkspace)
        {
            await remoteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        if (remove)
        {
            model.SystemEditor.SiteRemovalConfirmationRequested += _ => Task.FromResult(true);
            model.SystemEditor.Sites[0].IsSelectedForRemoval = true;
            await model.SystemEditor.RemoveSelectedSitesAsync();
        }
        else
        {
            model.SystemEditor.Sites[0].Name = "Newest Local Plan";
        }
        if (jumps > 0)
        {
            model.UpdateSystemContext("Achenar", null, 43);
        }
        if (jumps > 1)
        {
            model.UpdateSystemContext("Sol", null, 42);
        }
        workspace.TrySetResult(client.Workspace);
        await remoteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        remoteResponse.SetResult(remote);
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        await model.CurrentSystemPlanningTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(
            "Updated Remote Plan (Plan)",
            Assert.Single(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 47).BuildName
        );
        if (remove)
        {
            Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 42);
        }
        else
        {
            Assert.Equal(
                "Newest Local Plan (Plan)",
                Assert.Single(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 42).BuildName
            );
        }
    }

    [Fact]
    public async Task EditorLoadDuringDiscoveryKeepsRemotePlanningUpdates()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        ColonizationSystemRecord remote = FilterPlanningSystem("Remote Colony", 47);
        client.PlanningSystems![remote.Name] = remote;
        client.DiscoveredPlanningSystems = [remote];
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        remote = remote with { Sites = [remote.Sites[0] with { Name = "Updated Remote Plan" }] };
        client.PlanningSystems[remote.Name] = remote;
        var discoveryEntered = new TaskCompletionSource();
        var discovery = new TaskCompletionSource<IReadOnlyList<ColonizationSystemRecord>>();
        client.LoadPlanningDiscovery = (_, _) =>
        {
            discoveryEntered.TrySetResult();
            return discovery.Task;
        };
        Task refresh = model.RefreshAsync();
        await discoveryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await model.SystemEditor.LoadAsync();
        discovery.SetResult([remote]);
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(
            "Updated Remote Plan (Plan)",
            Assert.Single(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 47).BuildName
        );
    }

    [Theory]
    [InlineData("reload")]
    [InlineData("commander")]
    [InlineData("refresh")]
    public async Task PlanningDraftsSurviveTravelAndRetireOnAuthoritativeLoadOrCommanderChange(string reset)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "Local Draft";
        model.UpdateSystemContext("Achenar", null, 43);
        await model.CurrentSystemPlanningTask;
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        Assert.Contains(model.Projects, row => row.BuildName == "Local Draft (Plan)");
        if (reset == "commander")
        {
            await model.SetCommanderAsync("Other Cmdr");
        }
        else
        {
            if (reset == "reload")
            {
                await model.SystemEditor.LoadAsync();
            }
            await model.RefreshAsync();
        }
        Assert.Contains(model.Projects, row => row.BuildName == "Test Project (Plan)");
        Assert.DoesNotContain(model.Projects, row => row.BuildName == "Local Draft (Plan)");
    }

    [Theory]
    [InlineData("delete", false)]
    [InlineData("status", false)]
    [InlineData("building", false)]
    [InlineData("delete", true)]
    public async Task MissingPlannedFocusReturnsToRavenFocusAndPersists(string change, bool explicitlyCleared)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.IsPlanned));
            if (explicitlyCleared)
            {
                await model.ToggleFocusProjectAsync(model.Projects.Single(row => row.Project.IsPlanned));
            }
            ColonizationSystemRecord system = client.PlanningSystems!["Sol"];
            if (change == "building")
            {
                client.Workspace = client.Workspace with
                {
                    Projects = client
                        .Workspace.Projects.Append(Project("started", "Test Project", 20) with { SystemName = "Sol" })
                        .ToArray(),
                };
            }
            else
            {
                client.PlanningSystems["Sol"] = system with
                {
                    Sites =
                        change == "delete"
                            ? []
                            : [system.Sites[0] with { Status = ColonizationSystemSiteStatus.Build }],
                };
            }
            await model.RefreshAsync();
            Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned);
            Assert.Equal(!explicitlyCleared, model.Projects.Single(row => row.Project.BuildId == "active").IsFocused);
        }
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal(explicitlyCleared ? string.Empty : null, store.LoadLocalProjectFocus("Test Cmdr"));
        using ColonizationViewModel reopened = Create(client);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.Equal(!explicitlyCleared, reopened.Projects.Single(row => row.Project.BuildId == "active").IsFocused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullRefreshRetiresDetachedDeletionWithoutLinkedBuildOrDiscovery(bool failedDiscovery)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        client.Workspace = new([], [], null, []);
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        if (failedDiscovery)
        {
            model.SetCommanderProfile("F123", true, "test-key");
            client.PlanningDiscoveryFailure = new HttpRequestException("offline discovery");
        }
        model.UpdateSystemContext("Sol", null, 42);
        await model.SetCommanderAsync("Test Cmdr");
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.SiteRemovalConfirmationRequested += _ => Task.FromResult(true);
        model.SystemEditor.Sites[0].IsSelectedForRemoval = true;
        await model.SystemEditor.RemoveSelectedSitesAsync();
        Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned);
        model.UpdateSystemContext("Achenar", null, 43);
        await model.CurrentSystemPlanningTask;
        await model.RefreshAsync();
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        Assert.Contains(model.Projects, row => row.BuildName == "Test Project (Plan)");
    }

    [Theory]
    [InlineData("away")]
    [InlineData("return")]
    [InlineData("failure")]
    [InlineData("commander")]
    [InlineData("pending-travel")]
    public async Task PublicationReconcilesDetachedDraftWithoutChangingAnotherCommander(string transition)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "Published Local Plan";
        ColonizationSystemRecord server = client.PlanningSystems!["Sol"];
        ColonizationSystemSite remote = server.Sites[0] with { Id = "remote", Name = "Remote Only Plan" };
        client.PlanningSystems["Sol"] = server with { Sites = [server.Sites[0], remote] };
        await model.SystemEditor.ReviewAsync();
        Assert.True(model.SystemEditor.CanConfirmPublish);
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        client.SystemPublishTask = response.Task;
        Task publish = model.SystemEditor.ConfirmPublishAsync();
        Assert.Single(client.SystemUpdates);
        var destination = new TaskCompletionSource<ColonizationSystemRecord>();
        Func<string, CancellationToken, Task<ColonizationSystemRecord>> read = client.LoadPlanningSystem!;
        client.LoadPlanningSystem = (name, token) =>
            transition == "pending-travel" && name == "Achenar" ? destination.Task : read(name, token);
        model.UpdateSystemContext("Achenar", null, 43);
        if (transition != "pending-travel")
        {
            await model.CurrentSystemPlanningTask;
        }
        if (transition == "return")
        {
            model.UpdateSystemContext("Sol", null, 42);
            await model.CurrentSystemPlanningTask;
        }
        if (transition == "commander")
        {
            client.PlanningSystems["Sol"] = server with
            {
                Sites = [server.Sites[0] with { Name = "Other Commander Plan" }],
            };
            await model.SetCommanderAsync("Other Cmdr");
        }
        ColonizationSystemRecord published = server with
        {
            Sites = [server.Sites[0] with { Name = "Published Local Plan" }, remote],
        };
        if (transition == "failure")
        {
            response.SetException(new HttpRequestException("publish unavailable"));
        }
        else
        {
            if (transition != "commander")
            {
                client.PlanningSystems["Sol"] = published;
            }
            response.SetResult(published);
        }
        await publish.WaitAsync(TimeSpan.FromSeconds(5));
        if (transition == "pending-travel")
        {
            destination.SetResult(FilterPlanningSystem("Achenar", 43));
            await model.CurrentSystemPlanningTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 43);
        }
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        if (transition == "commander")
        {
            Assert.Contains(model.Projects, row => row.BuildName == "Other Commander Plan (Plan)");
            Assert.DoesNotContain(model.Projects, row => row.BuildName == "Published Local Plan (Plan)");
        }
        else
        {
            Assert.Contains(model.Projects, row => row.BuildName == "Published Local Plan (Plan)");
            Assert.Equal(
                transition != "failure",
                model.Projects.Any(row => row.BuildName == "Remote Only Plan (Plan)")
            );
        }
    }

    [Fact]
    public async Task JumpPlanningReadsOnlyCurrentSystemAndKeepsOtherPlans()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.ShowUnaffiliatedProjectsInCurrentSystem = true;
        int discoveries = client.PlanningDiscoveryCommanders.Count;
        var requests = new List<string>();
        ColonizationSystemRecord next = client.PlanningSystems!["Sol"] with
        {
            Name = "Achenar",
            SystemAddress = 43,
            Sites = [client.PlanningSystems["Sol"].Sites[0] with { Id = "remote", Name = "Remote Plan" }],
        };
        client.LoadPlanningSystem = (name, _) =>
        {
            requests.Add(name);
            return Task.FromResult(name == "Achenar" ? next : client.PlanningSystems[name]);
        };
        model.UpdateSystemContext("Achenar", null, 43);
        await model.CurrentSystemPlanningTask;
        Assert.Equal(["Achenar"], requests);
        Assert.Equal(discoveries, client.PlanningDiscoveryCommanders.Count);
        Assert.Contains(model.Projects, row => row.BuildName == "Remote Plan (Plan)");
        Assert.Contains(model.Projects, row => row.BuildName == "Test Project (Plan)");
        model.UpdateSystemContext("Achenar", null, 43);
        Assert.Single(requests);
    }

    [Theory]
    [InlineData("jump", false)]
    [InlineData("consent", false)]
    [InlineData("commander", false)]
    [InlineData("dispose", false)]
    [InlineData("refresh", false)]
    [InlineData("jump", true)]
    [InlineData("consent", true)]
    [InlineData("commander", true)]
    [InlineData("dispose", true)]
    [InlineData("refresh", true)]
    public async Task JumpPlanningCancelsSupersededReads(string change, bool honorsCancellation)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        ColonizationSystemRecord home = client.PlanningSystems!["Sol"];
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        CancellationToken captured = default;
        client.LoadPlanningSystem = (_, token) =>
        {
            captured = token;
            return honorsCancellation ? response.Task.WaitAsync(token) : response.Task;
        };
        try
        {
            model.UpdateSystemContext("Sol", null, 42);
            Task pending = model.CurrentSystemPlanningTask;
            Assert.True(captured.CanBeCanceled);
            client.LoadPlanningSystem = (name, _) => Task.FromResult(client.PlanningSystems[name]);
            switch (change)
            {
                case "jump":
                    model.UpdateSystemContext("Achenar", null, 43);
                    break;
                case "consent":
                    model.IsEnabled = false;
                    model.IsEnabled = true;
                    break;
                case "commander":
                    await model.SetCommanderAsync("Other Cmdr");
                    break;
                case "dispose":
                    model.Dispose();
                    break;
                case "refresh":
                    await model.RefreshAsync();
                    break;
            }
            Assert.True(captured.IsCancellationRequested);
            response.TrySetResult(home with { Sites = [home.Sites[0] with { Name = "Stale Plan" }] });
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain(model.Projects, row => row.BuildName == "Stale Plan (Plan)");
        }
        finally
        {
            response.TrySetResult(home);
        }
    }

    [Fact]
    public async Task JumpPlanningKeepsNewerLocalEdits()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        await model.SystemEditor.LoadAsync();
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        client.LoadPlanningSystem = (_, _) => response.Task;
        model.UpdateSystemContext("Sol", new(1, 2, 3), 42);
        Task pending = model.CurrentSystemPlanningTask;
        model.SystemEditor.Sites[0].Name = "Newer Local Plan";
        response.SetResult(client.PlanningSystems!["Sol"]);
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(model.Projects, row => row.BuildName == "Newer Local Plan (Plan)");
        Assert.DoesNotContain(model.Projects, row => row.BuildName == "Test Project (Plan)");
    }

    [Fact]
    public async Task JumpPlanningFailureKeepsCachedNeeds()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        client.LoadPlanningSystem = (_, _) =>
            Task.FromException<ColonizationSystemRecord>(new HttpRequestException("Offline"));
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        Assert.Contains(model.Projects, row => row.BuildName == "Test Project (Plan)");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task JumpsDuringFullRefreshKeepDiscoveredAndUpdatedRemotePlans(bool duringSystemRead, bool cached)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        ColonizationSystemRecord remote = FilterPlanningSystem("Remote Colony", 47);
        client.PlanningSystems![remote.Name] = remote;
        client.DiscoveredPlanningSystems = cached ? [remote] : [];
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        if (cached)
        {
            model.UpdateSystemContext("Sol", null, 42);
            await model.CurrentSystemPlanningTask;
            await model.SystemEditor.LoadAsync();
        }
        int discoveries = client.PlanningDiscoveryCommanders.Count;
        remote = remote with { Sites = [remote.Sites[0] with { Name = "Updated Remote Plan" }] };
        client.PlanningSystems[remote.Name] = remote;
        client.DiscoveredPlanningSystems = [remote];
        var discovery = new TaskCompletionSource<IReadOnlyList<ColonizationSystemRecord>>();
        var system = new TaskCompletionSource<ColonizationSystemRecord>();
        var requests = new List<string>();
        if (!duringSystemRead)
        {
            client.PlanningDiscoveryTask = discovery.Task;
        }
        client.LoadPlanningSystem = (name, _) =>
        {
            requests.Add(name);
            return duringSystemRead && name == "Sol" ? system.Task : Task.FromResult(client.PlanningSystems[name]);
        };
        Task refresh = model.RefreshAsync();
        Assert.True(model.IsBusy);
        model.UpdateSystemContext("Achenar", null, 43);
        model.UpdateSystemContext("Sol", null, 42);
        model.UpdateSystemContext("Achenar", null, 43);
        discovery.TrySetResult([remote]);
        system.TrySetResult(client.PlanningSystems["Sol"]);
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        await model.CurrentSystemPlanningTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(
            "Updated Remote Plan (Plan)",
            Assert.Single(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 47).BuildName
        );
        Assert.Equal(discoveries + 1, client.PlanningDiscoveryCommanders.Count);
        Assert.Single(requests, name => name == "Sol");
        Assert.Single(requests, name => name == "Remote Colony");
        Assert.False(model.IsBusy);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public async Task QueuedJumpSurvivesAutoRefreshCancellationDuringDiscovery(
        bool expire,
        bool honorsCancellation,
        bool withdrawConsent
    )
    {
        var clock = new AutoRefreshClock();
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client, clock.DelayAsync);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        ColonizationSystemRecord destination = FilterPlanningSystem("Achenar", 43);
        client.PlanningSystems!["Achenar"] = destination;
        var workspaceEntered = new TaskCompletionSource();
        var workspace = new TaskCompletionSource<ColonizationCommanderProjects>();
        var discoveryEntered = new TaskCompletionSource();
        var discovery = new TaskCompletionSource<IReadOnlyList<ColonizationSystemRecord>>();
        client.LoadWorkspace = _ =>
        {
            workspaceEntered.TrySetResult();
            return workspace.Task;
        };
        client.LoadPlanningDiscovery = (_, token) =>
        {
            discoveryEntered.TrySetResult();
            return honorsCancellation ? discovery.Task.WaitAsync(token) : discovery.Task;
        };
        client.LoadPlanningSystem = (name, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(client.PlanningSystems[name]);
        };
        try
        {
            model.IsAutoRefreshEnabled = true;
            (await clock.NextTickAsync()).SetResult();
            await workspaceEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            model.UpdateSystemContext("Achenar", null, 43);
            workspace.SetResult(client.Workspace);
            await discoveryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (withdrawConsent)
            {
                model.IsEnabled = false;
                model.IsEnabled = true;
            }
            else if (expire)
            {
                clock.Expire();
                await WaitForAsync(() => !model.IsAutoRefreshEnabled);
            }
            else
            {
                model.IsAutoRefreshEnabled = false;
            }
            discovery.TrySetResult([]);
            await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
            await model.CurrentSystemPlanningTask.WaitAsync(TimeSpan.FromSeconds(5));
            if (withdrawConsent)
            {
                Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 43);
            }
            else
            {
                Assert.Contains(model.Projects, row => row.Project.IsPlanned && row.Project.SystemAddress == 43);
            }
            Assert.False(model.IsBusy);
            Assert.False(model.IsAutoRefreshEnabled);
        }
        finally
        {
            workspace.TrySetResult(client.Workspace);
            discovery.TrySetResult([]);
        }
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, false, true)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, false, false)]
    public async Task PublicationAndRefreshKeepTheNewestAuthoritativeRevision(
        bool refreshNewer,
        bool publishFirst,
        bool deleted,
        bool travel
    )
    {
        (
            ColonizationViewModel model,
            StubRavenColonialClient client,
            ColonizationSystemRecord server,
            TaskCompletionSource<ColonizationSystemRecord> response,
            Task publish
        ) = await StartDelayedPlanningPublicationAsync(travel);
        using (model)
        {
            client.Workspace = client.Workspace with
            {
                Projects = client
                    .Workspace.Projects.Append(Project("remote-live", "Remote", 100) with { SystemName = "Achenar" })
                    .ToArray(),
            };
            ColonizationSystemRecord published = server with
            {
                Revision = 2,
                Sites = [server.Sites[0] with { Name = "Local Draft" }],
            };
            ColonizationSystemRecord refreshed = server with
            {
                Revision = refreshNewer ? 3 : 1,
                Sites = deleted ? [] : [server.Sites[0] with { Name = "Refreshed Plan" }],
            };
            var waiting = new TaskCompletionSource();
            var finish = new TaskCompletionSource<ColonizationSystemRecord>();
            client.LoadPlanningSystem = (name, _) =>
            {
                if (name == "Achenar")
                {
                    waiting.TrySetResult();
                    return finish.Task;
                }
                return Task.FromResult(refreshed);
            };
            Task refresh = model.RefreshAsync();
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (publishFirst)
            {
                response.SetResult(published);
                await publish.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finish.SetResult(client.PlanningSystems!["Achenar"]);
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            if (!publishFirst)
            {
                response.SetResult(published);
                await publish.WaitAsync(TimeSpan.FromSeconds(5));
            }
            if (deleted)
            {
                Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned);
            }
            else
            {
                Assert.Equal(
                    (refreshNewer ? "Refreshed Plan" : "Local Draft") + " (Plan)",
                    Assert.Single(model.Projects, row => row.Project.IsPlanned).BuildName
                );
            }
        }
    }

    [Theory]
    [InlineData("id", false)]
    [InlineData("id", true)]
    [InlineData("name", false)]
    [InlineData("name", true)]
    [InlineData("identity", false)]
    [InlineData("identity", true)]
    public async Task InvalidPublicationNeverNotifiesOrPoisonsPlanningCache(string invalid, bool travel)
    {
        (
            ColonizationViewModel model,
            StubRavenColonialClient _,
            ColonizationSystemRecord server,
            TaskCompletionSource<ColonizationSystemRecord> response,
            Task publish
        ) = await StartDelayedPlanningPublicationAsync(travel);
        using (model)
        {
            int notifications = 0;
            model.SystemEditor.SystemPublished += (_, _) => notifications++;
            ColonizationSystemSite first = server.Sites[0] with { Name = "Invalid First" };
            ColonizationSystemRecord malformed = server with
            {
                Revision = 2,
                SystemAddress = invalid == "identity" ? 0 : server.SystemAddress,
                Sites =
                [
                    first,
                    first with
                    {
                        Id = invalid == "id" ? first.Id : "different",
                        Name = invalid == "name" ? first.Name : "Invalid Second",
                    },
                ],
            };
            response.SetResult(malformed);
            await publish.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, notifications);
            model.UpdateSystemContext("Sol", null, 42);
            await model.CurrentSystemPlanningTask;
            Assert.Equal("Local Draft (Plan)", Assert.Single(model.Projects, row => row.Project.IsPlanned).BuildName);
        }
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.DoesNotContain(
            store.LoadPlannedSystems("Test Cmdr").SelectMany(system => system.Sites),
            site => site.Name.StartsWith("Invalid", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ReturningToCommanderRejectsPublicationFromItsPreviousSession()
    {
        (
            ColonizationViewModel model,
            StubRavenColonialClient client,
            ColonizationSystemRecord server,
            TaskCompletionSource<ColonizationSystemRecord> response,
            Task publish
        ) = await StartDelayedPlanningPublicationAsync();
        using (model)
        {
            client.PlanningSystems!["Sol"] = server with
            {
                Revision = 3,
                Sites = [server.Sites[0] with { Name = "New Session Plan" }],
            };
            await model.SetCommanderAsync("Other Cmdr");
            await model.SetCommanderAsync("Test Cmdr");
            Assert.Contains(model.Projects, row => row.BuildName == "New Session Plan (Plan)");
            response.SetResult(
                server with
                {
                    Revision = 10,
                    Sites = [server.Sites[0] with { Name = "Obsolete Session Plan" }],
                }
            );
            await publish.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(
                "New Session Plan (Plan)",
                Assert.Single(model.Projects, row => row.Project.IsPlanned).BuildName
            );
        }
    }

    [Fact]
    public async Task PublicationRetiresSubmittedEditFromAnOlderFullRefresh()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        await model.SystemEditor.LoadAsync();
        var workspace = new TaskCompletionSource<ColonizationCommanderProjects>();
        client.LoadWorkspace = _ => workspace.Task;
        Task refresh = model.RefreshAsync();
        model.SystemEditor.Sites[0].Name = "Submitted Draft";
        await model.SystemEditor.ReviewAsync();
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        client.SystemPublishTask = response.Task;
        Task publish = model.SystemEditor.ConfirmPublishAsync();
        model.UpdateSystemContext("Achenar", null, 43);
        ColonizationSystemRecord server = client.PlanningSystems!["Sol"];
        ColonizationSystemRecord newest = server with
        {
            Revision = 3,
            Sites = [server.Sites[0] with { Name = "Newest Server Plan" }],
        };
        client.PlanningSystems["Sol"] = newest;
        var waiting = new TaskCompletionSource();
        var finish = new TaskCompletionSource<ColonizationSystemRecord>();
        client.LoadPlanningSystem = (name, _) =>
        {
            if (name == "Achenar")
            {
                waiting.TrySetResult();
                return finish.Task;
            }
            return Task.FromResult(newest);
        };
        workspace.SetResult(client.Workspace);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        response.SetResult(server with { Revision = 2, Sites = [server.Sites[0] with { Name = "Submitted Draft" }] });
        await publish.WaitAsync(TimeSpan.FromSeconds(5));
        finish.SetResult(client.PlanningSystems["Achenar"]);
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(
            "Newest Server Plan (Plan)",
            Assert.Single(model.Projects, row => row.Project.IsPlanned).BuildName
        );
    }

    [Fact]
    public async Task DiscoveryFallbackCannotResurrectAPublishedDeletion()
    {
        (
            ColonizationViewModel model,
            StubRavenColonialClient client,
            ColonizationSystemRecord server,
            TaskCompletionSource<ColonizationSystemRecord> response,
            Task publish
        ) = await StartDelayedPlanningPublicationAsync();
        using (model)
        {
            client.DiscoveredPlanningSystems = [server with { Revision = 1 }, client.PlanningSystems!["Achenar"]];
            var systemEntered = new TaskCompletionSource();
            var systemResponse = new TaskCompletionSource<ColonizationSystemRecord>();
            var waiting = new TaskCompletionSource();
            var finish = new TaskCompletionSource<ColonizationSystemRecord>();
            client.LoadPlanningSystem = (name, _) =>
            {
                if (name == "Sol")
                {
                    systemEntered.TrySetResult();
                    return systemResponse.Task;
                }
                waiting.TrySetResult();
                return finish.Task;
            };
            Task refresh = model.RefreshAsync();
            await systemEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            response.SetResult(server with { Revision = 2, Sites = [] });
            await publish.WaitAsync(TimeSpan.FromSeconds(5));
            systemResponse.SetException(new HttpRequestException("offline system"));
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            finish.SetResult(client.PlanningSystems["Achenar"]);
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain(model.Projects, row => row.Project.IsPlanned);
        }
    }

    [Fact]
    public async Task AlreadyAppliedReviewKeepsTheAuthoritativeRevision()
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "Already Applied";
        ColonizationSystemRecord server = client.PlanningSystems!["Sol"];
        client.PlanningSystems["Sol"] = server with
        {
            Revision = 3,
            Sites = [server.Sites[0] with { Name = "Already Applied" }],
        };
        await model.SystemEditor.ReviewAsync();
        Assert.False(model.SystemEditor.HasLocalChanges);
        Assert.Equal(3, model.SystemEditor.PlanningSnapshot!.Revision);
    }

    private async Task<(
        ColonizationViewModel Model,
        StubRavenColonialClient Client,
        ColonizationSystemRecord Server,
        TaskCompletionSource<ColonizationSystemRecord> Response,
        Task Publish
    )> StartDelayedPlanningPublicationAsync(bool travel = true)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 42);
        await model.CurrentSystemPlanningTask;
        await model.SystemEditor.LoadAsync();
        model.SystemEditor.Sites[0].Name = "Local Draft";
        await model.SystemEditor.ReviewAsync();
        Assert.True(model.SystemEditor.CanConfirmPublish);
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        client.SystemPublishTask = response.Task;
        Task publish = model.SystemEditor.ConfirmPublishAsync();
        Assert.Single(client.SystemUpdates);
        if (travel)
        {
            model.UpdateSystemContext("Achenar", null, 43);
            await model.CurrentSystemPlanningTask;
        }
        return (model, client, client.PlanningSystems!["Sol"], response, publish);
    }
}
