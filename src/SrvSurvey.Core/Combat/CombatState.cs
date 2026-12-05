using System.Text.Json;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Combat;

public sealed class CombatState(TimeProvider? timeProvider = null)
{
    private const string MissionIdProperty = "MissionID";
    private readonly TimeProvider timeProvider = timeProvider ?? TimeProvider.System;
    private readonly List<MassacreMissionSnapshot> massacreMissions = [];

    public string? SettlementName { get; private set; }

    public string? SettlementFactionState { get; private set; }

    public int FootCombatKills { get; private set; }

    public long FootCombatBonds { get; private set; }

    public int Version { get; private set; }

    public IReadOnlyList<MassacreMissionSnapshot> MassacreMissions => massacreMissions;

    public bool IsAtWarSettlement =>
        !string.IsNullOrWhiteSpace(SettlementName) && SettlementFactionState is "War" or "CivilWar";

    public static bool IsMassacreMissionName(string? missionName) =>
        missionName?.StartsWith("Mission_Massacre", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsShipSymbol(string? symbol) =>
        !string.IsNullOrWhiteSpace(symbol)
        && !symbol.Equals("OnFoot", StringComparison.OrdinalIgnoreCase)
        && !symbol.Contains("suit", StringComparison.OrdinalIgnoreCase)
        && !symbol.Equals("testbuggy", StringComparison.OrdinalIgnoreCase)
        && !symbol.Contains("_srv_", StringComparison.OrdinalIgnoreCase)
        && !EliteSrvTypes.IsNomad(symbol)
        && !EliteSrvTypes.IsRhino(symbol);

    public void Reset(CombatSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        massacreMissions.Clear();
        massacreMissions.AddRange(
            snapshot.MassacreMissions.Where(IsValidMission).DistinctBy(mission => mission.MissionId)
        );
        SettlementName = null;
        SettlementFactionState = null;
        FootCombatKills = 0;
        FootCombatBonds = 0;
        Version++;
    }

    public void ResetFootCombatSession()
    {
        if (FootCombatKills == 0 && FootCombatBonds == 0)
        {
            return;
        }

        FootCombatKills = 0;
        FootCombatBonds = 0;
        Version++;
    }

    public void ClearSettlementState()
    {
        if (ClearSettlement().StateChanged)
        {
            Version++;
        }
    }

    public void CopySettlementContextFrom(CombatState source)
    {
        ArgumentNullException.ThrowIfNull(source);
        SettlementName = source.SettlementName;
        SettlementFactionState = source.SettlementFactionState;
    }

    public long[] FindUntrackedMassacreMissionIds(JsonElement missionsPayload)
    {
        var tracked = massacreMissions.Select(mission => mission.MissionId).ToHashSet();
        return ReadMassacreMissionIds(missionsPayload, "Active")
            .Concat(ReadMassacreMissionIds(missionsPayload, "Complete"))
            .Where(id => !tracked.Contains(id))
            .Distinct()
            .ToArray();
    }

    public static long[] ReadActiveMassacreMissionIds(JsonElement missionsPayload) =>
        ReadMassacreMissionIds(missionsPayload, "Active").Distinct().ToArray();

    public static long[] ReadCompletedMissionIds(JsonElement missionsPayload) =>
        ReadMissionIds(missionsPayload, "Complete").Distinct().ToArray();

    public static bool IsMassacreKillEvent(string eventName) => eventName is "Bounty" or "FactionKillBond";

    public static bool IsConflictMassacreMission(string missionName) =>
        !string.IsNullOrWhiteSpace(missionName)
        && missionName.Contains("_Conflict", StringComparison.OrdinalIgnoreCase);

    public static bool TryGetAcceptedMassacreMissionId(JournalEventEnvelope journalEvent, out long missionId)
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        missionId = 0;
        if (
            journalEvent.EventName != "MissionAccepted"
            || !IsMassacreMissionName(GetString(journalEvent.Payload, "Name"))
        )
        {
            return false;
        }

        long id = GetInt64(journalEvent.Payload, MissionIdProperty) ?? 0;
        if (id <= 0)
        {
            return false;
        }

        missionId = id;
        return true;
    }

