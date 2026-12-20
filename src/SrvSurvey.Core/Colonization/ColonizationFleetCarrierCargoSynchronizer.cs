using System.Text.Json;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Colonization;

public static class ColonizationFleetCarrierCargoSynchronizer
{
    /// <summary>StationServices flag used to detect squadron fleet carriers.</summary>
    public const string StationServiceSquadronBank = "squadronBank";

    public static IReadOnlyDictionary<string, int> CreateJournalAdjustment(
        JournalEventEnvelope journalEvent,
        ColonizationDockingSnapshot dock,
        bool isInMainShip,
        bool preferShipCargoDiffForSquadron = true,
        CargoInventoryState? cargoInventory = null
    )
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        ArgumentNullException.ThrowIfNull(dock);
        if (!string.Equals(dock.StationType, "FleetCarrier", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        return journalEvent.EventName switch
        {
            "MarketBuy" => CreateMarketAdjustment(journalEvent.Payload, dock, sign: -1),
            "MarketSell" => CreateMarketAdjustment(journalEvent.Payload, dock, sign: 1),
            // Personal linked FCs always use journal transfer deltas.
            // Squadron carriers prefer ship-cargo GetDiff when available; fall back
            // to journal transfers when shared cargo is suppressed / no inventory.
            "CargoTransfer" when isInMainShip && !(IsSquadronFleetCarrier(dock) && preferShipCargoDiffForSquadron) =>
                CreateTransferAdjustment(journalEvent.Payload, IsSquadronFleetCarrier(dock) ? cargoInventory : null),
            _ => new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>
    /// True when docked station services explicitly list squadron bank.
    /// Missing/empty StationServices is treated as non-squadron.
    /// </summary>
    public static bool IsSquadronFleetCarrier(ColonizationDockingSnapshot dock)
    {
        ArgumentNullException.ThrowIfNull(dock);
        return dock.StationServices.Contains(StationServiceSquadronBank, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Invert a ship cargo delta into a fleet-carrier cargo adjustment for Raven Colonial.
    /// Ship lost cargo (negative) means the FC gained it (positive).
    /// </summary>
    public static IReadOnlyDictionary<string, int> CreateSquadronCargoDiffAdjustment(
        IReadOnlyDictionary<string, int> shipDiff
    )
    {
        ArgumentNullException.ThrowIfNull(shipDiff);
        return CargoInventoryDiff.InvertForFleetCarrier(shipDiff);
    }

    /// <summary>
    /// Builds authoritative updates for listed market stock and clears aliases only for those observed goods.
    /// </summary>
    public static IReadOnlyDictionary<string, int> CreateMarketReplacement(
        MarketSnapshot market,
        ColonizationFleetCarrier carrier
    )
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(carrier);
        if (market.MarketId != carrier.MarketId)
        {
            throw new ArgumentException("The market snapshot does not belong to the Fleet Carrier.", nameof(market));
        }

        var inventory = ColonizationCarrierInventory.FromRaven(carrier);
        var currentCargo = inventory.Stock.ToDictionary(item => item.Commodity, StringComparer.OrdinalIgnoreCase);
        var replacement = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (MarketItem item in market.Items)
        {
            string commodity = ColonizationCarrierInventory.CommodityKey(item.Commodity);
            if (commodity.Length == 0)
            {
                continue;
            }

            int stock = Math.Max(0, item.Stock);
            ColonizationInventoryStock? observation = currentCargo.GetValueOrDefault(commodity);
            long tracked = observation?.Quantity ?? 0;
            bool hasAliases = observation?.SourceKeys.Any(key => key != commodity) == true;
            if (
                (item.Producer && (tracked != stock || hasAliases)) || (!item.Producer && !item.Consumer && tracked > 0)
            )
            {
                replacement[commodity] = stock;
            }
        }

        return inventory.CreateRavenUpdate(replacement);
    }

    /// <summary>
    /// Validates the carrier market identity and converts a purchase or sale into its signed stock change.
    /// </summary>
    private static Dictionary<string, int> CreateMarketAdjustment(
        System.Text.Json.JsonElement root,
        ColonizationDockingSnapshot dock,
        int sign
    )
    {
        long? marketId = GetInt64(root, "MarketID");
        if (marketId != dock.MarketId)
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        string commodity = ColonizationCarrierInventory.CommodityKey(GetString(root, "Type"));
        int? count = GetInt32(root, "Count");
        if (commodity.Length == 0 || count is not > 0)
        {
            throw new InvalidDataException("The Fleet Carrier market event has invalid commodity data.");
        }

        return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [commodity] = sign * count.Value };
    }

    /// <summary>Combines direction-aware journal transfers under shared commodity identities.</summary>
    private static Dictionary<string, int> CreateTransferAdjustment(
        JsonElement root,
        CargoInventoryState? cargoInventory
    )
    {
        if (
            !root.TryGetProperty("Transfers", out JsonElement transfers)
            || transfers.ValueKind != System.Text.Json.JsonValueKind.Array
        )
        {
            throw new InvalidDataException("The Fleet Carrier cargo transfer has no Transfers array.");
        }

        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement transfer in transfers.EnumerateArray())
        {
            string commodity = ColonizationCarrierInventory.CommodityKey(GetString(transfer, "Type"));
            int? count = GetInt32(transfer, "Count");
            string? direction = GetString(transfer, "Direction");
            if (commodity.Length == 0 || count is not > 0)
            {
                throw new InvalidDataException("The Fleet Carrier cargo transfer has invalid commodity data.");
            }

            count -= cargoInventory?.SnapshotTransferCount(transfer) ?? 0;
            if (count == 0)
            {
                continue;
            }
            int delta;
            if (string.Equals(direction, "tocarrier", StringComparison.OrdinalIgnoreCase))
            {
                delta = count.Value;
            }
            else if (string.Equals(direction, "toship", StringComparison.OrdinalIgnoreCase))
            {
                delta = -count.Value;
            }
            else
            {
                continue;
            }

            AddDelta(result, commodity, delta);
        }

        return result;
    }

    private static void AddDelta(Dictionary<string, int> result, string commodity, int delta)
    {
        result.TryGetValue(commodity, out int current);
        long updated = (long)current + delta;
        if (updated is < int.MinValue or > int.MaxValue)
        {
            throw new InvalidDataException("The Fleet Carrier cargo transfer exceeds supported counts.");
        }

        if (updated == 0)
        {
            result.Remove(commodity);
        }
        else
        {
            result[commodity] = (int)updated;
        }
    }

    private static string? GetString(System.Text.Json.JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int? GetInt32(System.Text.Json.JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.TryGetInt32(out int result)
            ? result
            : null;
    }

    private static long? GetInt64(System.Text.Json.JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.TryGetInt64(out long result)
            ? result
            : null;
    }
}
