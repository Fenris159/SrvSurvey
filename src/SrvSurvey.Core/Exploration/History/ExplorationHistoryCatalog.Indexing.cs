using System.Globalization;
using Microsoft.Data.Sqlite;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Exploration.History;

public sealed partial class ExplorationHistoryCatalog
{
    private const string CommitSql = "COMMIT;";
    private volatile CleanObserveState? cleanObserveState;

    private readonly record struct CatalogFileStamp(
        bool DbExists,
        long DbLength,
        long DbModifiedTicks,
        bool WalExists,
        long WalLength,
        long WalModifiedTicks
    );

    private sealed record CleanObserveState(
        CatalogFileStamp Stamp,
        string? LatestSourceName,
        ExplorationHistorySummary Summary,
        bool HasSkippedTail = false
    );

    internal static bool IsRelevantEvent(string? eventName) =>
        eventName
            is "Fileheader"
                or "Commander"
                or "LoadGame"
                or "Location"
                or "FSDJump"
                or "CarrierJump"
                or "Docked"
                or "Scan"
                or "SAAScanComplete"
                or "SellExplorationData"
                or "MultiSellExplorationData"
                or "Died"
                or "Resurrect"
                or "FSSBodySignals"
                or "SAASignalsFound"
                or "Touchdown"
                or "CodexEntry"
                or "FSSSignalDiscovered";

    private CatalogFileStamp CaptureCatalogFileStamp()
    {
        var db = new FileInfo(FilePath);
        var wal = new FileInfo(FilePath + "-wal");
        return new CatalogFileStamp(
            db.Exists,
            db.Exists ? db.Length : 0,
            db.Exists ? db.LastWriteTimeUtc.Ticks : 0,
            wal.Exists,
            wal.Exists ? wal.Length : 0,
            wal.Exists ? wal.LastWriteTimeUtc.Ticks : 0
        );
    }

    private void UpdateCleanObserveState(
        bool canCacheObserve,
        string? latestSourceName,
        ExplorationHistorySummary summary,
        bool hasSkippedTail = false
    )
    {
        cleanObserveState = canCacheObserve
            ? new CleanObserveState(CaptureCatalogFileStamp(), latestSourceName, summary, hasSkippedTail)
            : null;
    }

    private ExplorationHistorySummary Synchronize(
        IReadOnlyList<string> directories,
        IProgress<ExplorationHistoryProgress>? progress,
        CancellationToken token
    )
    {
        ArgumentNullException.ThrowIfNull(directories);
        return IndexSources(
            options => DiscoverSources(directories, options, token),
            directories,
            progress,
            fullBackfill: true,
            token: token
        );
    }

