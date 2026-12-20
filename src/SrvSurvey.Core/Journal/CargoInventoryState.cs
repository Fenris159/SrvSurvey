using System.Text.Json;

namespace SrvSurvey.Core.Journal;

/// <summary>
/// Live ship cargo projection from journal deltas and Cargo.json snapshots.
/// Inventory / lastInventory updates are serialized so squadron-FC
/// diff tracking cannot race with CargoTransfer mutations or companion-file reloads.
/// </summary>
public sealed class CargoInventoryState
{
    private const string TypeLocalisedProperty = "Type_Localised";
    private const string CountProperty = "Count";
    private const int MaxSnapshotMovementsPerCommodity = 32;

    /// <summary>Lock for all Inventory / lastInventory readers and writers.</summary>
    private readonly Lock syncRoot = new();

    private readonly Dictionary<string, CargoItemState> inventory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> lastInventory = CargoInventoryDiff.CreateCountMap();
    private readonly Dictionary<string, List<SnapshotMovement>> snapshotMovements = new(
        CargoInventoryDiff.NameComparer
    );
    private readonly Dictionary<JsonElement, int> snapshotTransfers = [];
    private bool snapshotPending;
    private bool companionSnapshotPending;
    private bool receivedShipBaseline;
    private DateTimeOffset? boardedAt;
    private readonly Dictionary<string, long> marketChangesSinceSnapshot = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset timestamp;
    private string eventName = "Cargo";
    private string vessel = string.Empty;
    private bool hasState;

    /// <summary>
    /// When true, <see cref="Reset"/> / cargo-event replaces will not overwrite
    /// <see cref="lastInventory"/>. Set by <see cref="CaptureBeforeSnapshot"/> so CargoTransfer
    /// can freeze the true before-state before it mutates live inventory; cleared by
    /// <see cref="GetDiff"/>.
    /// </summary>
    private bool preserveLastInventory;
    private bool awaitingShipInventory;
    private Dictionary<string, int>? inventoryAtDisembark;

    /// <summary>True when a transfer path has frozen lastInventory until GetDiff consumes it.</summary>
    public bool HasPreservedSnapshot
    {
        get
        {
            lock (syncRoot)
            {
                return preserveLastInventory;
            }
        }
    }

    /// <summary>
    /// Capture the current inventory as the "before" snapshot for a later GetDiff, and hold it
    /// across subsequent Reset/file reloads. Call this before any mutation that would otherwise
    /// corrupt the before-state (e.g. CargoTransfer on a squadron FC).
    /// </summary>
    public void CaptureBeforeSnapshot()
    {
        lock (syncRoot)
        {
            if (!preserveLastInventory && !snapshotPending)
            {
                CopyCurrentToLastInventoryUnlocked();
            }
            preserveLastInventory = true;
        }
    }

    /// <summary>
    /// Drop a held before-snapshot without computing a diff.
    /// </summary>
    public void ClearPreservedSnapshot()
    {
        lock (syncRoot)
        {
            preserveLastInventory = false;
            snapshotPending = false;
            companionSnapshotPending = false;
            receivedShipBaseline = false;
            inventoryAtDisembark = null;
            snapshotTransfers.Clear();
            RemoveUnpublishedSnapshotMovementsUnlocked();
        }
    }

    /// <summary>
    /// Ship cargo delta: current inventory − lastInventory (non-zero entries only).
    /// Rebases lastInventory to the current counts and clears any preserved snapshot so the
    /// computed diff is consumed once. Optionally excludes market movements already sent separately to Raven.
    /// Call while the new inventory is already applied;
    /// release the lock before network I/O or logging.
    /// </summary>
    public Dictionary<string, int> GetDiff(bool excludeMarketChanges = false, bool onFoot = false)
    {
        lock (syncRoot)
        {
            return ConsumeDiffUnlocked(excludeMarketChanges, onFoot, publish: !onFoot);
        }
    }

    internal Dictionary<string, int> PublishDiff(bool excludeMarketChanges = false, bool onFoot = false)
    {
        lock (syncRoot)
        {
            return ConsumeDiffUnlocked(excludeMarketChanges, onFoot, publish: true);
        }
    }

    internal void DiscardDiff(bool onFoot = false)
    {
        lock (syncRoot)
        {
            ConsumeDiffUnlocked(excludeMarketChanges: false, onFoot: onFoot, publish: false);
        }
    }

