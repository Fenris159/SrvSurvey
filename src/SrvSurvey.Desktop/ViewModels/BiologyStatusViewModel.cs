using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed record BiologyStatusViewModel(
    int BodyId,
    string BodyName,
    int AnalyzedSignalCount,
    int SignalCount,
    IReadOnlyList<BiologyStatusSignalViewModel> Signals,
    BiologyActiveSampleViewModel? ActiveSample,
    BiologyCodexNotificationViewModel? CodexNotification,
    bool RequiresDss,
    string Warning,
    string Footer,
    BiologyTemperatureRangeViewModel? TemperatureRange,
    bool HasCodexImageIndicator = false,
    bool HasCodexImage = false,
    bool IsStaleActiveSample = false
)
{
    private static readonly BiologyActiveSampleViewModel EmptyActiveSample = new(
        string.Empty,
        0,
        0,
        null,
        null,
        0,
        false
    );

    private static readonly Lazy<BiologyPredictionEvaluator> DefaultPredictionEvaluator = new(() =>
        new BiologyPredictionEvaluator(BiologyCriteriaCatalog.LoadEmbedded())
    );

    public bool HasSignals => Signals.Count > 0;

    public bool HasActiveSample => ActiveSample is not null;

    public BiologyActiveSampleViewModel ActiveSampleDisplay => ActiveSample ?? EmptyActiveSample;

    public bool HasCodexNotification => CodexNotification is not null;

    public bool ShowSignalSummary => HasSignals && !HasActiveSample;

    public bool HasWarning => !string.IsNullOrWhiteSpace(Warning);

    public bool HasFooter => !string.IsNullOrWhiteSpace(Footer);

    public bool HasTemperatureRange => TemperatureRange is not null;

    public bool ShowCodexImageIndicator => HasCodexImageIndicator && !HasTemperatureRange && ActiveSample is null;

    public string ProgressText => $"{AnalyzedSignalCount:N0} of {SignalCount:N0} analyzed";

    public string CompletionPercentText => $"{CompletionPercent:N0}%";

    public double CompletionPercent =>
        SignalCount <= 0 ? 0 : Math.Clamp(AnalyzedSignalCount * 100d / SignalCount, 0, 100);

    public double TrackedCompletionPercent => CompletionPercent;

    public static BiologyStatusViewModel? Create(
        SystemScanSnapshot snapshot,
        EliteStatus? status,
        ExobiologySnapshot exobiology,
        BiologyStatusCreateOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(exobiology);
        SystemScanBodySnapshot? body = options.AllowRetainedCurrentBody ? ResolveCurrentBody(snapshot, status) : null;
        if (body is null || body.BiologicalSignalCount <= 0)
        {
            return null;
        }

        ActiveScanContext activeContext = ResolveActiveScanContext(body, exobiology);
        List<BiologyStatusSignalViewModel> signals = CreateSignals(
            body,
            activeContext.Organism,
            options.HideGeologicalSignals
        );
        BiologyActiveSampleViewModel? activeSample =
            activeContext.IsLocal && activeContext.Scan is not null
                ? CreateActiveSample(body, activeContext.Organism, exobiology, status)
                : null;
        bool isStaleActiveSample = !activeContext.IsLocal && activeContext.Scan is not null;
        string warning = BuildStaleSampleWarning(activeContext.Scan, isStaleActiveSample);
        bool allAnalyzed = body.AnalyzedBiologicalSignalCount >= body.BiologicalSignalCount;
        BiologyCodexNotificationViewModel? currentNotification = ResolveBodyNotification(
            options.CodexNotification,
            body.BodyId
        );
        string footer = BiologyStatusFooter.Build(
            body,
            activeSample,
            isStaleActiveSample,
            allAnalyzed,
            currentNotification
        );

        return new BiologyStatusViewModel(
            body.BodyId,
            body.ShortName,
            body.AnalyzedBiologicalSignalCount,
            body.BiologicalSignalCount,
            signals,
            activeSample,
            currentNotification,
            body.Organisms.Count == 0,
            warning,
            footer,
            ResolveOptionalTemperatureRange(snapshot, body, activeContext.Organism, status, options),
            HasCodexImageIndicator: currentNotification is not null,
            HasCodexImage: currentNotification?.HasImage == true,
            IsStaleActiveSample: isStaleActiveSample
        );
    }

    private readonly record struct ActiveScanContext(
        BioSampleSnapshot? Scan,
        bool IsLocal,
        SystemOrganismSnapshot? Organism
    );

    private static ActiveScanContext ResolveActiveScanContext(
        SystemScanBodySnapshot body,
        ExobiologySnapshot exobiology
    )
    {
        BioSampleSnapshot? activeScan = exobiology.ScanOne;
        bool isLocal = IsActiveScanLocal(activeScan, body.Name);
        SystemOrganismSnapshot? organism = isLocal ? FindActiveOrganism(body, activeScan!) : null;
        return new ActiveScanContext(activeScan, isLocal, organism);
    }

    private static bool IsActiveScanLocal(BioSampleSnapshot? activeScan, string bodyName)
    {
        return activeScan is not null
            && (
                string.IsNullOrWhiteSpace(activeScan.Body)
                || string.Equals(activeScan.Body, bodyName, StringComparison.OrdinalIgnoreCase)
            );
    }

    private static SystemOrganismSnapshot? FindActiveOrganism(SystemScanBodySnapshot body, BioSampleSnapshot activeScan)
    {
        SystemOrganismSnapshot? entryMatch =
            activeScan.EntryId > 0
                ? body.Organisms.FirstOrDefault(organism => organism.EntryId == activeScan.EntryId)
                : null;
        SystemOrganismSnapshot? speciesMatch =
            entryMatch is null && !string.IsNullOrWhiteSpace(activeScan.Species)
                ? body.Organisms.FirstOrDefault(organism =>
                    string.Equals(organism.Species, activeScan.Species, StringComparison.Ordinal)
                )
                : null;
        return entryMatch
            ?? speciesMatch
            ?? body.Organisms.FirstOrDefault(organism =>
                organism.EntryId is not > 0
                && string.IsNullOrWhiteSpace(organism.Species)
                && string.Equals(organism.Genus, activeScan.Genus, StringComparison.Ordinal)
            );
    }

    private static string BuildStaleSampleWarning(BioSampleSnapshot? activeScan, bool isStaleActiveSample)
    {
        if (!isStaleActiveSample || activeScan is null)
        {
            return string.Empty;
        }

        return "Incomplete "
            + FormatJournalName(activeScan.Genus)
            + " samples remain on "
            + (activeScan.Body ?? LocalizationCatalog.TranslateLabel("another body"))
            + ".";
    }

    private static BiologyCodexNotificationViewModel? ResolveBodyNotification(
        BiologyCodexNotificationViewModel? notification,
        int bodyId
    )
    {
        return notification?.BodyId == bodyId ? notification : null;
    }

    private static BiologyTemperatureRangeViewModel? ResolveOptionalTemperatureRange(
        SystemScanSnapshot snapshot,
        SystemScanBodySnapshot body,
        SystemOrganismSnapshot? activeOrganism,
        EliteStatus? status,
        BiologyStatusCreateOptions options
    )
    {
        if (!options.ShowTemperatureRangeDebug)
        {
            return null;
        }

        return CreateTemperatureRange(
            snapshot,
            body,
            activeOrganism,
            status,
            options.PredictionEvaluator ?? DefaultPredictionEvaluator.Value
        );
    }

    private static BiologyTemperatureRangeViewModel CreateTemperatureRange(
        SystemScanSnapshot snapshot,
        SystemScanBodySnapshot body,
        SystemOrganismSnapshot? organism,
        EliteStatus? status,
        BiologyPredictionEvaluator predictionEvaluator
    )
    {
        BiologyCriteriaClause? temperatureClause = null;
        string? targetName = organism?.VariantLocalized ?? organism?.SpeciesLocalized;
        BiologyPredictionInputs? inputs = BiologyPredictionContextBuilder.Build(snapshot, body.BodyId);
        if (inputs is not null && !string.IsNullOrWhiteSpace(targetName))
        {
            temperatureClause = predictionEvaluator
                .Evaluate(inputs.Context, inputs.Knowledge, targetName)
                .TargetClauses.LastOrDefault(clause =>
                    clause.Property == "temp" && clause.Operator == BiologyCriteriaOperator.Range
                );
        }

        return new BiologyTemperatureRangeViewModel(
            body.SurfaceTemperature,
            status?.Temperature is > 0 ? status.Temperature : null,
            temperatureClause?.Minimum,
            temperatureClause?.Maximum
        );
    }

    private static List<BiologyStatusSignalViewModel> CreateSignals(
        SystemScanBodySnapshot body,
        SystemOrganismSnapshot? activeOrganism,
        bool hideGeologicalSignals
    )
    {
        var signals = body
            .Organisms.Select(organism =>
            {
                string name = organism.GenusLocalized ?? FormatJournalName(organism.Genus);
                string distance = string.Empty;
                if (!organism.IsAnalyzed)
                {
                    int meters = ExobiologyReferenceCatalog.GetSampleDistanceMeters(
                        organism.GenusLocalized ?? organism.Genus
                    );
                    if (meters > 0)
                    {
                        distance = $"{meters:N0} m";
                    }
                }
                return new BiologyStatusSignalViewModel(
                    name,
                    distance,
                    organism.IsAnalyzed,
                    ReferenceEquals(organism, activeOrganism),
                    false
                );
            })
            .ToList();
        if (!hideGeologicalSignals)
        {
            for (int index = 0; index < body.GeologicalSignalCount; index++)
            {
                bool analyzed = index < body.AnalyzedGeologicalSignals.Count;
                signals.Add(
                    new BiologyStatusSignalViewModel(
                        analyzed ? body.AnalyzedGeologicalSignals[index] : $"Geo #{index + 1:N0}",
                        string.Empty,
                        analyzed,
                        false,
                        true
                    )
                );
            }
        }

        return signals;
    }

    private static BiologyActiveSampleViewModel CreateActiveSample(
        SystemScanBodySnapshot body,
        SystemOrganismSnapshot? organism,
        ExobiologySnapshot exobiology,
        EliteStatus? status
    )
    {
        BioSampleSnapshot scan = exobiology.ScanTwo ?? exobiology.ScanOne!;
        int stage = exobiology.ScanTwo is null ? 1 : 2;
        float requiredDistance = scan.Radius;
        double? nearestDistance = CalculateNearestDistance(body.Name, exobiology, status);
        double? remainingDistance = nearestDistance is null
            ? (double?)null
            : Math.Max(0, requiredDistance - nearestDistance.Value);
        long reward = organism?.Reward ?? 0;
        if (body.IsFirstFootfall)
        {
            reward *= 5;
        }

        return new BiologyActiveSampleViewModel(
            organism?.VariantLocalized
                ?? organism?.SpeciesLocalized
                ?? organism?.GenusLocalized
                ?? FormatJournalName(scan.Species),
            stage,
            requiredDistance,
            nearestDistance,
            remainingDistance,
            reward,
            body.IsFirstFootfall
        );
    }

    // Keep the legacy quarter-range cue, but clamp it to the compact shared
    // presentation so the panel ends immediately after the distance label.
    public static double GetSampleScaleBarWidth(double requiredDistanceMeters)
    {
        if (!double.IsFinite(requiredDistanceMeters) || requiredDistanceMeters <= 0)
        {
            return 0;
        }

        return Math.Clamp(requiredDistanceMeters * 0.25d, 12, 120);
    }

    private static double? CalculateNearestDistance(string bodyName, ExobiologySnapshot exobiology, EliteStatus? status)
    {
        if (status?.HasLatitudeLongitude != true || status.PlanetRadius <= 0)
        {
            return null;
        }

        var current = new SurfaceCoordinate(status.Latitude, status.Longitude);
        BioSampleSnapshot[] samples = new[] { exobiology.ScanOne, exobiology.ScanTwo }
            .Where(sample =>
                sample is not null
                && (
                    string.IsNullOrWhiteSpace(sample.Body)
                    || string.Equals(sample.Body, bodyName, StringComparison.OrdinalIgnoreCase)
                )
            )
            .Cast<BioSampleSnapshot>()
            .ToArray();
        try
        {
            return samples.Length == 0
                ? null
                : samples.Min(sample =>
                    SurfaceNavigation.GetDistance(
                        new SurfaceCoordinate(sample.Location.Latitude, sample.Location.Longitude),
                        current,
                        (double)status.PlanetRadius
                    )
                );
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static SystemScanBodySnapshot? ResolveCurrentBody(SystemScanSnapshot snapshot, EliteStatus? status)
    {
        SystemScanBodySnapshot? byName = !string.IsNullOrWhiteSpace(status?.BodyName)
            ? snapshot.Bodies.FirstOrDefault(body =>
                string.Equals(body.Name, status.BodyName, StringComparison.OrdinalIgnoreCase)
            )
            : null;
        return byName
            ?? (
                snapshot.CurrentBodyId is { } bodyId
                    ? snapshot.Bodies.FirstOrDefault(body => body.BodyId == bodyId)
                    : null
            );
    }

    private static string FormatJournalName(string value)
    {
        string normalized = value
            .Replace("$Codex_Ent_", string.Empty, StringComparison.Ordinal)
            .Replace("_Genus_Name;", string.Empty, StringComparison.Ordinal)
            .Replace("_Name;", string.Empty, StringComparison.Ordinal)
            .Replace('_', ' ')
            .Trim('$', ';', ' ');
        return string.IsNullOrWhiteSpace(normalized)
            ? LocalizationCatalog.TranslateLabel("Unidentified organism")
            : normalized;
    }
}

public readonly record struct BiologyStatusCreateOptions(
    bool HideGeologicalSignals,
    BiologyCodexNotificationViewModel? CodexNotification = null,
    bool ShowTemperatureRangeDebug = false,
    BiologyPredictionEvaluator? PredictionEvaluator = null,
    bool AllowRetainedCurrentBody = true
);

internal static class BiologyStatusFooter
{
    public static string Build(
        SystemScanBodySnapshot body,
        BiologyActiveSampleViewModel? activeSample,
        bool isStaleActiveSample,
        bool allAnalyzed,
        BiologyCodexNotificationViewModel? currentNotification
    )
    {
        if (activeSample is not null || isStaleActiveSample)
        {
            return string.Empty;
        }

        if (allAnalyzed && body.IsFirstFootfall)
        {
            return "All signals analyzed with the first-footfall bonus applied.";
        }

        if (currentNotification is not null)
        {
            return currentNotification.SummaryText;
        }

        if (body.Organisms.Count == 0)
        {
            return string.Empty;
        }

        return body.IsFirstFootfall
            ? "First-footfall rewards apply to analyzed organisms."
            : "Use the Composition Scanner to identify organisms.";
    }
}

public sealed record BiologyCodexNotificationViewModel(
    long EntryId,
    int BodyId,
    string DisplayName,
    long Reward,
    bool IsFirstFootfall,
    bool HasImage
)
{
    public string SummaryText =>
        DisplayName
        + " · "
        + FormatCredits(Reward)
        + LocalizationCatalog.TranslateLabel(IsFirstFootfall ? " · FF bonus" : string.Empty);

    public string ActionText =>
        HasImage ? "Reference image available · type .show" : "Codex details available · type .show";

    private static string FormatCredits(long value)
    {
        return value switch
        {
            >= 1_000_000 => $"{value / 1_000_000d:N2} M CR",
            >= 1_000 => $"{value / 1_000d:N1} K CR",
            _ => $"{value:N0} CR",
        };
    }
}

public sealed record BiologyStatusSignalViewModel(
    string Name,
    string Detail,
    bool IsAnalyzed,
    bool IsActive,
    bool IsGeological
)
{
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    public string DisplayText =>
        HasDetail ? $"{LocalizationCatalog.TranslateLabel(Name)} · {LocalizationCatalog.TranslateLabel(Detail)}" : Name;

    public double RowOpacity => IsAnalyzed ? 0.52 : 1;
}

public sealed record BiologyActiveSampleViewModel(
    string DisplayName,
    int Stage,
    double RequiredDistanceMeters,
    double? NearestDistanceMeters,
    double? RemainingDistanceMeters,
    long Reward,
    bool IsFirstFootfall
)
{
    public bool IsFirstSampleComplete => Stage >= 1;

    public bool IsSecondSampleComplete => Stage >= 2;

    public string StageText => $"Sample {Stage:N0} of 3 captured";

    public bool HasReward => Reward > 0;

    public string RewardText =>
        HasReward
            ? FormatCredits(Reward)
                + LocalizationCatalog.TranslateLabel(
                    (IsFirstFootfall) switch
                    {
                        true => " · FF bonus",
                        false => string.Empty,
                    }
                )
            : string.Empty;

    public string RequiredDistanceText => $"{RequiredDistanceMeters:N0} m";

    public string SampleScaleLabel => RequiredDistanceText;

    public double SampleScaleBarWidth => BiologyStatusViewModel.GetSampleScaleBarWidth(RequiredDistanceMeters);

    public double SeparationPercent =>
        NearestDistanceMeters is null || RequiredDistanceMeters <= 0
            ? 0
            : Math.Clamp(NearestDistanceMeters.Value * 100 / RequiredDistanceMeters, 0, 100);

    public bool IsSeparationReady => RemainingDistanceMeters is <= 0;

    public string DistanceText =>
        NearestDistanceMeters is null
            ? $"Move {RequiredDistanceMeters:N0} m from a prior sample."
            : (IsSeparationReady) switch
            {
                true => $"{NearestDistanceMeters:N0} m from the nearest sample · separation reached",
                false => $"{NearestDistanceMeters:N0} m from the nearest sample · "
                    + $"{RemainingDistanceMeters:N0} m remaining",
            };

    private static string FormatCredits(long value)
    {
        return value switch
        {
            >= 1_000_000 => $"{value / 1_000_000d:N2} M CR",
            >= 1_000 => $"{value / 1_000d:N1} K CR",
            _ => $"{value:N0} CR",
        };
    }
}

public sealed record BiologyTemperatureRangeViewModel(
    double BodyTemperature,
    double? LiveTemperature,
    double? Minimum,
    double? Maximum
)
{
    public bool HasLiveTemperature => LiveTemperature is not null;

    public bool HasExpectedRange => Minimum is not null || Maximum is not null;

    public string BodyTemperatureText => $"Body baseline {BodyTemperature:N1} K";

    public string LiveTemperatureText =>
        LiveTemperature is { } value ? $"Live suit temperature {value:N1} K" : "Live suit temperature unavailable";

    public string ExpectedRangeText =>
        (Minimum, Maximum) switch
        {
            ({ } minimum, { } maximum) => $"Expected organism range {minimum:N1} to {maximum:N1} K",
            ({ } minimum, null) => $"Expected organism minimum {minimum:N1} K",
            (null, { } maximum) => $"Expected organism maximum {maximum:N1} K",
            _ => "No organism-specific temperature range was resolved.",
        };

    public double BodyPositionPercent => CalculatePosition(BodyTemperature);

    public double LivePositionPercent => LiveTemperature is { } value ? CalculatePosition(value) : 0;

    private double CalculatePosition(double value)
    {
        if (Minimum is { } minimum && Maximum is { } maximum && maximum > minimum)
        {
            return Math.Clamp((value - minimum) * 100d / (maximum - minimum), 0, 100);
        }

        return Math.Clamp(50d + (value - BodyTemperature) * 2.5d, 0, 100);
    }
}
