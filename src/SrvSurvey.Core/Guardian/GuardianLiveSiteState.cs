using System.Globalization;
using System.Text.Json;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;

namespace SrvSurvey.Core.Guardian;

public sealed class GuardianLiveSiteState
{
    private const string RuinsPrefix = "$Ancient:#index=";
    private const string StructurePrefix = "$Ancient_";
    private const string IndexMarker = ":#index=";
    private readonly TimeProvider timeProvider;
    private GuardianSiteReference[] recoveryReferences;
    private string? systemName;
    private long? systemAddress;
    private GuardianLiveSiteSnapshot? approachedSite;

    public GuardianLiveSiteState(GuardianSiteCatalog catalog, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        this.timeProvider = timeProvider ?? TimeProvider.System;
        recoveryReferences = GetSurfaceSites(catalog.Sites);
    }

    public GuardianLiveSiteSnapshot? CurrentSite { get; private set; }

    public void SetRecoveryReferences(IEnumerable<GuardianSiteReference> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        recoveryReferences = GetSurfaceSites(references);
    }

    public void SetCurrentSystem(string? systemName, long? systemAddress)
    {
        if (systemAddress is not null && approachedSite is not null && approachedSite.SystemAddress != systemAddress)
        {
            ClearSite();
        }

        if (!string.IsNullOrWhiteSpace(systemName))
        {
            this.systemName = systemName;
        }

        if (systemAddress is not null)
        {
            this.systemAddress = systemAddress;
        }
    }

    public bool Apply(JournalEventEnvelope journalEvent)
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        JsonElement root = journalEvent.Payload;

