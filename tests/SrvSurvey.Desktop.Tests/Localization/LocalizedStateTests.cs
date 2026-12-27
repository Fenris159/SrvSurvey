using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Exploration.History;
using SrvSurvey.Core.Guardian;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Core.Updates;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Localization;

/// <summary>
/// The language can change with the commander and between two starts, so text that is kept or saved stays in English
/// until it is shown.
/// </summary>
[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizedStateTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("SrvSurvey-state-").FullName;

    public LocalizedStateTests()
    {
        LocalizationCatalog.Initialize("de");
    }

    [Theory]
    [InlineData("Large", "Hub (L)", "Hub (L)")]
    [InlineData("Pad unknown", "Hub (Pad unknown)", "Hub (Landeplatz unbekannt)")]
    [InlineData("", "Hub (Pad unknown)", "Hub (Landeplatz unbekannt)")]
    public void SavedStationHeadingsDoNotKeepTheLanguageOfTheSearch(string pad, string saved, string german)
    {
        var system = new PowerplayMeritSystem(
            "Sol",
            1,
            "Aisling Duval",
            "Stronghold",
            "",
            1_000,
            [new PowerplayMeritRing("Sol 1 A Ring", "Monazite", SignalLines: ["Monazite: 1 Hotspot"])],
            [new("Hub", "Coriolis", pad, 1_000, 100, "", "Monazite")]
        );

        string heading = Assert
            .Single(MeritSystemRowViewModel.From(system).ExportSnapshot().StationBlocks)
            .Restore()
            .Heading;

        Assert.Equal(saved, heading);
        Assert.Equal(german, LocalizationCatalog.Translate(heading));
    }

    [Fact]
    public async Task ReferenceUpdateResultsFollowTheLanguageOfTheNextCommander()
    {
        var result = new PublishedReferenceUpdateResult(
            PublishedReferenceVersions.Empty,
            PublishedReferenceVersions.Empty,
            ["Codex reference"],
            ["The staged Raven nickname catalog is empty."],
            null
        );
        var model = new ReferenceDataUpdateViewModel(
            new ReferenceDataUpdateViewModelTests.StubService(result),
            directory,
            "Ready"
        );

        await model.RefreshAsync();

        string[] shown = [model.UpdatedCatalogs, model.BackupDirectory, model.StatusMessage];
        Assert.All(shown, text => Assert.NotEqual(text, LocalizationCatalog.Translate(text)));
        Assert.EndsWith(
            "Der bereitgestellte Raven-Spitznamenkatalog ist leer.",
            LocalizationCatalog.Translate(model.StatusMessage),
            StringComparison.Ordinal
        );
        LocalizationCatalog.Initialize("en");
        Assert.Equal(
            [
                "Catalogs updated this session: Codex reference",
                "Backup created this session: Not needed; no prior downloaded catalogs were replaced.",
                "Activated 1 verified reference update(s). Restart SrvSurvey to use them. "
                    + "The staged Raven nickname catalog is empty.",
            ],
            shown.Select(LocalizationCatalog.Translate)
        );
    }

    [Theory]
    [InlineData("stable", "Auf den stabilen")]
    [InlineData("development", "Auf den Entwicklungskanal")]
    public void TheReleaseChannelMessageFollowsTheLanguageOfTheNextCommander(string channel, string german)
    {
        string english = $"Switched to the {channel} release channel; checking now.";

        Assert.StartsWith(german, LocalizationCatalog.Translate(english), StringComparison.Ordinal);
        LocalizationCatalog.Initialize("en");
        Assert.Equal(english, LocalizationCatalog.Translate(english));
    }

    [Fact]
    public async Task UnsoldEntriesTranslateTheirPeriodAndMissingPosition()
    {
        await using var model = new ExplorationHistoryViewModel(
            directory,
            new CommanderProfileStore(directory),
            () => []
        );
        var data = new ExplorationHistoryRow
        {
            Status = ExplorationDataStatus.Unsold,
            FirstCollected = new DateTimeOffset(2026, 10, 1, 13, 0, 0, TimeSpan.Zero),
            LastCollected = new DateTimeOffset(2026, 10, 1, 14, 0, 0, TimeSpan.Zero),
        };

        model.SelectedRow = new ExplorationHistoryRowViewModel(data, model.CloseDetailsCommand);

        Assert.Equal(
            "Gesammelt: 2026-10-01 13:00 UTC bis 2026-10-01 14:00 UTC. " + LocalizationCatalog.Translate("Unsold"),
            LocalizationCatalog.Translate(model.DetailPeriod)
        );
        Assert.StartsWith(
            LocalizationCatalog.Translate("Coordinates unavailable"),
            LocalizationCatalog.Translate(model.DetailLocation),
            StringComparison.Ordinal
        );
        model.SelectedRow = new ExplorationHistoryRowViewModel(
            data with
            {
                Status = ExplorationDataStatus.Sold,
                SettledAt = new DateTimeOffset(2026, 10, 2, 9, 30, 0, TimeSpan.Zero),
            },
            model.CloseDetailsCommand
        );
        Assert.EndsWith(
            LocalizationCatalog.Translate("Sold") + " 2026-10-02 09:30 UTC",
            LocalizationCatalog.Translate(model.DetailPeriod),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("de")]
    [InlineData("pt-BR")]
    [InlineData("ru")]
    public void PanelNamesOfSeveralWordsStayTogetherInTheTextSizeMessage(string language)
    {
        const string panel = "PlotSphericalSearch";
        LocalizationCatalog.Initialize(language);
        var store = new LegacyOverlayLayoutStore(directory);
        using var model = new OverlayInteractionViewModel(
            new OverlayInteractionViewModelTests.FakeOverlayPlatform(),
            new OverlayInteractionViewModelTests.FakeGameWindowTracker(GameWindowSnapshot.Unavailable),
            store,
            store.Load(),
            new OverlayWindowRegistry(),
            new OverlayInteractionViewModelTests.FakeEditorHost()
        );
        Assert.True(model.Begin());
        model.OpenOverlaySettings(panel);
        string panelName = OverlayLayoutCatalog.GetRequired(panel).DisplayName;
        Assert.Contains(' ', panelName);

        Assert.All(
            model.TypographyRoles.Where(role => role.Percent == 0),
            role =>
            {
                role.Percent = 25;
                string label = LocalizationCatalog.Translate(role.Role.ToString().ToLowerInvariant());

                Assert.Equal(
                    LocalizationCatalog
                        .FindExactTranslation(
                            "{0}: {1} text set to {2}% from baseline. Use the top ✓ to save and close."
                        )!
                        .Replace("{0}", LocalizationCatalog.Translate(panelName), StringComparison.Ordinal)
                        .Replace("{1}", label, StringComparison.Ordinal)
                        .Replace("{2}", "+25", StringComparison.Ordinal),
                    LocalizationCatalog.Translate(model.StatusMessage)
                );
            }
        );
        model.Cancel();
    }

    [Fact]
    public void AFiregroupWithoutModulesIsTranslated()
    {
        using var overlay = new MiningActivityOverlayViewModel(null, true, new FiregroupsWorkspaceViewModel(directory));

        Assert.EndsWith(
            ": Nicht zugewiesen",
            LocalizationCatalog.Translate(overlay.PrimaryLabel),
            StringComparison.Ordinal
        );
        Assert.EndsWith(
            ": Nicht zugewiesen",
            LocalizationCatalog.Translate(overlay.SecondaryLabel),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(30, "1d 6h remaining")]
    [InlineData(5, "5h 0m remaining")]
    [InlineData(-1, "Expired")]
    public void MissionCountdownsAreTranslated(int hours, string english)
    {
        string remaining = MiningMissionDestinationTests.Card(1, "Gold", 100, expiryHours: hours).TimeRemaining;
        Assert.Equal(english, remaining);
        Assert.NotEqual(remaining, LocalizationCatalog.Translate(remaining));
        if (hours < 0)
        {
            return;
        }

        MiningMissionDestinationViewModel destination = Assert.Single(
            MiningMissionDestinationViewModel.Create(
                [MiningMissionDestinationTests.Card(1, "Gold", 100, expiryHours: hours)],
                true
            )
        );

        Assert.Equal(
            LocalizationCatalog
                .FindExactTranslation("Earliest: {0}")!
                .Replace("{0}", LocalizationCatalog.Translate(remaining), StringComparison.Ordinal),
            LocalizationCatalog.Translate(destination.ExpiryLabel)
        );
    }

    [Theory]
    [InlineData(null, "unknown layout")]
    [InlineData("Unknown", "Unknown")]
    [InlineData("Alpha", "Alpha")]
    public void TheApproachToRuinsNamesTheirLayout(string? siteType, string layout)
    {
        LocalizationCatalog.Initialize("en");
        Assert.Equal($"Ruins #3 - {layout}", GuardianViewModel.RuinsApproachText(3, siteType));

        LocalizationCatalog.Initialize("de");
        Assert.EndsWith(
            " - " + (siteType == "Alpha" ? siteType : LocalizationCatalog.Translate(layout)),
            GuardianViewModel.RuinsApproachText(3, siteType),
            StringComparison.Ordinal
        );
    }

    /// <summary>The application log keeps this message, so it is only translated when it is shown.</summary>
    [Fact]
    public async Task AnUnusedCommanderPreferenceIsReportedInEnglishAndShownTranslated()
    {
        var store = new CommanderPreferenceSettingsStore(Path.Combine(directory, "ui.json"));
        store.Save(new CommanderPreferencePreferences("Drew", null));

        CommanderPreferenceResolution result = await new CommanderPreferenceResolver(
            store,
            new CommanderProfileCatalog(Path.Combine(directory, "profiles"))
        ).ResolveAsync(null);

        const string reason = "no imported profile has that exact name";
        Assert.Contains(reason, result.StatusMessage, StringComparison.Ordinal);
        string shown = LocalizationCatalog.Translate(result.StatusMessage);
        Assert.Contains(LocalizationCatalog.Translate(reason), shown, StringComparison.Ordinal);
        Assert.DoesNotContain(reason, shown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Unknown")]
    public void AnUnknownGuardianLayoutIsTranslated(string? siteType)
    {
        Assert.StartsWith(
            LocalizationCatalog.Translate("Unknown") + " ",
            GuardianViewModel.GetGuardianBlueprintText(siteType),
            StringComparison.Ordinal
        );
        Assert.Equal("Turtle", GuardianViewModel.SiteTypeText("Turtle", "Unknown"));

        var visit = new GuardianSiteVisit(
            GuardianViewModelTests.CreateProximityReference() with
            {
                SiteType = "Unknown",
            },
            FirstVisited: DateTimeOffset.UnixEpoch,
            LastVisited: DateTimeOffset.UnixEpoch,
            Notes: string.Empty,
            SurveyProgress: 0,
            IsSurveyComplete: false,
            CommanderFilePath: null,
            HasCommanderData: true,
            Completion: null,
            RecordedObeliskOrLocationCount: 0
        );
        var row = new GuardianSiteRowViewModel(visit, distance: null, ramTahLogCodes: [], hasImages: false);
        Assert.StartsWith(
            LocalizationCatalog.Translate("Unknown") + " ",
            row.SiteDescription,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("No commander loaded")]
    public void ACommanderNamedLikeTheMissingNameIsNotTranslatedForInara(string name)
    {
        var model = new InaraSettingsViewModel(new CommanderProfileStore(directory));
        model.SetCommanderProfile("F123", name, isOdyssey: true, inaraApiKey: "key");

        Assert.Equal(
            LocalizationCatalog
                .FindExactTranslation("An Inara API key is saved for {0}.")!
                .Replace("{0}", name, StringComparison.Ordinal),
            LocalizationCatalog.Translate(model.CredentialStatus)
        );
        model.SetCommanderProfile("F123", null, isOdyssey: true, inaraApiKey: "key");
        Assert.Contains(
            LocalizationCatalog.Translate("No commander loaded"),
            LocalizationCatalog.Translate(model.CredentialStatus),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(false, "Entdeckt von Life on Mars")]
    [InlineData(true, "Entdeckt von Life on Mars am ")]
    public async Task TheNameOfADiscovererStaysAsWritten(bool hasDate, string expected)
    {
        var summary = new SystemSummary(
            "Beta",
            3,
            null,
            "N",
            true,
            0,
            0,
            "Life on Mars",
            hasDate ? DateTimeOffset.UnixEpoch : null,
            null,
            null,
            new SystemPoiSummary(0, 0, 0, 0, 0, 0, 0),
            []
        );
        using var model = new JumpInfoViewModel(
            new SummaryClient(summary),
            new JumpInfoSettingsStore(Path.Combine(directory, "ui-settings.json"))
        );
        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"event":"FSDTarget","Name":"Beta","SystemAddress":3,"StarClass":"N"}""",
                out JournalEventEnvelope? target,
                out _
            )
        );
        model.ApplyUpdate(
            new JumpInfoApplyUpdateRequest(
                "Sol",
                1,
                null,
                null,
                [target!],
                new EliteStatus { Flags = StatusFlags.InMainShip },
                null
            )
        );
        await model.PendingSummaryLoad;

        Assert.StartsWith(expected, model.DiscoveryText, StringComparison.Ordinal);
        Assert.Equal(model.DiscoveryText, LocalizationCatalog.Translate(model.DiscoveryText));
    }

    [Fact]
    public void APendingRewardIsTranslatedOnItsOwnLine()
    {
        BiologySurveyViewModel survey = BiologySurveyRewardSummaryTests.CreateBodyDetail(
            BiologySurveyRewardSummaryTests.CreateSnapshot(
                biologicalSignalCount: 2,
                isDssComplete: true,
                isFirstFootfall: false,
                [BiologySurveyRewardSummaryTests.KnownOrganism(2_500)]
            ),
            disablePredictions: true
        );

        string[] lines = LocalizationCatalog.Translate(survey.RewardSummary).Split('\n');

        Assert.Equal(LocalizationCatalog.Translate("Known reward:"), lines[0]);
        Assert.EndsWith(" + ausstehend", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void TheOwnerOfANexusIsMarkedInTheChosenLanguage()
    {
        var detail = new ColonizationNexusDetailViewModel(
            ColonizationNexusPlan.Create(NexusFixture.Snapshot()),
            ColonizationBuildCatalog.LoadEmbedded(),
            _ => { }
        );

        Assert.Equal(["Test (Eigentümer)", "Other"], detail.Members);
    }

    [Theory]
    [InlineData("Life on Mars", "Life on Mars")]
    [InlineData("Life on Mars · reported Codex location", "Life on Mars · gemeldeter Codex-Standort")]
    [InlineData(
        "Waiting for Godot; Bark Mounds · reported Codex location",
        "Waiting for Godot; Bark Mounds · gemeldeter Codex-Standort"
    )]
    public void ReportedCodexLocationsKeepTheNameOfTheEntry(string notes, string expected)
    {
        var row = new NearestSystemRowViewModel(
            new NearestSystemSearchRow(
                "Sol",
                1,
                notes,
                new GalacticCoordinate(0, 0, 0),
                null,
                NearestSystemSource.Combined
            )
        );

        Assert.Equal(expected, row.Notes);
    }

    [Theory]
    [InlineData("\"BodyID\":7", "Himmelskörper 7")]
    [InlineData("\"BodyID\":7,\"BodyName\":\"Life on Mars\"", "Life on Mars")]
    [InlineData("\"SystemAddress\":1", "Unknown body")]
    public void OnlyTheNumberOfAnUnnamedBodyIsTranslated(string properties, string expected)
    {
        Assert.True(
            JournalEventEnvelope.TryParse($"{{\"event\":\"Scan\",{properties}}}", out JournalEventEnvelope? scan, out _)
        );

        Assert.Equal(expected, Assert.Single(ExplorationHistoryViewModel.BuildBodies([scan!])).Name);
    }

    [Fact]
    public void PowerplayTitlesTranslateTheStatesButNotTheSystem()
    {
        const string expected = "Boom • Unbesetzt • Aufschwung";
        var ring = new PowerplayRingAcquireSellNode(
            new AcquireResultRowViewModel(
                "Boom",
                "Unoccupied",
                "1 ly",
                [],
                [],
                new AcquireResultMetadata("Boom", [], null, [])
            ),
            () => { },
            new WorkspaceCommand(() => { }),
            new WorkspaceCommand(() => { }),
            "",
            ""
        );
        var surface = new PowerplayAcquireSellNode(
            new SurfaceSellRowViewModel(
                "Boom",
                "1 ly",
                [],
                [],
                0,
                0,
                new SurfaceSellRowOptions(null, new SurfaceSellSystemDetails("Unoccupied", "Boom", []))
            ),
            () => { },
            null,
            null,
            "",
            ""
        );

        Assert.Equal(expected, ring.Title);
        Assert.Equal(expected, surface.Title);
    }

    /// <summary>The words "for" and "on" in a name must not be read as words of the message.</summary>
    [Theory]
    [InlineData("Trip for Canonn")]
    [InlineData("Map the stars")]
    [InlineData("Depot {1}")]
    public void TheNameOfASavedFiregroupStaysAsWritten(string name)
    {
        var journal = new JournalSessionState();
        JournalEventEnvelope[] events =
        [
            FiregroupsWorkspaceViewModelTests.Event(
                """{"event":"LoadGame","Commander":"Test","FID":"F1","Ship":"python","ShipID":1}"""
            ),
            FiregroupsWorkspaceViewModelTests.Loadout(1, "Light on Water"),
        ];
        foreach (JournalEventEnvelope entry in events)
        {
            journal.Apply(entry);
        }

        var status = new EliteStatus { Flags = StatusFlags.InMainShip };
        var model = new FiregroupsWorkspaceViewModel(directory);
        model.Apply(new JournalMonitorUpdate(null, events, status, null, null, null, [], false), journal, status);
        model.Primary[0].SelectedModule = model.Primary[0].Options[0];
        model.ConfigurationName = name;
        model.SaveCommand.Execute(null);

        string shown = LocalizationCatalog.Translate(model.Status);
        Assert.StartsWith($"{name} für Light on Water", shown, StringComparison.Ordinal);
        Assert.EndsWith(" gespeichert.", shown, StringComparison.Ordinal);
    }

    /// <summary>Only the text for an empty log belongs to the app.</summary>
    [Fact]
    public void LogEntriesStayAsWritten()
    {
        const string entry = "The journal line is empty.";
        var log = new ApplicationLogService(directory);
        using var model = new DiagnosticsLogViewModel(log, action => action());
        Assert.Equal("Für diese Sitzung wurden keine Protokolleinträge aufgezeichnet.", model.LogText);

        log.Append(entry);

        Assert.EndsWith(entry, model.LogText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Biologie #1")]
    [InlineData("Biology #1")]
    [InlineData("B1")]
    public void RamTahLogsAreFoundByTheirShownAndTheirEnglishName(string search)
    {
        var ruins = new GuardianSiteReference(
            1,
            GuardianSiteKind.Ruins,
            "Ruins",
            1,
            "A 1",
            1,
            "Beta",
            1,
            100,
            new GalacticCoordinate(0, 0, 0),
            0,
            0,
            0,
            -1,
            0,
            null,
            null,
            null
        );
        var site = new GuardianPublishedSite(
            1,
            GuardianSiteKind.Ruins,
            ruins.FullBodyName,
            "Beta",
            1,
            0,
            -1,
            new GuardianSurfaceLocation(0, 0),
            new Dictionary<string, GuardianPoiStatus>(),
            new Dictionary<string, int>(),
            [new GuardianObelisk("A01", "B1", false, [])],
            string.Empty,
            "1.json"
        );
        var model = new GuardianViewModel(
            directory,
            new GuardianViewModelOptions
            {
                References = new GuardianSiteCatalog([ruins]),
                PublishedSites = new GuardianPublishedSiteCatalog([site]),
                Templates = new GuardianSiteTemplateCatalog([]),
            }
        )
        {
            IncludeRamTahLogs = true,
        };

        model.FilterText = search;
        Assert.Single(model.Rows);

        model.FilterText = "Biologie #2";
        Assert.Empty(model.Rows);
    }

    private sealed class SummaryClient(SystemSummary summary) : ISystemSummaryClient
    {
        public Task<SystemSummaryLoadResult> GetAsync(
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(new SystemSummaryLoadResult(summary, []));
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
        Directory.Delete(directory, recursive: true);
    }
}
