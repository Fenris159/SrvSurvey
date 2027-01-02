using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Mining;

public enum MiningSessionYieldSort
{
    AveragePercentage,
    Finds,
}

public sealed record MiningPreferences
{
    public MiningSearchPreferences SearchOptions { get; set; } = new();
    public bool AutoStart { get; set; } = true;
    public bool AutoStopAfterTravel { get; set; } = true;
    public bool SpeakAnnouncements { get; set; }
    public bool PlayProspectChime { get; set; }
    public string Chime { get; set; } = "Two-tone";
    public int ChimeVolume { get; set; } = 70;
    public string Voice { get; set; } = "";
    public int SpeechVolume { get; set; } = 70;
    public int SpeechRate { get; set; }
    public bool AnnounceCores { get; set; } = true;
    public bool AnnounceNonCores { get; set; } = true;
    public Dictionary<string, MiningAnnouncementPreset> AnnouncementPresets { get; set; } = [];
    public bool AutoSwitchTabs { get; set; }
    public bool AutoSearch { get; set; }
    public bool NotifyProspecting { get; set; } = true;
    public bool NotifyRefined { get; set; } = true;
    public bool NotifyMaterials { get; set; } = true;
    public bool NotifyCargoFull { get; set; } = true;
    public bool HideInSupercruise { get; set; } = true;
    public bool OverlaysOnlyDuringSession { get; set; } = true;
    public int NotificationSeconds { get; set; } = 15;
    public int PersistentProspectSlots { get; set; } = 4;
    public bool HideProspectsBelowThreshold { get; set; }
    public MiningSessionYieldSort SessionYieldSort { get; set; }
    public int SessionYieldLimit { get; set; } = 5;
    public int MissionDestinationLimit { get; set; } = 3;
    public bool UseCommodityShortTags { get; set; } = true;
    public string HomeSystem { get; set; } = "";
    public Dictionary<string, double> Thresholds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MiningFiregroup> Firegroups { get; set; } = [];
}

public sealed record MiningAnnouncementPreset(Dictionary<string, double> Thresholds, bool Cores, bool NonCores);

public sealed record MiningFiregroup(int Group, string Primary, string Secondary);

public sealed record MiningCommanderData
{
    public int SchemaVersion { get; init; } = 1;
    public MiningSession? Current { get; set; }
    public MiningCargoReconciliationState CargoReconciliation { get; init; } = new();
    public List<MiningSession> History { get; init; } = [];
    public List<MiningMission> Missions { get; init; } = [];
    public MiningPreferences Settings { get; init; } = new();
    public List<string> ProcessedEvents { get; init; } = [];
    public List<MiningRing> Rings { get; init; } = [];
}

public sealed record MiningRing
{
    public string System { get; init; } = "";
    public string Body { get; init; } = "";
    public string RingType { get; set; } = "";
    public string Reserve { get; set; } = "";
    public double? ArrivalLs { get; set; }
    public double? DistanceLy { get; init; }
    public Search.GalacticCoordinate? Position { get; set; }
    public Dictionary<string, int> Hotspots { get; set; } = [];
    public DateTimeOffset Scanned { get; set; }
    public string Source { get; init; } = "Journal";
    public string Overlaps { get; init; } = "";
    public string ResourceExtractionSites { get; init; } = "";
    public string Power { get; init; } = "";
    public string PowerState { get; init; } = "";
    public string Minerals => string.Join(", ", Hotspots.Select(p => $"{p.Key} ×{p.Value}"));

    /// <summary>The order in which mining tables show the hotspots.</summary>
    [JsonIgnore]
    public IEnumerable<KeyValuePair<string, int>> RankedHotspots => Hotspots.OrderByDescending(p => p.Value);

    /// <summary>Padded counts keep ×3 before ×10 when the key is compared as text.</summary>
    [JsonIgnore]
    public string HotspotSortKey => string.Join(", ", RankedHotspots.Select(p => $"{p.Key} {p.Value:D4}"));

    [JsonIgnore]
    public string DisplayBody => GalacticBookmark.TrimSystemPrefix(System, Body);
}

/// <summary>Commander-scoped mining history and recovery, stored independently of overlay configuration.</summary>
public sealed class MiningStore
{
    private readonly string directory;

