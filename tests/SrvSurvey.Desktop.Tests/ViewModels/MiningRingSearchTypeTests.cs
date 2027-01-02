using System.Net;
using SrvSurvey.Core.Mining;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class MiningRingSearchTypeTests
{
    private const string SearchSystem = "Ring type test";

    [Theory]
    [InlineData("Platinum", "All", "Metallic", "Metal Rich")]
    [InlineData("Palladium", "All", "Metallic")]
    [InlineData("Low Temperature Diamonds", "All", "Icy")]
    [InlineData("Void Opals", "All", "Icy")]
    [InlineData("Musgravite", "All", "Rocky")]
    [InlineData("Alexandrite", "All", "Icy", "Metal Rich", "Rocky")]
    [InlineData("Cobalt", "All")]
    [InlineData("Taaffeite", "All")]
    public void AMineralOffersOnlyTheRingTypesThatHoldIt(string mineral, params string[] expected)
    {
        using MiningSearchViewModel model = CreateModel();

        model.RingMineralChips.Add(mineral);

        Assert.Equal(expected, model.RingSearchTypes);
    }

    [Fact]
    public void AnyMineralOffersEveryRingType()
    {
        using MiningSearchViewModel model = CreateModel();

        model.RingMineralChips.Add("Any");

        Assert.Equal(MiningSearchViewModel.RingTypes, model.RingSearchTypes);
        model.RingSearchType = "Without Hotspots";
        Assert.Equal("Without Hotspots", model.RingSearchType);
    }

    [Fact]
    public void NoRingMineralOffersARingTypeThatCannotHoldIt()
    {
        using MiningSearchViewModel model = CreateModel();

        Assert.All(
            model.RingMinerals,
            mineral =>
            {
                model.RingMineralChips.Add(mineral);
                Assert.Equal("All", model.RingSearchTypes[0]);
                Assert.All(
                    IsAny(mineral) ? [] : model.RingSearchTypes.Skip(1),
                    type =>
                        Assert.True(
                            RingMiningCatalog.Supports(type, mineral, RingMiningMethod.Laser)
                                || RingMiningCatalog.Supports(type, mineral, RingMiningMethod.Core),
                            $"{mineral} in {type}"
                        )
                );
            }
        );

        static bool IsAny(string mineral) => mineral == "Any";
    }

    [Fact]
    public void ChangingTheMineralKeepsAPossibleRingTypeAndResetsAnImpossibleOne()
    {
        using MiningSearchViewModel model = CreateModel();
        List<string?> changes = [];
        model.PropertyChanged += (_, change) => changes.Add(change.PropertyName);
        model.RingSearchType = "Metallic";

        model.RingMineralChips.Add("Painite");
        Assert.Equal("Metallic", model.RingSearchType);

        model.RingMineralChips.Add("Palladium");
        Assert.Equal("Metallic", model.RingSearchType);
        Assert.Contains(nameof(model.RingSearchTypes), changes);

        changes.Clear();
        model.RingMineralChips.Add("Void Opals");
        Assert.Equal("All", model.RingSearchType);
        Assert.Contains(nameof(model.RingSearchType), changes);
    }

    [Fact]
    public void AnImpossibleOrMissingRingTypeCannotBeSelected()
    {
        using MiningSearchViewModel model = CreateModel();
        model.RingSearchType = "Metallic";

        model.RingSearchType = null!;
        Assert.Equal("Metallic", model.RingSearchType);

        model.RingSearchType = "Icy";
        Assert.Equal("All", model.RingSearchType);
    }

    [Theory]
    [InlineData("Platinum", "Metallic", "Icy", "Metallic")]
    [InlineData("Platinum", "Icy", "Metallic", "All")]
    [InlineData("Void Opals", "", "Icy", "Icy")]
    [InlineData("Void Opals", "", "Metallic", "All")]
    public void SavedSearchesAreRestoredWithoutImpossiblePairs(
        string mineral,
        string savedFindType,
        string savedPowerplayType,
        string expected
    )
    {
        using MiningSearchViewModel model = CreateModel();

        model.LoadOptions(
            new MiningSearchPreferences
            {
                RingSearchMineral = mineral,
                RingSearchType = savedFindType,
                RingType = savedPowerplayType,
            }
        );

        Assert.Equal(expected, model.RingSearchType);
        Assert.Equal(savedPowerplayType, model.RingType);
        Assert.Equal(expected, model.SaveOptions().RingSearchType);
    }

    [Fact]
    public void ThePowerplayRingTypeIsIndependent()
    {
        using MiningSearchViewModel model = CreateModel();
        model.RingType = "Icy";

        model.RingSearchType = "Metallic";
        model.RingMineralChips.Add("Musgravite");

        Assert.Equal("Icy", model.RingType);
        model.RingSearchType = "Rocky";
        model.ResetPowerplay();
        Assert.Equal("Rocky", model.RingSearchType);
    }

    [Fact]
    public void FindRingFiltersArePartOfNeitherThePowerplaySearchNorItsRestore()
    {
        using var temp = new SrvSurvey.Desktop.Tests.ProfileSync.ProfileSyncTestRoot();
        var cache = new MiningSearchResultCache(temp.Path("data", "mining"));
        using MiningSearchViewModel saved = CreateModel();
        string key = saved.PowerplayCacheKey();
        saved.RingMineralChips.Add("Palladium");
        saved.RingSearchType = "Metallic";
        Assert.Equal(key, saved.PowerplayCacheKey());
        cache.Save(
            "powerplay",
            key,
            new PowerplaySearchSnapshot(
                saved.SaveOptions(),
                "Reinforce",
                ["All"],
                ["Default"],
                ["Any"],
                "",
                [],
                [],
                null
            )
        );

        using MiningSearchViewModel model = CreateModel();
        model.ConfigureResultCache(cache);
        model.LoadOptions(
            new MiningSearchPreferences
            {
                Reference = "Lave",
                RingSearchMineral = "Void Opals",
                RingSearchType = "Icy",
            }
        );
        model.RestoreLastCompletedPowerplaySearch();

        Assert.Equal(SearchSystem, model.Reference);
        Assert.Equal(["Void Opals"], model.RingMineralChips.Selected);
        Assert.Equal("Icy", model.RingSearchType);
    }

    [Fact]
    public async Task LocalRingsAreFilteredByTheFindRingType()
    {
        using MiningSearchViewModel model = CreateModel();
        model.Source = "Local";
        model.RingType = "Icy";

        await model.SearchRingsAsync();
        Assert.Equal(["Metallic ring", "Mixed ring"], model.Rings.Select(ring => ring.Body).Order());

        model.RingSearchType = "Metal Rich";
        await model.SearchRingsAsync();
        Assert.Equal("Mixed ring", Assert.Single(model.Rings).Body);
    }

    [Theory]
    [InlineData("Platinum", "Metallic", true)]
    [InlineData("Any", "Without Hotspots", false)]
    public async Task OnlineRingSearchesSendTheFindRingType(string mineral, string ringType, bool sendsType)
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        using MiningSearchViewModel model = CreateModel(http);
        model.Source = "Spansh";
        model.RingType = "Icy";
        model.RingMineralChips.Add(mineral);
        model.RingSearchType = ringType;

        await model.SearchRingsAsync();

        string body = Assert.Single(handler.Bodies);
        Assert.DoesNotContain("Icy", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Without", body, StringComparison.Ordinal);
        Assert.Equal(sendsType, body.Contains("Metallic", StringComparison.Ordinal));
    }

    [Fact]
    public void PagesAreCountedFromOne()
    {
        using MiningSearchViewModel model = CreateModel();
        List<string?> changes = [];
        model.PropertyChanged += (_, change) => changes.Add(change.PropertyName);
        Assert.Equal(1, model.PageNumber);

        model.PageNumber = 3;

        Assert.Equal(2, model.Page);
        Assert.Contains(nameof(model.PageNumber), changes);
        model.PageNumber = 0;
        Assert.Equal(1, model.PageNumber);
    }

    private static MiningSearchViewModel CreateModel(HttpClient? http = null)
    {
        MiningRing[] rings =
        [
            Ring("Metallic ring", "Metallic"),
            Ring("Mixed ring", "Metal Rich"),
            Ring("Empty ring", "Metallic") with
            {
                Hotspots = [],
            },
        ];
        return new(
            http is null ? new MiningSearchClient() : new MiningSearchClient(http),
            new BookmarksViewModel(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())),
            _ => { },
            () => rings,
            new Resolver()
        )
        {
            Reference = SearchSystem,
        };
    }

    private static MiningRing Ring(string body, string type) =>
        new()
        {
            System = SearchSystem,
            Body = body,
            RingType = type,
            Hotspots = new() { ["Platinum"] = 1 },
        };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"results":[]}""") };
        }
    }

    private sealed class Resolver : IStarSystemResolver
    {
        public Task<IReadOnlyList<StarSystemReference>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<StarSystemReference>>([]);
    }
}
