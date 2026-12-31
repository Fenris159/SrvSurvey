using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class SurfaceSellSearchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhitespaceReferenceRemainsPinnedWithoutRedundantLookup(bool referenceQuoted)
    {
        PlanetaryBodyCriteria criteria = PlanetaryMiningPlan.For(["Diamond"])!;
        var provider = new StubMiningSearchProvider
        {
            Markets = _ =>
                (
                    referenceQuoted
                        ?
                        [
                            StubMiningSearchProvider.Quote("Other", "Port", "Diamond", 200),
                            StubMiningSearchProvider.Quote("Sol", "Port", "Diamond", 100),
                        ]
                        : [StubMiningSearchProvider.Quote("Other", "Port", "Diamond", 200)],
                    "Ardent"
                ),
            Imports = (system, _) => [StubMiningSearchProvider.Quote(system, "Port", "Diamond", 100)],
            BodyPages = query => new MiningPlanetaryBodyPage(
                [
                    StubMiningSearchProvider.Body(query.ReferenceSystem, "1", 0, criteria.BodySubtypes[0]) with
                    {
                        VolcanismType = criteria.VolcanismTypes is { Count: > 0 } ? criteria.VolcanismTypes[0] : "",
                    },
                ],
                false
            ),
        };
        var request = new SurfaceSellSearchRequest("  Sol  ", ["Diamond"])
        {
            ForceIncludeReference = true,
            GroupStationsBySystem = true,
            ResultLimit = 1,
        };
        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            request,
            new RecordingProgress<SurfaceSellSearchProgress>()
        );
        Assert.Equal(SurfaceSellSearchResultKind.Found, result.Kind);
        Assert.Equal("Sol", Assert.Single(result.Matches).System);
        Assert.DoesNotContain(provider.Calls, call => call.Contains("  Sol  ", StringComparison.Ordinal));
        if (referenceQuoted)
        {
            Assert.DoesNotContain("imports Sol", provider.Calls);
        }
        else
        {
            Assert.Contains("imports Sol", provider.Calls);
        }
    }

    [Fact]
    public async Task VolcanismFilterNarrowsMonaziteSearchToMetallicMagma()
    {
        IReadOnlyList<string>? queriedVolcanism = null;
        var provider = new StubMiningSearchProvider
        {
            Markets = _ => ([StubMiningSearchProvider.Quote("Sol", "Port", "Monazite", 500_000)], "Ardent"),
            BodyPages = query =>
            {
                queriedVolcanism = query.VolcanismTypes;
                return new MiningPlanetaryBodyPage(
                    [
                        StubMiningSearchProvider.Body("Sol", "1", 0, "Rocky body") with
                        {
                            VolcanismType = "Major Metallic Magma",
                        },
                        StubMiningSearchProvider.Body("Sol", "2", 0, "Rocky body") with
                        {
                            VolcanismType = "Major Rocky Magma",
                        },
                    ],
                    false
                );
            },
        };
        var request = new SurfaceSellSearchRequest("Sol", ["Monazite"])
        {
            VolcanismTypes = PlanetaryMiningPlan.MetallicMagmaTypes,
            ResultLimit = 1,
        };
        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            request,
            new RecordingProgress<SurfaceSellSearchProgress>()
        );
        Assert.Equal(SurfaceSellSearchResultKind.Found, result.Kind);
        Assert.NotNull(queriedVolcanism);
        Assert.Equal(PlanetaryMiningPlan.MetallicMagmaTypes, queriedVolcanism);
        SurfaceBodyMatch body = Assert.Single(Assert.Single(result.Matches).Bodies);
        Assert.Equal("Sol 1", body.Body.Body);
        Assert.Equal("Major Metallic Magma", body.Body.VolcanismType);
    }

    [Fact]
    public async Task IncompatibleVolcanismFilterReturnsNoBodiesWithoutQueryingProvider()
    {
        int bodyQueries = 0;
        var provider = new StubMiningSearchProvider
        {
            Markets = _ => ([StubMiningSearchProvider.Quote("Sol", "Port", "Monazite", 500_000)], "Ardent"),
            BodyPages = _ =>
            {
                bodyQueries++;
                return new MiningPlanetaryBodyPage([], false);
            },
        };
        var request = new SurfaceSellSearchRequest("Sol", ["Monazite"])
        {
            VolcanismTypes = PlanetaryMiningPlan.SilicateVapourTypes,
            ResultLimit = 1,
        };
        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            request,
            new RecordingProgress<SurfaceSellSearchProgress>()
        );
        Assert.Equal(SurfaceSellSearchResultKind.NoMatchingBodies, result.Kind);
        Assert.Equal(0, bodyQueries);
    }

    [Fact]
    public async Task VolcanismFilterAppliesWhenMaterialHasNoVolcanismCriteria()
    {
        IReadOnlyList<string>? queriedVolcanism = null;
        var provider = new StubMiningSearchProvider
        {
            Markets = _ => ([StubMiningSearchProvider.Quote("Sol", "Port", "Helium", 250_000)], "Ardent"),
            BodyPages = query =>
            {
                queriedVolcanism = query.VolcanismTypes;
                return new MiningPlanetaryBodyPage(
                    [
                        StubMiningSearchProvider.Body("Sol", "1", 0, "Icy body") with
                        {
                            VolcanismType = "Minor Metallic Magma",
                        },
                    ],
                    false
                );
            },
        };
        var request = new SurfaceSellSearchRequest("Sol", ["Helium"])
        {
            VolcanismTypes = PlanetaryMiningPlan.MetallicMagmaTypes,
            ResultLimit = 1,
        };
        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            request,
            new RecordingProgress<SurfaceSellSearchProgress>()
        );
        Assert.Equal(SurfaceSellSearchResultKind.Found, result.Kind);
        Assert.Equal(PlanetaryMiningPlan.MetallicMagmaTypes, queriedVolcanism);
        Assert.Single(Assert.Single(result.Matches).Bodies);
    }
}
