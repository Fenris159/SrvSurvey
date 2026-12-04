using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.Tests.Configuration;

[Trait("Category", "JournalUploadScenario")]
public sealed class ColonizationSettingsStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-colonization-settings-tests",
        Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void DefaultsOffAndPersistsExplicitConsent()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);

        Assert.False(store.LoadEnabled());

        store.SaveEnabled(true);

        Assert.True(store.LoadEnabled());
        JsonObject root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(root["Colonization"]?["Enabled"]?.GetValue<bool>());
    }

    [Fact]
    public void PreservesOtherUiSettings()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        File.WriteAllText(path, "{\"Theme\":{\"Selected\":\"blue-dark\"}}");

        var store = new ColonizationSettingsStore(path);
        store.SaveEnabled(true);

        JsonObject root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal("blue-dark", root["Theme"]?["Selected"]?.GetValue<string>());
    }

    /// <summary>Retains legacy defaults and round-trips every shopping overlay option.</summary>
    [Fact]
    public void OverlayPreferencesUseLegacyDefaultsAndPersistOverrides()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);

        Assert.Equal(ColonizationOverlayPreferences.Default, store.LoadOverlayPreferences());
        Assert.False(store.LoadOverlayPreferences().UseCompactScrollingCommoditiesList);
        Assert.False(store.LoadOverlayPreferences().HideCollapsedGroups);
        Assert.False(store.LoadOverlayPreferences().HideRowBadges);
        Assert.False(store.LoadOverlayPreferences().SortNeedsAscendingAtCarriers);

        ColonizationOverlayPreferences updated = ColonizationOverlayPreferences.Default with
        {
            AutoShow = false,
            ShowFleetCarrierDelta = true,
            InlineFleetCarrierCargo = true,
            CollapseCoveredGroups = false,
            HideCollapsedGroups = true,
            HideRowBadges = true,
            HighlightAlmostCoveredFleetCarrierLoads = true,
            UseCompactScrollingCommoditiesList = true,
            SortNeedsAscendingAtCarriers = true,
        };
        store.SaveOverlayPreferences(updated);

        Assert.Equal(updated, store.LoadOverlayPreferences());
        Assert.False(store.LoadEnabled());
    }

    /// <summary>Older or malformed preference values keep category headings visible by default.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"CollapseCoveredGroups\":true}")]
    [InlineData("{\"HideCollapsedGroups\":\"invalid\"}")]
    public void OlderOverlayPreferencesDoNotHideCollapsedGroups(string overlay)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        File.WriteAllText(path, "{\"Colonization\":{\"Overlay\":" + overlay + "}}");

        Assert.False(new ColonizationSettingsStore(path).LoadOverlayPreferences().HideCollapsedGroups);
    }

    /// <summary>Keeps row badges enabled for older documents and malformed values of the new preference.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"HideCollapsedGroups\":true}")]
    [InlineData("{\"HideRowBadges\":\"invalid\"}")]
    public void OlderOverlayPreferencesKeepRowBadgesVisible(string overlay)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        File.WriteAllText(path, "{\"Colonization\":{\"Overlay\":" + overlay + "}}");

        Assert.False(new ColonizationSettingsStore(path).LoadOverlayPreferences().HideRowBadges);
    }

    /// <summary>Existing settings and malformed values retain normal market order.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"SortNeedsAscendingAtCarriers\":\"invalid\"}")]
    [InlineData("{\"SortNeedsAscendingAtCarriers\":null}")]
    public void CarrierNeedsSortingDefaultsOffForOlderSettings(string overlay)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        File.WriteAllText(path, "{\"Colonization\":{\"Overlay\":" + overlay + "}}");

        Assert.False(new ColonizationSettingsStore(path).LoadOverlayPreferences().SortNeedsAscendingAtCarriers);
    }

    [Fact]
    public void SavingConsentPreservesOverlayPreferences()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);
        ColonizationOverlayPreferences preferences = ColonizationOverlayPreferences.Default with
        {
            ShowOnRightPanel = false,
        };
        store.SaveOverlayPreferences(preferences);

        store.SaveEnabled(true);

        Assert.Equal(preferences, store.LoadOverlayPreferences());
    }

    [Fact]
    public void FleetCarrierCargoSyncDefaultsOffAndPreservesConsent()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);

        Assert.False(store.LoadFleetCarrierCargoSyncEnabled());

        store.SaveEnabled(true);
        store.SaveFleetCarrierCargoSyncEnabled(true);

        Assert.True(store.LoadEnabled());
        Assert.True(store.LoadFleetCarrierCargoSyncEnabled());
        Assert.Equal(ColonizationOverlayPreferences.Default, store.LoadOverlayPreferences());
    }

    [Fact]
    public void ShipCargoPublishingDefaultsOffAndPersistsOptIn()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);

        Assert.False(store.LoadShipCargoPublishingEnabled());

        store.SaveEnabled(true);
        store.SaveShipCargoPublishingEnabled(true);

        Assert.True(store.LoadEnabled());
        Assert.True(store.LoadShipCargoPublishingEnabled());
        Assert.False(store.LoadFleetCarrierCargoSyncEnabled());
    }

    [Fact]
    public void BuildSiteRepairCachePersistsLatestFiftyUniqueVisits()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);
        IEnumerable<ColonizationBuildSiteRepairVisit> visits = Enumerable
            .Range(1, 52)
            .Select(index => new ColonizationBuildSiteRepairVisit(4_300_000_000 + index, $" Station {index} "))
            .Append(new ColonizationBuildSiteRepairVisit(4_300_000_052, "STATION 52"));

        store.SaveBuildSiteRepairVisits(visits);

        IReadOnlyList<ColonizationBuildSiteRepairVisit> loaded = store.LoadBuildSiteRepairVisits();
        Assert.Equal(50, loaded.Count);
        Assert.Equal(4_300_000_003, loaded[0].MarketId);
        Assert.Equal("station 52", loaded[^1].StationKey);
        Assert.True(store.LoadBuildSiteRepairVisits().SequenceEqual(loaded));
    }

    [Fact]
    public void BuildSiteRepairCacheIgnoresMalformedEntries()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        File.WriteAllText(
            path,
            """
            {"Colonization":{"BuildSiteRepairVisits":[
              {"MarketId":0,"StationKey":"invalid"},
              {"MarketId":4300000001},
              {"MarketId":4300000002,"StationKey":"Valid Port"}
            ]}}
            """
        );
        var store = new ColonizationSettingsStore(path);

        ColonizationBuildSiteRepairVisit visit = Assert.Single(store.LoadBuildSiteRepairVisits());

        Assert.Equal(4_300_000_002, visit.MarketId);
        Assert.Equal("valid port", visit.StationKey);
    }

    /// <summary>Retains both valid deliveries around a malformed entry, including after the next save.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{\"Cargo\":\"broken\"}")]
    [InlineData("{\"Owner\":\"owner\",\"BuildId\":\"build\",\"Commander\":\"cmdr\",\"Cargo\":{},\"EventId\":null}")]
    [InlineData("{\"Owner\":null,\"BuildId\":\"build\",\"Commander\":\"cmdr\",\"Cargo\":{},\"EventId\":\"event\"}")]
    [InlineData("{\"Owner\":\"owner\",\"Cargo\":{},\"EventId\":\"event\"}")]
    [InlineData(
        "{\"Owner\":\"owner\",\"BuildId\":\"build\",\"Commander\":\"cmdr\",\"Cargo\":null,\"EventId\":\"event\"}"
    )]
    [InlineData(
        "{\"Owner\":\"owner\",\"BuildId\":\"build\",\"Commander\":\"cmdr\",\"Cargo\":{},\"EventId\":\"event\",\"Requirements\":{\"MarketId\":42,\"Commodities\":null}}"
    )]
    public void PendingDeliveriesSkipOnlyInvalidEntry(string invalid)
    {
        var first = new ColonizationPendingContribution(
            "owner",
            "build",
            "cmdr",
            new() { ["steel"] = 5 },
            "first",
            true
        );
        ColonizationPendingContribution second = first with { EventId = "second" };
        string path = WritePendingEntries("PendingContributions", first, invalid, second);
        var store = new ColonizationSettingsStore(path);

        IReadOnlyList<ColonizationPendingContribution> loaded = store.LoadPendingContributions();
        Assert.Equal(["first", "second"], loaded.Select(item => item.EventId));
        store.SavePendingContributions(loaded);
        Assert.Equal(["first", "second"], store.LoadPendingContributions().Select(item => item.EventId));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Owner\":null,\"BuildId\":\"build\",\"BuildType\":\"tellus_e\"}")]
    [InlineData("{\"Owner\":\"owner\",\"BuildId\":\"\",\"BuildType\":\"tellus_e\"}")]
    [InlineData("{\"Owner\":\"owner\",\"BuildId\":\"build\",\"BuildType\":\" \"}")]
    public void PendingBuildTypeMigrationsRoundTripAndSkipInvalidEntries(string invalid)
    {
        var first = new ColonizationPendingBuildTypeMigration("owner", "build-1", "tellus_e", ConfirmedByDepot: true);
        var second = new ColonizationPendingBuildTypeMigration("owner", "build-2", "tellus_i");
        string path = WritePendingEntries("PendingBuildTypeMigrations", first, invalid, second);
        var store = new ColonizationSettingsStore(path);

        IReadOnlyList<ColonizationPendingBuildTypeMigration> loaded = store.LoadPendingBuildTypeMigrations();
        Assert.Equal([first, second], loaded);
        store.SavePendingBuildTypeMigrations(loaded);
        Assert.Equal([first, second], store.LoadPendingBuildTypeMigrations());
    }

    /// <summary>Legacy six-field deliveries remain readable alongside acknowledged absolute requirement recovery.</summary>
    [Theory]
    [InlineData(42)]
    [InlineData(0)]
    public void PendingDeliveryPhasesRoundTripWithoutChangingOtherSettings(long marketId)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "phases.json");
        File.WriteAllText(
            path,
            """
            {"Version":1,"Unrelated":{"Keep":true},"Colonization":{"Enabled":true,"PendingContributions":[
                {"Owner":"owner","BuildId":"build","Commander":"cmdr","Cargo":{"steel":25},"EventId":"legacy","OutcomeUnknown":true}
            ]}}
            """
        );
        var settings = new ColonizationSettingsStore(path);
        ColonizationPendingContribution legacy = Assert.Single(settings.LoadPendingContributions());
        Assert.Null(legacy.Requirements);
        Assert.False(legacy.CreditAcknowledged);
        ColonizationPendingContribution acknowledged = legacy with
        {
            EventId = "acknowledged",
            CreditAcknowledged = true,
            OutcomeUnknown = false,
            Requirements = new(
                marketId,
                DateTimeOffset.Parse("2026-07-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
                new() { ["steel"] = 75 }
            ),
        };

        settings.SavePendingContributions([legacy, acknowledged]);

        var restarted = new ColonizationSettingsStore(path);
        ColonizationPendingContribution recovered = Assert.Single(
            restarted.LoadPendingContributions(),
            item => item.CreditAcknowledged
        );
        Assert.True(recovered.OutcomeUnknown);
        Assert.Equal(marketId, recovered.Requirements!.MarketId);
        Assert.Equal(75, recovered.Requirements.Commodities["steel"]);
        Assert.True(restarted.LoadEnabled());
        Assert.True(JsonNode.Parse(File.ReadAllText(path))!["Unrelated"]!["Keep"]!.GetValue<bool>());
    }

    /// <summary>Preserves cargo write order when one persisted entry has an invalid shape or missing required data.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"RecordedAt\":\"invalid time\"}")]
    [InlineData("{\"Owner\":null,\"MarketId\":42,\"Delta\":{}}")]
    [InlineData("{\"Owner\":\"owner\",\"MarketId\":42,\"Delta\":null}")]
    [InlineData("{\"Owner\":\"owner\",\"Delta\":{}}")]
    public void PendingCargoSkipsOnlyInvalidEntry(string invalid)
    {
        var first = new ColonizationPendingCargoAdjustment(
            "owner",
            42,
            new() { ["steel"] = -5 },
            DateTimeOffset.UtcNow,
            null,
            AwaitingBaseline: true
        );
        ColonizationPendingCargoAdjustment second = first with { MarketId = 43, AwaitingBaseline = false };
        string path = WritePendingEntries("PendingCargoAdjustments", first, invalid, second);
        var store = new ColonizationSettingsStore(path);

        IReadOnlyList<ColonizationPendingCargoAdjustment> loaded = store.LoadPendingCargoAdjustments();
        Assert.Equal([42L, 43L], loaded.Select(item => item.MarketId));
        Assert.Equal([true, false], loaded.Select(item => item.AwaitingBaseline));
        store.SavePendingCargoAdjustments(loaded);
        Assert.Equal([42L, 43L], store.LoadPendingCargoAdjustments().Select(item => item.MarketId));
        Assert.Equal([true, false], store.LoadPendingCargoAdjustments().Select(item => item.AwaitingBaseline));
    }

    /// <summary>Round-trips logical deltas and case-distinct source baselines through the real settings file.</summary>
    [Fact]
    public void PendingCargoKeepsExactSourceKeysAcrossADiskRoundTrip()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);
        store.SavePendingCargoAdjustments([
            new(
                "owner",
                42,
                new() { ["liquidoxygen"] = -10 },
                DateTimeOffset.UtcNow,
                new()
                {
                    ["liquid oxygen"] = 100,
                    ["liquidoxygen"] = 60,
                    ["LIQUIDOXYGEN"] = 80,
                }
            ),
        ]);

        ColonizationPendingCargoAdjustment loaded = Assert.Single(
            new ColonizationSettingsStore(path).LoadPendingCargoAdjustments()
        );
        Assert.Equal(-10, Assert.Single(loaded.Delta).Value);
        Assert.Equal(3, loaded.Before!.Count);
        Assert.Equal(100, loaded.Before["liquid oxygen"]);
        Assert.Equal(60, loaded.Before["liquidoxygen"]);
        Assert.Equal(80, loaded.Before["LIQUIDOXYGEN"]);
    }

    /// <summary>Writes valid recovery entries on either side of deliberately malformed persisted data.</summary>
    private string WritePendingEntries<T>(string key, T first, string invalid, T second)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        File.WriteAllText(
            path,
            new JsonObject
            {
                ["Colonization"] = new JsonObject
                {
                    [key] = new JsonArray(
                        JsonSerializer.SerializeToNode(first),
                        JsonNode.Parse(invalid),
                        JsonSerializer.SerializeToNode(second)
                    ),
                },
            }.ToJsonString()
        );
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
