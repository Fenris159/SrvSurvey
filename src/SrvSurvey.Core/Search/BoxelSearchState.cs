using System.Runtime.CompilerServices;
using System.Text.Json;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Search;

public sealed class BoxelSearchState
{
    private readonly Dictionary<string, int> progress = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> progressIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoxelSystemState> systems = new(StringComparer.Ordinal);
    private readonly HashSet<string> completed = new(StringComparer.Ordinal);
    private readonly HashSet<string> retainedCompleted = new(StringComparer.Ordinal);
    private readonly HashSet<string> completedSystems = new(StringComparer.Ordinal);
    private readonly HashSet<string> emptySystems = new(StringComparer.Ordinal);
    private readonly HashSet<string> deferredSystems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> deferredSystemNumbers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoxelDeferredRangeSnapshot> deferredRanges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> completedSystemCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoxelTargetSnapshot> savedTargets = new(StringComparer.Ordinal);
    private int? retainedSystemLimit;
    private int projectionVersion = -1;
    private IReadOnlyList<BoxelSystemState> systemProjection = [];
    private IReadOnlyList<BoxelAddress> boxelProjection = [];
    private IReadOnlySet<string> emptyBoxelProjection = new HashSet<string>(StringComparer.Ordinal);

    public BoxelSearchState(BoxelSearchSnapshot? seed = null)
    {
        Reset(seed);
    }

    public bool IsActive { get; private set; }

    public BoxelAddress? TopBoxel { get; private set; }

    public DateTimeOffset StartedOn { get; private set; }

    public BoxelAddress? Current { get; private set; }

    public string? NextSystem { get; private set; }

    public int CurrentCount { get; private set; }

    public bool? PredictionComplete { get; private set; }

    private bool IsSectorSearch => TopBoxel?.MassCode == BoxelAddress.MaximumMassCode;

    public bool AutoCopy { get; private set; }

    public bool SortDescending { get; private set; }

    public bool Collapsed { get; private set; }

    public bool SkipAlreadyVisited { get; private set; }

    public bool SkipKnownToSpansh { get; private set; }

    public BoxelCompletionMode CompletionMode { get; private set; }

    public string? SavedSearchFileName { get; private set; }

    public char LowMassCode { get; private set; }

    public bool CurrentIsEmpty { get; private set; }

    public int Version { get; private set; }

    public int CurrentMinimumSystemNumber => systems.Count == 0 ? -1 : systems.Values.Min(system => system.Boxel.N2);

    public int CurrentMaximumSystemNumber => systems.Count == 0 ? 0 : systems.Values.Max(system => system.Boxel.N2);

    public int CompletedSystemCount => CountHandledSystems(Current?.Prefix);

    public int TotalKnownSystemCount => progress.Values.Where(count => count > 0).Sum();

    public int TotalCompletedSystemCount
    {
        get
        {
            int completedByPrefix = completed.Sum(prefix => Math.Max(0, progress.GetValueOrDefault(prefix)));
            int partial = completedSystemCounts
                .Where(entry => !completed.Contains(entry.Key))
                .Sum(entry => entry.Value);
            int empty = emptySystems.Count(systemName =>
                BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
                && boxel is not null
                && !completed.Contains(boxel.Prefix)
                && !completedSystems.Contains(systemName)
            );
            return completedByPrefix + partial + empty;
        }
    }

    public int CompletedBoxelCount => completed.Count;

    public int TotalBoxelCount => IsSectorSearch ? BoxelAddress.GetTotalChildCount('h' - LowMassCode) : progress.Count;

    public BoxelProgress GetProgress(BoxelAddress boxel)
    {
        ArgumentNullException.ThrowIfNull(boxel);
        if (!progress.TryGetValue(boxel.Prefix, out int expectedSystemCount))
        {
            return BoxelProgress.Unknown;
        }

        bool isEmpty = expectedSystemCount < 0;
        int normalizedExpectedCount = Math.Max(0, expectedSystemCount);
        int completedSystemCount = completed.Contains(boxel.Prefix)
            ? normalizedExpectedCount
            : completedSystemCounts.GetValueOrDefault(boxel.Prefix) + CountEmptySystems(boxel.Prefix);
        return new BoxelProgress(
            normalizedExpectedCount,
            Math.Min(completedSystemCount, normalizedExpectedCount),
            completed.Contains(boxel.Prefix),
            isEmpty
        );
    }

    public bool CurrentSystemsComplete =>
        Current is not null
        && PredictionComplete != false
        && (CurrentCount > 0 || PredictionComplete == true)
        && CountHandledSystems(Current.Prefix) >= CurrentCount;

    public IReadOnlySet<string> EmptySystems => emptySystems;

    public IReadOnlySet<string> DeferredSystems => deferredSystems;

    public IReadOnlyCollection<BoxelDeferredRangeSnapshot> DeferredRanges => deferredRanges.Values;

    public IReadOnlyList<BoxelSystemState> Systems
    {
        get
        {
            RefreshProjections();
            return systemProjection;
        }
    }

    public IReadOnlyList<BoxelAddress> Boxels
    {
        get
        {
            RefreshProjections();
            return boxelProjection;
        }
    }

    public IReadOnlySet<string> EmptyBoxelPrefixes
    {
        get
        {
            RefreshProjections();
            return emptyBoxelProjection;
        }
    }

