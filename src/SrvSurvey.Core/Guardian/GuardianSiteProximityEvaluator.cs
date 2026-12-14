using System.Diagnostics.CodeAnalysis;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;

namespace SrvSurvey.Core.Guardian;

public sealed class GuardianSiteProximityEvaluator
{
    public const double CurrentObeliskDistance = 25;
    public const double NearbyPointDistance = 75;
    private const string GeneticSamplerWeapon = "$humanoid_companalyser_name;";

    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "The evaluator is consumed through an instance service contract."
    )]
    public GuardianSiteProximitySnapshot? Evaluate(GuardianSiteProximityEvaluateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Status);
        ArgumentNullException.ThrowIfNull(request.Template);
        EliteStatus status = request.Status;
        GuardianSurfaceLocation siteLocation = request.SiteLocation;
        int siteHeading = request.SiteHeading;
        GuardianSiteTemplate template = request.Template;
        GuardianSurveyData? survey = request.Survey;
        IReadOnlyList<GuardianObelisk>? activeObelisks = request.ActiveObelisks;
        double radius = (double)status.PlanetRadius;
        if (
            !status.HasLatitudeLongitude
            || !double.IsFinite(radius)
            || radius <= 0
            || siteHeading is < 0 or > 359
            || !IsValidLocation(siteLocation)
            || !IsValidLocation(status.Latitude, status.Longitude)
        )
        {
            return null;
        }

        GuardianMapPoint surfaceMarkerOffset = GuardianMapMarkerOffsetCalculator.ToSurfaceCoordinates(
            request.MarkerOffset,
            siteHeading
        );

        var commander = new SurfaceCoordinate(status.Latitude, status.Longitude);
        var site = new SurfaceCoordinate(siteLocation.Latitude, siteLocation.Longitude);
        double siteDistance = SurfaceNavigation.GetDistance(commander, site, radius);
        double siteBearing = SurfaceNavigation.GetBearing(commander, site);
        double siteBearingRadians = DegreesToRadians(siteBearing);
        double commanderX = Math.Sin(siteBearingRadians) * siteDistance;
        double commanderY = -Math.Cos(siteBearingRadians) * siteDistance;
        double mapBearing = SurfaceNavigation.GetBearing(site, commander);
        double mapAngleRadians = DegreesToRadians(mapBearing - siteHeading);
        double mapX = Math.Sin(mapAngleRadians) * siteDistance;
        double mapY = -Math.Cos(mapAngleRadians) * siteDistance;
        var activeByName = (activeObelisks ?? [])
            .GroupBy(obelisk => obelisk.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        (GuardianNearbyPoint? nearestSelectable, GuardianNearbyPoint? nearestIncomplete) = FindNearestPoints(
            new ProximitySearchContext(
                request,
                surfaceMarkerOffset,
                new GuardianMapPoint(commanderX, commanderY),
                activeByName,
                IsRuins(template.SiteType),
                IndexRawPointNames(survey?.RawPointsOfInterest)
            )
        );
        GuardianNearbyPoint? nearest = ResolveNearestPoint(
            nearestSelectable,
            nearestIncomplete,
            request.PreferIncompleteMarkers
        );

        GuardianObelisk? currentObelisk = nearestSelectable
            is { Point.Type: GuardianPoiType.Obelisk, ActiveObelisk: not null, Distance: < CurrentObeliskDistance }
            ? nearestSelectable.ActiveObelisk
            : null;
        return new GuardianSiteProximitySnapshot(
            siteDistance,
            commanderX,
            commanderY,
            mapX,
            mapY,
            nearest,
            currentObelisk,
            nearestIncomplete
        );
    }

    private static (GuardianNearbyPoint? Selectable, GuardianNearbyPoint? Incomplete) FindNearestPoints(
        ProximitySearchContext context
    )
    {
        GuardianNearbyPoint? nearestSelectable = null;
        GuardianNearbyPoint? nearestIncomplete = null;
        foreach (
            GuardianPointOfInterest point in EnumerateCandidatePoints(context.Request)
                .Where(candidate =>
                    IsSelectable(candidate, context.Request.Status, context.ActiveByName, context.Request.ObeliskGroups)
                )
        )
        {
            UpdateNearestPoints(point, context, ref nearestSelectable, ref nearestIncomplete);
        }

        return (nearestSelectable, nearestIncomplete);
    }

    private static void UpdateNearestPoints(
        GuardianPointOfInterest point,
        in ProximitySearchContext context,
        ref GuardianNearbyPoint? nearestSelectable,
        ref GuardianNearbyPoint? nearestIncomplete
    )
    {
        double pointAngle = 180 - context.Request.SiteHeading - point.Angle;
        double pointRadians = DegreesToRadians(pointAngle);
        double pointX = (Math.Sin(pointRadians) * point.Distance) + context.SurfaceMarkerOffset.X;
        double pointY = (Math.Cos(pointRadians) * point.Distance) + context.SurfaceMarkerOffset.Y;
        double deltaX = pointX - context.CommanderPosition.X;
        double deltaY = pointY - context.CommanderPosition.Y;
        double distance = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY));

        bool betterSelectable = nearestSelectable is null || distance < nearestSelectable.Distance;
        bool isIncomplete = IsIncompleteMarker(
            point,
            context.RawPointNames?.Contains(point.Name) == true,
            context.Request.Survey,
            context.IsRuinsSite,
            context.Request.IncludeComponentMaterials
        );
        bool betterIncomplete = isIncomplete && (nearestIncomplete is null || distance < nearestIncomplete.Distance);
        if (!betterSelectable && !betterIncomplete)
        {
            return;
        }

        context.ActiveByName.TryGetValue(point.Name, out GuardianObelisk? activeObelisk);
        var candidate = new GuardianNearbyPoint(point, distance, pointX, pointY, activeObelisk);
        if (betterSelectable)
        {
            nearestSelectable = candidate;
        }

        if (betterIncomplete)
        {
            nearestIncomplete = candidate;
        }
    }

    private static IEnumerable<GuardianPointOfInterest> EnumerateCandidatePoints(
        GuardianSiteProximityEvaluateRequest request
    )
    {
        return request
            .Template.PointsOfInterest.Concat(
                request.IncludeComponentMaterials ? request.Template.DestructiblePanels : []
            )
            .Concat(request.Survey?.RawPointsOfInterest ?? []);
    }

    private static GuardianNearbyPoint? ResolveNearestPoint(
        GuardianNearbyPoint? nearestSelectable,
        GuardianNearbyPoint? nearestIncomplete,
        bool preferIncompleteMarkers
    )
    {
        if (preferIncompleteMarkers && nearestIncomplete is not null)
        {
            return nearestIncomplete.Distance <= NearbyPointDistance ? nearestIncomplete : null;
        }

        return nearestSelectable?.Distance <= NearbyPointDistance ? nearestSelectable : null;
    }

    private static bool IsIncompleteMarker(
        GuardianPointOfInterest point,
        bool isRawPoint,
        GuardianSurveyData? survey,
        bool isRuins,
        bool includeComponentMaterials
    )
    {
        if (point.Type is GuardianPoiType.Obelisk or GuardianPoiType.BrokenObelisk or GuardianPoiType.EmptyPuddle)
        {
            return false;
        }

        if (point.Type == GuardianPoiType.DestructiblePanel)
        {
            return includeComponentMaterials
                && (
                    survey?.ComponentMaterials.GetValueOrDefault(point.Name)?.GetItem(0)
                    ?? GuardianComponentMaterial.Unknown
                ) == GuardianComponentMaterial.Unknown;
        }

        GuardianPoiStatus poiStatus = ResolvePoiStatus(point.Name, isRawPoint, survey);
        if (point.Type == GuardianPoiType.Relic)
        {
            return poiStatus == GuardianPoiStatus.Unknown
                || (
                    !isRuins
                    && poiStatus == GuardianPoiStatus.Present
                    && !HasValidRelicHeading(point, isRawPoint, survey)
                );
        }

        return poiStatus == GuardianPoiStatus.Unknown;
    }

    private static GuardianPoiStatus ResolvePoiStatus(string pointName, bool isRawPoint, GuardianSurveyData? survey)
    {
        if (survey?.PoiStatuses.TryGetValue(pointName, out GuardianPoiStatus status) == true)
        {
            return status;
        }

        return isRawPoint ? GuardianPoiStatus.Present : GuardianPoiStatus.Unknown;
    }

    private static bool HasValidRelicHeading(GuardianPointOfInterest point, bool isRawPoint, GuardianSurveyData? survey)
    {
        if (survey?.RelicHeadings.TryGetValue(point.Name, out int heading) == true)
        {
            return heading is >= 0 and <= 359;
        }

        return isRawPoint && point.Rotation is >= 0 and <= 359;
    }

    private static HashSet<string>? IndexRawPointNames(IReadOnlyList<GuardianPointOfInterest>? rawPoints)
    {
        return rawPoints is { Count: > 0 }
            ? rawPoints.Select(point => point.Name).ToHashSet(StringComparer.Ordinal)
            : null;
    }

    private static bool IsRuins(string siteType)
    {
        return siteType.Equals("Alpha", StringComparison.OrdinalIgnoreCase)
            || siteType.Equals("Beta", StringComparison.OrdinalIgnoreCase)
            || siteType.Equals("Gamma", StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct ProximitySearchContext(
        GuardianSiteProximityEvaluateRequest Request,
        GuardianMapPoint SurfaceMarkerOffset,
        GuardianMapPoint CommanderPosition,
        Dictionary<string, GuardianObelisk> ActiveByName,
        bool IsRuinsSite,
        HashSet<string>? RawPointNames
    );

    private static bool IsSelectable(
        GuardianPointOfInterest point,
        EliteStatus status,
        Dictionary<string, GuardianObelisk> activeByName,
        IReadOnlySet<char>? obeliskGroups
    )
    {
        bool isObelisk = point.Type is GuardianPoiType.Obelisk or GuardianPoiType.BrokenObelisk;
        if (
            isObelisk
            && obeliskGroups is { Count: > 0 }
            && !string.IsNullOrEmpty(point.Name)
            && !obeliskGroups.Contains(point.Name[0])
        )
        {
            return false;
        }

        if (point.Type == GuardianPoiType.BrokenObelisk)
        {
            return false;
        }

        if (string.Equals(status.SelectedWeapon, GeneticSamplerWeapon, StringComparison.Ordinal))
        {
            return point.Type == GuardianPoiType.Relic;
        }

        bool isMobileOnSurface = status.InSrv || status.OnFoot;
        if (point.Type is GuardianPoiType.Obelisk or GuardianPoiType.Relic && !isMobileOnSurface)
        {
            return false;
        }

        return point.Type != GuardianPoiType.Obelisk || activeByName.ContainsKey(point.Name);
    }

    private static bool IsValidLocation(GuardianSurfaceLocation location)
    {
        return IsValidLocation(location.Latitude, location.Longitude);
    }

    private static bool IsValidLocation(double latitude, double longitude)
    {
        return double.IsFinite(latitude)
            && latitude is >= -90 and <= 90
            && double.IsFinite(longitude)
            && longitude is >= -180 and <= 180;
    }

    private static double DegreesToRadians(double degrees)
    {
        return degrees * Math.PI / 180;
    }
}

public sealed class GuardianSiteProximityEvaluateRequest
{
    public required EliteStatus Status { get; init; }

    public required GuardianSurfaceLocation SiteLocation { get; init; }

    public int SiteHeading { get; init; }

    public required GuardianSiteTemplate Template { get; init; }

    public GuardianSurveyData? Survey { get; init; }

    public IReadOnlyList<GuardianObelisk>? ActiveObelisks { get; init; }

    public IReadOnlySet<char>? ObeliskGroups { get; init; }

    public bool IncludeComponentMaterials { get; init; }

    public GuardianMapPoint MarkerOffset { get; init; }

    public bool PreferIncompleteMarkers { get; init; }
}

public sealed record GuardianSiteProximitySnapshot(
    double DistanceFromSite,
    double CommanderX,
    double CommanderY,
    double MapX,
    double MapY,
    GuardianNearbyPoint? NearestPoint,
    GuardianObelisk? CurrentObelisk,
    GuardianNearbyPoint? NearestIncompletePoint = null
);

public sealed record GuardianNearbyPoint(
    GuardianPointOfInterest Point,
    double Distance,
    double X,
    double Y,
    GuardianObelisk? ActiveObelisk
);