    private ExplorationHistorySummary IndexSources(
        Func<DiscoveryOptions, JournalSource[]> discover,
        IReadOnlyList<string> directories,
        IProgress<ExplorationHistoryProgress>? progress,
        bool fullBackfill,
        CancellationToken token,
        bool confirmRecovery = false
    )
    {
        using SqliteConnection connection = Open();
        JournalSource[] sources = [];
        DeferredJournal[] required = [];
        DeferredJournal[] captured = [];
        DeferredJournal[] original = [];
        var observedSources = new List<JournalSource>();
        var validatedRefreshes = new List<JournalSource>();
        var provisionalDiscovery = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        var conflictingCopies = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        bool confirmationObligation = false;
        Execute(connection, "BEGIN IMMEDIATE;");
        Execute(connection, "SAVEPOINT recovery_batch;");
        try
        {
            bool previouslyComplete = ReadMetadata(connection, "complete") == "1";
            original = ReadDeferredJournals(connection);
            required = original.ToArray();
            bool confirmation = NeedsRecoveryConfirmation(connection, required);
            confirmationObligation = confirmation;
            if (confirmation && !confirmRecovery)
            {
                ExplorationHistorySummary paused = ReadSummary(connection);
                Execute(connection, CommitSql);
                cleanObserveState = null;
                return paused;
            }
            Dictionary<string, PersistedSource> persistedSources = ReadPersistedSources(connection);
            bool expectRebuild = ExpectFullBaseline(connection, confirmation || confirmRecovery);
            bool hasPendingRecovery = HasPendingRecovery(connection, required, confirmation);
            Action<JournalSource> recordObserved = source =>
                RecordObservedSource(observedSources, conflictingCopies, source);
            var discoveryObserver = new DiscoveryObserver(
                recordObserved,
                source => RecordProvisional(provisionalDiscovery, conflictingCopies, source),
                (existing, conflicting) =>
                    RecordConflict(observedSources, provisionalDiscovery, conflictingCopies, existing, conflicting)
            );
            var initialOptions = new DiscoveryOptions(
                persistedSources,
                expectRebuild,
                AllowUnchangedFastPath: !expectRebuild && !hasPendingRecovery,
                progress,
                discoveryObserver
            );
            sources = DiscoverSafely(connection, () => discover(initialOptions));
            bool discoveredAll = fullBackfill;
            captured = CreateDeferredJournals(connection, sources, rebuild: false, persistedSources);
            if (hasPendingRecovery)
            {
                if (!discoveredAll)
                {
                    TryCaptureDeferredHashes(connection, captured, sources, required, allowDiskHashing: true, token);
                    sources = DiscoverSources(
                        directories,
                        initialOptions with
                        {
                            AllowUnchangedFastPath = false,
                        },
                        token
                    );
                    discoveredAll = true;
                    captured = captured
                        .Concat(CreateDeferredJournals(connection, sources, rebuild: false, persistedSources))
                        .Distinct()
                        .ToArray();
                }
                PrepareDeferredJournals(
                    required,
                    sources,
                    token,
                    confirmRecovery,
                    contextConnection: connection,
                    reconstructContext: true
                );
                fullBackfill |= previouslyComplete;
            }
            bool rebuild = ShouldRebuild(connection, sources, confirmation, persistedSources, token);
            if (rebuild)
            {
                captured = captured.Select(item => item with { CheckpointContext = null }).ToArray();
                if (!discoveredAll)
                {
                    TryCaptureDeferredHashes(connection, captured, sources, required, allowDiskHashing: true, token);
                    sources = DiscoverSources(
                        directories,
                        initialOptions with
                        {
                            IncludeFullBaseline = true,
                            AllowUnchangedFastPath = false,
                        },
                        token
                    );
                    captured = captured
                        .Concat(
                            CreateDeferredJournals(connection, sources, rebuild: false, persistedSources)
                                .Select(item => item with { CheckpointContext = null })
                        )
                        .Distinct()
                        .ToArray();
                }
                else
                {
                    sources = MaterializeUnchangedSourcesForRebuild(sources, persistedSources, recordObserved, token);
                }
                ValidateRebuildSources(connection, sources);
                (sources, captured) = RefreshUnexpectedRebuildIfNeeded(
                    connection,
                    sources,
                    captured,
                    new RebuildRefreshState(
                        required,
                        persistedSources,
                        expectRebuild,
                        recordObserved,
                        validatedRefreshes.Add,
                        progress
                    ),
                    token
                );
            }
            captured = ReuseVerifiedHashes(
                captured
                    .Concat(CreateDeferredJournals(connection, sources, rebuild, persistedSources))
                    .Distinct()
                    .ToArray(),
                required
            );
            sources = EnsureSourceBaselines(sources, captured, token);
            PrepareDeferredJournals(captured, sources, token, progress: progress, contextConnection: connection);
            ValidatePendingDiscovery(connection, sources);
            ReplaySources(connection, sources, required.Concat(captured).ToArray(), rebuild, progress, token);
            SetMetadata(connection, ValuationVersionKey, CurrentValuationVersion);
            Execute(
                connection,
                "DELETE FROM metadata WHERE key IN (@pending,@confirmation,@discovery);",
                ("@pending", ReconciliationPendingKey),
                ("@confirmation", RecoveryConfirmationKey),
                ("@discovery", PendingDiscoveryKey)
            );
            MarkCompleteIfEligible(connection, fullBackfill, rebuild, previouslyComplete);
            bool canCacheObserve = HasCompleteSourceIndex(connection);
            string? latestSourceName = LatestSourceOrder(connection).Name;
            ExplorationHistorySummary result = ReadSummary(connection);
            Execute(connection, CommitSql);
            UpdateCleanObserveState(canCacheObserve, latestSourceName, result);
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            cleanObserveState = null;
            PersistCanceledReplay(
                connection,
                new CancelCleanupState(
                    sources,
                    observedSources,
                    provisionalDiscovery,
                    conflictingCopies,
                    confirmationObligation
                ),
                original,
                required,
                captured
            );
            throw;
        }
        catch (Exception failure)
        {
            cleanObserveState = null;
            PersistFailedReplay(
                connection,
                new FailureCleanupState(failure, validatedRefreshes, confirmationObligation),
                sources,
                original,
                required,
                captured
            );
            throw;
        }
    }

