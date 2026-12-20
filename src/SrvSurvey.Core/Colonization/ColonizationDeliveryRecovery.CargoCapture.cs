using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Colonization;

public sealed partial class ColonizationDeliveryRecovery
{
    private const string CargoTransferEvent = "CargoTransfer";
    private ColonizationDockingSnapshot? cargoDockBeforeSessionEnd;
    public Action<string>? CargoLog { get; set; }

    /// <summary>Retains the last carrier dock through session end and clears it when gameplay context changes.</summary>
    private void CaptureCargoSessionEndDock(JournalEventEnvelope journalEvent)
    {
        if (
            journalEvent.EventName == "Shutdown"
            || (journalEvent.EventName == "Music" && GetJournalString(journalEvent.Payload, "MusicTrack") == "MainMenu")
        )
        {
            cargoDockBeforeSessionEnd ??= constructionState.CurrentDock;
            carrierShipSession = null;
        }
        else if (
            journalEvent.EventName
            is "Fileheader"
                or "LoadGame"
                or "Commander"
                or "Docked"
                or "Location"
                or "Undocked"
                or "StartJump"
                or "Died"
                or "Resurrect"
        )
        {
            cargoDockBeforeSessionEnd = null;
            if (journalEvent.EventName != "Docked" || !onFoot)
            {
                carrierShipSession = null;
            }
        }
        else if (CurrentDock?.StationType == FleetCarrierStationType)
        {
            if (journalEvent.EventName is "Disembark" or "LaunchSRV")
            {
                carrierShipSession = false;
            }
            else if (journalEvent.EventName == "Embark")
            {
                onFoot = false;
                carrierShipSession =
                    GetJournalBoolean(journalEvent.Payload, "SRV") != true
                    && GetJournalBoolean(journalEvent.Payload, "Taxi") != true
                    && GetJournalBoolean(journalEvent.Payload, "Multicrew") != true;
            }
        }
    }

