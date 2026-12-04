using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Network;

internal sealed record EddnLocationContext(string systemName, long systemAddress, double[] starPosition);

internal sealed record EddnMessageContext(
    EddnLocationContext? location,
    bool? horizons,
    bool? odyssey,
    string? statusBodyName = null,
    string? trackedBodyName = null,
    int? trackedBodyId = null,
    EliteStatus? status = null,
    bool isLegacy = false
);

internal enum MarketIdStatus
{
    Missing,
    Valid,
    NoMarketSentinel,
    Invalid,
}

internal readonly record struct MarketIdInfo(MarketIdStatus Status, long Value = 0);

internal sealed record EddnPreparedMessage(string eventName, string schemaRef, JObject message)
{
    /// <summary>Identifies original journal evidence without including local metadata in the EDDN payload.</summary>
    public string? SourceRecordIdentity { get; init; }
}

/// <summary>
/// Builds schema-specific EDDN messages from journal events and the
/// companion JSON files written by Elite Dangerous.
/// </summary>
internal static class EddnMessageSanitizer
{
    private const string schemaRoot = "https://eddn.edcd.io/schemas/";
    private const string horizonsSku = "ELITE_HORIZONS_V_PLANETARY_LANDINGS";
    private const string EventKey = "event";
    private const string TimestampKey = "timestamp";
    private const string DockedEvent = "Docked";
    private const string FsdJumpEvent = "FSDJump";
    private const string CarrierJumpEvent = "CarrierJump";
    private const string ScanEvent = "Scan";
    private const string ScanOrganicEvent = "ScanOrganic";
    private const string ScanTypeProperty = "ScanType";
    private const string GenusProperty = "Genus";
    private const string SpeciesProperty = "Species";
    private const string VariantProperty = "Variant";
    private const string MercCoinsPriceProperty = "BuyMercCoinsPrice";
    private const string LocationEvent = "Location";
    private const string SaasSignalsFoundEvent = "SAASignalsFound";
    private const string MarketEvent = "Market";
    private const string OutfittingEvent = "Outfitting";
    private const string ShipyardEvent = "Shipyard";
    private const string FcmaterialsEvent = "FCMaterials";
    private const string NavrouteEvent = "NavRoute";
    private const string CodexEntryEvent = "CodexEntry";
    private const string ApproachSettlementEvent = "ApproachSettlement";
    private const string DockingDeniedEvent = "DockingDenied";
    private const string DockingGrantedEvent = "DockingGranted";
    private const string FssAllBodiesFoundEvent = "FSSAllBodiesFound";
    private const string FssBodySignalsEvent = "FSSBodySignals";
    private const string FssDiscoveryScanEvent = "FSSDiscoveryScan";
    private const string NavBeaconScanEvent = "NavBeaconScan";
    private const string ScanBaryCentreEvent = "ScanBaryCentre";
    private const string SystemProperty = "System";
    private const string StarSystemProperty = "StarSystem";
    private const string SystemNameProperty = "SystemName";
    private const string SystemAddressProperty = "SystemAddress";
    private const string StarPosProperty = "StarPos";
    private const string NameProperty = "Name";
    private const string RegionProperty = "Region";
    private const string CategoryProperty = "Category";
    private const string SubCategoryProperty = "SubCategory";
    private const string NearestDestinationProperty = "NearestDestination";
    private const string VoucherAmountProperty = "VoucherAmount";
    private const string TraitsProperty = "Traits";
    private const string BodyIdProperty = "BodyID";
    private const string BodyNameProperty = "BodyName";
    private const string StationNameProperty = "StationName";
    private const string StationTypeProperty = "StationType";
    private const string ReasonProperty = "Reason";
    private const string CountProperty = "Count";
    private const string LatitudeProperty = "Latitude";
    private const string LongitudeProperty = "Longitude";
    private const string MarketIdProperty = "MarketID";
    private const string BodyProperty = "Body";
    private const string IdProperty = "id";
    private const string NameSourceProperty = "Name";
    private const string MeanPriceSourceProperty = "MeanPrice";
    private const string BuyPriceSourceProperty = "BuyPrice";
    private const string StockSourceProperty = "Stock";
    private const string StockBracketSourceProperty = "StockBracket";
    private const string SellPriceSourceProperty = "SellPrice";
    private const string DemandSourceProperty = "Demand";
    private const string DemandBracketSourceProperty = "DemandBracket";
    private const string MarketIdResultKey = "marketId";
    private const string StationNameResultKey = "stationName";
    private const string SystemNameResultKey = "systemName";
    private const string SignalNameKey = "SignalName";
    private const string SignalTypeKey = "SignalType";
    private const string IsStationKey = "IsStation";
    private const string UsstypeKey = "USSType";
    private const string SpawningStateKey = "SpawningState";
    private const string SpawningFactionKey = "SpawningFaction";
    private const string SpawningPowerKey = "SpawningPower";
    private const string OpposingPowerKey = "OpposingPower";
    private const string ThreatLevelKey = "ThreatLevel";
    private const string ItemsKey = "Items";
    private const string EntryIdProperty = "EntryID";
    private const string WantedProperty = "Wanted";
    private const string ActiveFineProperty = "ActiveFine";
    private const string CockpitBreachProperty = "CockpitBreach";
    private const string BoostUsedProperty = "BoostUsed";
    private const string FuelLevelProperty = "FuelLevel";
    private const string FuelUsedProperty = "FuelUsed";
    private const string JumpDistProperty = "JumpDist";
    private const string RouteProperty = "Route";
    private const string CommoditiesProperty = "commodities";
    private const string CarrierNameProperty = "CarrierName";
    private const string CarrierIdProperty = "CarrierID";
    private const string SignalsProperty = "Signals";
    private const string BodyCountProperty = "BodyCount";
    private const string NonBodyCountProperty = "NonBodyCount";
    private const string NumBodiesProperty = "NumBodies";
    private const string ModulesProperty = "modules";
    private const string ShipsProperty = "ships";
    private const string StationTypeResultKey = "stationType";
    private const string StockProperty = "stock";
    private const string DemandProperty = "demand";
    private const string CarrierDockingAccessSourceProperty = "CarrierDockingAccess";
    private const string PriceProperty = "Price";
    private const string CarrierDockingAccessProperty = "carrierDockingAccess";
    private const string StarClassProperty = "StarClass";
    private const string LandingPadProperty = "LandingPad";
    private const string TheEventDidNotMatchTrackedSystemMessage = "the event did not match the tracked system";
    private const string TemporaryStationReason = "the station is a temporary Operations instance";
    private const string InvalidMarketIdReason = "the station MarketID was outside persistent galaxy bounds";
    private const long TemporaryMarketIdMin = 127_000_000;
    private const long TemporaryMarketIdMax = 127_999_999;
    private static readonly TimeSpan regexTimeout = TimeSpan.FromSeconds(1);
    private static readonly string[] RequiredCommodityNumericFields =
    [
        "name",
        "meanPrice",
        "buyPrice",
        "stock",
        "sellPrice",
        "demand",
    ];
    private static readonly string[] CommodityStatusFlags = ["Producer", "Consumer", "Rare"];
    private static readonly string[] JournalDisallowedKeys =
    [
        ActiveFineProperty,
        CockpitBreachProperty,
        BoostUsedProperty,
        FuelLevelProperty,
        FuelUsedProperty,
        JumpDistProperty,
        LatitudeProperty,
        LongitudeProperty,
        WantedProperty,
        "IsNewEntry",
        "NewTraitsDiscovered",
        TraitsProperty,
        VoucherAmountProperty,
    ];
    private static readonly HashSet<string> PersonalDataKeys = new(StringComparer.Ordinal)
    {
        "FID",
        "Commander",
        "Credits",
        "Loan",
        "ShipID",
        "ShipName",
        "ShipIdent",
        "FuelCapacity",
        "Reputation",
        "MyReputation",
        WantedProperty,
        ActiveFineProperty,
        "Bounty",
    };