    private void RefreshProjections()
    {
        if (projectionVersion == Version)
        {
            return;
        }

        systemProjection = systems.Values.OrderBy(system => system.Boxel.N2).ToArray();
        boxelProjection = progress.Keys.Select(prefix => BoxelAddress.Parse(prefix + "0")).ToArray();
        emptyBoxelProjection = progress
            .Where(entry => entry.Value == -1)
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);
        projectionVersion = Version;
    }

    public void Reset(BoxelSearchSnapshot? seed = null)
    {
        seed ??= BoxelSearchSnapshot.Empty;
        TopBoxel = seed.TopBoxel;
        Current = seed.Current;
        StartedOn = NormalizeStartedOn(seed);
        CurrentCount = Math.Max(0, seed.CurrentCount);
        AutoCopy = seed.AutoCopy;
        SortDescending = seed.SortDescending;
        Collapsed = seed.Collapsed;
        SkipAlreadyVisited = seed.SkipAlreadyVisited;
        SkipKnownToSpansh = seed.SkipKnownToSpansh;
        CompletionMode = seed.CompletionMode;
        SavedSearchFileName = NormalizeSavedSearchFileName(seed.SavedSearchFileName);
        LowMassCode = BoxelAddress.IsValidMassCode(seed.LowMassCode) ? seed.LowMassCode : 'c';
        completed.Clear();
        completed.UnionWith(seed.CompletedPrefixes);
        retainedCompleted.Clear();
        retainedCompleted.UnionWith(seed.CompletedPrefixes);
        completedSystems.Clear();
        completedSystemCounts.Clear();
        foreach (string systemName in seed.CompletedSystems)
        {
            AddCompletedSystem(systemName);
        }
        emptySystems.Clear();
        foreach (string systemName in seed.EmptySystems)
        {
            AddEmptySystem(systemName);
        }
        deferredRanges.Clear();
        foreach (BoxelDeferredRangeSnapshot range in seed.DeferredRanges)
        {
            AddDeferredRange(range);
        }
        deferredSystems.Clear();
        deferredSystemNumbers.Clear();
        foreach (string systemName in seed.DeferredSystems)
        {
            AddDeferredSystem(systemName);
        }
        ClearTargets();
        savedTargets.Clear();
        CurrentIsEmpty = false;

        bool configurationIsValid =
            TopBoxel is not null
            && (TopBoxel.MassCode != BoxelAddress.MaximumMassCode || TopBoxel.Id == "AA-A h")
            && LowMassCode <= TopBoxel.MassCode;
        IsActive = seed.Active && configurationIsValid;
        RestoreProgress(seed);
        foreach (BoxelTargetSnapshot targets in seed.Targets.Where(targets => progress.ContainsKey(targets.Prefix)))
        {
            savedTargets[targets.Prefix] = targets;
        }
        RestoreTargets();

        SetNextSystem();
        Version++;
    }

    private static DateTimeOffset NormalizeStartedOn(BoxelSearchSnapshot seed)
    {
        return seed.StartedOn == DateTimeOffset.MinValue ? new DateTimeOffset(DateTime.Today) : seed.StartedOn;
    }

    private void RestoreProgress(BoxelSearchSnapshot seed)
    {
        if (TopBoxel is not null)
        {
            if (Current is null || !TopBoxel.Contains(Current) || Current.MassCode < LowMassCode)
            {
                Current = TopBoxel.WithSystemNumber(0);
            }

            InitializeProgress();
            foreach (KeyValuePair<string, int> entry in seed.ProgressByPrefix.Where(entry => RegisterPrefix(entry.Key)))
            {
                progress[entry.Key] = Math.Max(-1, entry.Value);
            }

            if (Current is not null)
            {
                CurrentCount = Math.Max(CurrentCount, Math.Max(0, progress.GetValueOrDefault(Current.Prefix)));
                CurrentIsEmpty = progress.GetValueOrDefault(Current.Prefix) == -1;
            }
        }
        else
        {
            progress.Clear();
            progressIds.Clear();
            Current = null;
        }
    }

    public bool TryActivate(BoxelSearchActivationRequest request, out string? error)
    {
        ArgumentNullException.ThrowIfNull(request);
        BoxelAddress? topBoxel = request.TopBoxel;
        char lowMassCode = request.LowMassCode;
        DateTimeOffset startedOn = request.StartedOn;
        bool skipAlreadyVisited = request.SkipAlreadyVisited;
        bool skipKnownToSpansh = request.SkipKnownToSpansh;
        BoxelCompletionMode completionMode = request.CompletionMode;
        bool autoCopy = request.AutoCopy;
        bool sortDescending = request.SortDescending;

        if (topBoxel is null)
        {
            error = "Enter a valid generated system or boxel name.";
            return false;
        }

        if (topBoxel.MassCode == BoxelAddress.MaximumMassCode && topBoxel.Id != "AA-A h")
        {
            error = "Choose the AA-A h boxel for a sector search.";
            return false;
        }

        if (!BoxelAddress.IsValidMassCode(lowMassCode) || lowMassCode > topBoxel.MassCode)
        {
            error = $"Choose a lower mass code from a through {topBoxel.MassCode}.";
            return false;
        }

        // Profile and library resumes use Reset; activation starts an independent search.
        completed.Clear();
        retainedCompleted.Clear();
        completedSystems.Clear();
        completedSystemCounts.Clear();
        emptySystems.Clear();
        deferredRanges.Clear();
        deferredSystems.Clear();
        deferredSystemNumbers.Clear();
        TopBoxel = topBoxel;
        Current = topBoxel.WithSystemNumber(0);
        LowMassCode = lowMassCode;
        StartedOn = startedOn;
        SkipAlreadyVisited = skipAlreadyVisited;
        SkipKnownToSpansh = skipKnownToSpansh;
        CompletionMode = completionMode;
        AutoCopy = autoCopy;
        SortDescending = sortDescending;
        CurrentCount = Math.Max(1, topBoxel.N2 + 1);
        CurrentIsEmpty = false;
        ClearTargets();
        savedTargets.Clear();
        IsActive = true;
        SavedSearchFileName = null;
        InitializeProgress();
        SetProgress(Current, CurrentCount);
        SetNextSystem();
        Version++;
        error = null;
        return true;
    }

    public void Disable()
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        Version++;
    }

    public void SetAutoCopy(bool enabled)
    {
        if (AutoCopy == enabled)
        {
            return;
        }

        AutoCopy = enabled;
        Version++;
    }

    public void SetSortDescending(bool enabled)
    {
        if (SortDescending == enabled)
        {
            return;
        }

        SortDescending = enabled;
        SetNextSystem();
        Version++;
    }

    public bool SetCompletionRules(SetBoxelCompletionRules rules)
    {
        if (
            StartedOn == rules.StartedOn
            && SkipAlreadyVisited == rules.SkipAlreadyVisited
            && SkipKnownToSpansh == rules.SkipKnownToSpansh
            && CompletionMode == rules.CompletionMode
        )
        {
            return false;
        }

        StartedOn = rules.StartedOn;
        SkipAlreadyVisited = rules.SkipAlreadyVisited;
        SkipKnownToSpansh = rules.SkipKnownToSpansh;
        CompletionMode = rules.CompletionMode;
        foreach (BoxelSystemState system in systems.Values.ToArray())
        {
            string generatedName = system.Boxel.GeneratedName;
            if (system.IsComplete || emptySystems.Contains(generatedName))
            {
                continue;
            }

            bool isComplete =
                IsLocalVisitComplete(
                    system.VisitedAt,
                    system.FssAllBodiesAt is not null && system.FssAllBodiesAt == system.VisitedAt,
                    StartedOn,
                    SkipAlreadyVisited,
                    CompletionMode
                ) || (SkipKnownToSpansh && system.HasKnownBodies && system.SpanshUpdatedAt < StartedOn);
            if (!isComplete)
            {
                continue;
            }

            systems[generatedName] = system with { IsComplete = true };
            RemoveDeferredSystem(system.Boxel);
            ExcludeFromDeferredRange(system.Boxel);
            AddCompletedSystem(generatedName);
        }
        UpdateCurrentCompletion();
        SetNextSystem();
        Version++;
        return true;
    }

    public void SetSavedSearchFileName(string? fileName)
    {
        SavedSearchFileName = NormalizeSavedSearchFileName(fileName);
        Version++;
    }

    public void ApplyEmptyBoxels(IEnumerable<string> emptyBoxelIds)
    {
        ArgumentNullException.ThrowIfNull(emptyBoxelIds);
        var emptyIds = emptyBoxelIds.ToHashSet(StringComparer.Ordinal);
        RegisterSectorBoxels(emptyIds);
        bool changed = false;
        foreach (KeyValuePair<string, string> entry in progressIds)
        {
            bool shouldBeEmpty = emptyIds.Contains(entry.Key);
            bool isEmpty = progress.GetValueOrDefault(entry.Value) == -1;
            if (shouldBeEmpty == isEmpty)
            {
                continue;
            }

            progress[entry.Value] = shouldBeEmpty ? -1 : 0;
            if (shouldBeEmpty)
            {
                ForgetBoxel(entry.Value);
            }
            changed = true;
        }

        if (!changed)
        {
            return;
        }

        CurrentIsEmpty = Current is not null && progress.GetValueOrDefault(Current.Prefix) == -1;
        if (CurrentIsEmpty)
        {
            ClearTargets();
        }
        SetNextSystem();
        Version++;
    }

    private void RegisterSectorBoxels(IEnumerable<string> ids)
    {
        if (!IsSectorSearch)
        {
            return;
        }

        foreach (string id in ids.Where(id => id.Length > 0))
        {
            RegisterPrefix($"{TopBoxel!.Sector} {id}" + (char.IsDigit(id[^1]) ? "-" : ""));
        }
    }

    private void ForgetBoxel(string prefix)
    {
        completed.Remove(prefix);
        retainedCompleted.Remove(prefix);
        RemoveCompletedSystems(prefix);
        RemoveEmptySystems(prefix);
        RemoveDeferredSystems(prefix);
        savedTargets.Remove(prefix);
    }

    public bool TrySetCurrent(BoxelAddress? boxel, out string? error)
    {
        if (TopBoxel is null || boxel is null || !TopBoxel.Contains(boxel))
        {
            error = "The selected boxel is outside the configured search area.";
            return false;
        }

        if (boxel.MassCode < LowMassCode)
        {
            error = $"The selected boxel is below the configured mass-code {LowMassCode} limit.";
            return false;
        }

        SaveCurrentTargets();
        Current = boxel.WithSystemNumber(0);
        RegisterPrefix(Current.Prefix);
        CurrentCount = Math.Max(1, progress.GetValueOrDefault(Current.Prefix));
        CurrentIsEmpty = progress.GetValueOrDefault(Current.Prefix) == -1;
        ClearTargets();
        RestoreTargets();
        SetNextSystem();
        Version++;
        error = null;
        return true;
    }

    public void SetExpectedSystemCount(int count)
    {
        if (Current is null || count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        if (PredictionComplete.HasValue)
        {
            MergeRoute([new BoxelSystemObservation(Current.WithSystemNumber(count - 1), null, null, null, false)]);
            return;
        }
        CurrentCount = Math.Max(count, CurrentMaximumSystemNumber + 1);
        SetProgress(Current, CurrentCount);
        SetNextSystem();
        Version++;
    }

    public bool TrySetSystemComplete(string systemName, bool isComplete, out string? error)
    {
        KeyValuePair<string, BoxelSystemState> entry = systems.FirstOrDefault(candidate =>
            string.Equals(candidate.Value.Boxel.Name, systemName, StringComparison.Ordinal)
            || string.Equals(candidate.Value.Boxel.GeneratedName, systemName, StringComparison.Ordinal)
        );
        if (entry.Value is null)
        {
            error = "Systems must be discovered or visited before completion can be changed.";
            return false;
        }

        systems[entry.Key] = entry.Value with { IsComplete = isComplete };
        if (isComplete)
        {
            emptySystems.Remove(entry.Key);
            RemoveDeferredSystem(entry.Value.Boxel);
            ExcludeFromDeferredRange(entry.Value.Boxel);
            AddCompletedSystem(entry.Key);
        }
        else
        {
            RemoveCompletedSystem(entry.Key);
            retainedCompleted.Remove(entry.Value.Boxel.Prefix);
        }

        UpdateCurrentCompletion();
        SetNextSystem();
        Version++;
        error = null;
        return true;
    }

    public bool TrySetSystemEmpty(string systemName, bool isEmpty, out string? error)
    {
        if (!TryResolveCurrentSystem(systemName, out BoxelAddress? boxel))
        {
            error = "Choose a numbered system in the current boxel.";
            return false;
        }

        string generatedName = boxel!.GeneratedName;
        bool changed = isEmpty ? emptySystems.Add(generatedName) : emptySystems.Remove(generatedName);
        if (!changed)
        {
            error = isEmpty ? $"{boxel.Name} is already marked empty." : $"{boxel.Name} is not marked empty.";
            return false;
        }

        if (isEmpty)
        {
            RemoveDeferredSystem(boxel);
            ExcludeFromDeferredRange(boxel);
        }

        UpdateCurrentCompletion();
        SetNextSystem();
        Version++;
        error = null;
        return true;
    }

    public bool IsSystemEmpty(string systemName)
    {
        return TryResolveCurrentSystem(systemName, out BoxelAddress? boxel)
            && emptySystems.Contains(boxel!.GeneratedName);
    }

    public bool IsSystemDeferred(string systemName)
    {
        return TryResolveCurrentSystem(systemName, out BoxelAddress? boxel)
            && boxel is not null
            && IsSystemDeferred(boxel.Prefix, boxel.N2);
    }

    public bool IsSystemDeferred(string prefix, int systemNumber)
    {
        if (systemNumber < 0)
        {
            return false;
        }

        return deferredSystemNumbers.GetValueOrDefault(prefix)?.Contains(systemNumber) == true
            || deferredRanges.TryGetValue(prefix, out BoxelDeferredRangeSnapshot? range)
                && range.Contains(systemNumber);
    }

    public bool TrySetSystemDeferred(string systemName, bool isDeferred, out string? error)
    {
        if (
            !TryResolveCurrentSystem(systemName, out BoxelAddress? boxel)
            || boxel is null
            || boxel.N2 >= GetCurrentSystemLimit()
        )
        {
            error = "Choose a numbered system in the current boxel.";
            return false;
        }

        string generatedName = boxel.GeneratedName;
        if (IsSystemHandled(generatedName))
        {
            error = $"{boxel.Name} is already complete or marked empty.";
            return false;
        }

        bool changed = isDeferred ? DeferSystem(boxel) : ReopenDeferredSystem(boxel);
        if (!changed)
        {
            error = isDeferred ? $"{boxel.Name} is already deferred." : $"{boxel.Name} is not deferred.";
            return false;
        }

        SetNextSystem();
        Version++;
        error = null;
        return true;
    }

    public bool TryStartAtSystem(string systemName, out int deferredCount, out string? error)
    {
        deferredCount = 0;
        if (
            !TryResolveCurrentSystem(systemName, out BoxelAddress? boxel)
            || boxel is null
            || boxel.N2 >= GetCurrentSystemLimit()
        )
        {
            error = "Choose a numbered system in the current boxel.";
            return false;
        }

        if (IsSystemHandled(boxel.GeneratedName))
        {
            error = $"{boxel.Name} is already complete or marked empty.";
            return false;
        }

        int targetNumber = boxel.N2;
        int systemLimit = GetCurrentSystemLimit();
        HashSet<int> handledNumbers = GetHandledSystemNumbers(boxel.Prefix);
        int[] exceptions = handledNumbers
            .Where(number => number < systemLimit && IsBeforeStart(number, targetNumber, SortDescending))
            .Order()
            .ToArray();
        var range = new BoxelDeferredRangeSnapshot
        {
            Prefix = boxel.Prefix,
            StartSystemNumber = targetNumber,
            SortDescending = SortDescending,
            Exceptions = exceptions,
        };
        if (GetRangeLength(targetNumber, systemLimit, SortDescending) == 0)
        {
            deferredRanges.Remove(boxel.Prefix);
        }
        else
        {
            deferredRanges[boxel.Prefix] = range;
        }

        RemoveRedundantDeferredSystems(range, boxel);
        deferredCount = PredictionComplete.HasValue
            ? systems.Values.Count(system =>
                IsBeforeStart(system.Boxel.N2, targetNumber, SortDescending)
                && !handledNumbers.Contains(system.Boxel.N2)
            )
            : Math.Max(0, GetRangeLength(targetNumber, systemLimit, SortDescending) - exceptions.Length);
        SetNextSystem();
        Version++;
        error = null;
        return true;
    }

    public bool TryMarkNextSystemEmpty(out string? systemName, out string? error)
    {
        systemName = NextSystem;
        if (string.IsNullOrWhiteSpace(systemName))
        {
            error = "There is no next incomplete system to mark empty.";
            return false;
        }

        if (TrySetSystemEmpty(systemName, true, out error))
        {
            return true;
        }

        systemName = null;
        return false;
    }

    public void SetCurrentEmpty(bool isEmpty)
    {
        if (Current is null)
        {
            return;
        }

        CurrentIsEmpty = isEmpty;
        if (isEmpty)
        {
            progress[Current.Prefix] = -1;
            completed.Remove(Current.Prefix);
            retainedCompleted.Remove(Current.Prefix);
            RemoveCompletedSystems(Current.Prefix);
            RemoveEmptySystems(Current.Prefix);
            RemoveDeferredSystems(Current.Prefix);
            savedTargets.Remove(Current.Prefix);
            ClearTargets();
        }
        else
        {
            CurrentCount = Math.Max(1, CurrentCount);
            progress[Current.Prefix] = CurrentCount;
        }

        SetNextSystem();
        Version++;
    }

    public bool ApplyCompletionAudit(IEnumerable<BoxelCompletionAuditEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        bool changed = false;
        foreach (BoxelCompletionAuditEntry entry in entries)
        {
            bool isNew = !progress.ContainsKey(entry.Boxel.Prefix);
            if (
                !RegisterPrefix(entry.Boxel.Prefix)
                || !progress.TryGetValue(entry.Boxel.Prefix, out int currentProgress)
            )
            {
                continue;
            }

            changed |= isNew;
            int auditedProgress = entry.IsEmpty ? -1 : Math.Max(0, entry.SystemCount);
            if (currentProgress != auditedProgress)
            {
                progress[entry.Boxel.Prefix] = auditedProgress;
                changed = true;
            }

            if (entry.IsComplete)
            {
                changed |= completed.Add(entry.Boxel.Prefix);
                retainedCompleted.Add(entry.Boxel.Prefix);
            }
            else
            {
                changed |= completed.Remove(entry.Boxel.Prefix);
                retainedCompleted.Remove(entry.Boxel.Prefix);
            }
        }

        if (changed)
        {
            SetNextSystem();
            Version++;
        }

        return changed;
    }

    public bool Apply(JournalEventEnvelope journalEvent)
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        if (!IsActive || Current is null)
        {
            return false;
        }

        return journalEvent.EventName switch
        {
            "FSDJump" => ApplyVisitedSystem(journalEvent, false),
            "FSSAllBodiesFound" => ApplyVisitedSystem(journalEvent, true),
            _ => false,
        };
    }

    public void ApplyPrediction(BoxelPrediction prediction)
    {
        ArgumentNullException.ThrowIfNull(prediction);
        if (Current is null || CurrentIsEmpty)
        {
            return;
        }

        if (!PredictionComplete.HasValue)
        {
            // An old save completed the whole dense range, so later targets are still new.
            retainedSystemLimit = CurrentCount;
        }
        PredictionComplete = prediction.Complete;
        RemoveSupersededPredictions(prediction);
        foreach (BoxelAddress target in prediction.Targets)
        {
            if (target.Prefix != Current.Prefix)
            {
                continue;
            }
            if (IsRetainedComplete(target))
            {
                AddCompletedSystem(target.GeneratedName);
            }
            if (systems.TryGetValue(target.GeneratedName, out BoxelSystemState? known))
            {
                systems[target.GeneratedName] = known with { Boxel = MergeObservedBoxel(known.Boxel, target) };
            }
            else
            {
                systems.Add(
                    target.GeneratedName,
                    new BoxelSystemState(
                        target,
                        completedSystems.Contains(target.GeneratedName),
                        null,
                        null,
                        null,
                        false
                    )
                    {
                        IsPredicted = true,
                    }
                );
            }
        }
        CurrentCount = systems.Count;
        progress[Current.Prefix] = CurrentCount;
        UpdateCurrentCompletion();
        SetNextSystem();
        Version++;
    }

    public bool MergeRoute(IEnumerable<BoxelSystemObservation> route)
    {
        return MergeObservations(route, BoxelObservationSource.Route);
    }

    public bool MergeLocalSystems(IEnumerable<BoxelSystemObservation> localSystems)
    {
        return MergeObservations(localSystems, BoxelObservationSource.LocalProfile);
    }

    public bool MergeSpanshSystems(IEnumerable<BoxelSystemObservation> spanshSystems)
    {
        return MergeObservations(spanshSystems, BoxelObservationSource.Spansh);
    }

    public BoxelSearchSnapshot CreateSnapshot()
    {
        SaveCurrentTargets();
        return new BoxelSearchSnapshot
        {
            Active = IsActive,
            TopBoxel = TopBoxel,
            StartedOn = StartedOn,
            Current = Current,
            CurrentCount = CurrentCount,
            LowMassCode = LowMassCode,
            CompletedPrefixes = completed.Order(StringComparer.Ordinal).ToArray(),
            CompletedSystems = completedSystems.Order(StringComparer.Ordinal).ToArray(),
            EmptySystems = emptySystems.Order(StringComparer.Ordinal).ToArray(),
            DeferredSystems = deferredSystems.Order(StringComparer.Ordinal).ToArray(),
            DeferredRanges = deferredRanges.Values.OrderBy(range => range.Prefix, StringComparer.Ordinal).ToArray(),
            Targets = savedTargets.Values.OrderBy(targets => targets.Prefix, StringComparer.Ordinal).ToArray(),
            ProgressByPrefix = progress.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal),
            AutoCopy = AutoCopy,
            SortDescending = SortDescending,
            Collapsed = Collapsed,
            SkipAlreadyVisited = SkipAlreadyVisited,
            SkipKnownToSpansh = SkipKnownToSpansh,
            CompletionMode = CompletionMode,
            SavedSearchFileName = SavedSearchFileName,
        };
    }

    private static string? NormalizeSavedSearchFileName(string? fileName)
    {
        return string.IsNullOrWhiteSpace(fileName) ? null : Path.GetFileName(fileName.Trim());
    }

    private bool ApplyVisitedSystem(JournalEventEnvelope journalEvent, bool allBodiesFound)
    {
        JsonElement root = journalEvent.Payload;
        string nameProperty = allBodiesFound ? "SystemName" : "StarSystem";
        string? systemName = GetString(root, nameProperty);
        long systemAddress = GetInt64(root, "SystemAddress") ?? 0;
        bool resolved = BoxelAddress.TryResolveSearchSystem(systemName, systemAddress, out BoxelAddress? boxel);
        boxel = resolved && boxel is not null ? MatchCurrentBoxel(boxel) : null;
        if (boxel is null)
        {
            return false;
        }

        var observation = new BoxelSystemObservation(
            boxel,
            GetGalacticCoordinate(root, "StarPos"),
            journalEvent.Timestamp,
            null,
            allBodiesFound
        );
        MergeObservation(observation, BoxelObservationSource.Journal);
        if (
            (CompletionMode == BoxelCompletionMode.EnterSystem && !allBodiesFound)
            || (CompletionMode == BoxelCompletionMode.FssAllBodies && allBodiesFound)
        )
        {
            BoxelSystemState system = systems[boxel.GeneratedName];
            systems[boxel.GeneratedName] = system with { IsComplete = true };
            AddCompletedSystem(boxel.GeneratedName);
        }

        UpdateCurrentCompletion();
        SetNextSystem();
        Version++;
        return true;
    }

    private bool MergeObservations(IEnumerable<BoxelSystemObservation> observations, BoxelObservationSource source)
    {
        ArgumentNullException.ThrowIfNull(observations);
        bool changed = false;
        foreach (BoxelSystemObservation observation in observations)
        {
            changed |= MergeObservation(observation, source);
        }

        if (changed)
        {
            UpdateCurrentCompletion();
            SetNextSystem();
            Version++;
        }

        return changed;
    }

    private bool MergeObservation(BoxelSystemObservation observation, BoxelObservationSource source)
    {
        if (Current is null || MatchCurrentBoxel(observation.Boxel) is not { } boxel)
        {
            return false;
        }

        observation = observation with { Boxel = boxel };
        systems.TryGetValue(observation.Boxel.GeneratedName, out BoxelSystemState? existing);
        emptySystems.Remove(observation.Boxel.GeneratedName);
        bool isComplete = IsObservationComplete(observation, source, existing);
        BoxelAddress observedBoxel = MergeObservedBoxel(observation.Boxel, existing?.Boxel);
        systems[observation.Boxel.GeneratedName] = new BoxelSystemState(
            observedBoxel,
            isComplete,
            observation.Position ?? existing?.Position,
            Max(existing?.VisitedAt, observation.VisitedAt),
            Max(existing?.SpanshUpdatedAt, observation.SpanshUpdatedAt),
            observation.HasKnownBodies || existing?.HasKnownBodies == true,
            Max(existing?.FssAllBodiesAt, observation.FssAllBodies ? observation.VisitedAt : null)
        );
        if (isComplete)
        {
            RemoveDeferredSystem(observation.Boxel);
            ExcludeFromDeferredRange(observation.Boxel);
            AddCompletedSystem(observation.Boxel.GeneratedName);
        }
        CurrentCount = PredictionComplete.HasValue ? systems.Count : Math.Max(CurrentCount, observation.Boxel.N2 + 1);
        SetProgress(Current, CurrentCount);
        return true;
    }

    private bool IsObservationComplete(
        BoxelSystemObservation observation,
        BoxelObservationSource source,
        BoxelSystemState? existing
    )
    {
        bool isComplete =
            existing?.IsComplete == true
            || completedSystems.Contains(observation.Boxel.GeneratedName)
            || IsRetainedComplete(observation.Boxel);
        if (source == BoxelObservationSource.LocalProfile)
        {
            return isComplete
                || IsLocalVisitComplete(
                    observation.VisitedAt,
                    observation.FssAllBodies,
                    StartedOn,
                    SkipAlreadyVisited,
                    CompletionMode
                );
        }

        return isComplete
            || (
                source == BoxelObservationSource.Spansh
                && observation.HasKnownBodies
                && SkipKnownToSpansh
                && observation.SpanshUpdatedAt < StartedOn
            );
    }

    internal static bool IsLocalVisitComplete(
        DateTimeOffset? visitedAt,
        bool fssAllBodies,
        DateTimeOffset startedOn,
        bool skipAlreadyVisited,
        BoxelCompletionMode completionMode
    )
    {
        return visitedAt < startedOn && skipAlreadyVisited
            || visitedAt > startedOn && (completionMode == BoxelCompletionMode.EnterSystem || fssAllBodies);
    }

    private static BoxelAddress MergeObservedBoxel(BoxelAddress observed, BoxelAddress? existing)
    {
        if (observed.PublicName is not null || existing is null)
        {
            return observed;
        }

        return existing with
        {
            SystemAddress = observed.SystemAddress > 0 ? observed.SystemAddress : existing.SystemAddress,
        };
    }

    private bool IsRetainedComplete(BoxelAddress system)
    {
        return retainedCompleted.Contains(system.Prefix) && (retainedSystemLimit is not { } limit || system.N2 < limit);
    }

    /// <summary>
    /// Finds the survey's own address for an observation. A system in a named
    /// sector reports that sector's name, so only its id64 identifies the
    /// predicted target in the procedural boxel.
    /// </summary>
    private BoxelAddress? MatchCurrentBoxel(BoxelAddress observed)
    {
        if (string.Equals(observed.Prefix, Current?.Prefix, StringComparison.Ordinal))
        {
            return observed;
        }

        return observed.SystemAddress > 0
            ? systems.Values.FirstOrDefault(system => system.Boxel.SystemAddress == observed.SystemAddress)?.Boxel
            : null;
    }

    private void ClearTargets()
    {
        PredictionComplete = null;
        retainedSystemLimit = null;
        systems.Clear();
    }

    private void SaveCurrentTargets()
    {
        if (Current is null || PredictionComplete is not { } complete)
        {
            return;
        }

        BoxelSystemState[] ordered = systems.Values.OrderBy(system => system.Boxel.N2).ToArray();
        savedTargets[Current.Prefix] = new BoxelTargetSnapshot
        {
            Prefix = Current.Prefix,
            Complete = complete,
            Predicted = ordered.Where(system => system.IsPredicted).Select(system => system.Boxel.N2).ToArray(),
            Observed = ordered.Where(system => !system.IsPredicted).Select(system => system.Boxel.N2).ToArray(),
            Names = ordered
                .Where(system => system.Boxel.PublicName is not null)
                .ToDictionary(system => system.Boxel.N2, system => system.Boxel.PublicName!),
        };
    }

    private void RestoreTargets()
    {
        if (
            Current is null
            || CurrentIsEmpty
            || !savedTargets.TryGetValue(Current.Prefix, out BoxelTargetSnapshot? saved)
        )
        {
            return;
        }

        PredictionComplete = saved.Complete;
        retainedCompleted.Remove(Current.Prefix);
        RestoreTargets(saved, saved.Predicted, isPredicted: true);
        RestoreTargets(saved, saved.Observed, isPredicted: false);
        CurrentCount = systems.Count;
    }

    private void RestoreTargets(BoxelTargetSnapshot saved, IEnumerable<int> systemNumbers, bool isPredicted)
    {
        foreach (int number in systemNumbers.Where(number => number >= 0))
        {
            BoxelAddress target = Current!.WithSystemNumber(number) with
            {
                PublicName = saved.Names.GetValueOrDefault(number),
            };
            systems[target.GeneratedName] = new BoxelSystemState(
                target,
                completedSystems.Contains(target.GeneratedName),
                null,
                null,
                null,
                false
            )
            {
                IsPredicted = isPredicted,
            };
        }
    }

    private void RemoveSupersededPredictions(BoxelPrediction prediction)
    {
        var current = prediction.Targets.Select(target => target.GeneratedName).ToHashSet(StringComparer.Ordinal);
        string[] superseded = systems
            .Where(entry => entry.Value.IsPredicted && !current.Contains(entry.Key) && !IsSystemHandled(entry.Key))
            .Select(entry => entry.Key)
            .ToArray();
        foreach (string generatedName in superseded)
        {
            systems.Remove(generatedName);
        }
    }

    private bool RegisterPrefix(string prefix)
    {
        if (progress.ContainsKey(prefix))
        {
            return true;
        }
        if (
            !IsSectorSearch
            || !BoxelAddress.TryParse(prefix + "0", out BoxelAddress? boxel)
            || boxel is null
            || boxel.MassCode < LowMassCode
            || !TopBoxel!.Contains(boxel)
        )
        {
            return false;
        }
        InitializeProgress(boxel);
        return true;
    }

    private void InitializeProgress()
    {
        progress.Clear();
        progressIds.Clear();
        if (TopBoxel is null)
        {
            return;
        }

        InitializeProgress(TopBoxel);
    }

    private void InitializeProgress(BoxelAddress boxel)
    {
        progress[boxel.Prefix] = 0;
        progressIds[boxel.Id] = boxel.Prefix;
        if (!IsSectorSearch && boxel.MassCode > LowMassCode)
        {
            foreach (BoxelAddress child in boxel.Children)
            {
                InitializeProgress(child);
            }
        }
    }

    private void SetProgress(BoxelAddress boxel, int count)
    {
        if (count <= 0 || !progress.TryGetValue(boxel.Prefix, out int existing) || existing < count)
        {
            progress[boxel.Prefix] = count;
        }
    }

    private void UpdateCurrentCompletion()
    {
        if (Current is null)
        {
            return;
        }

        if (CurrentSystemsComplete)
        {
            completed.Add(Current.Prefix);
        }
        else
        {
            completed.Remove(Current.Prefix);
        }
    }

    private void RemoveCompletedSystems(string prefix)
    {
        string[] matching = completedSystems
            .Where(systemName =>
                BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
                && boxel is not null
                && string.Equals(boxel.Prefix, prefix, StringComparison.Ordinal)
            )
            .ToArray();
        foreach (string? systemName in matching)
        {
            RemoveCompletedSystem(systemName);
        }
    }

    private void RemoveEmptySystems(string prefix)
    {
        emptySystems.RemoveWhere(systemName =>
            BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
            && boxel is not null
            && string.Equals(boxel.Prefix, prefix, StringComparison.Ordinal)
        );
    }

    private void RemoveDeferredSystems(string prefix)
    {
        deferredSystems.RemoveWhere(systemName =>
            BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
            && boxel is not null
            && string.Equals(boxel.Prefix, prefix, StringComparison.Ordinal)
        );
        deferredSystemNumbers.Remove(prefix);
        deferredRanges.Remove(prefix);
    }

    private void AddEmptySystem(string systemName)
    {
        if (BoxelAddress.TryParse(systemName, out BoxelAddress? boxel) && boxel is not null)
        {
            emptySystems.Add(boxel.GeneratedName);
            retainedCompleted.Remove(boxel.Prefix);
        }
    }

    private void AddDeferredSystem(string systemName)
    {
        if (
            BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
            && boxel is not null
            && !completedSystems.Contains(boxel.GeneratedName)
            && !emptySystems.Contains(boxel.GeneratedName)
            && (
                !deferredRanges.TryGetValue(boxel.Prefix, out BoxelDeferredRangeSnapshot? range)
                || !range.Contains(boxel.N2)
            )
        )
        {
            deferredSystems.Add(boxel.GeneratedName);
            if (!deferredSystemNumbers.TryGetValue(boxel.Prefix, out HashSet<int>? numbers))
            {
                numbers = [];
                deferredSystemNumbers[boxel.Prefix] = numbers;
            }
            numbers.Add(boxel.N2);
        }
    }

    private void AddDeferredRange(BoxelDeferredRangeSnapshot range)
    {
        if (
            range.StartSystemNumber < 0
            || !BoxelAddress.TryParse(range.Prefix + "0", out BoxelAddress? boxel)
            || boxel is null
        )
        {
            return;
        }

        deferredRanges[boxel.Prefix] = range with
        {
            Prefix = boxel.Prefix,
            Exceptions = range.Exceptions.Where(number => number >= 0).Distinct().Order().ToArray(),
        };
    }

    private bool DeferSystem(BoxelAddress boxel)
    {
        if (
            deferredRanges.TryGetValue(boxel.Prefix, out BoxelDeferredRangeSnapshot? range)
            && IsBeforeStart(boxel.N2, range.StartSystemNumber, range.SortDescending)
        )
        {
            if (!range.Exceptions.Contains(boxel.N2))
            {
                return false;
            }

            deferredRanges[boxel.Prefix] = range with
            {
                Exceptions = range.Exceptions.Where(number => number != boxel.N2).ToArray(),
            };
            return true;
        }

        if (!deferredSystems.Add(boxel.GeneratedName))
        {
            return false;
        }

        if (!deferredSystemNumbers.TryGetValue(boxel.Prefix, out HashSet<int>? numbers))
        {
            numbers = [];
            deferredSystemNumbers[boxel.Prefix] = numbers;
        }
        numbers.Add(boxel.N2);
        return true;
    }

    private bool ReopenDeferredSystem(BoxelAddress boxel)
    {
        bool changed = RemoveDeferredSystem(boxel);
        if (deferredRanges.TryGetValue(boxel.Prefix, out BoxelDeferredRangeSnapshot? range) && range.Contains(boxel.N2))
        {
            deferredRanges[boxel.Prefix] = range with
            {
                Exceptions = range.Exceptions.Append(boxel.N2).Distinct().Order().ToArray(),
            };
            changed = true;
        }
        return changed;
    }

    private bool RemoveDeferredSystem(BoxelAddress boxel)
    {
        bool changed = deferredSystems.Remove(boxel.GeneratedName);
        if (deferredSystemNumbers.TryGetValue(boxel.Prefix, out HashSet<int>? numbers))
        {
            numbers.Remove(boxel.N2);
            if (numbers.Count == 0)
            {
                deferredSystemNumbers.Remove(boxel.Prefix);
            }
        }
        return changed;
    }

    private void ExcludeFromDeferredRange(BoxelAddress boxel)
    {
        if (
            !deferredRanges.TryGetValue(boxel.Prefix, out BoxelDeferredRangeSnapshot? range)
            || !range.Contains(boxel.N2)
        )
        {
            return;
        }

        deferredRanges[boxel.Prefix] = range with
        {
            Exceptions = range.Exceptions.Append(boxel.N2).Distinct().Order().ToArray(),
        };
    }

    private void RemoveRedundantDeferredSystems(BoxelDeferredRangeSnapshot range, BoxelAddress target)
    {
        int[] redundant =
            deferredSystemNumbers
                .GetValueOrDefault(range.Prefix)
                ?.Where(number => number == target.N2 || range.Contains(number))
                .ToArray()
            ?? [];
        foreach (int number in redundant)
        {
            RemoveDeferredSystem(target.WithSystemNumber(number));
        }
    }

    private HashSet<int> GetHandledSystemNumbers(string prefix)
    {
        var result = new HashSet<int>();
        AddMatchingSystemNumbers(result, completedSystems, prefix);
        AddMatchingSystemNumbers(result, emptySystems, prefix);
        foreach (
            BoxelSystemState? system in systems.Values.Where(system =>
                system.IsComplete && string.Equals(system.Boxel.Prefix, prefix, StringComparison.Ordinal)
            )
        )
        {
            result.Add(system.Boxel.N2);
        }
        return result;
    }

    private static void AddMatchingSystemNumbers(HashSet<int> target, IEnumerable<string> systemNames, string prefix)
    {
        foreach (string systemName in systemNames)
        {
            if (
                BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
                && boxel is not null
                && string.Equals(boxel.Prefix, prefix, StringComparison.Ordinal)
            )
            {
                target.Add(boxel.N2);
            }
        }
    }

    private static int GetRangeLength(int startSystemNumber, int systemLimit, bool sortDescending)
    {
        return sortDescending
            ? Math.Max(0, systemLimit - startSystemNumber - 1)
            : Math.Min(startSystemNumber, systemLimit);
    }

    private static bool IsBeforeStart(int systemNumber, int startSystemNumber, bool sortDescending)
    {
        return sortDescending ? systemNumber > startSystemNumber : systemNumber < startSystemNumber;
    }

    private int GetCurrentSystemLimit()
    {
        return Math.Max(CurrentCount, CurrentMaximumSystemNumber + 1);
    }

    private bool IsSystemHandled(string generatedName)
    {
        return completedSystems.Contains(generatedName)
            || emptySystems.Contains(generatedName)
            || systems.GetValueOrDefault(generatedName)?.IsComplete == true;
    }

    private bool TryResolveCurrentSystem(string systemName, out BoxelAddress? boxel)
    {
        boxel = systems
            .Values.Select(system => system.Boxel)
            .FirstOrDefault(candidate =>
                string.Equals(candidate.Name, systemName, StringComparison.Ordinal)
                || string.Equals(candidate.GeneratedName, systemName, StringComparison.Ordinal)
            );
        if (boxel is null)
        {
            if (!BoxelAddress.TryParse(systemName, out BoxelAddress? parsed) || parsed is null)
            {
                return false;
            }

            boxel = parsed;
        }

        return Current is not null
            && string.Equals(boxel.Prefix, Current.Prefix, StringComparison.Ordinal)
            && (!PredictionComplete.HasValue || systems.ContainsKey(boxel.GeneratedName));
    }

    private int CountHandledSystems(string? prefix)
    {
        if (
            Current is null
            || string.IsNullOrWhiteSpace(prefix)
            || !string.Equals(Current.Prefix, prefix, StringComparison.Ordinal)
        )
        {
            return 0;
        }

        if (PredictionComplete.HasValue)
        {
            return systems.Values.Count(system => IsSystemHandled(system.Boxel.GeneratedName));
        }
        var handled = new HashSet<string>(StringComparer.Ordinal);
        foreach (BoxelSystemState system in systems.Values)
        {
            if (system.IsComplete && string.Equals(system.Boxel.Prefix, prefix, StringComparison.Ordinal))
            {
                handled.Add(system.Boxel.GeneratedName);
            }
        }

        foreach (string? systemName in completedSystems.Concat(emptySystems))
        {
            if (TryResolveCurrentSystem(systemName, out BoxelAddress? boxel) && boxel is not null)
            {
                handled.Add(boxel.GeneratedName);
            }
        }

        return handled.Count;
    }

    private int CountEmptySystems(string prefix)
    {
        return emptySystems.Count(systemName =>
            !completedSystems.Contains(systemName)
            && BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
            && boxel is not null
            && string.Equals(boxel.Prefix, prefix, StringComparison.Ordinal)
        );
    }

    private void AddCompletedSystem(string systemName)
    {
        if (
            !completedSystems.Add(systemName)
            || !BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
            || boxel is null
        )
        {
            return;
        }

        completedSystemCounts[boxel.Prefix] = completedSystemCounts.GetValueOrDefault(boxel.Prefix) + 1;
    }

    private void RemoveCompletedSystem(string systemName)
    {
        if (
            !completedSystems.Remove(systemName)
            || !BoxelAddress.TryParse(systemName, out BoxelAddress? boxel)
            || boxel is null
            || !completedSystemCounts.TryGetValue(boxel.Prefix, out int count)
        )
        {
            return;
        }

        if (count <= 1)
        {
            completedSystemCounts.Remove(boxel.Prefix);
        }
        else
        {
            completedSystemCounts[boxel.Prefix] = count - 1;
        }
    }

    private void SetNextSystem()
    {
        NextSystem = GetNextSystem(SortDescending);
    }

    public string? GetNextSystem(bool descending)
    {
        if (Current is null)
        {
            return null;
        }

        string? next = null;
        if (PredictionComplete.HasValue)
        {
            next = systems
                .Values.Where(system =>
                    !IsSystemHandled(system.Boxel.GeneratedName) && !IsSystemDeferred(Current.Prefix, system.Boxel.N2)
                )
                .MinBy(system => descending ? -system.Boxel.N2 : system.Boxel.N2)
                ?.Boxel.Name;
            if (next is not null || !CurrentSystemsComplete)
            {
                return next;
            }
        }
        else if (!CurrentIsEmpty)
        {
            next = NextNumberedSystem(Current, descending);
        }
        if (IsSectorSearch && next is null)
        {
            return TopBoxel!
                .EnumerateHierarchy(LowMassCode)
                .FirstOrDefault(boxel =>
                    progress.GetValueOrDefault(boxel.Prefix) != -1 && !completed.Contains(boxel.Prefix)
                )
                ?.Prefix;
        }
        next ??= progress.FirstOrDefault(entry => entry.Value != -1 && !completed.Contains(entry.Key)).Key;
        return next ?? Current.Prefix;
    }

    private string? NextNumberedSystem(BoxelAddress current, bool descending)
    {
        int maximum = GetCurrentSystemLimit();
        int step = descending ? -1 : 1;
        for (int number = descending ? maximum - 1 : 0; number >= 0 && number < maximum; number += step)
        {
            string name = current.Prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!IsSystemHandled(name) && !IsSystemDeferred(current.Prefix, number))
            {
                return systems.GetValueOrDefault(name)?.Boxel.Name ?? name;
            }
        }
        return null;
    }

    private static DateTimeOffset? Max(DateTimeOffset? first, DateTimeOffset? second)
    {
        if (first is null)
        {
            return second;
        }

        return second is not null && second > first ? second : first;
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static long? GetInt64(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number)
            ? number
            : null;
    }

    private static GalacticCoordinate? GetGalacticCoordinate(JsonElement root, string propertyName)
    {
        if (
            !root.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.Array
            || value.GetArrayLength() < 3
        )
        {
            return null;
        }

        JsonElement[] coordinates = value.EnumerateArray().Take(3).ToArray();
        return coordinates.All(coordinate =>
            coordinate.ValueKind == JsonValueKind.Number
            && coordinate.TryGetDouble(out double number)
            && double.IsFinite(number)
        )
            ? new GalacticCoordinate(coordinates[0].GetDouble(), coordinates[1].GetDouble(), coordinates[2].GetDouble())
            : null;
    }

    private enum BoxelObservationSource
    {
        Journal,
        Route,
        LocalProfile,
        Spansh,
    }
}