    /// <summary>
    /// Durably captures an attributable live batch before any network work. The returned entries are handed
    /// to live synchronization so journal transfers and squadron inventory differences are consumed once.
    /// </summary>
    public IReadOnlyList<ColonizationPendingCargoAdjustment> CaptureFleetCarrierCargo(
        IReadOnlyList<JournalEventEnvelope> journalEvents,
        CargoInventoryState? cargoInventory = null,
        bool cargoActivity = false,
        bool preferShipCargoDiffForSquadron = true
    )
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        if (!isEnabled || !FleetCarrierCargoSyncEnabled || commanderName is null || apiKey is null)
        {
            if (journalEvents.Any(item => item.EventName == CargoTransferEvent))
            {
                CargoLog?.Invoke(
                    $"[Carrier cargo] CargoTransfer skipped market={CurrentDock?.MarketId} enabled={isEnabled} sync={FleetCarrierCargoSyncEnabled} commanderLoaded={commanderName is not null} keyConfigured={apiKey is not null}"
                );
            }
            ClearSquadronCargoSyncState(cargoInventory);
            return [];
        }
        ColonizationDockingSnapshot? diffDock = constructionState.CurrentDock ?? cargoDockBeforeSessionEnd;
        bool preferDiff =
            cargoInventory is not null
            && cargoInventory.HasShipBaseline
            && preferShipCargoDiffForSquadron
            && CanUseShipDiff(journalEvents, diffDock, cargoInventory);
        var captured = new List<ColonizationPendingCargoAdjustment>();
        foreach (JournalEventEnvelope journalEvent in journalEvents.Where(IsCarrierCargoEvent))
        {
            CaptureJournalCargo(captured, journalEvent, preferDiff, cargoInventory);
        }
        if (cargoInventory is not null)
        {
            if (
                preferDiff
                && diffDock is not null
                && IsLinkedSquadronFleetCarrier(diffDock)
                && (cargoActivity || cargoInventory.HasPreservedSnapshot)
            )
            {
                CaptureCargoDelta(
                    captured,
                    diffDock.MarketId,
                    ColonizationFleetCarrierCargoSynchronizer.CreateSquadronCargoDiffAdjustment(
                        cargoInventory.PublishDiff(excludeMarketChanges: true, onFoot: onFoot)
                    ),
                    null,
                    "squadron cargo diff"
                );
            }
            else
            {
                cargoInventory.DiscardDiff(onFoot: onFoot);
            }
        }
        if (captured.Count > 0)
        {
            SavePendingCargoAdjustments();
        }
        return captured;
    }

    /// <summary>Identifies journal transactions that can change a linked carrier manifest.</summary>
    private static bool IsCarrierCargoEvent(JournalEventEnvelope journalEvent) =>
        journalEvent.EventName is "MarketBuy" or "MarketSell" or CargoTransferEvent;

    private bool CanUseShipDiff(
        IReadOnlyList<JournalEventEnvelope> events,
        ColonizationDockingSnapshot? dock,
        CargoInventoryState cargoInventory
    )
    {
        bool shipTransfer = false;
        foreach (JournalEventEnvelope entry in events.Where(IsCarrierCargoEvent))
        {
            (ColonizationDockingSnapshot? eventDock, bool? ship) = GetJournalContext(entry);
            if (eventDock?.MarketId != dock?.MarketId || (entry.EventName == CargoTransferEvent && ship != true))
            {
                return false;
            }
            shipTransfer |= entry.EventName == CargoTransferEvent;
        }
        return (
                shipTransfer
                && cargoInventory.HasPreservedSnapshot
                && (!onFoot || cargoInventory.HasVerifiedPreDisembarkInventory)
            ) || (!shipTransfer && !onFoot && carrierShipSession != false);
    }

    private void CaptureJournalCargo(
        List<ColonizationPendingCargoAdjustment> captured,
        JournalEventEnvelope entry,
        bool preferDiff,
        CargoInventoryState? cargoInventory
    )
    {
        (ColonizationDockingSnapshot? dock, bool? ship) = GetJournalContext(entry);
        if (
            dock is null
            || !string.Equals(dock.StationType, FleetCarrierStationType, StringComparison.OrdinalIgnoreCase)
        )
        {
            if (entry.EventName == CargoTransferEvent)
            {
                CargoLog?.Invoke($"[Carrier cargo] CargoTransfer skipped market={dock?.MarketId} no carrier dock");
            }
            return;
        }
        if (!CanTrackCarrierCargo(dock.MarketId))
        {
            CargoLog?.Invoke(
                $"[Carrier cargo] {entry.EventName} skipped market={dock.MarketId} not linked to commander or active build"
            );
            return;
        }
        CargoLog?.Invoke(
            $"[Carrier cargo] {entry.EventName} market={dock.MarketId} at={entry.Timestamp:O} mainShip={ship == true} directLink={IsLinkedFleetCarrier(dock.MarketId)} squadronDiff={preferDiff && ColonizationFleetCarrierCargoSynchronizer.IsSquadronFleetCarrier(dock)}"
        );
        CaptureCargoDelta(
            captured,
            dock.MarketId,
            ColonizationFleetCarrierCargoSynchronizer.CreateJournalAdjustment(
                entry,
                dock,
                ship == true,
                preferDiff,
                cargoInventory
            ),
            entry.Timestamp,
            entry.EventName
        );
    }

    /// <summary>Retains one owned cargo change before sending and queues it behind any pending baseline.</summary>
    private void CaptureCargoDelta(
        List<ColonizationPendingCargoAdjustment> captured,
        long marketId,
        IReadOnlyDictionary<string, int> delta,
        DateTimeOffset? recordedAt,
        string sourceEventName
    )
    {
        if (delta.Count == 0)
        {
            CargoLog?.Invoke($"[Carrier cargo] market={marketId} {sourceEventName} no adjustment");
            return;
        }
        var pending = new ColonizationPendingCargoAdjustment(
            RecoveryOwner,
            marketId,
            new(delta, StringComparer.OrdinalIgnoreCase),
            recordedAt,
            null,
            Attempted: false,
            OutcomeUnknown: false,
            ObservedAt: utcNow(),
            SourceEventName: sourceEventName,
            AwaitingBaseline: pendingCargoReplacements.Contains(marketId)
        );
        failedCargoAdjustments.Add(pending);
        CargoLog?.Invoke(
            $"[Carrier cargo] market={marketId} {sourceEventName} queued {string.Join(", ", delta.Select(item => $"{item.Key}={item.Value:+0;-0;0}"))}"
        );
        captured.Add(pending);
        if (IsCargoBaselinePending(marketId))
        {
            if (!pendingCargoDeltas.TryGetValue(marketId, out List<ColonizationPendingCargoAdjustment>? queued))
            {
                queued = [];
                pendingCargoDeltas[marketId] = queued;
            }
            queued.Add(pending);
        }
    }

    /// <summary>Sends the retained batch in order while respecting baseline dependencies, ownership, and cancellation.</summary>
    private async Task<IReadOnlyList<ColonizationDeliveryNotice>> SendCapturedCargoAsync(
        IReadOnlyList<ColonizationPendingCargoAdjustment> captured,
        CancellationToken cancellationToken
    )
    {
        int version = profileVersion;
        var notices = new List<ColonizationDeliveryNotice>();
        foreach (ColonizationPendingCargoAdjustment pending in captured)
        {
            if (version != profileVersion || cancellationToken.IsCancellationRequested)
            {
                break;
            }
            if (pending.Owner != RecoveryOwner || !failedCargoAdjustments.Contains(pending))
            {
                continue;
            }
            if (IsCargoBaselinePending(pending.MarketId))
            {
                AddNotice(
                    notices,
                    new(
                        pending.SourceEventName == "squadron cargo diff"
                            ? ColonizationDeliveryNoticeKind.SquadronCargoQueued
                            : ColonizationDeliveryNoticeKind.CarrierCargoQueued,
                        Count: pending.Delta.Count
                    )
                );
                continue;
            }
            try
            {
                AddNotice(
                    notices,
                    await ApplyPendingFleetCarrierCargoAdjustmentAsync(
                        pending,
                        pending.SourceEventName ?? "cargo journal",
                        cancellationToken
                    )
                );
            }
            catch (Exception exception)
                when (exception is HttpRequestException or OperationCanceledException or InvalidDataException)
            {
                AddNotice(
                    notices,
                    new(ColonizationDeliveryNoticeKind.QueuedCarrierCargoRetained, Detail: exception.Message)
                );
            }
        }
        return notices;
    }

    /// <summary>Attempts retained cargo at shutdown without replaying journal commands or contribution credits.</summary>
    public async Task<IReadOnlyList<ColonizationDeliveryNotice>> FlushFleetCarrierCargoAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (!isEnabled || !FleetCarrierCargoSyncEnabled || commanderName is null || retryingWrites)
        {
            return [];
        }
        retryingWrites = true;
        try
        {
            return await RetryCargoAdjustmentsAsync(RecoveryOwner, profileVersion, [], cancellationToken);
        }
        finally
        {
            retryingWrites = false;
        }
    }
}
