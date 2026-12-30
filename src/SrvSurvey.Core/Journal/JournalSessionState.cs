using System.Text.Json;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Ships;

namespace SrvSurvey.Core.Journal;

public sealed class JournalSessionState
{
    private const string ShipIdProperty = "ShipID";
    private readonly Dictionary<long, string> srvTypesById = [];
    private long? pendingPlayerControlledFighterId;
    private long? activePlayerControlledFighterId;
    private DateTimeOffset? activePlayerControlledFighterLaunchTime;
    private bool isNomadStatusConfirmationPending;

    public ShipLoadoutState ShipLoadout { get; } = new();

    public string? GameVersion { get; private set; }

    public string? GameBuild { get; private set; }

    /// <summary>Journal galaxy from Fileheader; independent of expansion ownership.</summary>
    public bool? IsLegacy { get; private set; }

    /// <summary>Odyssey expansion flag from the latest LoadGame.</summary>
    public bool? IsOdyssey { get; private set; }

    public bool? IsHorizons { get; private set; }

    public string? CommanderName { get; private set; }

    public string? FrontierId { get; private set; }

    public string? GameMode { get; private set; }

    public string? ShipType { get; private set; }

    public long? ShipId { get; private set; }

    public string? ShipName { get; private set; }

    public string? ShipIdent { get; private set; }

    public string? ActiveSrvType { get; private set; }

    public string? ParkedSrvType { get; private set; }

    public bool IsNomadActive => EliteSrvTypes.IsNomad(ActiveSrvType);

    public long? KnownNomadVehicleId { get; private set; }

    public OdysseySuitType CurrentSuit { get; private set; }

    public bool IsFighterLaunched { get; private set; }

    public string? SystemName { get; private set; }

    public string? StationName { get; private set; }

    public long? SystemAddress { get; private set; }

    public GalacticCoordinate? StarPosition { get; private set; }

    public string? BodyName { get; private set; }

    public bool IsShutdown { get; private set; }

    public bool IsAtMainMenu { get; private set; }

    public bool IsAtCarrierManagement { get; private set; }

    public string? MusicTrack { get; private set; }

    public DateTimeOffset? LastEventTimestamp { get; private set; }

    public int ValidEventCount { get; private set; }

    public int RecognizedEventCount { get; private set; }

    public int UnhandledEventCount => ValidEventCount - RecognizedEventCount;

    /// <summary>
    /// Clears per-journal version and expansion metadata before reading a different journal series,
    /// leaving <see cref="IsLegacy"/> intact until the new journal's <c>Fileheader</c> establishes the galaxy.
    /// </summary>
    public void ResetJournalFileMetadata()
    {
        GameVersion = null;
        GameBuild = null;
        IsOdyssey = null;
        IsHorizons = null;
    }

    public static string GetVehicleEventName(JournalEventEnvelope entry) =>
        entry.EventName == "LaunchVessel"
        && GetBoolean(entry.Payload, "PlayerControlled") == true
        && EliteSrvTypes.IsNomad(GetString(entry.Payload, "VesselType"))
            ? "LaunchSRV"
            : entry.EventName;

    /// <summary>
    /// Projects one journal event into commander, vehicle and complete-loadout session state.
    /// </summary>
    public bool Apply(JournalEventEnvelope journalEvent)
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        ValidEventCount++;
        LastEventTimestamp = journalEvent.Timestamp ?? LastEventTimestamp;
        JsonElement root = journalEvent.Payload;
        ShipLoadout.Apply(journalEvent);

