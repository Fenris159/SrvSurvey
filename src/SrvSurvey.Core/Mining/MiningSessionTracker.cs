using System.Text.Json;
using System.Text.Json.Serialization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;

namespace SrvSurvey.Core.Mining;

public sealed record MiningMaterial(string Name, double Percentage);

public sealed record MiningProspect(
    DateTimeOffset Time,
    IReadOnlyList<MiningMaterial> Materials,
    string Core,
    string Content
)
{
    public double Remaining { get; init; } = 100;
    public string MineralSummary => string.Join(" · ", Materials.Select(m => $"{m.Name} {m.Percentage:0.0}%"));
}

public sealed record MiningCollectionEntry(DateTimeOffset Time, string Name, int Count, bool Engineering)
{
    public int? Grade =>
        Engineering
            ? Name.ToLowerInvariant() switch
            {
                "carbon" or "iron" or "lead" or "nickel" or "phosphorus" or "rhenium" or "sulphur" => 1,
                "arsenic" or "chromium" or "germanium" or "manganese" or "vanadium" or "zinc" or "zirconium" => 2,
                "boron" or "cadmium" or "mercury" or "molybdenum" or "niobium" or "tin" or "tungsten" => 3,
                "antimony" or "polonium" or "ruthenium" or "selenium" or "technetium" or "tellurium" or "yttrium" => 4,
                _ => null,
            }
            : null;
}

public sealed record MiningSession
{
    public MiningImportedReport? Imported { get; init; }
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset? LastObserved { get; set; }
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset? Ended { get; set; }
    public DateTimeOffset? PausedAt { get; set; }
    public bool PausedForTravel { get; set; }
    public DateTimeOffset? LastSupercruiseEntryAt { get; set; }
    public TimeSpan PausedDuration { get; set; }
    public string System { get; set; } = "";
    public string Ring { get; set; } = "";

    [JsonIgnore]
    public string DisplayRing => GalacticBookmark.TrimSystemPrefix(System, Ring);
    public string Ship { get; init; } = "";
    public string Notes { get; set; } = "";
    public Dictionary<string, double> Thresholds { get; set; } = [];
    public Dictionary<string, int> QualityAdjustments { get; init; } = [];
    public Dictionary<string, double> RefineryEstimates { get; init; } = [];
    public List<string> Screenshots { get; init; } = [];
    public List<MiningProspect> Prospects { get; init; } = [];
    public List<MiningProspect> ActiveProspects { get; init; } = [];
    public MiningProspect? ActiveProspect { get; set; }
    public List<MiningCollectionEntry> Collections { get; init; } = [];
    public List<MiningCollectionEntry> RefineryCarryover { get; init; } = [];
    public int? ConfirmedRefinedTons { get; set; }
    public int? ConfirmedCarryoverTons { get; set; }
    public bool EstimatedCargoBaseline { get; set; }
    public bool EstimatedMineralBreakdown { get; set; }
    public double CarryoverTons => (Imported?.CarryoverTons ?? 0) + RefineryCarryover.Sum(c => c.Count);
    public bool HasCarryover => CarryoverTons > 0;
    public bool HasUnconfirmedYield =>
        Imported is not null
        || EstimatedCargoBaseline
        || ConfirmedRefinedTons != Collections.Where(c => !c.Engineering).Sum(c => c.Count);

    public int ProspectorLimpets { get; set; }
    public int CollectorLimpets { get; set; }
    public int AsteroidAdjustment { get; set; }
    public double RefinedTons =>
        (Imported?.Tons ?? 0) + Collections.Where(item => !item.Engineering).Sum(item => item.Count);
    public int EngineeringCount =>
        (Imported?.Engineering ?? 0) + Collections.Where(item => item.Engineering).Sum(item => item.Count);
    public int Asteroids => Math.Max(0, (Imported?.Asteroids ?? 0) + Prospects.Count + AsteroidAdjustment);
    public int CoreHits => (Imported?.Cores ?? 0) + Prospects.Count(item => !string.IsNullOrEmpty(item.Core));
    public TimeSpan ActiveDuration => DurationAt(Ended ?? DateTimeOffset.UtcNow);
    public double TonsPerHour => ActiveDuration.TotalHours > 0 ? RefinedTons / ActiveDuration.TotalHours : 0;
    public double TonsPerAsteroid => Asteroids > 0 ? RefinedTons / Asteroids : 0;

    public TimeSpan DurationAt(DateTimeOffset now) =>
        TimeSpan.FromTicks(Math.Max(0, ((PausedAt ?? Ended ?? now) - Started - PausedDuration).Ticks));

