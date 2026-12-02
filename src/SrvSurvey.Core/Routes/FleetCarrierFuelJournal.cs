using System.Text.Json;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Routes;

/// <summary>Records observations cheaply; reconstructs one selected carrier only when fuel inputs are requested.</summary>
public sealed class FleetCarrierFuelJournal
{
    private const string CarrierStatsEvent = "CarrierStats";
    private const string CarrierLocationEvent = "CarrierLocation";
    private const string CarrierIdField = "CarrierID";
    private const string MarketIdField = "MarketID";
    private const string StarSystemField = "StarSystem";
    private const string StationNameField = "StationName";

    private readonly List<JournalEventEnvelope> events = [];
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly Dictionary<long, KnownCarrierKind> knownCarrierKinds = [];

    public void Reset()
    {
        events.Clear();
        seen.Clear();
        knownCarrierKinds.Clear();
    }

    public void Observe(IReadOnlyList<JournalEventEnvelope> journalEvents)
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        foreach (
            JournalEventEnvelope entry in journalEvents.Where(entry =>
                IsRelevant(entry.EventName) && seen.Add(entry.SourceRecordIdentity ?? entry.RawJson)
            )
        )
        {
            events.Add(entry);
            RememberCarrierKind(entry);
        }
    }

    /// <summary>Retains an explicitly identified carrier type when later events omit it.</summary>
    public FollowRouteCarrierKind? GetKnownCarrierKind(long carrierId) =>
        knownCarrierKinds.TryGetValue(carrierId, out KnownCarrierKind known) ? known.Kind : null;

    /// <summary>Reports the remembered carrier kind together with whether it came from an authoritative source.</summary>
    internal bool TryGetKnownCarrierKind(long carrierId, out FollowRouteCarrierKind kind, out bool isAuthoritative)
    {
        if (knownCarrierKinds.TryGetValue(carrierId, out KnownCarrierKind known))
        {
            kind = known.Kind;
            isAuthoritative = known.IsAuthoritative;
            return true;
        }

        kind = default;
        isAuthoritative = false;
        return false;
    }

    private void RememberCarrierKind(JournalEventEnvelope entry)
    {
        JsonElement data = entry.Payload;
        if (
            entry.EventName is not (CarrierStatsEvent or "CarrierJumpRequest" or CarrierLocationEvent)
            || !data.TryGetProperty("CarrierType", out JsonElement type)
            || type.ValueKind != JsonValueKind.String
            || !data.TryGetProperty(CarrierIdField, out JsonElement id)
            || id.ValueKind != JsonValueKind.Number
            || !id.TryGetInt64(out long number)
        )
        {
            return;
        }
        FollowRouteCarrierKind? kind = type.GetString() switch
        {
            "SquadronCarrier" => FollowRouteCarrierKind.Squadron,
            "FleetCarrier" => FollowRouteCarrierKind.Personal,
            _ => null,
        };
        if (kind is not { } known)
        {
            return;
        }
        bool isAuthoritative = entry.EventName != CarrierLocationEvent;
        if (
            !knownCarrierKinds.TryGetValue(number, out KnownCarrierKind existing)
            || (isAuthoritative && !existing.IsAuthoritative)
        )
        {
            knownCarrierKinds[number] = new KnownCarrierKind(known, isAuthoritative);
        }
    }

    private readonly record struct KnownCarrierKind(FollowRouteCarrierKind Kind, bool IsAuthoritative);

    public FleetCarrierFuelSnapshot? Read(
        FrontierAccountSnapshot? account,
        FollowRouteCarrierKind kind,
        IReadOnlyList<FollowRouteHop> hops,
        JournalEventEnvelope? through = null,
        Func<JournalEventEnvelope, FleetCarrierFuelSnapshot, bool>? movementMatches = null,
        Func<long, bool>? isOtherCarrier = null
    )
    {
        ArgumentNullException.ThrowIfNull(hops);
        FrontierCarrierSnapshot? carrier =
            kind == FollowRouteCarrierKind.Squadron ? account?.SquadronCarrier : account?.Carrier;
        long? otherCarrierId = (kind == FollowRouteCarrierKind.Squadron ? account?.Carrier : account?.SquadronCarrier)
            ?.FuelData
            ?.CarrierId;
        JournalEventEnvelope[] observations = ObservationsThrough(through).ToArray();
        FleetCarrierFuelSnapshot? initial = carrier?.FuelData ?? JournalIdentity(observations, kind, otherCarrierId);
        if (initial is null)
        {
            return null;
        }
        DateTimeOffset observed =
            (kind == FollowRouteCarrierKind.Squadron ? account?.SquadronCarrierFetchedAt : account?.CarrierFetchedAt)
            ?? initial.ObservedAt;
        bool IsExcludedCarrierId(long candidate) =>
            candidate == otherCarrierId
            || (
                knownCarrierKinds.TryGetValue(candidate, out KnownCarrierKind known)
                && known.Kind != kind
                && known.IsAuthoritative
            )
            || isOtherCarrier?.Invoke(candidate) == true;
        var replay = new Replay(
            initial with
            {
                Kind = kind,
                ObservedAt = observed,
                Position = initial.Position ?? FindPosition(hops, initial.SystemName),
            },
            hops,
            movementMatches,
            IsExcludedCarrierId
        );
        foreach (JournalEventEnvelope entry in observations)
        {
            replay.Apply(entry);
        }
        return replay.Current;
    }

    private IEnumerable<JournalEventEnvelope> ObservationsThrough(JournalEventEnvelope? through)
    {
        foreach (JournalEventEnvelope entry in events)
        {
            yield return entry;
            if (ReferenceEquals(entry, through) || (through is not null && entry.RawJson == through.RawJson))
            {
                yield break;
            }
        }
    }

    private FleetCarrierFuelSnapshot? JournalIdentity(
        IEnumerable<JournalEventEnvelope> observations,
        FollowRouteCarrierKind kind,
        long? excludedCarrierId
    )
    {
        FleetCarrierFuelSnapshot? identity = null;
        foreach (
            JsonElement data in observations
                .Where(entry => entry.EventName == CarrierStatsEvent)
                .Select(entry => entry.Payload)
        )
        {
            if (
                !data.TryGetProperty(CarrierIdField, out JsonElement id)
                || id.ValueKind != JsonValueKind.Number
                || !id.TryGetInt64(out long number)
                || !data.TryGetProperty("Callsign", out JsonElement callsign)
                || callsign.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(callsign.GetString())
            )
            {
                continue;
            }
            if (number == excludedCarrierId || GetKnownCarrierKind(number) != kind)
            {
                continue;
            }
            identity = new(
                kind,
                callsign.GetString()!,
                number,
                string.Empty,
                null,
                null,
                null,
                DateTimeOffset.MinValue
            );
        }
        return identity;
    }

    private static bool IsRelevant(string name) =>
        name
            is CarrierStatsEvent
                or "CarrierDepositFuel"
                or "CarrierJump"
                or "CarrierJumpRequest"
                or "CarrierJumpCancelled"
                or CarrierLocationEvent
                or "Docked"
                or "Location"
                or "Undocked"
                or "CargoTransfer"
                or "MarketBuy"
                or "MarketSell";

    private static GalacticCoordinate? FindPosition(IReadOnlyList<FollowRouteHop> hops, string system) =>
        hops.FirstOrDefault(hop => string.Equals(hop.Name, system, StringComparison.OrdinalIgnoreCase))?.Position;

    private sealed class Replay(
        FleetCarrierFuelSnapshot initial,
        IReadOnlyList<FollowRouteHop> hops,
        Func<JournalEventEnvelope, FleetCarrierFuelSnapshot, bool>? movementMatches,
        Func<long, bool> isExcludedCarrierId
    )
    {
        private static readonly TimeSpan DuplicateJumpArrivalWindow = TimeSpan.FromMinutes(2);
        private DateTimeOffset fuelAt = initial.ObservedAt;
        private DateTimeOffset cargoAt = initial.ObservedAt;
        private DateTimeOffset capacityAt = initial.ObservedAt;
        private DateTimeOffset locationAt = initial.ObservedAt;
        private DateTimeOffset? lastLocationJumpAt;
        private PendingLocationJumpFuel? pendingLocationJumpFuel;
        private long? dockedCarrier;
        private (string Destination, DateTimeOffset Departure)? pendingJump;
        public FleetCarrierFuelSnapshot Current { get; private set; } = initial;

        public void Apply(JournalEventEnvelope entry)
        {
            JsonElement data = entry.Payload;
            DateTimeOffset at = entry.Timestamp ?? DateTimeOffset.MinValue;
            switch (entry.EventName)
            {
                case "Docked":
                case "Location":
                    dockedCarrier = Text(data, "StationType") is "FleetCarrier" or "SquadronCarrier"
                        ? Id(data, MarketIdField)
                        : null;
                    if (
                        dockedCarrier is { } dockedId
                        && Current.CarrierId is null
                        && !isExcludedCarrierId(dockedId)
                        && string.Equals(
                            Text(data, StationNameField),
                            Current.Callsign,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        Current = Current with { CarrierId = dockedId };
                    }
                    break;
                case "Undocked":
                    dockedCarrier = null;
                    break;
                case CarrierStatsEvent when MatchesStats(data):
                    ApplyStats(data, at);
                    break;
                case "CarrierDepositFuel" when Matches(data):
                    SetFuel(Number(data, "Total"), at);
                    break;
                case "CarrierJumpRequest" when Matches(data):
                    lastLocationJumpAt = null;
                    pendingLocationJumpFuel = null;
                    pendingJump =
                        Text(data, "SystemName") is { Length: > 0 } destination
                        && data.TryGetProperty("DepartureTime", out JsonElement departure)
                        && departure.ValueKind == JsonValueKind.String
                        && departure.TryGetDateTimeOffset(out DateTimeOffset departureTime)
                            ? (destination, departureTime)
                            : null;
                    break;
                case "CarrierJumpCancelled" when Matches(data):
                    pendingJump = null;
                    break;
                case "CarrierJump" when MatchesMovement(entry, at, allowRequestedJump: true):
                    ApplyCarrierJump(data, at);
                    break;
                case CarrierLocationEvent when MatchesMovement(entry, at, allowRequestedJump: false):
                    ApplyLocation(data, at);
                    break;
                case "CargoTransfer" when dockedCarrier == Current.CarrierId && dockedCarrier is not null:
                    ApplyTransfer(data, at);
                    break;
                case "MarketBuy" when MatchesMarket(data):
                    ApplyCargo(Text(data, "Type"), -Number(data, "Count"), at);
                    break;
                case "MarketSell" when MatchesMarket(data):
                    ApplyCargo(Text(data, "Type"), Number(data, "Count"), at);
                    break;
            }
        }

        private bool Matches(JsonElement data) =>
            Current.CarrierId is { } id && (Id(data, CarrierIdField) ?? Id(data, MarketIdField)) == id;

        // Dedicated workspaces supply their shared identity rule; legacy callers retain request-only inference.
        private bool MatchesMovement(JournalEventEnvelope entry, DateTimeOffset at, bool allowRequestedJump) =>
            movementMatches?.Invoke(entry, Current)
            ?? (Matches(entry.Payload) || (allowRequestedJump && MatchesRequestedJump(entry.Payload, at)));

        private bool MatchesRequestedJump(JsonElement data, DateTimeOffset at) =>
            Id(data, CarrierIdField) is null
            && Id(data, MarketIdField) is null
            && MatchesRequestedDestination(data, at);

        private bool MatchesRequestedDestination(JsonElement data, DateTimeOffset at) =>
            pendingJump is { } request
            && at >= request.Departure
            && at <= request.Departure.AddMinutes(5)
            && string.Equals(Text(data, StarSystemField), request.Destination, StringComparison.OrdinalIgnoreCase);

        private bool MatchesMarket(JsonElement data) =>
            Current.CarrierId is { } id && (Id(data, MarketIdField) ?? dockedCarrier) == id;

        private bool MatchesStats(JsonElement data)
        {
            long? statsId = Id(data, CarrierIdField);
            if (statsId is { } candidate && isExcludedCarrierId(candidate))
            {
                return false;
            }
            if (
                !Matches(data)
                && !string.Equals(Text(data, "Callsign"), Current.Callsign, StringComparison.OrdinalIgnoreCase)
            )
            {
                return false;
            }
            Current = Current with { CarrierId = statsId ?? Current.CarrierId };
            return true;
        }

        private void ApplyStats(JsonElement data, DateTimeOffset at)
        {
            if (Number(data, "FuelLevel") is { } fuel)
            {
                SetFuel(fuel, at);
            }
            if (at >= capacityAt && data.TryGetProperty("SpaceUsage", out JsonElement space))
            {
                double? used = Number(space, "TotalCapacity") - Number(space, "FreeSpace");
                if (used is >= 0)
                {
                    Current = Current with { UsedCapacityTonnes = used, ObservedAt = at };
                    capacityAt = at;
                }
                if (at >= cargoAt && Number(space, "Cargo") == 0)
                {
                    Current = Current with { StoredTritiumTonnes = 0 };
                    cargoAt = at;
                }
            }
        }

        private void SetFuel(double? fuel, DateTimeOffset at)
        {
            if (at < fuelAt)
            {
                return;
            }
            Current = Current with
            {
                TankTonnes = fuel is >= 0 and <= 1000 ? fuel : null,
                ObservedAt = at,
                IsEstimated = false,
            };
            fuelAt = at;
            pendingLocationJumpFuel = null;
        }

        private void ApplyCarrierJump(JsonElement data, DateTimeOffset at)
        {
            if (
                Current.CarrierId is null
                && Id(data, MarketIdField) is { } jumpMarketId
                && !isExcludedCarrierId(jumpMarketId)
                && string.Equals(Text(data, StationNameField), Current.Callsign, StringComparison.OrdinalIgnoreCase)
            )
            {
                Current = Current with { CarrierId = jumpMarketId };
            }
            if (IsDuplicateLocationJumpArrival(data, at))
            {
                CompletePairedLocationJump(data, at);
                return;
            }
            ApplyJump(data, at, trackIncompletePair: false);
            lastLocationJumpAt = null;
            pendingLocationJumpFuel = null;
            pendingJump = null;
        }

        private void CompletePairedLocationJump(JsonElement data, DateTimeOffset at)
        {
            if (Current.Position is null && ReadPosition(data) is { } position)
            {
                if (pendingLocationJumpFuel is { } pending && fuelAt == pending.FuelAt)
                {
                    ApplyEstimatedJumpFuel(
                        pending.OriginPosition,
                        position,
                        pending.TankTonnes,
                        pending.UsedCapacityTonnes,
                        at
                    );
                }
                Current = Current with { Position = position };
            }
            if (at > locationAt)
            {
                locationAt = at;
            }
            lastLocationJumpAt = null;
            pendingLocationJumpFuel = null;
            pendingJump = null;
        }

        private bool IsDuplicateLocationJumpArrival(JsonElement data, DateTimeOffset at) =>
            lastLocationJumpAt is { } locationJumpAt
            && at >= locationJumpAt
            && at - locationJumpAt <= DuplicateJumpArrivalWindow
            && !MatchesRequestedDestination(data, at)
            && string.Equals(Text(data, StarSystemField), Current.SystemName, StringComparison.OrdinalIgnoreCase);

        private bool ApplyJump(JsonElement data, DateTimeOffset at, bool trackIncompletePair)
        {
            if (at <= locationAt)
            {
                return false;
            }
            GalacticCoordinate? fromPosition = Current.Position;
            double? preJumpTank = Current.TankTonnes;
            double? preJumpUsed = Current.UsedCapacityTonnes;
            GalacticCoordinate? position =
                ReadPosition(data)
                ?? FindPosition(hops, Text(data, StarSystemField) ?? string.Empty)
                ?? (
                    string.Equals(Text(data, StarSystemField), Current.SystemName, StringComparison.OrdinalIgnoreCase)
                        ? Current.Position
                        : null
                );
            if (at > fuelAt)
            {
                UpdateJumpFuel(fromPosition, position, preJumpTank, preJumpUsed, at, trackIncompletePair);
            }
            Current = Current with
            {
                Position = position,
                SystemName = Text(data, StarSystemField) ?? Current.SystemName,
                ObservedAt = at,
            };
            locationAt = at;
            return true;
        }

        private void UpdateJumpFuel(
            GalacticCoordinate? fromPosition,
            GalacticCoordinate? toPosition,
            double? preJumpTank,
            double? preJumpUsed,
            DateTimeOffset at,
            bool trackIncompletePair
        )
        {
            if (fromPosition is { } from && toPosition is { } to && preJumpTank is { } fuel && preJumpUsed is { } used)
            {
                ApplyEstimatedJumpFuel(from, to, fuel, used, at);
                return;
            }
            SetFuel(null, at);
            if (
                trackIncompletePair
                && toPosition is null
                && fromPosition is { } origin
                && preJumpTank is { } knownFuel
                && preJumpUsed is { } knownUsed
            )
            {
                pendingLocationJumpFuel = new PendingLocationJumpFuel(origin, knownFuel, knownUsed, at);
            }
        }

        private void ApplyEstimatedJumpFuel(
            GalacticCoordinate from,
            GalacticCoordinate to,
            double fuel,
            double used,
            DateTimeOffset at
        )
        {
            double tank = fuel - FleetCarrierFuelPlanner.JumpFuel(Current.Kind, from.DistanceTo(to), used, fuel);
            SetFuel(tank, at);
            Current = Current with { IsEstimated = tank is >= 0 };
        }

        private void ApplyLocation(JsonElement data, DateTimeOffset at)
        {
            bool completesRequest = MatchesRequestedDestination(data, at);
            if (completesRequest)
            {
                // Consume historical arrivals even when newer CAPI fuel wins.
                pendingJump = null;
            }
            if (at < locationAt || Text(data, StarSystemField) is not { } system)
            {
                return;
            }
            if (string.Equals(system, Current.SystemName, StringComparison.OrdinalIgnoreCase) && !completesRequest)
            {
                return;
            }
            if (!string.IsNullOrEmpty(Current.SystemName))
            {
                if (ApplyJump(data, at, trackIncompletePair: true))
                {
                    lastLocationJumpAt = at;
                }
                pendingJump = null;
                return;
            }
            // The login location establishes an origin; it is not evidence of a jump after CarrierStats.
            Current = Current with
            {
                Position = ReadPosition(data) ?? FindPosition(hops, system),
                SystemName = system,
                ObservedAt = at,
            };
            locationAt = at;
        }

        private void ApplyTransfer(JsonElement data, DateTimeOffset at)
        {
            if (
                !data.TryGetProperty("Transfers", out JsonElement transfers)
                || transfers.ValueKind != JsonValueKind.Array
            )
            {
                return;
            }
            foreach (JsonElement transfer in transfers.EnumerateArray())
            {
                double? sign = Text(transfer, "Direction") switch
                {
                    "toship" => -1,
                    "tocarrier" => 1,
                    _ => null,
                };
                ApplyCargo(Text(transfer, "Type"), sign * Number(transfer, "Count"), at);
            }
        }

        private void ApplyCargo(string? commodity, double? delta, DateTimeOffset at)
        {
            if (delta is null || at < cargoAt)
            {
                return;
            }
            if (string.Equals(commodity, "tritium", StringComparison.OrdinalIgnoreCase))
            {
                double? stored = Current.StoredTritiumTonnes + delta;
                Current = Current with { StoredTritiumTonnes = stored is >= 0 ? stored : null, ObservedAt = at };
            }
            if (at >= capacityAt)
            {
                double? used = Current.UsedCapacityTonnes + delta;
                Current = Current with { UsedCapacityTonnes = used is >= 0 ? used : null, ObservedAt = at };
                capacityAt = at;
            }
            cargoAt = at;
        }

        private static long? Id(JsonElement data, string name) =>
            data.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long id)
                ? id
                : null;

        private static string? Text(JsonElement data, string name) =>
            data.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static double? Number(JsonElement data, string name) =>
            data.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out double number)
            && double.IsFinite(number)
                ? number
                : null;

        private static GalacticCoordinate? ReadPosition(JsonElement data)
        {
            if (
                !data.TryGetProperty("StarPos", out JsonElement position)
                || position.ValueKind != JsonValueKind.Array
                || position.GetArrayLength() != 3
            )
            {
                return null;
            }
            double[] xyz = position
                .EnumerateArray()
                .Select(value => value.ValueKind == JsonValueKind.Number ? value.GetDouble() : double.NaN)
                .ToArray();
            return xyz.All(double.IsFinite) ? new GalacticCoordinate(xyz[0], xyz[1], xyz[2]) : null;
        }

        private readonly record struct PendingLocationJumpFuel(
            GalacticCoordinate OriginPosition,
            double TankTonnes,
            double UsedCapacityTonnes,
            DateTimeOffset FuelAt
        );
    }
}
