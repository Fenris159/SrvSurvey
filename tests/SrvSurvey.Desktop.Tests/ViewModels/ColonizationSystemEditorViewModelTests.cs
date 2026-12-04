using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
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

    private sealed class StubClient : IRavenColonialClient, IRavenColonialArchitectSystemReader
    {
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
        ) => throw new NotSupportedException();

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
}