    private static JournalSource[] MaterializeUnchangedSourcesForRebuild(
        JournalSource[] sources,
        IReadOnlyDictionary<string, PersistedSource> persistedSources,
        Action<JournalSource> recordObserved,
        CancellationToken token
    )
    {
        if (!sources.Any(source => source.IsUnchangedFromCatalog))
        {
            return sources;
        }
        var options = new DiscoveryOptions(persistedSources, IncludeFullBaseline: true, AllowUnchangedFastPath: false);
        JournalSource[] materialized = sources.ToArray();
        for (int index = 0; index < materialized.Length; index++)
        {
            JournalSource source = materialized[index];
            if (!source.IsUnchangedFromCatalog || !SameSourceVersion(source))
            {
                continue;
            }
            persistedSources.TryGetValue(source.Name, out PersistedSource? persisted);
            materialized[index] = ReadJournalSource(source.Path, options, recordObserved, persisted, token);
        }
        return materialized;
    }

    private static void MarkCompleteIfEligible(
        SqliteConnection connection,
        bool fullBackfill,
        bool rebuild,
        bool previouslyComplete
    )
    {
        if (fullBackfill || (rebuild && previouslyComplete))
        {
            SetMetadata(connection, "complete", "1");
        }
    }

    private static (JournalSource[] Sources, DeferredJournal[] Captured) RefreshUnexpectedRebuildIfNeeded(
        SqliteConnection connection,
        JournalSource[] sources,
        DeferredJournal[] captured,
        RebuildRefreshState state,
        CancellationToken token
    ) =>
        state.ExpectRebuild
            ? (sources, captured)
            : RefreshUnexpectedRebuildSources(connection, sources, captured, state, token);

    private static void RecordObservedSource(
        List<JournalSource> observedSources,
        Dictionary<string, Dictionary<string, long>> conflictingCopies,
        JournalSource source
    )
    {
        if (conflictingCopies.ContainsKey(source.Name))
        {
            return;
        }
        int existing = observedSources.FindIndex(item => SamePhysicalObservation(item, source));
        if (existing < 0)
        {
            observedSources.Add(source);
            return;
        }
        if (
            (source.Baseline is not null && observedSources[existing].Baseline is null)
            || (source.FullBaseline is not null && observedSources[existing].FullBaseline is null)
        )
        {
            observedSources[existing] = source;
        }
    }

    private static void RecordProvisional(
        Dictionary<string, Dictionary<string, long>> provisionalDiscovery,
        Dictionary<string, Dictionary<string, long>> conflictingCopies,
        JournalSource source
    )
    {
        if (
            conflictingCopies.TryGetValue(source.Name, out Dictionary<string, long>? conflictWatermarks)
            && conflictWatermarks.ContainsKey(source.Path)
        )
        {
            UpdateCopyWatermark(conflictWatermarks, source.Path, source.CompleteLength);
            return;
        }
        Dictionary<string, long> copies = GetOrCreateCopyWatermarks(provisionalDiscovery, source.Name);
        UpdateCopyWatermark(copies, source.Path, source.CompleteLength);
    }

    private static void RecordConflict(
        List<JournalSource> observedSources,
        Dictionary<string, Dictionary<string, long>> provisionalDiscovery,
        Dictionary<string, Dictionary<string, long>> conflictingCopies,
        JournalSource existing,
        JournalSource conflicting
    )
    {
        Dictionary<string, long> copies = GetOrCreateCopyWatermarks(conflictingCopies, conflicting.Name);
        if (provisionalDiscovery.Remove(conflicting.Name, out Dictionary<string, long>? provisionalCopies))
        {
            CarryProvisionalWatermark(copies, provisionalCopies, existing.Path);
            CarryProvisionalWatermark(copies, provisionalCopies, conflicting.Path);
        }
        UpdateCopyWatermark(copies, existing.Path, existing.CompleteLength);
        UpdateCopyWatermark(copies, conflicting.Path, conflicting.CompleteLength);
        observedSources.RemoveAll(item =>
            string.Equals(item.Name, conflicting.Name, StringComparison.OrdinalIgnoreCase)
        );
    }

    private static void CarryProvisionalWatermark(
        Dictionary<string, long> target,
        Dictionary<string, long> provisionalCopies,
        string path
    )
    {
        if (provisionalCopies.TryGetValue(path, out long length))
        {
            UpdateCopyWatermark(target, path, length);
        }
    }

    private static Dictionary<string, long> GetOrCreateCopyWatermarks(
        Dictionary<string, Dictionary<string, long>> map,
        string name
    )
    {
        if (!map.TryGetValue(name, out Dictionary<string, long>? copies))
        {
            copies = new Dictionary<string, long>(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
            );
            map[name] = copies;
        }
        return copies;
    }