    public IReadOnlyList<MiningMaterialSummary> Summarize(IReadOnlyDictionary<string, double> thresholds) =>
        Prospects
            .SelectMany(MaterialFinds)
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MiningMaterialSummary(
                MiningCommodityName.Canonical(group.Key),
                group.Count(),
                Math.Clamp(
                    group.Count(m =>
                        m.IsCore
                        || m.Percentage
                            >= thresholds
                                .FirstOrDefault(p => p.Key.Equals(group.Key, StringComparison.OrdinalIgnoreCase))
                                .Value
                    ) + QualityAdjustments.GetValueOrDefault(group.Key.ToLowerInvariant()),
                    0,
                    group.Count()
                ),
                group.Where(m => m.Percentage.HasValue).Select(m => m.Percentage!.Value).DefaultIfEmpty(0).Average(),
                group.Max(m => m.Percentage ?? 0),
                Collections
                    .Where(c => !c.Engineering && c.Name.Equals(group.Key, StringComparison.OrdinalIgnoreCase))
                    .Sum(c => c.Count)
            ))
            .OrderByDescending(item => item.Average)
            .ToArray();

    private static IEnumerable<MaterialFind> MaterialFinds(MiningProspect prospect)
    {
        foreach (MiningMaterial material in prospect.Materials)
        {
            yield return new(
                material.Name,
                material.Percentage,
                material.Name.Equals(prospect.Core, StringComparison.OrdinalIgnoreCase)
            );
        }

        if (
            !string.IsNullOrEmpty(prospect.Core)
            && !prospect.Materials.Any(m => m.Name.Equals(prospect.Core, StringComparison.OrdinalIgnoreCase))
        )
        {
            yield return new(prospect.Core, null, true);
        }
    }

    private sealed record MaterialFind(string Name, double? Percentage, bool IsCore);
}

public sealed record MiningMaterialSummary(
    string Name,
    int Finds,
    int QualityHits,
    double Average,
    double Best,
    int Tons
);

/// <summary>Session accounting accepts the existing journal feed; cargo inventory remains owned by CargoInventoryState.</summary>
public sealed class MiningSessionTracker
{
    public MiningSession? Current { get; private set; }

    public void Restore(MiningSession? session)
    {
        Current = session is { Ended: null } ? session : null;
        if (Current is { ActiveProspects.Count: 0, ActiveProspect: { } active })
        {
            Current.ActiveProspects.Add(active);
        }
    }

    public void Start(DateTimeOffset now, string system, string ring, string ship)
    {
        if (Current is not null)
        {
            return;
        }

        Current = new MiningSession
        {
            Started = now,
            System = system,
            Ring = ring,
            Ship = ship,
        };
    }

    public void Pause(DateTimeOffset now)
    {
        if (Current is { PausedAt: null } session)
        {
            session.PausedAt = now;
            session.PausedForTravel = false;
        }
    }

    public bool PauseForTravel(DateTimeOffset now)
    {
        if (
            Current is not { } session
            || now < session.Started
            || session.LastSupercruiseEntryAt is { } previous && now <= previous
        )
        {
            return false;
        }
        // Keep the consumed travel boundary after resuming and across recovery.
        session.LastSupercruiseEntryAt = now;
        if (session.PausedAt is null)
        {
            Pause(now);
            session.PausedForTravel = true;
        }
        return true;
    }

    public void Resume(DateTimeOffset now)
    {
        if (Current is not { PausedAt: { } paused } session)
        {
            return;
        }

        session.PausedDuration += now > paused ? now - paused : TimeSpan.Zero;
        session.PausedAt = null;
        session.PausedForTravel = false;
    }

    public MiningSession Stop(DateTimeOffset now)
    {
        MiningSession session = Current ?? throw new InvalidOperationException("No mining session is active.");
        Resume(now);
        session.Ended = now;
        Current = null;
        return session;
    }

    public bool Apply(JournalEventEnvelope entry)
    {
        if (Current is not { PausedAt: null } session || entry.Timestamp is not { } time || time < session.Started)
        {
            return false;
        }

        JsonElement data = entry.Payload;
        return entry.EventName switch
        {
            "LaunchDrone" => ApplyDrone(session, data),
            "ProspectedAsteroid" => ApplyProspect(session, time, data),
            "MiningRefined" => ApplyCollection(
                session,
                new MiningCollectionEntry(time, MiningJson.Text(data, "Type"), 1, false)
            ),
            "MaterialCollected" => ApplyMaterial(session, time, data),
            "SupercruiseEntry" or "FSDJump" => ReleaseProspect(session),
            "StartJump"
                when MiningJson.Text(data, "JumpType").Equals("Hyperspace", StringComparison.OrdinalIgnoreCase) =>
                ReleaseProspect(session),
            _ => false,
        };
    }

    private static bool ApplyDrone(MiningSession session, JsonElement data)
    {
        string type = MiningJson.Text(data, "Type");
        if (type.Equals("Prospector", StringComparison.OrdinalIgnoreCase))
        {
            session.ProspectorLimpets++;
        }
        else if (type.Equals("Collection", StringComparison.OrdinalIgnoreCase))
        {
            session.CollectorLimpets++;
        }
        else
        {
            return false;
        }

        return true;
    }

