using SrvSurvey.Core.Frontier;

namespace SrvSurvey.Core.Tests.Frontier;

public sealed class FrontierCapiSnapshotParserTests
{
    /// <summary>Verifies the website's overlapping profile shape keeps its root-level capabilities and statistics.</summary>
    [Fact]
    public void ParsesWebsiteCommanderFleetAndRootCapabilities()
    {
        const string json = """
            {
              "commander":{"id":123,"name":"Fenris","credits":42,"debt":3,"currentShipId":1,
                "rank":{"combat":1},"stats":[{"name":"wealth","balance":42}]},
              "lastSystem":{"id":1,"name":"Sol"},
              "ship":{"id":1,"name":"cobramkiii"},
              "ships":{"1":{"id":1,"name":"cobramkiii"},"2":{"id":2,"name":"sidewinder"}},
              "capabilities":{"Horizons":true,"AllowCobraMkIV":false}
            }
            """;

        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(json, null, DateTimeOffset.UnixEpoch);

        Assert.Equal("Fenris", snapshot.CommanderName);
        Assert.Equal(42, snapshot.Credits);
        Assert.Equal(3, snapshot.Debt);
        Assert.Equal("Sol", snapshot.LastSystem);
        Assert.Equal(2, snapshot.Ships.Count);
        Assert.Equal("Cobra Mk III", snapshot.CurrentShip!.Type);
        Assert.Equal(["Horizons"], snapshot.Capabilities);
        Assert.Contains(
            snapshot.ProfileData!,
            point => point.Path == "profile.commander.stats[0].balance" && point.Value == "42"
        );
        Assert.Null(snapshot.LastStationDetails);
    }

    /// <summary>A lagging detailed ship must not retain a second current marker after CAPI reports a ship swap.</summary>
    [Fact]
    public void ConflictingCapiShipSnapshotsOnlyMarkTheSelectedFleetShipCurrent()
    {
        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(
            """
            {
              "commander":{"name":"Test","currentShipId":7},
              "ship":{"id":8,"name":"python","shipName":"New ship"},
              "ships":[
                {"id":7,"name":"cobramkiii","shipName":"Old ship"},
                {"id":8,"name":"python","shipName":"New ship"}
              ]
            }
            """,
            null,
            DateTimeOffset.UnixEpoch
        );

        Assert.Equal(2, snapshot.Ships.Count);
        Assert.Equal(8, Assert.Single(snapshot.Ships, ship => ship.IsCurrent).Id);
        Assert.Equal(8, snapshot.CurrentShip!.Id);
    }

    /// <summary>Fleet order cannot substitute for a persistent ship ID, with or without a detailed ship response.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CurrentShipIdDoesNotMatchAnotherShipsArrayPosition(bool detailed)
    {
        string details = detailed ? "\"ship\":{\"id\":1,\"name\":\"cobramkiii\"}," : "";
        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(
            $$"""
            {"commander":{"name":"Test","currentShipId":1},{{details}}
             "ships":[{"id":1,"name":"cobramkiii"},{"id":7,"name":"python"}]}
            """,
            null,
            DateTimeOffset.UnixEpoch
        );

        Assert.Equal(1, Assert.Single(snapshot.Ships, ship => ship.IsCurrent).Id);
        Assert.Equal(1, snapshot.CurrentShip!.Id);
    }

    /// <summary>Verifies that a legacy zero Powerplay rating is distinct from an explicit unpledged journal status.</summary>
    [Fact]
    public void LegacyZeroPowerRatingDoesNotClaimTheCommanderIsUnpledged()
    {
        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(
            """{"commander":{"name":"Test Commander","rank":{"power":0}}}""",
            null,
            DateTimeOffset.UnixEpoch
        );
        Assert.DoesNotContain(snapshot.Ranks, rank => rank.Key == "power" && rank.Name == "None");
    }

    /// <summary>CAPI parsing resolves the new ship identity in both the active ship and stored fleet.</summary>
    [Theory]
    [InlineData("anacondamkii", "Anaconda Mk II")]
    [InlineData("MediumSmuggler01", "Copperhead")]
    public void RecognizesRecentShipsInTheCurrentShipAndFleet(string symbol, string name)
    {
        string profile = ProfileJson.Replace("cobramkiii", symbol, StringComparison.Ordinal);
        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(profile, null, DateTimeOffset.UnixEpoch);
        Assert.Equal(name, snapshot.CurrentShip!.Type);
        Assert.Contains(snapshot.Ships, ship => ship.Type == name);
    }

