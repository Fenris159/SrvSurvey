using System.Globalization;
using System.Text.Json;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class ColonizationSystemEditorViewModelTests
{
    [Fact]
    public async Task LoadRefusesWhenAnotherArchitectIsAssigned()
    {
        var client = new StubClient { Current = System(architect: "Other Cmdr", isOpen: false) };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        Assert.False(editor.IsLoaded);
        Assert.False(editor.CanEdit);
        Assert.Empty(editor.Sites);
        Assert.Equal(1, client.SystemReadCount);
        Assert.Equal(0, client.BodyImportCount);
        Assert.Equal(0, client.UpdateCount);
        Assert.Contains("not the architect", editor.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Other Cmdr", editor.StatusMessage);
    }

    [Fact]
    public async Task LoadRefusesAssignedArchitectEvenWhenTheSystemIsOpen()
    {
        var client = new StubClient { Current = PlannedSystem(architect: "Other Cmdr", isOpen: true) };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        Assert.False(editor.IsLoaded);
        Assert.False(editor.CanEdit);
        Assert.Empty(editor.Sites);
        Assert.Equal(0, client.UpdateCount);
        Assert.Contains("not the architect", editor.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnassignedArchitectCanLoadAndSeeEveryPlannedSite()
    {
        var client = new StubClient { Current = PlannedSystem(architect: null) };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        Assert.True(editor.IsLoaded);
        Assert.True(editor.CanEdit);
        Assert.Equal(["complete", "orbital-plan", "surface-plan"], editor.Sites.Select(row => row.Id));
        Assert.False(editor.HasLocalChanges);
        Assert.Contains("Loaded", editor.StatusMessage);
    }

    [Fact]
    public async Task ArchitectSeesEveryPlannedSiteWhenLoaded()
    {
        var client = new StubClient { Current = PlannedSystem() };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        Assert.True(editor.CanEdit);
        Assert.Equal(["complete", "orbital-plan", "surface-plan"], editor.Sites.Select(row => row.Id));
        Assert.False(editor.HasLocalChanges);
    }

    [Fact]
    public async Task NexusMemberCanManageEverySiteInTheLinkedSystem()
    {
        var client = new StubClient { Current = PlannedSystem("Other Cmdr"), Nexuses = [Nexus(42, " TEST cmdr ")] };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        Assert.Equal("Nexus member", editor.AccessSummary);
        Assert.True(editor.ShowOpenSystemDisclosure);
        Assert.Equal(["complete", "orbital-plan", "surface-plan"], editor.Sites.Select(row => row.Id));
        editor.NewSiteName = "New Port";
        Assert.True(editor.AddSiteCommand.CanExecute(null));
        editor.SiteRemovalConfirmationRequested += _ => Task.FromResult(true);
        editor.Sites[2].IsSelectedForRemoval = true;
        await editor.RemoveSelectedSitesAsync();
        await editor.ReviewAsync();
        await editor.ConfirmPublishAsync();
        Assert.Equal(["surface-plan"], client.LastUpdate!.DeletedSiteIds);
    }

    [Fact]
    public async Task NexusMembershipAndSystemMustMatchOnTheSameNexus()
    {
        var client = new StubClient
        {
            Current = PlannedSystem("Other Cmdr"),
            Nexuses = [Nexus(42, "Other Cmdr"), Nexus(84, "Test Cmdr")],
        };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        Assert.False(editor.IsLoaded);
        Assert.False(editor.CanEdit);
        Assert.Empty(editor.Sites);
    }

    [Theory]
    [InlineData(ColonizationSystemSiteStatus.Plan)]
    [InlineData(ColonizationSystemSiteStatus.Build)]
    public async Task ProjectMemberCanMoveOnlyTheLinkedSiteFromOrbitToSurface(ColonizationSystemSiteStatus status)
    {
        StubClient client = ProjectClient(status);
        using var editor = new ColonizationSystemEditorViewModel(client, TinyCatalog());
        editor.UpdateContext(Context());
        await editor.LoadAsync();

        ColonizationSystemSiteRowViewModel row = Assert.Single(editor.Sites);
        Assert.Equal("orbital-plan", row.Id);
        row.BodyNumber = 2;
        row.SelectedBuildType = Assert.Single(row.AllowedBuildTypes, choice => choice.Value == "hestia");
        await editor.ReviewAsync();
        await editor.ConfirmPublishAsync();

        Assert.NotNull(client.LastUpdate);
        ColonizationSystemSite update = Assert.Single(client.LastUpdate.UpdatedSites);
        Assert.Equal("orbital-plan", update.Id);
        Assert.Equal("port", update.BuildId);
        Assert.Equal(2, update.BodyNumber);
        Assert.Equal("hestia", update.BuildType);
        Assert.Equal(status, update.Status);
        Assert.Empty(client.LastUpdate.DeletedSiteIds);
    }

    [Fact]
    public async Task ProjectMemberCannotAddRemoveOrDemolishSites()
    {
        StubClient client = ProjectClient();
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.NewSiteName = "New Port";
        ColonizationSystemSiteRowViewModel row = Assert.Single(editor.Sites);
        editor.SelectedSite = row;

        Assert.False(editor.AddSiteCommand.CanExecute(null));
        Assert.False(editor.RemoveSiteCommand.CanExecute(null));
        Assert.False(editor.CanSelectSitesForRemoval);
        Assert.False(row.CanSelectForRemoval);
        row.IsSelectedForRemoval = true;
        Assert.False(row.IsSelectedForRemoval);
        editor.AreAllSitesSelectedForRemoval = true;
        Assert.Equal(false, editor.AreAllSitesSelectedForRemoval);
        Assert.DoesNotContain(ColonizationSystemSiteStatus.Demolish, row.AllowedStatuses);
        editor.AddSite();
        await editor.RemoveSelectedSitesAsync();
        Assert.False(editor.HasLocalChanges);
        Assert.Single(editor.Sites).Status = ColonizationSystemSiteStatus.Demolish;
        await editor.ReviewAsync();
        Assert.False(editor.IsPublishConfirmationPending);
        await editor.ConfirmPublishAsync();
        Assert.Equal(0, client.UpdateCount);
    }

    [Theory]
    [InlineData("port", 42, true, "Test Cmdr")]
    [InlineData("port", 42, false, "Other Cmdr")]
    [InlineData("port", 84, false, "Test Cmdr")]
    [InlineData("different", 42, false, "Test Cmdr")]
    public async Task ProjectMustBeActiveAndLinkedToThisSiteSystemAndCommander(
        string id,
        long address,
        bool complete,
        string commander
    )
    {
        StubClient client = ProjectClient();
        client.Projects["port"] = new()
        {
            BuildId = id,
            SystemAddress = address,
            IsComplete = complete,
            Commanders = new() { [commander] = [] },
        };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        Assert.False(editor.IsLoaded);
        Assert.Empty(editor.Sites);
    }

    [Fact]
    public async Task ProjectMemberKeepsAutomaticDockingAndIndependentRavenChangesOnAnotherSite()
    {
        StubClient client = ProjectClient();
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        const string json = """{"event":"Docked","SystemAddress":42,"StationName":"Surface Plan","MarketID":500}""";
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? docked, out string? error), error);

        editor.ApplyJournalEvents([docked!]);
        Assert.Equal("orbital-plan", Assert.Single(editor.Sites).Id);
        await editor.ReviewAsync();
        Assert.True(editor.IsPublishConfirmationPending);
        client.Current.Sites[2] = client.Current.Sites[2] with { Name = "Renamed Settlement", BuildId = "new-project" };
        await editor.ConfirmPublishAsync();

        Assert.NotNull(client.LastUpdate);
        ColonizationSystemSite update = Assert.Single(client.LastUpdate.UpdatedSites);
        Assert.Equal("surface-plan", update.Id);
        Assert.Equal("Renamed Settlement", update.Name);
        Assert.Equal("new-project", update.BuildId);
        Assert.Equal(500, update.MarketId);
        Assert.Equal(ColonizationSystemSiteStatus.Complete, update.Status);
        Assert.Empty(client.LastUpdate.DeletedSiteIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingOneProjectAfterReviewBlocksItsPublishEvenWithAnotherMembership(bool conflict)
    {
        StubClient client = ProjectClient();
        client.Projects["settlement"] = client.Projects["port"] with { BuildId = "settlement" };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        Assert.Equal(["orbital-plan", "surface-plan"], editor.Sites.Select(row => row.Id));
        editor.Sites[0].Name = "Edited";
        await editor.ReviewAsync();
        Assert.True(editor.IsPublishConfirmationPending);

        client.Projects.Remove("port");
        if (conflict)
        {
            client.Current.Sites[1] = client.Current.Sites[1] with { Name = "Changed remotely" };
        }
        await editor.ConfirmPublishAsync();

        Assert.Equal(0, client.UpdateCount);
        Assert.False(editor.CanEdit);
        Assert.False(editor.IsPublishConfirmationPending);
    }

    [Fact]
    public async Task ReloadWithOnlyProjectAccessTurnsOffOptionalSiteCapture()
    {
        StubClient client = ProjectClient();
        ColonizationSystemRecord shared = client.Current;
        client.Current = shared with { Architect = "Test Cmdr" };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.CaptureUnknownSurfaceSites = true;

        client.Current = shared;
        await editor.LoadAsync();

        Assert.True(editor.CanEdit);
        Assert.False(editor.CanManageSystem);
        Assert.False(editor.CaptureUnknownSurfaceSites);
    }

    [Fact]
    public async Task PublishCannotKeepFullAccessAfterAnotherCommanderClaimsTheSystem()
    {
        var client = new StubClient { Current = System(architect: null) };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[0].BodyNumber = 2;
        await editor.ReviewAsync();

        client.PendingUpdate = Task.FromResult(
            System("Other Cmdr") with
            {
                Sites = [Site("site-1", "Orbital One", 2)],
            }
        );
        await editor.ConfirmPublishAsync();

        Assert.Equal(1, client.UpdateCount);
        Assert.False(editor.CanEdit);
        Assert.Empty(editor.Sites);
    }

    [Fact]
    public async Task BodyImportCannotKeepFullAccessAfterTheArchitectChanges()
    {
        var client = new StubClient
        {
            Current = System() with { Bodies = null },
            PendingImport = Task.FromResult(System("Other Cmdr")),
        };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.RequestBodyImport();

        await editor.ConfirmBodyImportAsync();

        Assert.Equal(1, client.BodyImportCount);
        Assert.False(editor.CanEdit);
        Assert.Empty(editor.Sites);
    }

    private static ColonizationNexus Nexus(long address, string commander) =>
        new()
        {
            Id = address.ToString(CultureInfo.InvariantCulture),
            Commanders = [commander],
            Systems = [new() { SystemAddress = address }],
        };

    private static StubClient ProjectClient(ColonizationSystemSiteStatus status = ColonizationSystemSiteStatus.Plan)
    {
        var client = new StubClient { Current = PlannedSystem("Other Cmdr"), Nexuses = [Nexus(42, "Other Cmdr")] };
        client.Current.Sites[0] = client.Current.Sites[0] with { BuildId = "port" };
        client.Current.Sites[1] = client.Current.Sites[1] with { BuildId = "port", Status = status };
        client.Current.Sites[2] = client.Current.Sites[2] with { BuildId = "settlement" };
        client.Projects["port"] = new()
        {
            SystemAddress = 42,
            BuildId = "port",
            Commanders = new() { [" TEST cmdr "] = [] },
        };
        return client;
    }

    [Fact]
    public async Task MissingBodiesRequireExplicitConfirmationBeforeImport()
    {
        var client = new StubClient { Current = System() with { Bodies = null } };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();

        Assert.True(editor.NeedsBodyImport);
        Assert.Equal(0, client.BodyImportCount);

        editor.RequestBodyImport();
        Assert.True(editor.IsBodyImportConfirmationPending);
        Assert.Equal(0, client.BodyImportCount);

        await editor.ConfirmBodyImportAsync();

        Assert.Equal(1, client.BodyImportCount);
        Assert.False(editor.IsBodyImportConfirmationPending);
        Assert.False(editor.NeedsBodyImport);
        Assert.Equal(0, client.UpdateCount);
    }

    [Fact]
    public async Task ReviewIsReadOnlyAndConfirmationPublishesExactPlan()
    {
        var client = new StubClient { Current = System() };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[0].BodyNumber = 2;

        await editor.ReviewAsync();

        Assert.True(editor.IsPublishConfirmationPending);
        Assert.Equal(2, client.SystemReadCount);
        Assert.Equal(0, client.UpdateCount);

        await editor.ConfirmPublishAsync();

        Assert.Equal(1, client.UpdateCount);
        Assert.Equal("secret", client.LastApiKey);
        ColonizationSystemSite update = Assert.Single(client.LastUpdate!.UpdatedSites);
        Assert.Equal("site-1", update.Id);
        Assert.Equal(2, update.BodyNumber);
        Assert.Empty(client.LastUpdate.DeletedSiteIds);
        Assert.False(editor.HasLocalChanges);
    }

    [Fact]
    public void MarketIdTextAcceptsDigitsAndClearsInvalidOrEmptyInput()
    {
        ColonizationSystemSiteRowViewModel row = new(Site("site-1", "Orbital One", 1) with { MarketId = 42 });

        Assert.Equal("42", row.MarketIdText);
        Assert.False(row.HasMarketIdWarning);

        row.MarketIdText = "4310842115";
        Assert.Equal(4_310_842_115, row.MarketId);
        Assert.False(row.HasMarketIdWarning);

        row.MarketIdText = "12a3";
        Assert.Equal(123, row.MarketId);
        Assert.Equal("123", row.MarketIdText);
        Assert.True(row.HasMarketIdWarning);
        Assert.Contains("numbers only", row.MarketIdWarning, StringComparison.OrdinalIgnoreCase);

        row.MarketIdText = string.Empty;
        Assert.Null(row.MarketId);
        Assert.Equal(string.Empty, row.MarketIdText);
        Assert.False(row.HasMarketIdWarning);

        row.MarketIdText = "99";
        Assert.Equal(99, row.MarketId);
        Assert.False(row.HasMarketIdWarning);

        row.MarketIdText = "18446744073709551615";
        Assert.Equal(99, row.MarketId);
        Assert.True(row.HasMarketIdWarning);
        Assert.Contains("too large", row.MarketIdWarning, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("99", row.MarketIdText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NavigationBeaconCannotEnterTheEditorOrPublishedSiteChanges(bool bufferBeforeLoad)
    {
        var client = new StubClient { Current = System() };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"event":"FSSSignalDiscovered","SystemAddress":42,"SignalName":"Nav Beacon","SignalType":"NavBeacon"}""",
                out JournalEventEnvelope? beacon,
                out string? error
            ),
            error
        );
        if (bufferBeforeLoad)
        {
            editor.ApplyJournalEvents([beacon!]);
        }
        await editor.LoadAsync();
        if (!bufferBeforeLoad)
        {
            editor.ApplyJournalEvents([beacon!]);
        }
        editor.CaptureUnknownSurfaceSites = true;
        editor.UpdateStatus(
            new EliteStatus
            {
                Destination = new StatusDestination
                {
                    System = 42,
                    Body = 1,
                    Name = "Nav Beacon",
                },
            }
        );

        Assert.Equal("Orbital One", Assert.Single(editor.Sites).Name);
        Assert.False(editor.HasLocalChanges);
        editor.Sites[0].BodyNumber = 2;
        await editor.ReviewAsync();
        Assert.True(editor.CanConfirmPublish);
        await editor.ConfirmPublishAsync();

        Assert.Equal(1, client.UpdateCount);
        Assert.Equal("site-1", Assert.Single(client.LastUpdate!.UpdatedSites).Id);
        Assert.Empty(client.LastUpdate.DeletedSiteIds);
        Assert.DoesNotContain(client.Current.Sites, site => site.Name == "Nav Beacon");
    }

    [Fact]
    public void BuildTypeChoicesKeepUnknownOriginalThenCatalogTypes()
    {
        IReadOnlyList<ColonizationSiteBuildTypeChoice> catalog = ColonizationSiteBuildTypeChoice.FromCatalog(
            TinyCatalog()
        );
        ColonizationSystemSiteRowViewModel row = new(
            Site("site-1", "Orbital One", 1) with
            {
                BuildType = "outpost?",
            },
            catalog
        );

        Assert.Equal("outpost?", row.BuildType);
        Assert.Equal("Original", row.AllowedBuildTypes[0].DisplayName);
        Assert.True(row.AllowedBuildTypes[0].IsCategory);
        Assert.Equal("outpost?", row.AllowedBuildTypes[1].Value);
        Assert.Equal("outpost?", row.SelectedBuildType?.Value);
        Assert.Contains(
            row.AllowedBuildTypes,
            choice => choice.IsCategory && choice.DisplayName.StartsWith("Orbital", StringComparison.Ordinal)
        );
        Assert.Contains(
            row.AllowedBuildTypes,
            choice => string.Equals(choice.Value, "vesta", StringComparison.OrdinalIgnoreCase)
        );

        row.BuildType = "vesta";
        Assert.Equal("vesta", row.BuildType);
        Assert.Equal("outpost?", row.AllowedBuildTypes[1].Value);

        row.SelectedBuildType = row.AllowedBuildTypes[1];
        Assert.Equal("outpost?", row.BuildType);
    }

    [Fact]
    public async Task LoadedUnknownBuildTypeRemainsFirstDropdownChoice()
    {
        var client = new StubClient
        {
            Current = System() with { Sites = [Site("site-1", "Orbital One", 1) with { BuildType = "installation?" }] },
        };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        ColonizationSystemSiteRowViewModel row = Assert.Single(editor.Sites);
        Assert.Equal("installation?", row.BuildType);
        Assert.Equal("Original", row.AllowedBuildTypes[0].DisplayName);
        Assert.Equal("installation?", row.AllowedBuildTypes[1].Value);
        Assert.Contains(
            row.AllowedBuildTypes,
            choice => string.Equals(choice.Value, "vesta", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(
            row.AllowedBuildTypes.Skip(2),
            choice => string.Equals(choice.Value, "installation?", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void KnownBuildTypeStaysInCatalogOrderWithoutADuplicateOriginal()
    {
        IReadOnlyList<ColonizationSiteBuildTypeChoice> catalog = ColonizationSiteBuildTypeChoice.FromCatalog(
            TinyCatalog()
        );
        ColonizationSystemSiteRowViewModel row = new(
            Site("site-1", "Orbital One", 1) with
            {
                BuildType = "Vesta",
            },
            catalog
        );

        Assert.DoesNotContain(row.AllowedBuildTypes, choice => choice.DisplayName == "Original");
        Assert.Equal("Vesta", row.BuildType);
        Assert.Equal("vesta", row.SelectedBuildType?.Value);
        Assert.Equal("Vesta", row.SelectedBuildType?.DisplayName);
        Assert.Single(
            row.AllowedBuildTypes,
            choice => string.Equals(choice.Value, "vesta", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public void CatalogBuildTypeChoicesAreGroupedByLocationAndTier()
    {
        IReadOnlyList<ColonizationSiteBuildTypeChoice> choices = ColonizationSiteBuildTypeChoice.FromCatalog(
            TinyCatalog()
        );

        Assert.Equal("Orbital · Tier 1: Civilian Outpost", choices[0].DisplayName);
        Assert.True(choices[0].IsCategory);
        Assert.False(choices[0].IsSelectable);
        Assert.Equal("vesta", choices[1].Value);
        Assert.Equal("Vesta", choices[1].DisplayName);
        Assert.Equal("Vesta — Civilian Outpost", choices[1].SelectionLabel);
        Assert.Contains(
            choices,
            choice => choice.IsCategory && choice.DisplayName == "Orbital · Tier 2: Coriolis Starport"
        );
        Assert.Contains(
            choices,
            choice => choice.IsCategory && choice.DisplayName == "Surface · Tier 1: Civilian Settlement"
        );
        string[] headers = choices.Where(choice => choice.IsCategory).Select(choice => choice.DisplayName).ToArray();
        Assert.StartsWith("Orbital", headers[0], StringComparison.Ordinal);
        Assert.Contains(headers, header => header.StartsWith("Surface", StringComparison.Ordinal));
        Assert.True(
            Array.FindIndex(headers, header => header.StartsWith("Orbital", StringComparison.Ordinal))
                < Array.FindIndex(headers, header => header.StartsWith("Surface", StringComparison.Ordinal))
        );
    }

    [Fact]
    public void CatalogBuildTypeChoicesOfferBothTellusLayoutsAndExcludeLegacyAliases()
    {
        IReadOnlyList<ColonizationSiteBuildTypeChoice> choices = ColonizationSiteBuildTypeChoice.FromCatalog(
            ColonizationBuildCatalog.LoadEmbedded()
        );

        Assert.Equal(
            "Tellus_e — Exploration Hub",
            Assert.Single(choices, choice => choice.Value == "tellus_e").SelectionLabel
        );
        Assert.Equal(
            "Tellus_i — Industrial Hub",
            Assert.Single(choices, choice => choice.Value == "tellus_i").SelectionLabel
        );
        string[] aliases = ["tellus", "comos", "coriolis", "no truss", "orbis"];
        Assert.DoesNotContain(choices, choice => aliases.Contains(choice.Value, StringComparer.OrdinalIgnoreCase));
        Assert.All(
            choices.Where(choice => choice.IsSelectable),
            choice => Assert.Equal(choice.Value!.ToLowerInvariant(), choice.Value)
        );
    }

    [Fact]
    public async Task AddingAndEditingSitesPublishesLowercaseBuildTypesAndEmptyStringForUnsetPlan()
    {
        var client = new StubClient
        {
            Current = System() with
            {
                Sites =
                [
                    Site("site-1", "Untouched Null", 1),
                    Site("site-2", "Legacy Upper", 1) with
                    {
                        BuildType = "Soter",
                    },
                    Site("site-3", "Null Turning Plan", 1),
                    Site("site-4", "Custom Future", 1) with
                    {
                        BuildType = "FutureCustomType",
                    },
                    Site("site-5", "Provisional Upper", 1) with
                    {
                        BuildType = "Outpost?",
                    },
                    Site("site-6", "Edited Complete Null", 1) with
                    {
                        Status = ColonizationSystemSiteStatus.Complete,
                    },
                    Site("site-7", "Alias Space", 1) with
                    {
                        BuildType = "No Truss",
                    },
                    Site("site-8", "Concurrent Null", 1),
                ],
            },
        };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();

        editor.NewSiteName = "test2";
        editor.AddSite();
        ColonizationSystemSiteRowViewModel addedSoter = editor.Sites[0];
        Assert.Equal(string.Empty, addedSoter.BuildType);
        addedSoter.SelectedBuildType = Assert.Single(addedSoter.AllowedBuildTypes, choice => choice.Value == "soter");

        editor.NewSiteName = "Blank Plan";
        editor.AddSite();

        editor.Sites.Single(row => row.Id == "site-2").BodyNumber = 2;
        editor.Sites.Single(row => row.Id == "site-3").Status = ColonizationSystemSiteStatus.Plan;
        editor.Sites.Single(row => row.Id == "site-4").BodyNumber = 2;
        editor.Sites.Single(row => row.Id == "site-5").BodyNumber = 2;
        editor.Sites.Single(row => row.Id == "site-6").BodyNumber = 2;
        editor.Sites.Single(row => row.Id == "site-7").BodyNumber = 2;
        editor.Sites.Single(row => row.Id == "site-8").Name = "Concurrent Renamed";

        // Raven independently assigns a buildType to site-8 while we rename it locally.
        client.Current = client.Current with
        {
            Sites = client
                .Current.Sites.Select(site => site.Id == "site-8" ? site with { BuildType = "vesta" } : site)
                .ToList(),
        };

        await editor.ReviewAsync();
        Assert.Empty(editor.Conflicts);
        await editor.ConfirmPublishAsync();

        Assert.NotNull(client.LastUpdate);
        var byName = client.LastUpdate.UpdatedSites.ToDictionary(site => site.Name, StringComparer.Ordinal);
        Assert.DoesNotContain("Untouched Null", byName.Keys);
        Assert.Equal("soter", byName["test2"].BuildType);
        Assert.Equal(ColonizationSystemSiteStatus.Plan, byName["test2"].Status);
        Assert.Equal(string.Empty, byName["Blank Plan"].BuildType);
        Assert.Equal("soter", byName["Legacy Upper"].BuildType);
        Assert.Equal(string.Empty, byName["Null Turning Plan"].BuildType);
        Assert.Equal("FutureCustomType", byName["Custom Future"].BuildType);
        Assert.Equal("outpost?", byName["Provisional Upper"].BuildType);
        Assert.Equal(string.Empty, byName["Edited Complete Null"].BuildType);
        Assert.Equal("no_truss", byName["Alias Space"].BuildType);
        Assert.Equal("vesta", byName["Concurrent Renamed"].BuildType);
    }

    [Fact]
    public async Task RecognizedLegacyAliasDisplaysCanonicalChoiceWithoutOriginalOrDirtyingUntouchedRow()
    {
        var site = new ColonizationSystemSite
        {
            Id = "orbis-legacy",
            Name = "Legacy Orbis",
            BodyNumber = 1,
            BuildType = "orbis",
            Status = ColonizationSystemSiteStatus.Plan,
        };
        var client = new StubClient { Current = System() with { Sites = [site] } };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        ColonizationSystemSiteRowViewModel row = Assert.Single(editor.Sites);
        Assert.DoesNotContain(row.AllowedBuildTypes, choice => choice.DisplayName == "Original");
        Assert.DoesNotContain(
            row.AllowedBuildTypes,
            choice => string.Equals(choice.Value, "orbis", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal("apollo", row.SelectedBuildType?.Value);
        Assert.Equal("Apollo — Orbis Starport", row.SelectedBuildType?.SelectionLabel);
        Assert.False(editor.HasLocalChanges);
        Assert.Equal("orbis", row.ToSite().BuildType);

        // Re-binding the already-displayed canonical option must not dirty an untouched alias row.
        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "apollo");
        Assert.False(editor.HasLocalChanges);
        Assert.Equal("orbis", row.ToSite().BuildType);

        // Explicitly changing the type writes canonical layout values and prevents reselecting the alias.
        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "artemis");
        Assert.True(editor.HasLocalChanges);
        Assert.Equal("artemis", row.ToSite().BuildType);

        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "apollo");
        Assert.Equal("apollo", row.ToSite().BuildType);
    }

    [Fact]
    public async Task ProvisionalJournalGuessStaysInOriginalAndCanBeConfirmedAsCanonicalLayout()
    {
        var site = new ColonizationSystemSite
        {
            Id = "orbis-guess",
            Name = "Guessed Orbis",
            BodyNumber = 1,
            BuildType = "orbis?",
            Status = ColonizationSystemSiteStatus.Plan,
        };
        var client = new StubClient { Current = System() with { Sites = [site] } };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        await editor.LoadAsync();

        ColonizationSystemSiteRowViewModel row = Assert.Single(editor.Sites);
        Assert.Equal("Original", row.AllowedBuildTypes[0].DisplayName);
        Assert.Equal("orbis?", row.AllowedBuildTypes[1].Value);
        Assert.Equal("orbis?", row.SelectedBuildType?.Value);
        Assert.False(editor.HasLocalChanges);

        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "apollo");
        Assert.True(editor.HasLocalChanges);
        Assert.Equal("apollo", row.ToSite().BuildType);
    }

    [Fact]
    public async Task ConcurrentSameFieldChangeBlocksPublish()
    {
        ColonizationSystemRecord original = System();
        var client = new StubClient { Current = original };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[0].BodyNumber = 2;
        client.Current = original with { Sites = [original.Sites[0] with { BodyNumber = 3 }] };

        await editor.ReviewAsync();
        await editor.ConfirmPublishAsync();

        Assert.True(editor.HasConflicts);
        Assert.False(editor.IsPublishConfirmationPending);
        Assert.Equal(0, client.UpdateCount);
        Assert.Equal("bodyNum", Assert.Single(editor.Conflicts).Field);
    }

    [Fact]
    public async Task MissingApiKeyCannotPublishReviewedChanges()
    {
        var client = new StubClient { Current = System() };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context() with { RavenApiKey = null });
        await editor.LoadAsync();
        editor.Sites[0].BodyNumber = 2;

        await editor.ReviewAsync();
        await editor.ConfirmPublishAsync();

        Assert.True(editor.IsPublishConfirmationPending);
        Assert.False(editor.CanConfirmPublish);
        Assert.Equal(0, client.UpdateCount);
    }

    [Fact]
    public async Task RemoteOnlySiteAndExtensionDataSurviveLocalPublish()
    {
        ColonizationSystemRecord original = System();
        var client = new StubClient { Current = original };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[0].BuildType = "vesta";
        client.Current = original with
        {
            Sites =
            [
                original.Sites[0] with
                {
                    ExtensionData = new Dictionary<string, global::System.Text.Json.JsonElement>
                    {
                        ["future"] = global::System.Text.Json.JsonSerializer.SerializeToElement(7),
                    },
                },
                Site("remote", "Remote only", 2),
            ],
        };

        await editor.ReviewAsync();
        await editor.ConfirmPublishAsync();

        ColonizationSystemSite published = Assert.Single(client.LastUpdate!.UpdatedSites);
        Assert.Equal(7, published.ExtensionData["future"].GetInt32());
        Assert.DoesNotContain("remote", client.LastUpdate.DeletedSiteIds);
    }

    [Fact]
    public async Task StableLocalDeletionPublishesOnlyPersistedSiteId()
    {
        var client = new StubClient { Current = System() };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.SiteRemovalConfirmationRequested += _ => Task.FromResult(true);
        editor.SelectedSite = editor.Sites[0];
        editor.Sites[0].IsSelectedForRemoval = true;
        await editor.RemoveSelectedSitesAsync();

        await editor.ReviewAsync();

        Assert.True(editor.IsPublishConfirmationPending);
        Assert.Null(client.LastUpdate);

        await editor.ConfirmPublishAsync();

        Assert.Equal(["site-1"], client.LastUpdate!.DeletedSiteIds);
        Assert.Empty(client.LastUpdate.UpdatedSites);
    }

    [Fact]
    public async Task CheckboxSelectionSupportsMultipleRemovalsConfirmationCancellationAndJournalPreservation()
    {
        var client = new StubClient { Current = PlannedSystem() };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();

        Assert.True(editor.CanSelectSitesForRemoval);
        Assert.False(editor.CanRemoveSelectedSites);
        Assert.Equal(false, editor.AreAllSitesSelectedForRemoval);

        editor.Sites[1].IsSelectedForRemoval = true;
        Assert.False(editor.HasLocalChanges);
        Assert.True(editor.CanRemoveSelectedSites);
        Assert.Null(editor.AreAllSitesSelectedForRemoval);

        // Live journal enrichment preserves checked rows.
        const string dockedJson =
            """{"event":"Docked","SystemAddress":42,"StationName":"Done","MarketID":500,"StationType":"Outpost","LandingPads":{"Small":4,"Medium":1,"Large":0}}""";
        Assert.True(
            JournalEventEnvelope.TryParse(dockedJson, out JournalEventEnvelope? docked, out string? error),
            error
        );
        editor.ApplyJournalEvents([docked!]);
        Assert.True(editor.Sites.Single(row => row.Id == "orbital-plan").IsSelectedForRemoval);

        // Select-all toggles every row on and off.
        editor.AreAllSitesSelectedForRemoval = true;
        Assert.Equal(true, editor.AreAllSitesSelectedForRemoval);
        Assert.All(editor.Sites, row => Assert.True(row.IsSelectedForRemoval));
        editor.AreAllSitesSelectedForRemoval = false;
        Assert.Equal(false, editor.AreAllSitesSelectedForRemoval);
        Assert.False(editor.CanRemoveSelectedSites);

        // No confirmation handler fails closed.
        editor.Sites[1].IsSelectedForRemoval = true;
        editor.Sites[2].IsSelectedForRemoval = true;
        await editor.RemoveSelectedSitesAsync();
        Assert.Equal(3, editor.Sites.Count);
        Assert.Equal("Site removal cancelled.", editor.StatusMessage);

        // Declining the confirmation dialog keeps every site intact.
        RavenSiteRemovalConfirmation? seen = null;
        bool approve = false;
        editor.SiteRemovalConfirmationRequested += confirmation =>
        {
            seen = confirmation;
            return Task.FromResult(approve);
        };
        await editor.RemoveSelectedSitesAsync();
        Assert.NotNull(seen);
        Assert.Equal("Test System", seen.SystemName);
        Assert.Equal(42, seen.SystemAddress);
        Assert.Equal(2, seen.SiteDescriptions.Count);
        Assert.Contains("Orbital Plan", seen.SiteDescriptions[0]);
        Assert.Contains("Surface Plan", seen.SiteDescriptions[1]);
        Assert.Equal(3, editor.Sites.Count);
        Assert.Equal("Site removal cancelled.", editor.StatusMessage);

        // Confirming removes all checked sites together and publishes their deletions.
        approve = true;
        await editor.RemoveSelectedSitesAsync();
        Assert.Equal("complete", Assert.Single(editor.Sites).Id);
        Assert.Equal(false, editor.AreAllSitesSelectedForRemoval);
        Assert.Contains("Removed 2 sites locally.", editor.StatusMessage);

        await editor.ReviewAsync();
        await editor.ConfirmPublishAsync();
        Assert.Equal(["orbital-plan", "surface-plan"], client.LastUpdate!.DeletedSiteIds);
    }

    [Fact]
    public async Task StaleRemovalConfirmationAfterReloadDoesNotDeleteReloadedSites()
    {
        var client = new StubClient { Current = PlannedSystem() };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[1].IsSelectedForRemoval = true;

        var decision = new TaskCompletionSource<bool>();
        editor.SiteRemovalConfirmationRequested += _ => decision.Task;
        Task pending = editor.RemoveSelectedSitesAsync();

        await editor.LoadAsync();
        decision.SetResult(true);
        await pending;

        Assert.Equal(3, editor.Sites.Count);
        Assert.False(editor.HasLocalChanges);
    }

    [Fact]
    public async Task OpenSystemDisclosureReflectsOwnershipSecurityAndUnauthorizedRejection()
    {
        var client = new StubClient { Current = PlannedSystem("Test Cmdr", isOpen: false) };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());

        // Architect never sees the disclosure even when secured.
        await editor.LoadAsync();
        Assert.False(editor.ShowOpenSystemDisclosure);

        // Unassigned system never sees the disclosure.
        client.Current = PlannedSystem(architect: null, isOpen: false);
        await editor.LoadAsync();
        Assert.False(editor.ShowOpenSystemDisclosure);

        // Nexus member on an open system sees no disclosure.
        var nexusClient = new StubClient
        {
            Current = PlannedSystem("Other Cmdr", isOpen: true),
            Nexuses = [Nexus(42, "Test Cmdr")],
        };
        using ColonizationSystemEditorViewModel nexusEditor = Create(nexusClient);
        nexusEditor.UpdateContext(Context());
        await nexusEditor.LoadAsync();
        Assert.False(nexusEditor.ShowOpenSystemDisclosure);

        // Nexus member on a secured system sees the disclosure, which updates live on review and 401 publish.
        nexusClient.Current = PlannedSystem("Other Cmdr", isOpen: false);
        await nexusEditor.LoadAsync();
        Assert.True(nexusEditor.ShowOpenSystemDisclosure);

        nexusEditor.Sites[0].BodyNumber = 2;
        nexusClient.Current = nexusClient.Current with { IsOpen = true };
        await nexusEditor.ReviewAsync();
        Assert.False(nexusEditor.ShowOpenSystemDisclosure);

        nexusClient.PendingUpdate = Task.FromException<ColonizationSystemRecord>(
            new RavenColonialServiceException(
                global::System.Net.HttpStatusCode.Unauthorized,
                "update colonisation system sites",
                "Edit permission is denied."
            )
        );
        await nexusEditor.ConfirmPublishAsync();
        Assert.True(nexusEditor.ShowOpenSystemDisclosure);
        Assert.Contains("change security to Open", nexusEditor.StatusMessage);

        // 403 Forbidden on site PUT also triggers the secured-system disclosure and tailored message.
        nexusClient.Current = nexusClient.Current with
        {
            IsOpen = true,
        };
        await nexusEditor.ReviewAsync();
        Assert.False(nexusEditor.ShowOpenSystemDisclosure);
        nexusClient.PendingUpdate = Task.FromException<ColonizationSystemRecord>(
            new RavenColonialServiceException(
                global::System.Net.HttpStatusCode.Forbidden,
                "update colonisation system sites",
                "Forbidden."
            )
        );
        await nexusEditor.ConfirmPublishAsync();
        Assert.True(nexusEditor.ShowOpenSystemDisclosure);
        Assert.Contains("change security to Open", nexusEditor.StatusMessage);

        // A 401/403 during preflight read does not misreport an open system as secured.
        nexusClient.PendingUpdate = null;
        nexusClient.Current = nexusClient.Current with { IsOpen = true };
        await nexusEditor.ReviewAsync();
        Assert.False(nexusEditor.ShowOpenSystemDisclosure);
        nexusClient.PendingRead = Task.FromException<ColonizationSystemRecord>(
            new RavenColonialServiceException(
                global::System.Net.HttpStatusCode.Unauthorized,
                "load colonisation system",
                "Read unauthorized."
            )
        );
        await nexusEditor.ConfirmPublishAsync();
        Assert.False(nexusEditor.ShowOpenSystemDisclosure);
        Assert.DoesNotContain("change security to Open", nexusEditor.StatusMessage);
        nexusClient.PendingRead = null;

        // If an unassigned secured system is claimed by another architect before review, the disclosure appears.
        nexusClient.Current = PlannedSystem(architect: null, isOpen: false);
        await nexusEditor.LoadAsync();
        Assert.False(nexusEditor.ShowOpenSystemDisclosure);
        nexusEditor.Sites[0].BodyNumber = 2;
        nexusClient.Current = PlannedSystem("Other Cmdr", isOpen: false);
        await nexusEditor.ReviewAsync();
        Assert.Equal("Other Cmdr", nexusEditor.Architect);
        Assert.True(nexusEditor.ShowOpenSystemDisclosure);

        // Project member on a secured system also sees the disclosure.
        StubClient projectClient = ProjectClient();
        using ColonizationSystemEditorViewModel projectEditor = Create(projectClient);
        projectEditor.UpdateContext(Context());
        await projectEditor.LoadAsync();
        Assert.True(projectEditor.ShowOpenSystemDisclosure);
    }

    [Fact]
    public async Task BodyImportCannotDiscardUnsavedLocalEdits()
    {
        var client = new StubClient { Current = System() with { Bodies = null } };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[0].BuildType = "vesta";

        editor.RequestBodyImport();
        await editor.ConfirmBodyImportAsync();

        Assert.False(editor.IsBodyImportConfirmationPending);
        Assert.Equal(0, client.BodyImportCount);
        Assert.Equal("vesta", editor.Sites[0].BuildType);
    }

    private static ColonizationSystemEditorViewModel Create(StubClient client)
    {
        return new ColonizationSystemEditorViewModel(client, ColonizationBuildCatalog.LoadEmbedded());
    }

    private static ColonizationBuildCatalog TinyCatalog()
    {
        return new ColonizationBuildCatalog([
            new ColonizationBuildCost(
                "vesta",
                "Civilian Outpost",
                1,
                ColonizationBuildLocation.Orbital,
                "Civilian Outpost",
                ["Vesta"],
                new Dictionary<string, int> { ["steel"] = 1 }
            ),
            new ColonizationBuildCost(
                "no_truss",
                "Coriolis",
                2,
                ColonizationBuildLocation.Orbital,
                "Coriolis Starport",
                ["no_truss", "dual_truss"],
                new Dictionary<string, int> { ["steel"] = 1 }
            ),
            new ColonizationBuildCost(
                "hestia",
                "Outpost",
                1,
                ColonizationBuildLocation.Surface,
                "Civilian Settlement",
                ["Hestia"],
                new Dictionary<string, int> { ["steel"] = 1 }
            ),
        ]);
    }

    private static ColonizationSystemEditorContext Context()
    {
        return new ColonizationSystemEditorContext(true, "Test Cmdr", "Test System", 42, "secret");
    }

    private static ColonizationSystemRecord PlannedSystem(string? architect = "Test Cmdr", bool isOpen = false)
    {
        return System(architect, isOpen) with
        {
            Sites =
            [
                Site("complete", "Done", 1),
                Site("orbital-plan", "Orbital Plan", 1) with
                {
                    Status = ColonizationSystemSiteStatus.Plan,
                    BuildType = "vesta",
                },
                Site("surface-plan", "Surface Plan", 2) with
                {
                    Status = ColonizationSystemSiteStatus.Plan,
                    BuildType = "hestia",
                },
            ],
        };
    }

    private static ColonizationSystemRecord System(string? architect = "Test Cmdr", bool isOpen = false)
    {
        return new ColonizationSystemRecord
        {
            SystemAddress = 42,
            Name = "Test System",
            Architect = architect,
            IsOpen = isOpen,
            Revision = 1,
            Sites = [Site("site-1", "Orbital One", 1)],
            Bodies =
            [
                new ColonizationSystemBody
                {
                    Number = 1,
                    Name = "Test System A 1",
                    Type = "Planet",
                },
                new ColonizationSystemBody
                {
                    Number = 2,
                    Name = "Test System A 2",
                    Type = "Planet",
                },
            ],
        };
    }

    private static ColonizationSystemSite Site(string id, string name, int body)
    {
        return new ColonizationSystemSite
        {
            Id = id,
            Name = name,
            BodyNumber = body,
            Status = ColonizationSystemSiteStatus.Complete,
        };
    }

    private sealed class StubClient
        : IRavenColonialClient,
            IRavenColonialArchitectSystemReader,
            IRavenColonialNexusReader
    {
        public IReadOnlyList<ColonizationNexus> Nexuses { get; init; } = [];
        public Dictionary<string, ColonizationProject> Projects { get; } = [];

        public Task<IReadOnlyList<ColonizationNexusSummary>> GetCommanderNexusesAsync(
            string commander,
            string apiKey,
            CancellationToken cancellationToken = default
        ) =>
            Task.FromResult<IReadOnlyList<ColonizationNexusSummary>>(
                Nexuses.Select(nexus => new ColonizationNexusSummary { Id = nexus.Id }).ToArray()
            );

        public Task<ColonizationNexus?> GetNexusAsync(
            string id,
            string commander,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(Nexuses.SingleOrDefault(nexus => nexus.Id == id));

        public IReadOnlyList<ColonizationArchitectSystem> CatalogSystems { get; set; } = [];

        public Func<Task<IReadOnlyList<ColonizationArchitectSystem>>>? CatalogRead { get; set; }

        public int CatalogReadCount { get; private set; }

        public CancellationToken CatalogToken { get; private set; }

        public List<string> SystemIdentifiers { get; } = [];

        public Task<IReadOnlyList<ColonizationArchitectSystem>> GetArchitectSystemsAsync(
            string commander,
            CancellationToken cancellationToken = default
        )
        {
            CatalogReadCount++;
            CatalogToken = cancellationToken;
            return CatalogRead?.Invoke() ?? Task.FromResult(CatalogSystems);
        }

        public ColonizationSystemRecord Current { get; set; } = System();

        /// <summary>Delays system loading so tests can invalidate the original editor context before completion.</summary>
        public Task<ColonizationSystemRecord>? PendingRead { get; set; }

        /// <summary>Delays body import so tests can check that late results cannot mutate a replacement workspace.</summary>
        public Task<ColonizationSystemRecord>? PendingImport { get; set; }

        /// <summary>Delays publication so tests can verify stale results do not overwrite the active system.</summary>
        public Task<ColonizationSystemRecord>? PendingUpdate { get; set; }

        public int SystemReadCount { get; private set; }

        public int BodyImportCount { get; private set; }

        public int UpdateCount { get; private set; }

        public ColonizationSystemSiteUpdate? LastUpdate { get; private set; }

        public string? LastApiKey { get; private set; }

        /// <summary>Returns a controlled system response so tests can reproduce late editor results.</summary>
        public Task<ColonizationSystemRecord> GetSystemAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        )
        {
            SystemReadCount++;
            SystemIdentifiers.Add(systemNameOrAddress);
            return PendingRead ?? Task.FromResult(Current);
        }

        /// <summary>Holds body import responses so tests can invalidate the initiating system context.</summary>
        public Task<ColonizationSystemRecord> ImportSystemBodiesAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        )
        {
            BodyImportCount++;
            if (PendingImport is not null)
            {
                return PendingImport;
            }
            Current = Current with { Bodies = System().Bodies, Revision = Current.Revision + 1 };
            return Task.FromResult(Current);
        }

        /// <summary>Records site publications and optionally holds their completion across editor context changes.</summary>
        public Task<ColonizationSystemRecord> UpdateSystemSitesAsync(
            string systemNameOrAddress,
            ColonizationSystemSiteUpdate update,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            UpdateCount++;
            LastUpdate = update;
            LastApiKey = apiKey;
            if (PendingUpdate is not null)
            {
                return PendingUpdate;
            }
            var deleted = update.DeletedSiteIds.ToHashSet(StringComparer.Ordinal);
            var sites = Current
                .Sites.Where(site => !deleted.Contains(site.Id))
                .ToDictionary(site => site.Id, StringComparer.Ordinal);
            foreach (ColonizationSystemSite site in update.UpdatedSites)
            {
                sites[site.Id] = site;
            }

            Current = Current with { Revision = Current.Revision + 1, Sites = sites.Values.ToList() };
            return Task.FromResult(Current);
        }

        public Task PatchSystemSiteAsync(
            string systemNameOrAddress,
            string siteId,
            ColonizationSystemSitePatch patch,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationCommanderProjects> GetCommanderProjectsAsync(
            string commanderName,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<string?> GetCommanderByApiKeyAsync(string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SaveHiddenProjectIdsAsync(
            string commanderName,
            IEnumerable<string> hiddenProjectIds,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationProject?> GetProjectAsync(
            string buildId,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(Projects.GetValueOrDefault(buildId));

        public Task<ColonizationProject?> GetProjectAsync(
            long systemAddress,
            long marketId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationProject> UpdateProjectAsync(
            ColonizationProjectUpdate update,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task MarkProjectCompleteAsync(
            string buildId,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task ContributeToProjectAsync(
            string buildId,
            string commanderName,
            IReadOnlyDictionary<string, int> contributions,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task SetPrimaryProjectAsync(
            string commanderName,
            string? buildId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task LinkCommanderAsync(
            string buildId,
            string commanderName,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task UnlinkCommanderAsync(
            string buildId,
            string commanderName,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<ColonizationSystemSite>> GetSystemSitesAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<string?> GetSystemArchitectAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationProject?> CreateProjectAsync(
            ColonizationProjectCreate project,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationFleetCarrier?> GetFleetCarrierAsync(
            long marketId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationFleetCarrier> PublishFleetCarrierAsync(
            ColonizationFleetCarrierRegistration carrier,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, int>> ReplaceFleetCarrierCargoAsync(
            long marketId,
            IReadOnlyDictionary<string, int> cargo,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, int>> AdjustFleetCarrierCargoAsync(
            long marketId,
            IReadOnlyDictionary<string, int> cargoChanges,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task PublishCurrentShipAsync(
            ColonizationCurrentShip ship,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("Renamed Site ", null)]
    [InlineData("Renamed Site", "")]
    public async Task NormalizedFieldsDoNotPreventReviewOrPublication(string name, string? buildId)
    {
        ColonizationSystemRecord original = System();
        var client = new StubClient
        {
            Current = original with { Sites = [original.Sites[0] with { BuildId = buildId }] },
        };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[0].Name = name;

        await editor.ReviewAsync();

        Assert.True(editor.IsPublishConfirmationPending);
        await editor.ConfirmPublishAsync();
        Assert.Equal(1, client.UpdateCount);
        ColonizationSystemSite published = Assert.Single(client.LastUpdate!.UpdatedSites);
        Assert.Equal("Renamed Site", published.Name);
        Assert.Null(published.BuildId);
        Assert.False(editor.HasLocalChanges);
    }

    [Fact]
    public async Task AlreadyAppliedReviewRetainsEditsMadeDuringTheRequest()
    {
        var client = new StubClient { Current = System() };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        editor.Sites[0].Name = "Accepted Rename";
        client.Current = client.Current with
        {
            Revision = 2,
            Sites = [client.Current.Sites[0] with { Name = "Accepted Rename" }],
        };
        var response = new TaskCompletionSource<ColonizationSystemRecord>();
        client.PendingRead = response.Task;
        Task review = editor.ReviewAsync();
        editor.Sites[0].BodyNumber = 2;
        response.SetResult(client.Current);
        await review.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, editor.Sites[0].BodyNumber);
        Assert.Equal("Accepted Rename", editor.Sites[0].Name);
        Assert.True(editor.HasLocalChanges);
        Assert.False(editor.IsPublishConfirmationPending);
    }

    [Fact]
    public async Task AlreadyAppliedReviewDoesNotReplayHistoricalDocking()
    {
        var client = new StubClient { Current = System() };
        ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.LoadAsync();
        const string json = """
            {"timestamp":"2026-10-18T05:00:00Z","event":"Docked","SystemAddress":42,"StarSystem":"Test System","StationName":"Orbital One","MarketID":500,"StationType":"Coriolis","BodyID":1}
            """;
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? docked, out string? error), error);
        editor.ApplyJournalEvents([docked!]);
        editor.Sites[0].Status = ColonizationSystemSiteStatus.Demolish;
        client.Current = editor.PlanningSnapshot! with { Revision = 2 };
        await editor.ReviewAsync();
        Assert.Equal(ColonizationSystemSiteStatus.Demolish, editor.Sites[0].Status);
        Assert.False(editor.HasLocalChanges);
        Assert.Equal(2, editor.PlanningSnapshot.Revision);
        Assert.False(editor.IsPublishConfirmationPending);
    }

    [Fact]
    public async Task FinishingAnObsoleteCatalogRequestDoesNotRemoveTheNewRequestsCancellation()
    {
        var obsolete = new TaskCompletionSource<IReadOnlyList<ColonizationArchitectSystem>>();
        var current = new TaskCompletionSource<IReadOnlyList<ColonizationArchitectSystem>>();
        var client = new StubClient { CatalogRead = () => obsolete.Task };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        Task first = editor.RefreshSystemsAsync();
        CancellationToken firstToken = client.CatalogToken;
        editor.UpdateContext(Context() with { CommanderName = "Other Cmdr" });
        client.CatalogRead = () => current.Task;
        Task second = editor.RefreshSystemsAsync();
        CancellationToken secondToken = client.CatalogToken;

        obsolete.SetResult([new("Obsolete", 47)]);
        await first;

        Assert.True(firstToken.IsCancellationRequested);
        Assert.True(editor.IsRefreshingSystems);
        Assert.False(secondToken.IsCancellationRequested);
        editor.Dispose();
        Assert.True(secondToken.IsCancellationRequested);
        current.SetCanceled(secondToken);
        await second;
        Assert.False(editor.IsRefreshingSystems);
        Assert.Empty(editor.SystemNames);
    }

    [Fact]
    public async Task CatalogSurvivesRestartRefreshesDailyAndAllowsManualRefresh()
    {
        using var folder = new CatalogTestFolder();
        var now = DateTimeOffset.Parse("2026-10-19T12:00:00Z", CultureInfo.InvariantCulture);
        var store = new ColonizationSettingsStore(folder.SettingsPath);
        var client = new StubClient { CatalogSystems = [new("Synuefai A", 47), new("Synuefai B", 48)] };
        using (var editor = new ColonizationSystemEditorViewModel(client, TinyCatalog(), store, () => now))
        {
            editor.UpdateContext(Context());
            editor.ActivateSystemCatalog();
            await editor.SystemCatalogRefreshTask;
            Assert.Equal(["Synuefai A", "Synuefai B"], editor.SystemNames);
            editor.ActivateSystemCatalog();
            Assert.Equal(1, client.CatalogReadCount);
        }
        using var restarted = new ColonizationSystemEditorViewModel(client, TinyCatalog(), store, () => now);
        restarted.UpdateContext(Context() with { CommanderName = "test cmdr" });
        Assert.Equal(["Synuefai A", "Synuefai B"], restarted.SystemNames);
        restarted.ActivateSystemCatalog();
        Assert.Equal(1, client.CatalogReadCount);
        now += TimeSpan.FromHours(23);
        restarted.ActivateSystemCatalog();
        Assert.Equal(1, client.CatalogReadCount);
        now += TimeSpan.FromHours(1);
        restarted.ActivateSystemCatalog();
        await restarted.SystemCatalogRefreshTask;
        Assert.Equal(2, client.CatalogReadCount);
        client.CatalogSystems = [new("Refreshed", 49)];
        await restarted.RefreshSystemsAsync();
        Assert.Equal(3, client.CatalogReadCount);
        Assert.Equal("Refreshed", Assert.Single(restarted.SystemNames));
        Assert.Equal(now, store.LoadSystemCatalog("Test Cmdr")!.RefreshedAtUtc);
    }

    [Fact]
    public async Task FailedRefreshPreservesCachedSystemsAndPersistsTheDailyAttempt()
    {
        using var folder = new CatalogTestFolder();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var store = new ColonizationSettingsStore(folder.SettingsPath);
        store.SaveSystemCatalog("Test Cmdr", new(now.AddDays(-2), now.AddDays(-2), [new("Cached", 47)]));
        var client = new StubClient
        {
            CatalogRead = () =>
                Task.FromException<IReadOnlyList<ColonizationArchitectSystem>>(new HttpRequestException("Offline")),
        };
        using (var editor = new ColonizationSystemEditorViewModel(client, TinyCatalog(), store, () => now))
        {
            editor.UpdateContext(Context());
            editor.ActivateSystemCatalog();
            await editor.SystemCatalogRefreshTask;
            Assert.Equal("Cached", Assert.Single(editor.SystemNames));
            Assert.Contains("Offline", editor.SystemsStatusMessage);
            Assert.False(editor.IsRefreshingSystems);
            editor.ActivateSystemCatalog();
            Assert.Equal(1, client.CatalogReadCount);
        }
        using var restarted = new ColonizationSystemEditorViewModel(client, TinyCatalog(), store, () => now);
        restarted.UpdateContext(Context());
        restarted.ActivateSystemCatalog();
        Assert.Equal(1, client.CatalogReadCount);
        await restarted.RefreshSystemsAsync();
        Assert.Equal(2, client.CatalogReadCount);
        Assert.Equal("Cached", Assert.Single(restarted.SystemNames));
        client.CatalogRead = null;
        await restarted.RefreshSystemsAsync();
        Assert.Empty(restarted.SystemNames);
        Assert.Empty(store.LoadSystemCatalog("Test Cmdr")!.Systems);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ObsoleteCatalogResponsesCannotReplaceTheActiveCommander(bool dispose)
    {
        using var folder = new CatalogTestFolder();
        var store = new ColonizationSettingsStore(folder.SettingsPath);
        store.SaveSystemCatalog("Other Cmdr", new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [new("Other", 99)]));
        var response = new TaskCompletionSource<IReadOnlyList<ColonizationArchitectSystem>>();
        var client = new StubClient { CatalogRead = () => response.Task };
        using var editor = new ColonizationSystemEditorViewModel(client, TinyCatalog(), store);
        editor.UpdateContext(Context());
        Task pending = editor.RefreshSystemsAsync();
        Assert.True(editor.IsRefreshingSystems);
        editor.ActivateSystemCatalog();
        Assert.Equal(1, client.CatalogReadCount);
        CancellationToken token = client.CatalogToken;
        if (dispose)
        {
            string statusBeforeDisposal = editor.SystemsStatusMessage;
            editor.Dispose();
            Assert.Equal(statusBeforeDisposal, editor.SystemsStatusMessage);
            Assert.False(editor.CanRefreshSystems);
            Assert.False(editor.CanUseCurrentSystem);
        }
        else
        {
            editor.UpdateContext(Context() with { CommanderName = "Other Cmdr" });
            Assert.Equal("Other", Assert.Single(editor.SystemNames));
        }
        Assert.True(token.IsCancellationRequested);
        response.SetResult([new("Obsolete", 47)]);
        await pending;
        Assert.DoesNotContain("Obsolete", editor.SystemNames);
        Assert.Null(store.LoadSystemCatalog("Test Cmdr")!.RefreshedAtUtc);
        Assert.Equal("Other", Assert.Single(store.LoadSystemCatalog("Other Cmdr")!.Systems).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConsentAndCancellationLeaveTheCatalogUsable(bool hasCachedSystems)
    {
        using var folder = new CatalogTestFolder();
        var store = new ColonizationSettingsStore(folder.SettingsPath);
        if (hasCachedSystems)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            store.SaveSystemCatalog("Test Cmdr", new(now, now, [new("Cached", 47)]));
        }
        var response = new TaskCompletionSource<IReadOnlyList<ColonizationArchitectSystem>>();
        var client = new StubClient { CatalogRead = () => response.Task };
        using var editor = new ColonizationSystemEditorViewModel(client, TinyCatalog(), store);
        editor.UpdateContext(Context() with { IsExternalDataEnabled = false });
        await editor.RefreshSystemsAsync();
        Assert.Equal(0, client.CatalogReadCount);
        editor.UpdateContext(Context());
        string cachedStatus = editor.SystemsStatusMessage;
        string[] cachedNames = editor.SystemNames.ToArray();
        Task pending = editor.RefreshSystemsAsync();
        Assert.StartsWith("Refreshing", editor.SystemsStatusMessage);
        CancellationToken token = client.CatalogToken;
        editor.UpdateContext(Context() with { IsExternalDataEnabled = false });
        Assert.Equal(cachedStatus, editor.SystemsStatusMessage);
        Assert.Equal(cachedNames, editor.SystemNames);
        response.SetCanceled(token);
        await pending;
        Assert.False(editor.IsRefreshingSystems);
        Assert.Equal(cachedStatus, editor.SystemsStatusMessage);
        Assert.Equal(cachedNames, editor.SystemNames);
        Assert.False(editor.CanRefreshSystems);
    }

    [Fact]
    public async Task CatalogSelectionLoadsTheSelectedSystemAndUseCurrentWorksOutsideTheCatalog()
    {
        var client = new StubClient { CatalogSystems = [new("Remote Colony", 47)] };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        await editor.RefreshSystemsAsync();
        editor.SystemNameInput = "Remote Colony";
        client.Current = System() with { Name = "Remote Colony", SystemAddress = 47 };
        await editor.LoadAsync();
        Assert.Equal("47", Assert.Single(client.SystemIdentifiers));
        Assert.Equal(47, editor.LoadedSystemAddress);
        editor.Sites[0].Name = "Local edit";
        editor.UpdateContext(Context() with { SystemName = "Outside Catalog", SystemAddress = 99 });
        Assert.Equal("Remote Colony", editor.SystemNameInput);
        Assert.Equal(47, editor.LoadedSystemAddress);
        Assert.True(editor.HasLocalChanges);
        editor.UseCurrentSystemCommand.Execute(null);
        Assert.Equal("Outside Catalog", editor.SystemNameInput);
        Assert.False(editor.IsLoaded);
        client.Current = System() with { Name = "Outside Catalog", SystemAddress = 99 };
        await editor.LoadAsync();
        Assert.Equal("99", client.SystemIdentifiers[^1]);
        editor.SystemNameInput = "Another Unlisted System";
        await editor.LoadAsync();
        Assert.Equal("Another Unlisted System", client.SystemIdentifiers[^1]);
        editor.SystemNameInput = "";
        Assert.False(editor.CanLoad);
        editor.UseCurrentSystem();
        Assert.Equal("Outside Catalog", editor.SystemNameInput);
    }

    [Fact]
    public async Task CatalogRefreshDoesNotDiscardEditsToAnInitiallyUnlistedSystem()
    {
        var client = new StubClient { Current = System() with { Name = "Remote", SystemAddress = 47 } };
        using ColonizationSystemEditorViewModel editor = Create(client);
        editor.UpdateContext(Context());
        editor.SystemNameInput = "Remote";
        await editor.LoadAsync();
        editor.Sites[0].Name = "Keep this edit";
        client.CatalogSystems = [new("Remote", 47)];
        await editor.RefreshSystemsAsync();
        editor.UpdateContext(Context() with { SystemName = "Another live system", SystemAddress = 999 });
        Assert.Equal("Remote", editor.SystemNameInput);
        Assert.Equal(47, editor.LoadedSystemAddress);
        Assert.Equal("Keep this edit", Assert.Single(editor.Sites).Name);
        Assert.True(editor.HasLocalChanges);
    }

    [Fact]
    public async Task InvalidCacheAndUnavailableLocationsDoNotBlockManualInput()
    {
        using var folder = new CatalogTestFolder();
        var store = new ColonizationSettingsStore(folder.SettingsPath);
        Directory.CreateDirectory(Path.GetDirectoryName(folder.SettingsPath)!);
        await File.WriteAllTextAsync(folder.SettingsPath + ".systems.json", "{\"TEST CMDR\":{\"Systems\":{}}}");
        Assert.Null(store.LoadSystemCatalog("Test Cmdr"));
        using var editor = new ColonizationSystemEditorViewModel(new StubClient(), TinyCatalog(), store);
        editor.UpdateContext(Context() with { SystemName = null, SystemAddress = null });
        Assert.False(editor.CanUseCurrentSystem);
        editor.UseCurrentSystem();
        Assert.Empty(editor.SystemNameInput);
        editor.SystemNameInput = "Typed System";
        Assert.True(editor.CanLoad);
        editor.UpdateContext(Context() with { CommanderName = "Other Cmdr", SystemName = null, SystemAddress = 123 });
        Assert.Equal("123", editor.SystemNameInput);
        Assert.Empty(editor.SystemNames);
    }

    [Fact]
    public async Task CacheNormalizesEntriesAndDoesNotReplaceItWhenSavingFails()
    {
        using var folder = new CatalogTestFolder();
        var store = new ColonizationSettingsStore(folder.SettingsPath);
        Directory.CreateDirectory(Path.GetDirectoryName(folder.SettingsPath)!);
        await File.WriteAllTextAsync(
            folder.SettingsPath + ".systems.json",
            """
            {"TEST CMDR":{"LastAttemptUtc":"2026-10-18T00:00:00Z","Systems":[
                {"Name":"B","SystemAddress":2},null,{"Name":"a","SystemAddress":1},
                {"Name":"A","SystemAddress":1},{"Name":"bad","SystemAddress":-1},{"Name":" "}]}}
            """
        );
        Assert.Equal(["a", "B"], store.LoadSystemCatalog("test cmdr")!.Systems.Select(system => system.Name));
        using var editor = new ColonizationSystemEditorViewModel(new StubClient(), TinyCatalog(), store);
        editor.UpdateContext(Context());
        File.Delete(folder.SettingsPath + ".systems.json");
        Directory.CreateDirectory(folder.SettingsPath + ".systems.json");
        await editor.RefreshSystemsAsync();
        Assert.Equal(["a", "B"], editor.SystemNames);
        Assert.Contains("could not be refreshed", editor.SystemsStatusMessage);
    }

    private sealed class CatalogTestFolder : IDisposable
    {
        private readonly string directory = Path.Combine(
            Path.GetTempPath(),
            "SrvSurvey-system-catalog-" + Guid.NewGuid().ToString("N")
        );

        public string SettingsPath => Path.Combine(directory, "ui.json");

        public void Dispose()
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}

public sealed partial class ColonizationViewModelTests
{
    [Theory]
    [InlineData("remove")]
    [InlineData("add")]
    [InlineData("journal")]
    public async Task FirstUnsavedMutationNeverReplacesTheAcceptedRevision(string mutation)
    {
        StubRavenColonialClient client = ReviewPlanningClient();
        ColonizationSystemRecord accepted = client.PlanningSystems!["Sol"] with { Revision = 2 };
        client.PlanningSystems["Sol"] = accepted;
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            model.UpdateSystemContext("Sol", null, 42);
            await model.CurrentSystemPlanningTask;
            await model.SystemEditor.LoadAsync();
            if (mutation == "remove")
            {
                model.SystemEditor.SiteRemovalConfirmationRequested += _ => Task.FromResult(true);
                model.SystemEditor.Sites[0].IsSelectedForRemoval = true;
                await model.SystemEditor.RemoveSelectedSitesAsync();
            }
            else if (mutation == "add")
            {
                model.SystemEditor.NewSiteName = "Unpublished Plan";
                model.SystemEditor.AddSite();
            }
            else
            {
                model.SystemEditor.ApplyJournalEvents([
                    Event(
                        "Docked",
                        "\"SystemAddress\":42,\"StarSystem\":\"Sol\",\"StationName\":\"Test Project\",\"MarketID\":500,\"StationType\":\"StationAsteroid\",\"BodyID\":1"
                    ),
                ]);
            }
            Assert.True(model.SystemEditor.HasLocalChanges);
            model.UpdateSystemContext("Achenar", null, 43);
            await model.CurrentSystemPlanningTask;
            client.PlanningSystems["Sol"] = accepted with
            {
                Revision = 1,
                Sites = [accepted.Sites[0] with { Name = "Older Plan" }],
            };
            await model.RefreshAsync();
            Assert.Equal("Test Project (Plan)", Assert.Single(model.Projects, row => row.Project.IsPlanned).BuildName);
        }
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        ColonizationSystemRecord saved = Assert.Single(store.LoadPlannedSystems("Test Cmdr"));
        Assert.Equal(2, saved.Revision);
        Assert.Equal("Test Project", Assert.Single(saved.Sites).Name);
    }

    [Theory]
    [InlineData("null", "active")]
    [InlineData("null", "travel")]
    [InlineData("null", "commander")]
    [InlineData("[null]", "active")]
    [InlineData("[null]", "travel")]
    [InlineData("[null]", "commander")]
    public async Task MalformedSiteCollectionsCannotEscapePublication(string sites, string transition)
    {
        (
            ColonizationViewModel model,
            StubRavenColonialClient _,
            ColonizationSystemRecord _,
            TaskCompletionSource<ColonizationSystemRecord> response,
            Task publish
        ) = await StartDelayedPlanningPublicationAsync(transition == "travel");
        using (model)
        {
            int notifications = 0;
            model.SystemEditor.SystemPublished += (_, _) => notifications++;
            if (transition == "commander")
            {
                await model.SetCommanderAsync("Other Cmdr");
            }
            ColonizationSystemRecord malformed = JsonSerializer.Deserialize<ColonizationSystemRecord>(
                "{\"id64\":42,\"name\":\"Sol\",\"sites\":" + sites + "}"
            )!;
            response.SetResult(malformed);
            await publish.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, notifications);
            Assert.False(model.SystemEditor.IsBusy);
            if (transition == "commander")
            {
                Assert.Equal("Other Cmdr", model.CommanderName);
            }
            else
            {
                model.UpdateSystemContext("Sol", null, 42);
                await model.CurrentSystemPlanningTask;
                Assert.Contains(model.Projects, row => row.BuildName == "Local Draft (Plan)");
            }
        }
    }
}