    public MiningStore(string directory)
    {
        this.directory = directory;
        try
        {
            File.Delete(Path.Combine(directory, "mining", "community-cache.json"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The retired cache is never read. A locked or protected cache must not block mining startup.
        }
    }

    public MiningCommanderData Load(string commander)
    {
        string path = GetPath(commander);
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : new();
    }

    public static string Export(MiningCommanderData state) =>
        JsonSerializer.Serialize(state, StorageJsonOptions.Indented);

    public void Save(string commander, MiningCommanderData state)
    {
        AtomicFileWriter.WriteAllText(GetPath(commander), Export(state));
    }

    public MiningCommanderData Restore(string commander, string json)
    {
        MiningCommanderData state = Parse(json);
        // Retain the pre-restore state for recovery even when an otherwise valid backup was selected accidentally.
        string path = GetPath(commander);
        if (File.Exists(path))
        {
            File.Copy(path, path + ".before-restore", true);
        }

        Save(commander, state);
        return state;
    }

    private string GetPath(string commander)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commander);
        return Path.Combine(
            directory,
            "mining",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(commander)))[..24] + ".json"
        );
    }

    public static MiningCommanderData Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (
            document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("SchemaVersion", out JsonElement version)
            || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out int number)
            || number != 1
        )
        {
            throw new JsonException("Unsupported mining backup format.");
        }

        MiningCommanderData state =
            JsonSerializer.Deserialize<MiningCommanderData>(json, StorageJsonOptions.Indented)
            ?? throw new JsonException("Empty mining backup.");
        if (
            state.CargoReconciliation is null
            || state.CargoReconciliation.Mineral is null
            || state.CargoReconciliation.LastCount < 0
            || state.History is null
            || state.Missions is null
            || state.Settings is null
            || state.Rings is null
            || state.ProcessedEvents is null
            || state.Settings.SearchOptions is null
            || state.Settings.Thresholds is null
            || state.Settings.Firegroups is null
            || state.Settings.AnnouncementPresets is null
        )
        {
            throw new JsonException("Incomplete mining backup.");
        }

        if (
            state.History.Any(InvalidSession)
            || (state.Current is { } current && InvalidSession(current))
            || state.Rings.Any(r => r is null || r.Hotspots is null || r.System is null || r.Body is null)
            || state.Missions.Any(m =>
                m is null
                || m.Commodity is null
                || m.Destination is null
                || m.DestinationSystem is null
                || m.DestinationStation is null
                || m.Expiry is null
                || m.Status is null
            )
        )
        {
            throw new JsonException("Invalid records in mining backup.");
        }

        ValidateSettings(state.Settings);
        return state;
    }

    private static void ValidateSettings(MiningPreferences settings)
    {
        if (
            settings.AnnouncementPresets.Values.Any(p =>
                p is null
                || p.Thresholds is null
                || p.Thresholds.Values.Any(v => !double.IsFinite(v) || v is < 0 or > 100)
            )
            || settings.Thresholds.Values.Any(v => !double.IsFinite(v) || v is < 0 or > 100)
            || settings.ChimeVolume is < 0 or > 100
            || settings.PersistentProspectSlots is < 1 or > 8
            || !Enum.IsDefined(settings.SessionYieldSort)
            || settings.SessionYieldLimit is < 1 or > 100
            || settings.Firegroups.Any(g =>
                g is null || g.Group is < 0 or > 7 || g.Primary is null || g.Secondary is null
            )
        )
        {
            throw new JsonException("Invalid mining settings in backup.");
        }
    }

    private static bool InvalidSession(MiningSession s) =>
        s is null
        || s.System is null
        || s.Ring is null
        || s.Notes is null
        || s.Thresholds is null
        || s.QualityAdjustments is null
        || s.Prospects is null
        || s.ActiveProspects is null
        || s.Collections is null
        || s.RefineryCarryover is null
        || s.Screenshots is null
        || s.RefineryEstimates is null
        || (
            s.Imported is { } imported
            && (imported.Fields is null || !double.IsFinite(imported.Tons) || imported.Tons < 0)
        )
        || s.Screenshots.Any(string.IsNullOrWhiteSpace)
        || s.Prospects.Any(InvalidProspect)
        || s.ActiveProspects.Any(InvalidProspect)
        || (s.ActiveProspect is { } activeProspect && InvalidProspect(activeProspect))
        || s.Collections.Any(c => c is null || c.Name is null || c.Count < 0)
        || s.RefineryCarryover.Any(c => c is null || c.Name is null || c.Count < 0)
        || s.RefineryEstimates.Values.Any(v => !double.IsFinite(v) || v is < 0 or > 16);

    private static bool InvalidProspect(MiningProspect prospect) =>
        prospect is null
        || prospect.Materials is null
        || !double.IsFinite(prospect.Remaining)
        || prospect.Remaining is < 0 or > 100
        || prospect.Materials.Any(m =>
            m is null || m.Name is null || !double.IsFinite(m.Percentage) || m.Percentage is < 0 or > 100
        );
}
