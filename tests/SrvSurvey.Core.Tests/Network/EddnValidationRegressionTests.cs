using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Network;

namespace SrvSurvey.Core.Tests.Network;

[Trait("Category", "JournalUploadScenario")]
public sealed class EddnValidationRegressionTests
{
    /// <summary>Public criminal-system data survives journal sanitization while personal legal status is removed.</summary>
    [Theory]
    [InlineData("$GALAXY_MAP_SECURITY_low_criminal;")]
    [InlineData("$GALAXY_MAP_SECURITY_medium_criminal;")]
    [InlineData("$GALAXY_MAP_SECURITY_high_criminal;")]
    [InlineData("$GALAXY_MAP_INFO_state_lawless;")]
    public void CriminalSecurityValuesArePublishedWithoutPersonalBounties(string security)
    {
        JObject raw = Station("FSDJump", 128000001);
        raw["SystemGovernment"] = "$government_Anarchy;";
        raw["SystemGovernment_Localised"] = "Criminal";
        raw["SystemSecurity"] = security;
        raw["Wanted"] = true;
        raw["Bounty"] = 20000;
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(raw, Context(), out EddnPreparedMessage? prepared, out string reason),
            reason
        );
        Assert.Equal("https://eddn.edcd.io/schemas/journal/1", prepared!.schemaRef);
        Assert.Equal(security, prepared.message.Value<string>("SystemSecurity"));
        Assert.Equal("$government_Anarchy;", prepared.message.Value<string>("SystemGovernment"));
        Assert.Null(prepared.message["SystemGovernment_Localised"]);
        Assert.Null(prepared.message["Wanted"]);
        Assert.Null(prepared.message["Bounty"]);
    }

    /// <summary>Commander crime events are not among EDDN's supported public journal messages.</summary>
    [Theory]
    [InlineData("CommitCrime")]
    [InlineData("CrimeVictim")]
    [InlineData("CrimeConfirm")]
    [InlineData("CrimeBountyPayoff")]
    [InlineData("ShipTargeted")]
    public void PersonalLawAndDisorderEventsAreNotPublished(string eventName)
    {
        Assert.False(EddnMessageSanitizer.tryBuildJournal(Station(eventName, 128000001), Context(), out _, out _));
    }

    [Theory]
    [InlineData("Location")]
    [InlineData("Docked")]
    [InlineData("DockingGranted")]
    [InlineData("DockingDenied")]
    public void TemporaryOperationsStationsAreExcludedFromGalaxyPublication(string eventName)
    {
        JObject raw = Station(eventName, 127000512);
        Assert.False(EddnMessageSanitizer.tryBuildJournal(raw, Context(), out _, out string reason));
        Assert.Contains("temporary", reason);
    }

    [Theory]
    [InlineData(126999999, true)]
    [InlineData(127000000, false)]
    [InlineData(127999999, false)]
    [InlineData(128000000, true)]
    public void TemporaryMarketRangeDoesNotExcludePersistentStations(long marketId, bool expected)
    {
        Assert.Equal(
            expected,
            EddnMessageSanitizer.tryBuildJournal(Station("Docked", marketId), Context(), out _, out _)
        );
    }

    [Fact]
    public void CodexUsesKnownStatusNameWhenJournalBodyContextIsUnavailable()
    {
        var context = new EddnMessageContext(Location(), true, true, "Test A 2");
        JObject raw = Codex();
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(raw, context, out EddnPreparedMessage? prepared, out string reason),
            reason
        );
        Assert.Equal("Test A 2", prepared!.message.Value<string>("BodyName"));
        Assert.Null(prepared.message["BodyID"]);
    }

    [Theory]
    [InlineData("Market")]
    [InlineData("Outfitting")]
    [InlineData("Shipyard")]
    [InlineData("FCMaterials")]
    public void TemporaryStationCompanionFilesAreNotPublished(string eventName)
    {
        Assert.False(
            EddnMessageSanitizer.tryBuildCompanion(Station(eventName, 127000512), Context(), out _, out string reason)
        );
        Assert.Contains("temporary", reason);
    }

    [Fact]
    public void CodexKeepsExplicitBodyIdInsteadOfCombiningItWithAnotherBodyName()
    {
        JObject raw = Codex();
        raw["BodyID"] = 9;
        var context = new EddnMessageContext(Location(), true, true, "Test A 1", "Test A 1", 4);
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(raw, context, out EddnPreparedMessage? prepared, out string reason),
            reason
        );
        Assert.Equal(9, prepared!.message.Value<int>("BodyID"));
        Assert.Null(prepared.message["BodyName"]);
    }

    [Theory]
    [InlineData("Log")]
    [InlineData("Sample")]
    public void OrganicScansUseTheirLiveSchemaAndMatchingSurfaceCoordinates(string scanType)
    {
        JObject raw = Organic(scanType);
        var status = new EliteStatus
        {
            Timestamp = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero),
            BodyName = "Test A 1",
            Latitude = 12.5,
            Longitude = -43.25,
            Flags = StatusFlags.HasLatLong,
        };
        EddnMessageContext context = Context() with
        {
            statusBodyName = "Test A 1",
            trackedBodyName = "Test A 1",
            trackedBodyId = 4,
            status = status,
        };
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(raw, context, out EddnPreparedMessage? prepared, out string reason),
            reason
        );
        Assert.Equal("https://eddn.edcd.io/schemas/scanorganic/1", prepared!.schemaRef);
        Assert.Equal(4, prepared.message.Value<int>("BodyID"));
        Assert.Null(prepared.message["Body"]);
        Assert.Equal("Test A 1", prepared.message.Value<string>("BodyName"));
        Assert.Equal(12.5, prepared.message.Value<double>("Latitude"));
        Assert.Equal(-43.25, prepared.message.Value<double>("Longitude"));
        Assert.Equal("$Genus_Name;", prepared.message.Value<string>("Genus"));
        Assert.Null(prepared.message["Genus_Localised"]);
    }

    [Theory]
    [InlineData("Analyse", 123)]
    [InlineData("Log", 999)]
    public void OrganicAnalysisAndMismatchedSystemsAreNotPublished(string scanType, long systemAddress)
    {
        JObject raw = Organic(scanType);
        raw["SystemAddress"] = systemAddress;
        Assert.False(EddnMessageSanitizer.tryBuildJournal(raw, Context(), out _, out _));
    }

    [Fact]
    public void OrganicScansNeverBorrowCoordinatesFromAnotherBody()
    {
        EddnMessageContext context = Context() with
        {
            statusBodyName = "Test A 2",
            trackedBodyName = "Test A 2",
            trackedBodyId = 9,
            status = new EliteStatus
            {
                BodyName = "Test A 2",
                Latitude = 1,
                Longitude = 2,
                Flags = StatusFlags.HasLatLong,
            },
        };
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                Organic("Log"),
                context,
                out EddnPreparedMessage? prepared,
                out string reason
            ),
            reason
        );
        Assert.Equal(4, prepared!.message.Value<int>("BodyID"));
        Assert.Null(prepared.message["BodyName"]);
        Assert.Null(prepared.message["Latitude"]);
        Assert.Null(prepared.message["Longitude"]);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(20, 20)]
    public void OutfittingPublishesModuleIdentityAndBothPrices(int? mercCoins, int expectedCoins)
    {
        JObject raw = Station("Outfitting", 128000123);
        var module = new JObject
        {
            ["id"] = 128049271,
            ["Name"] = "Int_CargoRack_Size2_Class1",
            ["BuyPrice"] = 3250,
        };
        if (mercCoins.HasValue)
        {
            module["BuyMercCoinsPrice"] = mercCoins.Value;
        }
        raw["Items"] = new JArray(module);
        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(
                raw,
                Context(),
                out EddnPreparedMessage? prepared,
                out string reason
            ),
            reason
        );
        Assert.Equal("https://eddn.edcd.io/schemas/outfitting/3", prepared!.schemaRef);
        JObject item = Assert.IsType<JObject>(Assert.Single(prepared.message["modules"]!));
        Assert.Equal(128049271, item.Value<int>("id"));
        Assert.Equal("Int_CargoRack_Size2_Class1", item.Value<string>("Name"));
        Assert.Equal(3250, item.Value<int>("BuyPrice"));
        Assert.Equal(expectedCoins, item.Value<int>("BuyMercCoinsPrice"));
    }

    [Fact]
    public void DockedNeverAddsBodyOrBodyTypeEvenWithActiveBodyContext()
    {
        var raw = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Docked","StarSystem":"Test A","SystemAddress":123,"StationName":"Test Port","MarketID":128000123}
            """
        );
        EddnMessageContext context = Context() with
        {
            statusBodyName = "Test A 1",
            trackedBodyName = "Test A 1",
            trackedBodyId = 4,
        };

        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(raw, context, out EddnPreparedMessage? prepared, out string reason),
            reason
        );
        Assert.Equal("https://eddn.edcd.io/schemas/journal/1", prepared!.schemaRef);
        Assert.False(prepared.message.ContainsKey("Body"));
        Assert.False(prepared.message.ContainsKey("BodyType"));
        Assert.Equal([1.5, -2.0, 3.0], prepared.message["StarPos"]!.Values<double>());
    }

    [Fact]
    public void GenericJournalStripsDisallowedKeysAndRecursivePersonalData()
    {
        var raw = JObject.Parse(
            """
            {
              "timestamp": "2026-11-17T12:00:00Z",
              "event": "FSDJump",
              "StarSystem": "Test A",
              "StarPos": [1.5, -2, 3],
              "SystemAddress": 123,
              "ActiveFine": true,
              "CockpitBreach": false,
              "BoostUsed": 1,
              "FuelLevel": 18.5,
              "FuelUsed": 3.2,
              "JumpDist": 42.1,
              "Latitude": 12.5,
              "Longitude": -43.25,
              "Wanted": true,
              "IsNewEntry": true,
              "NewTraitsDiscovered": true,
              "Traits": ["$Trait;"],
              "VoucherAmount": 50000,
              "FID": "F123",
              "Commander": "Drew",
              "Credits": 1000000,
              "Loan": 0,
              "ShipID": 7,
              "ShipName": "Surveyor",
              "ShipIdent": "SRV-1",
              "FuelCapacity": 32.0,
              "Reputation": 50.0,
              "Bounty": 100,
              "NullField": null,
              "NullArray": [null, "ok"],
              "Factions": [
                {
                  "Name": "Test Faction",
                  "MyReputation": 75.0,
                  "HomeSystem": "Sol",
                  "HappiestSystem": true,
                  "SquadronFaction": true,
                  "Extra": { "Bounty": 250, "Commander": "Hidden", "Keep": "yes" }
                }
              ]
            }
            """
        );

        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(raw, Context(), out EddnPreparedMessage? prepared, out string reason),
            reason
        );
        JObject message = prepared!.message;
        foreach (
            string stripped in new[]
            {
                "ActiveFine",
                "CockpitBreach",
                "BoostUsed",
                "FuelLevel",
                "FuelUsed",
                "JumpDist",
                "Latitude",
                "Longitude",
                "Wanted",
                "IsNewEntry",
                "NewTraitsDiscovered",
                "Traits",
                "VoucherAmount",
                "FID",
                "Commander",
                "Credits",
                "Loan",
                "ShipID",
                "ShipName",
                "ShipIdent",
                "FuelCapacity",
                "Reputation",
                "Bounty",
                "NullField",
            }
        )
        {
            Assert.False(message.ContainsKey(stripped), $"Expected '{stripped}' to be removed.");
        }

        Assert.Equal(["ok"], message["NullArray"]!.Values<string>());
        JObject faction = Assert.IsType<JObject>(Assert.Single(message["Factions"]!));
        Assert.Null(faction["MyReputation"]);
        Assert.Null(faction["HomeSystem"]);
        Assert.Null(faction["HappiestSystem"]);
        Assert.Null(faction["SquadronFaction"]);
        Assert.Null(faction["Extra"]!["Bounty"]);
        Assert.Null(faction["Extra"]!["Commander"]);
        Assert.Equal("yes", faction["Extra"]!.Value<string>("Keep"));
    }

    [Fact]
    public void MarketIdHandlesNoMarketSentinelInvalidValuesAndLargeIntegersWithoutThrowing()
    {
        var noMarketDocked = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Docked","StarSystem":"Test A","SystemAddress":123,"StationName":"No Market Port","MarketID":18446744073709551615}
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                noMarketDocked,
                Context(),
                out EddnPreparedMessage? docked,
                out string reason
            ),
            reason
        );
        Assert.Contains("18446744073709551615", docked!.message.ToString(Newtonsoft.Json.Formatting.None));

        var noMarketCompanion = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Market","StarSystem":"Test A","StationName":"No Market Port","MarketID":18446744073709551615,"Items":[]}
            """
        );
        Assert.False(EddnMessageSanitizer.tryBuildCompanion(noMarketCompanion, Context(), out _, out _));

        foreach (string badMarketId in new[] { "0", "-579228928", "\"not-an-int\"", "9999999999999999999999999999" })
        {
            var raw = JObject.Parse(
                $$"""
                {"timestamp":"2026-11-17T12:00:00Z","event":"DockingGranted","MarketID":{{badMarketId}},"StationName":"Test Port","LandingPad":1}
                """
            );
            Assert.False(EddnMessageSanitizer.tryBuildJournal(raw, Context(), out _, out _));
        }

        Assert.Equal(
            new MarketIdInfo(MarketIdStatus.Valid, 42),
            EddnMessageSanitizer.ReadMarketId(new JObject { ["marketId"] = 42 })
        );
        Assert.Equal(
            new MarketIdInfo(MarketIdStatus.Valid, 42),
            EddnMessageSanitizer.ReadMarketId(new JObject { ["MarketID"] = 42UL })
        );
        Assert.Equal(
            new MarketIdInfo(MarketIdStatus.NoMarketSentinel),
            EddnMessageSanitizer.ReadMarketId(new JObject { ["MarketID"] = ulong.MaxValue })
        );
        Assert.Equal(
            new MarketIdInfo(MarketIdStatus.Valid, 99),
            EddnMessageSanitizer.ReadMarketId(
                new JObject { ["MarketID"] = new JValue(new System.Numerics.BigInteger(99)) }
            )
        );
        Assert.Equal(
            new MarketIdInfo(MarketIdStatus.NoMarketSentinel),
            EddnMessageSanitizer.ReadMarketId(
                new JObject { ["MarketID"] = new JValue(new System.Numerics.BigInteger(ulong.MaxValue)) }
            )
        );
        Assert.Equal(
            new MarketIdInfo(MarketIdStatus.Missing),
            EddnMessageSanitizer.ReadMarketId(new JObject { ["MarketID"] = JValue.CreateNull() })
        );
    }

    [Fact]
    public void StarPositionAllowsSolOriginAndRejectsNonSolOriginAndNonFiniteCoordinates()
    {
        var nonSolOrigin = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"FSDJump","StarSystem":"Not Sol","SystemAddress":123,"StarPos":[0,0,0]}
            """
        );
        Assert.Null(EddnMessageSanitizer.getLocation(nonSolOrigin));

        var solOrigin = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0]}
            """
        );
        EddnLocationContext? sol = EddnMessageSanitizer.getLocation(solOrigin);
        Assert.NotNull(sol);
        Assert.Equal("Sol", sol.systemName);

        var shortStarPos = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[1,2]}
            """
        );
        Assert.Null(EddnMessageSanitizer.getLocation(shortStarPos));

        var nonNumericStarPos = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":["x",2,3]}
            """
        );
        Assert.Null(EddnMessageSanitizer.getLocation(nonNumericStarPos));

        Assert.False(EddnMessageSanitizer.IsValidStarPosition("Test A", [double.NaN, 1, 2]));
        Assert.False(EddnMessageSanitizer.IsValidStarPosition("Test A", [0, 0, 0]));
        Assert.True(EddnMessageSanitizer.IsValidStarPosition("Sol", [0, 0, 0]));

        // Invalid raw StarPos on a journal/1 event is replaced with validated location coordinates.
        var badRawStarPos = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[0,0,0]}
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                badRawStarPos,
                Context(),
                out EddnPreparedMessage? repaired,
                out string reason
            ),
            reason
        );
        Assert.Equal([1.5, -2.0, 3.0], repaired!.message["StarPos"]!.Values<double>());

        // Non-Sol [0,0,0] context location is rejected for both journal and signal batches.
        var badContext = new EddnMessageContext(new EddnLocationContext("Not Sol", 123, [0, 0, 0]), true, true);
        Assert.False(EddnMessageSanitizer.tryBuildJournal(nonSolOrigin, badContext, out _, out _));
        Assert.False(
            EddnMessageSanitizer.tryBuildSignalBatch(
                [
                    JObject.Parse(
                        """{"timestamp":"2026-11-17T12:00:00Z","event":"FSSSignalDiscovered","SystemAddress":123,"SignalName":"Sig"}"""
                    ),
                ],
                badContext.location,
                true,
                true,
                out _,
                out _
            )
        );
    }

    [Fact]
    public void CommodityFiltersDronesDeduplicatesAndValidatesBrackets()
    {
        var market = JObject.Parse(
            """
            {
              "timestamp": "2026-11-17T12:00:00Z",
              "event": "Market",
              "MarketID": 128000123,
              "StationName": "Test Port",
              "StationType": "Orbis",
              "StarSystem": "Test A",
              "Items": [
                {"Name":"$drones_name;","MeanPrice":101,"BuyPrice":101,"Stock":100,"StockBracket":2,"SellPrice":0,"Demand":0,"DemandBracket":0},
                {"Name":"$gold_name;","MeanPrice":100,"BuyPrice":90,"Stock":10,"StockBracket":4,"SellPrice":80,"Demand":0,"DemandBracket":0},
                {"Name":"$gold_name;","MeanPrice":100,"BuyPrice":90,"Stock":10,"StockBracket":"","SellPrice":80,"Demand":0,"DemandBracket":0},
                {"Name":"GOLD","MeanPrice":105,"BuyPrice":95,"Stock":12,"StockBracket":2,"SellPrice":85,"Demand":0,"DemandBracket":0},
                {"Name":"$silver_name;","MeanPrice":50,"BuyPrice":40,"Stock":5,"StockBracket":3,"SellPrice":30,"Demand":1,"DemandBracket":"bad"},
                {"Name":"$cobalt_name;","MeanPrice":50,"BuyPrice":40,"Stock":5,"StockBracket":null,"SellPrice":30,"Demand":1,"DemandBracket":1}
              ]
            }
            """
        );

        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(
                market,
                Context(),
                out EddnPreparedMessage? prepared,
                out string reason
            ),
            reason
        );
        JObject commodity = Assert.IsType<JObject>(Assert.Single((JArray)prepared!.message["commodities"]!));
        Assert.Equal("gold", commodity.Value<string>("name"));
        Assert.Equal(string.Empty, commodity.Value<string>("stockBracket"));
        Assert.Equal(0, commodity.Value<int>("demandBracket"));
    }

    [Fact]
    public void OutfittingNormalizesArmourEnforcesRegexAndSortsModulesDeterministically()
    {
        JObject raw = Station("Outfitting", 128000123);
        raw["Items"] = JArray.Parse(
            """
            [
              {"id":200,"Name":"sidewinder_armour_grade1","BuyPrice":1000},
              {"id":100,"Name":"sidewinder_armour_grade1","BuyPrice":1000},
              {"id":300,"Name":"hpt_beamlaser_fixed_small","BuyPrice":500},
              {"id":400,"Name":"armour_missing_prefix","BuyPrice":500}
            ]
            """
        );

        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(
                raw,
                Context(),
                out EddnPreparedMessage? prepared,
                out string reason
            ),
            reason
        );
        Assert.Equal("https://eddn.edcd.io/schemas/outfitting/3", prepared!.schemaRef);
        JObject[] modules = ((JArray)prepared.message["modules"]!).Cast<JObject>().ToArray();
        Assert.Equal(3, modules.Length);
        Assert.Equal("Hpt_beamlaser_fixed_small", modules[0].Value<string>("Name"));
        Assert.Equal(300, modules[0].Value<long>("id"));
        Assert.Equal("sidewinder_Armour_grade1", modules[1].Value<string>("Name"));
        Assert.Equal(100, modules[1].Value<long>("id"));
        Assert.Equal("sidewinder_Armour_grade1", modules[2].Value<string>("Name"));
        Assert.Equal(200, modules[2].Value<long>("id"));
    }

    [Fact]
    public void ShipyardAndOutfittingUseSessionExpansionFlagsAndAcceptLowercasePricelist()
    {
        var lowercase = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Shipyard","MarketID":128000123,"StationName":"Test Port","StarSystem":"Test A","Horizons":false,"Pricelist":[{"ShipType":"sidewinder"}]}
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(
                lowercase,
                Context(),
                out EddnPreparedMessage? ships,
                out string reason
            ),
            reason
        );
        Assert.Equal(["sidewinder"], ships!.message["ships"]!.Values<string>());
        Assert.True(ships.message.Value<bool>("horizons"));
        Assert.True(ships.message.Value<bool>("odyssey"));

        var midSession = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Shipyard","MarketID":128000123,"StationName":"Test Port","StarSystem":"Test A","Horizons":true,"Pricelist":[{"ShipType":"adder"}]}
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(
                midSession,
                new EddnMessageContext(Location(), horizons: null, odyssey: null),
                out EddnPreparedMessage? unknownFlags,
                out reason
            ),
            reason
        );
        Assert.False(unknownFlags!.message.ContainsKey("horizons"));
        Assert.False(unknownFlags.message.ContainsKey("odyssey"));

        var outfitting = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"Outfitting","MarketID":128000123,"StationName":"Test Port","StarSystem":"Test A","Horizons":false,"Items":[{"Name":"Int_FighterBay_Size5_Class1"}]}
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(outfitting, Context(), out EddnPreparedMessage? modules, out reason),
            reason
        );
        Assert.True(modules!.message.Value<bool>("horizons"));
        Assert.True(modules.message.Value<bool>("odyssey"));

        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(
                outfitting,
                new EddnMessageContext(Location(), horizons: false, odyssey: true),
                out EddnPreparedMessage? contradictory,
                out reason
            ),
            reason
        );
        Assert.False(contradictory!.message.Value<bool>("horizons"));
        Assert.False(contradictory.message.ContainsKey("odyssey"));
    }

    [Fact]
    public void NavRouteCollapsesConsecutiveDuplicatesAndRejectsMalformedRoutes()
    {
        var validWithDuplicates = JObject.Parse(
            """
            {
              "timestamp": "2026-11-17T12:00:00Z",
              "event": "NavRoute",
              "Route": [
                {"StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0],"StarClass":"G"},
                {"StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0],"StarClass":"G"},
                {"StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3],"StarClass":"K"}
              ]
            }
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildCompanion(
                validWithDuplicates,
                Context(),
                out EddnPreparedMessage? prepared,
                out string reason
            ),
            reason
        );
        JArray hops = Assert.IsType<JArray>(prepared!.message["Route"]);
        Assert.Equal(2, hops.Count);
        Assert.Equal("Sol", hops[0].Value<string>("StarSystem"));
        Assert.Equal("Test A", hops[1].Value<string>("StarSystem"));

        var emptyRoute = JObject.Parse("""{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":[]}""");
        Assert.True(EddnMessageSanitizer.tryBuildCompanion(emptyRoute, Context(), out _, out reason), reason);

        string[] malformedRoutes =
        [
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute"}""",
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":"not-an-array"}""",
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":["not-an-object"]}""",
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":[{"StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0],"StarClass":"G"},{"StarSystem":"Placeholder","SystemAddress":999,"StarPos":[0,0,0],"StarClass":"M"},{"StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3],"StarClass":"K"}]}""",
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":[{"StarSystem":"BadAddress","SystemAddress":-42,"StarPos":[1,2,3],"StarClass":"M"}]}""",
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":[{"StarSystem":"MissingClass","SystemAddress":123,"StarPos":[1,2,3]}]}""",
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":[{"StarSystem":"NumericClass","SystemAddress":123,"StarPos":[1,2,3],"StarClass":7}]}""",
            """{"timestamp":"2026-11-17T12:00:00Z","event":"NavRoute","Route":[{"StarSystem":"NullInStarPos","SystemAddress":123,"StarPos":[1,null,2,3],"StarClass":"K"}]}""",
        ];
        foreach (string malformed in malformedRoutes)
        {
            Assert.False(
                EddnMessageSanitizer.tryBuildCompanion(JObject.Parse(malformed), Context(), out _, out reason)
            );
            Assert.NotEmpty(reason);
        }
    }

    [Fact]
    public void CodexScanOrganicAndApproachSettlementValidateBlankFieldsAndCoordinates()
    {
        JObject codex = Codex();
        codex["BodyName"] = "   ";
        codex["Latitude"] = 95.0;
        codex["Longitude"] = 12.0;

        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                codex,
                Context() with
                {
                    statusBodyName = "Test A 2",
                },
                out EddnPreparedMessage? codexWithStatus,
                out string reason
            ),
            reason
        );
        Assert.Equal("Test A 2", codexWithStatus!.message.Value<string>("BodyName"));
        Assert.False(codexWithStatus.message.ContainsKey("Latitude"));
        Assert.False(codexWithStatus.message.ContainsKey("Longitude"));

        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(codex, Context(), out EddnPreparedMessage? codexNoStatus, out reason),
            reason
        );
        Assert.False(codexNoStatus!.message.ContainsKey("BodyName"));

        JObject organic = Organic("Sample");
        organic["BodyName"] = "  ";
        organic["Variant"] = "";
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                organic,
                Context(),
                out EddnPreparedMessage? organicPrepared,
                out reason
            ),
            reason
        );
        Assert.False(organicPrepared!.message.ContainsKey("BodyName"));
        Assert.False(organicPrepared.message.ContainsKey("Variant"));

        var badSettlement = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"ApproachSettlement","SystemAddress":123,"Name":"Test Base","BodyID":4,"BodyName":"Test A 1","Latitude":95.0,"Longitude":-2.5}
            """
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(badSettlement, Context(), out _, out reason));
        Assert.Contains("coordinates", reason);

        var nonNumericSettlement = JObject.Parse(
            """
            {"timestamp":"2026-11-17T12:00:00Z","event":"ApproachSettlement","SystemAddress":123,"Name":"Test Base","BodyID":4,"BodyName":"Test A 1","Latitude":"bad","Longitude":-2.5}
            """
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(nonNumericSettlement, Context(), out _, out _));
    }

    [Fact]
    public void LegacyFlagsContradictoryFlagsAndUtcTimestampNormalizationFollowEddnRules()
    {
        var fractionalOffsetJump = JObject.Parse(
            """
            {"timestamp":"2026-07-28T08:00:00.500-04:00","event":"FSDJump","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                fractionalOffsetJump,
                new EddnMessageContext(Location(), horizons: true, odyssey: false, isLegacy: true),
                out EddnPreparedMessage? legacyJump,
                out string reason
            ),
            reason
        );
        Assert.True(legacyJump!.message.Value<bool>("horizons"));
        Assert.False(legacyJump.message.ContainsKey("odyssey"));
        Assert.Equal("2026-07-28T12:00:00.5Z", legacyJump.message.Value<string>("timestamp"));

        var wholeSecondOffsetJump = JObject.Parse(
            """
            {"timestamp":"2026-07-28T14:00:00+02:00","event":"FSDJump","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}
            """
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                wholeSecondOffsetJump,
                new EddnMessageContext(Location(), horizons: false, odyssey: true),
                out EddnPreparedMessage? inconsistentFlags,
                out reason
            ),
            reason
        );
        Assert.False(inconsistentFlags!.message.Value<bool>("horizons"));
        Assert.False(inconsistentFlags.message.ContainsKey("odyssey"));
        Assert.Equal("2026-07-28T12:00:00Z", inconsistentFlags.message.Value<string>("timestamp"));

        var dateTimeTokenJump = new JObject
        {
            ["timestamp"] = new JValue(new DateTime(2026, 7, 28, 12, 0, 0, DateTimeKind.Utc)),
            ["event"] = "FSDJump",
            ["StarSystem"] = "Test A",
            ["SystemAddress"] = 123,
            ["StarPos"] = new JArray(1.5, -2, 3),
        };
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                dateTimeTokenJump,
                new EddnMessageContext(Location(), horizons: null, odyssey: null),
                out EddnPreparedMessage? unknownFlags,
                out reason
            ),
            reason
        );
        Assert.False(unknownFlags!.message.ContainsKey("horizons"));
        Assert.False(unknownFlags.message.ContainsKey("odyssey"));
        Assert.Equal("2026-07-28T12:00:00Z", unknownFlags.message.Value<string>("timestamp"));

        var dateTimeOffsetJump = new JObject
        {
            ["timestamp"] = new JValue(new DateTimeOffset(2026, 7, 28, 14, 0, 0, TimeSpan.FromHours(2))),
            ["event"] = "FSDJump",
            ["StarSystem"] = "Test A",
            ["SystemAddress"] = 123,
            ["StarPos"] = new JArray(1.5, -2, 3),
        };
        Assert.Equal(
            new DateTimeOffset(2026, 7, 28, 12, 0, 0, TimeSpan.Zero),
            EddnMessageSanitizer.GetEventTimestamp(dateTimeOffsetJump)
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                dateTimeOffsetJump,
                Context(),
                out EddnPreparedMessage? normalizedOffset,
                out reason
            ),
            reason
        );
        Assert.Equal("2026-07-28T12:00:00Z", normalizedOffset!.message.Value<string>("timestamp"));
    }

    [Fact]
    public void JournalLocationCheckAugmentsOmittedStarSystemAndRejectsMismatchedSaaSignals()
    {
        var dockedWithoutSystem = JObject.Parse(
            """{"timestamp":"2026-11-17T12:00:00Z","event":"Docked","StationName":"Test Port","SystemAddress":123,"MarketID":128000123}"""
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                dockedWithoutSystem,
                Context(),
                out EddnPreparedMessage? docked,
                out string reason
            ),
            reason
        );
        Assert.Equal("Test A", docked!.message.Value<string>("StarSystem"));
        Assert.Equal([1.5, -2.0, 3.0], docked.message["StarPos"]!.Values<double>());

        var scanWithoutSystem = JObject.Parse(
            """{"timestamp":"2026-11-17T12:00:01Z","event":"Scan","SystemAddress":123,"BodyName":"Test A 1","BodyID":1}"""
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                scanWithoutSystem,
                Context(),
                out EddnPreparedMessage? scan,
                out reason
            ),
            reason
        );
        Assert.Equal("Test A", scan!.message.Value<string>("StarSystem"));

        var jumpWithoutSystem = JObject.Parse(
            """{"timestamp":"2026-11-17T12:00:02Z","event":"FSDJump","SystemAddress":123,"StarPos":[1.5,-2,3]}"""
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(jumpWithoutSystem, Context(), out _, out _));

        var solContext = new EddnMessageContext(new EddnLocationContext("Sol", 10477373803, [0, 0, 0]), true, true);
        var mismatchedSaa = JObject.Parse(
            """{"timestamp":"2026-11-17T12:00:03Z","event":"SAASignalsFound","StarSystem":"Not Sol","SystemAddress":10477373803,"BodyName":"Not Sol 1","BodyID":1,"Signals":[]}"""
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(mismatchedSaa, solContext, out _, out _));

        var nonStringStarSystem = JObject.Parse(
            """{"timestamp":"2026-11-17T12:00:04Z","event":"SAASignalsFound","StarSystem":42,"SystemAddress":10477373803,"BodyName":"Sol 1","BodyID":1,"Signals":[]}"""
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(nonStringStarSystem, solContext, out _, out _));

        var matchingSaaWithoutSystem = JObject.Parse(
            """{"timestamp":"2026-11-17T12:00:05Z","event":"SAASignalsFound","StarSystem":"   ","SystemAddress":10477373803,"BodyName":"Sol 1","BodyID":1,"Signals":[]}"""
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                matchingSaaWithoutSystem,
                solContext,
                out EddnPreparedMessage? saa,
                out reason
            ),
            reason
        );
        Assert.Equal("Sol", saa!.message.Value<string>("StarSystem"));
        Assert.Equal([0.0, 0.0, 0.0], saa.message["StarPos"]!.Values<double>());

        var malformedStarPosLocation = JObject.Parse(
            """{"timestamp":"2026-11-17T12:00:06Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[9,null,8,7]}"""
        );
        Assert.True(
            EddnMessageSanitizer.tryBuildJournal(
                malformedStarPosLocation,
                Context(),
                out EddnPreparedMessage? correctedLocation,
                out reason
            ),
            reason
        );
        Assert.Equal([1.5, -2.0, 3.0], correctedLocation!.message["StarPos"]!.Values<double>());
    }

    [Fact]
    public void InvalidTimestampsAreRejectedAcrossJournalCompanionAndSignalBatches()
    {
        var bogusJump = JObject.Parse(
            """{"timestamp":"not-a-dateZ","event":"FSDJump","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}"""
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(bogusJump, Context(), out _, out string reason));
        Assert.Contains("timestamp", reason);

        var partialTimeJump = JObject.Parse(
            """{"timestamp":"12:34:56","event":"FSDJump","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}"""
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(partialTimeJump, Context(), out _, out reason));
        Assert.Contains("timestamp", reason);

        var dateOnlyJump = JObject.Parse(
            """{"timestamp":"2026-11-17","event":"FSDJump","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}"""
        );
        Assert.False(EddnMessageSanitizer.tryBuildJournal(dateOnlyJump, Context(), out _, out reason));
        Assert.Contains("timestamp", reason);

        JObject numericCodex = Codex();
        numericCodex["timestamp"] = 12345;
        Assert.False(EddnMessageSanitizer.tryBuildJournal(numericCodex, Context(), out _, out reason));
        Assert.Contains("timestamp", reason);

        var bogusMarket = JObject.Parse(
            """{"timestamp":"not-a-dateZ","event":"Market","MarketID":128000123,"StationName":"Test Port","StarSystem":"Test A","Items":[]}"""
        );
        Assert.False(EddnMessageSanitizer.tryBuildCompanion(bogusMarket, Context(), out _, out reason));
        Assert.Contains("timestamp", reason);

        JObject[] signals =
        [
            JObject.Parse("""{"timestamp":"not-a-dateZ","SystemAddress":123,"SignalName":"Bad Signal"}"""),
            JObject.Parse("""{"timestamp":12345,"SystemAddress":123,"SignalName":"Numeric Signal"}"""),
        ];
        Assert.False(EddnMessageSanitizer.tryBuildSignalBatch(signals, Location(), true, true, out _, out reason));
        Assert.Equal("no public signals remained after filtering", reason);

        JObject[] mixedSignals =
        [
            signals[0],
            JObject.Parse(
                """{"timestamp":"2026-11-17T14:00:00+02:00","SystemAddress":123,"SignalName":"Good Signal"}"""
            ),
        ];
        Assert.True(
            EddnMessageSanitizer.tryBuildSignalBatch(
                mixedSignals,
                Location(),
                true,
                true,
                out EddnPreparedMessage? batch,
                out reason
            ),
            reason
        );
        JArray emittedSignals = Assert.IsType<JArray>(batch!.message["signals"]);
        Assert.Single(emittedSignals);
        Assert.Equal("2026-11-17T12:00:00Z", emittedSignals[0].Value<string>("timestamp"));
        Assert.Equal("2026-11-17T12:00:00Z", batch.message.Value<string>("timestamp"));
    }

    private static EddnLocationContext Location() => new("Test A", 123, [1.5, -2, 3]);

    private static EddnMessageContext Context() => new(Location(), true, true);

    private static JObject Station(string eventName, long marketId) =>
        new()
        {
            ["timestamp"] = "2026-11-10T12:00:00Z",
            ["event"] = eventName,
            ["MarketID"] = marketId,
            ["StationName"] = "Test Port",
            ["StationType"] = "SurfaceStation",
            ["StarSystem"] = "Test A",
            ["SystemAddress"] = 123,
            ["StarPos"] = new JArray(1.5, -2, 3),
            ["Reason"] = "NoSpace",
        };

    private static JObject Codex() =>
        JObject.Parse(
            """{"timestamp":"2026-11-10T12:00:00Z","event":"CodexEntry","System":"Test A","SystemAddress":123,"EntryID":10,"Name":"$Codex_Ent_Bacterial_01_Name;","Region":"$Codex_RegionName_18;","Category":"$Codex_Category_Biology;","SubCategory":"$Codex_SubCategory_Organic_Structures;"}"""
        );

    private static JObject Organic(string scanType) =>
        new()
        {
            ["timestamp"] = "2026-11-10T12:00:00Z",
            ["event"] = "ScanOrganic",
            ["ScanType"] = scanType,
            ["Genus"] = "$Genus_Name;",
            ["Genus_Localised"] = "Translated genus",
            ["Species"] = "$Species_Name;",
            ["Variant"] = "$Variant_Name;",
            ["SystemAddress"] = 123,
            ["Body"] = 4,
        };
}
