using System.Text.Json;

namespace SrvSurvey.Core.Search;

public sealed class BoxelCompletionAuditor
{
    private readonly IBoxelLocalSystemReader localSystemReader;
    private readonly IBoxelSystemResolver systemResolver;

    private readonly Func<BoxelAddress, CancellationToken, Task<BoxelPrediction?>>? predictAsync;

    public BoxelCompletionAuditor(
        IBoxelLocalSystemReader localSystemReader,
        IBoxelSystemResolver systemResolver,
        Func<BoxelAddress, CancellationToken, Task<BoxelPrediction?>>? predictAsync = null
    )
    {
        this.localSystemReader = localSystemReader ?? throw new ArgumentNullException(nameof(localSystemReader));
        this.predictAsync = predictAsync;
        this.systemResolver = systemResolver ?? throw new ArgumentNullException(nameof(systemResolver));
    }

    public async Task<BoxelCompletionAuditResult> AuditAsync(
        BoxelCompletionAuditRequest request,
        Func<BoxelCompletionAuditProgress, CancellationToken, Task>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FrontierId);
        ArgumentNullException.ThrowIfNull(request.Boxels);
        ArgumentNullException.ThrowIfNull(request.EmptyPrefixes);
        ArgumentNullException.ThrowIfNull(request.RouteSystems);
        var entries = new List<BoxelCompletionAuditEntry>();
        var errors = new List<string>();
        int processed = 0;