    private Dictionary<string, int> ConsumeDiffUnlocked(bool excludeMarketChanges, bool onFoot, bool publish)
    {
        if (publish)
        {
            PublishSnapshotMovementsUnlocked();
        }
        else
        {
            RemoveUnpublishedSnapshotMovementsUnlocked();
        }
        bool disembarked = inventoryAtDisembark is not null;
        if ((onFoot && (snapshotPending || companionSnapshotPending)) || disembarked)
        {
            awaitingShipInventory = true;
        }
        else if (receivedShipBaseline && !onFoot)
        {
            awaitingShipInventory = false;
        }
        Dictionary<string, int> after = CreateCountMapUnlocked();
        Dictionary<string, int> diffs = CargoInventoryDiff.Compute(lastInventory, inventoryAtDisembark ?? after);
        inventoryAtDisembark = null;
        if (excludeMarketChanges)
        {
            ExcludeMarketChanges(diffs);
        }
        // Consume once: subsequent GetDiff calls baseline from this after-state.
        CargoInventoryDiff.CopyFromCounts(lastInventory, after);
        snapshotTransfers.Clear();
        marketChangesSinceSnapshot.Clear();
        preserveLastInventory = false;
        snapshotPending = false;
        companionSnapshotPending = false;
        receivedShipBaseline = false;
        return diffs;
    }

    public bool Reset(CargoSnapshot? snapshot)
    {
        lock (syncRoot)
        {
            if (snapshot is null)
            {
                awaitingShipInventory = false;
                receivedShipBaseline = false;
                companionSnapshotPending = false;
                boardedAt = null;
                inventoryAtDisembark = null;
                if (!hasState && inventory.Count == 0)
                {
                    return false;
                }

                inventory.Clear();
                timestamp = default;
                eventName = "Cargo";
                vessel = string.Empty;
                hasState = false;
                // Commander/context clears must not leave a frozen before-snapshot forever.
                preserveLastInventory = false;
                snapshotPending = false;
                lastInventory.Clear();
                snapshotMovements.Clear();
                snapshotTransfers.Clear();
                marketChangesSinceSnapshot.Clear();
                return true;
            }

            if (snapshot.Timestamp < boardedAt)
            {
                return false;
            }

            bool firstSnapshot = !hasState;
            Dictionary<string, CargoItemState> replacement = CreateInventory(snapshot.Inventory);
            bool changed =
                !hasState
                || timestamp != snapshot.Timestamp
                || !string.Equals(eventName, snapshot.EventName, StringComparison.Ordinal)
                || !string.Equals(vessel, snapshot.Vessel, StringComparison.Ordinal)
                || !InventoryEquals(inventory, replacement);
            Dictionary<string, int> before = CreateCountMapUnlocked();
            if (!preserveLastInventory && !snapshotPending)
            {
                CopyCurrentToLastInventoryUnlocked();
            }
            inventory.Clear();
            foreach (KeyValuePair<string, CargoItemState> item in replacement)
            {
                inventory[item.Key] = item.Value;
            }

            timestamp = snapshot.Timestamp;
            eventName = snapshot.EventName;
            vessel = snapshot.Vessel;
            hasState = true;
            if (firstSnapshot)
            {
                CopyCurrentToLastInventoryUnlocked();
            }
            else
            {
                companionSnapshotPending = true;
                if (changed || awaitingShipInventory)
                {
                    RememberSnapshotMovements(before, snapshot.Timestamp);
                }
            }
            return changed;
        }
    }

