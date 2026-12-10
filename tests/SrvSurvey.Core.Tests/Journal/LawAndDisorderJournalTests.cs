using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Inara;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Quests;

namespace SrvSurvey.Core.Tests.Journal;

public sealed class LawAndDisorderJournalTests : IDisposable
{
    // Synthetic events based on jixxed/ed-journal-schemas at
    // 1d8bf3d2b9d6e4591e59ec43afdc8ef232693c55 (2026-12-09).
    private static readonly string[] UpdatedEvents =
    [
        """{"timestamp":"2026-12-09T12:01:00Z","event":"CommitCrime","CrimeType":"assault","Victim":"Test Pilot","Jurisdictions":[{"Type":"Faction","Name":"Test Faction","FactionID":3932277478106,"Fine":1000,"Bounty":20000,"Confirmed":false,"Hostile":false},{"Type":"Power","Name":"Test Power","PowerID":200070,"Bounty":500,"Confirmed":true,"Hostile":true}]}""",
        """{"timestamp":"2026-12-09T12:01:01Z","event":"CrimeVictim","CrimeType":"assault","Offender":"Test Pilot","Jurisdictions":[{"Type":"Faction","Name":"$faction_PilotsFederation;","Name_Localised":"Pilots' Federation","FactionID":3932277478106,"Fine":0,"Bounty":20000,"Confirmed":true,"Hostile":false}]}""",
        """{"timestamp":"2026-12-09T12:01:02Z","event":"CrimeConfirm","Jurisdictions":[{"Type":"Faction","Name":"Test Faction","FactionID":3932277478106,"ConfirmedBounty":20000,"ConfirmedFine":1000},{"Type":"Power","Name":"Test Power","PowerID":200070,"ConfirmedBounty":500,"ConfirmedFine":0}]}""",
        """{"timestamp":"2026-12-09T12:01:03Z","event":"CrimeBountyPayoff","WasGlobalPayoff":0,"Jurisdictions":[{"Type":"Faction","Name":"Test Faction","FactionID":3932277478106,"CrimeTier":3,"Bounty":20000,"Fine":1000},{"Type":"Power","Name":"Test Power","PowerID":200070,"CrimeTier":1,"Bounty":500,"Fine":0}]}""",
        """{"timestamp":"2026-12-09T12:01:04Z","event":"ShipTargeted","TargetLocked":true,"Ship":"cobramkiii","ScanStage":3,"LegalStatus":"Wanted","GlobalFine":1000,"GlobalBounty":20000,"LocalUnconfirmedFactionFine":250,"LocalUnconfirmedFactionBounty":500,"LocalUnconfirmedPowerFine":100,"LocalUnconfirmedPowerBounty":750}""",
        """{"timestamp":"2026-12-09T12:01:05Z","event":"Statistics","Bank_Account":{"Current_Wealth":900000,"Spent_On_Ships":0,"Spent_On_Outfitting":0,"Spent_On_Repairs":0,"Spent_On_Fuel":0,"Spent_On_Ammo_Consumables":0,"Insurance_Claims":0,"Spent_On_Insurance":0},"Crime":{"PP2_Fines":4,"PP2_Total_Fines":1800,"PP2_Bounties_Received":2,"PP2_Total_Bounties":20000,"PP2_Highest_Bounty":15000,"pfb_received":1,"pfb_total":500,"pfb_highest":500,"Total_Cleared_Unclaimed_Bounties":80000,"Total_Cleared_Unclaimed_Crimes":6,"Payoff_shipscan_Count":2,"Payoff_shipscan_Total":25800,"Payoff_contact_Count":4,"Payoff_contact_Total":89447,"Payoff_underworld_Count":1,"Payoff_underworld_Total":1000,"Piracy_Demands_Total":2,"Piracy_Demands_Trustworthy":2,"Fines":0,"Total_Fines":0,"Bounties_Received":0,"Total_Bounties":0,"Highest_Bounty":0},"Smuggling":{"Black_Markets_Traded_With":3,"stolenGoods_Profits":6174596594,"stolenGoods_Qty":158790,"stolenGoods_Highest_Single_Transaction":67051040,"stolenGoods_Highest_ProfitPerItem":106382,"stolenGoods_Average_Profit":38833940,"illegalGoods_Profits":1177292,"illegalGoods_Qty":453,"illegalGoods_Highest_Single_Transaction":503840,"illegalGoods_Highest_ProfitPerItem":6026,"illegalGoods_Average_Profit":168184},"Combat":{"Bounties_Claimed":0,"Bounty_Hunting_Profit":0,"Combat_Bonds":0,"Combat_Bond_Profits":0,"Assassinations":0,"Assassination_Profits":0,"Highest_Single_Reward":0},"Trading":{"Markets_Traded_With":0,"Market_Profits":0,"Resources_Traded":0,"Average_Profit":0,"Highest_Single_Transaction":0},"Mining":{"Mining_Profits":0,"Quantity_Mined":0},"Exploration":{"Systems_Visited":0,"Exploration_Profits":0,"Planets_Scanned_To_Level_2":0,"Planets_Scanned_To_Level_3":0,"Highest_Payout":0,"Total_Hyperspace_Distance":0,"Total_Hyperspace_Jumps":0,"Greatest_Distance_From_Start":0,"Time_Played":0},"Passengers":{"Passengers_Missions_Bulk":0,"Passengers_Missions_VIP":0,"Passengers_Missions_Delivered":0,"Passengers_Missions_Ejected":0},"Search_And_Rescue":{"SearchRescue_Traded":0,"SearchRescue_Profit":0,"SearchRescue_Count":0}}""",
        """{"timestamp":"2026-12-09T12:01:06Z","event":"Loadout","Ship":"cobramkiii","ShipID":42,"ShipName":"Surveyor","ShipIdent":"SRV-42","HullValue":100000,"ModulesValue":200000,"HullHealth":1.0,"UnladenMass":180.0,"CargoCapacity":32,"MaxJumpRange":25.0,"FuelCapacity":{"Main":16.0,"Reserve":0.5},"Rebuy":15000,"Modules":[{"Slot":"MainEngines","Item":"int_engine_size4_class5","On":true,"Priority":0,"Health":1.0,"Value":100000}]}""",
        """{"timestamp":"2026-12-09T12:01:07Z","event":"MassModuleStore","MarketID":128666762,"Ship":"cobramkiii","ShipID":42,"Items":[{"Slot":"Slot01_Size2","Name":"int_cargorack_size2_class1"}]}""",
        """{"timestamp":"2026-12-09T12:01:08Z","event":"ModuleRetrieve","MarketID":128666762,"Slot":"Slot01_Size2","RetrievedItem":"int_cargorack_size2_class1","Ship":"cobramkiii","ShipID":42}""",
        """{"timestamp":"2026-12-09T12:01:09Z","event":"ModuleStore","MarketID":128666762,"Slot":"Slot01_Size2","StoredItem":"int_cargorack_size2_class1","Ship":"cobramkiii","ShipID":42,"Cost":0}""",
        """{"timestamp":"2026-12-09T12:01:10Z","event":"StoredModules","MarketID":128666762,"StarSystem":"Sol","StationName":"Galileo","Items":[{"Name":"int_cargorack_size2_class1","StorageSlot":0,"BuyPrice":1000,"StarSystem":"Sol","MarketID":128666762}]}""",
        """{"timestamp":"2026-12-09T12:01:11Z","event":"StoredShips","MarketID":128666762,"StarSystem":"Sol","StationName":"Galileo","ShipsHere":[{"ShipID":42,"ShipType":"cobramkiii","Value":300000}],"ShipsRemote":[{"ShipID":43,"ShipType":"sidewinder","Value":32000,"StarSystem":"Sirius","ShipMarketID":128666763}]}""",
    ];

