using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Desktop.Configuration;

public sealed partial class ColonizationSettingsStore : IColonizationDeliveryRecoveryStore
{
    private const string ColonizationSectionKey = "Colonization";
    private const string VersionKey = "Version";
    private const string ReviewedCarrierLinks = nameof(ReviewedCarrierLinks);

    private readonly UiSettingsDocumentStore documentStore;

    /// <summary>Opens colonization settings with durable disk flushing for retained delivery and cargo writes.</summary>
    public ColonizationSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path, flushToDisk: true);
        shoppingDocumentStore = new UiSettingsDocumentStore(path + ".shopping.json");
        planningDocumentStore = new UiSettingsDocumentStore(path + ".plans.json");
        localProjectsDocumentStore = new UiSettingsDocumentStore(path + ".local-projects.json");
        systemCatalogDocumentStore = new UiSettingsDocumentStore(path + ".systems.json");
    }

    internal HashSet<string> LoadReviewedCarrierLinks(string commander) =>
        documentStore.Read(root =>
        {
            JsonObject? section = UiSettingsJson.GetSection(
                UiSettingsJson.GetSection(root, ColonizationSectionKey),
                ReviewedCarrierLinks
            );
            return section?[commander.ToUpperInvariant()] is JsonArray entries
                ? entries.OfType<JsonValue>().Select(value => value.ToString()).ToHashSet()
                : [];
        });

    internal void SaveReviewedCarrierLinks(string commander, HashSet<string> reviews) =>
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            UiSettingsJson.GetOrCreateSection(section, ReviewedCarrierLinks)[commander.ToUpperInvariant()] =
                JsonSerializer.SerializeToNode(reviews);
        });

    public bool LoadEnabled() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(UiSettingsJson.GetSection(root, ColonizationSectionKey), "Enabled", fallback: false)
        );

    /// <summary>Loads shopping overlay options while preserving defaults for older settings documents.</summary>
    public ColonizationOverlayPreferences LoadOverlayPreferences() =>
        documentStore.Read(root =>
        {
            JsonObject? colonization = UiSettingsJson.GetSection(root, ColonizationSectionKey);
            JsonObject? overlay = UiSettingsJson.GetSection(colonization, "Overlay");
            ColonizationOverlayPreferences defaults = ColonizationOverlayPreferences.Default;
            return new ColonizationOverlayPreferences(
                UiSettingsJson.GetBool(overlay, "AutoShow", defaults.AutoShow),
                UiSettingsJson.GetBool(overlay, "ShowOnRightPanel", defaults.ShowOnRightPanel),
                UiSettingsJson.GetBool(overlay, "ShowFleetCarrierCargo", defaults.ShowFleetCarrierCargo),
                UiSettingsJson.GetBool(overlay, "ShowFleetCarrierDelta", defaults.ShowFleetCarrierDelta),
                UiSettingsJson.GetBool(overlay, "InlineFleetCarrierCargo", defaults.InlineFleetCarrierCargo),
                UiSettingsJson.GetBool(overlay, "CollapseCoveredGroups", defaults.CollapseCoveredGroups),
                UiSettingsJson.GetBool(
                    overlay,
                    "HighlightAlmostCoveredFleetCarrierLoads",
                    defaults.HighlightAlmostCoveredFleetCarrierLoads
                ),
                UiSettingsJson.GetBool(
                    overlay,
                    "UseCompactScrollingCommoditiesList",
                    defaults.UseCompactScrollingCommoditiesList
                )
            )
            {
                HideCollapsedGroups = UiSettingsJson.GetBool(
                    overlay,
                    "HideCollapsedGroups",
                    defaults.HideCollapsedGroups
                ),
                HideRowBadges = UiSettingsJson.GetBool(overlay, "HideRowBadges", defaults.HideRowBadges),
                SortNeedsAscendingAtCarriers = UiSettingsJson.GetBool(
                    overlay,
                    "SortNeedsAscendingAtCarriers",
                    defaults.SortNeedsAscendingAtCarriers
                ),
            };
        });

    public bool LoadFleetCarrierCargoSyncEnabled() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(
                UiSettingsJson.GetSection(root, ColonizationSectionKey),
                "FleetCarrierCargoSyncEnabled",
                fallback: false
            )
        );

    public bool LoadShipCargoPublishingEnabled() =>
        documentStore.Read(root =>
            UiSettingsJson.GetBool(
                UiSettingsJson.GetSection(root, ColonizationSectionKey),
                "ShipCargoPublishingEnabled",
                fallback: false
            )
        );

    public IReadOnlyList<ColonizationBuildSiteRepairVisit> LoadBuildSiteRepairVisits() =>
        documentStore.Read<IReadOnlyList<ColonizationBuildSiteRepairVisit>>(root =>
        {
            if (root[ColonizationSectionKey]?["BuildSiteRepairVisits"] is not JsonArray visits)
            {
                return [];
            }

            var loaded = new List<ColonizationBuildSiteRepairVisit>();
            foreach (JsonObject item in visits.OfType<JsonObject>())
            {
                if (
                    item["MarketId"] is not JsonValue marketValue
                    || !marketValue.TryGetValue<long>(out long marketId)
                    || marketId <= 0
                    || item["StationKey"] is not JsonValue stationValue
                    || !stationValue.TryGetValue<string>(out string? stationKey)
                    || string.IsNullOrWhiteSpace(stationKey)
                )
                {
                    continue;
                }

                var visit = new ColonizationBuildSiteRepairVisit(marketId, stationKey.Trim().ToLowerInvariant());
                loaded.RemoveAll(existing => existing == visit);
                loaded.Add(visit);
            }

            return loaded.TakeLast(50).ToArray();
        });

    public void SaveEnabled(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject colonization = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            colonization["Enabled"] = enabled;
        });
    }

    /// <summary>Persists shopping overlay options without replacing other colonization settings.</summary>
    public void SaveOverlayPreferences(ColonizationOverlayPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject colonization = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            JsonObject overlay = UiSettingsJson.GetOrCreateSection(colonization, "Overlay");
            overlay["AutoShow"] = preferences.AutoShow;
            overlay["ShowOnRightPanel"] = preferences.ShowOnRightPanel;
            overlay["ShowFleetCarrierCargo"] = preferences.ShowFleetCarrierCargo;
            overlay["ShowFleetCarrierDelta"] = preferences.ShowFleetCarrierDelta;
            overlay["InlineFleetCarrierCargo"] = preferences.InlineFleetCarrierCargo;
            overlay["CollapseCoveredGroups"] = preferences.CollapseCoveredGroups;
            overlay["HideCollapsedGroups"] = preferences.HideCollapsedGroups;
            overlay["HideRowBadges"] = preferences.HideRowBadges;
            overlay["SortNeedsAscendingAtCarriers"] = preferences.SortNeedsAscendingAtCarriers;
            overlay["HighlightAlmostCoveredFleetCarrierLoads"] = preferences.HighlightAlmostCoveredFleetCarrierLoads;
            overlay["UseCompactScrollingCommoditiesList"] = preferences.UseCompactScrollingCommoditiesList;
        });
    }

    public void SaveFleetCarrierCargoSyncEnabled(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject colonization = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            colonization["FleetCarrierCargoSyncEnabled"] = enabled;
        });
    }

    public void SaveShipCargoPublishingEnabled(bool enabled)
    {
        documentStore.Update(root =>
        {
            JsonObject colonization = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            colonization["ShipCargoPublishingEnabled"] = enabled;
        });
    }

    public void SaveBuildSiteRepairVisits(IEnumerable<ColonizationBuildSiteRepairVisit> visits)
    {
        ArgumentNullException.ThrowIfNull(visits);
        ColonizationBuildSiteRepairVisit[] normalized = visits
            .Where(visit => visit.MarketId > 0 && !string.IsNullOrWhiteSpace(visit.StationKey))
            .Select(visit => visit with { StationKey = visit.StationKey.Trim().ToLowerInvariant() })
            .Distinct()
            .TakeLast(50)
            .ToArray();
        documentStore.Update(root =>
        {
            JsonObject colonization = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            colonization["BuildSiteRepairVisits"] = new JsonArray(
                normalized
                    .Select(visit => new JsonObject
                    {
                        ["MarketId"] = visit.MarketId,
                        ["StationKey"] = visit.StationKey,
                    })
                    .ToArray<JsonNode?>()
            );
        });
    }

    /// <summary>Loads valid retained deliveries individually so a malformed entry cannot discard other deliveries.</summary>
    public IReadOnlyList<ColonizationPendingContribution> LoadPendingContributions()
    {
        return LoadPendingEntries<ColonizationPendingContribution>(
            "PendingContributions",
            entry =>
                !string.IsNullOrWhiteSpace(entry.Owner)
                && !string.IsNullOrWhiteSpace(entry.BuildId)
                && !string.IsNullOrWhiteSpace(entry.Commander)
                && !string.IsNullOrWhiteSpace(entry.EventId)
                && entry.Cargo is not null
                && (
                    entry.Requirements is null
                    || (entry.Requirements.MarketId >= 0 && entry.Requirements.Commodities is not null)
                )
        );
    }

    /// <summary>Atomically saves deliveries until Raven acknowledges them or the user reconciles their credit.</summary>
    public void SavePendingContributions(IReadOnlyList<ColonizationPendingContribution> contributions)
    {
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateSection(root, ColonizationSectionKey);
            section["PendingContributions"] = JsonSerializer.SerializeToNode(
                contributions.Select(entry => entry.CreditAcknowledged ? entry with { OutcomeUnknown = true } : entry)
            );
        });
    }

    /// <summary>Loads valid cargo writes in their saved order, skipping only entries with invalid recovery data.</summary>
    public IReadOnlyList<ColonizationPendingCargoAdjustment> LoadPendingCargoAdjustments()
    {
        return LoadPendingEntries<ColonizationPendingCargoAdjustment>(
            "PendingCargoAdjustments",
            entry => !string.IsNullOrWhiteSpace(entry.Owner) && entry.MarketId > 0 && entry.Delta is not null
        );
    }

    /// <summary>Deserializes each recovery entry independently and validates fields required by its workflow.</summary>
    private List<T> LoadPendingEntries<T>(string key, Func<T, bool> isValid)
        where T : class =>
        documentStore.Read(root =>
        {
            if (root[ColonizationSectionKey] is not JsonObject section || section[key] is not JsonArray entries)
            {
                return [];
            }

            var loaded = new List<T>();
            foreach (JsonNode? node in entries)
            {
                try
                {
                    if (node?.Deserialize<T>() is { } entry && isValid(entry))
                    {
                        loaded.Add(entry);
                    }
                }
                catch (JsonException)
                {
                    // Keep valid neighboring records when one entry has an incompatible shape.
                }
            }

            return loaded;
        });

    /// <summary>Atomically retains relative carrier updates, their profile ownership, and the pre-write baseline.</summary>
    public void SavePendingCargoAdjustments(IReadOnlyList<ColonizationPendingCargoAdjustment> adjustments)
    {
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateSection(root, ColonizationSectionKey);
            section["PendingCargoAdjustments"] = JsonSerializer.SerializeToNode(adjustments);
        });
    }

    /// <summary>Loads valid legacy build-type migrations in saved order, skipping malformed entries.</summary>
    public IReadOnlyList<ColonizationPendingBuildTypeMigration> LoadPendingBuildTypeMigrations()
    {
        return LoadPendingEntries<ColonizationPendingBuildTypeMigration>(
            ColonizationPendingBuildTypeMigration.StorageKey,
            entry =>
                !string.IsNullOrWhiteSpace(entry.Owner)
                && !string.IsNullOrWhiteSpace(entry.BuildId)
                && !string.IsNullOrWhiteSpace(entry.BuildType)
        );
    }

    /// <summary>Atomically retains pending legacy build-type migrations across restarts.</summary>
    public void SavePendingBuildTypeMigrations(IReadOnlyList<ColonizationPendingBuildTypeMigration> migrations)
    {
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateSection(root, ColonizationSectionKey);
            section[ColonizationPendingBuildTypeMigration.StorageKey] = JsonSerializer.SerializeToNode(migrations);
        });
    }
}