    public bool Apply(JournalEventEnvelope journalEvent, bool isInSrv = false)
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        lock (syncRoot)
        {
            JsonElement root = journalEvent.Payload;
            if (journalEvent.EventName == "Disembark" && preserveLastInventory)
            {
                inventoryAtDisembark ??= CreateCountMapUnlocked();
                return false;
            }
            if (journalEvent.EventName == "Embark")
            {
                awaitingShipInventory = true;
                receivedShipBaseline = false;
                inventoryAtDisembark = null;
                boardedAt = journalEvent.Timestamp;
                snapshotMovements.Clear();
                return false;
            }
            if (journalEvent.EventName is "Undocked" or "StartJump")
            {
                snapshotMovements.Clear();
                return false;
            }
            bool changed = journalEvent.EventName switch
            {
                "CollectCargo" => ApplyDelta(GetString(root, "Type"), GetString(root, TypeLocalisedProperty), 1),
                "MiningRefined" => ApplyDelta(GetString(root, "Type"), GetString(root, TypeLocalisedProperty), 1),
                "LaunchDrone" when GetString(root, "Type") is "Prospector" or "Collection" => ApplyDelta(
                    "drones",
                    null,
                    -1
                ),
                "BuyDrones" => ApplyDelta("drones", null, Math.Max(0, GetInt32(root, CountProperty) ?? 0)),
                "SellDrones" => ApplyDelta("drones", null, -Math.Max(0, GetInt32(root, CountProperty) ?? 0)),
                "EjectCargo" => ApplyDelta(
                    GetString(root, "Type"),
                    GetString(root, TypeLocalisedProperty),
                    -Math.Max(0, GetInt32(root, CountProperty) ?? 0)
                ),
                "MarketBuy" => ApplyMarketDelta(root, sign: 1),
                "MarketSell" => ApplyMarketDelta(root, sign: -1),
                "CargoTransfer" => ApplyTransfers(root, isInSrv, journalEvent.Timestamp),
                "ColonisationContribution" => ApplyContributions(root),
                "Cargo" => ApplyCargoEvent(root, journalEvent.Timestamp),
                _ => false,
            };
            if (!changed)
            {
                return false;
            }

            timestamp = journalEvent.Timestamp ?? timestamp;
            eventName = journalEvent.EventName;
            hasState = true;
            return true;
        }
    }

    public CargoSnapshot? CreateSnapshot()
    {
        lock (syncRoot)
        {
            if (!hasState)
            {
                return null;
            }

            CargoItem[] items = inventory
                .Values.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .Select(item => new CargoItem(item.Name, item.LocalizedName, item.Count, item.Stolen))
                .ToArray();
            int total = (int)Math.Min(int.MaxValue, items.Sum(item => (long)item.Count));
            return new CargoSnapshot(timestamp, eventName, vessel, total, items);
        }
    }

    private bool ApplyCargoEvent(JsonElement root, DateTimeOffset? at)
    {
        if (
            at < boardedAt
            || !root.TryGetProperty("Inventory", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array
        )
        {
            return false;
        }

        Dictionary<string, CargoItemState> replacement = CreateInventory(items);
        string updatedVessel = GetString(root, "Vessel") ?? vessel;
        if (
            hasState
            && !awaitingShipInventory
            && string.Equals(vessel, updatedVessel, StringComparison.Ordinal)
            && InventoryEquals(inventory, replacement)
        )
        {
            return false;
        }

        Dictionary<string, int> before = CreateCountMapUnlocked();
        if (!preserveLastInventory && !snapshotPending)
        {
            CopyCurrentToLastInventoryUnlocked();
        }

        inventory.Clear();
        foreach (KeyValuePair<string, CargoItemState> item in replacement)
        {
            inventory[item.Key] = item.Value;
        }

        vessel = updatedVessel;
        if (!hasState)
        {
            CopyCurrentToLastInventoryUnlocked();
        }
        else
        {
            RememberSnapshotMovements(before, at ?? default);
        }
        return true;
    }

    private void RememberSnapshotMovements(Dictionary<string, int> before, DateTimeOffset at)
    {
        if (awaitingShipInventory)
        {
            if (at < boardedAt || !string.Equals(vessel, "Ship", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (preserveLastInventory)
            {
                receivedShipBaseline = true;
                return;
            }
            CopyCurrentToLastInventoryUnlocked();
            awaitingShipInventory = false;
            return;
        }
        if (inventoryAtDisembark is not null)
        {
            return;
        }
        foreach ((string name, int delta) in CargoInventoryDiff.Compute(before, CreateCountMapUnlocked()))
        {
            if (!snapshotMovements.TryGetValue(name, out List<SnapshotMovement>? movements))
            {
                movements = [];
                snapshotMovements[name] = movements;
            }
            if (movements.Count >= MaxSnapshotMovementsPerCommodity)
            {
                movements.RemoveAt(0);
            }
            movements.Add(new SnapshotMovement(delta, at, Published: false));
            snapshotPending = true;
        }
    }

    internal bool HasShipBaseline
    {
        get
        {
            lock (syncRoot)
            {
                return !awaitingShipInventory;
            }
        }
    }

    internal bool HasVerifiedPreDisembarkInventory
    {
        get
        {
            lock (syncRoot)
            {
                return inventoryAtDisembark is not null || !companionSnapshotPending;
            }
        }
    }

    private (int Covered, int PublishedCovered) ConsumeSnapshotMovement(string? name, int delta, DateTimeOffset? at)
    {
        if (
            at is null
            || delta == 0
            || name is null
            || !snapshotMovements.TryGetValue(name, out List<SnapshotMovement>? movements)
        )
        {
            return (0, 0);
        }
        int remaining = delta;
        int covered = 0;
        int publishedCovered = 0;
        for (int index = 0; index < movements.Count && remaining != 0; )
        {
            SnapshotMovement movement = movements[index];
            if (at > movement.At || Math.Sign(movement.Delta) != Math.Sign(remaining))
            {
                index++;
                continue;
            }
            int take = Math.Sign(remaining) * Math.Min(Math.Abs(remaining), Math.Abs(movement.Delta));
            covered += take;
            remaining -= take;
            if (movement.Published)
            {
                publishedCovered += Math.Abs(take);
            }
            if (take == movement.Delta)
            {
                movements.RemoveAt(index);
            }
            else
            {
                movements[index] = movement with { Delta = movement.Delta - take };
                index++;
            }
        }
        if (movements.Count == 0)
        {
            snapshotMovements.Remove(name);
        }
        return (covered, publishedCovered);
    }

    private void PublishSnapshotMovementsUnlocked()
    {
        foreach (List<SnapshotMovement> movements in snapshotMovements.Values)
        {
            for (int index = 0; index < movements.Count; index++)
            {
                if (!movements[index].Published)
                {
                    movements[index] = movements[index] with { Published = true };
                }
            }
        }
    }

    private void RemoveUnpublishedSnapshotMovementsUnlocked()
    {
        List<string>? empty = null;
        foreach ((string name, List<SnapshotMovement> movements) in snapshotMovements)
        {
            movements.RemoveAll(movement => !movement.Published);
            if (movements.Count == 0)
            {
                (empty ??= []).Add(name);
            }
        }
        if (empty is not null)
        {
            foreach (string name in empty)
            {
                snapshotMovements.Remove(name);
            }
        }
    }

    internal int SnapshotTransferCount(JsonElement transfer)
    {
        lock (syncRoot)
        {
            return snapshotTransfers.GetValueOrDefault(transfer);
        }
    }

    private bool ApplyTransfers(JsonElement root, bool isInSrv, DateTimeOffset? at)
    {
        if (!root.TryGetProperty("Transfers", out JsonElement transfers) || transfers.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        bool changed = false;
        foreach (JsonElement transfer in transfers.EnumerateArray())
        {
            int count = GetInt32(transfer, CountProperty) ?? 0;
            string? direction = GetString(transfer, "Direction");
            if (count <= 0)
            {
                continue;
            }

            int delta = GetTransferDelta(isInSrv, direction, count);
            if (awaitingShipInventory && !isInSrv && delta != 0 && at > boardedAt)
            {
                boardedAt = at;
            }
            string? name = GetString(transfer, "Type")?.Trim();
            (int covered, int publishedCovered) = isInSrv ? (0, 0) : ConsumeSnapshotMovement(name, delta, at);
            if (publishedCovered > 0)
            {
                snapshotTransfers[transfer] = publishedCovered;
            }
            delta -= covered;
            changed |= ApplyDelta(name, GetString(transfer, TypeLocalisedProperty), delta);
        }

        return changed;
    }

    private static int GetTransferDelta(bool isInSrv, string? direction, int count) =>
        (isInSrv, direction) switch
        {
            (true, "tosrv") or (false, "toship") => count,
            (true, "toship") or (false, "tocarrier") => -count,
            _ => 0,
        };

    private bool ApplyContributions(JsonElement root)
    {
        if (
            !root.TryGetProperty("Contributions", out JsonElement contributions)
            || contributions.ValueKind != JsonValueKind.Array
        )
        {
            return false;
        }

        bool changed = false;
        foreach (JsonElement contribution in contributions.EnumerateArray())
        {
            changed |= ApplyDelta(
                NormalizeCommodityName(GetString(contribution, "Name")),
                GetString(contribution, "Name_Localised"),
                -Math.Max(0, GetInt32(contribution, "Amount") ?? 0)
            );
        }

        return changed;
    }

    private bool ApplyDelta(string? name, string? localizedName, int delta)
    {
        if (string.IsNullOrWhiteSpace(name) || delta == 0)
        {
            return false;
        }

        string normalized = name.Trim();
        CargoItemState? previous = inventory.GetValueOrDefault(normalized);
        int previousCount = previous?.Count ?? 0;
        int nextCount = (int)Math.Clamp((long)previousCount + delta, 0, int.MaxValue);
        if (nextCount == previousCount)
        {
            return false;
        }

        if (nextCount == 0)
        {
            inventory.Remove(normalized);
            return true;
        }

        inventory[normalized] = new CargoItemState(
            previous?.Name ?? normalized,
            !string.IsNullOrWhiteSpace(localizedName) ? localizedName : previous?.LocalizedName,
            nextCount,
            Math.Min(previous?.Stolen ?? 0, nextCount)
        );
        return true;
    }

    /// <summary>Tracks effective market movement against the same baseline as the ship difference.</summary>
    private bool ApplyMarketDelta(JsonElement root, int sign)
    {
        string? name = GetString(root, "Type")?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }
        int before = inventory.GetValueOrDefault(name)?.Count ?? 0;
        bool changed = ApplyDelta(
            name,
            GetString(root, TypeLocalisedProperty),
            sign * Math.Max(0, GetInt32(root, CountProperty) ?? 0)
        );
        if (changed)
        {
            long movement = (long)(inventory.GetValueOrDefault(name)?.Count ?? 0) - before;
            marketChangesSinceSnapshot[name] = marketChangesSinceSnapshot.GetValueOrDefault(name) + movement;
        }
        return changed;
    }

    /// <summary>Separates bank movement even when market actions follow a frozen transfer baseline.</summary>
    private void ExcludeMarketChanges(Dictionary<string, int> diffs)
    {
        foreach (KeyValuePair<string, long> market in marketChangesSinceSnapshot)
        {
            long remaining = diffs.GetValueOrDefault(market.Key) - market.Value;
            if (remaining is < -int.MaxValue or > int.MaxValue)
            {
                throw new InvalidDataException("The non-market cargo difference exceeds the supported count.");
            }
            if (remaining == 0)
            {
                diffs.Remove(market.Key);
            }
            else
            {
                diffs[market.Key] = (int)remaining;
            }
        }
    }

    private void CopyCurrentToLastInventoryUnlocked()
    {
        lastInventory.Clear();
        marketChangesSinceSnapshot.Clear();
        foreach (KeyValuePair<string, CargoItemState> item in inventory)
        {
            lastInventory[item.Key] = item.Value.Count;
        }
    }

    private Dictionary<string, int> CreateCountMapUnlocked()
    {
        Dictionary<string, int> map = CargoInventoryDiff.CreateCountMap();
        foreach (KeyValuePair<string, CargoItemState> item in inventory)
        {
            map[item.Key] = item.Value.Count;
        }

        return map;
    }

    private static Dictionary<string, CargoItemState> CreateInventory(IEnumerable<CargoItem> items)
    {
        var replacement = new Dictionary<string, CargoItemState>(StringComparer.OrdinalIgnoreCase);
        foreach (CargoItem item in items)
        {
            AddSnapshotItem(replacement, item.Name, item.LocalizedName, item.Count, item.Stolen);
        }

        return replacement;
    }

    private static Dictionary<string, CargoItemState> CreateInventory(JsonElement items)
    {
        var replacement = new Dictionary<string, CargoItemState>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement item in items.EnumerateArray())
        {
            AddSnapshotItem(
                replacement,
                GetString(item, "Name"),
                GetString(item, "Name_Localised"),
                GetInt32(item, CountProperty) ?? 0,
                GetInt32(item, "Stolen") ?? 0
            );
        }

        return replacement;
    }

    private static void AddSnapshotItem(
        IDictionary<string, CargoItemState> target,
        string? name,
        string? localizedName,
        int count,
        int stolen
    )
    {
        if (string.IsNullOrWhiteSpace(name) || count <= 0)
        {
            return;
        }

        string normalized = name.Trim();
        target.TryGetValue(normalized, out CargoItemState? previous);
        int nextCount = (int)Math.Min(int.MaxValue, (long)(previous?.Count ?? 0) + count);
        int nextStolen = (int)
            Math.Min(nextCount, Math.Min(int.MaxValue, (long)(previous?.Stolen ?? 0) + Math.Max(0, stolen)));
        target[normalized] = new CargoItemState(
            previous?.Name ?? normalized,
            !string.IsNullOrWhiteSpace(localizedName) ? localizedName : previous?.LocalizedName,
            nextCount,
            nextStolen
        );
    }

    private static bool InventoryEquals(
        IReadOnlyDictionary<string, CargoItemState> left,
        IReadOnlyDictionary<string, CargoItemState> right
    )
    {
        return left.Count == right.Count
            && left.All(item => right.TryGetValue(item.Key, out CargoItemState? value) && item.Value == value);
    }

    private static string NormalizeCommodityName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string normalized = name.Trim();
        if (normalized.StartsWith('$'))
        {
            normalized = normalized[1..];
        }

        if (normalized.EndsWith("_name;", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^6];
        }

        return normalized.ToLowerInvariant();
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int? GetInt32(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int number)
            ? number
            : null;
    }

    private sealed record CargoItemState(string Name, string? LocalizedName, int Count, int Stolen);

    private readonly record struct SnapshotMovement(int Delta, DateTimeOffset At, bool Published);
}