        switch (GetVehicleEventName(journalEvent))
        {
            case "Fileheader":
                ResetVehicleSessionState();
                GameVersion = GetNonWhitespaceString(root, "gameversion");
                GameBuild = GetNonWhitespaceString(root, "build");
                IsLegacy = GetBoolean(root, "Odyssey") is { } isLive ? !isLive : null;
                IsOdyssey = null;
                IsHorizons = null;
                IsShutdown = false;
                // Elite creates the journal before LoadGame while it is still
                // in the initial front end, but does not consistently emit a
                // MainMenu music event there. Treat the new pre-session journal
                // as the main menu until LoadGame confirms gameplay has begun.
                IsAtMainMenu = true;
                IsAtCarrierManagement = false;
                MusicTrack = null;
                break;

            case "Commander":
                string? nextCommanderName = GetString(root, "Name");
                string? nextFrontierId = GetString(root, "FID");
                if (HasCommanderChanged(nextCommanderName, nextFrontierId))
                {
                    ResetVehicleSessionState();
                }

                CommanderName = nextCommanderName ?? CommanderName;
                FrontierId = nextFrontierId ?? FrontierId;
                break;

            case "LoadGame":
                ApplyLoadGame(root);
                break;

            case "Loadout":
                ShipType = GetString(root, "Ship") ?? ShipType;
                ShipId = GetInt64(root, ShipIdProperty) ?? ShipId;
                ShipName = GetString(root, nameof(ShipName)) ?? ShipName;
                ShipIdent = GetString(root, nameof(ShipIdent)) ?? GetString(root, "ShipIDent") ?? ShipIdent;
                break;

            case "ShipyardSwap":
                ShipType = GetString(root, nameof(ShipType)) ?? ShipType;
                ShipId = GetInt64(root, ShipIdProperty) ?? ShipId;
                break;

            case "ShipyardBuy":
            case "ShipyardNew":
                ShipType = GetString(root, nameof(ShipType)) ?? ShipType;
                ShipId = GetInt64(root, "NewShipID") ?? GetInt64(root, ShipIdProperty) ?? ShipId;
                break;

            case "SetUserShipName":
                ShipType = GetString(root, "Ship") ?? ShipType;
                ShipId = GetInt64(root, ShipIdProperty) ?? ShipId;
                ShipName = GetString(root, "UserShipName") ?? ShipName;
                ShipIdent = GetString(root, "UserShipId") ?? ShipIdent;
                break;

            case "LaunchSRV":
                ApplySrvLaunch(journalEvent);
                break;

            case "DockSRV":
                ParkedSrvType = null;
                RememberSrvType(root, GetString(root, "SRVType"));
                ResetActiveVehicleState();
                break;

            case "SRVDestroyed":
                ParkedSrvType = null;
                ForgetSrvType(root);
                ResetActiveVehicleState();
                break;

            case "LaunchFighter":
                ApplyLaunchFighter(root, journalEvent.Timestamp);
                break;

            case "DockFighter":
                IsFighterLaunched = false;
                pendingPlayerControlledFighterId = null;
                activePlayerControlledFighterId = null;
                activePlayerControlledFighterLaunchTime = null;
                isNomadStatusConfirmationPending = false;
                if (IsNomadActive)
                {
                    ActiveSrvType = null;
                }

                break;

            case "Embark" when GetBoolean(root, "SRV") == true:
                ApplySrvEmbark(root);
                break;

            case "Disembark" when GetBoolean(root, "SRV") == true:
                ParkedSrvType =
                    GetInt64(root, "ID") is { } disembarkedId
                    && srvTypesById.TryGetValue(disembarkedId, out string? disembarkedType)
                        ? disembarkedType
                        : ActiveSrvType;
                ActiveSrvType = null;
                pendingPlayerControlledFighterId = null;
                activePlayerControlledFighterId = null;
                activePlayerControlledFighterLaunchTime = null;
                isNomadStatusConfirmationPending = false;
                break;

            case "SuitLoadout":
            case "SwitchSuitLoadout":
                CurrentSuit = ParseSuitType(GetString(root, "SuitName"));
                break;

            case "Location":
                SystemName = GetString(root, "StarSystem") ?? SystemName;
                SystemAddress = GetInt64(root, nameof(SystemAddress)) ?? SystemAddress;
                StarPosition = GetGalacticCoordinate(root, "StarPos") ?? StarPosition;
                BodyName = GetCurrentPlanetName(root);
                StationName =
                    GetBoolean(root, "Docked") == true ? GetString(root, nameof(StationName)) ?? StationName : null;
                IsShutdown = false;
                IsAtMainMenu = false;
                break;

            case "Docked":
                ParkedSrvType = null;
                SystemName = GetString(root, "StarSystem") ?? SystemName;
                SystemAddress = GetInt64(root, nameof(SystemAddress)) ?? SystemAddress;
                StationName = GetString(root, nameof(StationName)) ?? StationName;
                IsShutdown = false;
                IsAtMainMenu = false;
                break;

            case "Undocked":
                StationName = null;
                break;

            case "SupercruiseExit":
            case "FSDJump":
            case "CarrierJump":
                ParkedSrvType = null;
                SystemName = GetString(root, "StarSystem") ?? SystemName;
                SystemAddress = GetInt64(root, nameof(SystemAddress)) ?? SystemAddress;
                StarPosition = GetGalacticCoordinate(root, "StarPos") ?? StarPosition;
                BodyName = GetCurrentPlanetName(root);
                StationName = null;
                IsShutdown = false;
                IsAtMainMenu = false;
                break;

            case "ApproachBody":
                BodyName = GetString(root, "Body") ?? BodyName;
                break;

            case "LeaveBody":
                ParkedSrvType = null;
                // The legacy application clears touchdown/SRV coordinates but
                // retains the current planet until another location event.
                break;

            case "StartJump" when string.Equals(GetString(root, "JumpType"), "Hyperspace", StringComparison.Ordinal):
                // The departure event arrives before FSDJump. Drop only the
                // live body/vehicle context while retaining the durable
                // commander, ship, and origin-system identity.
                ClearLiveLocationContext();
                break;

            case "Died":
            case "Resurrect":
                ClearLiveLocationContext();
                IsShutdown = false;
                break;

            case "Music":
                string? musicTrack = GetString(root, nameof(MusicTrack));
                MusicTrack = musicTrack;
                IsAtMainMenu = string.Equals(musicTrack, "MainMenu", StringComparison.Ordinal);
                IsAtCarrierManagement = string.Equals(musicTrack, "FleetCarrier_Managment", StringComparison.Ordinal);
                if (IsAtMainMenu)
                {
                    ClearLiveLocationContext();
                }

                break;

            case "Shutdown":
                ParkedSrvType = null;
                IsShutdown = true;
                IsAtMainMenu = false;
                IsAtCarrierManagement = false;
                MusicTrack = null;
                break;

            default:
                return false;
        }