    public bool ReplaceMassacreMissions(IEnumerable<MassacreMissionSnapshot> missions)
    {
        ArgumentNullException.ThrowIfNull(missions);
        MassacreMissionSnapshot[] next = missions
            .Where(IsValidMission)
            .DistinctBy(mission => mission.MissionId)
            .ToArray();
        if (next.SequenceEqual(massacreMissions))
        {
            return false;
        }

        massacreMissions.Clear();
        massacreMissions.AddRange(next);
        Version++;
        return true;
    }

    public bool MergeRecoveredMissions(
        IEnumerable<MassacreMissionSnapshot> recovered,
        IReadOnlySet<long>? allowedMissionIds = null,
        IReadOnlySet<long>? replaceRemainingMissionIds = null
    )
    {
        ArgumentNullException.ThrowIfNull(recovered);
        MassacreMissionSnapshot[] recoveredList = recovered.Where(IsValidMission).ToArray();
        bool changed = false;
        for (int index = 0; index < recoveredList.Length; index++)
        {
            MassacreMissionSnapshot candidate = recoveredList[index];
            if (allowedMissionIds is not null && !allowedMissionIds.Contains(candidate.MissionId))
            {
                continue;
            }

            int existingIndex = massacreMissions.FindIndex(mission => mission.MissionId == candidate.MissionId);
            if (existingIndex < 0)
            {
                massacreMissions.Insert(FindRecoveredInsertIndex(recoveredList, index), candidate);
                changed = true;
            }
            else if (
                candidate.Remaining < massacreMissions[existingIndex].Remaining
                || (
                    replaceRemainingMissionIds?.Contains(candidate.MissionId) == true
                    && candidate.Remaining != massacreMissions[existingIndex].Remaining
                )
            )
            {
                massacreMissions[existingIndex] = massacreMissions[existingIndex] with
                {
                    Remaining = candidate.Remaining,
                };
                changed = true;
            }
        }

        if (changed)
        {
            Version++;
        }

        return changed;
    }

    private int FindRecoveredInsertIndex(MassacreMissionSnapshot[] recoveredList, int candidateIndex)
    {
        for (int next = candidateIndex + 1; next < recoveredList.Length; next++)
        {
            int existingIndex = massacreMissions.FindIndex(mission =>
                mission.MissionId == recoveredList[next].MissionId
            );
            if (existingIndex >= 0)
            {
                return existingIndex;
            }
        }

        return massacreMissions.Count;
    }

    public CombatApplyResult Apply(
        JournalEventEnvelope journalEvent,
        bool countProgress = true,
        bool countFootCombat = true,
        bool countShipCombat = false,
        IReadOnlySet<long>? reserveSlotMissionIds = null
    )
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        CombatApplyResult result = journalEvent.EventName switch
        {
            "ApproachSettlement" => ApplySettlement(journalEvent.Payload),
            "StartJump"
            or "SupercruiseEntry"
            or "LeaveBody"
            or "FSDJump"
            or "CarrierJump"
            or "Died"
            or "Resurrect"
            or "Shutdown" => ClearSettlement(),
            "Music"
                when string.Equals(
                    GetString(journalEvent.Payload, "MusicTrack"),
                    "MainMenu",
                    StringComparison.Ordinal
                ) => ClearSettlement(),
            "FactionKillBond" when countProgress => ApplyFactionKillBond(
                journalEvent.Payload,
                journalEvent.Timestamp ?? timeProvider.GetUtcNow(),
                countFootCombat,
                countShipCombat,
                reserveSlotMissionIds
            ),
            "MissionAccepted" => ApplyMissionAccepted(journalEvent.Payload),
            "MissionCompleted" or "MissionFailed" or "MissionAbandoned" => ApplyMissionRemoved(journalEvent.Payload),
            "Missions" => ApplyMissionReconciliation(journalEvent.Payload),
            "Bounty" when countProgress => ApplyMissionKill(
                journalEvent.Payload,
                journalEvent.Timestamp ?? timeProvider.GetUtcNow(),
                combatBond: false,
                reserveSlotMissionIds
            ),
            _ => CombatApplyResult.None,
        };

