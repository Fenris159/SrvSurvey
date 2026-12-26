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
            Dictionary<string, IReadOnlyList<BoxelSystemObservation>> localByPrefix = GroupByPrefix(local.Systems);
            Dictionary<string, IReadOnlyList<BoxelSystemObservation>> routeByPrefix = GroupByPrefix(
                request.RouteSystems
            );
            ILookup<long, BoxelSystemObservation> localByAddress = local.Systems.ToLookup(system =>
                system.Boxel.SystemAddress
            );

            foreach (BoxelAddress boxel in request.Boxels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                BoxelCompletionAuditEntry? entry = null;
                if (!string.Equals(boxel.Prefix, request.ExcludedPrefix, StringComparison.Ordinal))
                {
                    entry = request.EmptyPrefixes.Contains(boxel.Prefix)
                        ? new BoxelCompletionAuditEntry(boxel, -1, false, true)
                        : await AuditBoxelAsync(
                                boxel,
                                localByPrefix.GetValueOrDefault(boxel.Prefix) ?? [],
                                localByAddress,
                                routeByPrefix.GetValueOrDefault(boxel.Prefix) ?? [],
                                request,
                                errors,
                                cancellationToken
                            )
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
        IReadOnlyList<BoxelSystemObservation> localSystems,
        ILookup<long, BoxelSystemObservation> localByAddress,
        IReadOnlyList<BoxelSystemObservation> routeSystems,
        BoxelCompletionAuditRequest request,
        List<string> errors,
        CancellationToken cancellationToken
    )
    {
        var systems = new Dictionary<string, AuditedSystem>(StringComparer.Ordinal);
        Merge(systems, localSystems, AuditObservationSource.LocalProfile, request);
        Merge(systems, routeSystems, AuditObservationSource.NavRoute, request);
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

        if (
            predictAsync is not null
            && await predictAsync(boxel, cancellationToken).ConfigureAwait(false) is { } prediction
        )
        {
            foreach (BoxelAddress target in prediction.Targets)
            {
                // Systems in a named sector carry that sector's name, so match their visits by id64.
                Merge(
                    systems,
                    localByAddress[target.SystemAddress].Select(system => system with { Boxel = target }),
                    AuditObservationSource.LocalProfile,
                    request
                );
                systems.TryAdd(target.GeneratedName, new AuditedSystem(target, false));
            }
            return new BoxelCompletionAuditEntry(
                boxel,
                systems.Count,
                prediction.Complete
                    && systems.All(entry => entry.Value.IsComplete || request.HandledSystems.Contains(entry.Key)),
                false
            );
        }
        int systemCount = systems.Count == 0 ? 0 : systems.Values.Max(system => system.Boxel.N2) + 1;
        return new BoxelCompletionAuditEntry(
            boxel,
            systemCount,
            systems.Count > 0 && systems.Values.All(system => system.IsComplete),
            false
        );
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

            systems[observation.Boxel.GeneratedName] = new AuditedSystem(observation.Boxel, isComplete);
        }
    }

    private sealed record AuditedSystem(BoxelAddress Boxel, bool IsComplete);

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
    /// <summary>Generated names the commander completed or marked empty.</summary>
    public IReadOnlySet<string> HandledSystems { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

public sealed record BoxelCompletionAuditEntry(BoxelAddress Boxel, int SystemCount, bool IsComplete, bool IsEmpty);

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
