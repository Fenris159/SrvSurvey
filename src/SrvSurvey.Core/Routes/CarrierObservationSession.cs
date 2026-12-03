using System.Text.Json;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Routes;

/// <summary>Owns carrier evidence, reconstruction and countdown attribution for one route workspace.</summary>
public sealed class CarrierObservationSession(bool dedicated)
{
    private const string CarrierIdPropertyName = "CarrierID";
    private const string CarrierTypePropertyName = "CarrierType";
    private const string CallsignPropertyName = "Callsign";
    private const string CarrierJumpEvent = "CarrierJump";
    private const string CarrierLocationEvent = "CarrierLocation";
    private const string MarketIdPropertyName = "MarketID";
    private const string StationNamePropertyName = "StationName";
    private const string StationTypePropertyName = "StationType";
    private const string PersonalCarrierType = "FleetCarrier";
    private const string SquadronCarrierType = "SquadronCarrier";
    private static readonly HashSet<string> CarrierDepartureEvents = new(StringComparer.Ordinal)
    {
        "Undocked",
        "FSDJump",
        "SupercruiseEntry",
        "SupercruiseExit",
        "Liftoff",
        "Touchdown",
        "LaunchSRV",
        "Died",
        "Resurrect",
        "ApproachSettlement",
        "Fileheader",
    };
    private readonly FleetCarrierFuelJournal journal = new();
    private readonly FleetCarrierJumpCountdownTracker countdown = new();
    private readonly Dictionary<FollowRouteCarrierKind, ObservedCarrierId> observedCarrierIds = [];
    private readonly Dictionary<JournalEventEnvelope, AboardCarrierIdentity> carrierJumpAboard = new(
        ReferenceEqualityComparer.Instance
    );
    private AboardCarrierIdentity? aboardCarrier;
    private FrontierAccountSnapshot? account;
    private FollowRouteCarrierKind selectedCarrierKind;
    private IReadOnlyList<FollowRouteHop> hops = [];
    private FleetCarrierJumpCountdownState attributionCountdown = FleetCarrierJumpCountdownState.Inactive;
    private FollowRouteCarrierKind OtherCarrierKind =>
        selectedCarrierKind == FollowRouteCarrierKind.Personal
            ? FollowRouteCarrierKind.Squadron
            : FollowRouteCarrierKind.Personal;

    public FleetCarrierFuelSnapshot? Fuel { get; private set; }
    public FleetCarrierJumpCountdownState Countdown => countdown.Current;

    public bool HasSelectedCarrierBaseline =>
        (selectedCarrierKind == FollowRouteCarrierKind.Squadron ? account?.SquadronCarrier : account?.Carrier)
            is not null;

    public void Apply(
        IReadOnlyList<JournalEventEnvelope> events,
        FrontierAccountSnapshot? baseline,
        FollowRouteCarrierKind kind,
        IReadOnlyList<FollowRouteHop> route,
        DateTimeOffset now
    )
    {
        SetContext(baseline, kind, route);
        Observe(events);
        ReadFuel();
        // Legacy inference uses the countdown visible before this batch, as it always has.
        attributionCountdown = countdown.Current;
        foreach (JournalEventEnvelope entry in events.Where(MatchesSelectedCarrier))
        {
            countdown.Apply(entry, now);
        }
    }

    public FleetCarrierFuelSnapshot? Read(
        FrontierAccountSnapshot? baseline,
        FollowRouteCarrierKind kind,
        IReadOnlyList<FollowRouteHop> route,
        JournalEventEnvelope? through = null
    )
    {
        SetContext(baseline, kind, route);
        return ReadFuel(through);
    }

    private void SetContext(
        FrontierAccountSnapshot? baseline,
        FollowRouteCarrierKind kind,
        IReadOnlyList<FollowRouteHop> route
    )
    {
        if (baseline is not null)
        {
            account = baseline;
            ReconcileObservedCarrierIdsWithAccount();
        }
        selectedCarrierKind = kind;
        hops = route;
    }