        try
        {
            LegacySystemDataReadResult local = await localSystemReader
                .ReadAllAsync(request.FrontierId, cancellationToken)
                .ConfigureAwait(false);
            errors.AddRange(local.Errors);
            var observations = new AuditObservations(
                GroupByPrefix(local.Systems),
                GroupByPrefix(request.RouteSystems),
                GroupByAddress(local.Systems),
                GroupByAddress(request.RouteSystems)
            );

            foreach (BoxelAddress boxel in request.Boxels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                BoxelCompletionAuditEntry? entry = null;
                if (!string.Equals(boxel.Prefix, request.ExcludedPrefix, StringComparison.Ordinal))
                {
                    entry = request.EmptyPrefixes.Contains(boxel.Prefix)
                        ? new BoxelCompletionAuditEntry(boxel, -1, false, true)
                        : await AuditBoxelAsync(boxel, observations, request, errors, cancellationToken)
                            .ConfigureAwait(false);
                    entries.Add(entry);
                }

                processed++;
                if (progress is not null)
                {
                    await progress(
                            new BoxelCompletionAuditProgress(processed, request.Boxels.Count, boxel.Prefix, entry),
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new BoxelCompletionAuditResult(entries, errors, true, processed, request.Boxels.Count);
        }

        return new BoxelCompletionAuditResult(entries, errors, false, processed, request.Boxels.Count);
    }

    private async Task<BoxelCompletionAuditEntry> AuditBoxelAsync(
        BoxelAddress boxel,
        AuditObservations observations,
        BoxelCompletionAuditRequest request,
        List<string> errors,
        CancellationToken cancellationToken
    )
    {
        var systems = new Dictionary<string, AuditedSystem>(StringComparer.Ordinal);
        Merge(
            systems,
            observations.LocalByPrefix.GetValueOrDefault(boxel.Prefix) ?? [],
            AuditObservationSource.LocalProfile,
            request
        );
        Merge(
            systems,
            observations.RouteByPrefix.GetValueOrDefault(boxel.Prefix) ?? [],
            AuditObservationSource.NavRoute,
            request
        );
        try
        {
            IReadOnlyList<BoxelSystemObservation> spanshSystems = await systemResolver
                .SearchAsync(boxel, cancellationToken)
                .ConfigureAwait(false);
            Merge(systems, spanshSystems, AuditObservationSource.Spansh, request);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            errors.Add($"Spansh audit failed for {boxel.Prefix}: {exception.Message}");
        }

        BoxelPrediction? prediction = predictAsync is null
            ? null
            : await predictAsync(boxel, cancellationToken).ConfigureAwait(false);
        BoxelTargetSnapshot? saved = request.SavedTargets.GetValueOrDefault(boxel.Prefix);
        if (prediction is null && saved?.Complete is { } savedComplete)
        {
            // Observations alone cannot show that a boxel with predicted systems is finished.
            prediction = new BoxelPrediction(savedComplete, saved.GetPredicted(boxel).ToArray());
        }
        foreach (BoxelAddress target in prediction?.Targets ?? [])
        {
            AddTarget(target, isPredicted: true, systems, observations, request);
        }
        if (saved is not null)
        {
            AddSavedTargets(boxel, saved, systems, observations, request);
        }
        return CreateEntry(boxel, prediction, [.. systems.Values], request);
    }

    /// <summary>Adds the systems that the commander added or finished, which a prediction cannot rebuild.</summary>
    private static void AddSavedTargets(
        BoxelAddress boxel,
        BoxelTargetSnapshot saved,
        Dictionary<string, AuditedSystem> systems,
        AuditObservations observations,
        BoxelCompletionAuditRequest request
    )
    {
        foreach (BoxelAddress target in saved.GetObserved(boxel))
        {
            AddTarget(target, isPredicted: false, systems, observations, request);
        }
        foreach (
            BoxelAddress target in saved.GetPredicted(boxel).Where(target => !systems.ContainsKey(target.GeneratedName))
        )
        {
            AddTarget(target, isPredicted: true, systems, observations, request);
            AuditedSystem system = systems[target.GeneratedName];
            if (!system.IsObserved && !IsHandled(system, request))
            {
                systems.Remove(target.GeneratedName);
            }
        }
    }

    private static BoxelCompletionAuditEntry CreateEntry(
        BoxelAddress boxel,
        BoxelPrediction? prediction,
        AuditedSystem[] systems,
        BoxelCompletionAuditRequest request
    )
    {
        int systemCount = systems.Length;
        if (prediction is null)
        {
            // Without a prediction, every number up to the highest known one is expected.
            systemCount = Math.Max(
                request.CompletedRanges.GetValueOrDefault(boxel.Prefix),
                systems.Select(system => system.Boxel.N2 + 1).DefaultIfEmpty().Max()
            );
        }

        return new BoxelCompletionAuditEntry(
            boxel,
            systemCount,
            (prediction?.Complete ?? systemCount > 0) && systems.All(system => IsHandled(system, request)),
            false
        )
        {
            Targets =
                prediction is null && systems.Length == 0
                    ? null
                    : BoxelTargetSnapshot.Create(
                        boxel,
                        prediction?.Complete,
                        systems.Select(system => (system.Boxel, system.IsPredicted))
                    ),
            CompletedSystems = [.. systems.Where(system => system.IsComplete).Select(system => system.Boxel)],
            SeenSystems = [.. systems.Where(system => system.IsObserved).Select(system => system.Boxel)],
        };
    }

    private static void AddTarget(
        BoxelAddress target,
        bool isPredicted,
        Dictionary<string, AuditedSystem> systems,
        AuditObservations observations,
        BoxelCompletionAuditRequest request
    )
    {
        // Systems in a named sector carry that sector's name, so match them by id64.
        Merge(
            systems,
            observations.LocalByAddress[target.SystemAddress].Select(system => system with { Boxel = target }),
            AuditObservationSource.LocalProfile,
            request
        );
        Merge(
            systems,
            observations.RouteByAddress[target.SystemAddress].Select(system => system with { Boxel = target }),
            AuditObservationSource.NavRoute,
            request
        );
        AuditedSystem known =
            systems.GetValueOrDefault(target.GeneratedName)
            ?? new AuditedSystem(target, IsComplete: false, IsObserved: false, isPredicted);
        systems[target.GeneratedName] = known with
        {
            Boxel = BoxelSearchState.MergeObservedBoxel(known.Boxel, target),
            IsPredicted = known.IsPredicted && isPredicted,
        };
    }

    private static bool IsHandled(AuditedSystem system, BoxelCompletionAuditRequest request)
    {
        string generatedName = system.Boxel.GeneratedName;
        if (system.IsComplete || request.CompletedSystems.Contains(generatedName))
        {
            return true;
        }

        // Seeing a system proves its empty marker wrong, as it does in an open boxel.
        return request.EmptySystems.Contains(generatedName)
            ? !system.IsObserved
            : system.Boxel.N2 < request.CompletedRanges.GetValueOrDefault(system.Boxel.Prefix);
    }

    private static ILookup<long, BoxelSystemObservation> GroupByAddress(IEnumerable<BoxelSystemObservation> systems)
    {
        // Records without an id64 all share address 0 and can only be matched by name.
        return systems.Where(system => system.Boxel.SystemAddress > 0).ToLookup(system => system.Boxel.SystemAddress);
    }

    private static Dictionary<string, IReadOnlyList<BoxelSystemObservation>> GroupByPrefix(
        IEnumerable<BoxelSystemObservation> systems
    )
    {
        return systems
            .GroupBy(system => system.Boxel.Prefix, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<BoxelSystemObservation>)group.ToArray(),
                StringComparer.Ordinal
            );
    }

    private static void Merge(
        IDictionary<string, AuditedSystem> systems,
        IEnumerable<BoxelSystemObservation> observations,
        AuditObservationSource source,
        BoxelCompletionAuditRequest request
    )
    {
        foreach (BoxelSystemObservation observation in observations)
        {
            systems.TryGetValue(observation.Boxel.GeneratedName, out AuditedSystem? existing);
            bool isComplete = existing?.IsComplete ?? false;
            if (source == AuditObservationSource.LocalProfile)
            {
                isComplete |= BoxelSearchState.IsLocalVisitComplete(
                    observation.VisitedAt,
                    observation.FssAllBodies,
                    request.StartedOn,
                    request.SkipAlreadyVisited,
                    request.CompletionMode
                );
            }
            else if (source == AuditObservationSource.Spansh && observation.HasKnownBodies && request.SkipKnownToSpansh)
            {
                isComplete |= observation.SpanshUpdatedAt < request.StartedOn;
            }

            systems[observation.Boxel.GeneratedName] = new AuditedSystem(
                BoxelSearchState.MergeObservedBoxel(observation.Boxel, existing?.Boxel),
                isComplete,
                IsObserved: true,
                IsPredicted: false
            );
        }
    }

    private sealed record AuditedSystem(BoxelAddress Boxel, bool IsComplete, bool IsObserved, bool IsPredicted);

    private sealed record AuditObservations(
        IReadOnlyDictionary<string, IReadOnlyList<BoxelSystemObservation>> LocalByPrefix,
        IReadOnlyDictionary<string, IReadOnlyList<BoxelSystemObservation>> RouteByPrefix,
        ILookup<long, BoxelSystemObservation> LocalByAddress,
        ILookup<long, BoxelSystemObservation> RouteByAddress
    );

    private enum AuditObservationSource
    {
        LocalProfile,
        NavRoute,
        Spansh,
    }
}

public sealed record BoxelCompletionAuditRequest(
    string FrontierId,
    IReadOnlyCollection<BoxelAddress> Boxels,
    IReadOnlySet<string> EmptyPrefixes,
    string? ExcludedPrefix,
    DateTimeOffset StartedOn,
    bool SkipAlreadyVisited,
    bool SkipKnownToSpansh,
    BoxelCompletionMode CompletionMode,
    IReadOnlyList<BoxelSystemObservation> RouteSystems
)
{
    /// <summary>Generated names of the systems the commander finished.</summary>
    public IReadOnlySet<string> CompletedSystems { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Generated names the commander marked empty.</summary>
    public IReadOnlySet<string> EmptySystems { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>How many leading systems of each boxel an older save finished without a record of their own.</summary>
    public IReadOnlyDictionary<string, int> CompletedRanges { get; init; } =
        new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>The known targets of each boxel that was opened or audited before.</summary>
    public IReadOnlyDictionary<string, BoxelTargetSnapshot> SavedTargets { get; init; } =
        new Dictionary<string, BoxelTargetSnapshot>(StringComparer.Ordinal);
}

public sealed record BoxelCompletionAuditEntry(BoxelAddress Boxel, int SystemCount, bool IsComplete, bool IsEmpty)
{
    /// <summary>The boxel's known systems, or null when there are none and no prediction either.</summary>
    public BoxelTargetSnapshot? Targets { get; init; }

    /// <summary>The systems that local visits or online reports show to be finished.</summary>
    public IReadOnlyList<BoxelAddress> CompletedSystems { get; init; } = [];

    /// <summary>The systems that any source reported, which proves an empty marker wrong.</summary>
    public IReadOnlyList<BoxelAddress> SeenSystems { get; init; } = [];
}

public sealed record BoxelCompletionAuditProgress(
    int Processed,
    int Total,
    string Prefix,
    BoxelCompletionAuditEntry? Entry
);

public sealed record BoxelCompletionAuditResult(
    IReadOnlyList<BoxelCompletionAuditEntry> Entries,
    IReadOnlyList<string> Errors,
    bool WasCancelled,
    int Processed,
    int Total
);

internal sealed class BoxelHierarchy(BoxelAddress top, char lowMassCode) : IReadOnlyCollection<BoxelAddress>
{
    public int Count => BoxelAddress.GetTotalChildCount(top.MassCode - lowMassCode);

    public IEnumerator<BoxelAddress> GetEnumerator() => top.EnumerateHierarchy(lowMassCode).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
