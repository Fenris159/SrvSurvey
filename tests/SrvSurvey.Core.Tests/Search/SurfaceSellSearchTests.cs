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

    [Theory]
    [InlineData("Monazite", "Rocky body", "Metallic Magma")]
    [InlineData("Helium", "Rocky Ice world", "Minor Carbon Dioxide Geysers")]
    public async Task NearbyNonVolcanicCandidatesDoNotCrowdOutAPreferredLeadOnTheNextPage(
        string material,
        string subtype,
        string volcanism
    )
    {
        var provider = new StubMiningSearchProvider
        {
            Markets = _ => ([StubMiningSearchProvider.Quote("Sell", "Port", material, 100)], "Ardent"),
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
                        [StubMiningSearchProvider.Body("Lead", "1", 31, subtype) with { VolcanismType = volcanism }],
                        false
                    ),
        };

        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", [material]),
            new RecordingProgress<SurfaceSellSearchProgress>()
        );

        IReadOnlyList<SurfaceBodyMatch> matches = Assert.Single(result.Matches).Bodies;
        Assert.Contains(matches, match => match.Body.Body == "Lead 1");
        Assert.Contains(matches, match => match.Body.Body == "Near 1 1");
        Assert.DoesNotContain(matches, match => match.Body.Body == "Near 30 1");
    }

    [Theory]
    [InlineData("Helium-3", "Icy body", "No volcanism", "HE3")]
    [InlineData("Periclase Dunite", "Rocky body", "Metallic Magma", "PER")]
    public async Task WhiteDwarfSystemBeyondTheFirstPageLeadsWithoutHidingCloserSystems(
        string material,
        string subtype,
        string volcanism,
        string code
    )
    {
        var provider = new StubMiningSearchProvider
        {
            Markets = _ => ([StubMiningSearchProvider.Quote("Sell", "Port", material, 100)], "Ardent"),
            WhiteDwarfSystems = (_, _) => new HashSet<string> { "Dwarf" },
            BodyPages = query =>
                query.SystemNames is { Count: > 0 }
                    ? new MiningPlanetaryBodyPage(
                        [StubMiningSearchProvider.Body("Dwarf", "1", 45, subtype) with { VolcanismType = volcanism }],
                        false
                    )
                    : new MiningPlanetaryBodyPage(
                        Enumerable
                            .Range(1, 30)
                            .Select(i => StubMiningSearchProvider.Body($"Near {i}", "1", i, subtype))
                            .ToArray(),
                        true
                    ),
        };

        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", [material]),
            new RecordingProgress<SurfaceSellSearchProgress>()
        );

        IReadOnlyList<SurfaceBodyMatch> bodies = Assert.Single(result.Matches).Bodies;
        Assert.Equal("Dwarf", bodies[0].Body.System);
        Assert.Equal([code], bodies[0].WhiteDwarfCodes);
        Assert.Equal(
            Enumerable.Range(1, 30).Select(i => $"Near {i}"),
            bodies.Skip(1).Select(match => match.Body.System)
        );
        Assert.All(bodies.Skip(1), match => Assert.Empty(match.WhiteDwarfCodes));
        Assert.Equal(["Dwarf"], provider.BodyQueries[^1].SystemNames);
    }

    [Fact]
    public async Task MixedSearchMarksTheWhiteDwarfMaterialButKeepsDistanceOrder()
    {
        StubMiningSearchProvider provider = WhiteDwarfProvider("Helium-3", "Tritium");
        provider.WhiteDwarfSystems = (_, _) => new HashSet<string> { "Dwarf" };

        IReadOnlyList<SurfaceBodyMatch> bodies = await FindBodiesAsync(provider, "Helium-3", "Tritium");

        Assert.Equal(["Near", "Dwarf"], bodies.Select(match => match.Body.System));
        Assert.Equal(["HE3", "TRI"], bodies[1].Codes.Order());
        Assert.Equal(["HE3"], bodies[1].WhiteDwarfCodes);
        Assert.Single(provider.BodyQueries);
    }

    [Fact]
    public async Task SupplementalWhiteDwarfLeadDoesNotReplaceACloserSystemInAMixedSearch()
    {
        StubMiningSearchProvider provider = WhiteDwarfProvider("Periclase Dunite", "Monazite");
        provider.WhiteDwarfSystems = (_, _) => new HashSet<string> { "Dwarf" };
        provider.BodyPages = query =>
            query.SystemNames is { Count: > 0 }
                ? new MiningPlanetaryBodyPage(
                    [StubMiningSearchProvider.Body("Dwarf", "1", 45) with { VolcanismType = "Metallic Magma" }],
                    false
                )
                : new MiningPlanetaryBodyPage(
                    Enumerable.Range(1, 30).Select(i => StubMiningSearchProvider.Body($"Near {i}", "1", i)).ToArray(),
                    true
                );

        IReadOnlyList<SurfaceBodyMatch> bodies = await FindBodiesAsync(provider, "Periclase Dunite", "Monazite");

        Assert.Equal(
            Enumerable.Range(1, 30).Select(i => $"Near {i}").Append("Dwarf"),
            bodies.Select(match => match.Body.System)
        );
    }

    [Fact]
    public async Task OneWhiteDwarfSystemSuppliesEveryCommodityItBoosts()
    {
        StubMiningSearchProvider provider = WhiteDwarfProvider();
        provider.Markets = _ =>
            (
                [
                    StubMiningSearchProvider.Quote("Sell", "Port", "Helium-3", 200),
                    StubMiningSearchProvider.Quote("Sell", "Port", "Periclase Dunite", 100),
                ],
                "Ardent"
            );
        provider.WhiteDwarfSystems = (_, _) => new HashSet<string> { "Dwarf" };
        provider.BodyPages = query =>
        {
            if (query.SystemNames is not { Count: > 0 })
            {
                return new MiningPlanetaryBodyPage(
                    Enumerable.Range(1, 30).Select(i => StubMiningSearchProvider.Body($"Near {i}", "1", i)).ToArray(),
                    true
                );
            }

            MiningPlanetaryBody body = query.BodySubtypes.Contains("Icy body")
                ? StubMiningSearchProvider.Body("Dwarf", "2", 45, "Icy body")
                : StubMiningSearchProvider.Body("Dwarf", "1", 45) with
                {
                    VolcanismType = "Metallic Magma",
                };
            return new MiningPlanetaryBodyPage([body], false);
        };

        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", ["Helium-3", "Periclase Dunite"]),
            new RecordingProgress<SurfaceSellSearchProgress>()
        );

        SurfaceSellMatch match = Assert.Single(result.Matches);
        Assert.Equal(
            ["HE3", "PER"],
            match.Bodies.Where(body => body.Body.System == "Dwarf").SelectMany(body => body.WhiteDwarfCodes).Order()
        );
        Assert.Equal(200, match.BestViablePrice);
    }

    [Fact]
    public async Task FinalPageWithThirtySystemsNeedsNoSecondBodySearch()
    {
        StubMiningSearchProvider provider = WhiteDwarfProvider("Helium-3");
        provider.WhiteDwarfSystems = (_, _) => new HashSet<string> { "Near 3" };
        provider.BodyPages = _ => new MiningPlanetaryBodyPage(
            Enumerable
                .Range(1, 30)
                .Select(i => StubMiningSearchProvider.Body($"Near {i}", "1", i, "Icy body"))
                .ToArray(),
            false
        );

        IReadOnlyList<SurfaceBodyMatch> bodies = await FindBodiesAsync(provider, "Helium-3");

        Assert.Equal("Near 3", bodies[0].Body.System);
        Assert.Equal(30, bodies.Count);
        Assert.Single(provider.BodyQueries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedWhiteDwarfLookupKeepsTheOrdinaryResults(bool timedOut)
    {
        StubMiningSearchProvider provider = WhiteDwarfProvider("Helium-3");
        provider.WhiteDwarfSystems = (_, _) =>
            throw (timedOut ? new TaskCanceledException("timeout") : new HttpRequestException("offline"));

        IReadOnlyList<SurfaceBodyMatch> bodies = await FindBodiesAsync(provider, "Helium-3");

        Assert.Equal(["Near", "Dwarf"], bodies.Select(match => match.Body.System));
        Assert.All(bodies, match => Assert.Empty(match.WhiteDwarfCodes));
    }

    [Fact]
    public async Task CancelingDuringTheWhiteDwarfLookupCancelsTheSearch()
    {
        using var cancellation = new CancellationTokenSource();
        StubMiningSearchProvider provider = WhiteDwarfProvider("Helium-3");
        provider.WhiteDwarfSystems = (_, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SurfaceSellSearch(provider).FindAsync(
                new SurfaceSellSearchRequest("Sol", ["Helium-3"]),
                new RecordingProgress<SurfaceSellSearchProgress>(),
                cancellation.Token
            )
        );
    }

    [Fact]
    public async Task OtherMaterialsDoNotLookUpWhiteDwarfs()
    {
        StubMiningSearchProvider provider = WhiteDwarfProvider("Tritium");

        Assert.Equal(2, (await FindBodiesAsync(provider, "Tritium")).Count);

        Assert.DoesNotContain(provider.Calls, call => call.StartsWith("white-dwarf", StringComparison.Ordinal));
    }

    private static StubMiningSearchProvider WhiteDwarfProvider(params string[] materials) =>
        new()
        {
            Markets = query =>
                (
                    materials
                        .Select(material => StubMiningSearchProvider.Quote("Sell", "Port", material, 100))
                        .ToArray(),
                    "Ardent"
                ),
            BodyPages = _ => new MiningPlanetaryBodyPage(
                [
                    StubMiningSearchProvider.Body("Near", "1", 5, "Icy body"),
                    StubMiningSearchProvider.Body("Dwarf", "1", 20, "Icy body"),
                ],
                false
            ),
        };

    private static async Task<IReadOnlyList<SurfaceBodyMatch>> FindBodiesAsync(
        StubMiningSearchProvider provider,
        params string[] materials
    )
    {
        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", materials),
            new RecordingProgress<SurfaceSellSearchProgress>()
        );
        return Assert.Single(result.Matches).Bodies;
    }

    [Fact]
    public async Task GroupedAnyKeepsTheBestHeliumMarketWhenAnotherStationPaysMoreForPlatinum()
    {
        var provider = new StubMiningSearchProvider
        {
            PriceReport = new Dictionary<string, MiningCommodityPriceSummary>
            {
                ["Quartz Pyroxenite"] = new("Quartz Pyroxenite", 600_000, 700_000),
                ["Helium"] = new("Helium", 500_000, 600_000),
            },
            Markets = query =>
                (
                    query.Commodity switch
                    {
                        "Helium" =>
                        [
                            StubMiningSearchProvider.Quote("Alpha", "Gas Port", "Helium", 200),
                            StubMiningSearchProvider.Quote("Beta", "Other Port", "Helium", 100),
                        ],
                        "Platinum" => [StubMiningSearchProvider.Quote("Alpha", "Metal Port", "Platinum", 300)],
                        "Quartz Pyroxenite" or "Gold" or "Silver" or "Osmium" or "Monazite" or "Ruby" or "Sapphire" =>
                        [
                            StubMiningSearchProvider.Quote("Alpha", "Gas Port", query.Commodity, 250),
                        ],
                        _ => [],
                    },
                    "Ardent"
                ),
            BodyPages = query => new MiningPlanetaryBodyPage(
                [
                    StubMiningSearchProvider.Body(query.ReferenceSystem, "1", 0, "Metal-rich body") with
                    {
                        VolcanismType = "No volcanism",
                    },
                ],
                false
            ),
        };

        SurfaceSellSearchResult result = await new SurfaceSellSearch(provider).FindAsync(
            new SurfaceSellSearchRequest("Sol", ["Any"]) { GroupStationsBySystem = true, ResultLimit = 1 },
            new RecordingProgress<SurfaceSellSearchProgress>()
        );

        SurfaceSellMatch match = Assert.Single(result.Matches);
        Assert.Equal("Alpha", match.System);
        Assert.Equal("Helium", match.Sell.Commodity);
        Assert.Equal(["Metal Port", "Gas Port"], match.Stations.Select(station => station.Market.Station));
        Assert.Contains(match.Stations[1].Quotes, quote => quote.Commodity == "Helium");
        Assert.Contains("HEL", match.Stations[1].AvailableCodes);
        Assert.DoesNotContain("HEL", Assert.Single(match.Bodies).Codes);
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
