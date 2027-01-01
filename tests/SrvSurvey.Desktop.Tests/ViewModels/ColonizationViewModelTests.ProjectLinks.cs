using System.Net;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class ColonizationViewModelTests
{
    private static ColonizationProject LinkedBuild() =>
        Project("reach", "Kepler Reach", 100, systemAddress: 20, architectName: "Finch") with
        {
            IsProtected = true,
            Commanders = new()
            {
                ["Finch"] = [],
                ["Test Cmdr"] = [],
                ["Vale"] = [],
            },
            LinkedFleetCarriers =
            [
                new()
                {
                    MarketId = 41,
                    Name = "ABC-123",
                    DisplayName = "Voyager",
                },
                new()
                {
                    MarketId = 77,
                    Name = "DEF-456",
                    AssignedCommodities = ["steel"],
                },
            ],
        };

    private static StubRavenColonialClient LinkClient() =>
        new()
        {
            Workspace = new(
                [LinkedBuild()],
                [],
                null,
                [
                    new()
                    {
                        MarketId = 42,
                        Name = "ABC-123",
                        DisplayName = "Voyager",
                    },
                ]
            ),
        };

    private sealed class LinkClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private async Task<ColonizationViewModel> OpenLinksAsync(
        IRavenColonialClient client,
        string commander = "Test Cmdr"
    )
    {
        var clock = new LinkClock();
        var model = new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "links.json")),
            client,
            utcNow: clock.GetUtcNow
        )
        {
            CarrierNotifications = new(new NotificationSettingsStore(Path.Combine(directory, "alerts.json")), clock),
            IsEnabled = true,
        };
        model.SetCommanderProfile("F123", true, "key");
        await model.SetCommanderAsync(commander);
        return model;
    }

    private static List<string> ObserveCarrierReviews(ColonizationViewModel model)
    {
        var prompts = new List<string>();
        model.ShowCarrierReview = (warning, _, _) =>
        {
            prompts.Add(warning);
            return Task.CompletedTask;
        };
        return prompts;
    }

    [Fact]
    public async Task CarrierLinksWarnOncePerMismatchedDockWithoutRedirectingSales()
    {
        StubRavenColonialClient client = LinkClient();
        client.Workspace = client.Workspace with { FleetCarriers = [new() { MarketId = 41, Name = "ABC-123" }] };
        using ColonizationViewModel model = await OpenLinksAsync(client);
        model.FleetCarrierCargoSyncEnabled = true;
        List<string> prompts = ObserveCarrierReviews(model);
        NotificationViewModel overlay = model.CarrierNotifications!;
        Assert.Empty(overlay.Messages);
        JournalEventEnvelope[] sale =
        [
            CarrierDock(),
            Event("MarketSell", "\"MarketID\":42,\"Type\":\"steel\",\"Count\":5"),
        ];
        model.ApplyJournalEvents(sale);
        await model.SynchronizeLiveProjectsAsync(sale, true);
        await model.RefreshAsync();

        string warning = Assert.Single(prompts);
        Assert.Contains("Kepler Reach", warning);
        Assert.Contains("ABC-123", warning);
        Assert.Contains("Linked MarketID 41", warning);
        Assert.Contains("Docked MarketID 42", warning);
        Assert.Contains("Sales may go unreported", warning);
        Assert.Equal(warning, Assert.Single(overlay.Messages).Text);
        Assert.True(Assert.Single(model.Projects).HasCarrierWarning);
        Assert.Empty(client.FleetCarrierAdjustments);
        Assert.Empty(client.ProjectCarrierRequests);

        model.ApplyJournalEvents([Event("Undocked", string.Empty)]);
        Assert.Empty(overlay.Messages);
        Assert.Empty(model.CarrierLinkWarning);
        model.ApplyJournalEvents([CarrierDock()]);
        Assert.Equal(2, prompts.Count);
        Assert.Single(overlay.Messages);
        model.ApplyJournalEvents([Event("Undocked", string.Empty), CarrierDock()]);
        Assert.Equal(3, prompts.Count);
        Assert.Single(overlay.Messages);
    }

    [Fact]
    public async Task CarrierLinksKeepDockedIdentityAcrossCarrierJump()
    {
        using ColonizationViewModel model = await OpenLinksAsync(LinkClient());
        List<string> prompts = ObserveCarrierReviews(model);
        model.UpdateSystemContext("Test", null, 20, journalPending: true);
        model.ApplyJournalEvents([CarrierDock()]);
        Assert.Equal(42, model.DockedCarrierMarketId);
        Assert.Single(prompts);

        model.UpdateSystemContext("Arden", null, 33, journalPending: true);
        model.ApplyJournalEvents([
            Event(
                "CarrierJump",
                """
                "Docked":true,"StationType":"FleetCarrier","StationName":"ABC-123","MarketID":42,"StarSystem":"Arden","SystemAddress":33
                """
            ),
        ]);

        Assert.Equal(42, model.DockedCarrierMarketId);
        Assert.Contains("Docked MarketID 42", model.CarrierLinkWarning);
        Assert.Single(prompts);
    }

    [Fact]
    public async Task CarrierLinksDoNotReopenReviewWhenOneOfTwoBuildsIsFixed()
    {
        StubRavenColonialClient client = LinkClient();
        ColonizationProject other = LinkedBuild() with { BuildId = "ridge", BuildName = "Ridge" };
        client.Workspace = client.Workspace with { Projects = [LinkedBuild(), other] };
        using ColonizationViewModel model = await OpenLinksAsync(client);
        List<string> prompts = ObserveCarrierReviews(model);
        model.ApplyJournalEvents([CarrierDock()]);
        Assert.Contains("Kepler Reach", Assert.Single(prompts));
        client.Workspace = client.Workspace with
        {
            Projects =
            [
                LinkedBuild() with
                {
                    LinkedFleetCarriers = [new() { MarketId = 42, Name = "ABC-123" }],
                },
                other,
            ],
        };
        await model.RefreshAsync();

        Assert.Single(prompts);
        Assert.Contains("Ridge", model.CarrierLinkWarning);
        Assert.DoesNotContain("Kepler Reach", Assert.Single(model.CarrierNotifications!.Messages).Text);
    }

    [Fact]
    public async Task CarrierLinksDefaultWritesOnlyUseCommanderRoster()
    {
        StubRavenColonialClient client = LinkClient();
        using ColonizationViewModel model = await OpenLinksAsync(client);
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(item =>
            item.Value == ColonizationProjectBuildFilter.Building
        );
        await model.LinkCarrierToSelectedProjectsAsync();

        Assert.Equal(("reach", 42L, true), Assert.Single(client.ProjectCarrierRequests));
        Assert.Equal(42, Assert.Single(model.ProjectEditor.CarrierSelection.CaptureSelectedIds()));
    }

    [Fact]
    public async Task CarrierLinksMarketSearchPreservesExplicitAffiliatedSelection()
    {
        using ColonizationViewModel model = await OpenLinksAsync(LinkClient());
        model.CarrierSelection.Restore([77]);
        model.OpenShopping();
        await model.RefreshAsync();

        Assert.Equal(77, Assert.Single(model.MarketSearchWorkspace!.CarrierSelection.CaptureSelectedIds()));
        Assert.Equal(77, Assert.Single(model.CarrierSelection.CaptureSelectedIds()));
    }

    [Fact]
    public async Task CarrierLinksReviewListsAllDuplicatesAndFiltersByLinkedMarketIdAcrossSystems()
    {
        StubRavenColonialClient client = LinkClient();
        var refreshed = new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);
        ColonizationProject other = Project("ridge", "Ridge", 100, systemAddress: 33) with
        {
            SystemName = "Arden",
            LinkedFleetCarriers =
            [
                new()
                {
                    MarketId = 42,
                    Name = "ABC-123",
                    DisplayName = "Voyager",
                    LastRefresh = refreshed,
                },
                new() { MarketId = 78, Name = "DEF-456" },
            ],
        };
        client.Workspace = client.Workspace with { Projects = [LinkedBuild(), other] };
        using ColonizationViewModel model = await OpenLinksAsync(client);
        var reviews = new List<IReadOnlyList<ColonizationCarrierChoice>>();
        model.ShowCarrierReview = (_, choices, _) =>
        {
            reviews.Add(choices);
            return Task.CompletedTask;
        };
        model.UpdateCarrierLinkWarning();
        await model.RefreshAsync();

        Assert.Equal(new long[] { 41, 42, 77, 78 }, Assert.Single(reviews).Select(item => item.MarketId).Order());
        Assert.Contains("Kepler Reach", model.CarrierLinkWarning);
        Assert.Contains("Ridge", model.CarrierLinkWarning);
        Assert.Empty(model.CarrierNotifications!.Messages);
        Assert.Equal(refreshed, model.CarrierSelection.Items.Single(item => item.MarketId == 42).Choice.LastRefresh);
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(item => item.SystemName == "Arden");
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(item =>
            item.Value == ColonizationProjectBuildFilter.Planning
        );
        model.ShowCarrierProjects(41);
        Assert.Equal("All Systems", model.ProjectSystemFilter.Label);
        Assert.Equal("All Projects", model.ProjectBuildFilter.Label);
        Assert.Equal("Kepler Reach", Assert.Single(model.VisibleProjects).BuildName);
        model.ProjectCarrierFilter = model.ProjectCarrierOptions.Single(item => item.MarketId == 42);
        Assert.Equal("Ridge", Assert.Single(model.VisibleProjects).BuildName);
    }

    [Fact]
    public async Task CarrierLinksRememberReviewedDuplicatesButStillWarnAtTheOtherMarket()
    {
        StubRavenColonialClient client = LinkClient();
        using (ColonizationViewModel first = await OpenLinksAsync(client))
        {
            var editor = new ProjectLinksEditor(first, Assert.Single(first.Projects).Project, true);
            Assert.True(editor.HasDuplicates);
            Assert.True(await first.SaveProjectLinksAsync(editor), editor.Status);
            Assert.Empty(client.ProjectCarrierRequests);
        }
        using ColonizationViewModel reopened = await OpenLinksAsync(client);
        Assert.Empty(reopened.CarrierLinkWarning);
        reopened.ApplyJournalEvents([CarrierDock()]);
        Assert.Contains("Docked MarketID 42", Assert.Single(reopened.CarrierNotifications!.Messages).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CarrierLinksSwapOnProtectedBuildPreservesOtherAssignmentsAndReportsRejectedRemoval(bool accepted)
    {
        StubRavenColonialClient client = LinkClient();
        client.ChangeProjectCarrier = (_, id, add) =>
        {
            if (!add && !accepted)
            {
                throw new RavenColonialServiceException(HttpStatusCode.Forbidden, "unlink carrier", "Access denied");
            }
            ColonizationProject project = Assert.Single(client.Workspace.Projects);
            client.Workspace = client.Workspace with
            {
                Projects =
                [
                    project with
                    {
                        LinkedFleetCarriers = add
                            ? [.. project.LinkedFleetCarriers, new() { MarketId = id, Name = "ABC-123" }]
                            : [.. project.LinkedFleetCarriers.Where(item => item.MarketId != id)],
                    },
                ],
            };
            return Task.CompletedTask;
        };
        using ColonizationViewModel model = await OpenLinksAsync(client);
        List<string> prompts = ObserveCarrierReviews(model);
        model.ApplyJournalEvents([CarrierDock()]);
        var editor = new ProjectLinksEditor(model, Assert.Single(model.Projects).Project, true);
        CarrierLinkRow row = editor.Rows.Single(item => item.HasDuplicates);
        row.Selected = row.Options.Single(item => item.MarketId == 42);
        Assert.Contains("+ 42", editor.Changes);
        Assert.Contains("− 41", editor.Changes);
        Assert.Empty(client.ProjectCarrierRequests);

        Assert.Equal(accepted, await model.SaveProjectLinksAsync(editor));
        Assert.Single(prompts);

        List<ColonizationProjectFleetCarrier> links = Assert.Single(model.Projects).Project.LinkedFleetCarriers;
        Assert.Equal(accepted ? new long[] { 42, 77 } : [41, 42, 77], links.Select(item => item.MarketId).Order());
        Assert.Equal("steel", Assert.Single(links.Single(item => item.MarketId == 77).AssignedCommodities));
        Assert.Empty(client.FleetCarrierAdjustments);
        if (accepted)
        {
            Assert.Empty(model.CarrierLinkWarning);
            Assert.Empty(model.CarrierNotifications!.Messages);
        }
        else
        {
            Assert.Contains("403", editor.Status);
            Assert.Contains("Access denied", editor.Status);
            Assert.Contains("Verified changes: + 42", editor.Status);
            Assert.True(Assert.Single(model.Projects).HasCarrierWarning);
        }
    }

    [Fact]
    public async Task CarrierLinksKeepOriginalWhenReplacementCannotBeVerified()
    {
        StubRavenColonialClient client = LinkClient();
        using ColonizationViewModel model = await OpenLinksAsync(client);
        var editor = new ProjectLinksEditor(model, Assert.Single(model.Projects).Project, true);
        editor.Remove(editor.Rows.Single(row => row.Selected.MarketId == 41));
        editor.Add(editor.Available.Single(item => item.MarketId == 42), string.Empty);

        Assert.False(await model.SaveProjectLinksAsync(editor));
        Assert.Equal(("reach", 42L, true), Assert.Single(client.ProjectCarrierRequests));
        Assert.Contains(Assert.Single(model.Projects).Project.LinkedFleetCarriers, link => link.MarketId == 41);
        Assert.True(Assert.Single(model.Projects).HasCarrierWarning);
    }

    [Theory]
    [InlineData("Test Cmdr", false)]
    [InlineData("Finch", true)]
    public async Task CarrierLinksOnlyArchitectCanRemoveOwnCommanderLink(string commander, bool architect)
    {
        StubRavenColonialClient client = LinkClient();
        client.ValidatedCommanderName = commander;
        client.LoadProject = (_, _) =>
        {
            ColonizationProject project = LinkedBuild();
            foreach (LinkCall addition in client.LinkRequests)
            {
                project.Commanders.Add(addition.CommanderName, []);
            }
            foreach (LinkCall removal in client.UnlinkRequests)
            {
                project.Commanders.Remove(removal.CommanderName);
            }
            return Task.FromResult<ColonizationProject?>(project);
        };
        using ColonizationViewModel model = await OpenLinksAsync(client, commander);
        var editor = new ProjectLinksEditor(model, Assert.Single(model.Projects).Project, false);
        Assert.True(editor.CanSave);
        ProjectCommanderLink owner = editor.CommanderRows.Single(row => row.IsArchitect);
        Assert.Equal("Finch", owner.Name);
        Assert.Equal(architect, owner.CanRemove);
        editor.Remove(owner);
        editor.Remove(editor.CommanderRows.Single(row => row.Name == "Vale"));
        editor.Add(null, "North");
        Assert.Empty(client.LinkRequests);
        Assert.Empty(client.UnlinkRequests);

        Assert.True(await model.SaveProjectLinksAsync(editor), editor.Status);
        ColonizationProject saved = Assert.Single(model.Projects).Project;
        Assert.True(saved.HasCommander("North"));
        Assert.False(saved.HasCommander("Vale"));
        Assert.Equal(!architect, saved.HasCommander("Finch"));
        Assert.True(saved.HasCommander("Test Cmdr"));
    }

    [Fact]
    public async Task CarrierLinksRecheckMembershipBeforePublishing()
    {
        StubRavenColonialClient client = LinkClient();
        using ColonizationViewModel model = await OpenLinksAsync(client);
        var editor = new ProjectLinksEditor(model, Assert.Single(model.Projects).Project, false);
        editor.Add(null, "North");
        ColonizationProject revoked = LinkedBuild();
        revoked.Commanders.Remove("Test Cmdr");
        client.Workspace = client.Workspace with { Projects = [revoked] };

        Assert.False(await model.SaveProjectLinksAsync(editor));
        Assert.Contains("access changed", editor.Status);
        Assert.Empty(client.LinkRequests);
        var reopened = new ProjectLinksEditor(model, Assert.Single(model.Projects).Project, true);
        Assert.False(reopened.CanEdit);
        Assert.False(reopened.CanSave);
    }

    [Theory]
    [InlineData("Vale", 41, "Raven key")]
    [InlineData("Test Cmdr", 77, "commodity assignments")]
    public async Task CarrierLinksBlockUnsafeRemoval(string signer, long marketId, string reason)
    {
        StubRavenColonialClient client = LinkClient();
        client.ValidatedCommanderName = signer;
        using ColonizationViewModel model = await OpenLinksAsync(client);
        var editor = new ProjectLinksEditor(model, Assert.Single(model.Projects).Project, true);
        editor.Remove(editor.Rows.Single(row => row.Selected.MarketId == marketId));

        Assert.False(await model.SaveProjectLinksAsync(editor));
        Assert.Contains(reason, editor.Status);
        Assert.Empty(client.ProjectCarrierRequests);
    }

    [Fact]
    public async Task CarrierLinksNameSearchDistinguishesIdenticalResultsWithoutChangingSelection()
    {
        using var http = new HttpClient(new CarrierSearchHandler());
        using ColonizationViewModel model = await OpenLinksAsync(new RavenColonialClient(http));
        var editor = new ProjectLinksEditor(model, Assert.Single(model.Projects).Project, true);
        Assert.False(editor.HasDuplicates);

        await editor.SearchAsync("Voyager");

        CarrierLinkRow row = Assert.Single(editor.Rows);
        Assert.True(row.HasDuplicates, editor.Status);
        Assert.Equal(41, row.Selected.MarketId);
        Assert.Equal(new long[] { 41, 42, 43 }, row.Options.Select(option => option.MarketId).Order());
        Assert.Equal(new long[] { 42, 43 }, editor.Available.Select(option => option.MarketId).Order());
        Assert.Empty(editor.Changes);

        await editor.SearchAsync("Missing");
        Assert.Contains("No carriers found", editor.Status);
        await editor.SearchAsync(string.Empty);
        Assert.Equal(new long[] { 42, 43 }, editor.Available.Select(option => option.MarketId).Order());
        await editor.SearchAsync("Only linked");
        Assert.Contains("already linked", editor.Status);
    }

    private sealed class CarrierSearchHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            string response = request.RequestUri!.AbsolutePath switch
            {
                "/api/cmdr/Test%20Cmdr/active" => """
                    [{"buildId":"reach","buildName":"Kepler Reach","buildType":"no_truss","systemName":"Test",
                      "systemAddress":20,"protect":true,"commanders":{"Test Cmdr":[]},"linkedFC":[{"marketId":41,"name":"ABC-123"}]}]
                    """,
                "/api/FC/query/Voyager" => """
                    [{"market_id":41,"name":"ABC-123","carrier_name":"Voyager"},
                     {"market_id":42,"name":"ABC-123","carrier_name":"Voyager"},
                     {"market_id":43,"name":"ABC-123","carrier_name":"Voyager"}]
                    """,
                "/api/cmdr/Test%20Cmdr/primary" => "null",
                "/api/FC/query/Only%20linked" => """[{"market_id":41,"name":"ABC-123","carrier_name":"Voyager"}]""",
                _ => "[]",
            };
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) }
            );
        }
    }
}
