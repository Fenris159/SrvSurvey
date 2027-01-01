using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class SurfaceSellSearchTests
{
    [Theory]
    [InlineData("Periclase Dunite", "Rocky body", "", "PER")]
    [InlineData("Periclase Dunite", "Rocky body", "No volcanism", "PER")]
    [InlineData("Jadeite", "Rocky body", "Metallic Magma", "JAD")]
    [InlineData("Sapphire", "High metal content world", "Silicate Vapour Geysers", "SAP")]
    [InlineData("Ruby", "High metal content world", "No volcanism", "RUB")]
    [InlineData("Diamond", "High metal content world", "", "DIA")]
    [InlineData("Periclase Dunite", "Rocky body", "Minor Silicate Vapour Geysers", "PER")]
    [InlineData("Periclase Dunite", "Rocky body", "Metallic Magma", "PER")]
    [InlineData("Helium-3", "Icy body", "No volcanism", "HE3")]
    [InlineData("Monazite", "Rocky body", "No volcanism", "MON")]
    [InlineData("Alexandrite", "Rocky body", "No volcanism", "ALE")]
    public async Task ObservedCandidatesSurviveTheBodyQueryAndCommodityMatch(
        string material,
        string subtype,
        string volcanism,
        string code
    )
    {
        MiningPlanetaryBody body = StubMiningSearchProvider.Body("Miner", "5 a", 3, subtype) with
        {
            VolcanismType = volcanism,
            Parents = [new MiningBodyParent(7, "Star", "M (Red dwarf) Star")],
        };
        var provider = new StubMiningSearchProvider
        {
            Markets = _ => ([StubMiningSearchProvider.Quote("Sell", "Port", material, 100)], "Ardent"),
            BodyPages = query => new MiningPlanetaryBodyPage(
                query.BodySubtypes.Contains(subtype)
                && (query.VolcanismTypes is not { Count: > 0 } || query.VolcanismTypes.Contains(volcanism))
                    ? [body]
                    : [],
                false
            ),
        };

        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", [material]),
            new RecordingProgress<SurfaceSellSearchProgress>()
        );

        SurfaceBodyMatch match = Assert.Single(Assert.Single(result.Matches).Bodies);
        Assert.Equal("Miner 5 a", match.Body.Body);
        Assert.Equal([code], match.Codes);
    }

    [Fact]
    public async Task NearbyNonVolcanicCandidatesDoNotCrowdOutAMagmaLeadOnTheNextPage()
    {
        var provider = new StubMiningSearchProvider
        {
            Markets = _ => ([StubMiningSearchProvider.Quote("Sell", "Port", "Monazite", 100)], "Ardent"),
            BodyPages = query =>
                query.Page == 0
                    ? new MiningPlanetaryBodyPage(
                        Enumerable
                            .Range(1, 30)
                            .Select(i =>
                                StubMiningSearchProvider.Body($"Near {i}", "1", i) with
                                {
                                    VolcanismType = "No volcanism",
                                }
                            )
                            .ToArray(),
                        true
                    )
                    : new MiningPlanetaryBodyPage(
                        [StubMiningSearchProvider.Body("Magma", "1", 31) with { VolcanismType = "Metallic Magma" }],
                        false
                    ),
        };

        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", ["Monazite"]),
            new RecordingProgress<SurfaceSellSearchProgress>()
        );

        IReadOnlyList<SurfaceBodyMatch> matches = Assert.Single(result.Matches).Bodies;
        Assert.Contains(matches, match => match.Body.Body == "Magma 1");
        Assert.Contains(matches, match => match.Body.Body == "Near 1 1");
        Assert.DoesNotContain(matches, match => match.Body.Body == "Near 30 1");
    }

    [Fact]
    public async Task MixedSearchKeepsHostExceptionsSpecificToTheQuotedCommodityAndBodyClass()
    {
        var provider = new StubMiningSearchProvider
        {
            Markets = _ =>
                (
                    [
                        StubMiningSearchProvider.Quote("Sell", "Port", "Helium-3", 110),
                        StubMiningSearchProvider.Quote("Sell", "Port", "Periclase Dunite", 100),
                    ],
                    "Ardent"
                ),
            BodyPages = _ => new MiningPlanetaryBodyPage(
                [
                    StubMiningSearchProvider.Body("Miner", "1", 1) with
                    {
                        VolcanismType = "No volcanism",
                    },
                    StubMiningSearchProvider.Body("Miner", "2", 2, "Icy body") with
                    {
                        VolcanismType = "No volcanism",
                    },
                    StubMiningSearchProvider.Body("Miner", "3", 3, "Metal-rich body") with
                    {
                        VolcanismType = "Metallic Magma",
                    },
                ],
                false
            ),
        };

        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", ["Helium-3", "Periclase Dunite"]),
            new RecordingProgress<SurfaceSellSearchProgress>()
        );

        Assert.Collection(
            Assert.Single(result.Matches).Bodies,
            rocky => Assert.Equal(["PER"], rocky.Codes),
            icy => Assert.Equal(["HE3"], icy.Codes)
        );
    }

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
}
