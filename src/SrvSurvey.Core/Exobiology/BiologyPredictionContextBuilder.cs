using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Exobiology;

public static class BiologyPredictionContextBuilder
{
    private static readonly Lazy<NebulaCatalog> DefaultNebulaCatalog = new(NebulaCatalog.LoadEmbedded);
    private static readonly Lazy<ExobiologyReferenceCatalog> DefaultReferenceCatalog = new(
        ExobiologyReferenceCatalog.LoadEmbedded
    );

    public static BiologyPredictionInputs? Build(
        SystemScanSnapshot system,
        int bodyId,
        NebulaCatalog? nebulaCatalog = null,
        ExobiologyReferenceCatalog? referenceCatalog = null
    )
    {
        ArgumentNullException.ThrowIfNull(system);
        var bodiesById = new Dictionary<int, SystemScanBodySnapshot>(system.Bodies.Count);
        SystemScanBodySnapshot? primaryStar = null;
        for (int i = 0; i < system.Bodies.Count; i++)
        {
            SystemScanBodySnapshot candidate = system.Bodies[i];
            bodiesById.TryAdd(candidate.BodyId, candidate);
            if (primaryStar is null && IsMainStar(candidate))
            {
                primaryStar = candidate;
            }
        }

        if (
            !bodiesById.TryGetValue(bodyId, out SystemScanBodySnapshot? body)
            || body.Kind != SystemBodyKind.LandablePlanet
            || body.Parents.Count == 0
        )
        {
            return null;
        }

        SystemScanBodySnapshot[] parentStars = GetParentStars(system.Bodies, bodiesById, body);
        SystemScanBodySnapshot[] bodyParents = GetParentBodies(bodiesById, body);
        SystemScanBodySnapshot? brightestStar = SelectBrightestStar(parentStars, bodyParents, bodiesById, body);
        if (brightestStar is null || FlattenStarType(brightestStar.StarClass) is not { } starType)
        {
            return null;
        }

        GalacticCoordinate? position = system.StarPosition;
        nebulaCatalog ??= DefaultNebulaCatalog.Value;
        var context = new BiologyPredictionContext
        {
            PlanetClass = body.PlanetClass,
            SurfaceGravity = body.SurfaceGravity / 10,
            SurfaceTemperature = body.SurfaceTemperature,
            SurfacePressure = body.SurfacePressure / 100_000,
            Atmosphere = body.Atmosphere?.Replace(" atmosphere", string.Empty, StringComparison.Ordinal),
            AtmosphereType = body.AtmosphereType,
            AtmosphereComposition = body.AtmosphereComposition,
            DistanceFromArrivalLs = body.DistanceFromArrivalLs,
            Volcanism = string.IsNullOrEmpty(body.Volcanism) ? "None" : body.Volcanism,
            Materials = body.Materials,
            RegionId = position is null ? null : GalacticRegionMap.Find(position.Value)?.Id,
            StarTypes = [starType],
            ParentStarTypes = parentStars
                .Select(star => FlattenStarType(star.StarClass))
                .Where(type => type is not null)
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            PrimaryStarType = FlattenStarType(primaryStar?.StarClass),
            NebulaDistanceLy = position is null ? null : nebulaCatalog.FindDistanceToClosest(position.Value),
            IsWithinGuardianBubble = position is null
                ? null
                : GuardianBubbleLocator.IsWithinKnownBubble(position.Value),
        };

        return new BiologyPredictionInputs(
            context,
            CreateKnowledge(body, referenceCatalog ?? DefaultReferenceCatalog.Value)
        );
    }

    public static string? FlattenStarType(string? starType)
    {
        if (string.IsNullOrEmpty(starType))
        {
            return null;
        }

        if (starType[0] is 'D' or 'W' or 'C')
        {
            return starType[0].ToString();
        }

        return starType.Length > 1 && starType[1] == '_' ? starType[0].ToString() : starType;
    }