        if (result.StateChanged)
        {
            Version++;
        }

        return result;
    }

    public CombatSnapshot CreateSnapshot()
    {
        return new CombatSnapshot(massacreMissions.ToArray());
    }

    /// <summary>
    /// Editor-only sample foot-combat session for shared overlay previews.
    /// </summary>
    public void InstallEditorSession(string settlementName, string factionState, int kills, long bonds)
    {
        SettlementName = settlementName;
        SettlementFactionState = factionState;
        FootCombatKills = kills;
        FootCombatBonds = bonds;
        Version++;
    }

    private CombatApplyResult ApplySettlement(JsonElement root)
    {
        string? name = GetString(root, "Name_Localised") ?? GetString(root, "Name");
        string? factionState = GetNestedString(root, "StationFaction", "FactionState");
        if (
            string.Equals(name, SettlementName, StringComparison.Ordinal)
            && string.Equals(factionState, SettlementFactionState, StringComparison.Ordinal)
        )
        {
            return CombatApplyResult.None;
        }

        SettlementName = name;
        SettlementFactionState = factionState;
        FootCombatKills = 0;
        FootCombatBonds = 0;
        return CombatApplyResult.SessionOnly;
    }

    private CombatApplyResult ClearSettlement()
    {
        if (SettlementName is null && SettlementFactionState is null && FootCombatKills == 0 && FootCombatBonds == 0)
        {
            return CombatApplyResult.None;
        }

        SettlementName = null;
        SettlementFactionState = null;
        FootCombatKills = 0;
        FootCombatBonds = 0;
        return CombatApplyResult.SessionOnly;
    }

    private CombatApplyResult ApplyFactionKillBond(
        JsonElement root,
        DateTimeOffset timestamp,
        bool countFootCombat,
        bool countShipCombat,
        IReadOnlySet<long>? reserveSlotMissionIds
    )
    {
        if (countFootCombat)
        {
            FootCombatKills++;
            FootCombatBonds += GetInt64(root, "Reward") ?? 0;
        }

        CombatApplyResult missionResult =
            countShipCombat && string.IsNullOrWhiteSpace(SettlementName)
                ? ApplyMissionKill(root, timestamp, combatBond: true, reserveSlotMissionIds)
                : CombatApplyResult.None;
        return new CombatApplyResult(countFootCombat || missionResult.StateChanged, missionResult.PersistenceChanged);
    }

    private CombatApplyResult ApplyMissionAccepted(JsonElement root)
    {
        string? missionName = GetString(root, "Name");
        long missionId = GetInt64(root, MissionIdProperty) ?? 0;
        if (
            !IsMassacreMissionName(missionName)
            || missionId <= 0
            || massacreMissions.Any(mission => mission.MissionId == missionId)
        )
        {
            return CombatApplyResult.None;
        }

        var mission = new MassacreMissionSnapshot(
            missionId,
            GetString(root, "Faction") ?? string.Empty,
            GetString(root, "TargetFaction") ?? string.Empty,
            GetDateTimeOffset(root, "Expiry"),
            Math.Max(0, GetInt32(root, "KillCount") ?? 0),
            Math.Max(0, GetInt32(root, "KillCount") ?? 0),
            missionName!
        );
        if (!IsValidMission(mission))
        {
            return CombatApplyResult.None;
        }

        massacreMissions.Add(mission);
        return CombatApplyResult.Persisted;
    }

    private CombatApplyResult ApplyMissionRemoved(JsonElement root)
    {
        long missionId = GetInt64(root, MissionIdProperty) ?? 0;
        return missionId > 0 && massacreMissions.RemoveAll(mission => mission.MissionId == missionId) > 0
            ? CombatApplyResult.Persisted
            : CombatApplyResult.None;
    }

    private CombatApplyResult ApplyMissionReconciliation(JsonElement root)
    {
        var activeIds = ReadMissionIds(root, "Active").ToHashSet();
        var completeIds = ReadMissionIds(root, "Complete").ToHashSet();
        bool changed =
            massacreMissions.RemoveAll(mission =>
                !activeIds.Contains(mission.MissionId) && !completeIds.Contains(mission.MissionId)
            ) > 0;
        for (int index = 0; index < massacreMissions.Count; index++)
        {
            MassacreMissionSnapshot mission = massacreMissions[index];
            if (completeIds.Contains(mission.MissionId) && mission.Remaining > 0)
            {
                massacreMissions[index] = mission with { Remaining = 0 };
                changed = true;
            }
        }

        return changed ? CombatApplyResult.Persisted : CombatApplyResult.None;
    }

    private CombatApplyResult ApplyMissionKill(
        JsonElement root,
        DateTimeOffset timestamp,
        bool combatBond,
        IReadOnlySet<long>? reserveSlotMissionIds
    )
    {
        string? victimFaction = GetString(root, "VictimFaction");
        if (string.IsNullOrWhiteSpace(victimFaction))
        {
            return CombatApplyResult.None;
        }

        var creditedMissionGivers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        for (int index = 0; index < massacreMissions.Count; index++)
        {
            MassacreMissionSnapshot mission = massacreMissions[index];
            if (
                !string.Equals(mission.TargetFaction, victimFaction, StringComparison.OrdinalIgnoreCase)
                || IsConflictMassacreMission(mission.MissionName) != combatBond
                || mission.Expires is { } expires && timestamp > expires
            )
            {
                continue;
            }

            if (reserveSlotMissionIds?.Contains(mission.MissionId) == true)
            {
                creditedMissionGivers.Add(mission.MissionGiver);
                continue;
            }

            if (mission.Remaining <= 0 || !creditedMissionGivers.Add(mission.MissionGiver))
            {
                continue;
            }

            massacreMissions[index] = mission with { Remaining = mission.Remaining - 1 };
            changed = true;
        }

        return changed ? CombatApplyResult.Persisted : CombatApplyResult.None;
    }

    private static IEnumerable<long> ReadMassacreMissionIds(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement missions) || missions.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (JsonElement mission in missions.EnumerateArray())
        {
            long missionId = GetInt64(mission, MissionIdProperty) ?? 0;
            if (missionId > 0 && IsMassacreMissionName(GetString(mission, "Name")))
            {
                yield return missionId;
            }
        }
    }

    private static IEnumerable<long> ReadMissionIds(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement missions) || missions.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (JsonElement mission in missions.EnumerateArray())
        {
            long missionId = GetInt64(mission, MissionIdProperty) ?? 0;
            if (missionId > 0)
            {
                yield return missionId;
            }
        }
    }

    private static bool IsValidMission(MassacreMissionSnapshot mission)
    {
        return mission.MissionId > 0
            && !string.IsNullOrWhiteSpace(mission.MissionGiver)
            && !string.IsNullOrWhiteSpace(mission.TargetFaction)
            && mission.KillCount >= 0
            && mission.Remaining >= 0;
    }

    private static string? GetNestedString(JsonElement root, string objectName, string propertyName)
    {
        return root.TryGetProperty(objectName, out JsonElement nested) && nested.ValueKind == JsonValueKind.Object
            ? GetString(nested, propertyName)
            : null;
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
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

    private static int? GetInt32(JsonElement root, string propertyName)
    {
        long? value = GetInt64(root, propertyName);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
    }

    private static DateTimeOffset? GetDateTimeOffset(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            && value.TryGetDateTimeOffset(out DateTimeOffset timestamp)
            ? timestamp
            : null;
    }
}

public sealed record MassacreMissionSnapshot(
    long MissionId,
    string MissionGiver,
    string TargetFaction,
    DateTimeOffset? Expires,
    int KillCount,
    int Remaining,
    string MissionName = "Mission_Massacre"
);

public sealed record CombatSnapshot(IReadOnlyList<MassacreMissionSnapshot> MassacreMissions)
{
    public static CombatSnapshot Empty { get; } = new([]);
}

public readonly record struct CombatApplyResult(bool StateChanged, bool PersistenceChanged)
{
    public static CombatApplyResult None { get; } = new(false, false);

    public static CombatApplyResult SessionOnly { get; } = new(true, false);

    public static CombatApplyResult Persisted { get; } = new(true, true);
}
