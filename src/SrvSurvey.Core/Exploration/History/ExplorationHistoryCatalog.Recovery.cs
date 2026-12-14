using System.Text.Json;
using Microsoft.Data.Sqlite;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Exploration.History;

public sealed partial class ExplorationHistoryCatalog
{
    /// <summary>Only source identities and the uncommitted complete-record range are retained for deferred replay.</summary>
    private sealed record DeferredJournal(
        string Name,
        long Length,
        string HeaderHash,
        string? PrefixHash,
        long StartOffset = 0,
        int FormatVersion = 0,
        long ModifiedTicks = 0,
        long CreatedTicks = 0,
        long RawLength = 0,
        bool ConfirmationRequired = false,
        long? RecordOffset = null,
        string? RecordHash = null,
        string? CheckpointContext = null
    );

    private static DeferredJournal[] ReadDeferredJournals(SqliteConnection connection)
    {
        string? value = ReadMetadata(connection, ReconciliationPendingKey);
        if (value is null or "1")
        {
            return [];
        }
        try
        {
            DeferredJournal[]? required = JsonSerializer.Deserialize<DeferredJournal[]>(value, ContextJson);
            if (
                required is not { Length: > 0 }
                || required.Any(item =>
                    item is null
                    || string.IsNullOrWhiteSpace(item.Name)
                    || item.StartOffset < 0
                    || item.Length < item.StartOffset
                )
            )
            {
                throw new InvalidDataException(
                    "The deferred journal identities are unavailable. Restore the original journals before recovery."
                );
            }
            return required;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The deferred journal identities are unavailable.", exception);
        }
    }

    private static bool NeedsRecoveryConfirmation(SqliteConnection connection, DeferredJournal[] required) =>
        ReadMetadata(connection, RecoveryConfirmationKey) == "1"
        || ReadMetadata(connection, ReconciliationPendingKey) == "1"
        || required.Any(item => item.ConfirmationRequired || (item.FormatVersion == 0 && item.PrefixHash is null));

    private static void RetainDeferredJournals(SqliteConnection connection, params DeferredJournal[][] batches)
    {
        DeferredJournal[] required = CompactDeferredJournals(
            ReadDeferredJournals(connection).Concat(batches.SelectMany(batch => batch))
        );
        if (required.Any(item => item.ConfirmationRequired))
        {
            SetMetadata(connection, RecoveryConfirmationKey, "1");
        }
        if (required.Length > 0)
        {
            SetMetadata(connection, ReconciliationPendingKey, JsonSerializer.Serialize(required));
        }
    }

    private static DeferredJournal[] CompactDeferredJournals(IEnumerable<DeferredJournal> requirements)
    {
        var retained = new List<DeferredJournal>();
        foreach (
            IGrouping<string, DeferredJournal> group in requirements
                .Distinct()
                .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
        )
        {
            DeferredJournal[] known = group
                .Where(item => item.PrefixHash is not null)
                .Select(item =>
                    item with
                    {
                        ModifiedTicks = 0,
                        CreatedTicks = 0,
                        RawLength = 0,
                        ConfirmationRequired = false,
                    }
                )
                .Distinct()
                .ToArray();
            retained.AddRange(
                known.Where(item =>
                    !known.Any(other =>
                        other != item
                        && other.HeaderHash == item.HeaderHash
                        && other.StartOffset <= item.StartOffset
                        && other.Length >= item.Length
                        && (
                            other.StartOffset < item.StartOffset
                            || other.Length > item.Length
                            || (
                                other.PrefixHash == item.PrefixHash
                                && other.CheckpointContext is not null
                                && item.CheckpointContext is null
                            )
                        )
                        && CoversContextObligation(other, item)
                    )
                )
            );
            DeferredJournal[] unknown = group.Where(item => item.PrefixHash is null).ToArray();
            foreach (IGrouping<bool, DeferredJournal> format in unknown.GroupBy(item => item.FormatVersion == 0))
            {
                RetainUnknownEnvelope(retained, format.ToArray(), known);
            }
        }
        return retained.ToArray();
    }