public sealed class BoxelSearchActivationRequest
{
    public BoxelAddress? TopBoxel { get; init; }

    public char LowMassCode { get; init; }

    public DateTimeOffset StartedOn { get; init; }

    public bool SkipAlreadyVisited { get; init; }

    public bool SkipKnownToSpansh { get; init; }

    public BoxelCompletionMode CompletionMode { get; init; }

    public bool AutoCopy { get; init; }

    public bool SortDescending { get; init; }
}

public enum BoxelCompletionMode
{
    EnterSystem,
    FssAllBodies,
}

public sealed record BoxelSearchSnapshot
{
    public bool Active { get; init; }

    public BoxelAddress? TopBoxel { get; init; }

    public DateTimeOffset StartedOn { get; init; }

    public BoxelAddress? Current { get; init; }

    public int CurrentCount { get; init; }

    public char LowMassCode { get; init; } = 'c';

    public IReadOnlyList<string> CompletedPrefixes { get; init; } = [];

    public IReadOnlyList<string> CompletedSystems { get; init; } = [];

    public IReadOnlyList<string> EmptySystems { get; init; } = [];

    public IReadOnlyList<string> DeferredSystems { get; init; } = [];

    public IReadOnlyList<BoxelDeferredRangeSnapshot> DeferredRanges { get; init; } = [];

