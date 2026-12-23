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
        Assert.Equal(["complete", "orbital-plan", "surface-plan"], editor.Sites.Select(row => row.Id));
        editor.NewSiteName = "New Port";
        Assert.True(editor.AddSiteCommand.CanExecute(null));
        editor.SelectedSite = editor.Sites[2];
        editor.RemoveSelectedSite();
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
        row.SelectedBuildType = Assert.Single(row.AllowedBuildTypes, choice => choice.Value == "Hestia");
        await editor.ReviewAsync();
        await editor.ConfirmPublishAsync();

        Assert.NotNull(client.LastUpdate);
        ColonizationSystemSite update = Assert.Single(client.LastUpdate.UpdatedSites);
        Assert.Equal("orbital-plan", update.Id);
        Assert.Equal("port", update.BuildId);
        Assert.Equal(2, update.BodyNumber);
        Assert.Equal("Hestia", update.BuildType);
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
        editor.SelectedSite = Assert.Single(editor.Sites);

        Assert.False(editor.AddSiteCommand.CanExecute(null));
        Assert.False(editor.RemoveSiteCommand.CanExecute(null));
        Assert.DoesNotContain(ColonizationSystemSiteStatus.Demolish, editor.SelectedSite.AllowedStatuses);
        editor.AddSite();
        editor.RemoveSelectedSite();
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
        Assert.Equal("Vesta", row.SelectedBuildType?.Value);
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
        Assert.Equal("Vesta", choices[1].Value);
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
            Assert.Single(choices, choice => choice.Value == "Tellus_e").SelectionLabel
        );
        Assert.Equal(
            "Tellus_i — Industrial Hub",
            Assert.Single(choices, choice => choice.Value == "Tellus_i").SelectionLabel
        );
        string[] aliases = ["tellus", "comos", "coriolis", "no truss", "orbis"];
        Assert.DoesNotContain(choices, choice => aliases.Contains(choice.Value, StringComparer.OrdinalIgnoreCase));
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
        Assert.Equal("Apollo", row.SelectedBuildType?.Value);
        Assert.Equal("Apollo — Orbis Starport", row.SelectedBuildType?.SelectionLabel);
        Assert.False(editor.HasLocalChanges);
        Assert.Equal("orbis", row.ToSite().BuildType);

        // Re-binding the already-displayed canonical option must not dirty an untouched alias row.
        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "Apollo");
        Assert.False(editor.HasLocalChanges);
        Assert.Equal("orbis", row.ToSite().BuildType);

        // Explicitly changing the type writes canonical layout values and prevents reselecting the alias.
        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "Artemis");
        Assert.True(editor.HasLocalChanges);
        Assert.Equal("Artemis", row.ToSite().BuildType);

        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "Apollo");
        Assert.Equal("Apollo", row.ToSite().BuildType);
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

        row.SelectedBuildType = row.AllowedBuildTypes.Single(choice => choice.Value == "Apollo");
        Assert.True(editor.HasLocalChanges);
        Assert.Equal("Apollo", row.ToSite().BuildType);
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
        editor.SelectedSite = editor.Sites[0];
        editor.RemoveSelectedSite();

        await editor.ReviewAsync();

        Assert.True(editor.IsPublishConfirmationPending);
        Assert.Null(client.LastUpdate);

        await editor.ConfirmPublishAsync();

        Assert.Equal(["site-1"], client.LastUpdate!.DeletedSiteIds);
        Assert.Empty(client.LastUpdate.UpdatedSites);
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
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task MarkProjectCompleteAsync(string buildId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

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
                model.SystemEditor.SelectedSite = model.SystemEditor.Sites[0];
                model.SystemEditor.RemoveSelectedSite();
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
