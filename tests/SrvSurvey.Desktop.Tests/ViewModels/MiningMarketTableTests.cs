using System.Globalization;
using System.Net;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class MiningMarketTableTests
{
    [Fact]
    public async Task TheVolumeColumnDescribesTheResultsOnShow()
    {
        using var handler = new MarketHandler();
        using var http = new HttpClient(handler);
        using MiningSearchViewModel model = CreateModel(http);
        model.Destination = 1;
        model.SortCommand.Execute("Volume");

        await model.SearchAllMarketsAsync();
        Assert.Equal([10, 20, 30], model.Markets.Select(market => market.Demand));

        model.TradeMode = "Buy supplies";
        Assert.False(model.MarketsAreForBuying);
        Assert.Equal([10, 20, 30], model.Markets.Select(market => market.Demand));

        await model.SearchAllMarketsAsync();
        Assert.True(model.MarketsAreForBuying);
        Assert.Equal("↑", model.SortIndicators["Volume"]);
        Assert.Equal([1, 2, 3], model.Markets.Select(market => market.Supply));
    }

    [Fact]
    public async Task AnEmptyTableFollowsTheTradeObjective()
    {
        using var http = new HttpClient(new MarketHandler());
        using MiningSearchViewModel model = CreateModel(http);
        model.TradeMode = "Buy supplies";
        Assert.True(model.MarketsAreForBuying);

        await model.SearchAllMarketsAsync();
        model.TradeMode = "Sell mined cargo";
        Assert.True(model.MarketsAreForBuying);

        model.MarketMinimumVolume = 20;
        model.MarketMaximumVolume = 10;
        await model.SearchAllMarketsAsync();
        Assert.Empty(model.Markets);
        Assert.False(model.MarketsAreForBuying);
    }

    internal static MiningSearchViewModel CreateModel(HttpClient http) =>
        new(
            new MiningSearchClient(http),
            new BookmarksViewModel(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())),
            _ => { },
            () => [],
            new Resolver()
        )
        {
            Reference = "Market test",
        };

    internal sealed class MarketHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string updated = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            string[] stations =
            [
                Station("Second", 20, 3, updated),
                Station("Third", 30, 1, updated),
                Station("First", 10, 2, updated),
            ];
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"[{string.Join(",", stations)}]"),
                }
            );
        }

        private static string Station(string name, int demand, int stock, string updated) =>
            $$"""{"systemName":"Market test","stationName":"{{name}}","stationType":"Coriolis","maxLandingPadSize":3,"sellPrice":100,"buyPrice":100,"demand":{{demand}},"stock":{{stock}},"updatedAt":"{{updated}}","distance":1,"commodityName":"platinum"}""";
    }

    private sealed class Resolver : IStarSystemResolver
    {
        public Task<IReadOnlyList<StarSystemReference>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<StarSystemReference>>([]);
    }
}