    public IReadOnlyList<BoxelTargetSnapshot> Targets { get; init; } = [];

    public IReadOnlyDictionary<string, int> ProgressByPrefix { get; init; } =
        new Dictionary<string, int>(StringComparer.Ordinal);

    public bool AutoCopy { get; init; }

    public bool SortDescending { get; init; }

    public bool Collapsed { get; init; }

    public bool SkipAlreadyVisited { get; init; }

    public bool SkipKnownToSpansh { get; init; }

    public BoxelCompletionMode CompletionMode { get; init; } = BoxelCompletionMode.EnterSystem;

    public string? SavedSearchFileName { get; init; }

    public static BoxelSearchSnapshot Empty { get; } = new();
}

/// <summary>
/// The systems a predicted boxel is known to contain. The numbers are sparse,
/// so the boxel's system count alone cannot rebuild them.
/// </summary>
public sealed record BoxelTargetSnapshot
{
    public string Prefix { get; init; } = string.Empty;

    public bool Complete { get; init; }

    public IReadOnlyList<int> Predicted { get; init; } = [];

    public IReadOnlyList<int> Observed { get; init; } = [];

    public IReadOnlyDictionary<int, string> Names { get; init; } = new Dictionary<int, string>();
}

public sealed record BoxelDeferredRangeSnapshot
{
    private static readonly ConditionalWeakTable<BoxelDeferredRangeSnapshot, HashSet<int>> ExceptionLookups = [];

