using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SrvSurvey.Core.Combat;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class CombatViewModel : INotifyPropertyChanged
{
    private readonly CombatSettingsStore settingsStore;
    private readonly CommanderProfileStore profileStore;
    private readonly CombatState state;
    private readonly Func<IReadOnlyList<string>>? journalDirectories;
    private readonly HashSet<long> persistedMissionIds = [];
    private EliteStatus? status;
    private string? musicTrack;
    private string? frontierId;
    private string? commanderName;
    private bool isOdyssey = true;
    private bool autoShowFootCombat;
    private bool autoShowMassacreMissions;
    private bool suppressForActiveBuildProjects;
    private bool footSessionActive;
    private string statusMessage = string.Empty;
    private IReadOnlyList<MassacreMissionViewModel> massacreMissions = [];
    private JournalSessionState vehicleSession = new();
    private DateTimeOffset? latestVehicleEventTime;
    private DateTimeOffset? vehicleStatusBoundary;
    private bool canConfirmRetainedStatus;
    private bool? journalShipContext;
    private bool? fighterParentShipContext;
    private JournalRecordBoundary? lastAppliedBoundary;
    private bool hasAppliedJournalBatch;
    private int profileGeneration;
    private int backfillGeneration;
    private Task? activeBackfillTask;

    public CombatViewModel(
        CombatSettingsStore settingsStore,
        CommanderProfileStore profileStore,
        CombatState? state = null,
        Func<IReadOnlyList<string>>? journalDirectories = null
    )
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        this.state = state ?? new CombatState();
        this.journalDirectories = journalDirectories;
        CombatPreferences preferences = settingsStore.Load();
        autoShowFootCombat = preferences.AutoShowFootCombat;
        autoShowMassacreMissions = preferences.AutoShowMassacreMissions;
        suppressForActiveBuildProjects = preferences.SuppressForActiveBuildProjects;
        RebuildMassacreMissions();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool AutoShowFootCombat
    {
        get => autoShowFootCombat;
        set
        {
            if (!SetField(ref autoShowFootCombat, value))
            {
                return;
            }

            SavePreferences();
            UpdateFootSession();
            NotifyOverlayState();
        }
    }

    public bool AutoShowMassacreMissions
    {
        get => autoShowMassacreMissions;
        set
        {
            if (!SetField(ref autoShowMassacreMissions, value))
            {
                return;
            }

            SavePreferences();
            if (value)
            {
                StartEnableBackfill();
            }
            else
            {
                InvalidateBackfill();
            }

            NotifyOverlayState();
        }
    }

    /// <summary>Keeps the legacy saved preference; shared priority applies it only to a visible colony panel.</summary>
    public bool SuppressForActiveBuildProjects
    {
        get => suppressForActiveBuildProjects;
        set
        {
            if (!SetField(ref suppressForActiveBuildProjects, value))
            {
                return;
            }

            SavePreferences();
            NotifyOverlayState();
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set
        {
            if (SetField(ref statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public string SettlementName => state.SettlementName ?? string.Empty;

    public string SettlementHeader => SettlementName.ToUpperInvariant();

    public int FootCombatKills => state.FootCombatKills;

    public string FootCombatBonds => $"{state.FootCombatBonds:N0} CR";

    public IReadOnlyList<MassacreMissionViewModel> MassacreMissions => massacreMissions;

    public bool HasMassacreMissions => state.MassacreMissions.Count > 0;

    public bool ShouldShowFootCombat =>
        AutoShowFootCombat && state.IsAtWarSettlement && IsFootCombatStatusEligible(status);

    public bool ShouldShowMassacreMissions =>
        AutoShowMassacreMissions && HasMassacreMissions && IsMassacreStatusEligible(status);

    public void LoadProfile(
        string? profileFrontierId,
        string? profileCommanderName,
        bool profileIsOdyssey,
        CombatSnapshot snapshot
    )
    {
        profileGeneration++;
        InvalidateBackfill();
        hasAppliedJournalBatch = false;
        frontierId = profileFrontierId;
        commanderName = profileCommanderName;
        isOdyssey = profileIsOdyssey;
        state.Reset(snapshot);
        persistedMissionIds.Clear();
        foreach (MassacreMissionSnapshot mission in state.MassacreMissions)
        {
            persistedMissionIds.Add(mission.MissionId);
        }

        vehicleSession = new();
        latestVehicleEventTime = null;
        vehicleStatusBoundary = null;
        canConfirmRetainedStatus = false;
        journalShipContext = null;
        fighterParentShipContext = null;
        lastAppliedBoundary = null;
        RebuildMassacreMissions();
        footSessionActive = false;
        StatusMessage = string.Empty;
        NotifyAllState();
    }

    internal Task WaitForPendingBackfillAsync() => activeBackfillTask ?? Task.CompletedTask;

    /// <summary>
    /// Installs representative combat overlay content for the position editor.
    /// </summary>
    internal void InstallEditorPreview()
    {
        LoadProfile(
            "FDEV-RAVEN",
            "Raven",
            profileIsOdyssey: true,
            new CombatSnapshot([
                new MassacreMissionSnapshot(
                    MissionId: 1001,
                    MissionGiver: "Raven Colonial",
                    TargetFaction: "Blue Fortune Corp",
                    Expires: null,
                    KillCount: 20,
                    Remaining: 8
                ),
                new MassacreMissionSnapshot(
                    MissionId: 1002,
                    MissionGiver: "Allied Co-op",
                    TargetFaction: "Silver Legal Group",
                    Expires: null,
                    KillCount: 15,
                    Remaining: 7
                ),
                new MassacreMissionSnapshot(
                    MissionId: 1003,
                    MissionGiver: "System Authority",
                    TargetFaction: "Crimson Raiders",
                    Expires: null,
                    KillCount: 10,
                    Remaining: 0
                ),
            ])
        );
        state.InstallEditorSession(
            settlementName: "Mitchell's Claim",
            factionState: "War",
            kills: 22,
            bonds: 6_420_000
        );
        NotifyAllState();
    }

    public async Task ApplyUpdateAsync(
        IReadOnlyList<JournalEventEnvelope> journalEvents,
        EliteStatus? currentStatus,
        bool processHistoricalProgress
    )
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        while (activeBackfillTask is { } pendingBackfill)
        {
            await pendingBackfill;
            if (ReferenceEquals(activeBackfillTask, pendingBackfill))
            {
                activeBackfillTask = null;
            }
        }

        int batchProfileGeneration = profileGeneration;
        int remainingVehicleEvents = journalEvents.Count(entry => IsVehicleEvent(entry.EventName));
        bool? shipContext = InitialShipContext(remainingVehicleEvents > 0, currentStatus);
        ApplyCompanionStatus(currentStatus, remainingVehicleEvents > 0);

        bool persistenceChanged = false;
        bool stateChanged = false;
        bool modeChanged = false;
        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            RecordBoundary(journalEvent);
            shipContext = ApplyVehicleContext(
                journalEvent,
                shipContext,
                StatusForLastVehicleEvent(journalEvent, ref remainingVehicleEvents, currentStatus is not null)
            );
            modeChanged |= UpdateMusicTrack(journalEvent);
            if (!ShouldApplyMissionEvent(journalEvent.EventName))
            {
                continue;
            }

            (bool eventStateChanged, bool eventPersistenceChanged, bool profileSwitched) = await ApplyCombatEventAsync(
                journalEvent,
                shipContext,
                processHistoricalProgress,
                batchProfileGeneration
            );
            if (profileSwitched)
            {
                return;
            }

            stateChanged |= eventStateChanged;
            persistenceChanged |= eventPersistenceChanged;
            UpdateFootSession();
        }

        if (journalEvents.Count > 0)
        {
            hasAppliedJournalBatch = true;
        }

        journalShipContext = shipContext;
        if (persistenceChanged)
        {
            await SaveCombatAsync();
        }

        NotifyUpdateApplied(stateChanged, currentStatus is not null || modeChanged);
    }

    private void RecordBoundary(JournalEventEnvelope journalEvent)
    {
        if (
            JournalRecordBoundary.TryParse(
                journalEvent.SourceRecordIdentity,
                inclusive: true,
                journalEvent.SourceJournalPath
            ) is
            { } boundary
        )
        {
            lastAppliedBoundary = boundary;
        }
    }

    private bool UpdateMusicTrack(JournalEventEnvelope journalEvent)
    {
        if (journalEvent.EventName is "Fileheader" or "LoadGame")
        {
            bool changed = musicTrack is not null;
            musicTrack = null;
            return changed;
        }

        if (
            journalEvent.EventName == "Music"
            && journalEvent.Payload.TryGetProperty("MusicTrack", out JsonElement track)
        )
        {
            string? nextMusicTrack = track.GetString();
            bool changed = !string.Equals(musicTrack, nextMusicTrack, StringComparison.Ordinal);
            musicTrack = nextMusicTrack;
            return changed;
        }

        return false;
    }

    private async Task<(bool StateChanged, bool PersistenceChanged, bool ProfileSwitched)> ApplyCombatEventAsync(
        JournalEventEnvelope journalEvent,
        bool? shipContext,
        bool processHistoricalProgress,
        int batchProfileGeneration
    )
    {
        bool backfilled = false;
        if (journalEvent.EventName == "Missions" && AutoShowMassacreMissions)
        {
            backfilled = await TryBackfillMissingMissionsForSnapshotAsync(journalEvent, backfillGeneration);
            if (profileGeneration != batchProfileGeneration)
            {
                return (false, false, true);
            }
        }

        CombatApplyResult result = state.Apply(
            journalEvent,
            countProgress: true,
            countFootCombat: ShouldCountFootCombat(shipContext, processHistoricalProgress),
            countShipCombat: ShouldCountShipCombat(shipContext),
            skipProgressMissionIds: processHistoricalProgress ? null : persistedMissionIds
        );
        return (backfilled || result.StateChanged, backfilled || result.PersistenceChanged, false);
    }

    private void NotifyUpdateApplied(bool stateChanged, bool viewChanged)
    {
        if (!stateChanged && !viewChanged)
        {
            return;
        }

        if (stateChanged)
        {
            RebuildMassacreMissions();
        }

        NotifyAllState();
    }

    private void InvalidateBackfill()
    {
        backfillGeneration++;
        activeBackfillTask = null;
    }

    private void StartEnableBackfill()
    {
        if (!hasAppliedJournalBatch || string.IsNullOrWhiteSpace(frontierId) || journalDirectories is null)
        {
            return;
        }

        IReadOnlyList<string> directories = journalDirectories();
        if (directories.Count == 0)
        {
            return;
        }

        int generation = ++backfillGeneration;
        Task task = RunEnableBackfillAsync(generation, directories, frontierId, isOdyssey, lastAppliedBoundary);
        if (!task.IsCompleted && generation == backfillGeneration)
        {
            activeBackfillTask = task;
        }
    }

    private async Task RunEnableBackfillAsync(
        int generation,
        IReadOnlyList<string> directories,
        string targetFrontierId,
        bool targetIsOdyssey,
        JournalRecordBoundary? stopAt
    )
    {
        try
        {
            CombatSnapshot recovered = await Task.Run(() =>
                MassacreMissionJournalImporter.ReadAsync(directories, targetFrontierId, targetIsOdyssey, stopAt)
            );
            if (generation != backfillGeneration || !AutoShowMassacreMissions)
            {
                return;
            }

            if (state.MergeRecoveredMissions(recovered.MassacreMissions))
            {
                foreach (MassacreMissionSnapshot mission in state.MassacreMissions)
                {
                    persistedMissionIds.Add(mission.MissionId);
                }

                await SaveCombatAsync();
                RebuildMassacreMissions();
                NotifyAllState();
            }
        }
        finally
        {
            if (generation == backfillGeneration)
            {
                activeBackfillTask = null;
            }
        }
    }

    private async Task<bool> TryBackfillMissingMissionsForSnapshotAsync(
        JournalEventEnvelope missionsEvent,
        int generation
    )
    {
        if (string.IsNullOrWhiteSpace(frontierId) || journalDirectories is null)
        {
            return false;
        }

        long[] missingIds = state.FindUntrackedMassacreMissionIds(missionsEvent.Payload);
        if (missingIds.Length == 0)
        {
            return false;
        }

        IReadOnlyList<string> directories = journalDirectories();
        if (directories.Count == 0)
        {
            return false;
        }

        string targetFrontierId = frontierId;
        bool targetIsOdyssey = isOdyssey;
        var stopBefore = JournalRecordBoundary.TryParse(
            missionsEvent.SourceRecordIdentity,
            inclusive: false,
            missionsEvent.SourceJournalPath
        );
        CombatSnapshot recovered = await Task.Run(() =>
            MassacreMissionJournalImporter.ReadAsync(directories, targetFrontierId, targetIsOdyssey, stopBefore)
        );
        if (generation != backfillGeneration || !AutoShowMassacreMissions)
        {
            return false;
        }

        return state.MergeRecoveredMissions(recovered.MassacreMissions, missingIds.ToHashSet());
    }

    private bool ShouldApplyMissionEvent(string eventName)
    {
        return AutoShowMassacreMissions
            || eventName
                is not ("MissionAccepted" or "MissionCompleted" or "MissionFailed" or "MissionAbandoned" or "Bounty");
    }

    private bool ShouldCountShipCombat(bool? shipContext) => AutoShowMassacreMissions && shipContext == true;

    private bool ShouldCountFootCombat(bool? shipContext, bool processHistoricalProgress) =>
        processHistoricalProgress && ShouldShowFootCombat && shipContext != true;

    private void ApplyCompanionStatus(EliteStatus? latestStatus, bool hasVehicleEvents)
    {
        if (latestStatus is null)
        {
            return;
        }
        status = latestStatus;
        canConfirmRetainedStatus = IsStatusContemporary(latestStatus, vehicleStatusBoundary);
        if (!hasVehicleEvents && canConfirmRetainedStatus)
        {
            vehicleSession.ReconcileVehicleStatus(latestStatus);
        }
        UpdateFootSession();
    }

    private bool? InitialShipContext(bool hasVehicleEvents, EliteStatus? latestStatus)
    {
        if (hasVehicleEvents)
        {
            return journalShipContext ?? ShipContext(status);
        }
        if (latestStatus is not null && IsStatusContemporary(latestStatus, vehicleStatusBoundary))
        {
            return ShipContext(latestStatus);
        }
        return journalShipContext ?? ShipContext(status);
    }

    private static bool? ShipContext(EliteStatus? value) =>
        value is null ? null : !value.OnFoot && !value.InSrv && !value.InTaxi && (value.InMainShip || value.InFighter);

    private static bool IsVehicleEvent(string eventName) =>
        eventName
            is "Fileheader"
                or "LoadGame"
                or "Disembark"
                or "Embark"
                or "LaunchSRV"
                or "DockSRV"
                or "SRVDestroyed"
                or "LaunchFighter"
                or "DockFighter";

    private static bool IsStatusContemporary(EliteStatus snapshot, DateTimeOffset? boundary) =>
        boundary is null || snapshot.Timestamp == default || snapshot.Timestamp >= boundary.Value;

    private EliteStatus? StatusForLastVehicleEvent(
        JournalEventEnvelope entry,
        ref int remainingVehicleEvents,
        bool statusWasUpdated
    )
    {
        if (!IsVehicleEvent(entry.EventName))
        {
            return null;
        }
        remainingVehicleEvents--;
        // Status may lead its launch entry, but cannot precede an intervening dock or other transition.
        DateTimeOffset? boundary = entry.EventName == "LaunchFighter" ? latestVehicleEventTime : entry.Timestamp;
        bool snapshotIsLater =
            status is { Timestamp: var at } && at != default && entry.Timestamp is { } time && at > time;
        bool canConfirm =
            status is not null
            && (
                canConfirmRetainedStatus
                || snapshotIsLater
                || (statusWasUpdated && IsStatusContemporary(status, boundary))
            );
        // A retained snapshot cannot cross an unobserved vehicle change. Timestamps can still
        // establish that a snapshot received before a historical batch describes its final vehicle.
        canConfirmRetainedStatus = snapshotIsLater;
        latestVehicleEventTime = entry.Timestamp;
        vehicleStatusBoundary = boundary;
        return remainingVehicleEvents == 0 && canConfirm ? status : null;
    }

    private bool? ApplyVehicleContext(JournalEventEnvelope entry, bool? previous, EliteStatus? confirmedStatus)
    {
        if (IsVehicleEvent(entry.EventName))
        {
            vehicleSession.Apply(entry);
        }
        switch (entry.EventName)
        {
            case "Fileheader":
                fighterParentShipContext = null;
                return null;
            case "LoadGame":
                fighterParentShipContext = null;
                return
                    entry.Payload.TryGetProperty("Ship", out JsonElement ship) && ship.ValueKind == JsonValueKind.String
                    ? CombatState.IsShipSymbol(ship.GetString())
                    : previous;
            case "Disembark":
            case "LaunchSRV":
                return false;
            case "Embark":
                return !IsTrue(entry.Payload, "SRV") && !IsTrue(entry.Payload, "Taxi");
            case "DockSRV":
                return true;
            case "SRVDestroyed":
                return null;
            case "LaunchFighter" when IsTrue(entry.Payload, "PlayerControlled"):
                fighterParentShipContext = previous;
                // Only the latest transition can use the companion snapshot; earlier kills keep their event-time context.
                if (confirmedStatus is not null)
                {
                    vehicleSession.ReconcileVehicleStatus(confirmedStatus);
                }
                // Nomad launches also use LaunchFighter; the shared session reducer resolves their vehicle ID.
                return vehicleSession.IsFighterLaunched;
            case "DockFighter":
                bool? parent = fighterParentShipContext;
                fighterParentShipContext = null;
                return parent ?? true;
            default:
                return previous;
        }
    }

    private static bool IsTrue(JsonElement root, string key) =>
        root.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private void UpdateFootSession()
    {
        bool shouldBeActive = ShouldShowFootCombat;
        if (shouldBeActive && !footSessionActive)
        {
            state.ResetFootCombatSession();
        }

        footSessionActive = shouldBeActive;
    }

    private async Task SaveCombatAsync()
    {
        if (string.IsNullOrWhiteSpace(frontierId))
        {
            return;
        }

        try
        {
            await profileStore.SaveCombatAsync(frontierId, commanderName, isOdyssey, state.CreateSnapshot());
            StatusMessage = "Combat mission progress saved.";
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusMessage =
                "Combat mission progress changed for this session " + "but could not be saved: " + exception.Message;
        }
    }

    private void SavePreferences()
    {
        try
        {
            settingsStore.Save(
                new CombatPreferences(AutoShowFootCombat, AutoShowMassacreMissions, SuppressForActiveBuildProjects)
            );
            StatusMessage = string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusMessage =
                "Combat overlay settings changed for this session " + "but could not be saved: " + exception.Message;
        }
    }

    private void NotifyAllState()
    {
        OnPropertyChanged(nameof(SettlementName));
        OnPropertyChanged(nameof(SettlementHeader));
        OnPropertyChanged(nameof(FootCombatKills));
        OnPropertyChanged(nameof(FootCombatBonds));
        OnPropertyChanged(nameof(MassacreMissions));
        OnPropertyChanged(nameof(HasMassacreMissions));
        NotifyOverlayState();
    }

    private void RebuildMassacreMissions()
    {
        IReadOnlyList<MassacreMissionViewModel> updated = state
            .MassacreMissions.OrderBy(mission => mission.TargetFaction, StringComparer.Ordinal)
            .ThenBy(mission => mission.MissionGiver, StringComparer.Ordinal)
            .Select(mission => new MassacreMissionViewModel(mission))
            .ToArray();
        massacreMissions = OverlayListRetention.Keep(
            massacreMissions,
            updated,
            (left, right) =>
                (left.MissionId, left.TargetFaction, left.MissionGiver, left.Remaining, left.KillCount)
                == (right.MissionId, right.TargetFaction, right.MissionGiver, right.Remaining, right.KillCount)
        );
    }

    private void NotifyOverlayState()
    {
        OnPropertyChanged(nameof(ShouldShowFootCombat));
        OnPropertyChanged(nameof(ShouldShowMassacreMissions));
    }

    private bool IsFootCombatStatusEligible(EliteStatus? status)
    {
        OverlayGameMode mode = OverlayGameModeResolver.Resolve(status, musicTrack: musicTrack);
        return status is not null && status.Altitude < 100 && mode is OverlayGameMode.OnFoot or OverlayGameMode.InSrv;
    }

    private bool IsMassacreStatusEligible(EliteStatus? status)
    {
        if (status is null)
        {
            return false;
        }

        OverlayGameMode mode = OverlayGameModeResolver.Resolve(status, musicTrack: musicTrack);
        return mode
            is OverlayGameMode.ExternalPanel
                or OverlayGameMode.StationServices
                or OverlayGameMode.SuperCruising
                or OverlayGameMode.Flying
                or OverlayGameMode.InFighter;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class MassacreMissionViewModel(MassacreMissionSnapshot mission)
{
    public long MissionId => mission.MissionId;

    public string TargetFaction => mission.TargetFaction;

    public string MissionGiver => mission.MissionGiver;

    public int Remaining => mission.Remaining;

    public int KillCount => mission.KillCount;

    public bool IsComplete => Remaining == 0;

    public int Completed => Math.Clamp(KillCount - Remaining, 0, KillCount);

    public string ProgressText => $"{Completed:N0}/{KillCount:N0}";

    public double RowOpacity => IsComplete ? 0.58 : 1;
}