    private static void UpdateCopyWatermark(Dictionary<string, long> copies, string path, long completeLength)
    {
        copies[path] = copies.TryGetValue(path, out long current) ? Math.Max(current, completeLength) : completeLength;
    }

    private static bool SamePhysicalObservation(JournalSource left, JournalSource right) =>
        string.Equals(left.Path, right.Path, StringComparison.Ordinal)
        && left.Length == right.Length
        && left.CompleteLength == right.CompleteLength
        && left.ModifiedTicks == right.ModifiedTicks
        && left.CreatedTicks == right.CreatedTicks
        && left.PrefixHash == right.PrefixHash;

    private static bool ExpectFullBaseline(SqliteConnection connection, bool confirmRecovery) =>
        confirmRecovery || ReadMetadata(connection, ValuationVersionKey) != CurrentValuationVersion;

    private static bool HasPendingRecovery(
        SqliteConnection connection,
        DeferredJournal[] required,
        bool confirmation
    ) => required.Length > 0 || confirmation || ReadMetadata(connection, PendingDiscoveryKey) is not null;

    private static bool ShouldRebuild(
        SqliteConnection connection,
        JournalSource[] sources,
        bool confirmation,
        IReadOnlyDictionary<string, PersistedSource> persistedSources,
        CancellationToken token
    ) =>
        confirmation
        || ReadMetadata(connection, ValuationVersionKey) != CurrentValuationVersion
        || NeedsRebuild(sources, persistedSources, token);

    private static DeferredJournal[] ReuseVerifiedHashes(DeferredJournal[] entries, DeferredJournal[] verified)
    {
        if (entries.Length == 0 || verified.Length == 0)
        {
            return entries;
        }
        DeferredJournal[] updated = entries.ToArray();
        for (int index = 0; index < updated.Length; index++)
        {
            DeferredJournal item = updated[index];
            if (item.PrefixHash is not null)
            {
                continue;
            }
            DeferredJournal? match = verified.FirstOrDefault(candidate =>
                candidate.PrefixHash is not null
                && string.Equals(candidate.Name, item.Name, StringComparison.OrdinalIgnoreCase)
                && candidate.HeaderHash == item.HeaderHash
                && candidate.StartOffset == item.StartOffset
                && candidate.Length == item.Length
            );
            if (match is not null)
            {
                updated[index] = item with
                {
                    PrefixHash = match.PrefixHash,
                    FormatVersion = 1,
                    ConfirmationRequired = false,
                };
            }
        }
        return updated;
    }

    private sealed record CancelCleanupState(
        JournalSource[] Sources,
        List<JournalSource> ObservedSources,
        Dictionary<string, Dictionary<string, long>> ProvisionalDiscovery,
        Dictionary<string, Dictionary<string, long>> ConflictingCopies,
        bool ConfirmationObligation
    );

    private sealed record FailureCleanupState(
        Exception Failure,
        List<JournalSource> ValidatedRefreshes,
        bool ConfirmationObligation
    );

    private static void PersistCanceledReplay(
        SqliteConnection connection,
        CancelCleanupState cleanup,
        DeferredJournal[] original,
        DeferredJournal[] attempted,
        DeferredJournal[] captured
    )
    {
        Execute(connection, "ROLLBACK TO recovery_batch;");
        JournalSource[] allSources = cleanup
            .Sources.Concat(cleanup.ObservedSources)
            .Where(source => !cleanup.ConflictingCopies.ContainsKey(source.Name))
            .Distinct()
            .ToArray();
        captured = AppendMissingDeferredJournals(connection, captured, attempted, allSources);
        if (!cleanup.ConfirmationObligation)
        {
            TryCaptureDeferredHashes(
                connection,
                captured,
                allSources,
                attempted,
                allowDiskHashing: false,
                CancellationToken.None
            );
        }
        if (
            cleanup.ConfirmationObligation
            || attempted.Any(item => item.ConfirmationRequired)
            || captured.Any(item => item.ConfirmationRequired)
        )
        {
            SetMetadata(connection, RecoveryConfirmationKey, "1");
        }
        RetainDeferredJournals(connection, original, attempted, captured);
        DiscoveryRequirement[] discoveryRequirements = CollectCanceledDiscoveryRequirements(
            connection,
            cleanup,
            original,
            attempted,
            captured
        );
        RetainDiscoveryRequirements(connection, discoveryRequirements);
        Execute(connection, CommitSql);
    }

