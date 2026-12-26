using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Discord;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Guardian;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Localization;

/// <summary>
/// Names and the user's own words are shown untranslated, so the view model translates what it shows in their place.
/// </summary>
[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizedFallbackTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SrvSurvey-fallbacks-" + Guid.NewGuid());

    public LocalizedFallbackTests()
    {
        LocalizationCatalog.Initialize("ru");
    }

    [Fact]
    public void MissingFactionsAndDestinationsAreTranslated()
    {
        using var station = new StationInfoViewModel(new NoSummaries());
        var sphere = new SphereLimitViewModel(new CommanderProfileStore(directory), new NoSystems());

        AssertTranslated("Controlling faction unavailable", station.FactionText);
        AssertTranslated("Controlling faction unavailable", new HumanSiteViewModel().FactionText);
        AssertTranslated("n/a", sphere.DestinationSystemName);
        AssertTranslated("No carrier image selected", new DiscordCarrierMessageEditorViewModel(new()).ImageName);
    }

    [Fact]
    public void MissingArchitectsAreTranslated()
    {
        using var editor = new ColonizationSystemEditorViewModel(
            new RavenColonialClient(),
            ColonizationBuildCatalog.LoadEmbedded()
        );

        AssertTranslated("Unassigned", editor.Architect);
    }

    [Theory]
    [InlineData("", "Unassigned")]
    [InlineData("Unassigned", null)]
    public async Task VacantCarrierPostsAreTranslated(string name, string? fallback)
    {
        FrontierAccountSnapshot snapshot = CommanderProfileViewModelTests.CreateSnapshot(DateTimeOffset.UnixEpoch);
        snapshot = snapshot with
        {
            Carrier = snapshot.Carrier! with
            {
                ServiceCrew = [new("Refuel", name, "", true, "Raven Crew", 0, "", null)],
            },
        };
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(
                new FrontierAccountState(true, snapshot, snapshot.FetchedAt)
            )
        );
        await model.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);

        string shown = Assert.Single(model.CarrierCrew).Name;

        if (fallback is null)
        {
            Assert.Equal(name, shown);
            return;
        }
        AssertTranslated(fallback, shown);
    }

    [Fact]
    public void ReportTitlesKeepProjectNamesAndTranslateTheRest()
    {
        var reader = new ColonizationProjectPreviewViewModelTests.Reader(
            (_, _) => Task.FromResult<ColonizationProjectPreviewData?>(null)
        );
        using var combined = new ColonizationProjectPreviewViewModel(reader, () => [], currentShipCapacity: () => 1);

        AssertTranslated("Combined Build Report", combined.Title);
    }

    [Fact]
    public async Task NexusReportTitlesKeepTheNexusName()
    {
        var nexus = new ColonizationNexus { Name = "Human settlement" };
        using var report = new ColonizationProjectPreviewViewModel(
            _ => Task.FromResult<ColonizationNexus?>(nexus),
            null,
            () => true,
            () => 1
        );
        await report.RefreshAsync();

        Assert.Equal("Human settlement · " + LocalizationCatalog.Translate("All Systems"), report.Title);
        Assert.NotEqual("All Systems", LocalizationCatalog.Translate("All Systems"));
    }

    [Fact]
    public void EmptyNotesAreTranslatedAndWrittenOnesAreNot()
    {
        var entry = new SavedBoxelSearchCatalogEntry(
            "Empty",
            null,
            false,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            0,
            0,
            true,
            "empty.json",
            "empty.json"
        );
        var search = new BoxelSearchLibraryItemViewModel(entry, _ => { }, _ => Task.CompletedTask, _ => { }, _ => { });
        AssertTranslated("No notes", search.NotesDisplay);
        search.SetNotes("No notes yet");
        Assert.Equal("No notes yet", search.NotesDisplay);
    }

    [Theory]
    [InlineData("No commander notes.", null, "")]
    [InlineData("Related structure: Bear", "Bear", "")]
    [InlineData(null, "Bear", "No commander notes.")]
    public void GuardianSitesTranslateOnlyTheTextTheySupply(string? fallback, string? related, string notes)
    {
        GuardianSiteReference reference = GuardianViewModelTests.CreateProximityReference() with
        {
            RelatedStructure = related,
        };
        var visit = new GuardianSiteVisit(
            reference,
            FirstVisited: DateTimeOffset.UnixEpoch,
            LastVisited: DateTimeOffset.UnixEpoch,
            Notes: notes,
            SurveyProgress: 0,
            IsSurveyComplete: false,
            CommanderFilePath: null,
            HasCommanderData: true,
            Completion: null,
            RecordedObeliskOrLocationCount: 0
        );
        var row = new GuardianSiteRowViewModel(visit, distance: null, ramTahLogCodes: [], hasImages: false);

        if (fallback is null)
        {
            Assert.Equal(notes, row.Notes);
            return;
        }
        AssertTranslated(fallback, row.Notes);
    }

    [Fact]
    public async Task UnresolvedDiscoveryLocationsAreTranslated()
    {
        var store = new CommanderCodexStore(Path.Combine(directory, "codex"));
        var catalog = ExobiologyReferenceCatalog.LoadEmbedded();
        await store.TrackAsync(
            new CommanderCodexTrackRequest
            {
                FrontierId = "F123",
                CommanderName = "Fenris",
                EntryId = 2310101,
                Timestamp = DateTimeOffset.UnixEpoch,
                SystemAddress = 42,
                BodyId = 3,
            }
        );
        using var model = new BiologyCodexBingoViewModel(
            store,
            catalog,
            new CanonnCodexChallengeImporter(new NoChallenge(), store, catalog),
            new CommanderCodexJournalImporter(Path.Combine(directory, "journals"), store),
            new PendingLocation()
        );
        await model.UpdateContextAsync("F123", "Fenris", "Sol", new GalacticCoordinate(0, 0, 0));
        model.SelectedNode = model.RootNodes[0].Find("entry:2310101");

        AssertTranslated("42 / body 3", model.DiscoveryBody);
    }

    [Fact]
    public void ShoppingListTranslatesCommoditiesAndKeepsStations()
    {
        ColonizationMarketQuote quote = CreateQuote("Steel", "steel");
        var list = new ColonizationWishListViewModel();
        list.Apply(
            new ColonizationShoppingState
            {
                IsWishListLocked = true,
                Quotes = [quote],
                WishListQuotes = [quote],
                WishList = [new(ColonizationShopping.MarketKey(quote), "steel", 60)],
            },
            [new("steel", "Steel", 100)]
        );

        ColonizationWishListNode station = Assert.Single(list.Stations);
        Assert.Equal("Steel", station.Label);
        Assert.Equal(LocalizationCatalog.Translate("Steel") + ": 60", Assert.Single(station.Children).Label);
        Assert.NotEqual("Steel", LocalizationCatalog.Translate("Steel"));
    }

    [Fact]
    public void ShoppingListSortsCommoditiesByTheirTranslatedNames()
    {
        LocalizationCatalog.Initialize("es");
        ColonizationMarketQuote[] quotes =
        [
            CreateQuote("Abraham Lincoln", "aluminium"),
            CreateQuote("Abraham Lincoln", "steel"),
        ];
        var removed = new List<string>();
        var list = new ColonizationWishListViewModel(items => removed.AddRange(items.Select(item => item.Commodity)));
        list.Apply(
            new ColonizationShoppingState
            {
                IsWishListLocked = true,
                Quotes = quotes,
                WishListQuotes = quotes,
                WishList =
                [
                    .. quotes.Select(quote => new ColonizationWishListItem(
                        ColonizationShopping.MarketKey(quote),
                        quote.Commodity,
                        60
                    )),
                ],
            },
            [new("aluminium", "Aluminium", 100), new("steel", "Steel", 100)]
        );

        IReadOnlyList<ColonizationWishListNode> commodities = Assert.Single(list.Stations).Children;
        Assert.Equal(["Acero: 60", "Aluminio: 60"], commodities.Select(commodity => commodity.Label));
        commodities[0].RemoveCommand.Execute(null);
        Assert.Equal(["steel"], removed);
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    private static ColonizationMarketQuote CreateQuote(string station, string commodity)
    {
        return new ColonizationMarketQuote(
            "Sol",
            station,
            1,
            "Coriolis",
            3,
            0,
            0,
            commodity,
            60,
            1,
            DateTimeOffset.UnixEpoch,
            "Spansh"
        );
    }

    private static void AssertTranslated(string source, string actual)
    {
        Assert.NotEqual(source, actual);
        Assert.Equal(LocalizationCatalog.Translate(source), actual);
    }

    private sealed class NoSummaries : ISystemSummaryClient
    {
        public Task<SystemSummaryLoadResult> GetAsync(
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    private sealed class NoSystems : IStarSystemResolver
    {
        public Task<IReadOnlyList<StarSystemReference>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<StarSystemReference>>([]);
    }

    private sealed class NoChallenge : ICanonnCodexChallengeClient
    {
        public Task<CanonnCodexChallengeLoadResult> GetAsync(
            string commanderName,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(new CanonnCodexChallengeLoadResult([], null));
    }

    private sealed class PendingLocation : ICodexDiscoveryLocationClient
    {
        public Task<CodexDiscoveryLocationLoadResult> GetAsync(
            long systemAddress,
            int bodyId,
            CancellationToken cancellationToken = default
        ) => new TaskCompletionSource<CodexDiscoveryLocationLoadResult>().Task.WaitAsync(cancellationToken);
    }
}