    private void ReconcileObservedCarrierIdsWithAccount()
    {
        ReconcileObservedCarrierId(FollowRouteCarrierKind.Personal, FollowRouteCarrierKind.Squadron);
        ReconcileObservedCarrierId(FollowRouteCarrierKind.Squadron, FollowRouteCarrierKind.Personal);
    }

    private void ReconcileObservedCarrierId(FollowRouteCarrierKind kind, FollowRouteCarrierKind other)
    {
        if (GetAccountCarrierId(kind) is not { } accountId)
        {
            return;
        }
        if (observedCarrierIds.TryGetValue(kind, out ObservedCarrierId observed) && observed.Id != accountId)
        {
            observedCarrierIds.Remove(kind);
        }
        if (observedCarrierIds.TryGetValue(other, out ObservedCarrierId otherObserved) && otherObserved.Id == accountId)
        {
            observedCarrierIds.Remove(other);
        }
    }

    private FleetCarrierFuelSnapshot? ReadFuel(JournalEventEnvelope? through = null)
    {
        Fuel = journal.Read(
            account,
            selectedCarrierKind,
            hops,
            through,
            dedicated ? MatchesDedicatedCarrierMovement : null,
            IsConfirmedOtherCarrier
        );
        return Fuel;
    }

    public bool RefreshCountdown(DateTimeOffset now) => countdown.Refresh(now);

    public bool ResetCountdown() => countdown.Reset();

    public void Reset()
    {
        journal.Reset();
        countdown.Reset();
        observedCarrierIds.Clear();
        carrierJumpAboard.Clear();
        aboardCarrier = null;
        Fuel = null;
        account = null;
        hops = [];
        attributionCountdown = FleetCarrierJumpCountdownState.Inactive;
    }

    private void Observe(IReadOnlyList<JournalEventEnvelope> events)
    {
        // Unsupported or conflicting carrier types must not poison fuel hints or learned ownership.
        foreach (JournalEventEnvelope entry in events)
        {
            if (
                GetString(entry.Payload, CarrierTypePropertyName)
                    is not (null or PersonalCarrierType or SquadronCarrierType)
                || IsConflictingTypedCarrierEvent(entry)
            )
            {
                continue;
            }
            journal.Observe([entry]);
            TrackAboardCarrier(entry);
            LearnCarrierIdentity(entry);
        }
    }

    private bool IsConflictingTypedCarrierEvent(JournalEventEnvelope entry)
    {
        FollowRouteCarrierKind? declaredKind = GetString(entry.Payload, CarrierTypePropertyName) switch
        {
            PersonalCarrierType => FollowRouteCarrierKind.Personal,
            SquadronCarrierType => FollowRouteCarrierKind.Squadron,
            _ => null,
        };
        return declaredKind is { } kind
            && GetCarrierId(entry) is { } observedId
            && IsConfirmedTypedCarrierConflict(
                kind,
                observedId,
                isLocationOnly: entry.EventName == CarrierLocationEvent
            );
    }

    private bool IsConfirmedTypedCarrierConflict(FollowRouteCarrierKind kind, long observedId, bool isLocationOnly)
    {
        FollowRouteCarrierKind other =
            kind == FollowRouteCarrierKind.Personal ? FollowRouteCarrierKind.Squadron : FollowRouteCarrierKind.Personal;
        if (
            GetAccountCarrierId(other) == observedId
            || (
                observedCarrierIds.TryGetValue(other, out ObservedCarrierId otherEntry)
                && otherEntry.IsAuthoritative
                && otherEntry.Id == observedId
            )
        )
        {
            return true;
        }
        if (GetAccountCarrierId(kind) is { } accountId && accountId != observedId)
        {
            return true;
        }
        return isLocationOnly
            && observedCarrierIds.TryGetValue(kind, out ObservedCarrierId existing)
            && existing.IsAuthoritative
            && existing.Id != observedId;
    }