    private static DiscoveryRequirement[] CollectCanceledDiscoveryRequirements(
        SqliteConnection connection,
        CancelCleanupState cleanup,
        DeferredJournal[] original,
        DeferredJournal[] attempted,
        DeferredJournal[] captured
    )
    {
        var requirements = new List<DiscoveryRequirement>();
        foreach (KeyValuePair<string, Dictionary<string, long>> pair in cleanup.ConflictingCopies)
        {
            requirements.Add(new DiscoveryRequirement(pair.Key, pair.Value.Values.Min()));
        }
        if (cleanup.ProvisionalDiscovery.Count == 0)
        {
            return requirements.ToArray();
        }
        DeferredJournal[] retainedEntries = original.Concat(attempted).Concat(captured).ToArray();
        foreach (
            (string Name, long Length) provisional in cleanup
                .ProvisionalDiscovery.Where(pair =>
                    !cleanup.ConflictingCopies.ContainsKey(pair.Key) && pair.Value.Count > 0
                )
                .Select(pair => (Name: pair.Key, Length: pair.Value.Values.Max()))
                .Where(item =>
                    item.Length > ReadCommittedOffset(connection, item.Name)
                    && !HasDurableCompleteBoundary(retainedEntries, item.Name, item.Length)
                )
        )
        {
            requirements.Add(new DiscoveryRequirement(provisional.Name, provisional.Length));
        }
        return requirements.ToArray();
    }

    private static long ReadCommittedOffset(SqliteConnection connection, string name)
    {
        using SqliteCommand command = Command(
            connection,
            "SELECT next_offset FROM sources WHERE name=@name;",
            (NameParameter, name)
        );
        return command.ExecuteScalar() is long storedOffset ? storedOffset : 0;
    }