    public string Prefix { get; init; } = string.Empty;

    public int StartSystemNumber { get; init; }

    public bool SortDescending { get; init; }

    public IReadOnlyList<int> Exceptions { get; init; } = [];

    public bool Contains(int systemNumber)
    {
        return systemNumber >= 0
            && (SortDescending ? systemNumber > StartSystemNumber : systemNumber < StartSystemNumber)
            && !GetExceptionLookup().Contains(systemNumber);
    }

    private HashSet<int> GetExceptionLookup()
    {
        return ExceptionLookups.GetValue(this, static range => [.. range.Exceptions]);
    }
}

public sealed record BoxelSystemObservation(
    BoxelAddress Boxel,
    GalacticCoordinate? Position,
    DateTimeOffset? VisitedAt,
    DateTimeOffset? SpanshUpdatedAt,
    bool HasKnownBodies,
    bool FssAllBodies = false
);

public sealed record BoxelSystemState(
    BoxelAddress Boxel,
    bool IsComplete,
    GalacticCoordinate? Position,
    DateTimeOffset? VisitedAt,
    DateTimeOffset? SpanshUpdatedAt,
    bool HasKnownBodies,
    DateTimeOffset? FssAllBodiesAt = null
)
{
    public bool IsPredicted { get; init; }
}

public readonly record struct BoxelProgress(
    int ExpectedSystemCount,
    int CompletedSystemCount,
    bool IsComplete,
    bool IsEmpty
)
{
    public static BoxelProgress Unknown { get; } = new(0, 0, false, false);
}
