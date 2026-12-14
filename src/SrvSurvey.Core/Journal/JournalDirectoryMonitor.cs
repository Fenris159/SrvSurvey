using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SrvSurvey.Core.Journal;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The monitor is process-scoped and its poll gate may have in-flight waiters."
)]
public sealed partial class JournalDirectoryMonitor
{
    private const int StatusReadFailureReportThreshold = 2;

    private readonly string[] journalDirectories;
    private readonly string? targetFrontierId;
    private readonly Dictionary<string, JournalIdentityCacheEntry> journalIdentityCache;
    private readonly Dictionary<string, HashSet<(long ByteOffset, string RawJson)>> observedTextEvents;
    private readonly Func<string, CompanionFileStampReadResult> companionFileStampReader;
    private readonly Dictionary<string, string> companionFileStampErrors;
    private readonly Dictionary<string, string> configuredJournalSources;
    private readonly Func<string, FileStream> openJournalStream;
    private readonly JournalSwitchResume? switchResume;
    private readonly List<string> journalIdentityReadErrors = [];
    private readonly Queue<FileInfo> pendingSwitchCatchUpSessions = new();
    private readonly Dictionary<string, long> startupUnverifiedJournalLengths;
    private readonly HashSet<string> pendingUnresolvedCatchUpPaths;
    private readonly HashSet<string> pendingBoundaryCheckCatchUpPaths;
    private readonly SemaphoreSlim pollLock = new(1, 1);
    private string? currentJournalPath;
    private long currentJournalOffset;
    private bool firstPollRequiresBootstrap;
    private bool pollForcesBootstrapRead;
    private bool lastPollHasPendingLiveTail;
    private bool deferCompanionsOnCurrentPoll;
    private bool hasSelectedSwitchCatchUpSessions;
    private FileInfo? currentSessionPendingTailTarget;
    private string? previousJournalContentIdentity;
    private string? sourceOrderWitnessPath;
    private string sourceOrderWitness = string.Empty;
    private readonly Dictionary<string, int> currentJournalContentOccurrences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ResolvedPath, DateTime LastWriteTimeUtc)> resolvedDirectoryCache;
    private readonly CompanionSlot<EliteStatus> statusSlot = new(StatusFileReader.FileName, StatusFileReader.Parse);
    private readonly CompanionSlot<NavRouteSnapshot> navRouteSlot = new(
        NavRouteFileReader.FileName,
        NavRouteFileReader.Parse
    );
    private readonly CompanionSlot<CargoSnapshot> cargoSlot = new(CargoFileReader.FileName, CargoFileReader.Parse);
    private readonly CompanionSlot<ShipLockerSnapshot> shipLockerSlot = new(
        ShipLockerFileReader.FileName,
        ShipLockerFileReader.Parse
    );
    private readonly CompanionSlot<MarketSnapshot> marketSlot = new(MarketFileReader.FileName, MarketFileReader.Parse);
    private byte[] pendingJournalBytes = [];
    private int consecutiveStatusReadFailures;
    private bool statusReadFailureReported;
    private bool hasCompletedFirstPoll;
    private bool isAutomaticIdentityScanIncomplete;
    private bool isAwaitingCommanderIdentity;
    private bool lastReportedAwaitingCommanderIdentity;
    private bool isCompanionDirectorySuperseded;
    private bool lastReportedCompanionDirectorySuperseded;
    private string? lastReportedConfiguredJournalDirectory;
    private string? activeJournalDirectory;
    private string? lastDiscoveredNewestJournalPath;
    private ObservedJournalIdentity? newestIdentifiedJournal;
    private (string Path, long Length, DateTime LastWriteTimeUtc, bool IsShutdown)? newestJournalShutdownCache;

    /// <summary>Monitors a single journal directory for the selected commander.</summary>
    public JournalDirectoryMonitor(string journalDirectory, string? targetFrontierId = null)
        : this([journalDirectory], targetFrontierId, ReadCompanionFileStamp) { }

    /// <summary>Monitors the available journal directories for the selected commander.</summary>
    public JournalDirectoryMonitor(
        IReadOnlyList<string> journalDirectories,
        string? targetFrontierId = null,
        JournalSwitchResume? switchResume = null
    )
        : this(journalDirectories, targetFrontierId, ReadCompanionFileStamp, switchResume: switchResume) { }

    /// <summary>Monitors a directory with an injectable companion-file metadata reader.</summary>
    internal JournalDirectoryMonitor(
        string journalDirectory,
        string? targetFrontierId,
        Func<string, CompanionFileStampReadResult> companionFileStampReader
    )
        : this([journalDirectory], targetFrontierId, companionFileStampReader) { }

    /// <summary>Initializes commander selection and per-source chat-event tracking.</summary>
    internal JournalDirectoryMonitor(
        IReadOnlyList<string> journalDirectories,
        string? targetFrontierId,
        Func<string, CompanionFileStampReadResult> companionFileStampReader,
        Func<string, FileStream>? openJournalStream = null,
        JournalSwitchResume? switchResume = null
    )
    {
        ArgumentNullException.ThrowIfNull(journalDirectories);
        ArgumentNullException.ThrowIfNull(companionFileStampReader);
        StringComparer pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        this.journalDirectories = journalDirectories
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(pathComparer)
            .ToArray();
        if (this.journalDirectories.Length == 0)
        {
            throw new ArgumentException("At least one journal directory is required.", nameof(journalDirectories));
        }

        this.targetFrontierId = string.IsNullOrWhiteSpace(targetFrontierId) ? null : targetFrontierId.Trim();
        this.companionFileStampReader = companionFileStampReader;
        this.openJournalStream = openJournalStream ?? OpenJournalStream;
        this.switchResume = switchResume;
        journalIdentityCache = new Dictionary<string, JournalIdentityCacheEntry>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
        );
        observedTextEvents = new Dictionary<string, HashSet<(long ByteOffset, string RawJson)>>(pathComparer);
        configuredJournalSources = new Dictionary<string, string>(pathComparer);
        startupUnverifiedJournalLengths = new Dictionary<string, long>(pathComparer);
        pendingUnresolvedCatchUpPaths = new HashSet<string>(pathComparer);
        pendingBoundaryCheckCatchUpPaths = new HashSet<string>(pathComparer);
        companionFileStampErrors = new Dictionary<string, string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
        );
        resolvedDirectoryCache = new Dictionary<string, (string ResolvedPath, DateTime LastWriteTimeUtc)>(pathComparer);
    }

    private static FileStream OpenJournalStream(string path) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

    public event EventHandler<JournalEventEnvelope>? JournalEventReceived;

    public event EventHandler<EliteStatus>? StatusUpdated;

    public event EventHandler<NavRouteSnapshot>? NavRouteUpdated;

    public event EventHandler<CargoSnapshot>? CargoUpdated;

    public event EventHandler<MarketSnapshot>? MarketUpdated;

    public event EventHandler<string>? ReadError;

    public EliteStatus? CurrentStatus => statusSlot.Current;

    public NavRouteSnapshot? CurrentNavRoute => navRouteSlot.Current;

    public CargoSnapshot? CurrentCargo => cargoSlot.Current;

    public ShipLockerSnapshot? CurrentShipLocker => shipLockerSlot.Current;

    public MarketSnapshot? CurrentMarket => marketSlot.Current;

    public string? CurrentJournalPath => currentJournalPath;

    public JournalCheckpoint? CurrentCheckpoint =>
        currentJournalPath is null ? null : new JournalCheckpoint(currentJournalPath, currentJournalOffset);

    public IReadOnlyList<string> JournalDirectories => Array.AsReadOnly(journalDirectories);

    /// <summary>Serializes journal and companion reads so consumed cursors and emitted batches cannot race.</summary>
    public Task<JournalMonitorUpdate> PollAsync(CancellationToken cancellationToken = default) =>
        PollAsync(changeSignal: null, cancellationToken);

    /// <summary>Serializes journal and companion reads, using watcher hints to skip full folder enumeration when idle.</summary>
    public async Task<JournalMonitorUpdate> PollAsync(
        JournalDirectoryChangeSignal? changeSignal,
        CancellationToken cancellationToken = default
    )
    {
        await pollLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        JournalMonitorUpdate update;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool allowActiveJournalFastPath = false;
            if (changeSignal is not null)
            {
                bool needsFullDiscovery = changeSignal.ConsumeJournalDiscoveryHint(
                    currentJournalPath,
                    out bool watcherErrored
                );
                if (watcherErrored)
                {
                    resolvedDirectoryCache.Clear();
                }

                allowActiveJournalFastPath = !needsFullDiscovery;
            }

            // Once journal bytes are consumed, return the complete batch even if its caller is stopping.
            // The projection must be able to persist those observations before honoring cancellation.
            update = await PollLockedAsync(allowActiveJournalFastPath, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            pollLock.Release();
        }

        RaiseUpdateEvents(update);
        return update;
    }

    private async Task<JournalMonitorUpdate> PollLockedAsync(
        bool allowActiveJournalFastPath,
        CancellationToken cancellationToken
    )
    {
        if (!journalDirectories.Any(Directory.Exists))
        {
            throw new DirectoryNotFoundException(
                $"None of the journal folders exist: {string.Join(", ", journalDirectories)}"
            );
        }

        var events = new List<JournalEventEnvelope>();
        var errors = new List<string>();
        firstPollRequiresBootstrap = true;
        pollForcesBootstrapRead = false;
        lastPollHasPendingLiveTail = false;
        deferCompanionsOnCurrentPoll = false;
        newestIdentifiedJournal = null;
        bool journalReadSucceeded = await ReadJournalBatchAsync(
                events,
                errors,
                allowActiveJournalFastPath,
                cancellationToken
            )
            .ConfigureAwait(false);
        bool hasPendingCatchUpWork =
            lastPollHasPendingLiveTail
            || currentSessionPendingTailTarget is not null
            || pendingSwitchCatchUpSessions.Count > 0;
        // Defer companion snapshots until catch-up finishes (including after transient read errors)
        // and skip them when a newer journal from another or unidentified session owns the same folder.
        CompanionPollResults companions =
            hasPendingCatchUpWork || deferCompanionsOnCurrentPoll || isCompanionDirectorySuperseded
                ? default
                : await PollAllCompanionsAsync(errors, cancellationToken).ConfigureAwait(false);
        bool sessionContextChanged =
            isAwaitingCommanderIdentity != lastReportedAwaitingCommanderIdentity
            || isCompanionDirectorySuperseded != lastReportedCompanionDirectorySuperseded;
        string? configuredSource = currentJournalPath is null
            ? null
            : configuredJournalSources.GetValueOrDefault(currentJournalPath);

        bool isBootstrapRead = pollForcesBootstrapRead || (!hasCompletedFirstPoll && firstPollRequiresBootstrap);
        var update = new JournalMonitorUpdate(
            currentJournalPath,
            events,
            companions.Status,
            companions.NavRoute,
            companions.Cargo,
            companions.Market,
            errors,
            IsBootstrapRead: isBootstrapRead,
            ShipLocker: companions.ShipLocker
        )
        {
            StatusReadErrorRecovered = companions.StatusReadErrorRecovered,
            IsAwaitingCommanderIdentity = isAwaitingCommanderIdentity,
            IsCompanionDirectorySuperseded = isCompanionDirectorySuperseded,
            SessionContextChanged = sessionContextChanged,
            ConfiguredJournalDirectory = configuredSource,
            ConfiguredSourceChanged = !string.Equals(
                configuredSource,
                lastReportedConfiguredJournalDirectory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
            ),
            NewestIdentifiedJournal = newestIdentifiedJournal,
            HasPendingLiveTail = hasPendingCatchUpWork,
        };
        lastReportedAwaitingCommanderIdentity = isAwaitingCommanderIdentity;
        lastReportedCompanionDirectorySuperseded = isCompanionDirectorySuperseded;
        lastReportedConfiguredJournalDirectory = configuredSource;
        hasCompletedFirstPoll |= journalReadSucceeded;
        return update;
    }

    private async Task<bool> ReadJournalBatchAsync(
        List<JournalEventEnvelope> events,
        List<string> errors,
        bool allowActiveJournalFastPath,
        CancellationToken cancellationToken
    )
    {
        journalIdentityReadErrors.Clear();
        try
        {
            bool readSelectedJournal = await ReadLatestJournalAsync(
                    events,
                    errors,
                    allowActiveJournalFastPath,
                    cancellationToken
                )
                .ConfigureAwait(false);
            return readSelectedJournal || (switchResume is null && journalIdentityReadErrors.Count == 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cursors and chat dedup state already describe any consumed prefix.
            // Deliver that prefix even if the next part cannot currently be opened.
            errors.Add(exception.Message);
            return false;
        }
        finally
        {
            errors.AddRange(journalIdentityReadErrors.Except(errors, StringComparer.Ordinal));
        }
    }

    private async Task<bool> ReadLatestJournalAsync(
        List<JournalEventEnvelope> events,
        List<string> errors,
        bool allowActiveJournalFastPath,
        CancellationToken cancellationToken
    )
    {
        if (
            currentSessionPendingTailTarget is { } pendingTailTarget
            && await TryReadPendingTailTargetAsync(pendingTailTarget, events, errors, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            return true;
        }

        if (
            pendingSwitchCatchUpSessions.Count > 0
            && await TryReadNextSwitchCatchUpSessionAsync(events, errors, cancellationToken).ConfigureAwait(false)
        )
        {
            return true;
        }

        FileInfo? latestJournal = await FindLatestJournalAsync(allowActiveJournalFastPath, cancellationToken)
            .ConfigureAwait(false);
        if (
            pendingSwitchCatchUpSessions.Count > 0
            && await TryReadNextSwitchCatchUpSessionAsync(events, errors, cancellationToken).ConfigureAwait(false)
        )
        {
            return true;
        }

        if (latestJournal is null)
        {
            return false;
        }

        await ReadSessionJournalAsync(latestJournal, events, errors, cancellationToken).ConfigureAwait(false);
        if (lastPollHasPendingLiveTail)
        {
            currentSessionPendingTailTarget = latestJournal;
        }

        return true;
    }

    private async Task<bool> TryReadPendingTailTargetAsync(
        FileInfo pendingTailTarget,
        List<JournalEventEnvelope> events,
        List<string> errors,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await ReadSessionJournalAsync(pendingTailTarget, events, errors, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            currentSessionPendingTailTarget = null;
            errors.Add(exception.Message);
            if (events.Count > 0)
            {
                lastPollHasPendingLiveTail |= pendingSwitchCatchUpSessions.Count > 0;
                deferCompanionsOnCurrentPoll = true;
                return true;
            }

            return false;
        }

        currentSessionPendingTailTarget = null;
        if (pendingSwitchCatchUpSessions.Count > 0)
        {
            lastPollHasPendingLiveTail = true;
        }
        else
        {
            RefreshCompanionDirectoryOwnership(pendingTailTarget);
        }

        return true;
    }

    private async Task<bool> TryReadNextSwitchCatchUpSessionAsync(
        List<JournalEventEnvelope> events,
        List<string> errors,
        CancellationToken cancellationToken
    )
    {
        while (pendingSwitchCatchUpSessions.Count > 0)
        {
            FileInfo nextSession = pendingSwitchCatchUpSessions.Peek();
            try
            {
                await ReadSessionJournalAsync(nextSession, events, errors, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                if (HandleMissingCatchUpSession(nextSession, exception, events, errors))
                {
                    return true;
                }

                continue;
            }

            _ = pendingSwitchCatchUpSessions.Dequeue();
            if (lastPollHasPendingLiveTail)
            {
                currentSessionPendingTailTarget = nextSession;
            }

            if (pendingSwitchCatchUpSessions.Count > 0)
            {
                lastPollHasPendingLiveTail = true;
            }
            else if (!lastPollHasPendingLiveTail)
            {
                RefreshCompanionDirectoryOwnership(nextSession);
            }

            return true;
        }

        return false;
    }

    private bool HandleMissingCatchUpSession(
        FileInfo nextSession,
        Exception exception,
        List<JournalEventEnvelope> events,
        List<string> errors
    )
    {
        _ = pendingSwitchCatchUpSessions.Dequeue();
        if (switchResume is not null && !hasCompletedFirstPoll)
        {
            pendingBoundaryCheckCatchUpPaths.Add(nextSession.FullName);
        }

        errors.Add(exception.Message);
        if (events.Count == 0)
        {
            return false;
        }

        lastPollHasPendingLiveTail |= pendingSwitchCatchUpSessions.Count > 0;
        deferCompanionsOnCurrentPoll = true;
        return true;
    }

    private async Task ReadSessionJournalAsync(
        FileInfo sessionLatest,
        List<JournalEventEnvelope> events,
        List<string> errors,
        CancellationToken cancellationToken
    )
    {
        if (
            (!hasCompletedFirstPoll && switchResume is not null)
            || HasPendingSessionBoundary(sessionLatest)
            || (
                !PathsEqual(sessionLatest.FullName, currentJournalPath)
                && !await IsEarlierSessionPartAsync(sessionLatest, cancellationToken).ConfigureAwait(false)
            )
        )
        {
            await ReadSelectedPartsAsync(sessionLatest, events, errors, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await ReadJournalAppendAsync(events, errors, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<CompanionPollResults> PollAllCompanionsAsync(
        List<string> errors,
        CancellationToken cancellationToken
    )
    {
        string companionDirectory = GetCompanionDirectory();
        StatusCompanionPollResult status = await PollStatusCompanionAsync(companionDirectory, errors, cancellationToken)
            .ConfigureAwait(false);
        NavRouteSnapshot? navRoute = await PollCompanionAsync(
                navRouteSlot,
                companionDirectory,
                errors,
                cancellationToken
            )
            .ConfigureAwait(false);
        CargoSnapshot? cargo = await PollCompanionAsync(cargoSlot, companionDirectory, errors, cancellationToken)
            .ConfigureAwait(false);
        ShipLockerSnapshot? shipLocker = await PollCompanionAsync(
                shipLockerSlot,
                companionDirectory,
                errors,
                cancellationToken
            )
            .ConfigureAwait(false);
        MarketSnapshot? market = await PollCompanionAsync(marketSlot, companionDirectory, errors, cancellationToken)
            .ConfigureAwait(false);
        return new CompanionPollResults(status.Status, navRoute, cargo, shipLocker, market, status.ReadErrorRecovered);
    }

    private void RaiseUpdateEvents(JournalMonitorUpdate update)
    {
        RaiseJournalEvents(update.JournalEvents);
        RaiseIfPresent(update.Status, StatusUpdated);
        RaiseIfPresent(update.NavRoute, NavRouteUpdated);
        RaiseIfPresent(update.Cargo, CargoUpdated);
        RaiseIfPresent(update.Market, MarketUpdated);
        RaiseErrors(update.Errors);
    }

    private void RaiseJournalEvents(IReadOnlyList<JournalEventEnvelope> journalEvents)
    {
        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            JournalEventReceived?.Invoke(this, journalEvent);
        }
    }

    private void RaiseErrors(IReadOnlyList<string> errors)
    {
        foreach (string error in errors)
        {
            ReadError?.Invoke(this, error);
        }
    }

    private void RaiseIfPresent<T>(T? value, EventHandler<T>? handler)
        where T : class
    {
        if (value is not null)
        {
            handler?.Invoke(this, value);
        }
    }

    private readonly record struct CompanionPollResults(
        EliteStatus? Status,
        NavRouteSnapshot? NavRoute,
        CargoSnapshot? Cargo,
        ShipLockerSnapshot? ShipLocker,
        MarketSnapshot? Market,
        bool StatusReadErrorRecovered
    );

    public async Task RunAsync(TimeSpan? pollingInterval = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TimeSpan interval = pollingInterval ?? TimeSpan.FromMilliseconds(250);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pollingInterval),
                "The polling interval must be greater than zero."
            );
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await PollAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ReadError?.Invoke(this, exception.Message);
            }

            await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Selects the commander's newest physical journal without treating folder aliases as separate sources.</summary>
    private async Task<FileInfo?> FindLatestJournalAsync(
        bool allowActiveJournalFastPath,
        CancellationToken cancellationToken
    )
    {
        newestIdentifiedJournal = null;
        if (allowActiveJournalFastPath && TryGetFastPathActiveJournal(out FileInfo? activeJournal))
        {
            string? frontierId = await ReadFrontierIdAsync(activeJournal!, cancellationToken).ConfigureAwait(false);
            if (targetFrontierId is null || MatchesTargetFrontierId(frontierId))
            {
                await RecordNewestIdentifiedJournalAsync(activeJournal!, frontierId, cancellationToken)
                    .ConfigureAwait(false);
                return activeJournal;
            }
        }

        configuredJournalSources.Clear();
        FileInfo[] journals = EnumerateSortedJournals();
        lastDiscoveredNewestJournalPath = journals.Length > 0 ? journals[0].FullName : null;
        // Bootstrap Automatic from the last identified commander when a newer
        // menu-only journal exists. Subsequent polls follow the newest journal
        // so a later login can switch commanders without a saved preference.
        if (ShouldSelectNewestAutomaticJournal(journals))
        {
            return await SelectNewestAutomaticJournalAsync(journals, cancellationToken).ConfigureAwait(false);
        }

        if (targetFrontierId is not null && !hasSelectedSwitchCatchUpSessions && switchResume is not null)
        {
            return await SelectSwitchCatchUpSessionAsync(journals, cancellationToken).ConfigureAwait(false);
        }

        if (targetFrontierId is not null && pendingUnresolvedCatchUpPaths.Count > 0)
        {
            return await SelectUnresolvedCatchUpSessionAsync(journals, cancellationToken).ConfigureAwait(false);
        }

        return await ScanJournalsForMatchingCommanderAsync(journals, cancellationToken).ConfigureAwait(false);
    }

    private bool TryGetFastPathActiveJournal(out FileInfo? activeJournal)
    {
        activeJournal = null;
        if (
            !hasCompletedFirstPoll
            || currentJournalPath is null
            || !PathsEqual(currentJournalPath, lastDiscoveredNewestJournalPath)
            || HasPendingDiscoveryState()
        )
        {
            return false;
        }

        var candidate = new FileInfo(currentJournalPath);
        if (!candidate.Exists)
        {
            return false;
        }

        activeJournal = candidate;
        return true;
    }

    private bool HasPendingDiscoveryState() =>
        isAutomaticIdentityScanIncomplete
        || isAwaitingCommanderIdentity
        || isCompanionDirectorySuperseded
        || pendingUnresolvedCatchUpPaths.Count > 0
        || startupUnverifiedJournalLengths.Count > 0
        || pendingBoundaryCheckCatchUpPaths.Count > 0;

    private bool ShouldSelectNewestAutomaticJournal(FileInfo[] journals) =>
        targetFrontierId is null
        && ((hasCompletedFirstPoll && !isAutomaticIdentityScanIncomplete) || journals.Length < 2);

    private async Task<FileInfo?> SelectNewestAutomaticJournalAsync(
        FileInfo[] journals,
        CancellationToken cancellationToken
    )
    {
        isAwaitingCommanderIdentity = false;
        isCompanionDirectorySuperseded = false;
        FileInfo? newest = journals.FirstOrDefault();
        if (newest is not null)
        {
            string? frontierId = await ReadFrontierIdAsync(newest, cancellationToken).ConfigureAwait(false);
            await RecordNewestIdentifiedJournalAsync(newest, frontierId, cancellationToken).ConfigureAwait(false);
        }

        return newest;
    }

    private async Task<FileInfo?> ScanJournalsForMatchingCommanderAsync(
        FileInfo[] journals,
        CancellationToken cancellationToken
    )
    {
        string? newestFrontierId = null;
        for (int index = 0; index < journals.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileInfo journal = journals[index];
            int identityErrorsBefore = journalIdentityReadErrors.Count;
            string? frontierId = await ReadFrontierIdAsync(journal, cancellationToken).ConfigureAwait(false);
            if (index == 0)
            {
                newestFrontierId = frontierId;
                await RecordNewestIdentifiedJournalAsync(journal, frontierId, cancellationToken).ConfigureAwait(false);
            }

            if (journalIdentityReadErrors.Count > identityErrorsBefore)
            {
                RecordStartupUnverifiedJournalIfNeeded(journal);
                continue;
            }

            if (MatchesTargetFrontierId(frontierId))
            {
                isAutomaticIdentityScanIncomplete = false;
                isAwaitingCommanderIdentity = index > 0 && newestFrontierId is null;
                isCompanionDirectorySuperseded = IsDirectorySupersededByNewerJournal(journals, journal);
                return journal;
            }

            startupUnverifiedJournalLengths.Remove(journal.FullName);
        }

        isAutomaticIdentityScanIncomplete = targetFrontierId is null && journals.Length > 0;
        isAwaitingCommanderIdentity = targetFrontierId is not null && journals.Length > 0 && newestFrontierId is null;
        FileInfo? fallback = targetFrontierId is null ? journals.FirstOrDefault() : null;
        isCompanionDirectorySuperseded = IsDirectorySupersededByNewerJournal(journals, fallback);
        return fallback;
    }

    private FileInfo[] EnumerateSortedJournals() =>
        journalDirectories
            .Where(Directory.Exists)
            .SelectMany(EnumerateJournalFiles)
            .DistinctBy(
                file => file.FullName,
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
            )
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal)
            .ThenByDescending(file => file.FullName, StringComparer.Ordinal)
            .ToArray();

    private void RefreshCompanionDirectoryOwnership(FileInfo? selectedJournal)
    {
        FileInfo[] journals = EnumerateSortedJournals();
        lastDiscoveredNewestJournalPath = journals.Length > 0 ? journals[0].FullName : null;
        isCompanionDirectorySuperseded = IsDirectorySupersededByNewerJournal(journals, selectedJournal);
    }

    private bool IsDirectorySupersededByNewerJournal(FileInfo[] journals, FileInfo? selectedJournal)
    {
        string? selectedDirectory = selectedJournal?.DirectoryName ?? activeJournalDirectory ?? journalDirectories[0];
        if (string.IsNullOrWhiteSpace(selectedDirectory))
        {
            return false;
        }

        foreach (FileInfo journal in journals)
        {
            if (!PathsEqual(journal.DirectoryName ?? string.Empty, selectedDirectory))
            {
                continue;
            }

            return selectedJournal is null || !PathsEqual(journal.FullName, selectedJournal.FullName);
        }

        return false;
    }

    private async Task RecordNewestIdentifiedJournalAsync(
        FileInfo journal,
        string? frontierId,
        CancellationToken cancellationToken
    )
    {
        if (frontierId is null)
        {
            return;
        }

        if (targetFrontierId is not null && MatchesTargetFrontierId(frontierId))
        {
            newestIdentifiedJournal = new ObservedJournalIdentity(
                journal.FullName,
                frontierId,
                journal.Length,
                journal.LastWriteTimeUtc
            );
            return;
        }

        bool? endedWithShutdown = await ReadJournalEndedWithShutdownAsync(journal, cancellationToken)
            .ConfigureAwait(false);
        if (endedWithShutdown is null)
        {
            return;
        }

        newestIdentifiedJournal = new ObservedJournalIdentity(
            journal.FullName,
            frontierId,
            journal.Length,
            journal.LastWriteTimeUtc,
            endedWithShutdown.Value
        );
    }

    private async Task<bool?> ReadJournalEndedWithShutdownAsync(FileInfo journal, CancellationToken cancellationToken)
    {
        const long tailScanBytes = 8192;
        if (
            newestJournalShutdownCache is { } cached
            && string.Equals(
                cached.Path,
                journal.FullName,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
            )
            && cached.Length == journal.Length
            && cached.LastWriteTimeUtc == journal.LastWriteTimeUtc
        )
        {
            return cached.IsShutdown;
        }

        try
        {
            await using FileStream stream = openJournalStream(journal.FullName);
            bool skipPartialFirstLine = stream.Length > tailScanBytes;
            if (skipPartialFirstLine)
            {
                stream.Seek(-tailScanBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            if (skipPartialFirstLine)
            {
                _ = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }

            string? lastEventName = null;
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (
                    JournalEventEnvelope.TryParse(line, out JournalEventEnvelope? journalEvent, out _)
                    && journalEvent is not null
                )
                {
                    lastEventName = journalEvent.EventName;
                }
            }

            bool isShutdown = string.Equals(lastEventName, "Shutdown", StringComparison.Ordinal);
            newestJournalShutdownCache = (journal.FullName, journal.Length, journal.LastWriteTimeUtc, isShutdown);
            return isShutdown;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool MatchesTargetFrontierId(string? frontierId) =>
        targetFrontierId is null
            ? !string.IsNullOrWhiteSpace(frontierId)
            : string.Equals(frontierId, targetFrontierId, StringComparison.OrdinalIgnoreCase);

    private async Task<JournalIdentityCacheEntry?> ReadJournalIdentityAsync(
        FileInfo journal,
        CancellationToken cancellationToken
    )
    {
        journal.Refresh();
        if (
            journalIdentityCache.TryGetValue(journal.FullName, out JournalIdentityCacheEntry? cached)
            && cached.Length == journal.Length
            && cached.LastWriteTimeUtc == journal.LastWriteTimeUtc
        )
        {
            return cached;
        }

        long length = journal.Length;
        DateTime modified = journal.LastWriteTimeUtc;
        (string? frontierId, JournalEventEnvelope? header, DateTimeOffset? earliestTimestampUtc, bool readFailed) =
            await ScanJournalIdentityLinesAsync(journal.FullName, cancellationToken).ConfigureAwait(false);
        if (readFailed)
        {
            return null;
        }

        var identity = new JournalIdentityCacheEntry(
            length,
            modified,
            frontierId,
            JournalFilePart.Read(journal.FullName, header),
            earliestTimestampUtc
        );
        journalIdentityCache[journal.FullName] = identity;
        return identity;
    }

    private async Task<(
        string? FrontierId,
        JournalEventEnvelope? Header,
        DateTimeOffset? EarliestTimestampUtc,
        bool ReadFailed
    )> ScanJournalIdentityLinesAsync(string journalPath, CancellationToken cancellationToken)
    {
        string? frontierId = null;
        JournalEventEnvelope? header = null;
        DateTimeOffset? earliestTimestampUtc = null;
        try
        {
            await using FileStream stream = openJournalStream(journalPath);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (
                    !JournalEventEnvelope.TryParse(line, out JournalEventEnvelope? journalEvent, out _)
                    || journalEvent is null
                )
                {
                    continue;
                }

                earliestTimestampUtc = MinTimestamp(earliestTimestampUtc, journalEvent.Timestamp);
                if (journalEvent.EventName == "Fileheader")
                {
                    header ??= journalEvent;
                }

                frontierId = ReadDeclaredFrontierId(journalEvent);
                if (frontierId is not null)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            journalIdentityReadErrors.Add(exception.Message);
            return (null, null, null, true);
        }

        return (frontierId, header, earliestTimestampUtc, false);
    }

    private static DateTimeOffset? MinTimestamp(DateTimeOffset? current, DateTimeOffset? candidate) =>
        candidate is null || (current is not null && candidate.Value >= current.Value) ? current : candidate;

    /// <summary>Enumerates physical journal paths so Steam aliases share one cursor and command history.</summary>
    private FileInfo[] EnumerateJournalFiles(string journalDirectory)
    {
        if (!Directory.Exists(journalDirectory))
        {
            resolvedDirectoryCache.Remove(journalDirectory);
            return [];
        }

        try
        {
            FileInfo[] files = new DirectoryInfo(ResolveJournalDirectoryCached(journalDirectory))
                .EnumerateFiles("Journal.*.log", SearchOption.TopDirectoryOnly)
                .ToArray();
            foreach (FileInfo file in files)
            {
                configuredJournalSources.TryAdd(file.FullName, journalDirectory);
            }
            return files;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            resolvedDirectoryCache.Remove(journalDirectory);
            return [];
        }
    }

    private string ResolveJournalDirectoryCached(string journalDirectory)
    {
        DateTime lastWriteTimeUtc = Directory.GetLastWriteTimeUtc(journalDirectory);
        if (
            resolvedDirectoryCache.TryGetValue(
                journalDirectory,
                out (string ResolvedPath, DateTime LastWriteTimeUtc) cached
            )
            && cached.LastWriteTimeUtc == lastWriteTimeUtc
        )
        {
            return cached.ResolvedPath;
        }

        string resolved = ResolveJournalDirectory(journalDirectory);
        resolvedDirectoryCache[journalDirectory] = (resolved, lastWriteTimeUtc);
        return resolved;
    }

    /// <summary>Resolves directory links in every path component, including links above the journal folder.</summary>
    internal static string ResolveJournalDirectory(string journalDirectory)
    {
        string fullPath = Path.GetFullPath(journalDirectory);
        string root = Path.GetPathRoot(fullPath)!;
        string resolved = root;
        foreach (
            string component in fullPath[root.Length..]
                .Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                    StringSplitOptions.RemoveEmptyEntries
                )
        )
        {
            var directory = new DirectoryInfo(Path.Combine(resolved, component));
            resolved = directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName;
        }

        return resolved;
    }

    private void EnsureSourceOrderWitness(string journalPath)
    {
        if (!string.Equals(sourceOrderWitnessPath, journalPath, StringComparison.Ordinal))
        {
            sourceOrderWitnessPath = journalPath;
            sourceOrderWitness = "live:" + Guid.NewGuid().ToString("N");
        }
    }

    private void ResetOffsetIfTruncated(long streamLength)
    {
        if (streamLength < currentJournalOffset)
        {
            currentJournalOffset = 0;
            currentJournalContentOccurrences.Clear();
            previousJournalContentIdentity = null;
            sourceOrderWitness = "live:" + Guid.NewGuid().ToString("N");
            pendingJournalBytes = [];
        }
    }

    /// <summary>Reads appended bytes and preserves line offsets so rereads cannot repeat chat commands.</summary>
    private async Task ReadJournalAppendAsync(
        List<JournalEventEnvelope> events,
        List<string> errors,
        CancellationToken cancellationToken,
        long? maxByteOffset = null
    )
    {
        if (currentJournalPath is null)
        {
            return;
        }

        EnsureSourceOrderWitness(currentJournalPath);

        var fileInfo = new FileInfo(currentJournalPath);
        if (fileInfo.Exists && fileInfo.Length == currentJournalOffset)
        {
            return;
        }

        await using FileStream stream = openJournalStream(currentJournalPath);
        ResetOffsetIfTruncated(stream.Length);

        stream.Position = currentJournalOffset;
        using var appendedBytes = new MemoryStream();
        if (maxByteOffset is { } limit)
        {
            long targetOffset = Math.Min(limit, stream.Length);
            await CopyUpToAsync(
                    stream,
                    appendedBytes,
                    Math.Max(0, targetOffset - currentJournalOffset),
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (stream.Position < stream.Length)
            {
                lastPollHasPendingLiveTail = true;
            }
        }
        else
        {
            await stream.CopyToAsync(appendedBytes, cancellationToken).ConfigureAwait(false);
        }
        currentJournalOffset = stream.Position;
        if (appendedBytes.Length == 0)
        {
            return;
        }

        byte[] appended = appendedBytes.ToArray();
        long combinedOffset = currentJournalOffset - appended.Length - pendingJournalBytes.Length;
        byte[] combined = new byte[pendingJournalBytes.Length + appended.Length];
        Buffer.BlockCopy(pendingJournalBytes, 0, combined, 0, pendingJournalBytes.Length);
        Buffer.BlockCopy(appended, 0, combined, pendingJournalBytes.Length, appended.Length);

        int eventStart = events.Count;
        int lineStart = 0;
        for (int index = 0; index < combined.Length; index++)
        {
            if (combined[index] != (byte)'\n')
            {
                continue;
            }

            int lineLength = index - lineStart;
            if (lineLength > 0 && combined[index - 1] == (byte)'\r')
            {
                lineLength--;
            }

            ParseLine(combined.AsSpan(lineStart, lineLength), combinedOffset + lineStart, events, errors);
            lineStart = index + 1;
        }

        JournalSourceOrdering.Attach(events, eventStart, currentJournalContentOccurrences, sourceOrderWitness);
        pendingJournalBytes = combined[lineStart..];
    }

    private static async Task CopyUpToAsync(
        Stream source,
        Stream destination,
        long byteCount,
        CancellationToken cancellationToken
    )
    {
        if (byteCount <= 0)
        {
            return;
        }

        byte[] buffer = new byte[Math.Min(16 * 1024, byteCount)];
        long remaining = byteCount;
        while (remaining > 0)
        {
            int read = await source
                .ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            remaining -= read;
        }
    }

    /// <summary>Finishes the previous source's pending line while retaining its original byte offset.</summary>
    private void FlushPendingLine(List<JournalEventEnvelope> events, List<string> errors)
    {
        if (pendingJournalBytes.Length > 0)
        {
            int eventStart = events.Count;
            ParseLine(pendingJournalBytes, currentJournalOffset - pendingJournalBytes.Length, events, errors);
            JournalSourceOrdering.Attach(events, eventStart, currentJournalContentOccurrences, sourceOrderWitness);
            pendingJournalBytes = [];
        }
    }

    /// <summary>Parses a journal line and emits each source chat entry only once during this monitor's lifetime.</summary>
    private void ParseLine(
        ReadOnlySpan<byte> lineBytes,
        long byteOffset,
        List<JournalEventEnvelope> events,
        List<string> errors
    )
    {
        if (!lineBytes.IsEmpty && lineBytes[^1] == (byte)'\r')
        {
            lineBytes = lineBytes[..^1];
        }

        if (lineBytes.IsEmpty)
        {
            return;
        }

        string line;
        try
        {
            line = new UTF8Encoding(false, true).GetString(lineBytes);
        }
        catch (DecoderFallbackException exception)
        {
            errors.Add($"A journal line was not valid UTF-8: {exception.Message}");
            return;
        }

        if (
            JournalEventEnvelope.TryParse(line, out JournalEventEnvelope? journalEvent, out string? error)
            && journalEvent is not null
        )
        {
            journalEvent = journalEvent with
            {
                SourcePreviousContentIdentity = previousJournalContentIdentity,
                SourceRecordIdentity =
                    Path.GetFileName(currentJournalPath) + ":" + byteOffset.ToString(CultureInfo.InvariantCulture),
                SourceJournalPath = currentJournalPath,
                IsVerifiedJournalContinuation = currentJournalIsContinuation,
                SourceContentIdentity = journalEvent.CaptureContentIdentity(
                    Path.GetFileName(currentJournalPath)!,
                    currentJournalContentOccurrences
                ),
            };
            previousJournalContentIdentity = journalEvent.SourceContentIdentity;
            if (currentJournalIsContinuation && journalEvent.EventName == "Fileheader")
            {
                return;
            }
            if (journalEvent.EventName != "SendText" || RememberTextEvent(byteOffset, journalEvent.RawJson))
            {
                events.Add(journalEvent);
            }
        }
        else if (error is not null)
        {
            errors.Add($"A journal line could not be parsed: {error}");
        }
    }

    /// <summary>Tracks file, line offset, and content without conflating newly sent identical commands.</summary>
    private bool RememberTextEvent(long byteOffset, string rawJson)
    {
        if (
            !observedTextEvents.TryGetValue(
                currentJournalPath!,
                out HashSet<(long ByteOffset, string RawJson)>? entries
            )
        )
        {
            entries = [];
            observedTextEvents.Add(currentJournalPath!, entries);
        }

        return entries.Add((byteOffset, rawJson));
    }

    private static bool PathsEqual(string first, string? second)
    {
        return second is not null
            && string.Equals(
                Path.GetFullPath(first),
                Path.GetFullPath(second),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
            );
    }

    private sealed record JournalIdentityCacheEntry(
        long Length,
        DateTime LastWriteTimeUtc,
        string? FrontierId,
        JournalFilePart? Part,
        DateTimeOffset? EarliestTimestampUtc = null
    );

    private async Task<StatusCompanionPollResult> PollStatusCompanionAsync(
        string companionDirectory,
        List<string> errors,
        CancellationToken cancellationToken
    )
    {
        EliteStatus? status = null;
        bool readErrorRecovered = false;
        string statusPath = Path.Combine(companionDirectory, statusSlot.FileName);
        CompanionFileStampState statusStampState = GetCompanionFileStamp(
            statusPath,
            errors,
            out CompanionFileStamp nextStatusFileStamp
        );
        if (statusStampState == CompanionFileStampState.Available && nextStatusFileStamp != statusSlot.FileStamp)
        {
            CompanionReadOutcome<EliteStatus> statusResult = await CompanionFileReader
                .ReadAsync(statusPath, statusSlot.Parse, statusSlot.ContentHash, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (statusResult.IsUnchanged)
            {
                readErrorRecovered = ResetStatusReadFailure();
                statusSlot.FileStamp = nextStatusFileStamp;
            }
            else if (statusResult.Value is not null && statusResult.ContentHash is not null)
            {
                readErrorRecovered = ResetStatusReadFailure();
                statusSlot.FileStamp = nextStatusFileStamp;
                statusSlot.ContentHash = statusResult.ContentHash;
                statusSlot.Current = statusResult.Value;
                status = statusResult.Value;
            }
            else if (statusResult.Error is not null)
            {
                // Retry restored content even if its metadata matches the last
                // successful read, while retaining that read's status and hash.
                statusSlot.FileStamp = null;
                consecutiveStatusReadFailures++;
                if (consecutiveStatusReadFailures >= StatusReadFailureReportThreshold && !statusReadFailureReported)
                {
                    statusReadFailureReported = true;
                    errors.Add(statusResult.Error);
                }
            }
        }
        else if (statusStampState == CompanionFileStampState.Error)
        {
            // Metadata errors are already reported by GetCompanionFileStamp.
            // Retry the last snapshot and signal recovery after a successful read.
            statusSlot.FileStamp = null;
            statusReadFailureReported = true;
        }
        else if (statusStampState == CompanionFileStampState.Missing)
        {
            statusSlot.FileStamp = null;
        }

        return new StatusCompanionPollResult(status, readErrorRecovered);
    }

    private bool ResetStatusReadFailure()
    {
        bool wasReported = statusReadFailureReported;
        consecutiveStatusReadFailures = 0;
        statusReadFailureReported = false;
        return wasReported;
    }

    private readonly record struct StatusCompanionPollResult(EliteStatus? Status, bool ReadErrorRecovered);

    private async Task<T?> PollCompanionAsync<T>(
        CompanionSlot<T> slot,
        string companionDirectory,
        List<string> errors,
        CancellationToken cancellationToken
    )
        where T : class
    {
        string path = Path.Combine(companionDirectory, slot.FileName);
        CompanionFileStampState stampState = GetCompanionFileStamp(path, errors, out CompanionFileStamp nextStamp);
        if (stampState == CompanionFileStampState.Available && nextStamp != slot.FileStamp)
        {
            CompanionReadOutcome<T> result = await CompanionFileReader
                .ReadAsync(path, slot.Parse, slot.ContentHash, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (result.IsUnchanged)
            {
                slot.FileStamp = nextStamp;
                return null;
            }

            if (result.Value is not null && result.ContentHash is not null)
            {
                slot.FileStamp = nextStamp;
                slot.ContentHash = result.ContentHash;
                slot.Current = result.Value;
                return result.Value;
            }

            if (result.Error is not null)
            {
                errors.Add(result.Error);
            }
        }
        else if (stampState == CompanionFileStampState.Missing)
        {
            slot.FileStamp = null;
        }

        return null;
    }

    private sealed class CompanionSlot<T>(string fileName, CompanionPayloadParser<T> parse)
        where T : class
    {
        public string FileName { get; } = fileName;

        public CompanionPayloadParser<T> Parse { get; } = parse;

        public CompanionFileStamp? FileStamp { get; set; }

        public string? ContentHash { get; set; }

        public T? Current { get; set; }

        public void Reset()
        {
            FileStamp = null;
            ContentHash = null;
            Current = null;
        }
    }

    private string GetCompanionDirectory()
    {
        return activeJournalDirectory ?? journalDirectories.FirstOrDefault(Directory.Exists) ?? journalDirectories[0];
    }

    private void SetActiveJournalDirectory(string? journalDirectory)
    {
        if (journalDirectory is null || PathsEqual(journalDirectory, activeJournalDirectory))
        {
            return;
        }

        activeJournalDirectory = journalDirectory;
        statusSlot.Reset();
        navRouteSlot.Reset();
        cargoSlot.Reset();
        shipLockerSlot.Reset();
        marketSlot.Reset();
        ResetStatusReadFailure();
        companionFileStampErrors.Clear();
    }

    private CompanionFileStampState GetCompanionFileStamp(
        string path,
        List<string> errors,
        out CompanionFileStamp stamp
    )
    {
        CompanionFileStampReadResult result = companionFileStampReader(path);
        if (result.Error is not null)
        {
            stamp = default;
            if (
                !companionFileStampErrors.TryGetValue(path, out string? previousError)
                || !string.Equals(previousError, result.Error, StringComparison.Ordinal)
            )
            {
                companionFileStampErrors[path] = result.Error;
                errors.Add(result.Error);
            }

            return CompanionFileStampState.Error;
        }

        companionFileStampErrors.Remove(path);
        if (result.Stamp is not { } availableStamp)
        {
            stamp = default;
            return CompanionFileStampState.Missing;
        }

        stamp = availableStamp;
        return CompanionFileStampState.Available;
    }

    private static CompanionFileStampReadResult ReadCompanionFileStamp(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return default;
            }

            return new CompanionFileStampReadResult(
                new CompanionFileStamp(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc),
                Error: null
            );
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new CompanionFileStampReadResult(
                Stamp: null,
                $"The metadata for {Path.GetFileName(path)} could not be read: " + exception.Message
            );
        }
    }

    private enum CompanionFileStampState
    {
        Missing,
        Available,
        Error,
    }

    internal readonly record struct CompanionFileStamp(
        long Length,
        DateTime LastWriteTimeUtc,
        DateTime CreationTimeUtc
    );

    internal readonly record struct CompanionFileStampReadResult(CompanionFileStamp? Stamp, string? Error);
}

public sealed record JournalMonitorUpdate(
    string? JournalPath,
    IReadOnlyList<JournalEventEnvelope> JournalEvents,
    EliteStatus? Status,
    NavRouteSnapshot? NavRoute,
    CargoSnapshot? Cargo,
    MarketSnapshot? Market,
    IReadOnlyList<string> Errors,
    bool IsBootstrapRead,
    ShipLockerSnapshot? ShipLocker = null
)
{
    /// <summary>The selected journal's configured source, retaining its Wine profile when physical files are linked.</summary>
    public string? ConfiguredJournalDirectory { get; init; }

    public bool StatusReadErrorRecovered { get; init; }

    public bool IsAwaitingCommanderIdentity { get; init; }

    /// <summary>True when a newer journal from another or unidentified session owns the selected journal's directory.</summary>
    public bool IsCompanionDirectorySuperseded { get; init; }

    public bool SessionContextChanged { get; init; }

    public bool ConfiguredSourceChanged { get; init; }

    /// <summary>The newest journal across monitored folders when it already declares a commander Frontier ID.</summary>
    public ObservedJournalIdentity? NewestIdentifiedJournal { get; init; }

    /// <summary>True when a commander-switch bootstrap stopped at a persisted checkpoint and unread live tail bytes remain.</summary>
    public bool HasPendingLiveTail { get; init; }

    public bool HasChanges =>
        IsBootstrapRead
        || JournalEvents.Count > 0
        || Status is not null
        || NavRoute is not null
        || Cargo is not null
        || ShipLocker is not null
        || Market is not null
        || Errors.Count > 0
        || StatusReadErrorRecovered
        || SessionContextChanged
        || ConfiguredSourceChanged;
}

/// <summary>Snapshot of the newest journal file that has already declared a commander identity.</summary>
public sealed record ObservedJournalIdentity(
    string JournalPath,
    string FrontierId,
    long Length,
    DateTime LastWriteTimeUtc,
    bool IsShutdown = false
);

/// <summary>Exact consumed journal file and byte offset for a commander session.</summary>
public sealed record JournalCheckpoint(string JournalPath, long ByteOffset);

/// <summary>Captures the journal directories and file sizes that already existed before live monitoring began.</summary>
public sealed class JournalBaselineSnapshot
{
    private readonly HashSet<string> scannedDirectories;
    private readonly Dictionary<string, long> fileLengths;

    public JournalBaselineSnapshot(
        IEnumerable<string> scannedDirectories,
        IEnumerable<KeyValuePair<string, long>> fileLengths,
        DateTimeOffset? capturedAtUtc = null
    )
    {
        ArgumentNullException.ThrowIfNull(scannedDirectories);
        ArgumentNullException.ThrowIfNull(fileLengths);
        CapturedAtUtc = capturedAtUtc ?? DateTimeOffset.UtcNow;
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var resolvedDirectories = new Dictionary<string, string>(comparer);
        this.scannedDirectories = new HashSet<string>(
            scannedDirectories
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => ResolveDirectoryCached(path, resolvedDirectories)),
            comparer
        );
        this.fileLengths = new Dictionary<string, long>(comparer);
        foreach (KeyValuePair<string, long> entry in fileLengths)
        {
            if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value >= 0)
            {
                string resolved = ResolveFilePathCached(entry.Key, resolvedDirectories);
                this.fileLengths[resolved] = Math.Max(this.fileLengths.GetValueOrDefault(resolved), entry.Value);
            }
        }
    }

    private JournalBaselineSnapshot(
        HashSet<string> scannedDirectories,
        Dictionary<string, long> fileLengths,
        DateTimeOffset capturedAtUtc
    )
    {
        this.scannedDirectories = scannedDirectories;
        this.fileLengths = fileLengths;
        CapturedAtUtc = capturedAtUtc;
    }

    public DateTimeOffset CapturedAtUtc { get; }

    public IReadOnlySet<string> ScannedDirectories => scannedDirectories;

    public IReadOnlyDictionary<string, long> FileLengths => fileLengths;

    /// <summary>Snapshots existing Journal.*.log lengths across the currently accessible directories.</summary>
    public static JournalBaselineSnapshot Capture(
        IEnumerable<string> journalDirectories,
        DateTimeOffset? capturedAtUtc = null
    )
    {
        ArgumentNullException.ThrowIfNull(journalDirectories);
        DateTimeOffset capturedAt = capturedAtUtc ?? DateTimeOffset.UtcNow;
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var scanned = new HashSet<string>(comparer);
        var lengths = new Dictionary<string, long>(comparer);
        foreach (string directory in journalDirectories.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            string resolvedDirectory = JournalDirectoryMonitor.ResolveJournalDirectory(directory);
            if (!Directory.Exists(resolvedDirectory) || !scanned.Add(resolvedDirectory))
            {
                continue;
            }

            try
            {
                foreach (
                    FileInfo file in new DirectoryInfo(resolvedDirectory).EnumerateFiles(
                        "Journal.*.log",
                        SearchOption.TopDirectoryOnly
                    )
                )
                {
                    lengths[file.FullName] = Math.Max(lengths.GetValueOrDefault(file.FullName), file.Length);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                scanned.Remove(resolvedDirectory);
            }
        }

        return new JournalBaselineSnapshot(scanned, lengths, capturedAt);
    }

    /// <summary>Returns a copy with an additional confirmed historical boundary length recorded for a journal file.</summary>
    public JournalBaselineSnapshot WithFloor(string journalPath, long byteLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(journalPath);
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var updated = new Dictionary<string, long>(fileLengths, comparer);
        string resolved = ResolveFilePath(journalPath);
        long clamped = Math.Max(0, byteLength);
        updated[resolved] = Math.Max(updated.GetValueOrDefault(resolved), clamped);
        return new JournalBaselineSnapshot(new HashSet<string>(scannedDirectories, comparer), updated, CapturedAtUtc);
    }

    internal bool IsDirectoryScanned(string? directoryPath) =>
        !string.IsNullOrWhiteSpace(directoryPath)
        && (
            scannedDirectories.Contains(directoryPath)
            || scannedDirectories.Contains(JournalDirectoryMonitor.ResolveJournalDirectory(directoryPath))
        );

    internal bool TryGetLength(string journalPath, out long byteLength) =>
        fileLengths.TryGetValue(journalPath, out byteLength)
        || fileLengths.TryGetValue(ResolveFilePath(journalPath), out byteLength);

    internal static string ResolveFilePath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        return string.IsNullOrEmpty(directory)
            ? fullPath
            : Path.Combine(JournalDirectoryMonitor.ResolveJournalDirectory(directory), Path.GetFileName(fullPath));
    }

    private static string ResolveDirectoryCached(string path, Dictionary<string, string> cache)
    {
        string fullPath = Path.GetFullPath(path);
        if (!cache.TryGetValue(fullPath, out string? resolved))
        {
            resolved = JournalDirectoryMonitor.ResolveJournalDirectory(fullPath);
            cache[fullPath] = resolved;
        }

        return resolved;
    }

    private static string ResolveFilePathCached(string path, Dictionary<string, string> cache)
    {
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        return string.IsNullOrEmpty(directory)
            ? fullPath
            : Path.Combine(ResolveDirectoryCached(directory, cache), Path.GetFileName(fullPath));
    }
}

/// <summary>Separates already-persisted journal bytes from new live tail events across an in-process commander switch.</summary>
public sealed record JournalSwitchResume(
    JournalCheckpoint? PersistedCheckpoint = null,
    JournalBaselineSnapshot? Baseline = null,
    IReadOnlyDictionary<string, long>? ConfirmedOffsets = null
);