    private static bool HasDurableCompleteBoundary(
        DeferredJournal[] retainedEntries,
        string name,
        long completeLength
    ) =>
        retainedEntries.Any(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)
            && (item.FormatVersion > 0 || item.PrefixHash is not null)
            && item.Length >= completeLength
        );

    private static void PersistFailedReplay(
        SqliteConnection connection,
        FailureCleanupState cleanup,
        JournalSource[] sources,
        DeferredJournal[] original,
        DeferredJournal[] attempted,
        DeferredJournal[] captured
    )
    {
        Execute(connection, "ROLLBACK TO recovery_batch;");
        if (cleanup.ValidatedRefreshes.Count > 0)
        {
            JournalSource[] refreshed = cleanup.ValidatedRefreshes.Distinct().ToArray();
            sources = sources.Concat(refreshed).Distinct().ToArray();
            captured = AppendMissingDeferredJournals(connection, captured, attempted, refreshed);
        }
        if (!cleanup.ConfirmationObligation)
        {
            TryCaptureDeferredHashes(
                connection,
                captured,
                sources,
                attempted,
                allowDiskHashing: false,
                CancellationToken.None
            );
        }
        RetainDiscoveryFailure(connection, cleanup.Failure);
        if (
            cleanup.ConfirmationObligation
            || attempted.Any(item => item.ConfirmationRequired)
            || captured.Any(item => item.ConfirmationRequired)
        )
        {
            SetMetadata(connection, RecoveryConfirmationKey, "1");
        }
        RetainDeferredJournals(connection, original, attempted, captured);
        Execute(connection, CommitSql);
    }

    private static DeferredJournal[] AppendMissingDeferredJournals(
        SqliteConnection connection,
        DeferredJournal[] captured,
        DeferredJournal[] attempted,
        JournalSource[] extraSources
    )
    {
        if (extraSources.Length == 0)
        {
            return captured;
        }
        DeferredJournal[] verified = attempted.Concat(captured).Where(item => item.PrefixHash is not null).ToArray();
        DeferredJournal[] additions = ReuseVerifiedHashes(
                CreateDeferredJournals(connection, extraSources, rebuild: false),
                verified
            )
            .Where(item => item.PrefixHash is not null || !IsCoveredByVerifiedProof(item, verified))
            .ToArray();
        return additions.Length == 0 ? captured : captured.Concat(additions).Distinct().ToArray();
    }

    private static bool IsCoveredByVerifiedProof(DeferredJournal item, DeferredJournal[] verified) =>
        verified.Any(proof =>
            string.Equals(proof.Name, item.Name, StringComparison.OrdinalIgnoreCase)
            && proof.HeaderHash == item.HeaderHash
            && proof.StartOffset <= item.StartOffset
            && proof.Length >= item.Length
            && CoversContextObligation(proof, item)
        );

    private sealed record DiscoveryRequirement(string Name, long Length);

    private static JournalSource[] DiscoverSafely(SqliteConnection connection, Func<JournalSource[]> discover)
    {
        try
        {
            return discover();
        }
        catch (JournalSnapshotUnstableException failure)
        {
            RetainDiscoveryFailure(connection, failure);
            throw;
        }
    }

    private static void RetainDiscoveryFailure(SqliteConnection connection, Exception failure)
    {
        if (failure is not JournalSnapshotUnstableException unstable)
        {
            return;
        }
        RetainDiscoveryRequirements(
            connection,
            [new DiscoveryRequirement(unstable.SourceName, unstable.CompleteLength)]
        );
    }

    private static void RetainDiscoveryRequirements(
        SqliteConnection connection,
        IReadOnlyList<DiscoveryRequirement> additions
    )
    {
        if (additions.Count == 0)
        {
            return;
        }
        DiscoveryRequirement[] known = ReadMetadata(connection, PendingDiscoveryKey) is { } json
            ? System.Text.Json.JsonSerializer.Deserialize<DiscoveryRequirement[]>(json, ContextJson) ?? []
            : [];
        DiscoveryRequirement[] required = known
            .Concat(additions)
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.Length).First())
            .ToArray();
        SetMetadata(connection, PendingDiscoveryKey, System.Text.Json.JsonSerializer.Serialize(required));
    }

    private static void ValidatePendingDiscovery(SqliteConnection connection, JournalSource[] sources)
    {
        if (ReadMetadata(connection, PendingDiscoveryKey) is not { } json)
        {
            return;
        }
        DiscoveryRequirement[] required =
            System.Text.Json.JsonSerializer.Deserialize<DiscoveryRequirement[]>(json, ContextJson) ?? [];
        DiscoveryRequirement? missing = required.FirstOrDefault(item =>
            !sources.Any(source =>
                string.Equals(source.Name, item.Name, StringComparison.OrdinalIgnoreCase)
                && source.CompleteLength >= item.Length
            )
        );
        if (missing is not null)
        {
            throw new InvalidDataException("Restore discovery source " + missing.Name + " before resuming history.");
        }
    }

    private void ReplaySources(
        SqliteConnection connection,
        JournalSource[] sources,
        DeferredJournal[] required,
        bool rebuild,
        IProgress<ExplorationHistoryProgress>? progress,
        CancellationToken token
    )
    {
        if (rebuild)
        {
            Rebuild(connection, sources);
        }
        var replayedRanges = new Dictionary<string, (long Start, long End, string Hash)>(
            StringComparer.OrdinalIgnoreCase
        );
        int processed = 0;
        foreach (JournalSource source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (rebuild || !source.IsUnchangedFromCatalog)
            {
                IndexSource(connection, source, ReadSource(connection, source), replayedRanges, token);
            }
            progress?.Report(new ExplorationHistoryProgress(++processed, sources.Length, source.Name));
        }
        token.ThrowIfCancellationRequested();
        VerifyDeferredProgress(connection, required, sources, replayedRanges, token);
        VerifySurveyCheckpoints(
            connection,
            sources
                .Select(source => new SurveySource(
                    source.Name,
                    source.Path,
                    source.Length,
                    SkipIfValid: !rebuild && source.IsUnchangedFromCatalog
                ))
                .ToArray(),
            canReanchor: true,
            token
        );
    }

    private static bool NeedsRebuild(
        JournalSource[] sources,
        IReadOnlyDictionary<string, PersistedSource> persistedSources,
        CancellationToken token
    )
    {
        (string? Time, string? Name) latest = LatestSourceOrder(persistedSources);
        foreach (JournalSource source in sources)
        {
            token.ThrowIfCancellationRequested();
            bool older = IsEarlierSource(source, latest);
            if (!persistedSources.TryGetValue(source.Name, out PersistedSource? known))
            {
                if (older)
                {
                    return true;
                }
                continue;
            }
            if (source.IsUnchangedFromCatalog)
            {
                continue;
            }
            if (SourceChanged(known, source, older, token))
            {
                return true;
            }
        }
        return false;
    }

    private static (string? Time, string? Name) LatestSourceOrder(
        IReadOnlyDictionary<string, PersistedSource> persistedSources
    )
    {
        PersistedSource? latest = persistedSources
            .Values.OrderByDescending(source => source.FirstTimeRaw, StringComparer.Ordinal)
            .ThenByDescending(source => source.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        return latest is null ? (null, null) : (latest.FirstTimeRaw, latest.Name);
    }

    private static (string? Time, string? Name) LatestSourceOrder(SqliteConnection connection)
    {
        using SqliteCommand command = Command(
            connection,
            "SELECT first_time,name FROM sources ORDER BY first_time DESC,name DESC LIMIT 1;"
        );
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return (null, null);
        }
        string? time = reader.IsDBNull(0) ? null : reader.GetString(0);
        return (time, reader.GetString(1));
    }

    private static bool IsEarlierSource(JournalSource source, (string? Time, string? Name) latest)
    {
        int order = string.CompareOrdinal(Timestamp(source.FirstTime), latest.Time);
        return latest.Name is not null
            && (order < 0 || (order == 0 && string.CompareOrdinal(source.Name, latest.Name) < 0));
    }

    private static bool SourceChanged(PersistedSource known, JournalSource source, bool older, CancellationToken token)
    {
        if (
            source.PrefixHash != known.PrefixHash
            || source.Length < known.NextOffset
            || (older && source.Length > known.Length)
            || (source.Length == known.Length && source.ModifiedTicks != known.ModifiedTicks)
        )
        {
            return true;
        }
        if (known.LastOffset >= 0 && known.LastHash.Length > 0 && !source.LastLineVerified)
        {
            JournalLine? original = ReadLines(source.Path, known.LastOffset, token).FirstOrDefault();
            if (original?.Content is not { } text || ContentHash(text) != known.LastHash)
            {
                return true;
            }
        }
        return false;
    }

    private static void ValidateRebuildSources(SqliteConnection connection, JournalSource[] available)
    {
        Dictionary<string, JournalSource> sources = available.ToDictionary(
            source => source.Name,
            StringComparer.OrdinalIgnoreCase
        );
        using SqliteCommand existing = Command(connection, "SELECT name,path,next_offset FROM sources;");
        using SqliteDataReader reader = existing.ExecuteReader();
        while (reader.Read())
        {
            if (!sources.TryGetValue(reader.GetString(0), out JournalSource? source))
            {
                throw new InvalidDataException(
                    "Journal history changed, but some indexed journals are missing. Restore those files and refresh history; the existing catalog has been retained."
                );
            }
            if (
                source.Length < reader.GetInt64(2)
                && !string.Equals(
                    source.Path,
                    reader.GetString(1),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
                )
            )
            {
                throw new InvalidDataException(
                    "Only an incomplete copy of journal "
                        + source.Name
                        + " is available. Restore the complete journal and refresh history; the existing catalog has been retained."
                );
            }
        }
    }

    private static void Rebuild(SqliteConnection connection, JournalSource[] available)
    {
        ValidateRebuildSources(connection, available);
        Execute(
            connection,
            """
            DELETE FROM sale_receipts;
            DELETE FROM value_credits;
            DELETE FROM pending_landings;
            DELETE FROM collection_anchors;
            DELETE FROM observations;
            DELETE FROM bodies;
            DELETE FROM batches;
            DELETE FROM settlements;
            DELETE FROM notable_systems;
            DELETE FROM systems;
            DELETE FROM sources;
            DELETE FROM metadata WHERE key NOT IN ('commander','galaxy');
            """
        );
        EnsureCatalogGeneration(connection);
    }

    private void IndexSource(
        SqliteConnection connection,
        JournalSource source,
        SourceCheckpoint checkpoint,
        Dictionary<string, (long Start, long End, string Hash)> replayedRanges,
        CancellationToken token
    )
    {
        string notableKey = "notable_source:" + checkpoint.Id.ToString(CultureInfo.InvariantCulture);
        if (checkpoint.NextOffset > 0 && ReadMetadata(connection, notableKey) is null)
        {
            BackfillNotables(connection, source, checkpoint.NextOffset, token);
        }
        if (checkpoint.NextOffset == 0)
        {
            checkpoint = checkpoint with { Context = ReadContinuationContext(connection, source) };
        }
        checkpoint.Context.JournalPartNumber = source.FilePart?.Number;
        if (checkpoint.NextOffset < source.Length)
        {
            checkpoint = IndexNewLines(connection, source, checkpoint, replayedRanges, token);
        }
        SaveSource(connection, source, checkpoint);
        SetMetadata(connection, notableKey, "1");
    }

    private SourceCheckpoint IndexNewLines(
        SqliteConnection connection,
        JournalSource source,
        SourceCheckpoint checkpoint,
        Dictionary<string, (long Start, long End, string Hash)> replayedRanges,
        CancellationToken token
    )
    {
        long startOffset = checkpoint.NextOffset;
        using RangeHashCapture? rangeHash =
            source.CompleteLength > startOffset ? new RangeHashCapture(source.CompleteLength) : null;
        bool readAnyLine = false;
        string? lastContent = null;
        string? lastContentHash = null;
        foreach (JournalLine line in ReadLines(source.Path, startOffset, token, source.Length, rangeHash: rangeHash))
        {
            string? lineHash = null;
            if (
                line.Content is { } text
                && JournalEventEnvelope.TryParse(text, out JournalEventEnvelope? entry, out _)
                && entry is not null
                && IsRelevantEvent(entry.EventName)
            )
            {
                lineHash = ContentHash(text);
                ApplyEntry(
                    connection,
                    checkpoint.Context,
                    entry,
                    new OriginalReference(checkpoint.Id, line.Offset, lineHash)
                );
                CaptureCommanderProof(checkpoint.Context, entry, source.Name, line.Offset, lineHash);
            }
            readAnyLine = true;
            lastContent = line.Content;
            lastContentHash = lineHash;
            checkpoint = checkpoint with { NextOffset = line.NextOffset, LastOffset = line.Offset };
        }
        if (readAnyLine)
        {
            string resolvedLastHash = lastContent is not null
                ? lastContentHash ?? ContentHash(lastContent)
                : string.Empty;
            checkpoint = checkpoint with { LastHash = resolvedLastHash };
        }
        if (rangeHash is not null && startOffset + rangeHash.HashedBytes == source.CompleteLength)
        {
            replayedRanges[source.Name] = (startOffset, source.CompleteLength, rangeHash.Complete());
        }
        return checkpoint;
    }

    private static SourceContext ReadContinuationContext(SqliteConnection connection, JournalSource source)
    {
        if (source.FilePart?.PreviousPath is not { } previous || source.IsLive is null)
        {
            return new();
        }
        using SqliteCommand command = Command(
            connection,
            "SELECT context FROM sources WHERE name=@previous COLLATE NOCASE AND first_time<=@time;",
            ("@previous", Path.GetFileName(previous)),
            (TimeParameter, Timestamp(source.FirstTime))
        );
        if (command.ExecuteScalar() is not string json)
        {
            return new();
        }
        SourceContext context = System.Text.Json.JsonSerializer.Deserialize<SourceContext>(json, ContextJson) ?? new();
        return
            context.JournalPartNumber == source.FilePart.Number - 1
            && context.IsLive == source.IsLive
            && !string.IsNullOrWhiteSpace(context.FrontierId)
            ? context
            : new();
    }

    private ExplorationHistorySummary Observe(
        IReadOnlyList<JournalEventEnvelope> events,
        IReadOnlyList<string> directories,
        CancellationToken token
    )
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(directories);
        token.ThrowIfCancellationRequested();
        // Read the appended source rather than trusting that a UI update includes its
        // Fileheader, Commander, Location, or every intervening sale and death record.
        string[] names = events
            .Select(entry => TrySourceIdentity(entry.SourceRecordIdentity, out string name, out _) ? name : null)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (TryFastPathObserve(events, names, out ExplorationHistorySummary? cachedSummary))
        {
            return cachedSummary!;
        }
        if (
            cleanObserveState is { HasSkippedTail: true, LatestSourceName: { } previousLatest }
            && names.Length > 0
            && !names.Contains(previousLatest, StringComparer.OrdinalIgnoreCase)
        )
        {
            names = [previousLatest, .. names];
        }
        return IndexSources(
            options =>
                names
                    .Select(name =>
                        ResolveSourceCopies(
                            directories.Select(directory => Path.Combine(directory, name)),
                            options,
                            token
                        )
                    )
                    .OfType<JournalSource>()
                    .OrderBy(source => source.FirstTime)
                    .ThenBy(source => source.Name, StringComparer.Ordinal)
                    .ToArray(),
            directories,
            null,
            fullBackfill: false,
            token: token
        );
    }

    private bool TryFastPathObserve(
        IReadOnlyList<JournalEventEnvelope> events,
        string[] names,
        out ExplorationHistorySummary? summary
    )
    {
        summary = null;
        if (
            events.Count == 0
            || names.Length != 1
            || cleanObserveState is not { LatestSourceName: { } latestSourceName } cached
            || !string.Equals(names[0], latestSourceName, StringComparison.OrdinalIgnoreCase)
            || events.Any(entry => IsRelevantEvent(entry.EventName))
            || CaptureCatalogFileStamp() != cached.Stamp
        )
        {
            return false;
        }
        if (!cached.HasSkippedTail)
        {
            cleanObserveState = cached with { HasSkippedTail = true };
        }
        summary = cached.Summary;
        return true;
    }

    private static bool TrySourceIdentity(string? identity, out string name, out long offset)
    {
        int separator = identity?.LastIndexOf(':') ?? -1;
        name = separator > 0 ? Path.GetFileName(identity![..separator]) : string.Empty;
        offset = 0;
        return name.Length > 0
            && long.TryParse(identity![(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out offset);
    }
}