public sealed record ColonizationOverlayPreferences(
    bool AutoShow,
    bool ShowOnRightPanel,
    bool ShowFleetCarrierCargo,
    bool ShowFleetCarrierDelta,
    bool InlineFleetCarrierCargo,
    bool CollapseCoveredGroups,
    bool HighlightAlmostCoveredFleetCarrierLoads,
    bool UseCompactScrollingCommoditiesList
)
{
    /// <summary>Omits collapsed categories entirely instead of displaying their heading and summary.</summary>
    public bool HideCollapsedGroups { get; init; }

    /// <summary>Hides status and assignment labels beside commodities while retaining completion checkmarks.</summary>
    public bool HideRowBadges { get; init; }

    /// <summary>Shows one ascending NEED list while docked at a fleet or squadron carrier.</summary>
    public bool SortNeedsAscendingAtCarriers { get; init; }

    public static ColonizationOverlayPreferences Default { get; } =
        new(
            AutoShow: true,
            ShowOnRightPanel: true,
            ShowFleetCarrierCargo: true,
            ShowFleetCarrierDelta: false,
            InlineFleetCarrierCargo: false,
            CollapseCoveredGroups: true,
            HighlightAlmostCoveredFleetCarrierLoads: false,
            UseCompactScrollingCommoditiesList: false
        );
}