    private static void RetainUnknownEnvelope(
        List<DeferredJournal> retained,
        DeferredJournal[] unknown,
        DeferredJournal[] known
    )
    {
        if (unknown.Length > 0)
        {
            DeferredJournal first = unknown[0];
            bool changed = unknown.Any(item =>
                item.ConfirmationRequired
                || item.HeaderHash != first.HeaderHash
                || item.ModifiedTicks != first.ModifiedTicks
                || item.CreatedTicks != first.CreatedTicks
                || item.RawLength != first.RawLength
            );
            // Unknown history is an obligation, even when a later known range happens to contain it.
            DeferredJournal envelope = first with
            {
                StartOffset = unknown.Min(item => item.StartOffset),
                Length = unknown.Max(item => item.Length),
                ConfirmationRequired = changed,
            };
            bool covered = known.Any(item =>
                item.HeaderHash == envelope.HeaderHash
                && item.StartOffset <= envelope.StartOffset
                && item.Length >= envelope.Length
            );
            if (changed || !covered)
            {
                retained.Add(envelope);
                retained.AddRange(unknown.Where(item => item.RecordHash is not null && item != first));
            }
        }
    }

    private static DeferredJournal[] CreateDeferredJournals(
        SqliteConnection connection,
        JournalSource[] sources,
        bool rebuild,
        IReadOnlyDictionary<string, PersistedSource>? persistedSources = null
    )
    {
        var required = new List<DeferredJournal>();
        foreach (JournalSource source in sources)
        {
            long start = 0;
            string? context = null;
            if (!rebuild)
            {
                (start, context) = ReadPersistedDeferredStart(connection, source.Name, persistedSources);
            }
            if (source.CompleteLength > start)
            {
                required.Add(
                    new(
                        source.Name,
                        source.CompleteLength,
                        source.PrefixHash,
                        null,
                        start,
                        1,
                        source.ModifiedTicks,
                        source.CreatedTicks,
                        source.Length,
                        CheckpointContext: context
                    )
                );
            }
        }
        return required.ToArray();
    }