    [Fact]
    public void ParsesCommanderFleetRanksAndCarrierDetails()
    {
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-29T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );

        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(ProfileJson, CarrierJson, fetchedAt);

        Assert.Equal("Fenris", snapshot.CommanderName);
        Assert.Equal(1_234_567_890, snapshot.Credits);
        Assert.Equal(10_000, snapshot.Debt);
        Assert.Equal("Shinrarta Dezhra", snapshot.LastSystem);
        Assert.Equal("Jameson Memorial", snapshot.LastStation);
        Assert.Equal(2, snapshot.Ships.Count);
        Assert.Equal("Surveyor", snapshot.CurrentShip!.Name);
        Assert.Equal("Cobra Mk III", snapshot.CurrentShip.Type);
        Assert.Equal(42_000_000, snapshot.FleetValue);
        Assert.Equal("Elite", snapshot.Ranks.Single(rank => rank.Key == "explore").Name);
        Assert.Contains("Horizons", snapshot.Capabilities);
        Assert.Equal(100, Assert.Single(snapshot.CommanderReputation!).Score);

        FrontierCarrierSnapshot carrier = Assert.IsType<FrontierCarrierSnapshot>(snapshot.Carrier);
        Assert.Equal("RAV-001", carrier.Callsign);
        Assert.Equal("Raven's Rest", carrier.Name);
        Assert.Equal("Colonia", carrier.System);
        Assert.Equal(900, carrier.Tritium);
        Assert.Equal(1_450, carrier.CapacityUsed);
        Assert.Equal(23_550, carrier.CapacityFree);
        Assert.Equal(25, carrier.Cargo.Single(item => item.Name == "Tritium").Quantity);
        Assert.Equal(2, carrier.Locker.Single(item => item.Name == "Power Regulator").Quantity);
        Assert.Equal(100, Assert.Single(carrier.SellOrders).Quantity);
        Assert.Equal(150, Assert.Single(carrier.BuyOrders).Remaining);
        Assert.Contains("Refuel", carrier.Services);
        Assert.Equal("Honoto", carrier.CurrentJump);
        Assert.Equal(fetchedAt, snapshot.FetchedAt);
    }

    [Fact]
    public void PreservesCommanderMetadataWithoutManufacturingCarrierOwnership()
    {
        const string profile = """
            {
              "commander":{"name":"Drew","rank":{}},
              "ships":[],
              "reputation":{"alliance":"85.5","federation":50}
            }
            """;
        const string carrierEnvelope = """
            {
              "reputation":[
                {"majorFaction":"federation","score":75},
                {"majorFaction":"independent","score":100}
              ],
              "futureAccountMetadata":{"available":true}
            }
            """;

        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(
            profile,
            carrierEnvelope,
            DateTimeOffset.UnixEpoch
        );

        Assert.Null(snapshot.Carrier);
        Assert.Equal(3, snapshot.CommanderReputation!.Count);
        Assert.Equal(75, snapshot.CommanderReputation.Single(item => item.Faction == "Federation").Score);
        Assert.Contains(
            snapshot.CarrierEndpointData!,
            point => point.Path == "fleetcarrier.futureAccountMetadata.available" && point.Value == "Yes"
        );
    }

    [Fact]
    public void ParsesNestedSquadronCarrierFromSquadronEndpoint()
    {
        const string squadron = """
            {
              "timestamp":"2026-09-18T12:00:00Z",
              "name":"Raven Wing",
              "squadronCarrier":{
                "name":{"callsign":"SQD-001","vanityName":"526176656E27732052657374"},
                "currentStarSystem":"Synuefai CX-V c18-6",
                "fuel":420,
                "finance":{"bankBalance":1000000},
                "cargo":[{"commodity":"steel","locName":"Steel","qty":12,"value":0}]
              }
            }
            """;

        FrontierCarrierEndpointSnapshot endpoint = FrontierCapiSnapshotParser.ParseSquadronEndpoint(
            squadron,
            DateTimeOffset.UnixEpoch
        );

        FrontierCarrierSnapshot carrier = Assert.IsType<FrontierCarrierSnapshot>(endpoint.Carrier);
        Assert.Equal("SQD-001", carrier.Callsign);
        Assert.Equal("Synuefai CX-V c18-6", carrier.System);
        Assert.Equal(420, carrier.Tritium);
        Assert.Equal(12, carrier.Cargo.Single(item => item.Name == "Steel").Quantity);
        Assert.Contains(endpoint.DataPoints, point => point.Path.StartsWith("squadron.", StringComparison.Ordinal));
        Assert.Contains(
            endpoint.DataPoints,
            point => point.Path == "squadron.squadronCarrier.fuel" && point.Value == "420"
        );
        Assert.Equal(
            endpoint.DataPoints.Count,
            endpoint.DataPoints.Select(point => point.Path).Distinct(StringComparer.Ordinal).Count()
        );
    }

    [Fact]
    public void SupportsIdKeyedShipAndOrderObjects()
    {
        const string profile = """
            {
              "commander":{"name":"Drew","currentShipId":7,"rank":{}},
              "ships":{"7":{"id":7,"name":"sidewinder","value":{"total":32000}}},
              "lastSystem":{"name":"Sol"}
            }
            """;
        const string carrier = """
            {
              "name":{"callsign":"ABC-123"},
              "orders":{"onfootmicroresources":{"sales":{"9":{"name":"healthmonitor","locName":"Health Monitor","stock":3,"price":4200}}}}
            }
            """;

        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(profile, carrier, DateTimeOffset.UnixEpoch);

        Assert.Equal("Sidewinder", Assert.Single(snapshot.Ships).Type);
        FrontierMarketOrderSnapshot sale = Assert.Single(snapshot.Carrier!.SellOrders);
        Assert.Equal("Health Monitor", sale.Name);
        Assert.Equal("Microresource", sale.Category);
    }

    [Fact]
    public void ParsesObjectShapedCarrierCurrentJumpDefensively()
    {
        const string profile = """
            {"commander":{"name":"Drew","rank":{}},"ships":[]}
            """;
        const string carrier = """
            {
              "name":{"callsign":"ABC-123"},
              "itinerary":{"currentJump":{"starsystem":"Honoto"}}
            }
            """;

        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(profile, carrier, DateTimeOffset.UnixEpoch);

        Assert.Equal("Honoto", snapshot.Carrier!.CurrentJump);
    }

    [Fact]
    public void ParsesDetailedShipLocationAndPreservesEveryProfileScalar()
    {
        const string profile = """
            {
              "commander":{"id":88,"name":"Drew","currentShipId":7,"rank":{}},
              "lastSystem":{"id":12,"systemaddress":34,"name":"Sol","allegiance":"federation"},
              "lastStarport":{"id":56,"name":"Galileo","faction":"federation","services":{"shipyard":"ok"}},
              "ship":{
                "id":7,"name":"sidewinder","shipName":"Pathfinder","alive":true,
                "cockpitBreached":false,"oxygenRemaining":421.5,
                "value":{"total":32000,"hull":10000,"modules":20000,"cargo":2000},
                "health":{"hull":950000,"shield":0.8,"integrity":0.9,"paintwork":62060,"shieldup":true},
                "starsystem":{"name":"Sol","id":12,"systemaddress":34},
                "station":{"name":"Galileo","id":56},
                "modules":{"mainengines":{"module":{"id":101,"name":"int_engine_size2_class1","value":9000,"health":0.99,"on":true,"priority":1},"engineer":{"engineerName":"Felicity Farseer","recipeName":"engine_tuned","recipeLevel":3},"specialModifications":{"effect":"drag drives"}}},
                "launchBays":{"fighter1":{"name":"empire_fighter","loadoutName":"Aegis F","rebuilds":5}}
              },
              "customFutureField":{"nested":1234}
            }
            """;

        FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(profile, null, DateTimeOffset.UnixEpoch);

        Assert.Equal(88, snapshot.CommanderId);
        Assert.Equal("Federation", snapshot.LastSystemDetails!.Allegiance);
        Assert.Contains("Shipyard", snapshot.LastStationDetails!.Services);
        FrontierShipSnapshot ship = Assert.IsType<FrontierShipSnapshot>(snapshot.CurrentShip);
        Assert.Equal(95, ship.HullHealth);
        Assert.Equal(6.206, ship.Paintwork);
        Assert.Equal(34, ship.SystemAddress);
        FrontierShipModuleSnapshot module = Assert.Single(ship.Modules!);
        Assert.Equal("Felicity Farseer", module.Engineer);
        Assert.Equal("int_engine_size2_class1", module.InternalName);
        Assert.Equal(5, Assert.Single(ship.LaunchBays!).Rebuilds);
        Assert.Contains(
            snapshot.ProfileData!,
            point => point.Path == "profile.customFutureField.nested" && point.Value == "1234"
        );
    }

    [Fact]
    public void ParsesMarketShipyardAndAllEndpointScalars()
    {
        const string market = """
            {
              "id":128,"name":"Jameson Memorial","outpostType":"starport",
              "imported":["gold"],"exported":["tea"],"prohibited":["slaves"],
              "services":{"commodities":"ok","blackmarket":"unavailable"},
              "economies":{"hightech":{"id":4,"name":"High Tech","proportion":0.75}},
              "commodities":[{"id":42,"categoryName":"metals","locName":"Gold","buyPrice":100,"sellPrice":90,"meanPrice":95,"demandBracket":2,"stockBracket":3,"stock":50,"demand":200,"statusFlags":["Rare"]}],
              "futureMarketValue":true
            }
            """;
        const string shipyard = """
            {
              "id":128,"name":"Jameson Memorial","outpostType":"starport",
              "services":{"shipyard":"ok","outfitting":"ok"},
              "modules":[{"id":4,"category":"utility","locName":"Heat Sink Launcher","cost":3500,"stock":7,"sku":"ELITE_HORIZONS_V_PLANETARY_LANDINGS"}],
              "ships":{"shipyard_list":{"1":{"id":1,"name":"sidewinder","basevalue":32000,"stock":-1,"sku":""}}},
              "futureShipyardValue":"available"
            }
            """;
        var fetchedAt = DateTimeOffset.Parse(
            "2026-07-29T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );

        FrontierMarketSnapshot parsedMarket = FrontierCapiSnapshotParser.ParseMarket(market, fetchedAt);
        FrontierShipyardSnapshot parsedShipyard = FrontierCapiSnapshotParser.ParseShipyard(shipyard, fetchedAt);

        Assert.Equal("Starport", parsedMarket.OutpostType);
        Assert.Equal("Gold", Assert.Single(parsedMarket.Commodities).Name);
        Assert.Equal(0.75, Assert.Single(parsedMarket.Economies).Proportion);
        Assert.Contains(
            parsedMarket.DataPoints!,
            point => point.Path == "market.futureMarketValue" && point.Value == "Yes"
        );
        Assert.Equal("Heat Sink Launcher", Assert.Single(parsedShipyard.Modules).Name);
        Assert.Equal("Sidewinder", Assert.Single(parsedShipyard.Ships).Name);
        Assert.Contains(
            parsedShipyard.DataPoints!,
            point => point.Path == "shipyard.futureShipyardValue" && point.Value == "available"
        );
    }

    [Fact]
    public void ParsesCommunityGoalProgressDescriptionAndCommanderStanding()
    {
        const string communityGoals = """
            {
              "active":[{
                "CGID":321,"Title":"Deliver medicines","Description":"Support the relief effort.",
                "Objective":"Deliver Basic Medicines","Reward":"Global rewards",
                "SystemName":"Sol","MarketName":"Galileo","Expiry":"2026-08-01T12:00:00Z",
                "CurrentTotal":5000,"TargetTotal":10000,"PlayerContribution":250,
                "NumContributors":40,"TierReached":"Tier 2","PlayerPercentileBand":25,
                "Bonus":1500000,"TopRankSize":10,"PlayerInTopRank":false,
                "futureGoalField":"retained"
              }]
            }
            """;

        FrontierCommunityGoalSnapshot goal = Assert.Single(
            FrontierCapiSnapshotParser.ParseCommunityGoals(communityGoals)
        );

        Assert.Equal(321, goal.Id);
        Assert.Equal("Support the relief effort.", goal.Description);
        Assert.Equal(5_000, goal.CurrentTotal);
        Assert.Equal(10_000, goal.TargetTotal);
        Assert.Equal(250, goal.PlayerContribution);
        Assert.Equal(25, goal.PlayerPercentile);
        Assert.True(goal.HasPlayerContributionData);
        Assert.True(goal.HasContributorData);
        Assert.Contains(goal.DataPoints!, point => point.Path == "goal.futureGoalField" && point.Value == "retained");
    }

    [Fact]
    public void ParsesCurrentCapiCommunityGoalAliasesAndBriefing()
    {
        const string communityGoals = """
            {
              "activeCommunityGoals":[{
                "id":855,
                "title":"Carcosa Calls for Assistance",
                "expiry":"2026-08-06 10:00:00",
                "market_name":"Robardin Rock",
                "starsystem_name":"Carcosa",
                "activityType":"tradelist",
                "target_qty":34500000,
                "qty":1971753,
                "objective":"Curated Commodity Package",
                "news":"Carcosa Calls for Assistance\n\nDuplicate news copy.\n\n{{top5}}",
                "bulletin":"Colonia Council is calling on pilots.\n\n- Credits and a cargo rack."
              }]
            }
            """;

        FrontierCommunityGoalSnapshot goal = Assert.Single(
            FrontierCapiSnapshotParser.ParseCommunityGoals(communityGoals)
        );

        Assert.Equal(855, goal.Id);
        Assert.Equal("Robardin Rock", goal.Market);
        Assert.Equal("Carcosa", goal.System);
        Assert.Equal("tradelist", goal.ActivityType);
        Assert.Equal(34_500_000, goal.TargetTotal);
        Assert.Equal(1_971_753, goal.CurrentTotal);
        Assert.Equal("Colonia Council is calling on pilots.\n\n- Credits and a cargo rack.", goal.Description);
        Assert.DoesNotContain("{{top5}}", goal.Description);
        Assert.False(goal.HasPlayerContributionData);
        Assert.False(goal.HasContributorData);
    }

    [Fact]
    public void ParsesEveryGoalInCurrentCapiActiveArray()
    {
        const string communityGoals = """
            {
              "activeCommunityGoals":[
                {"id":855,"title":"Carcosa","expiry":"2026-08-06 10:00:00"},
                {"id":856,"title":"Einheriar","expiry":"2026-08-06 10:00:00"},
                {"id":857,"title":"Randgnid","expiry":"2026-08-06 10:00:00"}
              ]
            }
            """;

        IReadOnlyList<FrontierCommunityGoalSnapshot> goals = FrontierCapiSnapshotParser.ParseCommunityGoals(
            communityGoals
        );

        Assert.Equal(3, goals.Count);
        Assert.Equal([855, 856, 857], goals.Select(goal => goal.Id));
    }

    [Fact]
    public void RejectsProfileWithoutCommanderIdentity()
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            FrontierCapiSnapshotParser.Parse("{\"commander\":{}}", null, DateTimeOffset.UnixEpoch)
        );

        Assert.Contains("commander name", exception.Message);
    }

    private const string ProfileJson = """
        {
          "commander": {
            "name": "Fenris",
            "credits": 1234567890,
            "debt": 10000,
            "docked": true,
            "alive": true,
            "currentShipId": 7,
            "rank": {"combat":3,"trade":7,"explore":8,"exobiologist":6},
            "capabilities": {"horizons":true,"cobraMkIV":false}
          },
          "lastSystem": {"name":"Shinrarta Dezhra"},
          "lastStarport": {"name":"Jameson Memorial"},
          "ship": {
            "id":7,
            "name":"cobramkiii",
            "shipName":"Surveyor",
            "value":{"total":12000000},
            "health":{"hull":0.95,"shield":1.0},
            "starsystem":{"name":"Shinrarta Dezhra"},
            "station":{"name":"Jameson Memorial"}
          },
          "ships": [
            {"id":7,"name":"cobramkiii","shipName":"Surveyor","value":{"total":12000000},"starsystem":{"name":"Shinrarta Dezhra"},"station":{"name":"Jameson Memorial"}},
            {"id":9,"name":"anaconda","shipName":"Long View","value":{"total":30000000},"starsystem":{"name":"Colonia"},"station":{"name":"Jaques Station"}}
          ]
        }
        """;

    private const string CarrierJson = """
        {
          "name": {
            "callsign":"RAV-001",
            "filteredVanityName":"526176656e27732052657374"
          },
          "currentStarSystem":"Colonia",
          "state":"normalOperation",
          "dockingAccess":"squadronfriends",
          "fuel":900,
          "capacity": {
            "shipPacks":500,
            "cargoForSale":200,
            "cargoNotForSale":750,
            "freeSpace":23550,
            "microresourceCapacityTotal":1000
          },
          "finance": {
            "bankBalance":5000000000,
            "bankReservedBalance":20000000,
            "maintenance":18500000
          },
          "marketFinances": {
            "cargoTotalValue":70000000,
            "allTimeProfit":123000000,
            "balanceAllocForPurchaseOrders":45000000
          },
          "itinerary": {
            "totalDistanceJumpedLY":1420,
            "currentJump":"Honoto"
          },
          "cargo": [
            {"commodity":"tritium","locName":"Tritium","qty":20,"value":1000000},
            {"commodity":"tritium","locName":"Tritium","qty":5,"value":250000}
          ],
          "orders": {
            "commodities": {
              "sales":[{"name":"Gold","stock":100,"price":50000}],
              "purchases":[{"name":"Silver","total":200,"outstanding":150,"price":40000}]
            }
          },
          "carrierLocker": {
            "assets":[{"name":"powerregulator","locName":"Power Regulator","quantity":2}]
          },
          "servicesCrew": {"refuel":{"status":"ok"},"repair":{"status":"ok"}}
          ,"reputation": [
            {"majorFaction":"federation","score":100}
          ]
        }
        """;
}