    private void TrackAboardCarrier(JournalEventEnvelope entry)
    {
        JsonElement data = entry.Payload;
        if (CarrierDepartureEvents.Contains(entry.EventName))
        {
            aboardCarrier = null;
            return;
        }

        switch (entry.EventName)
        {
            case "Docked":
                aboardCarrier = ReadCarrierPresence(data);
                break;
            case "Location":
                aboardCarrier =
                    GetBoolean(data, "Docked") == false && GetBoolean(data, "OnFoot") != true
                        ? null
                        : ReadCarrierPresence(data);
                break;
            case "Disembark":
            case "Embark":
                aboardCarrier = UpdateOnFootCarrierPresence(data);
                break;
            case CarrierJumpEvent:
                if (ReadCarrierPresence(data) is { } arrived)
                {
                    aboardCarrier = arrived;
                }
                if (aboardCarrier is { } aboard)
                {
                    carrierJumpAboard[entry] = aboard;
                }
                break;
        }
    }

    private void LearnCarrierIdentity(JournalEventEnvelope entry)
    {
        JsonElement data = entry.Payload;
        if (entry.EventName is "CarrierStats" or "CarrierJumpRequest" or CarrierLocationEvent)
        {
            string? callsign = GetString(data, CallsignPropertyName);
            bool isLocationOnly = entry.EventName == CarrierLocationEvent;
            if (
                GetInt64(data, CarrierIdPropertyName) is { } observedId
                && GetObservedCarrierKind(
                    observedId,
                    GetString(data, CarrierTypePropertyName),
                    callsign,
                    isLocationOnly
                )
                    is { } observedKind
                && CanRecordObservedCarrierId(observedKind.Kind, observedId, observedKind.IsAuthoritative)
            )
            {
                RecordObservedCarrierId(observedKind.Kind, observedId, observedKind.IsAuthoritative);
            }
            if (Fuel is { } known && string.Equals(callsign, known.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                Fuel = known with { CarrierId = GetInt64(data, CarrierIdPropertyName) ?? known.CarrierId };
            }
            return;
        }

        if (
            entry.EventName is "Docked" or "Location" or "Disembark" or "Embark" or CarrierJumpEvent
            && GetInt64(data, MarketIdPropertyName) is { } marketId
            && GetString(data, StationTypePropertyName) is null or PersonalCarrierType or SquadronCarrierType
            && ResolveAccountCarrierKindByCallsign(GetString(data, StationNamePropertyName)) is { } accountKind
            && CanRecordObservedCarrierId(accountKind, marketId, isAuthoritative: true)
        )
        {
            RecordObservedCarrierId(accountKind, marketId, isAuthoritative: true);
        }
    }

    private void RecordObservedCarrierId(FollowRouteCarrierKind kind, long observedId, bool isAuthoritative)
    {
        FollowRouteCarrierKind other =
            kind == FollowRouteCarrierKind.Personal ? FollowRouteCarrierKind.Squadron : FollowRouteCarrierKind.Personal;
        if (
            isAuthoritative
            && observedCarrierIds.TryGetValue(other, out ObservedCarrierId otherEntry)
            && otherEntry.Id == observedId
            && !otherEntry.IsAuthoritative
        )
        {
            observedCarrierIds.Remove(other);
        }
        if (
            observedCarrierIds.TryGetValue(kind, out ObservedCarrierId existing)
            && existing.Id == observedId
            && existing.IsAuthoritative
        )
        {
            return;
        }
        observedCarrierIds[kind] = new ObservedCarrierId(observedId, isAuthoritative);
    }

    private bool CanRecordObservedCarrierId(FollowRouteCarrierKind kind, long observedId, bool isAuthoritative)
    {
        FollowRouteCarrierKind other =
            kind == FollowRouteCarrierKind.Personal ? FollowRouteCarrierKind.Squadron : FollowRouteCarrierKind.Personal;
        if (
            GetAccountCarrierId(other) == observedId
            || (
                observedCarrierIds.TryGetValue(other, out ObservedCarrierId otherEntry)
                && otherEntry.Id == observedId
                && (!isAuthoritative || otherEntry.IsAuthoritative)
            )
        )
        {
            return false;
        }
        if (GetAccountCarrierId(kind) is { } accountId && accountId != observedId)
        {
            return false;
        }
        return isAuthoritative
            || !observedCarrierIds.TryGetValue(kind, out ObservedCarrierId existing)
            || existing.Id == observedId;
    }

    private long? GetAccountCarrierId(FollowRouteCarrierKind kind) =>
        kind == FollowRouteCarrierKind.Squadron
            ? account?.SquadronCarrier?.FuelData?.CarrierId
            : account?.Carrier?.FuelData?.CarrierId;

    private ObservedCarrierKind? GetObservedCarrierKind(
        long id,
        string? type,
        string? callsign = null,
        bool isLocationOnly = false
    )
    {
        if (type is not null)
        {
            return type switch
            {
                PersonalCarrierType => new ObservedCarrierKind(FollowRouteCarrierKind.Personal, !isLocationOnly),
                SquadronCarrierType => new ObservedCarrierKind(FollowRouteCarrierKind.Squadron, !isLocationOnly),
                _ => null,
            };
        }
        if (account?.SquadronCarrier?.FuelData?.CarrierId == id)
        {
            return new ObservedCarrierKind(FollowRouteCarrierKind.Squadron, IsAuthoritative: true);
        }
        if (account?.Carrier?.FuelData?.CarrierId == id)
        {
            return new ObservedCarrierKind(FollowRouteCarrierKind.Personal, IsAuthoritative: true);
        }
        if (ResolveAccountCarrierKindByCallsign(callsign) is { } byCallsign)
        {
            return new ObservedCarrierKind(byCallsign, IsAuthoritative: true);
        }
        if (journal.TryGetKnownCarrierKind(id, out FollowRouteCarrierKind observed, out bool journalAuthoritative))
        {
            return new ObservedCarrierKind(observed, journalAuthoritative && !isLocationOnly);
        }
        if (Fuel is { } known && known.CarrierId == id)
        {
            return new ObservedCarrierKind(known.Kind, IsConfirmedCarrierIdentity(known.Kind, id) && !isLocationOnly);
        }
        return !dedicated ? new ObservedCarrierKind(FollowRouteCarrierKind.Personal, !isLocationOnly) : null;
    }

    private FollowRouteCarrierKind? ResolveAccountCarrierKindByCallsign(string? callsign)
    {
        if (MatchesKnownCarrierCallsign(callsign, account?.SquadronCarrier?.Callsign) == true)
        {
            return FollowRouteCarrierKind.Squadron;
        }
        return MatchesKnownCarrierCallsign(callsign, account?.Carrier?.Callsign) == true
            ? FollowRouteCarrierKind.Personal
            : null;
    }

    private static AboardCarrierIdentity? ReadCarrierPresence(JsonElement data)
    {
        if (GetString(data, StationTypePropertyName) is not (PersonalCarrierType or SquadronCarrierType))
        {
            return null;
        }
        long? marketId = GetInt64(data, MarketIdPropertyName);
        string? station = GetString(data, StationNamePropertyName);
        return marketId is not null || !string.IsNullOrWhiteSpace(station)
            ? new AboardCarrierIdentity(marketId, station)
            : null;
    }

    private AboardCarrierIdentity? UpdateOnFootCarrierPresence(JsonElement data)
    {
        if (GetBoolean(data, "OnStation") != true)
        {
            return null;
        }
        return ReadCarrierPresence(data) ?? (GetString(data, StationTypePropertyName) is null ? aboardCarrier : null);
    }

    private bool MatchesSelectedCarrier(JournalEventEnvelope entry)
    {
        if (
            GetString(entry.Payload, CarrierTypePropertyName)
            is not (null or PersonalCarrierType or SquadronCarrierType)
        )
        {
            return false;
        }
        long? id = GetCarrierId(entry);
        long? selectedId = ResolveSelectedCarrierId(Fuel?.CarrierId);
        if (dedicated)
        {
            return MatchesDedicatedCarrier(entry, id, selectedId);
        }
        if (selectedId is { } selected)
        {
            if (id is null && entry.EventName == CarrierJumpEvent)
            {
                return attributionCountdown.IsActive
                    && string.Equals(
                        GetString(entry.Payload, "StarSystem"),
                        attributionCountdown.Destination,
                        StringComparison.OrdinalIgnoreCase
                    );
            }
            return id == selected;
        }
        if (id is not null && observedCarrierIds.Any(pair => pair.Key != selectedCarrierKind && pair.Value.Id == id))
        {
            return false;
        }
        string? type = GetString(entry.Payload, CarrierTypePropertyName);
        return type is null
            ? selectedCarrierKind == FollowRouteCarrierKind.Personal
            : (type == SquadronCarrierType) == (selectedCarrierKind == FollowRouteCarrierKind.Squadron);
    }

    private bool MatchesDedicatedCarrierMovement(JournalEventEnvelope entry, FleetCarrierFuelSnapshot current)
    {
        long? id = GetCarrierId(entry);
        long? selectedId = ResolveSelectedCarrierId(current.CarrierId);
        return MatchesDedicatedCarrier(entry, id, selectedId, current.Callsign);
    }

    private long? ResolveSelectedCarrierId(long? snapshotId)
    {
        long? resolved =
            snapshotId
            ?? (
                observedCarrierIds.TryGetValue(selectedCarrierKind, out ObservedCarrierId observed) ? observed.Id : null
            );
        return resolved is { } candidate && !IsKnownOtherCarrier(candidate) ? candidate : null;
    }

    private static long? GetCarrierId(JournalEventEnvelope entry) =>
        GetInt64(entry.Payload, CarrierIdPropertyName) ?? GetInt64(entry.Payload, MarketIdPropertyName);

    private (long? Id, string? Callsign, string? Station) ReadCarrierClues(JournalEventEnvelope entry, long? id)
    {
        string? callsign = GetString(entry.Payload, CallsignPropertyName);
        string? station = GetString(entry.Payload, StationNamePropertyName);
        if (
            entry.EventName == CarrierJumpEvent
            && id is null
            && string.IsNullOrWhiteSpace(callsign)
            && string.IsNullOrWhiteSpace(station)
            && carrierJumpAboard.TryGetValue(entry, out AboardCarrierIdentity aboard)
        )
        {
            return (aboard.MarketId, callsign, aboard.StationName);
        }
        return (id, callsign, station);
    }

    private bool MatchesDedicatedCarrier(
        JournalEventEnvelope entry,
        long? id,
        long? selectedId,
        string? observedCallsign = null
    )
    {
        string? type = GetString(entry.Payload, CarrierTypePropertyName);
        string expectedType =
            selectedCarrierKind == FollowRouteCarrierKind.Squadron ? SquadronCarrierType : PersonalCarrierType;
        if (type is not null && !string.Equals(type, expectedType, StringComparison.Ordinal))
        {
            return false;
        }
        FrontierCarrierSnapshot? accountCarrier =
            selectedCarrierKind == FollowRouteCarrierKind.Squadron ? account?.SquadronCarrier : account?.Carrier;
        string? knownCallsign = observedCallsign ?? Fuel?.Callsign ?? accountCarrier?.Callsign;
        (id, string? callsign, string? station) = ReadCarrierClues(entry, id);
        bool? callsignMatches = MatchesKnownCarrierCallsign(callsign, knownCallsign);
        bool? stationMatches = MatchesKnownCarrierCallsign(station, knownCallsign);
        if (
            callsignMatches == false
            || stationMatches == false
            || (string.IsNullOrWhiteSpace(knownCallsign) && MatchesOtherCarrierCallsign(callsign, station))
        )
        {
            return false;
        }
        if (id is { } candidate)
        {
            if (IsKnownOtherCarrier(candidate))
            {
                return false;
            }
            if (selectedId is { } selected)
            {
                return candidate == selected;
            }
        }
        // A destination, even one in an outstanding request, does not identify which carrier arrived.
        return type is not null || callsignMatches == true || stationMatches == true;
    }

    /// <summary>Reports whether an unaccepted dedicated-carrier arrival could still match once carrier identity loads.</summary>
    public bool IsUnresolvedCarrierArrival(JournalEventEnvelope entry)
    {
        if (!dedicated || entry.EventName is not (CarrierJumpEvent or CarrierLocationEvent))
        {
            return false;
        }

        string? type = GetString(entry.Payload, CarrierTypePropertyName);
        string expectedType =
            selectedCarrierKind == FollowRouteCarrierKind.Squadron ? SquadronCarrierType : PersonalCarrierType;
        if (type is not null && !string.Equals(type, expectedType, StringComparison.Ordinal))
        {
            return false;
        }

        (long? id, string? callsign, string? station) = ReadCarrierClues(entry, GetCarrierId(entry));
        bool hasTextIdentity = !string.IsNullOrWhiteSpace(callsign) || !string.IsNullOrWhiteSpace(station);
        if (id is null && !hasTextIdentity)
        {
            return false;
        }

        long? confirmedSelectedId = ResolveConfirmedSelectedCarrierId(Fuel?.CarrierId);
        FrontierCarrierSnapshot? accountCarrier =
            selectedCarrierKind == FollowRouteCarrierKind.Squadron ? account?.SquadronCarrier : account?.Carrier;
        string? knownCallsign = HasConfirmedFuelIdentity(Fuel) ? Fuel?.Callsign : accountCarrier?.Callsign;
        if (HasConflictingCarrierIdentity(id, confirmedSelectedId, callsign, station, knownCallsign))
        {
            return false;
        }

        return (id is not null && confirmedSelectedId is null)
            || (type is null && hasTextIdentity && string.IsNullOrWhiteSpace(knownCallsign));
    }

    private long? ResolveConfirmedSelectedCarrierId(long? snapshotId)
    {
        long? confirmedSnapshotId =
            snapshotId is { } id && (HasSelectedCarrierBaseline || IsConfirmedCarrierIdentity(selectedCarrierKind, id))
                ? id
                : null;
        long? resolved =
            confirmedSnapshotId
            ?? GetAccountCarrierId(selectedCarrierKind)
            ?? (
                observedCarrierIds.TryGetValue(selectedCarrierKind, out ObservedCarrierId observed)
                && observed.IsAuthoritative
                    ? observed.Id
                    : null
            );
        return resolved is { } candidate && !IsConfirmedOtherCarrier(candidate) ? candidate : null;
    }

    private bool HasConfirmedFuelIdentity(FleetCarrierFuelSnapshot? snapshot) =>
        snapshot is not null
        && (
            HasSelectedCarrierBaseline
            || (snapshot.CarrierId is { } id && IsConfirmedCarrierIdentity(selectedCarrierKind, id))
        );

    private bool IsConfirmedCarrierIdentity(FollowRouteCarrierKind kind, long carrierId) =>
        GetAccountCarrierId(kind) == carrierId
        || (
            observedCarrierIds.TryGetValue(kind, out ObservedCarrierId observed)
            && observed.IsAuthoritative
            && observed.Id == carrierId
        )
        || (
            journal.TryGetKnownCarrierKind(carrierId, out FollowRouteCarrierKind journalKind, out bool isAuthoritative)
            && isAuthoritative
            && journalKind == kind
        );

    private bool HasConflictingCarrierIdentity(
        long? id,
        long? confirmedSelectedId,
        string? callsign,
        string? station,
        string? knownCallsign
    ) =>
        MatchesKnownCarrierCallsign(callsign, knownCallsign) == false
        || MatchesKnownCarrierCallsign(station, knownCallsign) == false
        || (string.IsNullOrWhiteSpace(knownCallsign) && MatchesOtherCarrierCallsign(callsign, station))
        || (
            id is { } candidate
            && (IsConfirmedOtherCarrier(candidate) || (confirmedSelectedId is { } selected && candidate != selected))
        );

    private bool IsConfirmedOtherCarrier(long candidate)
    {
        FollowRouteCarrierKind other = OtherCarrierKind;
        return GetAccountCarrierId(other) == candidate
            || (
                observedCarrierIds.TryGetValue(other, out ObservedCarrierId observed)
                && observed.IsAuthoritative
                && candidate == observed.Id
            );
    }

    private bool IsKnownOtherCarrier(long candidate)
    {
        FollowRouteCarrierKind other = OtherCarrierKind;
        return GetAccountCarrierId(other) == candidate
            || (observedCarrierIds.TryGetValue(other, out ObservedCarrierId observed) && candidate == observed.Id);
    }

    private bool MatchesOtherCarrierCallsign(string? callsign, string? station)
    {
        if (string.IsNullOrWhiteSpace(callsign) && string.IsNullOrWhiteSpace(station))
        {
            return false;
        }
        FrontierCarrierSnapshot? other =
            OtherCarrierKind == FollowRouteCarrierKind.Squadron ? account?.SquadronCarrier : account?.Carrier;
        string? known = journal.Read(account, OtherCarrierKind, hops)?.Callsign ?? other?.Callsign;
        return MatchesKnownCarrierCallsign(callsign, known) == true
            || MatchesKnownCarrierCallsign(station, known) == true;
    }

    // Null means the event and current carrier do not supply comparable callsigns.
    private static bool? MatchesKnownCarrierCallsign(string? candidate, string? known) =>
        string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(known)
            ? null
            : string.Equals(candidate.Trim(), known.Trim(), StringComparison.OrdinalIgnoreCase);

    public bool AcceptsArrival(JournalEventEnvelope entry, FollowRouteHop? nextHop)
    {
        if (dedicated || GetCarrierId(entry) is not null)
        {
            return MatchesSelectedCarrier(entry);
        }
        return MatchesUnidentifiedCarrierArrival(entry, nextHop);
    }

    private bool MatchesUnidentifiedCarrierArrival(JournalEventEnvelope entry, FollowRouteHop? nextHop)
    {
        if (nextHop is null)
        {
            return false;
        }
        string? type = GetString(entry.Payload, CarrierTypePropertyName);
        if (
            type is not null
            && (
                type is not PersonalCarrierType and not SquadronCarrierType
                || (type == SquadronCarrierType) != (selectedCarrierKind == FollowRouteCarrierKind.Squadron)
            )
        )
        {
            return false;
        }
        return (GetInt64(entry.Payload, "SystemAddress") is { } address && nextHop.SystemAddress == address)
            || string.Equals(nextHop.Name, GetString(entry.Payload, "StarSystem"), StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetString(JsonElement data, string name) =>
        data.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long? GetInt64(JsonElement data, string name) =>
        data.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long id)
            ? id
            : null;

    private static bool? GetBoolean(JsonElement data, string name) =>
        data.TryGetProperty(name, out JsonElement value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    private readonly record struct AboardCarrierIdentity(long? MarketId, string? StationName);

    private readonly record struct ObservedCarrierId(long Id, bool IsAuthoritative);

    private readonly record struct ObservedCarrierKind(FollowRouteCarrierKind Kind, bool IsAuthoritative);
}