    private static (long StartOffset, string? Context) ReadPersistedDeferredStart(
        SqliteConnection connection,
        string sourceName,
        IReadOnlyDictionary<string, PersistedSource>? persistedSources
    )
    {
        if (persistedSources is not null)
        {
            return persistedSources.TryGetValue(sourceName, out PersistedSource? stored)
                ? (stored.NextOffset, stored.ContextJsonText)
                : (0, null);
        }
        using SqliteCommand command = Command(
            connection,
            "SELECT next_offset,context FROM sources WHERE name=@name;",
            (NameParameter, sourceName)
        );
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetString(1)) : (0, null);
    }

    private static void PrepareDeferredJournals(
        DeferredJournal[] required,
        JournalSource[] sources,
        CancellationToken token,
        bool confirmed = false,
        IProgress<ExplorationHistoryProgress>? progress = null,
        SqliteConnection? contextConnection = null,
        bool reconstructContext = false
    )
    {
        Dictionary<string, JournalSource> available = sources.ToDictionary(
            source => source.Name,
            StringComparer.OrdinalIgnoreCase
        );
        for (int index = 0; index < required.Length; index++)
        {
            DeferredJournal item = required[index];
            if (
                item.PrefixHash is null
                && !confirmed
                && available.TryGetValue(item.Name, out JournalSource? source)
                && (
                    item.ModifiedTicks != source.ModifiedTicks
                    || item.CreatedTicks != source.CreatedTicks
                    || item.RawLength != source.Length
                )
            )
            {
                required[index] = item with { ConfirmationRequired = true };
                throw new InvalidDataException(
                    "An unreadable journal changed before its records could be verified. Restore all original journals and confirm recovery."
                );
            }
            required[index] = VerifyDeferredJournal(item, available, confirmed, token);
            if (contextConnection is not null)
            {
                ValidateCommittedContext(contextConnection, required[index], available, reconstructContext, token);
            }
            progress?.Report(new ExplorationHistoryProgress(index + 1, required.Length, item.Name, IsPreparing: true));
        }
    }

    private static DeferredJournal VerifyDeferredJournal(
        DeferredJournal required,
        Dictionary<string, JournalSource> available,
        bool confirmed,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        if (!available.TryGetValue(required.Name, out JournalSource? source))
        {
            throw new InvalidDataException(
                "Restore deferred journal "
                    + required.Name
                    + " before resuming history; the existing catalog has been retained."
            );
        }
        VerifyLegacyRecord(required, source, token);
        required = NormalizeConfirmedLegacy(required, source, confirmed, token);
        if (source.PrefixHash != required.HeaderHash)
        {
            throw new InvalidDataException(
                "The deferred header changed in "
                    + required.Name
                    + "; restore the original journal before resuming history."
            );
        }
        long length = required.Length;
        if (source.CompleteLength < length)
        {
            throw new InvalidDataException(
                "Complete records from "
                    + required.Name
                    + " are missing; restore the captured journal before resuming history."
            );
        }
        string? trustedHash = required.PrefixHash ?? MatchingBaselineHash(required, source);
        string hash;
        if (required.PrefixHash is null && trustedHash is not null && SameSourceVersion(source))
        {
            hash = trustedHash;
        }
        else
        {
            hash = HashJournalRange(source.Path, required.StartOffset, length, token);
            if (trustedHash is not null && hash != trustedHash)
            {
                throw new InvalidDataException(
                    "Captured journal records changed in " + required.Name + "; restore them before resuming history."
                );
            }
            if (
                !SameSourceVersion(source)
                && (
                    trustedHash is null
                    || !IsStableAppendOnlyGrowth(
                        source,
                        required.StartOffset,
                        length,
                        required.HeaderHash,
                        trustedHash,
                        token
                    )
                )
            )
            {
                throw new IOException(
                    "Journal "
                        + required.Name
                        + " changed during recovery verification. History will retry when the file is stable."
                );
            }
        }
        return required with
        {
            Name = source.Name,
            Length = length,
            PrefixHash = hash,
            FormatVersion = 1,
            ConfirmationRequired = false,
        };
    }

    private static bool CoversContextObligation(DeferredJournal replacement, DeferredJournal existing) =>
        existing.StartOffset == 0
        || existing.CheckpointContext is null
        || replacement.StartOffset == 0
        || (
            replacement.StartOffset == existing.StartOffset
            && replacement.CheckpointContext == existing.CheckpointContext
        );

    private sealed record RebuildRefreshState(
        DeferredJournal[] Required,
        IReadOnlyDictionary<string, PersistedSource> PersistedSources,
        bool ExpectRebuild,
        Action<JournalSource> OnObserved,
        Action<JournalSource> OnValidatedRefresh,
        IProgress<ExplorationHistoryProgress>? Progress
    );

    private static (JournalSource[] Sources, DeferredJournal[] Captured) RefreshUnexpectedRebuildSources(
        SqliteConnection connection,
        JournalSource[] sources,
        DeferredJournal[] captured,
        RebuildRefreshState state,
        CancellationToken token
    )
    {
        JournalSource[]? updatedSources = null;
        DeferredJournal[]? updatedCaptured = null;
        var refreshOptions = new DiscoveryOptions(
            state.PersistedSources,
            IncludeFullBaseline: true,
            AllowUnchangedFastPath: false,
            Progress: state.Progress
        );
        for (int index = 0; index < sources.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            JournalSource source = sources[index];
            if (
                source.FullBaseline is not null
                || SameSourceVersion(source)
                || !CanRefreshGrownSource(source, state.PersistedSources, token)
            )
            {
                continue;
            }
            state.PersistedSources.TryGetValue(source.Name, out PersistedSource? persisted);
            JournalSource? validatedRefresh = null;
            JournalSource[] currentSources = updatedSources ?? sources;
            Action<JournalSource> recordRefreshObservation = observed =>
            {
                if (observed.Baseline is null && observed.FullBaseline is null)
                {
                    state.OnObserved(observed);
                }
                else if (ValidateRefreshedSource(connection, source, observed, currentSources, state, token))
                {
                    validatedRefresh = observed;
                    state.OnObserved(observed);
                    state.OnValidatedRefresh(observed);
                }
            };
            JournalSource refreshed = ReadJournalSource(
                source.Path,
                refreshOptions,
                recordRefreshObservation,
                persisted,
                token
            );
            if (!ReferenceEquals(validatedRefresh, refreshed))
            {
                continue;
            }
            updatedSources ??= sources.ToArray();
            updatedSources[index] = refreshed;
            if (source.Baseline is { } verifiedBaseline)
            {
                updatedCaptured ??= captured.ToArray();
                PromoteVerifiedCapturedBaseline(updatedCaptured, source, verifiedBaseline);
            }
        }
        return (updatedSources ?? sources, updatedCaptured ?? captured);
    }

    private static bool ValidateRefreshedSource(
        SqliteConnection connection,
        JournalSource source,
        JournalSource refreshed,
        JournalSource[] currentSources,
        RebuildRefreshState state,
        CancellationToken token
    )
    {
        if (
            refreshed.CompleteLength < source.CompleteLength
            || refreshed.PrefixHash != source.PrefixHash
            || (
                source.Baseline is { } priorBaseline
                && HashJournalRange(refreshed.Path, priorBaseline.StartOffset, source.CompleteLength, token)
                    != priorBaseline.Hash
            )
        )
        {
            return false;
        }
        Dictionary<string, JournalSource> available = currentSources.ToDictionary(
            item => item.Name,
            StringComparer.OrdinalIgnoreCase
        );
        available[refreshed.Name] = refreshed;
        if (!ValidateRefreshedRequirements(connection, refreshed, state.Required, available, token))
        {
            return false;
        }
        ValidateRefreshedCommittedContext(connection, refreshed, state.PersistedSources, available, token);
        SourceBaseline? fullProof =
            refreshed.FullBaseline ?? (refreshed.Baseline is { StartOffset: 0 } full ? full : null);
        return fullProof is not null
            && HashJournalRange(refreshed.Path, 0, refreshed.CompleteLength, token) == fullProof.Hash;
    }

    private static bool ValidateRefreshedRequirements(
        SqliteConnection connection,
        JournalSource refreshed,
        DeferredJournal[] required,
        Dictionary<string, JournalSource> available,
        CancellationToken token
    )
    {
        foreach (
            DeferredJournal entry in required.Where(item =>
                string.Equals(item.Name, refreshed.Name, StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            if (
                entry.PrefixHash is null
                || refreshed.PrefixHash != entry.HeaderHash
                || refreshed.CompleteLength < entry.Length
                || HashJournalRange(refreshed.Path, entry.StartOffset, entry.Length, token) != entry.PrefixHash
            )
            {
                return false;
            }
            ValidateCommittedContext(connection, entry, available, reconstruct: true, token);
        }
        return true;
    }

    private static void ValidateRefreshedCommittedContext(
        SqliteConnection connection,
        JournalSource refreshed,
        IReadOnlyDictionary<string, PersistedSource> persistedSources,
        Dictionary<string, JournalSource> available,
        CancellationToken token
    )
    {
        if (!persistedSources.TryGetValue(refreshed.Name, out PersistedSource? persisted) || persisted.NextOffset <= 0)
        {
            return;
        }
        ValidateCommittedContext(
            connection,
            new DeferredJournal(
                refreshed.Name,
                refreshed.CompleteLength,
                refreshed.PrefixHash,
                null,
                persisted.NextOffset,
                1,
                CheckpointContext: persisted.ContextJsonText
            ),
            available,
            reconstruct: true,
            token
        );
    }

    private static bool CanRefreshGrownSource(
        JournalSource source,
        IReadOnlyDictionary<string, PersistedSource> persistedSources,
        CancellationToken token
    )
    {
        if (source.Baseline is { } baseline)
        {
            return IsStableAppendOnlyGrowth(
                source,
                baseline.StartOffset,
                source.CompleteLength,
                source.PrefixHash,
                baseline.Hash,
                token
            );
        }
        if (
            !persistedSources.TryGetValue(source.Name, out PersistedSource? persisted)
            || source.CompleteLength > persisted.NextOffset
        )
        {
            return false;
        }
        var current = new FileInfo(source.Path);
        if (
            !current.Exists
            || current.Length <= source.Length
            || (OperatingSystem.IsWindows() && current.CreationTimeUtc.Ticks != source.CreatedTicks)
        )
        {
            return false;
        }
        JournalLine? header = ReadLines(source.Path, 0, token, source.Length).FirstOrDefault();
        if (ContentHash(header?.Content ?? string.Empty) != source.PrefixHash)
        {
            return false;
        }
        if (persisted.LastOffset < 0 || persisted.LastHash.Length == 0)
        {
            return true;
        }
        JournalLine? lastLine = ReadLines(source.Path, persisted.LastOffset, token).FirstOrDefault();
        return lastLine?.Content is { } content && ContentHash(content) == persisted.LastHash;
    }

    private static void PromoteVerifiedCapturedBaseline(
        DeferredJournal[] captured,
        JournalSource source,
        SourceBaseline verifiedBaseline
    )
    {
        for (int index = 0; index < captured.Length; index++)
        {
            DeferredJournal item = captured[index];
            if (
                item.PrefixHash is null
                && string.Equals(item.Name, source.Name, StringComparison.OrdinalIgnoreCase)
                && item.StartOffset == verifiedBaseline.StartOffset
                && item.Length == source.CompleteLength
                && item.HeaderHash == source.PrefixHash
                && item.ModifiedTicks == source.ModifiedTicks
                && item.CreatedTicks == source.CreatedTicks
                && item.RawLength == source.Length
            )
            {
                captured[index] = item with
                {
                    PrefixHash = verifiedBaseline.Hash,
                    FormatVersion = 1,
                    ConfirmationRequired = false,
                };
            }
        }
    }

    private static JournalSource[] EnsureSourceBaselines(
        JournalSource[] sources,
        DeferredJournal[] captured,
        CancellationToken token
    )
    {
        if (sources.Length == 0 || captured.Length == 0)
        {
            return sources;
        }
        Dictionary<string, int> indexByName = [];
        for (int index = 0; index < sources.Length; index++)
        {
            indexByName[sources[index].Name] = index;
        }
        JournalSource[]? updated = null;
        foreach (DeferredJournal item in captured)
        {
            token.ThrowIfCancellationRequested();
            if (item.PrefixHash is not null || !indexByName.TryGetValue(item.Name, out int sourceIndex))
            {
                continue;
            }
            JournalSource source = (updated ?? sources)[sourceIndex];
            if (
                MatchingBaselineHash(item, source) is not null
                || item.StartOffset != 0
                || source.CompleteLength != item.Length
                || source.PrefixHash != item.HeaderHash
                || item.ModifiedTicks != source.ModifiedTicks
                || item.CreatedTicks != source.CreatedTicks
                || item.RawLength != source.Length
            )
            {
                continue;
            }
            if (TryHashFullBaseline(source, item.Length, token) is { } hash)
            {
                updated ??= sources.ToArray();
                updated[sourceIndex] = source with { FullBaseline = new(0, hash) };
            }
        }
        return updated ?? sources;
    }

    private static string? TryHashFullBaseline(JournalSource source, long length, CancellationToken token)
    {
        try
        {
            string hash = HashJournalRange(source.Path, 0, length, token);
            return SameSourceVersion(source) ? hash : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? MatchingBaselineHash(DeferredJournal required, JournalSource source)
    {
        if (
            source.CompleteLength != required.Length
            || source.PrefixHash != required.HeaderHash
            || required.ModifiedTicks != source.ModifiedTicks
            || required.CreatedTicks != source.CreatedTicks
            || required.RawLength != source.Length
        )
        {
            return null;
        }
        if (source.Baseline is { } baseline && baseline.StartOffset == required.StartOffset)
        {
            return baseline.Hash;
        }
        return source.FullBaseline is { } full && full.StartOffset == required.StartOffset ? full.Hash : null;
    }

    private static void TryCaptureDeferredHashes(
        SqliteConnection connection,
        DeferredJournal[] entries,
        JournalSource[] sources,
        DeferredJournal[] existing,
        bool allowDiskHashing,
        CancellationToken token
    )
    {
        if (entries.Length == 0 || sources.Length == 0)
        {
            return;
        }
        var existingByName = existing
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var sourcesByName = sources
            .GroupBy(source => source.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var available = sourcesByName.ToDictionary(
            pair => pair.Key,
            pair => BestSourceObservation(pair.Value),
            StringComparer.OrdinalIgnoreCase
        );
        for (int index = 0; index < entries.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            DeferredJournal item = entries[index];
            if (
                ResolveDeferredCaptureCandidate(connection, item, sourcesByName, available, existingByName, token)
                    is not { } candidate
                || TryCaptureStableHash(candidate.Source, item, allowDiskHashing, token) is not { } hash
            )
            {
                continue;
            }
            string? retainedContext = RetainedCheckpointContext(item, candidate.PriorEntries);
            entries[index] = item with
            {
                PrefixHash = hash,
                FormatVersion = 1,
                ConfirmationRequired = false,
                CheckpointContext = retainedContext,
            };
        }
    }

    private static JournalSource BestSourceObservation(JournalSource[] candidates) =>
        candidates
            .OrderByDescending(candidate => candidate.CompleteLength)
            .ThenByDescending(candidate => candidate.FullBaseline is not null)
            .ThenByDescending(candidate => candidate.Baseline is not null)
            .First();

    private static string? RetainedCheckpointContext(DeferredJournal item, DeferredJournal[]? priorEntries)
    {
        if (item.CheckpointContext is not null || item.StartOffset == 0 || priorEntries is null)
        {
            return item.CheckpointContext;
        }
        return priorEntries
            .FirstOrDefault(entry => entry.StartOffset == item.StartOffset && entry.CheckpointContext is not null)
            ?.CheckpointContext;
    }

    private static (JournalSource Source, DeferredJournal[]? PriorEntries)? ResolveDeferredCaptureCandidate(
        SqliteConnection connection,
        DeferredJournal item,
        Dictionary<string, JournalSource[]> sourcesByName,
        Dictionary<string, JournalSource> available,
        Dictionary<string, DeferredJournal[]> existingByName,
        CancellationToken token
    )
    {
        if (
            item.PrefixHash is not null
            || item.ConfirmationRequired
            || !sourcesByName.TryGetValue(item.Name, out JournalSource[]? candidates)
        )
        {
            return null;
        }
        JournalSource? source = candidates
            .Where(candidate =>
                item.ModifiedTicks == candidate.ModifiedTicks
                && item.CreatedTicks == candidate.CreatedTicks
                && item.RawLength == candidate.Length
                && candidate.PrefixHash == item.HeaderHash
                && candidate.CompleteLength >= item.Length
            )
            .OrderByDescending(candidate => MatchingBaselineHash(item, candidate) is not null)
            .FirstOrDefault();
        if (source is null)
        {
            return null;
        }
        Dictionary<string, JournalSource> contextAvailable = ReferenceEquals(available[source.Name], source)
            ? available
            : new Dictionary<string, JournalSource>(available, StringComparer.OrdinalIgnoreCase)
            {
                [source.Name] = source,
            };
        if (
            existingByName.TryGetValue(item.Name, out DeferredJournal[]? priorEntries)
            && !ExistingProofsMatchSource(connection, item, priorEntries, source, contextAvailable, token)
        )
        {
            return null;
        }
        return (source, priorEntries);
    }

    private static bool ExistingProofsMatchSource(
        SqliteConnection connection,
        DeferredJournal candidate,
        DeferredJournal[] existingEntries,
        JournalSource source,
        Dictionary<string, JournalSource> available,
        CancellationToken token
    )
    {
        foreach (DeferredJournal entry in existingEntries)
        {
            if (
                entry.PrefixHash is null
                || entry.ConfirmationRequired
                || entry.FormatVersion == 0
                || source.PrefixHash != entry.HeaderHash
                || source.CompleteLength < entry.Length
            )
            {
                return false;
            }
            try
            {
                if (HashJournalRange(source.Path, entry.StartOffset, entry.Length, token) != entry.PrefixHash)
                {
                    return false;
                }
                ValidateCommittedContext(connection, entry, available, reconstruct: true, token);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return false;
            }
        }
        if (SameSourceVersion(source))
        {
            return true;
        }
        return MatchingBaselineHash(candidate, source) is { } baseline
            && IsStableAppendOnlyGrowth(
                source,
                candidate.StartOffset,
                candidate.Length,
                candidate.HeaderHash,
                baseline,
                token
            );
    }

    private static string? TryCaptureStableHash(
        JournalSource source,
        DeferredJournal item,
        bool allowDiskHashing,
        CancellationToken token
    )
    {
        try
        {
            if (MatchingBaselineHash(item, source) is { } baseline)
            {
                if (SameSourceVersion(source))
                {
                    return baseline;
                }
                return IsStableAppendOnlyGrowth(source, item.StartOffset, item.Length, item.HeaderHash, baseline, token)
                    ? baseline
                    : null;
            }
            if (!allowDiskHashing)
            {
                return null;
            }
            string hash = HashJournalRange(source.Path, item.StartOffset, item.Length, token);
            return SameSourceVersion(source) ? hash : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsStableAppendOnlyGrowth(
        JournalSource source,
        long startOffset,
        long length,
        string expectedHeaderHash,
        string expectedHash,
        CancellationToken token
    )
    {
        var current = new FileInfo(source.Path);
        if (
            !current.Exists
            || current.Length <= source.Length
            || (OperatingSystem.IsWindows() && current.CreationTimeUtc.Ticks != source.CreatedTicks)
        )
        {
            return false;
        }
        JournalLine? header = ReadLines(source.Path, 0, token, source.Length).FirstOrDefault();
        return ContentHash(header?.Content ?? string.Empty) == expectedHeaderHash
            && HashJournalRange(source.Path, startOffset, length, token) == expectedHash;
    }

    private static void VerifyLegacyRecord(DeferredJournal required, JournalSource source, CancellationToken token)
    {
        if (required.RecordOffset is not { } offset || required.RecordHash is not { } expected)
        {
            return;
        }
        JournalLine? record = ReadLines(source.Path, offset, token, source.Length).FirstOrDefault();
        if (
            required.PrefixHash is not null
            && required.StartOffset <= offset
            && record is { } captured
            && captured.NextOffset <= required.Length
        )
        {
            return;
        }
        if (record?.Content is not { } content || ContentHash(content) != expected)
        {
            throw new InvalidDataException(
                "A verified legacy record changed in "
                    + required.Name
                    + "; restore the original journal before recovery."
            );
        }
    }

    private static DeferredJournal NormalizeConfirmedLegacy(
        DeferredJournal required,
        JournalSource source,
        bool confirmed,
        CancellationToken token
    )
    {
        if (!confirmed || required.FormatVersion != 0 || required.PrefixHash is not null)
        {
            return required;
        }
        long length = ReadLines(source.Path, 0, token, Math.Min(required.Length, source.Length))
            .Select(line => line.NextOffset)
            .LastOrDefault();
        return required with
        {
            Length = length,
            HeaderHash = required.HeaderHash == ContentHash(string.Empty) ? source.PrefixHash : required.HeaderHash,
        };
    }

    private static string HashJournalRange(string path, long start, long end, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return HashStreamRange(stream, start, end, token);
    }

    private static void CaptureCommanderProof(
        SourceContext context,
        JournalEventEnvelope entry,
        string source,
        long offset,
        string hash
    )
    {
        if (entry.EventName is "Commander" or "LoadGame" && Text(entry.Payload, "FID") is not null)
        {
            context.CommanderRecord = new(source, offset, hash);
        }
    }

    private static void ValidateCommittedContext(
        SqliteConnection connection,
        DeferredJournal required,
        Dictionary<string, JournalSource> available,
        bool reconstruct,
        CancellationToken token
    )
    {
        if (required.StartOffset == 0 || required.CheckpointContext is null)
        {
            return;
        }
        SourceContext expected =
            JsonSerializer.Deserialize<SourceContext>(required.CheckpointContext, ContextJson) ?? new();
        VerifyCommanderProof(connection, expected.CommanderRecord, required.Name, available, token);
        if (!reconstruct || !available.TryGetValue(required.Name, out JournalSource? source))
        {
            return;
        }
        SourceContext actual = ReadContinuationContext(connection, source);
        actual.JournalPartNumber = source.FilePart?.Number;
        foreach (
            JournalLine line in ReadLines(source.Path, 0, token, required.StartOffset, requireCapturedLength: true)
        )
        {
            if (
                line.Content is { } text
                && JournalEventEnvelope.TryParse(text, out JournalEventEnvelope? entry, out _)
                && entry is not null
            )
            {
                ApplyContext(actual, entry);
                CaptureCommanderProof(actual, entry, source.Name, line.Offset, ContentHash(text));
            }
        }
        if (expected.CommanderRecord is null)
        {
            // Older checkpoints did not persist this proof; only their existing semantic fields are evidence.
            actual.CommanderRecord = null;
        }
        if (JsonSerializer.Serialize(actual) != JsonSerializer.Serialize(expected))
        {
            throw new InvalidDataException(
                "The committed context changed in " + required.Name + "; restore the original journal before recovery."
            );
        }
    }

    private static void VerifyCommanderProof(
        SqliteConnection connection,
        CommanderProof? proof,
        string requiredName,
        Dictionary<string, JournalSource> available,
        CancellationToken token
    )
    {
        if (proof is null)
        {
            return;
        }
        using SqliteCommand command = Command(
            connection,
            "SELECT path FROM sources WHERE name=@name;",
            (NameParameter, proof.Name)
        );
        string? path = available.TryGetValue(proof.Name, out JournalSource? source)
            ? source.Path
            : command.ExecuteScalar() as string;
        // A retained parent context can remain usable while its archived source is absent.
        if (path is null || !File.Exists(path))
        {
            if (string.Equals(proof.Name, requiredName, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(
                    "The committed commander source is unavailable. Restore the journal before recovery."
                );
            }
            return;
        }
        JournalLine? record = ReadLines(path, proof.Offset, token).FirstOrDefault();
        if (record?.Content is not { } text || ContentHash(text) != proof.Hash)
        {
            throw new InvalidDataException(
                "The committed commander changed in " + proof.Name + "; restore the original journal before recovery."
            );
        }
    }

    private static void VerifyDeferredProgress(
        SqliteConnection connection,
        DeferredJournal[] required,
        JournalSource[] sources,
        IReadOnlyDictionary<string, (long Start, long End, string Hash)>? replayedRanges,
        CancellationToken token
    )
    {
        Dictionary<string, JournalSource> available = sources.ToDictionary(
            source => source.Name,
            StringComparer.OrdinalIgnoreCase
        );
        foreach (DeferredJournal source in required)
        {
            ValidateCommittedContext(connection, source, available, reconstruct: false, token);
            using SqliteCommand command = Command(
                connection,
                "SELECT next_offset FROM sources WHERE name=@name;",
                (NameParameter, source.Name)
            );
            if (command.ExecuteScalar() is not long offset || offset < source.Length)
            {
                throw new InvalidDataException(
                    "Complete records from " + source.Name + " have not replayed; history recovery remains pending."
                );
            }
            if (
                !available.TryGetValue(source.Name, out JournalSource? current)
                || source.PrefixHash is null
                || !MatchesDeferredProgressHash(source, current, replayedRanges, token)
            )
            {
                throw new InvalidDataException(
                    "Deferred records in "
                        + source.Name
                        + " changed during replay; the existing catalog has been retained."
                );
            }
        }
    }

    private static bool MatchesDeferredProgressHash(
        DeferredJournal source,
        JournalSource current,
        IReadOnlyDictionary<string, (long Start, long End, string Hash)>? replayedRanges,
        CancellationToken token
    )
    {
        if (
            replayedRanges is not null
            && replayedRanges.TryGetValue(source.Name, out (long Start, long End, string Hash) replayed)
            && replayed.Start == source.StartOffset
            && replayed.End == source.Length
            && SameSourceVersion(current)
        )
        {
            return replayed.Hash == source.PrefixHash;
        }
        return HashJournalRange(current.Path, source.StartOffset, source.Length, token) == source.PrefixHash;
    }
}
