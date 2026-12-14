using System.Globalization;

namespace SrvSurvey.Core.Exobiology;

public sealed class BiologyPredictionEvaluator
{
    public const double MaterialPresenceThreshold = 0.25;

    private readonly BiologyCriteriaCatalog catalog;

    public BiologyPredictionEvaluator(BiologyCriteriaCatalog catalog)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public BiologyPredictionResult Evaluate(
        BiologyPredictionContext context,
        BiologyPredictionKnowledge? knowledge = null,
        string? targetVariant = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        knowledge ??= BiologyPredictionKnowledge.Empty;

        var state = new EvaluationState(context, knowledge, targetVariant);
        for (int i = 0; i < catalog.Roots.Count; i++)
        {
            state.Evaluate(catalog.Roots[i], genus: null, species: null, variant: null, commonChildren: null);
        }

        return state.CreateResult();
    }

    private sealed class EvaluationState
    {
        private const string AtmosphereCompositionProperty = "atmosComp";

        private readonly BiologyPredictionContext context;
        private readonly BiologyPredictionKnowledge knowledge;
        private readonly string? targetVariant;
        private readonly string? regionIdText;
        private readonly string? guardianText;
        private readonly string? singleAtmosphereGas;
        private readonly Dictionary<string, BiologyPrediction> predictions = new(StringComparer.Ordinal);
        private readonly HashSet<string> missingProperties = new(StringComparer.Ordinal);
        private readonly List<BiologyCriteriaClause>? activeClauses;
        private readonly List<BiologyCriteriaClause>? targetClauses;

        public EvaluationState(
            BiologyPredictionContext context,
            BiologyPredictionKnowledge knowledge,
            string? targetVariant
        )
        {
            this.context = context;
            this.knowledge = knowledge;
            this.targetVariant = targetVariant;
            regionIdText = context.RegionId?.ToString(CultureInfo.InvariantCulture);
            guardianText = context.IsWithinGuardianBubble?.ToString();
            if (context.AtmosphereComposition is { Count: 1 } composition)
            {
                foreach (KeyValuePair<string, double> entry in composition)
                {
                    singleAtmosphereGas = entry.Key;
                }
            }

            if (targetVariant is not null)
            {
                activeClauses = [];
                targetClauses = [];
            }
        }

        public bool Evaluate(
            BiologyCriteriaNode criteria,
            string? genus,
            string? species,
            string? variant,
            IReadOnlyList<BiologyCriteriaNode>? commonChildren
        )
        {
            commonChildren = criteria.CommonChildren ?? commonChildren;
            genus = criteria.Genus ?? genus;
            species = criteria.Species ?? species;
            variant = criteria.Variant ?? variant;

            if (targetVariant is null && ShouldSkipKnown(genus, species))
            {
                return false;
            }

            if (!MatchesAllQueries(criteria.Query))
            {
                return false;
            }

            int previousClauseCount = PushActiveClauses(criteria.Query);
            bool targetMatch = RecordPrediction(genus, species, variant);

            IReadOnlyList<BiologyCriteriaNode>? children = criteria.UseCommonChildren
                ? commonChildren
                : criteria.Children;
            if (children is not null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    targetMatch |= Evaluate(children[i], genus, species, variant, commonChildren);
                }
            }

            if (activeClauses is not null && activeClauses.Count > previousClauseCount)
            {
                activeClauses.RemoveRange(previousClauseCount, activeClauses.Count - previousClauseCount);
            }

            return targetMatch;
        }

        public BiologyPredictionResult CreateResult()
        {
            return new BiologyPredictionResult(
                predictions.Values.OrderBy(prediction => prediction.Name, StringComparer.Ordinal).ToArray(),
                missingProperties.Order(StringComparer.Ordinal).ToArray(),
                targetClauses is { Count: > 0 }
                    ? targetClauses.DistinctBy(clause => clause.RawText, StringComparer.Ordinal).ToArray()
                    : []
            );
        }