    private static readonly string[] NavRouteFields =
    [
        StarSystemProperty,
        SystemAddressProperty,
        StarPosProperty,
        StarClassProperty,
    ];
    private static readonly string[] CodexRequiredProperties =
    [
        SystemProperty,
        NameProperty,
        RegionProperty,
        CategoryProperty,
        SubCategoryProperty,
    ];

    private static readonly HashSet<string> genericEvents = new(StringComparer.Ordinal)
    {
        DockedEvent,
        FsdJumpEvent,
        CarrierJumpEvent,
        ScanEvent,
        LocationEvent,
        SaasSignalsFoundEvent,
    };

    private static readonly HashSet<string> companionEvents = new(StringComparer.Ordinal)
    {
        MarketEvent,
        OutfittingEvent,
        ShipyardEvent,
        FcmaterialsEvent,
        NavrouteEvent,
    };

    private static readonly Regex canonicalCommodityName = new(
        @"^\$(.+)_name;$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        regexTimeout
    );

    private static readonly Regex isoTimestampPattern = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:[Zz]|[+-]\d{2}:\d{2})?$",
        RegexOptions.CultureInvariant,
        regexTimeout
    );

    private static readonly Regex moduleName = new(
        @"^Hpt_|^Int_|(?<=_)Armour_",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        regexTimeout
    );

    internal static bool isCompanionEvent(string? eventName)
    {
        return eventName != null && companionEvents.Contains(eventName);
    }

    internal static bool IsValidStarPosition(string? systemName, double[]? starPosition)
    {
        if (starPosition is not { Length: 3 } || starPosition.Any(value => !double.IsFinite(value)))
        {
            return false;
        }

        // [0, 0, 0] is only valid for Sol; elsewhere it is an uninitialized placeholder (GEN-032).
        return starPosition[0] != 0
            || starPosition[1] != 0
            || starPosition[2] != 0
            || string.Equals(systemName, "Sol", StringComparison.Ordinal);
    }

    internal static EddnLocationContext? getLocation(JObject raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        string? eventName = raw.Value<string>(EventKey);
        if (eventName is not (LocationEvent or FsdJumpEvent or CarrierJumpEvent))
        {
            return null;
        }

        string? systemName = raw.Value<string>(StarSystemProperty);
        if (
            string.IsNullOrWhiteSpace(systemName)
            || !TryReadPositiveInt64(raw[SystemAddressProperty], out long systemAddress)
            || !TryGetValidStarPosition(raw[StarPosProperty], systemName, out double[]? starPosition)
        )
        {
            return null;
        }

        return new EddnLocationContext(systemName, systemAddress, starPosition!);
    }

    /// <summary>Selects and validates an allowed journal schema while excluding temporary Operations stations.</summary>
    internal static bool tryBuildJournal(
        JObject raw,
        EddnMessageContext context,
        out EddnPreparedMessage? prepared,
        out string reason
    )
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(context);

        prepared = null;
        string? eventName = raw.Value<string>(EventKey);
        if (string.IsNullOrWhiteSpace(eventName))
        {
            reason = "the journal event name was missing";
            return false;
        }

        if (!TryValidateMarketId(raw, requirePersistentMarket: false, out reason))
        {
            return false;
        }

        if (genericEvents.Contains(eventName))
        {
            return tryBuildGenericJournal(raw, context, out prepared, out reason);
        }

        if (
            !tryBuildSpecificJournalMessage(
                eventName,
                raw,
                context,
                out JObject? message,
                out string? schema,
                out reason
            )
        )
        {
            return false;
        }

        return finalizeJournalMessage(eventName, schema, message!, out prepared, out reason);
    }

    private static bool tryBuildSpecificJournalMessage(
        string eventName,
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        message = null;
        schema = string.Empty;
        reason = string.Empty;
        return eventName switch
        {
            CodexEntryEvent => tryBuildCodexEntry(raw, context, out message, out schema, out reason),
            ScanOrganicEvent => tryBuildScanOrganic(raw, context, out message, out schema, out reason),
            ApproachSettlementEvent => tryBuildApproachSettlement(raw, context, out message, out schema, out reason),
            DockingDeniedEvent => tryBuildDockingDenied(raw, context, out message, out schema, out reason),
            DockingGrantedEvent => tryBuildDockingGranted(raw, context, out message, out schema, out reason),
            FssAllBodiesFoundEvent => tryBuildFssAllBodiesFound(raw, context, out message, out schema, out reason),
            FssBodySignalsEvent => tryBuildFssBodySignals(raw, context, out message, out schema, out reason),
            FssDiscoveryScanEvent => tryBuildFssDiscoveryScan(raw, context, out message, out schema, out reason),
            NavBeaconScanEvent => tryBuildNavBeaconScan(raw, context, out message, out schema, out reason),
            ScanBaryCentreEvent => tryBuildScanBaryCentre(raw, context, out message, out schema, out reason),
            _ => failUnsupportedEvent(out message, out schema, out reason),
        };
    }

    private static bool failUnsupportedEvent(out JObject? message, out string schema, out string reason)
    {
        message = null;
        schema = string.Empty;
        reason = "the event has no EDDN schema supported by SrvSurvey";
        return false;
    }

    private static bool finalizeJournalMessage(
        string eventName,
        string schema,
        JObject message,
        out EddnPreparedMessage? prepared,
        out string reason
    )
    {
        prepared = null;
        SanitizeToken(message);
        if (!TryNormalizeTimestampToUtc(message))
        {
            reason = "timestamp was missing or invalid";
            return false;
        }
        if (eventName == CodexEntryEvent && !hasValidCodexStrings(message, out reason))
        {
            return false;
        }

        if (!hasRequiredFields(message, eventName, out reason))
        {
            return false;
        }

        prepared = new EddnPreparedMessage(eventName, schemaRoot + schema, message);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildCodexEntry(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "codexentry/1";
        message = null;
        if (!hasMatchingLocation(raw, context, SystemProperty))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        message = select(
            raw,
            TimestampKey,
            EventKey,
            SystemProperty,
            SystemAddressProperty,
            EntryIdProperty,
            NameProperty,
            RegionProperty,
            CategoryProperty,
            LatitudeProperty,
            LongitudeProperty,
            SubCategoryProperty,
            NearestDestinationProperty,
            VoucherAmountProperty,
            TraitsProperty,
            BodyIdProperty,
            BodyNameProperty
        );
        RemoveBlankString(message, BodyNameProperty);
        RemoveInvalidOptionalLatLong(message);
        message[StarPosProperty] = position(context.location!);
        addFlags(message, context);
        FillCodexBodyContext(message, context);
        reason = string.Empty;
        return true;
    }

    private static void FillCodexBodyContext(JObject message, EddnMessageContext context)
    {
        bool bodyNamesAgree = BodyNamesAgree(context);
        TryFillCodexBodyName(message, context, bodyNamesAgree);
        TryFillCodexBodyId(message, context, bodyNamesAgree);
    }

    private static bool BodyNamesAgree(EddnMessageContext context)
    {
        return !string.IsNullOrWhiteSpace(context.statusBodyName)
            && string.Equals(context.statusBodyName, context.trackedBodyName, StringComparison.Ordinal);
    }

    /// <summary>Adds a known Status body name only when it does not conflict with the event's body identity.</summary>
    private static void TryFillCodexBodyName(JObject message, EddnMessageContext context, bool bodyNamesAgree)
    {
        if (
            message.ContainsKey(BodyNameProperty)
            || string.IsNullOrWhiteSpace(context.statusBodyName)
            || (
                message.ContainsKey(BodyIdProperty)
                && (!bodyNamesAgree || message.Value<int?>(BodyIdProperty) != context.trackedBodyId)
            )
        )
        {
            return;
        }

        message[BodyNameProperty] = context.statusBodyName;
    }

    /// <summary>Publishes location-checked sampling evidence without the game's unreliable Analyse coordinates.</summary>
    private static bool tryBuildScanOrganic(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "scanorganic/1";
        message = null;
        int? bodyId = raw.Value<int?>(BodyIdProperty) ?? raw.Value<int?>(BodyProperty);
        if (
            !hasMatchingLocation(raw, context, raw.ContainsKey(StarSystemProperty) ? StarSystemProperty : null)
            || bodyId is not >= 0
            || raw.Value<string>(ScanTypeProperty) is not ("Log" or "Sample")
            || raw[GenusProperty]?.Type != JTokenType.String
            || raw[SpeciesProperty]?.Type != JTokenType.String
        )
        {
            reason = "the organic scan lacked matching location or supported sampling evidence";
            return false;
        }

        message = select(
            raw,
            TimestampKey,
            EventKey,
            ScanTypeProperty,
            GenusProperty,
            SpeciesProperty,
            VariantProperty,
            SystemAddressProperty,
            BodyNameProperty
        );
        RemoveBlankString(message, BodyNameProperty);
        RemoveBlankString(message, VariantProperty);
        message[StarSystemProperty] = context.location!.systemName;
        message[StarPosProperty] = position(context.location);
        message[BodyIdProperty] = bodyId;
        bool matchingBody =
            BodyNamesAgree(context)
            && context.trackedBodyId == bodyId
            && (
                !message.ContainsKey(BodyNameProperty)
                || message.Value<string>(BodyNameProperty) == context.statusBodyName
            );
        if (matchingBody)
        {
            message[BodyNameProperty] ??= context.statusBodyName;
            AddSurfaceCoordinates(message, context.status, GetEventTimestamp(raw));
        }
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    /// <summary>Reads game time without substituting the uploader's wall clock.</summary>
    internal static DateTimeOffset? GetEventTimestamp(JObject source) =>
        TryParseTimestampToken(source[TimestampKey], out DateTimeOffset timestamp) ? timestamp : null;

    /// <summary>Copies finite surface coordinates only from Status with a matching event timestamp.</summary>
    private static void AddSurfaceCoordinates(JObject message, EliteStatus? status, DateTimeOffset? eventTimestamp)
    {
        if (
            status is { Latitude: { } latitude, Longitude: { } longitude }
            && eventTimestamp.HasValue
            && status.Timestamp == eventTimestamp
            && (status.Flags & StatusFlags.HasLatLong) != 0
            && IsValidLatLong(latitude, longitude)
        )
        {
            message[LatitudeProperty] = latitude;
            message[LongitudeProperty] = longitude;
        }
    }

    private static void TryFillCodexBodyId(JObject message, EddnMessageContext context, bool bodyNamesAgree)
    {
        if (
            message.ContainsKey(BodyIdProperty)
            || !context.trackedBodyId.HasValue
            || !bodyNamesAgree
            || (
                message.ContainsKey(BodyNameProperty)
                && !string.Equals(
                    message.Value<string>(BodyNameProperty),
                    context.statusBodyName,
                    StringComparison.Ordinal
                )
            )
        )
        {
            return;
        }

        message[BodyIdProperty] = context.trackedBodyId.Value;
    }

    private static bool tryBuildApproachSettlement(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "approachsettlement/1";
        message = null;
        if (!hasMatchingLocation(raw, context))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        message = select(
            raw,
            TimestampKey,
            EventKey,
            SystemAddressProperty,
            NameProperty,
            MarketIdProperty,
            BodyIdProperty,
            BodyNameProperty,
            LatitudeProperty,
            LongitudeProperty,
            "StationGovernment",
            "StationAllegiance",
            "StationEconomies",
            "StationFaction",
            "StationServices",
            "StationEconomy"
        );
        if (!HasValidRequiredLatLong(message))
        {
            message = null;
            reason = "ApproachSettlement coordinates were missing or out of range";
            return false;
        }

        message[StarSystemProperty] = context.location!.systemName;
        message[StarPosProperty] = position(context.location);
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildDockingDenied(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "dockingdenied/1";
        message = select(
            raw,
            TimestampKey,
            EventKey,
            MarketIdProperty,
            StationNameProperty,
            StationTypeProperty,
            ReasonProperty
        );
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildDockingGranted(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "dockinggranted/1";
        message = select(
            raw,
            TimestampKey,
            EventKey,
            MarketIdProperty,
            StationNameProperty,
            StationTypeProperty,
            LandingPadProperty
        );
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildFssAllBodiesFound(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "fssallbodiesfound/1";
        message = null;
        if (!hasMatchingLocation(raw, context, SystemNameProperty))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        message = select(raw, TimestampKey, EventKey, SystemNameProperty, SystemAddressProperty, CountProperty);
        message[StarPosProperty] = position(context.location!);
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildFssBodySignals(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "fssbodysignals/1";
        message = null;
        if (!hasMatchingLocation(raw, context))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        message = select(
            raw,
            TimestampKey,
            EventKey,
            SystemAddressProperty,
            BodyIdProperty,
            BodyNameProperty,
            SignalsProperty
        );
        message[StarSystemProperty] = context.location!.systemName;
        message[StarPosProperty] = position(context.location);
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildFssDiscoveryScan(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "fssdiscoveryscan/1";
        message = null;
        if (!hasMatchingLocation(raw, context, SystemNameProperty))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        message = select(
            raw,
            TimestampKey,
            EventKey,
            SystemNameProperty,
            SystemAddressProperty,
            BodyCountProperty,
            NonBodyCountProperty
        );
        message[StarPosProperty] = position(context.location!);
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildNavBeaconScan(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "navbeaconscan/1";
        message = null;
        if (!hasMatchingLocation(raw, context))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        message = select(raw, TimestampKey, EventKey, SystemAddressProperty, NumBodiesProperty);
        message[StarSystemProperty] = context.location!.systemName;
        message[StarPosProperty] = position(context.location);
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildScanBaryCentre(
        JObject raw,
        EddnMessageContext context,
        out JObject? message,
        out string schema,
        out string reason
    )
    {
        schema = "scanbarycentre/1";
        message = null;
        if (!hasMatchingLocation(raw, context, StarSystemProperty))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        message = select(
            raw,
            TimestampKey,
            EventKey,
            StarSystemProperty,
            SystemAddressProperty,
            BodyIdProperty,
            "SemiMajorAxis",
            "Eccentricity",
            "OrbitalInclination",
            "Periapsis",
            "OrbitalPeriod",
            "AscendingNode",
            "MeanAnomaly"
        );
        message[StarPosProperty] = position(context.location!);
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    /// <summary>Builds supported companion reports using the schema appropriate to the available catalog detail.</summary>
    internal static bool tryBuildCompanion(
        JObject companion,
        EddnMessageContext context,
        out EddnPreparedMessage? prepared,
        out string reason
    )
    {
        ArgumentNullException.ThrowIfNull(companion);
        ArgumentNullException.ThrowIfNull(context);

        prepared = null;
        string? eventName = companion.Value<string>(EventKey);
        if (
            !TryValidateMarketId(
                companion,
                requirePersistentMarket: eventName
                    is MarketEvent
                        or OutfittingEvent
                        or ShipyardEvent
                        or FcmaterialsEvent,
                out reason
            )
        )
        {
            return false;
        }

        JObject message;
        string schema;
        switch (eventName)
        {
            case MarketEvent:
                schema = "commodity/3";
                message = buildCommodity(companion, context);
                break;

            case OutfittingEvent:
                message = buildOutfitting(companion, context, out bool detailedModules);
                schema = detailedModules ? "outfitting/3" : "outfitting/2";
                break;

            case ShipyardEvent:
                schema = "shipyard/2";
                message = buildShipyard(companion, context);
                break;

            case FcmaterialsEvent:
                schema = "fcmaterials_journal/1";
                message = buildFleetCarrierMaterials(companion, context);
                break;

            case NavrouteEvent:
                schema = "navroute/1";
                if (!tryBuildNavRoute(companion, context, out JObject? navRoute, out reason))
                {
                    return false;
                }
                message = navRoute!;
                break;

            default:
                reason = "the companion file event is not supported by EDDN";
                return false;
        }

        SanitizeToken(message);
        if (!TryNormalizeTimestampToUtc(message))
        {
            reason = "timestamp was missing or invalid";
            return false;
        }
        if (!hasRequiredFields(message, eventName, out reason))
        {
            return false;
        }

        prepared = new EddnPreparedMessage(eventName, schemaRoot + schema, message);
        reason = string.Empty;
        return true;
    }

    internal static bool tryBuildSignalBatch(
        IReadOnlyList<JObject> pendingSignals,
        EddnLocationContext? location,
        bool? horizons,
        bool? odyssey,
        out EddnPreparedMessage? prepared,
        out string reason,
        bool isLegacy = false
    )
    {
        ArgumentNullException.ThrowIfNull(pendingSignals);
        prepared = null;
        if (pendingSignals.Count == 0)
        {
            reason = "the signal batch was empty";
            return false;
        }
        if (location == null || !IsValidStarPosition(location.systemName, location.starPosition))
        {
            reason = "the system location for the signal batch was unknown";
            return false;
        }

        var signals = new JArray();
        foreach (JObject raw in pendingSignals)
        {
            if (
                !TryReadPositiveInt64(raw[SystemAddressProperty], out long signalAddress)
                || signalAddress != location.systemAddress
                || raw.Value<string>(UsstypeKey) == "$USS_Type_MissionTarget;"
            )
            {
                continue;
            }

            JObject signal = select(
                raw,
                TimestampKey,
                SignalNameKey,
                SignalTypeKey,
                IsStationKey,
                UsstypeKey,
                SpawningStateKey,
                SpawningFactionKey,
                SpawningPowerKey,
                OpposingPowerKey,
                ThreatLevelKey
            );
            if (TryNormalizeTimestampToUtc(signal) && hasValue(signal, SignalNameKey))
            {
                signals.Add(signal);
            }
        }

        if (signals.Count == 0)
        {
            reason = "no public signals remained after filtering";
            return false;
        }

        var message = new JObject
        {
            [EventKey] = "FSSSignalDiscovered",
            [TimestampKey] = signals[0][TimestampKey]!.DeepClone(),
            [SystemAddressProperty] = location.systemAddress,
            [StarSystemProperty] = location.systemName,
            [StarPosProperty] = position(location),
            ["signals"] = signals,
        };
        addFlags(message, new EddnMessageContext(location, horizons, odyssey, isLegacy: isLegacy));
        SanitizeToken(message);

        prepared = new EddnPreparedMessage("FSSSignalDiscovered", schemaRoot + "fsssignaldiscovered/1", message);
        reason = string.Empty;
        return true;
    }

    private static bool tryBuildGenericJournal(
        JObject raw,
        EddnMessageContext context,
        out EddnPreparedMessage? prepared,
        out string reason
    )
    {
        prepared = null;
        string eventName = raw.Value<string>(EventKey)!;
        bool requireStarSystem = eventName is FsdJumpEvent or CarrierJumpEvent or LocationEvent;
        if (!hasMatchingLocation(raw, context, StarSystemProperty, requireSystemName: requireStarSystem))
        {
            reason = TheEventDidNotMatchTrackedSystemMessage;
            return false;
        }

        var message = new JObject(raw);
        remove(message, JournalDisallowedKeys);
        removeFactionPersonalData(message);
        SanitizeToken(message, stripPersonalData: true);

        if (!hasValue(message, StarSystemProperty))
        {
            message[StarSystemProperty] = context.location!.systemName;
        }

        string finalSystemName = message.Value<string>(StarSystemProperty)!;
        if (!TryGetValidStarPosition(message[StarPosProperty], finalSystemName, out _))
        {
            message[StarPosProperty] = position(context.location!);
        }

        addFlags(message, context);
        if (!TryNormalizeTimestampToUtc(message))
        {
            reason = "timestamp was missing or invalid";
            return false;
        }
        if (!hasRequiredFields(message, eventName, out reason))
        {
            return false;
        }

        prepared = new EddnPreparedMessage(eventName, schemaRoot + "journal/1", message);
        reason = string.Empty;
        return true;
    }

    private static JObject buildCommodity(JObject source, EddnMessageContext context)
    {
        var commodities = new List<JObject>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JToken item in source[ItemsKey] as JArray ?? [])
        {
            if (
                item is not JObject commodity
                || commodity
                    .Value<string>(CategoryProperty)
                    ?.Contains("NonMarketable", StringComparison.OrdinalIgnoreCase) == true
                || !string.IsNullOrWhiteSpace(commodity.Value<string>("Legality"))
            )
            {
                continue;
            }

            string? name = canonicalCommodity(commodity.Value<string>(NameSourceProperty));
            if (
                string.IsNullOrWhiteSpace(name)
                || name.Equals("drones", StringComparison.OrdinalIgnoreCase)
                || !seenNames.Add(name)
            )
            {
                continue;
            }

            var output = new JObject
            {
                ["name"] = name,
                ["meanPrice"] = commodity.Value<int?>(MeanPriceSourceProperty),
                ["buyPrice"] = commodity.Value<int?>(BuyPriceSourceProperty),
                [StockProperty] = commodity.Value<int?>(StockSourceProperty),
                ["stockBracket"] = commodity[StockBracketSourceProperty]?.DeepClone(),
                ["sellPrice"] = commodity.Value<int?>(SellPriceSourceProperty),
                [DemandProperty] = commodity.Value<int?>(DemandSourceProperty),
                ["demandBracket"] = commodity[DemandBracketSourceProperty]?.DeepClone(),
            };
            if (
                RequiredCommodityNumericFields.Any(field => !hasValue(output, field))
                || !IsValidBracket(output["stockBracket"])
                || !IsValidBracket(output["demandBracket"])
            )
            {
                seenNames.Remove(name);
                continue;
            }
            var statusFlags = new JArray();
            foreach (string? flag in CommodityStatusFlags.Where(flag => commodity.Value<bool?>(flag) == true))
            {
                statusFlags.Add(flag);
            }
            if (statusFlags.Count > 0)
            {
                output["statusFlags"] = statusFlags;
            }

            commodities.Add(output);
        }

        var sorted = new JArray(commodities.OrderBy(item => item.Value<string>("name"), StringComparer.Ordinal));
        var message = new JObject
        {
            [SystemNameResultKey] = source.Value<string>(StarSystemProperty),
            [StationNameResultKey] = source.Value<string>(StationNameProperty),
            [StationTypeResultKey] = source.Value<string>(StationTypeProperty),
            [MarketIdResultKey] = ReadMarketIdToken(source),
            [TimestampKey] = source[TimestampKey]?.DeepClone(),
            [CommoditiesProperty] = sorted,
        };
        string? access = source.Value<string>(CarrierDockingAccessSourceProperty);
        if (!string.IsNullOrWhiteSpace(access))
        {
            message[CarrierDockingAccessProperty] = access;
        }

        addFlags(message, context);
        return message;
    }

    /// <summary>Uses detailed module identities and prices when complete, falling back to the supported legacy list.</summary>
    private static JObject buildOutfitting(JObject source, EddnMessageContext context, out bool detailedModules)
    {
        var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var details = new Dictionary<long, JObject>();
        bool completeDetails = true;
        foreach (JToken item in source[ItemsKey] as JArray ?? [])
        {
            if (item is not JObject module)
            {
                continue;
            }

            string? name = module.Value<string>(NameProperty);
            string? sku = module.Value<string>("sku") ?? module.Value<string>("SKU");
            if (
                string.IsNullOrWhiteSpace(name)
                || !moduleName.IsMatch(name)
                || name.Equals("Int_PlanetApproachSuite", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(sku) && !sku.Equals(horizonsSku, StringComparison.Ordinal))
            )
            {
                continue;
            }
            modules.Add(normalizeModuleName(name));
            if (TryGetModuleDetails(module, out long id, out JObject? detail))
            {
                details.TryAdd(id, detail!);
            }
            else
            {
                completeDetails = false;
            }
        }

        detailedModules = completeDetails && details.Count > 0;

        var message = new JObject
        {
            [SystemNameResultKey] = source.Value<string>(StarSystemProperty),
            [StationNameResultKey] = source.Value<string>(StationNameProperty),
            [MarketIdResultKey] = ReadMarketIdToken(source),
            [TimestampKey] = source[TimestampKey]?.DeepClone(),
            [ModulesProperty] = detailedModules
                ? new JArray(
                    details
                        .Values.OrderBy(value => value.Value<string>(NameProperty), StringComparer.Ordinal)
                        .ThenBy(value => value.Value<long>(IdProperty))
                )
                : new JArray(modules.OrderBy(value => value, StringComparer.Ordinal)),
        };
        addFlags(message, context);
        return message;
    }

    /// <summary>Keeps legacy name-only catalogs usable without inventing module IDs or credit prices.</summary>
    private static bool TryGetModuleDetails(JObject module, out long id, out JObject? detail)
    {
        id = 0;
        detail = null;
        JToken? coins = module[MercCoinsPriceProperty];
        if (
            module[IdProperty]?.Type != JTokenType.Integer
            || module[BuyPriceSourceProperty]?.Type != JTokenType.Integer
            || (coins is not null && coins.Type != JTokenType.Integer)
        )
        {
            return false;
        }
        id = module.Value<long>(IdProperty);
        if (id <= 0 || module.Value<long>(BuyPriceSourceProperty) < 0 || (coins?.Value<long>() ?? 0) < 0)
        {
            return false;
        }
        detail = select(module, IdProperty, NameProperty, BuyPriceSourceProperty, MercCoinsPriceProperty);
        detail[NameProperty] = normalizeModuleName(module.Value<string>(NameProperty)!);
        detail[MercCoinsPriceProperty] ??= 0;
        return true;
    }

    internal static MarketIdInfo ReadMarketId(JObject source)
    {
        JToken? token = source[MarketIdProperty] ?? source[MarketIdResultKey];
        if (token is null || token.Type == JTokenType.Null)
        {
            return new MarketIdInfo(MarketIdStatus.Missing);
        }

        if (!TryReadInt64(token, out long value, out bool isUInt64Max))
        {
            return new MarketIdInfo(MarketIdStatus.Invalid);
        }

        return isUInt64Max
            ? new MarketIdInfo(MarketIdStatus.NoMarketSentinel)
            : new MarketIdInfo(MarketIdStatus.Valid, value);
    }

    private static JValue? ReadMarketIdToken(JObject source)
    {
        MarketIdInfo marketId = ReadMarketId(source);
        return marketId.Status == MarketIdStatus.Valid ? new JValue(marketId.Value) : null;
    }

    private static bool TryValidateMarketId(JObject source, bool requirePersistentMarket, out string reason)
    {
        MarketIdInfo marketId = ReadMarketId(source);
        switch (marketId.Status)
        {
            case MarketIdStatus.Missing:
                reason = string.Empty;
                return true;
            case MarketIdStatus.NoMarketSentinel:
                reason = requirePersistentMarket ? InvalidMarketIdReason : string.Empty;
                return !requirePersistentMarket;
            case MarketIdStatus.Valid when marketId.Value is >= TemporaryMarketIdMin and <= TemporaryMarketIdMax:
                reason = TemporaryStationReason;
                return false;
            case MarketIdStatus.Valid when marketId.Value > 0:
                reason = string.Empty;
                return true;
            default:
                reason = InvalidMarketIdReason;
                return false;
        }
    }

    private static JObject buildShipyard(JObject source, EddnMessageContext context)
    {
        var ships = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        JArray priceList = source["PriceList"] as JArray ?? source["Pricelist"] as JArray ?? [];
        foreach (JToken item in priceList)
        {
            if (item is not JObject ship)
            {
                continue;
            }

            string? type = ship.Value<string>("ShipType");
            if (!string.IsNullOrWhiteSpace(type))
            {
                ships.Add(type);
            }
        }

        var message = new JObject
        {
            [SystemNameResultKey] = source.Value<string>(StarSystemProperty),
            [StationNameResultKey] = source.Value<string>(StationNameProperty),
            [MarketIdResultKey] = ReadMarketIdToken(source),
            [TimestampKey] = source[TimestampKey]?.DeepClone(),
            [ShipsProperty] = new JArray(ships.OrderBy(value => value, StringComparer.Ordinal)),
        };
        if (ReadNullableBoolean(source, "AllowCobraMkIV") is bool allowCobra)
        {
            message["allowCobraMkIV"] = allowCobra;
        }

        addFlags(message, context);
        return message;
    }

    private static JObject buildFleetCarrierMaterials(JObject source, EddnMessageContext context)
    {
        var items = new JArray();
        foreach (JToken item in source[ItemsKey] as JArray ?? [])
        {
            if (item is not JObject material)
            {
                continue;
            }

            JObject output = select(
                material,
                IdProperty,
                NameProperty,
                PriceProperty,
                StockSourceProperty,
                DemandSourceProperty
            );
            if (
                hasValue(output, IdProperty)
                && hasValue(output, NameProperty)
                && hasValue(output, PriceProperty)
                && hasValue(output, StockSourceProperty)
                && hasValue(output, DemandSourceProperty)
            )
            {
                items.Add(output);
            }
        }

        JObject message = select(
            source,
            TimestampKey,
            EventKey,
            MarketIdProperty,
            CarrierNameProperty,
            CarrierIdProperty
        );
        message[ItemsKey] = items;
        addFlags(message, context);
        return message;
    }

    private static bool tryBuildNavRoute(
        JObject source,
        EddnMessageContext context,
        out JObject? message,
        out string reason
    )
    {
        message = null;
        if (source[RouteProperty] is not JArray sourceRoute)
        {
            reason = "NavRoute was missing its Route array";
            return false;
        }

        var route = new JArray();
        long? previousAddress = null;
        foreach (JToken item in sourceRoute)
        {
            if (!TryNormalizeNavRouteHop(item, out JObject? hop, out long systemAddress))
            {
                reason = "NavRoute contained a malformed waypoint";
                return false;
            }

            if (previousAddress == systemAddress)
            {
                continue;
            }

            previousAddress = systemAddress;
            route.Add(hop!);
        }

        message = select(source, TimestampKey, EventKey);
        message[RouteProperty] = route;
        addFlags(message, context);
        reason = string.Empty;
        return true;
    }

    private static bool TryNormalizeNavRouteHop(JToken item, out JObject? hop, out long systemAddress)
    {
        hop = null;
        systemAddress = 0;
        if (item is not JObject waypoint)
        {
            return false;
        }

        if (
            !TryReadNonBlankString(waypoint[StarSystemProperty], out string? systemName)
            || !TryReadNonBlankString(waypoint[StarClassProperty], out _)
            || !TryReadPositiveInt64(waypoint[SystemAddressProperty], out systemAddress)
            || !TryGetValidStarPosition(waypoint[StarPosProperty], systemName, out _)
        )
        {
            return false;
        }

        hop = select(waypoint, NavRouteFields);
        return true;
    }

    private static bool TryReadNonBlankString(JToken? token, out string? value)
    {
        if (
            token is { Type: JTokenType.String }
            && token.Value<string>() is { } text
            && !string.IsNullOrWhiteSpace(text)
        )
        {
            value = text;
            return true;
        }

        value = null;
        return false;
    }

    private static bool hasMatchingLocation(
        JObject raw,
        EddnMessageContext context,
        string? systemNameField = null,
        bool requireSystemName = true
    )
    {
        EddnLocationContext? location = context.location;
        if (
            location == null
            || !IsValidStarPosition(location.systemName, location.starPosition)
            || !TryReadPositiveInt64(raw[SystemAddressProperty], out long systemAddress)
            || systemAddress != location.systemAddress
        )
        {
            return false;
        }

        if (systemNameField == null)
        {
            return true;
        }

        JToken? systemNameToken = raw[systemNameField];
        if (systemNameToken is null || systemNameToken.Type == JTokenType.Null)
        {
            return !requireSystemName;
        }

        if (systemNameToken.Type != JTokenType.String)
        {
            return false;
        }

        string? eventName = systemNameToken.Value<string>();
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return !requireSystemName;
        }

        return eventName.Equals(location.systemName, StringComparison.Ordinal);
    }

    /// <summary>Rejects reports missing the fields required by their selected journal event schema.</summary>
    private static bool hasRequiredFields(JObject message, string eventName, out string reason)
    {
        string[] required = eventName switch
        {
            CodexEntryEvent =>
            [
                TimestampKey,
                EventKey,
                SystemProperty,
                StarPosProperty,
                SystemAddressProperty,
                EntryIdProperty,
            ],
            ScanOrganicEvent =>
            [
                TimestampKey,
                EventKey,
                StarSystemProperty,
                StarPosProperty,
                SystemAddressProperty,
                ScanTypeProperty,
                GenusProperty,
                SpeciesProperty,
                BodyIdProperty,
            ],
            ApproachSettlementEvent =>
            [
                TimestampKey,
                EventKey,
                StarSystemProperty,
                StarPosProperty,
                SystemAddressProperty,
                NameProperty,
                BodyIdProperty,
                BodyNameProperty,
                LatitudeProperty,
                LongitudeProperty,
            ],
            DockingDeniedEvent => [TimestampKey, EventKey, MarketIdProperty, StationNameProperty, ReasonProperty],
            DockingGrantedEvent => [TimestampKey, EventKey, MarketIdProperty, StationNameProperty],
            FssAllBodiesFoundEvent =>
            [
                TimestampKey,
                EventKey,
                SystemNameProperty,
                StarPosProperty,
                SystemAddressProperty,
                CountProperty,
            ],
            FssBodySignalsEvent =>
            [
                TimestampKey,
                EventKey,
                StarSystemProperty,
                StarPosProperty,
                SystemAddressProperty,
                BodyIdProperty,
                SignalsProperty,
            ],
            FssDiscoveryScanEvent =>
            [
                TimestampKey,
                EventKey,
                SystemNameProperty,
                StarPosProperty,
                SystemAddressProperty,
                BodyCountProperty,
                NonBodyCountProperty,
            ],
            NavBeaconScanEvent =>
            [
                TimestampKey,
                EventKey,
                StarSystemProperty,
                StarPosProperty,
                SystemAddressProperty,
                NumBodiesProperty,
            ],
            ScanBaryCentreEvent =>
            [
                TimestampKey,
                EventKey,
                StarSystemProperty,
                StarPosProperty,
                SystemAddressProperty,
                BodyIdProperty,
            ],
            MarketEvent =>
            [
                SystemNameResultKey,
                StationNameResultKey,
                MarketIdResultKey,
                TimestampKey,
                CommoditiesProperty,
            ],
            OutfittingEvent =>
            [
                SystemNameResultKey,
                StationNameResultKey,
                MarketIdResultKey,
                TimestampKey,
                ModulesProperty,
            ],
            ShipyardEvent =>
            [
                SystemNameResultKey,
                StationNameResultKey,
                MarketIdResultKey,
                TimestampKey,
                ShipsProperty,
            ],
            FcmaterialsEvent =>
            [
                TimestampKey,
                EventKey,
                MarketIdProperty,
                CarrierNameProperty,
                CarrierIdProperty,
                ItemsKey,
            ],
            NavrouteEvent => [TimestampKey, EventKey, RouteProperty],
            _ when genericEvents.Contains(eventName) =>
            [
                TimestampKey,
                EventKey,
                StarSystemProperty,
                StarPosProperty,
                SystemAddressProperty,
            ],
            _ => [],
        };

        string[] missing = required.Where(name => !hasValue(message, name)).ToArray();
        if (missing.Length > 0)
        {
            reason = "required field(s) were missing: " + string.Join(", ", missing);
            return false;
        }

        if (eventName is OutfittingEvent or ShipyardEvent && message[required[^1]] is JArray array && array.Count == 0)
        {
            reason = $"{required[^1]} was empty";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static bool hasValidCodexStrings(JObject message, out string reason)
    {
        foreach (string field in CodexRequiredProperties)
        {
            if (message[field]?.Type == JTokenType.String && string.IsNullOrWhiteSpace(message.Value<string>(field)))
            {
                reason = $"{field} was empty";
                return false;
            }
        }

        if (
            message["Traits"] is JArray traits
            && traits.Any(value => value.Type != JTokenType.String || string.IsNullOrWhiteSpace(value.Value<string>()))
        )
        {
            reason = "Traits contained an empty or non-string value";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static bool hasValue(JObject obj, string name)
    {
        JToken? value = obj[name];
        return value != null
            && value.Type != JTokenType.Null
            && (value.Type != JTokenType.String || !string.IsNullOrWhiteSpace(value.Value<string>()));
    }

    private static JObject select(JObject source, params string[] names)
    {
        var result = new JObject();
        foreach (string name in names)
        {
            if (source[name] is { Type: not JTokenType.Null } value)
            {
                result[name] = value.DeepClone();
            }
        }

        SanitizeToken(result);
        return result;
    }

    internal static bool? ReadNullableBoolean(JObject source, string propertyName) =>
        source[propertyName] is { Type: JTokenType.Boolean } token ? token.Value<bool>() : null;

    private static void addFlags(JObject message, EddnMessageContext context)
    {
        if (context.horizons.HasValue)
        {
            message["horizons"] = context.horizons.Value;
        }

        if (!context.isLegacy && context.odyssey.HasValue && (!context.odyssey.Value || context.horizons != false))
        {
            message["odyssey"] = context.odyssey.Value;
        }
    }

    private static bool IsValidBracket(JToken? token)
    {
        if (token is null)
        {
            return false;
        }

        if (token.Type == JTokenType.String)
        {
            return token.Value<string>() == string.Empty;
        }

        return TryReadInt64(token, out long level, out bool isUInt64Max) && !isUInt64Max && level is >= 0 and <= 3;
    }

    private static void RemoveBlankString(JObject obj, string name)
    {
        if (obj[name]?.Type == JTokenType.String && string.IsNullOrWhiteSpace(obj.Value<string>(name)))
        {
            obj.Remove(name);
        }
    }

    private static bool IsValidLatLong(double latitude, double longitude) =>
        double.IsFinite(latitude)
        && latitude is >= -90 and <= 90
        && double.IsFinite(longitude)
        && longitude is >= -180 and <= 180;

    private static bool TryReadFiniteNumber(JToken? token, out double number)
    {
        number = 0;
        if (token is null || token.Type is not (JTokenType.Float or JTokenType.Integer))
        {
            return false;
        }

        try
        {
            number = token.Value<double>();
            return double.IsFinite(number);
        }
        catch (Exception exception) when (exception is OverflowException or InvalidCastException or FormatException)
        {
            return false;
        }
    }

    private static bool HasValidRequiredLatLong(JObject message) =>
        TryReadFiniteNumber(message[LatitudeProperty], out double lat)
        && TryReadFiniteNumber(message[LongitudeProperty], out double lon)
        && IsValidLatLong(lat, lon);

    private static void RemoveInvalidOptionalLatLong(JObject message)
    {
        bool hasLat = message.ContainsKey(LatitudeProperty);
        bool hasLon = message.ContainsKey(LongitudeProperty);
        if (!hasLat && !hasLon)
        {
            return;
        }

        bool latValid =
            !hasLat || (TryReadFiniteNumber(message[LatitudeProperty], out double lat) && lat is >= -90 and <= 90);
        bool lonValid =
            !hasLon || (TryReadFiniteNumber(message[LongitudeProperty], out double lon) && lon is >= -180 and <= 180);
        if (!latValid || !lonValid)
        {
            message.Remove(LatitudeProperty);
            message.Remove(LongitudeProperty);
        }
    }

    private static bool TryReadInt64(JToken? token, out long result, out bool isUInt64Max)
    {
        result = 0;
        isUInt64Max = false;
        if (token is not JValue value || token.Type != JTokenType.Integer)
        {
            return false;
        }

        switch (value.Value)
        {
            case long l:
                result = l;
                return true;
            case int i:
                result = i;
                return true;
            case ulong u when u == ulong.MaxValue:
                isUInt64Max = true;
                return true;
            case ulong u when u <= long.MaxValue:
                result = (long)u;
                return true;
            case BigInteger big when big == ulong.MaxValue:
                isUInt64Max = true;
                return true;
            case BigInteger big when big.CompareTo(long.MinValue) >= 0 && big.CompareTo(long.MaxValue) <= 0:
                result = (long)big;
                return true;
            default:
                return false;
        }
    }

    private static bool TryReadPositiveInt64(JToken? token, out long result) =>
        TryReadInt64(token, out result, out bool isUInt64Max) && !isUInt64Max && result > 0;

    private static bool TryGetValidStarPosition(JToken? token, string? systemName, out double[]? coords)
    {
        coords = null;
        if (token is not JArray array || array.Count != 3)
        {
            return false;
        }

        double[] values = new double[3];
        for (int index = 0; index < 3; index++)
        {
            if (!TryReadFiniteNumber(array[index], out values[index]))
            {
                return false;
            }
        }

        if (!IsValidStarPosition(systemName, values))
        {
            return false;
        }

        coords = values;
        return true;
    }

    private static bool TryParseTimestampToken(JToken? token, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (token is null || token.Type == JTokenType.Null)
        {
            return false;
        }

        if (token is JValue value)
        {
            if (value.Value is DateTime dateTime)
            {
                timestamp =
                    dateTime.Kind == DateTimeKind.Local
                        ? new DateTimeOffset(dateTime.ToUniversalTime())
                        : new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc));
                return true;
            }

            if (value.Value is DateTimeOffset dateTimeOffset)
            {
                timestamp = dateTimeOffset.ToUniversalTime();
                return true;
            }
        }

        return token.Type == JTokenType.String
            && token.Value<string>() is { } rawText
            && isoTimestampPattern.IsMatch(rawText)
            && DateTimeOffset.TryParse(
                rawText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out timestamp
            );
    }

    private static bool TryNormalizeTimestampToUtc(JObject obj)
    {
        if (!TryParseTimestampToken(obj[TimestampKey], out DateTimeOffset utc))
        {
            return false;
        }

        obj[TimestampKey] =
            utc.Ticks % TimeSpan.TicksPerSecond == 0
                ? utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                : utc.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        return true;
    }

    private static JArray position(EddnLocationContext location)
    {
        return new JArray(location.starPosition);
    }

    private static string? canonicalCommodity(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        Match match = canonicalCommodityName.Match(value);
        return match.Success ? match.Groups[1].Value : value;
    }

    private static string normalizeModuleName(string value)
    {
        return moduleName.Replace(
            value,
            match =>
            {
                string lower = match.Value.ToLowerInvariant();
                return char.ToUpperInvariant(lower[0]) + lower[1..];
            }
        );
    }

    private static void removeFactionPersonalData(JObject message)
    {
        if (message["Factions"] is not JArray factions)
        {
            return;
        }

        foreach (JObject faction in factions.OfType<JObject>())
        {
            remove(faction, "HappiestSystem", "HomeSystem", "MyReputation", "SquadronFaction");
        }
    }

    private static void remove(JObject message, params string[] names)
    {
        foreach (string name in names)
        {
            message.Remove(name);
        }
    }

    private static void SanitizeToken(JToken? token, bool stripPersonalData = false)
    {
        if (token is JObject obj)
        {
            SanitizeObject(obj, stripPersonalData);
        }
        else if (token is JArray array)
        {
            SanitizeArray(array, stripPersonalData);
        }
    }

    private static void SanitizeObject(JObject obj, bool stripPersonalData)
    {
        foreach (JProperty property in obj.Properties().ToArray())
        {
            if (ShouldRemoveProperty(property, stripPersonalData))
            {
                property.Remove();
            }
            else
            {
                SanitizeToken(property.Value, stripPersonalData);
            }
        }
    }

    private static void SanitizeArray(JArray array, bool stripPersonalData)
    {
        foreach (JToken item in array.ToArray())
        {
            if (item.Type == JTokenType.Null)
            {
                item.Remove();
            }
            else
            {
                SanitizeToken(item, stripPersonalData);
            }
        }
    }

    private static bool ShouldRemoveProperty(JProperty property, bool stripPersonalData) =>
        property.Value.Type == JTokenType.Null
        || property.Name.EndsWith("_Localised", StringComparison.Ordinal)
        || (stripPersonalData && PersonalDataKeys.Contains(property.Name));
}