    private static bool ApplyProspect(MiningSession session, DateTimeOffset time, JsonElement data)
    {
        MiningMaterial[] materials = MiningJson
            .Array(data, "Materials")
            .Select(material => new MiningMaterial(
                MiningJson.Text(material, "Name"),
                MiningJson.Number(material, "Proportion")
            ))
            .Where(material => material.Name.Length > 0 && material.Percentage is >= 0 and <= 100)
            .ToArray();
        double remaining =
            data.TryGetProperty("Remaining", out JsonElement remainingValue)
            && remainingValue.TryGetDouble(out double parsedRemaining)
            && double.IsFinite(parsedRemaining)
                ? Math.Clamp(parsedRemaining, 0, 100)
                : 100;
        var prospect = new MiningProspect(
            time,
            materials,
            MiningJson.Text(data, "MotherlodeMaterial"),
            MiningJson.Text(data, "Content")
        )
        {
            Remaining = remaining,
        };
        // Depletion reports do not include an asteroid id. Match the newest
        // compatible active result instead of assuming the last launched
        // prospector is the asteroid being mined.
        if (remaining < 100 && FindMatchingActiveProspect(session, prospect) is { } match)
        {
            MiningProspect original = session.ActiveProspects[match.ActiveIndex];
            prospect = prospect with { Time = original.Time };
            if (match.HistoryIndex >= 0)
            {
                session.Prospects[match.HistoryIndex] = prospect;
            }

            if (remaining > 0)
            {
                session.ActiveProspects[match.ActiveIndex] = prospect;
            }
            else
            {
                session.ActiveProspects.RemoveAt(match.ActiveIndex);
            }
        }
        else
        {
            session.Prospects.Add(prospect);
            if (remaining > 0)
            {
                session.ActiveProspects.Add(prospect);
            }
        }

        session.ActiveProspect = session.ActiveProspects.LastOrDefault();
        return true;
    }

    private readonly record struct ActiveProspectMatch(int ActiveIndex, int HistoryIndex);

    private static ActiveProspectMatch? FindMatchingActiveProspect(MiningSession session, MiningProspect update)
    {
        for (int index = session.ActiveProspects.Count - 1; index >= 0; index--)
        {
            MiningProspect candidate = session.ActiveProspects[index];
            if (candidate.Remaining >= update.Remaining && SameAsteroidReport(candidate, update))
            {
                return new ActiveProspectMatch(index, FindHistoryIndex(session, index));
            }
        }

        return null;
    }

    private static int FindHistoryIndex(MiningSession session, int activeIndex)
    {
        MiningProspect active = session.ActiveProspects[activeIndex];
        int referenceIndex = session.Prospects.FindIndex(item => ReferenceEquals(item, active));
        if (referenceIndex >= 0)
        {
            return referenceIndex;
        }

        int occurrence = session
            .ActiveProspects.Take(activeIndex + 1)
            .Count(item => SameProspectSnapshot(item, active));
        for (int index = 0; index < session.Prospects.Count; index++)
        {
            if (SameProspectSnapshot(session.Prospects[index], active) && --occurrence == 0)
            {
                return index;
            }
        }

        return -1;
    }

    private static bool SameProspectSnapshot(MiningProspect left, MiningProspect right) =>
        left.Time == right.Time && Math.Abs(left.Remaining - right.Remaining) < 0.05 && SameAsteroidReport(left, right);

    private static bool SameAsteroidReport(MiningProspect left, MiningProspect right)
    {
        if (
            !left.Core.Equals(right.Core, StringComparison.OrdinalIgnoreCase)
            || !left.Content.Equals(right.Content, StringComparison.OrdinalIgnoreCase)
            || left.Materials.Count != right.Materials.Count
        )
        {
            return false;
        }

        return left.Materials.All(leftMaterial =>
            right.Materials.Any(rightMaterial =>
                leftMaterial.Name.Equals(rightMaterial.Name, StringComparison.OrdinalIgnoreCase)
                && Math.Abs(leftMaterial.Percentage - rightMaterial.Percentage) < 0.05
            )
        );
    }

    private static bool ReleaseProspect(MiningSession session)
    {
        if (session.ActiveProspect is null && session.ActiveProspects.Count == 0)
        {
            return false;
        }

        session.ActiveProspect = null;
        session.ActiveProspects.Clear();
        return true;
    }

    private static bool ApplyMaterial(MiningSession session, DateTimeOffset time, JsonElement data)
    {
        if (!MiningJson.Text(data, "Category").Equals("Raw", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return ApplyCollection(
            session,
            new MiningCollectionEntry(time, MiningJson.Text(data, "Name"), (int)MiningJson.Number(data, "Count"), true)
        );
    }

    private static bool ApplyCollection(MiningSession session, MiningCollectionEntry collection)
    {
        session.Collections.Add(collection);
        return true;
    }
}

internal static class MiningJson
{
    public static string Text(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    public static double Number(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out double number)
        && double.IsFinite(number)
            ? number
            : 0;

    public static IEnumerable<JsonElement> Array(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToArray()
            : [];
}
