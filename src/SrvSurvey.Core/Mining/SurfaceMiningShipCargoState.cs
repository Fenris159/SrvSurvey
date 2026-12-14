using System.Text.Json;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Mining;

/// <summary>
/// Tracks the parent ship's cargo capacity and live fill while deployed in a Rhino SRV,
/// clearing active tracking on return to the ship and refreshing on the next Rhino launch.
/// </summary>
public sealed class SurfaceMiningShipCargoState
{
    private const string CountProperty = "Count";
    private const string ShipVessel = "Ship";

    private static readonly HashSet<string> SessionResetEvents = new(StringComparer.Ordinal)
    {
        "Fileheader",
        "LoadGame",
        "Commander",
        "JoinACrew",
        "QuitACrew",
    };

    private static readonly HashSet<string> CapacityInvalidationEvents = new(StringComparer.Ordinal)
    {
        "ShipyardSwap",
        "ShipyardBuy",
        "ShipyardNew",
        "ModuleBuy",
        "ModuleSell",
        "ModuleSwap",
        "ModuleStore",
        "ModuleRetrieve",
        "FetchRemoteModule",
        "MassModuleStore",
        "SellShipOnRebuy",
    };

    private static readonly HashSet<string> TrackingClearEvents = new(StringComparer.Ordinal)
    {
        "DockSRV",
        "SRVDestroyed",
        "SupercruiseEntry",
        "FSDJump",
        "CarrierJump",
        "Docked",
        "Shutdown",
    };

    private int? knownShipCapacity;
    private int? knownShipCargoUsed;
    private bool isDeployedInRhino;
    private bool clearedByJournal;

    public bool IsTracking => isDeployedInRhino && TrackedCapacity is > 0;
    public int? TrackedCapacity { get; private set; }
    public int TrackedUsed { get; private set; }

