using System.Globalization;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Routes;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class RouteWorkspaceViewModel
{
    private const int MaxPendingCarrierArrivals = 16;
    private readonly FollowRouteCarrierKind? dedicatedCarrier;
    public bool CanSelectCarrier => IsFleetCarrierWorkspace && dedicatedCarrier is null;
    public string CarrierIdentityLabel => IsSquadronCarrierWorkspace ? "Squadron carrier" : "Personal fleet carrier";
    private readonly CarrierObservationSession carrierObservations;
    private readonly List<PendingCarrierArrival> pendingCarrierArrivals = [];
    private long nextCarrierArrivalSequence;
    private int workingRouteRevision;
    private readonly Func<FrontierAccountSnapshot?>? carrierSnapshotSource;
    private readonly Func<Task>? refreshCarrierSnapshot;
    private FollowRouteCarrierKind selectedCarrierKind;
    private FleetCarrierFuelSnapshot? latestCarrierFuel;
    private FleetCarrierFuelSnapshot? searchFuel;
    private FleetCarrierFuelSnapshot? passFuel;
    private bool hasUnsavedCarrierSearchForecast;
    private int fuelStartIndex;
    private FleetCarrierFuelPlan? capturedFuelPlan;
    private FollowRouteHop[] forecastSource = [];
    private bool forecastRestockLow;
    private bool isFuelWarningVisible;
    private string fuelWarningMessage = string.Empty;

    public IReadOnlyList<RouteCarrierOption> CarrierOptions { get; } =
    [
        new(FollowRouteCarrierKind.Personal, "Personal fleet carrier"),
        new(FollowRouteCarrierKind.Squadron, "Squadron carrier"),
    ];

    public RouteCarrierOption SelectedCarrier
    {
        get => CarrierOptions.Single(option => option.Kind == selectedCarrierKind);
        set
        {
            if (
                !CanSelectCarrier
                || value is null
                || !CarrierOptions.Contains(value)
                || IsBusy
                || value.Kind == selectedCarrierKind
            )
            {
                return;
            }
            profileRevision++;
            SpanshSearch?.Cancel();
            ClearPendingCarrierArrivals();
            ResetCarrierJumpCountdown();
            ResetCarrierDestination();
            ApplyCarrierKind(value.Kind);
            if (HasRoute)
            {
                CaptureCarrierFuel();
            }
            RefreshPresentation();
            _ = RetainWorkspaceAsync();
        }
    }

    public FollowRouteCarrierKind SelectedCarrierKind => selectedCarrierKind;

    private void ApplyCarrierKind(FollowRouteCarrierKind kind)
    {
        kind = dedicatedCarrier ?? kind;
        if (kind == selectedCarrierKind)
        {
            return;
        }
        selectedCarrierKind = kind;
        ClearCarrierForecast();
        OnPropertyChanged(nameof(SelectedCarrier));
        OnPropertyChanged(nameof(SelectedCarrierKind));
        PrepareCarrierSearch();
    }

    public string CarrierFuelSummary
    {
        get
        {
            if (latestCarrierFuel is not { } fuel)
            {
                return "Refresh to load fuel data for the selected carrier.";
            }
            string estimate = fuel.IsEstimated ? " (fuel estimated)" : string.Empty;
            return $"{fuel.Callsign} · Depot: {FormatFuel(fuel.TankTonnes)} t · Hold: {FormatFuel(fuel.StoredTritiumTonnes)} t · {fuel.ObservedAt.LocalDateTime:t}{LocalizationCatalog.TranslateLabel(estimate)}";
        }
    }

    public bool IsFuelWarningVisible
    {
        get => isFuelWarningVisible;
        private set => SetDialogField(ref isFuelWarningVisible, value, nameof(IsFuelWarningVisible));
    }

    public string FuelWarningMessage
    {
        get => fuelWarningMessage;
        private set => SetField(ref fuelWarningMessage, value);
    }

    public double? AdditionalTritiumNeeded => capturedFuelPlan?.AdditionalFuelTonnes;

    /// <summary>Prefills an opening search from the selected carrier without changing a generated pass.</summary>
    public void PrepareCarrierSearch(bool restoring = false)
    {
        if (!IsFleetCarrierWorkspace)
        {
            return;
        }
        FleetCarrierFuelSnapshot? snapshot = ReadCarrierFuel();
        if (!restoring || CarrierSearchContext(snapshot) != CarrierSearchContext(searchFuel))
        {
            searchFuel = snapshot;
            SpanshSearch?.ApplyCarrierContext(snapshot);
        }
    }

    private static FleetCarrierFuelSnapshot? CarrierSearchContext(FleetCarrierFuelSnapshot? snapshot) =>
        snapshot is null ? null : snapshot with { ObservedAt = default, Position = null, IsEstimated = false };

    /// <summary>Initializes an opening workspace once, after its journal bootstrap has supplied observations.</summary>
    public void PrepareCarrierWorkspace()
    {
        PrepareCarrierSearch();
        if (passFuel is null)
        {
            CaptureCarrierFuel();
        }
    }

    /// <summary>Updates the carrier CAPI baseline and reconciles any live arrivals that waited on identity.</summary>
    public async Task ApplyCarrierAccountSnapshotAsync(FrontierAccountSnapshot? snapshot)
    {
        if (!IsFleetCarrierWorkspace || snapshot is null)
        {
            return;
        }

        await arrivalLock.WaitAsync().ConfigureAwait(true);
        try
        {
            if (carrierSnapshotSource is not null && !ReferenceEquals(carrierSnapshotSource(), snapshot))
            {
                return;
            }

            latestCarrierFuel = carrierObservations.Read(snapshot, selectedCarrierKind, draftHops);
            PresentCarrierFuel();
            if (loadedRoute is null || !HasRoute || pendingCarrierArrivals.Count == 0)
            {
                return;
            }

            try
            {
                await ReconcilePendingCarrierArrivalsAsync().ConfigureAwait(true);
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                StatusMessage = "Route progress could not be saved: " + exception.Message;
            }
        }
        finally
        {
            arrivalLock.Release();
        }
    }

    private FleetCarrierFuelSnapshot? ReadCarrierFuel(JournalEventEnvelope? through = null)
    {
        latestCarrierFuel = carrierObservations.Read(
            carrierSnapshotSource?.Invoke(),
            selectedCarrierKind,
            draftHops,
            through
        );
        PresentCarrierFuel();
        return latestCarrierFuel;
    }

    private void ClearPendingCarrierArrivals()
    {
        workingRouteRevision++;
        pendingCarrierArrivals.Clear();
    }

    private void PrunePendingCarrierArrivalsBefore(long sequence) =>
        pendingCarrierArrivals.RemoveAll(entry => entry.Sequence < sequence);

    private void RecordUnresolvedCarrierArrival(JournalEventEnvelope journalEvent, long sequence, bool recordUnresolved)
    {
        if (
            !recordUnresolved
            || !IsFleetCarrierWorkspace
            || !IsActive
            || NextHop is null
            || !HasArrivalDestination(journalEvent)
            || !carrierObservations.IsUnresolvedCarrierArrival(journalEvent)
        )
        {
            return;
        }

        AddPendingCarrierArrival(journalEvent, sequence);
    }

    private void RecordAheadCarrierArrival(
        bool recordUnresolved,
        JournalEventEnvelope journalEvent,
        long sequence,
        IReadOnlyList<FollowRouteHop> navigationHops,
        int currentLastReachedIndex,
        string systemName,
        long? systemAddress
    )
    {
        if (
            !recordUnresolved
            || !IsFleetCarrierWorkspace
            || !IsActive
            || !HasPendingUnresolvedCarrierArrival()
            || !IsFutureRouteHop(navigationHops, currentLastReachedIndex, systemName, systemAddress)
        )
        {
            return;
        }

        AddPendingCarrierArrival(journalEvent, sequence);
    }

    private void AddPendingCarrierArrival(JournalEventEnvelope journalEvent, long sequence)
    {
        if (pendingCarrierArrivals.Any(entry => ReferenceEquals(entry.Event, journalEvent)))
        {
            return;
        }

        if (pendingCarrierArrivals.Count >= MaxPendingCarrierArrivals)
        {
            pendingCarrierArrivals.RemoveAt(0);
        }
        pendingCarrierArrivals.Add(new PendingCarrierArrival(journalEvent, sequence));
    }

    private bool HasPendingUnresolvedCarrierArrival() =>
        pendingCarrierArrivals.Any(entry => carrierObservations.IsUnresolvedCarrierArrival(entry.Event));

    private async Task ReconcilePendingCarrierArrivalsAsync()
    {
        if (!IsFleetCarrierWorkspace || pendingCarrierArrivals.Count == 0)
        {
            return;
        }

        int beforeRevision = workingRouteRevision;
        int index = 0;
        while (index < pendingCarrierArrivals.Count && workingRouteRevision == beforeRevision)
        {
            PendingCarrierArrival pending = pendingCarrierArrivals[index];
            if (carrierObservations.AcceptsArrival(pending.Event, NextHop))
            {
                index = await ReconcileAcceptedPendingArrivalAsync(pending, index).ConfigureAwait(true);
                continue;
            }

            if (!carrierObservations.IsUnresolvedCarrierArrival(pending.Event))
            {
                pendingCarrierArrivals.RemoveAt(index);
                continue;
            }

            index++;
        }
    }

    private async Task<int> ReconcileAcceptedPendingArrivalAsync(PendingCarrierArrival pending, int index)
    {
        bool applied = await ApplyArrivalEventsAsync([pending.Event], recordUnresolved: false, pending.Sequence)
            .ConfigureAwait(true);
        int currentIndex = pendingCarrierArrivals.IndexOf(pending);
        if (currentIndex < 0)
        {
            return Math.Min(index, pendingCarrierArrivals.Count);
        }

        bool hasEarlierUnresolved = pendingCarrierArrivals
            .Take(currentIndex)
            .Any(entry => carrierObservations.IsUnresolvedCarrierArrival(entry.Event));
        if (!applied && hasEarlierUnresolved && IsFutureArrivalEvent(pending.Event))
        {
            return currentIndex + 1;
        }

        pendingCarrierArrivals.RemoveAt(currentIndex);
        return currentIndex;
    }

    private bool IsFutureArrivalEvent(JournalEventEnvelope journalEvent)
    {
        string systemName = GetString(journalEvent.Payload, "StarSystem") ?? string.Empty;
        long? systemAddress = GetInt64(journalEvent.Payload, "SystemAddress");
        if (string.IsNullOrWhiteSpace(systemName) && systemAddress is null)
        {
            return false;
        }

        bool useDraft =
            !HasSavedRoute
            || loadedRoute is null
            || HasUnsavedTrackingEdits()
            || (IsDirty && repeatMode != FollowRouteRepeatMode.None);
        (IReadOnlyList<FollowRouteHop> navigationHops, int currentLastReachedIndex) = useDraft
            ? (draftHops, lastReachedIndex)
            : (loadedRoute!.GetNavigationHops(), loadedRoute.LastReachedIndex);
        return IsFutureRouteHop(navigationHops, currentLastReachedIndex, systemName, systemAddress);
    }

    private static bool IsFutureRouteHop(
        IReadOnlyList<FollowRouteHop> navigationHops,
        int currentLastReachedIndex,
        string systemName,
        long? systemAddress
    )
    {
        int firstFutureIndex = currentLastReachedIndex < 0 ? 1 : currentLastReachedIndex + 2;
        for (int index = firstFutureIndex; index < navigationHops.Count; index++)
        {
            FollowRouteHop hop = navigationHops[index];
            if (
                (systemAddress is not null && hop.SystemAddress == systemAddress)
                || string.Equals(hop.Name, systemName, StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    private readonly record struct PendingCarrierArrival(JournalEventEnvelope Event, long Sequence);

    private void PresentCarrierFuel()
    {
        if (!string.Equals(latestCarrierFuel?.SystemName, carrierArrivedFuelSystem, StringComparison.OrdinalIgnoreCase))
        {
            carrierArrivedFuelEstimate = null;
            carrierArrivedFuelSystem = null;
        }
        OnPropertyChanged(nameof(CarrierFuelSummary));
        OnPropertyChanged(nameof(CarrierDestinationSummary));
    }

    private void ClearCarrierForecast()
    {
        passFuel = null;
        hasUnsavedCarrierSearchForecast = false;
        capturedFuelPlan = null;
        forecastSource = [];
        IsFuelWarningVisible = false;
        OnPropertyChanged(nameof(AdditionalTritiumNeeded));
    }

    private void ResetCarrierFuelContext()
    {
        ClearPendingCarrierArrivals();
        carrierObservations.Reset();
        latestCarrierFuel = null;
        searchFuel = null;
        SpanshSearch?.ApplyCarrierContext(null);
        ClearCarrierForecast();
        OnPropertyChanged(nameof(CarrierFuelSummary));
    }

    /// <summary>Uses the submitted manual quantities for the forecast of a newly plotted route.</summary>
    private FleetCarrierFuelSnapshot? ReadSpanshStartingFuel(SpanshPlannerRequest request)
    {
        if (request.Planner.Kind != SpanshRouteKind.FleetCarrier)
        {
            return null;
        }

        ILookup<string, string> fields = request.Parameters.ToLookup(pair => pair.Key, pair => pair.Value);
        if (fields["calculate_starting_fuel"].FirstOrDefault() != "0")
        {
            return null;
        }

        return new FleetCarrierFuelSnapshot(
            selectedCarrierKind,
            string.Empty,
            null,
            fields["source"].FirstOrDefault() ?? string.Empty,
            Tonnes("fuel_loaded"),
            Tonnes("tritium_stored"),
            Tonnes("capacity_used"),
            utcNow()
        );

        double? Tonnes(string key) =>
            double.TryParse(
                fields[key].FirstOrDefault(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double value
            )
                ? value
                : null;
    }

    /// <summary>Captures a forecast at generation, refresh, selection and pass boundaries.</summary>
    private void CaptureCarrierFuel(
        JournalEventEnvelope? through = null,
        FleetCarrierFuelSnapshot? plannedFuel = null,
        bool useCachedSnapshot = false
    )
    {
        if (!IsFleetCarrierWorkspace || !HasRoute)
        {
            return;
        }
        FleetCarrierFuelSnapshot? observedFuel;
        if (useCachedSnapshot)
        {
            latestCarrierFuel = carrierObservations.Read(null, selectedCarrierKind, draftHops, through);
            PresentCarrierFuel();
            observedFuel = latestCarrierFuel;
        }
        else
        {
            observedFuel = ReadCarrierFuel(through);
        }
        passFuel = plannedFuel ?? observedFuel;
        hasUnsavedCarrierSearchForecast = plannedFuel is not null;
        fuelStartIndex = Math.Clamp(lastReachedIndex, 0, draftHops.Length - 1);
        forecastSource = [];
        capturedFuelPlan = null;
        RefreshPresentation();
        UpdateFuelWarning();
    }

    private FleetCarrierFuelPlan? GetCapturedFuelPlan()
    {
        if (passFuel is null)
        {
            return null;
        }
        if (
            capturedFuelPlan is null
            || forecastRestockLow != RestockOnlyWhenLow
            || !forecastSource.SequenceEqual(draftHops)
        )
        {
            capturedFuelPlan = FleetCarrierFuelPlanner.Calculate(
                draftHops,
                passFuel,
                RestockOnlyWhenLow,
                fuelStartIndex
            );
            forecastSource = draftHops.ToArray();
            forecastRestockLow = RestockOnlyWhenLow;
            UpdateFuelWarning();
        }
        return capturedFuelPlan;
    }

    private void UpdateFuelWarning()
    {
        OnPropertyChanged(nameof(AdditionalTritiumNeeded));
        if (
            capturedFuelPlan
            is not { UnfundedHopIndex: not null, AdditionalFuelTonnes: > 0, FuelRequiredTonnes: { } required } plan
        )
        {
            IsFuelWarningVisible = false;
            return;
        }
        double additional = plan.AdditionalFuelTonnes.Value;
        FuelWarningMessage =
            $"Your carrier needs approximately {required:N0} t of tritium for the remaining route and is short by {additional:N0} t. Mine or buy at least {additional:N0} t, then select Refresh to recalculate from this waypoint.";
        if (plan.RequiresFuelStops)
        {
            FuelWarningMessage +=
                " The additional fuel exceeds available cargo space, so plan resupply stops along the way.";
        }
        IsFuelWarningVisible = true;
    }

    private static string FormatFuel(double? value) => value?.ToString("N0", CultureInfo.CurrentCulture) ?? "—";
}

public sealed record RouteCarrierOption(FollowRouteCarrierKind Kind, string Name)
{
    public override string ToString() => Name;
}