        switch (journalEvent.EventName)
        {
            case "Location":
                ApplyLocation(root, clearCurrentSite: false);
                return true;

            case "FSDJump":
            case "CarrierJump":
                ApplyLocation(root, clearCurrentSite: true);
                return true;

            case "SupercruiseExit":
                ApplyLocation(root, clearCurrentSite: false);
                return true;

            case "ApproachSettlement":
                return ApplyApproachSettlement(journalEvent);

            case "StartJump":
            case "SupercruiseEntry":
            case "Died":
            case "Resurrect":
            case "Shutdown":
                ClearSite();
                return true;

            case "Music" when string.Equals(GetString(root, "MusicTrack"), "MainMenu", StringComparison.Ordinal):
                ClearSite();
                return true;

            default:
                return false;
        }
    }

    public bool SynchronizeProximity(EliteStatus status, bool retainDuringGlide)
    {
        ArgumentNullException.ThrowIfNull(status);
        GuardianLiveSiteSnapshot? previous = CurrentSite;
        if (retainDuringGlide && approachedSite is not null)
        {
            CurrentSite = approachedSite;
            return !Equals(previous, CurrentSite);
        }

        double radius = (double)status.PlanetRadius;
        if (!HasUsableCoordinates(status) || !double.IsFinite(radius) || radius <= 0 || status.Altitude > 4_000)
        {
            if (status.Altitude > 4_000)
            {
                CurrentSite = null;
            }

            return !Equals(previous, CurrentSite);
        }

        long? system = approachedSite?.SystemAddress ?? systemAddress;
        string? bodyName = status.BodyName ?? approachedSite?.BodyName;
        if (system is null || string.IsNullOrWhiteSpace(bodyName))
        {
            return false;
        }

        var here = new SurfaceCoordinate(status.Latitude, status.Longitude);
        List<GuardianLiveSiteSnapshot> candidates = BuildProximityCandidates(system.Value, bodyName);
        CurrentSite = ResolveSynchronizedSite(candidates, system.Value, bodyName, here, radius);
        return !Equals(previous, CurrentSite);
    }

    private List<GuardianLiveSiteSnapshot> BuildProximityCandidates(long system, string bodyName)
    {
        var candidates = recoveryReferences
            .Where(reference =>
                reference.SystemAddress == system
                && MatchesBody(reference, bodyName)
                && reference.Latitude is not null
                && reference.Longitude is not null
            )
            .Select(CreateRecoveredSnapshot)
            .ToList();
        if (
            approachedSite is { Location: not null } approached
            && approached.SystemAddress == system
            && MatchesBody(approached, bodyName)
        )
        {
            int recoveredIndex = candidates.FindIndex(candidate => IsSameSite(candidate, approached));
            if (recoveredIndex >= 0)
            {
                candidates[recoveredIndex] = approached;
            }
            else
            {
                candidates.Add(approached);
            }
        }

        return candidates;
    }

    private GuardianLiveSiteSnapshot? ResolveSynchronizedSite(
        List<GuardianLiveSiteSnapshot> candidates,
        long system,
        string bodyName,
        SurfaceCoordinate here,
        double radius
    )
    {
        GuardianLiveSiteSnapshot? nearest = candidates
            .Select(candidate => new { Site = candidate, Distance = GetDistance(candidate, here, radius) })
            .Where(candidate => candidate.Distance is not null)
            .OrderBy(candidate => candidate.Distance)
            .Select(candidate => candidate.Site)
            .FirstOrDefault();
        if (nearest is not null)
        {
            approachedSite = nearest;
            return nearest;
        }

        if (
            approachedSite is { Location: null } approached
            && approached.SystemAddress == system
            && MatchesBody(approached, bodyName)
        )
        {
            return approached;
        }

        return null;
    }

    private static bool HasUsableCoordinates(EliteStatus status) =>
        status.HasLatitudeLongitude
        && IsValidCoordinate(status.Latitude, 90)
        && IsValidCoordinate(status.Longitude, 180);

    private static bool IsValidCoordinate(double value, double limit) =>
        double.IsFinite(value) && value >= -limit && value <= limit;

    public GuardianCommanderSiteSurvey CreateOrUpdateSurvey(
        string commanderName,
        bool legacy,
        GuardianCommanderSiteSurvey? existing = null
    )
    {
        if (CurrentSite is not { } site)
        {
            throw new InvalidOperationException("There is no active Guardian site to save.");
        }

        if (existing is not null && !IsSameSite(site, existing))
        {
            throw new ArgumentException("The existing survey belongs to a different Guardian site.", nameof(existing));
        }

        string siteType = existing is not null && !IsUnknown(existing.SiteType) ? existing.SiteType : site.SiteType;
        GuardianSurveyData? survey = existing?.Survey;
        return new GuardianCommanderSiteSurvey(
            existing?.Path ?? string.Empty,
            site.Name,
            string.IsNullOrWhiteSpace(site.LocalizedName)
                ? existing?.LocalizedName ?? string.Empty
                : site.LocalizedName,
            commanderName,
            existing is not null && existing.FirstVisited != DateTimeOffset.MinValue
                ? existing.FirstVisited
                : site.FirstVisited,
            existing is not null && existing.LastVisited > site.LastVisited ? existing.LastVisited : site.LastVisited,
            siteType,
            site.Index,
            site.SystemAddress,
            string.IsNullOrWhiteSpace(site.SystemName) ? existing?.SystemName ?? string.Empty : site.SystemName,
            site.BodyId,
            site.BodyName,
            existing?.Notes ?? string.Empty,
            legacy,
            new GuardianSurveyData
            {
                SiteType = siteType,
                SiteHeading = survey?.SiteHeading ?? -1,
                RelicTowerHeading = survey?.RelicTowerHeading ?? -1,
                Location = survey?.Location ?? site.Location,
                PoiStatuses = survey?.PoiStatuses ?? new Dictionary<string, GuardianPoiStatus>(StringComparer.Ordinal),
                RelicHeadings = survey?.RelicHeadings ?? new Dictionary<string, int>(StringComparer.Ordinal),
                ComponentMaterials =
                    survey?.ComponentMaterials
                    ?? new Dictionary<string, GuardianComponentLoadout>(StringComparer.Ordinal),
                RawPointsOfInterest = survey?.RawPointsOfInterest,
            },
            existing?.ActiveObelisks ?? [],
            existing?.ObeliskGroups ?? new HashSet<char>()
        )
        {
            MapMarkerOffset = existing?.MapMarkerOffset ?? default,
        };
    }

    private void ApplyLocation(JsonElement root, bool clearCurrentSite)
    {
        long? nextAddress = GetInt64(root, "SystemAddress");
        if (
            clearCurrentSite
            || (approachedSite is not null && nextAddress is not null && nextAddress != approachedSite.SystemAddress)
        )
        {
            ClearSite();
        }

        systemName = GetString(root, "StarSystem") ?? systemName;
        systemAddress = nextAddress ?? systemAddress;
    }

    private bool ApplyApproachSettlement(JournalEventEnvelope journalEvent)
    {
        JsonElement root = journalEvent.Payload;
        string? name = GetString(root, "Name");
        if (!TryParseSiteIdentity(name, out GuardianSiteKind kind, out int index))
        {
            bool hadSite = approachedSite is not null;
            ClearSite();
            return hadSite;
        }

        long? address = GetInt64(root, "SystemAddress") ?? systemAddress;
        int? bodyId = GetInt32(root, "BodyID");
        string? bodyName = GetString(root, "BodyName");
        if (address is null || bodyId is null || string.IsNullOrWhiteSpace(bodyName))
        {
            return false;
        }

        GuardianSiteReference? reference = FindReference(address.Value, bodyId.Value, bodyName, kind, index);
        DateTimeOffset timestamp = journalEvent.Timestamp ?? timeProvider.GetUtcNow();
        GuardianSurfaceLocation? location = GetLocation(root);
        string resolvedSystemName =
            reference?.SystemName
            ?? (systemAddress is null || systemAddress == address ? systemName ?? string.Empty : string.Empty);
        var next = new GuardianLiveSiteSnapshot(
            name!,
            GetString(root, "Name_Localised") ?? string.Empty,
            kind,
            index,
            reference?.SiteType ?? GetSiteType(name!, kind),
            address.Value,
            resolvedSystemName,
            bodyId.Value,
            bodyName,
            location,
            timestamp,
            timestamp,
            reference
        );

        if (approachedSite is { } current && IsSameSite(current, next))
        {
            next = next with
            {
                FirstVisited = current.FirstVisited,
                LastVisited = timestamp > current.LastVisited ? timestamp : current.LastVisited,
                LocalizedName = string.IsNullOrWhiteSpace(next.LocalizedName)
                    ? current.LocalizedName
                    : next.LocalizedName,
                Location = next.Location ?? current.Location,
            };
        }

        approachedSite = next;
        CurrentSite = next;
        systemAddress = address;
        systemName = string.IsNullOrWhiteSpace(next.SystemName) ? systemName : next.SystemName;
        return true;
    }

    private void ClearSite()
    {
        approachedSite = null;
        CurrentSite = null;
    }

    private GuardianSiteReference? FindReference(
        long address,
        int bodyId,
        string bodyName,
        GuardianSiteKind kind,
        int index
    )
    {
        GuardianSiteReference[] candidates = recoveryReferences
            .Where(reference => reference.SystemAddress == address)
            .Where(reference => reference.Kind == kind && reference.Index == index)
            .ToArray();
        return candidates.FirstOrDefault(reference => reference.BodyId == bodyId)
            ?? candidates.FirstOrDefault(reference =>
                string.Equals(
                    RemoveSystemPrefix(bodyName, reference.SystemName),
                    reference.BodyName,
                    StringComparison.OrdinalIgnoreCase
                )
            );
    }

    private static bool TryParseSiteIdentity(string? name, out GuardianSiteKind kind, out int index)
    {
        kind = default;
        index = 0;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        int start;
        if (name.StartsWith(RuinsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            kind = GuardianSiteKind.Ruins;
            start = RuinsPrefix.Length;
        }
        else if (name.StartsWith(StructurePrefix, StringComparison.OrdinalIgnoreCase))
        {
            kind = GuardianSiteKind.Structure;
            int marker = name.IndexOf(IndexMarker, StringComparison.OrdinalIgnoreCase);
            if (marker < StructurePrefix.Length)
            {
                return false;
            }

            start = marker + IndexMarker.Length;
        }
        else
        {
            return false;
        }

        int end = name.IndexOf(';', start);
        if (end <= start)
        {
            return false;
        }

        return int.TryParse(name.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out index)
            && index > 0;
    }

    private static string GetSiteType(string name, GuardianSiteKind kind)
    {
        if (kind == GuardianSiteKind.Ruins)
        {
            return "Unknown";
        }

        int marker = name.IndexOf(IndexMarker, StringComparison.OrdinalIgnoreCase);
        string settlement = (marker > 0 ? name[..marker] : name).ToLowerInvariant();
        return settlement switch
        {
            "$ancient_tiny_001" => "Lacrosse",
            "$ancient_tiny_002" => "Crossroads",
            "$ancient_tiny_003" => "Fistbump",
            "$ancient_small_001" => "Hammerbot",
            "$ancient_small_002" => "Bear",
            "$ancient_small_003" => "Bowl",
            "$ancient_small_005" => "Turtle",
            "$ancient_medium_001" => "Robolobster",
            "$ancient_medium_002" => "Squid",
            "$ancient_medium_003" => "Stickyhand",
            _ => "Unknown",
        };
    }

    private static bool IsSameSite(GuardianLiveSiteSnapshot left, GuardianLiveSiteSnapshot right)
    {
        return left.SystemAddress == right.SystemAddress
            && left.BodyId == right.BodyId
            && left.Kind == right.Kind
            && left.Index == right.Index;
    }

    private static bool IsSameSite(GuardianLiveSiteSnapshot site, GuardianCommanderSiteSurvey survey)
    {
        GuardianSiteKind kind = survey.Name.StartsWith(RuinsPrefix, StringComparison.OrdinalIgnoreCase)
            ? GuardianSiteKind.Ruins
            : GuardianSiteKind.Structure;
        return site.SystemAddress == survey.SystemAddress
            && site.BodyId == survey.BodyId
            && site.Kind == kind
            && site.Index == survey.Index;
    }

    private GuardianLiveSiteSnapshot CreateRecoveredSnapshot(GuardianSiteReference reference)
    {
        DateTimeOffset observedAt = timeProvider.GetUtcNow();
        return new GuardianLiveSiteSnapshot(
            GetSettlementName(reference),
            reference.Kind == GuardianSiteKind.Ruins
                ? $"Ancient Ruins ({reference.Index})"
                : $"Guardian Structure ({reference.Index})",
            reference.Kind,
            reference.Index,
            reference.SiteType,
            reference.SystemAddress,
            reference.SystemName,
            reference.BodyId,
            reference.FullBodyName,
            reference.Latitude is double latitude && reference.Longitude is double longitude
                ? new GuardianSurfaceLocation(latitude, longitude)
                : null,
            observedAt,
            observedAt,
            reference
        );
    }

    private static string GetSettlementName(GuardianSiteReference reference)
    {
        if (reference.Kind == GuardianSiteKind.Ruins)
        {
            return $"$Ancient:#index={reference.Index};";
        }

        string settlement = reference.SiteType.ToLowerInvariant() switch
        {
            "lacrosse" => "$Ancient_Tiny_001",
            "crossroads" => "$Ancient_Tiny_002",
            "fistbump" => "$Ancient_Tiny_003",
            "hammerbot" => "$Ancient_Small_001",
            "bear" => "$Ancient_Small_002",
            "bowl" => "$Ancient_Small_003",
            "turtle" => "$Ancient_Small_005",
            "robolobster" => "$Ancient_Medium_001",
            "squid" => "$Ancient_Medium_002",
            "stickyhand" => "$Ancient_Medium_003",
            _ => "$Ancient_Unknown",
        };
        return $"{settlement}:#index={reference.Index};";
    }

    private static double? GetDistance(GuardianLiveSiteSnapshot site, SurfaceCoordinate here, double radius)
    {
        return site.Location is { } location
            ? SurfaceNavigation.GetDistance(here, new SurfaceCoordinate(location.Latitude, location.Longitude), radius)
            : null;
    }

    private static bool MatchesBody(GuardianSiteReference reference, string bodyName)
    {
        return string.Equals(reference.FullBodyName, bodyName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                reference.BodyName,
                RemoveSystemPrefix(bodyName, reference.SystemName),
                StringComparison.OrdinalIgnoreCase
            );
    }

    private bool MatchesBody(GuardianLiveSiteSnapshot site, string bodyName)
    {
        if (string.Equals(site.BodyName, bodyName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string effectiveSystem = !string.IsNullOrWhiteSpace(site.SystemName)
            ? site.SystemName
            : systemName ?? string.Empty;
        return string.Equals(
            RemoveSystemPrefix(site.BodyName, effectiveSystem),
            RemoveSystemPrefix(bodyName, effectiveSystem),
            StringComparison.OrdinalIgnoreCase
        );
    }

    private static GuardianSiteReference[] GetSurfaceSites(IEnumerable<GuardianSiteReference> references)
    {
        return references
            .Where(reference => reference.Kind is GuardianSiteKind.Ruins or GuardianSiteKind.Structure)
            .ToArray();
    }

    private static bool IsUnknown(string? value)
    {
        return string.IsNullOrWhiteSpace(value) || string.Equals(value, "Unknown", StringComparison.OrdinalIgnoreCase);
    }

    private static string RemoveSystemPrefix(string bodyName, string referenceSystem)
    {
        return bodyName.StartsWith(referenceSystem, StringComparison.OrdinalIgnoreCase)
            ? bodyName[referenceSystem.Length..].Trim()
            : bodyName;
    }

    private static GuardianSurfaceLocation? GetLocation(JsonElement root)
    {
        double? latitude = GetDouble(root, "Latitude");
        double? longitude = GetDouble(root, "Longitude");
        return latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180
            ? new GuardianSurfaceLocation(latitude.Value, longitude.Value)
            : null;
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int? GetInt32(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.TryGetInt32(out int result)
            ? result
            : null;
    }

    private static long? GetInt64(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.TryGetInt64(out long result)
            ? result
            : null;
    }

    private static double? GetDouble(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.TryGetDouble(out double result)
            && double.IsFinite(result)
            ? result
            : null;
    }
}

public sealed record GuardianLiveSiteSnapshot(
    string Name,
    string LocalizedName,
    GuardianSiteKind Kind,
    int Index,
    string SiteType,
    long SystemAddress,
    string SystemName,
    int BodyId,
    string BodyName,
    GuardianSurfaceLocation? Location,
    DateTimeOffset FirstVisited,
    DateTimeOffset LastVisited,
    GuardianSiteReference? Reference
)
{
    public bool IsKnownReference => Reference is not null;
}