        private bool MatchesAllQueries(IReadOnlyList<BiologyCriteriaClause> query)
        {
            for (int i = 0; i < query.Count; i++)
            {
                if (!Matches(query[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private int PushActiveClauses(IReadOnlyList<BiologyCriteriaClause> query)
        {
            if (activeClauses is null)
            {
                return 0;
            }

            int previousCount = activeClauses.Count;
            for (int i = 0; i < query.Count; i++)
            {
                BiologyCriteriaClause clause = query[i];
                if (clause.Operator != BiologyCriteriaOperator.Comment)
                {
                    activeClauses.Add(clause);
                }
            }

            return previousCount;
        }

        private bool RecordPrediction(string? genus, string? species, string? variant)
        {
            string? currentName = FormatPredictionName(genus, species, variant);
            if (currentName is null)
            {
                return false;
            }

            bool targetMatch = string.Equals(targetVariant, currentName, StringComparison.Ordinal);
            if (targetVariant is null || targetMatch)
            {
                predictions.TryAdd(currentName, new BiologyPrediction(currentName, genus!, species!, variant!));
            }

            if (targetMatch)
            {
                targetClauses!.AddRange(activeClauses!);
            }

            return targetMatch;
        }

        private bool ShouldSkipKnown(string? genus, string? species)
        {
            if (
                !string.IsNullOrEmpty(genus)
                && knowledge.AllGeneraKnown
                && knowledge.KnownGenera.Count > 0
                && !ContainsIgnoreCase(knowledge.KnownGenera, genus)
            )
            {
                return true;
            }

            return genus is not null
                && species is not null
                && ContainsKeyIgnoreCase(knowledge.KnownSpeciesByGenus, genus);
        }

        private bool Matches(BiologyCriteriaClause clause)
        {
            if (clause.Operator == BiologyCriteriaOperator.Comment)
            {
                return true;
            }

            return clause.Operator switch
            {
                BiologyCriteriaOperator.Range => MatchesRange(clause),
                BiologyCriteriaOperator.Composition => MatchesComposition(clause),
                BiologyCriteriaOperator.Is or BiologyCriteriaOperator.All or BiologyCriteriaOperator.Not =>
                    MatchesTextOrSet(clause),
                _ => throw new InvalidOperationException($"Unsupported biology criteria operator: {clause.Operator}"),
            };
        }

        private bool MatchesRange(BiologyCriteriaClause clause)
        {
            double? numeric = clause.Property switch
            {
                "gravity" => context.SurfaceGravity,
                "temp" => context.SurfaceTemperature,
                "pressure" => context.SurfacePressure,
                "dist" => context.DistanceFromArrivalLs,
                "nebulae" => context.NebulaDistanceLy,
                _ => throw new InvalidOperationException($"Biology criteria '{clause}' requires a numeric value."),
            };
            if (numeric is not { } value)
            {
                missingProperties.Add(clause.Property);
                return false;
            }

            return (clause.Minimum is null || value >= clause.Minimum)
                && (clause.Maximum is null || value <= clause.Maximum);
        }

        private bool MatchesComposition(BiologyCriteriaClause clause)
        {
            IReadOnlyDictionary<string, double>? composition = GetComposition(clause.Property);
            if (composition is null)
            {
                missingProperties.Add(clause.Property);
                return false;
            }

            if (clause.Property == AtmosphereCompositionProperty && singleAtmosphereGas is not null)
            {
                return MatchesSingleGas(clause.Compositions, singleAtmosphereGas);
            }

            foreach (KeyValuePair<string, double> requirement in clause.Compositions)
            {
                if (
                    TryGetCompositionValue(composition, requirement.Key, out double amount)
                    && amount >= requirement.Value
                )
                {
                    return true;
                }
            }

            return false;
        }

        private bool MatchesTextOrSet(BiologyCriteriaClause clause)
        {
            if (!TryGetTextValue(clause.Property, out TextValueView bodyValue))
            {
                missingProperties.Add(clause.Property);
                return false;
            }

            return clause.Operator switch
            {
                BiologyCriteriaOperator.Is => MatchesAny(clause, bodyValue),
                BiologyCriteriaOperator.All => MatchesAll(clause, bodyValue),
                BiologyCriteriaOperator.Not => MatchesNone(clause, bodyValue),
                _ => throw new InvalidOperationException($"Unsupported biology criteria operator: {clause.Operator}"),
            };
        }

        private static bool MatchesSingleGas(IReadOnlyDictionary<string, double> requirements, string gas)
        {
            foreach (KeyValuePair<string, double> requirement in requirements)
            {
                if (gas.Equals(requirement.Key, StringComparison.OrdinalIgnoreCase) && 100 >= requirement.Value)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesAny(BiologyCriteriaClause clause, in TextValueView bodyValue)
        {
            return clause.Property switch
            {
                "mats" => MatchesAnyMaterial(clause.Values, bodyValue),
                "body" => MatchesAnyBodyPrefix(clause.Values, bodyValue),
                "volcanism" => MatchesVolcanism(clause.Values, bodyValue),
                _ => MatchesAnyValue(clause.Values, bodyValue),
            };
        }

        private static bool MatchesAnyMaterial(IReadOnlyList<string> values, in TextValueView bodyValue)
        {
            for (int i = 0; i < values.Count; i++)
            {
                if (bodyValue.HasMaterialAboveThreshold(values[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesAnyBodyPrefix(IReadOnlyList<string> values, in TextValueView bodyValue)
        {
            for (int i = 0; i < values.Count; i++)
            {
                if (bodyValue.StartsWithIgnoreCase(values[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesVolcanism(IReadOnlyList<string> values, in TextValueView bodyValue)
        {
            if (values[0] == "Any")
            {
                return !bodyValue.MatchesIgnoreCase("None");
            }

            for (int i = 0; i < values.Count; i++)
            {
                if (bodyValue.ContainsSubstringIgnoreCase(values[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesAnyValue(IReadOnlyList<string> values, in TextValueView bodyValue)
        {
            for (int i = 0; i < values.Count; i++)
            {
                if (bodyValue.MatchesIgnoreCase(values[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesAll(BiologyCriteriaClause clause, in TextValueView bodyValue)
        {
            for (int i = 0; i < clause.Values.Count; i++)
            {
                if (!bodyValue.MatchesIgnoreCase(clause.Values[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool MatchesNone(BiologyCriteriaClause clause, in TextValueView bodyValue)
        {
            for (int i = 0; i < clause.Values.Count; i++)
            {
                if (bodyValue.MatchesIgnoreCase(clause.Values[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private bool TryGetTextValue(string property, out TextValueView value)
        {
            if (property is "mats" or "matsComp" or AtmosphereCompositionProperty)
            {
                IReadOnlyDictionary<string, double>? composition = GetComposition(property);
                if (composition is null)
                {
                    value = default;
                    return false;
                }

                value = new TextValueView(composition);
                return true;
            }

            if (property is "star" or "parentStar")
            {
                IReadOnlyList<string>? list = property == "star" ? context.StarTypes : context.ParentStarTypes;
                if (list is null)
                {
                    value = default;
                    return false;
                }

                value = new TextValueView(list);
                return true;
            }

            string? single = property switch
            {
                "body" => context.PlanetClass,
                "atmosphere" => context.Atmosphere,
                "atmosType" => context.AtmosphereType,
                "volcanism" => context.Volcanism,
                "regions" => regionIdText,
                "primaryStar" => context.PrimaryStarType,
                "guardian" => guardianText,
                _ => throw new InvalidOperationException($"Unsupported biology criteria property: {property}"),
            };
            if (single is null)
            {
                value = default;
                return false;
            }

            value = new TextValueView(single);
            return true;
        }

        private IReadOnlyDictionary<string, double>? GetComposition(string property)
        {
            return property switch
            {
                AtmosphereCompositionProperty => context.AtmosphereComposition,
                "matsComp" or "mats" => context.Materials,
                _ => throw new InvalidOperationException($"Biology criteria '{property}' requires a composition."),
            };
        }

        private readonly struct TextValueView
        {
            private readonly string? single;
            private readonly IReadOnlyList<string>? list;
            private readonly IReadOnlyDictionary<string, double>? composition;

            public TextValueView(string single) => this.single = single;

            public TextValueView(IReadOnlyList<string> list) => this.list = list;

            public TextValueView(IReadOnlyDictionary<string, double> composition) => this.composition = composition;

            public bool HasMaterialAboveThreshold(string target) =>
                TryGetCompositionValue(composition!, target, out double amount) && amount > MaterialPresenceThreshold;

            public bool StartsWithIgnoreCase(string prefix) =>
                single!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

            public bool ContainsSubstringIgnoreCase(string fragment) =>
                single!.Contains(fragment, StringComparison.OrdinalIgnoreCase);

            public bool MatchesIgnoreCase(string target)
            {
                if (single is not null)
                {
                    return single.Equals(target, StringComparison.OrdinalIgnoreCase);
                }

                if (list is not null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i].Equals(target, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }

                    return false;
                }

                return TryGetCompositionValue(composition!, target, out _);
            }
        }

        private static bool TryGetCompositionValue(
            IReadOnlyDictionary<string, double> composition,
            string key,
            out double value
        )
        {
            if (composition.TryGetValue(key, out value))
            {
                return true;
            }

            if (
                composition is Dictionary<string, double> dictionary
                && ReferenceEquals(dictionary.Comparer, StringComparer.OrdinalIgnoreCase)
            )
            {
                return false;
            }

            foreach (KeyValuePair<string, double> pair in composition)
            {
                if (!pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                value = pair.Value;
                return true;
            }

            value = 0;
            return false;
        }

        private static bool ContainsIgnoreCase(IReadOnlyCollection<string> values, string target)
        {
            foreach (string value in values)
            {
                if (!value.Equals(target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static bool ContainsKeyIgnoreCase(IReadOnlyDictionary<string, string> dictionary, string key)
        {
            if (dictionary.ContainsKey(key))
            {
                return true;
            }

            if (
                dictionary is Dictionary<string, string> concrete
                && ReferenceEquals(concrete.Comparer, StringComparer.OrdinalIgnoreCase)
            )
            {
                return false;
            }

            foreach (string existing in dictionary.Keys)
            {
                if (!existing.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static string? FormatPredictionName(string? genus, string? species, string? variant)
        {
            if (genus is null || species is null || variant is null)
            {
                return null;
            }

            return variant.Length == 0 ? species : $"{genus} {species} - {variant}".Trim();
        }
    }
}

public sealed record BiologyPredictionContext
{
    public string? PlanetClass { get; init; }

    public double? SurfaceGravity { get; init; }

    public double? SurfaceTemperature { get; init; }

    public double? SurfacePressure { get; init; }

    public string? Atmosphere { get; init; }

    public string? AtmosphereType { get; init; }

    public IReadOnlyDictionary<string, double>? AtmosphereComposition { get; init; }

    public double? DistanceFromArrivalLs { get; init; }

    public string? Volcanism { get; init; }

    public IReadOnlyDictionary<string, double>? Materials { get; init; }

    public int? RegionId { get; init; }

    public IReadOnlyList<string>? StarTypes { get; init; }

    public IReadOnlyList<string>? ParentStarTypes { get; init; }

    public string? PrimaryStarType { get; init; }

    public double? NebulaDistanceLy { get; init; }

    public bool? IsWithinGuardianBubble { get; init; }
}

public sealed record BiologyPredictionKnowledge
{
    public static BiologyPredictionKnowledge Empty { get; } = new();

    public bool AllGeneraKnown { get; init; }

    public IReadOnlyCollection<string> KnownGenera { get; init; } = [];

    public IReadOnlyDictionary<string, string> KnownSpeciesByGenus { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed record BiologyPredictionResult(
    IReadOnlyList<BiologyPrediction> PredictionDetails,
    IReadOnlyList<string> MissingProperties,
    IReadOnlyList<BiologyCriteriaClause> TargetClauses
)
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "S2365:Properties should not make collection copies",
        Justification = "This get-only property caches one immutable snapshot during construction."
    )]
    public IReadOnlyList<string> Predictions { get; } =
        PredictionDetails.Select(prediction => prediction.Name).ToArray();

    public bool HasCompleteContext => MissingProperties.Count == 0;
}

public sealed record BiologyPrediction(string Name, string Genus, string Species, string Variant);