    private static BiologyPredictionKnowledge CreateKnowledge(
        SystemScanBodySnapshot body,
        ExobiologyReferenceCatalog referenceCatalog
    )
    {
        var knownOrganisms = body
            .Organisms.Select(organism => new
            {
                Genus = ResolveGenusDisplayName(organism, referenceCatalog),
                Species = organism.SpeciesLocalized ?? organism.Species,
            })
            .Where(organism => !string.IsNullOrWhiteSpace(organism.Genus))
            .ToArray();
        string[] knownGenera = knownOrganisms
            .Select(organism => organism.Genus!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var knownSpecies = knownOrganisms
            .Where(organism => !string.IsNullOrWhiteSpace(organism.Species))
            .GroupBy(organism => organism.Genus!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Species!, StringComparer.OrdinalIgnoreCase);

        return new BiologyPredictionKnowledge
        {
            AllGeneraKnown = body.Organisms.Count > 0 && body.Organisms.Count == body.BiologicalSignalCount,
            KnownGenera = knownGenera,
            KnownSpeciesByGenus = knownSpecies,
        };
    }

    private static string? ResolveGenusDisplayName(
        SystemOrganismSnapshot organism,
        ExobiologyReferenceCatalog referenceCatalog
    )
    {
        ExobiologyReference? reference = organism.EntryId is > 0
            ? referenceCatalog.FindByEntryId(organism.EntryId.Value)
            : null;
        reference ??=
            referenceCatalog.FindByVariant(organism.Variant) ?? referenceCatalog.FindBySpecies(organism.Species);
        if (reference is not null)
        {
            return ExobiologyReferenceCatalog.GetGenusDisplayName(reference);
        }

        if (!string.IsNullOrWhiteSpace(organism.Genus))
        {
            return ExobiologyReferenceCatalog.GetGenusDisplayName(organism.Genus);
        }

        return organism.GenusLocalized;
    }

    private static SystemScanBodySnapshot[] GetParentStars(
        IReadOnlyList<SystemScanBodySnapshot> bodies,
        Dictionary<int, SystemScanBodySnapshot> bodiesById,
        SystemScanBodySnapshot body
    )
    {
        var result = new Dictionary<int, SystemScanBodySnapshot>();
        foreach (SystemBodyParentSnapshot parent in body.Parents)
        {
            if (parent.Kind == SystemBodyParentKind.Star)
            {
                if (
                    bodiesById.TryGetValue(parent.BodyId, out SystemScanBodySnapshot? star)
                    && star.Kind == SystemBodyKind.Star
                )
                {
                    result.TryAdd(star.BodyId, star);
                }
            }
            else if (parent.Kind == SystemBodyParentKind.Null)
            {
                AddBarycentreParentStars(bodies, parent.BodyId, result);
            }
        }

        return result.Values.ToArray();
    }

    private static void AddBarycentreParentStars(
        IReadOnlyList<SystemScanBodySnapshot> bodies,
        int parentBodyId,
        Dictionary<int, SystemScanBodySnapshot> result
    )
    {
        for (int i = 0; i < bodies.Count; i++)
        {
            SystemScanBodySnapshot candidate = bodies[i];
            if (
                candidate.Kind == SystemBodyKind.Star
                && (candidate.BodyId == parentBodyId || HasBarycentreParent(candidate, parentBodyId))
            )
            {
                result.TryAdd(candidate.BodyId, candidate);
            }
        }
    }

    private static bool HasBarycentreParent(SystemScanBodySnapshot body, int targetBodyId)
    {
        foreach (SystemBodyParentSnapshot parent in body.Parents)
        {
            if (parent.BodyId == targetBodyId)
            {
                return true;
            }

            if (parent.Kind != SystemBodyParentKind.Null)
            {
                return false;
            }
        }

        return false;
    }

    private static SystemScanBodySnapshot? SelectBrightestStar(
        SystemScanBodySnapshot[] parentStars,
        SystemScanBodySnapshot[] bodyParents,
        Dictionary<int, SystemScanBodySnapshot> bodiesById,
        SystemScanBodySnapshot body
    )
    {
        SystemScanBodySnapshot? brightestStar = null;
        double highestBrightness = 0;
        for (int i = 0; i < parentStars.Length; i++)
        {
            SystemScanBodySnapshot star = parentStars[i];
            double brightness = GetRelativeBrightness(bodyParents, bodiesById, body, star);
            if (brightness <= 0)
            {
                continue;
            }

            int comparison = brightness.CompareTo(highestBrightness);
            if (brightestStar is null || comparison > 0 || (comparison == 0 && star.BodyId < brightestStar.BodyId))
            {
                brightestStar = star;
                highestBrightness = brightness;
            }
        }

        return brightestStar;
    }

    private static double GetRelativeBrightness(
        IReadOnlyList<SystemScanBodySnapshot> bodyParents,
        Dictionary<int, SystemScanBodySnapshot> bodiesById,
        SystemScanBodySnapshot body,
        SystemScanBodySnapshot star
    )
    {
        SystemScanBodySnapshot[] starParents = GetParentBodies(bodiesById, star);
        SystemScanBodySnapshot? commonParent = FindCommonParent(bodyParents, star.BodyId, starParents);
        double bodyDistance = GetSquaredPathDistance(body, bodyParents, commonParent);
        double starDistance = GetSquaredPathDistance(star, starParents, commonParent);
        double distance = Math.Sqrt(bodyDistance + starDistance);
        if (distance <= 0 || star.RadiusMeters <= 0 || star.SurfaceTemperature <= 0)
        {
            return 0;
        }

        double temperatureSquared = star.SurfaceTemperature * star.SurfaceTemperature;
        double relativeRadiance = star.RadiusMeters * temperatureSquared / distance;
        return relativeRadiance * relativeRadiance;
    }

    private static SystemScanBodySnapshot? FindCommonParent(
        IReadOnlyList<SystemScanBodySnapshot> bodyParents,
        int starBodyId,
        SystemScanBodySnapshot[] starParents
    )
    {
        for (int i = 0; i < bodyParents.Count; i++)
        {
            SystemScanBodySnapshot parent = bodyParents[i];
            if (parent.BodyId == starBodyId)
            {
                return parent;
            }

            for (int j = 0; j < starParents.Length; j++)
            {
                if (starParents[j].BodyId == parent.BodyId)
                {
                    return parent;
                }
            }
        }

        return null;
    }

    private static double GetSquaredPathDistance(
        SystemScanBodySnapshot body,
        IReadOnlyList<SystemScanBodySnapshot> parents,
        SystemScanBodySnapshot? target
    )
    {
        if (target?.BodyId == body.BodyId)
        {
            return 0;
        }

        double distance = body.SemiMajorAxis * body.SemiMajorAxis;
        for (int i = 0; i < parents.Count; i++)
        {
            SystemScanBodySnapshot parent = parents[i];
            if (parent.BodyId == target?.BodyId)
            {
                return distance;
            }

            distance += parent.SemiMajorAxis * parent.SemiMajorAxis;
        }

        return distance;
    }

    private static SystemScanBodySnapshot[] GetParentBodies(
        Dictionary<int, SystemScanBodySnapshot> bodiesById,
        SystemScanBodySnapshot body
    )
    {
        if (body.Parents.Count == 0)
        {
            return [];
        }

        var result = new List<SystemScanBodySnapshot>(body.Parents.Count);
        for (int i = 0; i < body.Parents.Count; i++)
        {
            if (bodiesById.TryGetValue(body.Parents[i].BodyId, out SystemScanBodySnapshot? parent))
            {
                result.Add(parent);
            }
        }

        return result.ToArray();
    }

    private static bool IsMainStar(SystemScanBodySnapshot body)
    {
        return body.Kind == SystemBodyKind.Star && (body.BodyId == 0 || body.Name.EndsWith('A'));
    }
}

public sealed record BiologyPredictionInputs(BiologyPredictionContext Context, BiologyPredictionKnowledge Knowledge);