        RecognizedEventCount++;
        return true;
    }

    private void ApplySrvLaunch(JournalEventEnvelope entry)
    {
        ParkedSrvType = null;
        string? launchedSrvType =
            entry.EventName == "LaunchVessel" ? EliteSrvTypes.Nomad : GetString(entry.Payload, "SRVType");
        ActiveSrvType = launchedSrvType ?? ActiveSrvType;
        RememberSrvType(entry.Payload, launchedSrvType);
        pendingPlayerControlledFighterId = null;
        isNomadStatusConfirmationPending = EliteSrvTypes.IsNomad(launchedSrvType);
        activePlayerControlledFighterId = isNomadStatusConfirmationPending ? GetInt64(entry.Payload, "ID") : null;
        activePlayerControlledFighterLaunchTime = isNomadStatusConfirmationPending ? entry.Timestamp : null;
        if (isNomadStatusConfirmationPending)
        {
            IsFighterLaunched = false;
        }
    }

    private void ApplySrvEmbark(JsonElement root)
    {
        ParkedSrvType = null;
        pendingPlayerControlledFighterId = null;
        activePlayerControlledFighterId = null;
        activePlayerControlledFighterLaunchTime = null;
        long? embarkedVehicleId = GetInt64(root, "ID");
        if (embarkedVehicleId is { } embarkedId && srvTypesById.TryGetValue(embarkedId, out string? embarkedSrvType))
        {
            ActiveSrvType = embarkedSrvType;
            isNomadStatusConfirmationPending = EliteSrvTypes.IsNomad(embarkedSrvType);
        }
    }

    private void ApplyLoadGame(JsonElement root)
    {
        string? loadedCommanderName = GetString(root, "Commander");
        string? loadedFrontierId = GetString(root, "FID");
        if (HasCommanderChanged(loadedCommanderName, loadedFrontierId))
        {
            ResetVehicleSessionState();
        }
        else
        {
            // Elite can emit another LoadGame while the commander is on foot,
            // reporting the suit as Ship. Keep vehicle IDs learned earlier in
            // this journal so a later Embark can restore the Nomad identity.
            ResetActiveVehicleState();
        }

        string? loadedShipType = GetString(root, "Ship");
        CommanderName = loadedCommanderName ?? CommanderName;
        FrontierId = loadedFrontierId ?? FrontierId;
        GameMode = GetString(root, nameof(GameMode)) ?? GameMode;
        GameVersion = GetNonWhitespaceString(root, "gameversion") ?? GameVersion;
        GameBuild = GetNonWhitespaceString(root, "build") ?? GameBuild;
        IsOdyssey = GetBoolean(root, "Odyssey");
        IsHorizons = GetBoolean(root, "Horizons");
        ShipType = loadedShipType ?? ShipType;
        long? loadedShipId = GetInt64(root, ShipIdProperty);
        ShipId = loadedShipId ?? ShipId;
        ShipName = GetString(root, nameof(ShipName)) ?? ShipName;
        ShipIdent = GetString(root, nameof(ShipIdent)) ?? ShipIdent;
        if (EliteSrvTypes.IsRhino(loadedShipType))
        {
            ActiveSrvType = loadedShipType;
            if (loadedShipId is { } rhinoId)
            {
                srvTypesById[rhinoId] = EliteSrvTypes.Rhino;
            }
        }

        if (EliteSrvTypes.IsNomad(loadedShipType))
        {
            ActiveSrvType = EliteSrvTypes.Nomad;
            if (loadedShipId is { } loadedVehicleId)
            {
                srvTypesById[loadedVehicleId] = EliteSrvTypes.Nomad;
                KnownNomadVehicleId = loadedVehicleId;
            }
        }

        IsShutdown = false;
        IsAtMainMenu = false;
        IsAtCarrierManagement = false;
        MusicTrack = null;
    }

    private void ApplyLaunchFighter(JsonElement root, DateTimeOffset? timestamp)
    {
        IsFighterLaunched = true;
        if (GetBoolean(root, "PlayerControlled") != true)
        {
            return;
        }

        activePlayerControlledFighterId = GetInt64(root, "ID");
        activePlayerControlledFighterLaunchTime = timestamp;
        pendingPlayerControlledFighterId = activePlayerControlledFighterId;
        if (
            pendingPlayerControlledFighterId is { } vehicleId
            && srvTypesById.TryGetValue(vehicleId, out string? srvType)
            && EliteSrvTypes.IsNomad(srvType)
        )
        {
            ActiveSrvType = srvType;
            KnownNomadVehicleId = vehicleId;
            IsFighterLaunched = false;
            pendingPlayerControlledFighterId = null;
            isNomadStatusConfirmationPending = true;
        }
    }

    public bool ReconcileVehicleStatus(EliteStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        string? previousSrvType = ActiveSrvType;
        bool previousFighterState = IsFighterLaunched;

        if (status.InSrv && pendingPlayerControlledFighterId is { } vehicleId)
        {
            ActiveSrvType = EliteSrvTypes.Nomad;
            srvTypesById[vehicleId] = EliteSrvTypes.Nomad;
            KnownNomadVehicleId = vehicleId;
            IsFighterLaunched = false;
            pendingPlayerControlledFighterId = null;
            isNomadStatusConfirmationPending = false;
        }
        else if (status.InSrv)
        {
            isNomadStatusConfirmationPending = false;
        }
        else if (status.InFighter)
        {
            ConfirmFighterStatus(status);
        }
        else if (IsNomadActive && !isNomadStatusConfirmationPending)
        {
            ActiveSrvType = null;
        }

        return !string.Equals(previousSrvType, ActiveSrvType, StringComparison.OrdinalIgnoreCase)
            || previousFighterState != IsFighterLaunched;
    }

    private void ConfirmFighterStatus(EliteStatus status)
    {
        if (activePlayerControlledFighterId is { } vehicleId)
        {
            if (IsFighterStatusOlderThanLaunch(status))
            {
                return;
            }
            if (IsFighterStatusFreshForLaunch(status))
            {
                srvTypesById.Remove(vehicleId);
                if (KnownNomadVehicleId == vehicleId)
                {
                    KnownNomadVehicleId = null;
                }
            }
            else if (srvTypesById.TryGetValue(vehicleId, out string? type) && EliteSrvTypes.IsNomad(type))
            {
                // An undated snapshot cannot override a vehicle identified by the journal.
                return;
            }
        }
        if (IsNomadActive)
        {
            ActiveSrvType = null;
        }
        IsFighterLaunched = true;
        pendingPlayerControlledFighterId = null;
        isNomadStatusConfirmationPending = false;
    }

    private bool IsFighterStatusOlderThanLaunch(EliteStatus status) =>
        activePlayerControlledFighterLaunchTime is { } launch
        && status.Timestamp != default
        && status.Timestamp < launch;

    // Equal timestamps do not establish ordering at the journal's one-second precision.
    private bool IsFighterStatusFreshForLaunch(EliteStatus status) =>
        activePlayerControlledFighterLaunchTime is { } launch
        && status.Timestamp != default
        && status.Timestamp > launch;

    private void ClearLiveLocationContext()
    {
        ParkedSrvType = null;
        ActiveSrvType = null;
        IsFighterLaunched = false;
        pendingPlayerControlledFighterId = null;
        activePlayerControlledFighterId = null;
        activePlayerControlledFighterLaunchTime = null;
        isNomadStatusConfirmationPending = false;
        BodyName = null;
    }

    private void RememberSrvType(JsonElement root, string? srvType)
    {
        long? vehicleId = GetInt64(root, "ID");
        if (vehicleId is not null && !string.IsNullOrWhiteSpace(srvType))
        {
            srvTypesById[vehicleId.Value] = srvType;
            if (EliteSrvTypes.IsNomad(srvType))
            {
                KnownNomadVehicleId = vehicleId.Value;
            }
            else if (KnownNomadVehicleId == vehicleId.Value)
            {
                KnownNomadVehicleId = null;
            }
        }
    }

    private void ForgetSrvType(JsonElement root)
    {
        if (GetInt64(root, "ID") is { } vehicleId)
        {
            srvTypesById.Remove(vehicleId);
            if (KnownNomadVehicleId == vehicleId)
            {
                KnownNomadVehicleId = null;
            }
        }
    }

    private bool HasCommanderChanged(string? nextCommanderName, string? nextFrontierId)
    {
        bool frontierIdChanged =
            !string.IsNullOrWhiteSpace(nextFrontierId)
            && !string.IsNullOrWhiteSpace(FrontierId)
            && !string.Equals(nextFrontierId, FrontierId, StringComparison.OrdinalIgnoreCase);
        bool commanderNameChanged =
            !string.IsNullOrWhiteSpace(nextCommanderName)
            && !string.IsNullOrWhiteSpace(CommanderName)
            && !string.Equals(nextCommanderName, CommanderName, StringComparison.OrdinalIgnoreCase);
        return frontierIdChanged || commanderNameChanged;
    }

    private void ResetActiveVehicleState()
    {
        ActiveSrvType = null;
        IsFighterLaunched = false;
        pendingPlayerControlledFighterId = null;
        activePlayerControlledFighterId = null;
        activePlayerControlledFighterLaunchTime = null;
        isNomadStatusConfirmationPending = false;
    }

    private void ResetVehicleSessionState()
    {
        ParkedSrvType = null;
        ResetActiveVehicleState();
        srvTypesById.Clear();
        KnownNomadVehicleId = null;
    }

    public JournalSnapshot CreateSnapshot(string? sourcePath, int malformedLineCount = 0)
    {
        return new JournalSnapshot(
            sourcePath,
            GameVersion,
            GameBuild,
            IsOdyssey,
            CommanderName,
            FrontierId,
            GameMode,
            SystemName,
            SystemAddress,
            StarPosition,
            BodyName,
            IsShutdown,
            LastEventTimestamp,
            ValidEventCount,
            RecognizedEventCount,
            malformedLineCount
        )
        {
            IsLegacy = IsLegacy,
            IsHorizons = IsHorizons,
        };
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string? GetNonWhitespaceString(JsonElement root, string propertyName)
    {
        string? value = GetString(root, propertyName);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static bool? GetBoolean(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False)
            ? value.GetBoolean()
            : null;
    }

    private static string? GetCurrentPlanetName(JsonElement root)
    {
        return GetString(root, "BodyType") == "Planet" ? GetString(root, "Body") : null;
    }

    private static long? GetInt64(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number) ? number : null;
    }

    private static GalacticCoordinate? GetGalacticCoordinate(JsonElement root, string propertyName)
    {
        if (
            !root.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.Array
            || value.GetArrayLength() < 3
        )
        {
            return null;
        }

        JsonElement[] coordinates = value.EnumerateArray().Take(3).ToArray();
        if (
            coordinates.Any(coordinate =>
                coordinate.ValueKind != JsonValueKind.Number
                || !coordinate.TryGetDouble(out double number)
                || !double.IsFinite(number)
            )
        )
        {
            return null;
        }

        return new GalacticCoordinate(
            coordinates[0].GetDouble(),
            coordinates[1].GetDouble(),
            coordinates[2].GetDouble()
        );
    }

    private static OdysseySuitType ParseSuitType(string? suitName)
    {
        if (string.IsNullOrWhiteSpace(suitName))
        {
            return OdysseySuitType.Unknown;
        }

        return suitName switch
        {
            _ when suitName.StartsWith("flightsuit", StringComparison.OrdinalIgnoreCase) => OdysseySuitType.Flight,
            _ when suitName.StartsWith("explorationsuit", StringComparison.OrdinalIgnoreCase) =>
                OdysseySuitType.Artemis,
            _ when suitName.StartsWith("utilitysuit", StringComparison.OrdinalIgnoreCase) => OdysseySuitType.Maverick,
            _ when suitName.StartsWith("tacticalsuit", StringComparison.OrdinalIgnoreCase) => OdysseySuitType.Dominator,
            _ => OdysseySuitType.Unknown,
        };
    }
}

public enum OdysseySuitType
{
    Unknown,
    Flight,
    Artemis,
    Maverick,
    Dominator,
}