    private static readonly InaraContext Context = new(
        "Test Commander",
        "F123456",
        "Sol",
        "Galileo",
        null,
        "cobramkiii",
        42,
        "Surveyor",
        "SRV-42",
        false
    );

    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-law-and-disorder-{Guid.NewGuid():N}"
    );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdatedEventsSurviveBootstrapAndLiveReadsWithoutInterruptingTravel(bool bootstrap)
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "Journal.2026-12-09T120000.01.log");
        const string startup = """
            {"timestamp":"2026-12-09T12:00:00Z","event":"LoadGame","Commander":"Test Commander","FID":"F123456","Ship":"cobramkiii","ShipID":42,"Credits":100000,"Odyssey":true}
            {"timestamp":"2026-12-09T12:00:01Z","event":"Location","StarSystem":"Sol","SystemAddress":10477373803}
            """;
        const string arrival =
            """{"timestamp":"2026-12-09T12:02:00Z","event":"FSDJump","StarSystem":"Sirius","SystemAddress":121569805492,"StarPos":[6.25,-1.25,-5.75]}""";
        string appended = string.Join('\n', UpdatedEvents) + "\n" + arrival + "\n";
        await File.WriteAllTextAsync(path, startup + "\n" + (bootstrap ? appended : ""));
        var monitor = new JournalDirectoryMonitor(temporaryDirectory);
        var session = new JournalSessionState();
        JournalMonitorUpdate update = await monitor.PollAsync();
        if (!bootstrap)
        {
            foreach (JournalEventEnvelope journalEvent in update.JournalEvents)
            {
                session.Apply(journalEvent);
            }

            await File.AppendAllTextAsync(path, appended);
            update = await monitor.PollAsync();
        }

        Assert.Empty(update.Errors);
        Assert.Equal(bootstrap, update.IsBootstrapRead);
        JournalEventEnvelope[] updated = update.JournalEvents.Where(entry => entry.Timestamp?.Minute == 1).ToArray();
        Assert.Equal(12, updated.Length);
        Assert.Equal(UpdatedEvents, updated.Select(entry => entry.RawJson));
        foreach (JournalEventEnvelope journalEvent in update.JournalEvents)
        {
            session.Apply(journalEvent);
            QuestJournalPayloadResult questPayload = await QuestJournalPayloadResolver.ResolveAsync(
                temporaryDirectory,
                journalEvent
            );
            Assert.Null(questPayload.Warning);
            Assert.False(questPayload.UsedAuxiliaryFile);
            Assert.Equal(journalEvent.RawJson, questPayload.Payload.GetRawText());
        }

        Assert.Equal("Test Commander", session.CommanderName);
        Assert.Equal("Sirius", session.SystemName);
        Assert.Equal(121569805492, session.SystemAddress);
        Assert.Equal("Surveyor", session.ShipName);
        Assert.Equal(42, session.ShipId);
        Assert.False(session.IsAtMainMenu);

        using var reader = new StringReader(await File.ReadAllTextAsync(path));
        JournalSnapshot history = await JournalSnapshotReader.ReadAsync(reader);
        Assert.Equal(15, history.ValidLineCount);
        Assert.Equal(0, history.MalformedLineCount);
        Assert.Equal("Test Commander", history.CommanderName);
        Assert.Equal("Sirius", history.SystemName);
        Assert.Empty((await monitor.PollAsync()).JournalEvents);
    }

    [Fact]
    public void InaraPreservesNewStatisticsWithoutDeprecatedSmugglingFields()
    {
        var mapper = new InaraEventMapper();
        InaraEvent stats = Assert.Single(
            mapper.Process(UpdatedEvent("Statistics"), Context, true),
            item => item.Name == "setCommanderGameStatistics"
        );

        Assert.Equal(6174596594, stats.Data["Smuggling"]!.Value<long>("stolenGoods_Profits"));
        Assert.Equal(1177292, stats.Data["Smuggling"]!.Value<long>("illegalGoods_Profits"));
        Assert.Equal(89447, stats.Data["Crime"]!.Value<long>("Payoff_contact_Total"));
        Assert.Equal(1800, stats.Data["Crime"]!.Value<long>("PP2_Total_Fines"));
        Assert.Equal(500, stats.Data["Crime"]!.Value<long>("pfb_total"));
        Assert.Equal(2, stats.Data["Crime"]!.Value<long>("Piracy_Demands_Trustworthy"));
        Assert.Null(stats.Data["Smuggling"]!["Black_Markets_Profits"]);
        Assert.Null(stats.Data["timestamp"]);
        Assert.Null(stats.Data["event"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void InaraAcceptsLoadoutsAndStoredItemsWithOrWithoutLegacyHotFlags(bool? hot)
    {
        var mapper = new InaraEventMapper();
        Process(mapper, """{"timestamp":"2026-12-09T12:00:00Z","event":"LoadGame","Credits":100000}""");
        var published = new List<InaraEvent>();
        foreach (string eventName in new[] { "Loadout", "StoredModules", "StoredShips" })
        {
            JObject entry = UpdatedEvent(eventName);
            if (hot.HasValue)
            {
                if (eventName == "Loadout")
                {
                    entry["Hot"] = hot.Value;
                }

                foreach (string collection in new[] { "Modules", "Items", "ShipsHere", "ShipsRemote" })
                {
                    foreach (JObject item in (entry[collection] as JArray)?.OfType<JObject>() ?? [])
                    {
                        item["Hot"] = hot.Value;
                    }
                }
            }

            published.AddRange(mapper.Process(entry, Context, true));
        }

        InaraEvent loadout = Assert.Single(published, item => item.Name == "setCommanderShipLoadout");
        JObject module = Assert.Single(Assert.IsType<JArray>(loadout.Data["shipLoadout"]).OfType<JObject>());
        Assert.Equal("int_engine_size4_class5", module.Value<string>("itemName"));
        Assert.Equal(hot.HasValue, module.ContainsKey("isHot"));
        Assert.Equal(hot, module.Value<bool?>("isHot"));
        InaraEvent storage = Assert.Single(published, item => item.Name == "setCommanderStorageModules");
        JObject storedModule = Assert.Single(Assert.IsType<JArray>(storage.Data).OfType<JObject>());
        Assert.Equal("int_cargorack_size2_class1", storedModule.Value<string>("itemName"));
        Assert.Equal(1000, storedModule.Value<int>("itemValue"));
        Assert.Equal(hot.HasValue, storedModule.ContainsKey("isHot"));
        Assert.Equal(hot, storedModule.Value<bool?>("isHot"));
        InaraEvent local = Assert.Single(
            published,
            item =>
                item.Name == "setCommanderShip"
                && item.Data.Value<long>("shipGameID") == 42
                && item.Data.Value<string>("stationName") == "Galileo"
        );
        Assert.Equal(hot.HasValue, Assert.IsType<JObject>(local.Data).ContainsKey("isHot"));
        Assert.Equal(hot, local.Data.Value<bool?>("isHot"));
        InaraEvent remote = Assert.Single(
            published,
            item => item.Name == "setCommanderShip" && item.Data.Value<long>("shipGameID") == 43
        );
        Assert.Equal("Sirius", remote.Data.Value<string>("starsystemName"));
        Assert.Equal(hot.HasValue, Assert.IsType<JObject>(remote.Data).ContainsKey("isHot"));
        Assert.Equal(hot, remote.Data.Value<bool?>("isHot"));
    }

    [Theory]
    [InlineData("LoadGame", true)]
    [InlineData("CarrierBankTransfer", false)]
    public void PayoffPausesCreditReportsUntilAnAuthoritativeBalanceArrives(string balanceEvent, bool collectPayoff)
    {
        var mapper = new InaraEventMapper();
        Process(mapper, """{"timestamp":"2026-12-09T12:00:00Z","event":"LoadGame","Credits":100000}""");
        Process(
            mapper,
            """{"timestamp":"2026-12-09T12:01:00Z","event":"MarketBuy","Type":"tea","Count":1,"TotalCost":100}"""
        );

        JObject payoff = UpdatedEvent("CrimeBountyPayoff");
        payoff["timestamp"] = "2026-12-09T13:00:00Z";
        Assert.DoesNotContain(
            mapper.Process(payoff, Context, collectPayoff),
            item => item.Name == "setCommanderCredits"
        );
        Assert.DoesNotContain(
            Process(
                mapper,
                """{"timestamp":"2026-12-09T13:01:00Z","event":"MarketSell","Type":"tea","Count":1,"TotalSale":50}"""
            ),
            item => item.Name == "setCommanderCredits"
        );
        JObject statistics = UpdatedEvent("Statistics");
        statistics["timestamp"] = "2026-12-09T13:01:30Z";
        Assert.DoesNotContain(mapper.Process(statistics, Context, true), item => item.Name == "setCommanderCredits");
        Assert.DoesNotContain(
            Process(mapper, """{"timestamp":"2026-12-09T13:02:00Z","event":"Shutdown"}"""),
            item => item.Name == "setCommanderCredits"
        );

        string balance =
            balanceEvent == "LoadGame"
                ? """{"timestamp":"2026-12-09T14:00:00Z","event":"LoadGame","Credits":97500}"""
                : """{"timestamp":"2026-12-09T14:00:00Z","event":"CarrierBankTransfer","PlayerBalance":97500}""";
        InaraEvent recovered = Assert.Single(Process(mapper, balance), item => item.Name == "setCommanderCredits");
        Assert.Equal(97500, recovered.Data.Value<long>("commanderCredits"));
        Process(
            mapper,
            """{"timestamp":"2026-12-09T14:01:00Z","event":"MarketBuy","Type":"tea","Count":1,"TotalCost":100}"""
        );
        InaraEvent final = Assert.Single(
            Process(mapper, """{"timestamp":"2026-12-09T14:02:00Z","event":"Shutdown"}"""),
            item => item.Name == "setCommanderCredits"
        );
        Assert.Equal(97400, final.Data.Value<long>("commanderCredits"));
    }

    [Theory]
    [InlineData(false, 99650)]
    [InlineData(true, 99750)]
    public void CrimeNoticesAndMulticrewPayoffsDoNotSpendLocalCredits(bool multicrew, long expectedCredits)
    {
        var mapper = new InaraEventMapper();
        Process(mapper, """{"timestamp":"2026-12-09T12:00:00Z","event":"LoadGame","Credits":100000}""");
        foreach (string json in UpdatedEvents.Take(3))
        {
            Process(mapper, json);
        }

        Process(mapper, """{"timestamp":"2026-12-09T12:10:00Z","event":"PayBounties","Amount":200}""");
        Process(mapper, """{"timestamp":"2026-12-09T12:11:00Z","event":"PayFines","Amount":50}""");
        if (multicrew)
        {
            Process(mapper, """{"timestamp":"2026-12-09T12:12:00Z","event":"JoinACrew"}""");
            JObject payoff = UpdatedEvent("CrimeBountyPayoff");
            payoff["timestamp"] = "2026-12-09T12:13:00Z";
            mapper.Process(payoff, Context, true);
            Process(mapper, """{"timestamp":"2026-12-09T12:14:00Z","event":"QuitACrew"}""");
        }
        else
        {
            Process(mapper, """{"timestamp":"2026-12-09T12:12:00Z","event":"PayLegacyFines","Amount":100}""");
        }

        InaraEvent report = Assert.Single(
            Process(mapper, """{"timestamp":"2026-12-09T13:00:00Z","event":"Shutdown"}"""),
            item => item.Name == "setCommanderCredits"
        );
        Assert.Equal(expectedCredits, report.Data.Value<long>("commanderCredits"));
    }

    private static JObject UpdatedEvent(string eventName) =>
        UpdatedEvents.Select(JObject.Parse).Single(entry => entry.Value<string>("event") == eventName);

    private static IReadOnlyList<InaraEvent> Process(InaraEventMapper mapper, string json) =>
        mapper.Process(JObject.Parse(json), Context, true);

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }
}