    public void ApplyJournalEvents(IReadOnlyList<JournalEventEnvelope>? journalEvents)
    {
        if (journalEvents is null)
        {
            return;
        }

        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            ApplyJournalEvent(journalEvent);
        }
    }

    public void ApplyJournalEvent(JournalEventEnvelope journalEvent)
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        string eventName = journalEvent.EventName;
        JsonElement root = journalEvent.Payload;

        if (SessionResetEvents.Contains(eventName))
        {
            ResetAll();
            return;
        }

        if (CapacityInvalidationEvents.Contains(eventName))
        {
            knownShipCapacity = null;
            return;
        }

        if (TrackingClearEvents.Contains(eventName))
        {
            ClearTrackedState();
            return;
        }

        switch (eventName)
        {
            case "Loadout":
                ApplyLoadout(root);
                break;

            case "Cargo":
                ApplyCargoEvent(root);
                break;

            case "LaunchSRV":
                ApplyLaunchSrv(root);
                break;

            case "CargoTransfer":
                ApplyCargoTransfer(root);
                break;

            case "Died":
            case "Resurrect":
                ClearTrackedState();
                knownShipCargoUsed = 0;
                break;

            case "Embark":
                if (IsOwnShipEmbark(root))
                {
                    ClearTrackedState();
                }

                break;

            case "Music":
                if (string.Equals(GetString(root, "MusicTrack"), "MainMenu", StringComparison.OrdinalIgnoreCase))
                {
                    ClearTrackedState();
                }

                break;

            default:
                ApplyShipCargoDelta(eventName, root);
                break;
        }
    }

    public void ApplyCompanionCargo(CargoSnapshot? cargo)
    {
        if (
            !isDeployedInRhino
            && cargo is not null
            && string.Equals(cargo.Vessel, ShipVessel, StringComparison.OrdinalIgnoreCase)
        )
        {
            knownShipCargoUsed = Math.Max(0, cargo.Count);
        }
    }

    public void ApplyStatus(EliteStatus? status)
    {
        if (
            !isDeployedInRhino
            && status is { InMainShip: true, InSrv: false, OnFoot: false }
            && double.IsFinite(status.Cargo)
            && status.Cargo >= 0
            && knownShipCargoUsed is null
        )
        {
            knownShipCargoUsed = (int)Math.Min(int.MaxValue, Math.Round(status.Cargo));
        }
    }

    public void ApplyActiveSrvFallback(bool isRhinoActiveOrParked)
    {
        if (!isRhinoActiveOrParked)
        {
            clearedByJournal = false;
            return;
        }

        if (!isDeployedInRhino && !clearedByJournal && knownShipCapacity is > 0)
        {
            StartRhinoTracking();
        }
    }

    private void ApplyLoadout(JsonElement root)
    {
        int? capacity = GetInt32(root, "CargoCapacity");
        knownShipCapacity = capacity is > 0 ? capacity : null;
    }

    private void ApplyCargoEvent(JsonElement root)
    {
        string? vessel = GetString(root, "Vessel");
        bool isShipVessel = string.Equals(vessel, ShipVessel, StringComparison.OrdinalIgnoreCase);
        if (!isShipVessel && (isDeployedInRhino || !string.IsNullOrWhiteSpace(vessel)))
        {
            return;
        }

        if (TryReadCargoCount(root) is not { } count)
        {
            return;
        }

        knownShipCargoUsed = count;
        if (isDeployedInRhino)
        {
            TrackedUsed = count;
        }
    }

    private void ApplyLaunchSrv(JsonElement root)
    {
        if (EliteSrvTypes.IsRhino(GetString(root, "SRVType")))
        {
            StartRhinoTracking();
        }
        else
        {
            ClearTrackedState();
        }
    }

    private void StartRhinoTracking()
    {
        isDeployedInRhino = true;
        clearedByJournal = false;
        TrackedCapacity = knownShipCapacity;
        TrackedUsed = Math.Max(0, knownShipCargoUsed ?? 0);
    }

    private void ApplyCargoTransfer(JsonElement root)
    {
        if (!root.TryGetProperty("Transfers", out JsonElement transfers) || transfers.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement transfer in transfers.EnumerateArray())
        {
            int count = ReadPositive(transfer, CountProperty);
            if (count == 0)
            {
                continue;
            }

            ApplyTransferEntry(GetString(transfer, "Direction"), count);
        }
    }

    private void ApplyTransferEntry(string? direction, int count)
    {
        if (string.Equals(direction, "toship", StringComparison.OrdinalIgnoreCase))
        {
            knownShipCargoUsed = AddClamped(knownShipCargoUsed ?? 0, count);
            if (isDeployedInRhino)
            {
                TrackedUsed = AddClamped(TrackedUsed, count);
            }
        }
        else if (string.Equals(direction, "tosrv", StringComparison.OrdinalIgnoreCase))
        {
            knownShipCargoUsed = AddClamped(knownShipCargoUsed ?? 0, -count);
            if (isDeployedInRhino)
            {
                TrackedUsed = AddClamped(TrackedUsed, -count);
            }
        }
        else if (!isDeployedInRhino && string.Equals(direction, "tocarrier", StringComparison.OrdinalIgnoreCase))
        {
            knownShipCargoUsed = AddClamped(knownShipCargoUsed ?? 0, -count);
        }
    }

    private void ApplyShipCargoDelta(string eventName, JsonElement root)
    {
        if (isDeployedInRhino)
        {
            return;
        }

        int delta = eventName switch
        {
            "CollectCargo" or "MiningRefined" => 1,
            "LaunchDrone" => -1,
            "MarketBuy" or "BuyDrones" => ReadPositive(root, CountProperty),
            "MarketSell" or "EjectCargo" or "SellDrones" or "SearchAndRescue" => -ReadPositive(root, CountProperty),
            "CargoDepot" => ReadCargoDepotDelta(root),
            "MissionCompleted" => ReadArrayCountSum(root, "CommodityReward", CountProperty),
            "ColonisationContribution" => -ReadArrayCountSum(root, "Contributions", "Amount"),
            "Synthesis" => ReadSynthesisDelta(root),
            _ => 0,
        };
        if (delta != 0)
        {
            knownShipCargoUsed = AddClamped(knownShipCargoUsed ?? 0, delta);
        }
    }

    private void ResetAll()
    {
        knownShipCapacity = null;
        knownShipCargoUsed = null;
        isDeployedInRhino = false;
        clearedByJournal = false;
        TrackedCapacity = null;
        TrackedUsed = 0;
    }

    private void ClearTrackedState()
    {
        isDeployedInRhino = false;
        clearedByJournal = true;
        TrackedCapacity = null;
        TrackedUsed = 0;
    }

    private static int? TryReadCargoCount(JsonElement root)
    {
        if (GetInt32(root, CountProperty) is { } directCount && directCount >= 0)
        {
            return directCount;
        }

        if (!root.TryGetProperty("Inventory", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return SumArrayCounts(items, CountProperty);
    }

    private static int ReadCargoDepotDelta(JsonElement root)
    {
        int count = ReadPositive(root, CountProperty);
        string? updateType = GetString(root, "UpdateType");
        if (string.Equals(updateType, "Collect", StringComparison.OrdinalIgnoreCase))
        {
            return count;
        }

        return string.Equals(updateType, "Deliver", StringComparison.OrdinalIgnoreCase) ? -count : 0;
    }

    private static int ReadSynthesisDelta(JsonElement root) =>
        GetString(root, "Name")?.Contains("Limpet", StringComparison.OrdinalIgnoreCase) == true ? 4 : 0;

    private static int ReadArrayCountSum(JsonElement root, string arrayProperty, string countProperty) =>
        root.TryGetProperty(arrayProperty, out JsonElement items) && items.ValueKind == JsonValueKind.Array
            ? SumArrayCounts(items, countProperty)
            : 0;

    private static int SumArrayCounts(JsonElement items, string countProperty)
    {
        long total = 0;
        foreach (JsonElement item in items.EnumerateArray())
        {
            total += ReadPositive(item, countProperty);
        }

        return (int)Math.Min(int.MaxValue, total);
    }

    private static bool IsOwnShipEmbark(JsonElement root) =>
        HasBooleanValue(root, "SRV", false)
        && !HasBooleanValue(root, "Taxi", true)
        && !HasBooleanValue(root, "Multicrew", true);

    private static int AddClamped(int current, int delta) => (int)Math.Clamp((long)current + delta, 0, int.MaxValue);

    private static int ReadPositive(JsonElement root, string propertyName) =>
        GetInt32(root, propertyName) is { } count and > 0 ? count : 0;

    private static bool HasBooleanValue(JsonElement root, string propertyName, bool expected) =>
        root.TryGetProperty(propertyName, out JsonElement value)
        && value.ValueKind == (expected ? JsonValueKind.True : JsonValueKind.False);

    private static string? GetString(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt32(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int number)
            ? number
            : null;
}
