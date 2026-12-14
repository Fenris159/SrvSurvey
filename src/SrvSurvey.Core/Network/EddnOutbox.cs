using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using SrvSurvey.Core.Diagnostics;

namespace SrvSurvey.Core.Network;

/// <summary>
/// A durable, ordered EDDN replay queue modelled after EDMC's sender queue.
/// Messages are persisted before the first network attempt and transient
/// failures wait at least one minute before another attempt.
/// </summary>
internal sealed class EddnOutbox : IDisposable
{
    private static readonly TimeSpan startupDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan sendSpacing = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan minimumRetryDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan maximumRetryDelay = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan sharedConsentPollingInterval = TimeSpan.FromMilliseconds(250);
    private const int defaultMaximumPendingMessages = 4096;
    private const long defaultMaximumStoreBytes = 64L * 1024 * 1024;

    private readonly string filepath;
    private readonly string storeFolder;
    private readonly string ownershipPath;
    private readonly string sharedDisablePath;
    private readonly string sharedDisableLeasePath;
    private readonly EddnTransport transport;
    private readonly Action<string>? deletePendingFile;
    private readonly Action<string> log;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly UploadSuccessLogAggregator successfulUploads;
    private readonly bool automaticProcessing;
    private int maximumPendingMessages;
    private long maximumStoreBytes;
    private readonly Lock sync = new();
    private readonly Lock sharedConsentSync = new();

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "The durable queue worker may release this gate after Dispose returns."
    )]
    private readonly SemaphoreSlim processing = new(1, 1);
    private System.Threading.Timer? timer;
    private readonly CancellationTokenSource shutdown = new();
    private FileSystemWatcher? sharedConsentWatcher;
    private System.Threading.Timer? sharedConsentPollTimer;
    private CancellationTokenSource activityCancellation = new();
    private List<EddnQueuedMessage> pending;
    private readonly Dictionary<Guid, long> persistedBytes = [];
    private readonly HashSet<Guid> loadCycleIds = [];
    private readonly HashSet<Guid> completedRecordIds = [];
    private readonly Queue<Guid> completedRecordOrder = new();
    private readonly HashSet<Guid> discardedRecordIds = [];
    private const int MaximumReceipts = 65536;
    private long storeBytes;
    private FileStream? ownershipLease;
    private FileStream? sharedDisableLease;
    private bool? requestedEnabled;
    private JournalUploadPrivacy? privacy;
    private bool enabled;
    private bool suspended;
    private bool loadingTruncated;
    private bool ownershipWarningReported;
    private Guid? activeUploadMessageId;
    private volatile bool disposed;

    /// <summary>Opens the legacy queue with its default limits and path-scoped consent.</summary>
    internal EddnOutbox(
        string filepath,
        EddnTransport transport,
        Action<string>? log = null,
        Func<DateTimeOffset>? utcNow = null,
        bool automaticProcessing = true,
        int maximumPendingMessages = defaultMaximumPendingMessages,
        long maximumStoreBytes = defaultMaximumStoreBytes
    )
        : this(
            new EddnOutboxStorage(filepath),
            transport,
            log,
            utcNow,
            automaticProcessing,
            maximumPendingMessages,
            maximumStoreBytes
        ) { }

    /// <summary>Opens one owned queue while optionally coordinating consent with other account queues.</summary>
    internal EddnOutbox(
        EddnOutboxStorage storage,
        EddnTransport transport,
        Action<string>? log = null,
        Func<DateTimeOffset>? utcNow = null,
        bool automaticProcessing = true,
        int maximumPendingMessages = defaultMaximumPendingMessages,
        long maximumStoreBytes = defaultMaximumStoreBytes
    )
    {
        string payloadPath = storage.FilePath;
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadPath);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPendingMessages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumStoreBytes);

        filepath = payloadPath;
        storeFolder = payloadPath + ".d";
        ownershipPath = getOwnershipPath(payloadPath);
        sharedDisablePath =
            (storage.SharedConsentPath is { } consent ? getOwnershipPath(consent) : ownershipPath)
            + ".sharing-disabled";
        sharedDisableLeasePath = sharedDisablePath + ".lease";
        this.transport = transport;
        deletePendingFile = storage.DeletePendingFile;
        this.log = log ?? (_ => { });
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        successfulUploads = new UploadSuccessLogAggregator(this.utcNow);
        this.automaticProcessing = automaticProcessing;
        this.maximumPendingMessages = maximumPendingMessages;
        this.maximumStoreBytes = maximumStoreBytes;
        pending = [];

        List<string> ownershipLogs = [];
        lock (sync)
        {
            tryAcquireOwnershipLocked(ownershipLogs);
        }

        lock (sharedConsentSync)
        {
            UpdateSharedConsentMonitoringLocked(ownershipLogs);
        }

        writeLogs(ownershipLogs);
    }

    internal int pendingCount
    {
        get
        {
            lock (sync)
            {
                return pending.Count;
            }
        }
    }

    internal bool hasExclusiveOwnership
    {
        get
        {
            lock (sync)
            {
                return ownershipLease is not null;
            }
        }
    }

    internal void setEnabled(bool value, bool discardPendingWhenDisabled)
    {
        lock (sharedConsentSync)
        {
            bool requestedStateChanged;
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }

                requestedStateChanged = requestedEnabled != value;
                requestedEnabled = value;
            }

            List<string> markerLogs = [];
            if (!value)
            {
                addLog(markerLogs, acquireSharedDisableLease());
                if (requestedStateChanged || !isSharedConsentDisabled())
                {
                    addLog(markerLogs, writeSharedDisableMarker());
                }
            }
            else
            {
                releaseSharedDisableLease();
                if (requestedStateChanged)
                {
                    addLog(markerLogs, tryClearSharedDisableMarker());
                }
            }

            writeLogs(markerLogs);
            bool sharedDisabled = isSharedConsentDisabled();
            applyEnabledState(value && !sharedDisabled, discardPendingWhenDisabled || sharedDisabled);
            List<string> monitorLogs = [];
            UpdateSharedConsentMonitoringLocked(monitorLogs);
            writeLogs(monitorLogs);
        }
    }

    private void applyEnabledState(bool value, bool discardPendingWhenDisabled)
    {
        bool changed = false;
        string? persistenceLog = null;
        string? sharingLog = null;
        CancellationTokenSource? cancellation = null;
        System.Threading.Timer? timerToDispose = null;
        List<string> ownershipLogs = [];
        bool canSchedule = false;
        bool acquiredOwnership = false;
        bool shouldReleaseOwnership = false;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            if (value || (discardPendingWhenDisabled && enabled))
            {
                bool hadOwnership = ownershipLease is not null;
                tryAcquireOwnershipLocked(ownershipLogs);
                acquiredOwnership = !hadOwnership && ownershipLease is not null;
            }

            changed = enabled != value;
            enabled = value;
            if (!enabled)
            {
                (cancellation, persistenceLog, sharingLog) = disableLocked(discardPendingWhenDisabled);
            }

            canSchedule = CanScheduleLocked();
            shouldReleaseOwnership = !enabled && ownershipLease is not null;
            if (!canSchedule)
            {
                timerToDispose = stopOrClearTimerLocked(!enabled && pending.Count == 0 && !loadingTruncated);
            }
        }

        cancellation?.Cancel();
        timerToDispose?.Dispose();
        writeLogs(ownershipLogs);
        writeLog(persistenceLog);
        writeLog(sharingLog);
        if (shouldReleaseOwnership)
        {
            releaseOwnershipIfIdle();
        }

        if (canSchedule && (changed || acquiredOwnership))
        {
            scheduleIfReady(startupDelay);
        }
    }

    private (CancellationTokenSource Cancellation, string? PersistenceLog, string? SharingLog) disableLocked(
        bool discardPendingWhenDisabled
    )
    {
        CancellationTokenSource cancellation = replaceActivityCancellationLocked();
        if (!discardPendingWhenDisabled || ownershipLease is null || (pending.Count == 0 && !loadingTruncated))
        {
            return (cancellation, null, null);
        }

        int count = pending.Count;
        bool includedUnloadedFiles = loadingTruncated;
        pending.Clear();
        persistedBytes.Clear();
        loadCycleIds.Clear();
        storeBytes = 0;
        loadingTruncated = false;
        string? persistenceLog = deleteStore();
        string sharingLog = includedUnloadedFiles
            ? "EDDN discarded all pending uploads because sharing was disabled."
            : $"EDDN discarded {count:N0} pending upload(s) because sharing was disabled.";
        return (cancellation, persistenceLog, sharingLog);
    }

    internal void setSuspended(bool value)
    {
        CancellationTokenSource? cancellation = null;
        List<string> ownershipLogs = [];
        bool shouldSchedule = false;
        lock (sync)
        {
            if (disposed || suspended == value)
            {
                return;
            }

            suspended = value;
            if (suspended)
            {
                cancellation = replaceActivityCancellationLocked();
                stopTimerLocked();
            }
            else if (enabled)
            {
                tryAcquireOwnershipLocked(ownershipLogs);
                shouldSchedule = ownershipLease is not null && (pending.Count > 0 || loadingTruncated);
            }
        }

        cancellation?.Cancel();
        writeLogs(ownershipLogs);
        if (shouldSchedule)
        {
            scheduleIfReady(TimeSpan.Zero);
        }
    }

    /// <summary>Validates and durably captures an EDDN message before making it eligible for a network attempt.</summary>
    internal bool enqueue(EddnQueuedMessage message, bool allowWhileSuspended = false)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (isSharedConsentDisabled())
        {
            applyEnabledState(false, discardPendingWhenDisabled: true);
            return false;
        }

        string? persistenceLog = null;
        bool queued = false;
        lock (sync)
        {
            if (!enabled || (suspended && !allowWhileSuspended) || disposed || ownershipLease is null)
            {
                return false;
            }

            if (IsAlreadyCaptured(message))
            {
                return true;
            }
            if (pending.Count >= maximumPendingMessages)
            {
                persistenceLog =
                    $"EDDN did not queue {eventName(message)} because the local backlog reached {maximumPendingMessages:N0} messages.";
            }
            else
            {
                pending.Add(message);
                if (!persistMessage(message, out persistenceLog))
                {
                    pending.Remove(message);
                }
                else
                {
                    queued = true;
                    if (automaticProcessing && !suspended)
                    {
                        scheduleLocked(TimeSpan.Zero);
                    }
                }
            }
        }

        writeLog(persistenceLog);
        return queued;
    }

    /// <summary>Checks durable receipts and pending work for duplicate source records or eligible observation content.</summary>
    private bool IsAlreadyCaptured(EddnQueuedMessage message) =>
        (
            message.replayProtected
            && (completedRecordIds.Contains(message.id) || pending.Any(item => item.id == message.id))
        )
        || (
            message.contentIdentity is { } content
            && (completedRecordIds.Contains(content) || pending.Any(item => item.contentIdentity == content))
        );

    /// <summary>Attaches privacy and restores files truncated by the legacy recovery limits before selecting eligible work.</summary>
    internal void SetUploadPrivacy(JournalUploadPrivacy policy)
    {
        List<string> reloadLogs = [];
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            privacy?.Changed -= PrivacyChanged;
            privacy = policy;
            maximumPendingMessages = Math.Max(maximumPendingMessages, JournalUploadPrivacy.ExpeditionMaximumReports);
            maximumStoreBytes = Math.Max(maximumStoreBytes, JournalUploadPrivacy.ExpeditionMaximumBytes);
            if (loadingTruncated && ownershipLease is not null)
            {
                pending = load(reloadLogs);
            }
            privacy.Changed += PrivacyChanged;
            scheduleNextLocked(utcNow());
        }
        writeLogs(reloadLogs);
    }

    private void PrivacyChanged(bool restricting)
    {
        CancellationTokenSource? cancellation = null;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            if (restricting)
            {
                cancellation = replaceActivityCancellationLocked();
            }
            scheduleNextLocked(utcNow());
        }

        cancellation?.Cancel();
    }

    private bool CanRelease(EddnQueuedMessage item) =>
        privacy?.CanSend(
            item.header.uploaderID,
            item.message["timestamp"]?.ToString(Newtonsoft.Json.Formatting.None).Trim('"')
        )
        ?? true;

    internal async Task processDue(CancellationToken cancellationToken = default)
    {
        if (!await processing.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            while (await ProcessNextDueAsync(cancellationToken).ConfigureAwait(false))
            {
                if (automaticProcessing)
                {
                    await Task.Delay(sendSpacing, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            ReleaseProcessingGate();
        }
    }

    private async Task<bool> ProcessNextDueAsync(CancellationToken cancellationToken)
    {
        if (isSharedConsentDisabled())
        {
            applyEnabledState(false, discardPendingWhenDisabled: true);
            return false;
        }

        if (
            !TryDequeueReadyMessage(
                cancellationToken,
                out EddnQueuedMessage? next,
                out CancellationTokenSource? combinedCancellation
            )
        )
        {
            return false;
        }

        try
        {
            (EddnUploadResult? result, Exception? failure) = await UploadOnceAsync(
                    next!,
                    combinedCancellation!,
                    cancellationToken
                )
                .ConfigureAwait(false);
            return ApplyUploadOutcome(next!, result, failure, failure != null || result?.isRetryable == true);
        }
        finally
        {
            lock (sync)
            {
                activeUploadMessageId = null;
            }
        }
    }

    private bool TryDequeueReadyMessage(
        CancellationToken cancellationToken,
        out EddnQueuedMessage? next,
        out CancellationTokenSource? combinedCancellation
    )
    {
        next = null;
        combinedCancellation = null;
        lock (sync)
        {
            if (!enabled || suspended || disposed || ownershipLease is null)
            {
                return false;
            }

            DateTimeOffset now = utcNow();
            next = nextDueLocked(now);
            if (next == null)
            {
                scheduleNextLocked(now);
                return false;
            }

            if (next.nextAttempt > now)
            {
                scheduleLocked(next.nextAttempt - now);
                return false;
            }

            // Create the linked source while holding the same lock used
            // by Dispose. Once the worker leaves this block, shutdown can
            // dispose its source without racing a late token registration.
            combinedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                shutdown.Token,
                activityCancellation.Token,
                cancellationToken
            );
            activeUploadMessageId = next.id;
            return true;
        }
    }

    private async Task<(EddnUploadResult? Result, Exception? Failure)> UploadOnceAsync(
        EddnQueuedMessage next,
        CancellationTokenSource combinedCancellation,
        CancellationToken cancellationToken
    )
    {
        try
        {
            using (combinedCancellation)
            {
                combinedCancellation.Token.ThrowIfCancellationRequested();
                EddnUploadResult result = await transport
                    .upload(next, combinedCancellation.Token)
                    .ConfigureAwait(false);
                return (result, null);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return (null, ex);
        }
    }

    /// <summary>Preserves held reports on cancellation and applies transport outcomes to eligible reports.</summary>
    private bool ApplyUploadOutcome(EddnQueuedMessage next, EddnUploadResult? result, Exception? failure, bool retry)
    {
        string? persistenceLog = null;
        string? resultLog = null;
        List<string> reloadLogs = [];
        bool continueProcessing = true;
        lock (sync)
        {
            if (!enabled || suspended || disposed)
            {
                return false;
            }

            if (!pending.Any(item => item.id == next.id))
            {
                return true;
            }

            if (failure is OperationCanceledException && !CanRelease(next))
            {
                DateTimeOffset now = utcNow();
                if (nextDueLocked(now) is null)
                {
                    scheduleNextLocked(now);
                    return false;
                }
                return true;
            }

            if (retry)
            {
                (persistenceLog, resultLog) = ScheduleRetryLocked(next, result, failure);
            }
            else
            {
                (persistenceLog, resultLog) = CompleteUploadLocked(next, result, reloadLogs);
            }
        }

        // Logging can ultimately marshal to the UI. Never invoke it while
        // holding the queue lock or Settings can deadlock against this worker.
        writeLog(persistenceLog);
        writeLog(resultLog);
        writeLogs(reloadLogs);
        return continueProcessing;
    }

    private (string? PersistenceLog, string ResultLog) ScheduleRetryLocked(
        EddnQueuedMessage next,
        EddnUploadResult? result,
        Exception? failure
    )
    {
        next.attempts++;
        DateTimeOffset retryAt = utcNow() + getRetryDelay(next.attempts);
        next.nextAttempt = retryAt;
        persistMessage(next, out string? persistenceLog);
        string detail = failure?.Message ?? result?.responseDetail ?? result?.reasonPhrase ?? "request failed";
        string resultLog = $"EDDN upload for {eventName(next)} will retry after {retryAt:u}: {singleLine(detail)}";
        scheduleNextLocked(utcNow());
        return (persistenceLog, resultLog);
    }

    /// <summary>Checkpoints a final upload outcome before removing its pending file and advancing the owned queue.</summary>
    private (string? PersistenceLog, string? ResultLog) CompleteUploadLocked(
        EddnQueuedMessage next,
        EddnUploadResult? result,
        List<string> reloadLogs
    )
    {
        string? persistenceLog = RememberCompletedRecord(next, result?.isSuccess == true);
        pending.RemoveAll(item => item.id == next.id);
        persistenceLog ??= deleteMessage(next);
        if (pending.Count == 0)
        {
            if (loadingTruncated)
            {
                pending = load(reloadLogs, continueTruncatedLoad: true);
            }
            else
            {
                persistenceLog ??= deleteStore(discardReceipts: false);
            }
        }

        if (result?.isSuccess == true)
        {
            return (
                persistenceLog,
                UploadPublisherHelpers.TryFormatSuccessWindow(
                    successfulUploads,
                    1,
                    "EDDN",
                    "journal message",
                    "journal messages"
                )
            );
        }

        string detail = result?.skipReason ?? result?.responseDetail ?? result?.reasonPhrase ?? "request was rejected";
        return (persistenceLog, $"EDDN dropped {eventName(next)} without retry: {singleLine(detail)}");
    }

    private void ReleaseProcessingGate()
    {
        bool shouldReleaseOwnership;
        lock (sync)
        {
            shouldReleaseOwnership = disposed || !enabled;
        }

        if (shouldReleaseOwnership)
        {
            releaseOwnership();
        }

        processing.Release();
    }

    internal void clear()
    {
        string? persistenceLog;
        lock (sync)
        {
            if (ownershipLease is null)
            {
                return;
            }

            pending.Clear();
            persistedBytes.Clear();
            loadCycleIds.Clear();
            storeBytes = 0;
            loadingTruncated = false;
            persistenceLog = deleteStore();
        }
        writeLog(persistenceLog);
    }

    internal void discardPending(IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        HashSet<Guid> idSet = ids as HashSet<Guid> ?? [.. ids];
        string? persistenceLog = null;
        int removed = 0;
        CancellationTokenSource? cancellation = null;
        lock (sync)
        {
            if (disposed || ownershipLease is null)
            {
                return;
            }

            (removed, persistenceLog) = RemoveDiscardedPendingLocked(idSet);
            if (activeUploadMessageId is { } activeId && idSet.Contains(activeId))
            {
                cancellation = replaceActivityCancellationLocked();
            }
        }

        cancellation?.Cancel();
        if (persistenceLog is not null)
        {
            writeLog(persistenceLog);
        }

        if (removed > 0)
        {
            writeLog($"EDDN discarded {removed:N0} pending upload(s) after confirming a beta or alpha game client.");
        }
    }

    private (int Removed, string? PersistenceLog) RemoveDiscardedPendingLocked(HashSet<Guid> idSet)
    {
        var matched = pending.Where(item => idSet.Contains(item.id)).ToList();
        if (matched.Count == 0)
        {
            return (0, null);
        }

        foreach (EddnQueuedMessage item in matched)
        {
            discardedRecordIds.Add(item.id);
        }

        string? persistenceLog = SaveDiscardedRecordsLocked();
        foreach (EddnQueuedMessage item in matched)
        {
            pending.Remove(item);
            string? deleteError = deleteMessage(item);
            persistenceLog ??= deleteError;
            if (deleteError is null)
            {
                discardedRecordIds.Remove(item.id);
            }
        }

        string? cleanupError = SaveDiscardedRecordsLocked();
        persistenceLog ??= cleanupError;
        if (pending.Count == 0 && !loadingTruncated)
        {
            string? storeError = deleteStore(discardReceipts: false);
            persistenceLog ??= storeError;
        }

        return (matched.Count, persistenceLog);
    }

    public void Dispose()
    {
        privacy?.Changed -= PrivacyChanged;
        CancellationTokenSource cancellation;
        CancellationTokenSource idleCancellation;
        System.Threading.Timer? timerToDispose;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            enabled = false;
            suspended = true;
            cancellation = replaceActivityCancellationLocked();
            idleCancellation = activityCancellation;
            timerToDispose = timer;
            timer = null;
        }
        cancellation.Cancel();
        shutdown.Cancel();
        timerToDispose?.Dispose();

        lock (sharedConsentSync)
        {
            DisposeSharedConsentMonitoringLocked();
            releaseSharedDisableLease();
        }

        cancellation.Dispose();
        idleCancellation.Dispose();
        shutdown.Dispose();

        if (processing.Wait(0, CancellationToken.None))
        {
            try
            {
                releaseOwnership();
            }
            finally
            {
                processing.Release();
            }
        }

        // processDue may still be between its disposed check and WaitAsync, or
        // may still need to release the semaphore. The active worker releases
        // the store lease from its finally block before another process can use it.
    }

    private void triggerProcessing()
    {
        if (disposed)
        {
            return;
        }

        processDue(shutdown.Token)
            .ContinueWith(
                task =>
                    writeLog($"EDDN queue processing failed: {singleLine(task.Exception?.GetBaseException().Message)}"),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default
            );
    }

    private void scheduleLocked(TimeSpan delay)
    {
        if (disposed || !automaticProcessing)
        {
            return;
        }

        if (delay < TimeSpan.Zero)
        {
            delay = TimeSpan.Zero;
        }

        timer ??= new System.Threading.Timer(
            _ => triggerProcessing(),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
        timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void scheduleNextLocked(DateTimeOffset now)
    {
        if (!enabled || suspended || ownershipLease is null || pending.Count == 0)
        {
            stopTimerLocked();
            return;
        }

        DateTimeOffset? next = pending.Where(CanRelease).Select(item => (DateTimeOffset?)item.nextAttempt).Min();
        if (next is null)
        {
            stopTimerLocked();
        }
        else
        {
            scheduleLocked(next.Value - now);
        }
    }

    private EddnQueuedMessage? nextDueLocked(DateTimeOffset now)
    {
        // Give every new message one attempt in durable creation order.
        // Retried messages then use their own due time. One persistently
        // retryable payload therefore cannot block unrelated uploads.
        return pending
            .Where(item => item.nextAttempt <= now && CanRelease(item))
            .OrderBy(item => item.attempts == 0 ? 0 : 1)
            .ThenBy(item => item.attempts == 0 ? item.created : item.nextAttempt)
            .ThenBy(item => item.created)
            .FirstOrDefault();
    }

    /// <summary>Restores replay receipts, pending files, and legacy queue entries under the exclusive queue lease.</summary>
    private List<EddnQueuedMessage> load(List<string> messages, bool continueTruncatedLoad = false)
    {
        if (!continueTruncatedLoad)
        {
            loadCycleIds.Clear();
        }

        LoadCompletedRecords(messages);
        LoadDiscardedRecords(messages);
        persistedBytes.Clear();
        storeBytes = 0;
        loadingTruncated = false;
        List<EddnQueuedMessage> loaded = loadMessageFiles(messages, loadCycleIds);
        migrateLegacyStore(loaded, messages);
        foreach (EddnQueuedMessage item in loaded)
        {
            loadCycleIds.Add(item.id);
        }

        if (!loadingTruncated)
        {
            loadCycleIds.Clear();
        }

        return loaded.OrderBy(item => item.created).ToList();
    }

    private bool CanScheduleLocked() =>
        !disposed && enabled && !suspended && ownershipLease is not null && (pending.Count > 0 || loadingTruncated);

    private void scheduleIfReady(TimeSpan delay)
    {
        if (!automaticProcessing)
        {
            return;
        }

        lock (sync)
        {
            if (CanScheduleLocked())
            {
                scheduleLocked(delay);
            }
        }
    }

    private System.Threading.Timer? stopOrClearTimerLocked(bool clear)
    {
        if (clear)
        {
            System.Threading.Timer? existing = timer;
            timer = null;
            return existing;
        }

        stopTimerLocked();
        return null;
    }

    private void stopTimerLocked()
    {
        timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Loads bounded pending files, skips acknowledged replays, and quarantines malformed entries independently.</summary>
    private List<EddnQueuedMessage> loadMessageFiles(List<string> messages, HashSet<Guid> ids)
    {
        if (!Directory.Exists(storeFolder))
        {
            return [];
        }

        List<EddnQueuedMessage> loaded = [];
        foreach (string path in Directory.EnumerateFiles(storeFolder, "*.json"))
        {
            if (loaded.Count >= maximumPendingMessages)
            {
                loadingTruncated = true;
                messages.Add(
                    $"EDDN stopped loading pending uploads after reaching the {maximumPendingMessages:N0}-message limit; remaining files were left unchanged."
                );
                break;
            }

            try
            {
                long length = new FileInfo(path).Length;
                if (length > maximumStoreBytes - storeBytes)
                {
                    loadingTruncated = true;
                    messages.Add(
                        $"EDDN stopped loading pending uploads after reaching the {maximumStoreBytes / 1024 / 1024:N0} MiB storage limit; remaining files were left unchanged."
                    );
                    break;
                }

                EddnQueuedMessage? item = ReadPendingMessage(path, length, ids);
                if (item is null)
                {
                    continue;
                }
                loaded.Add(item);
                persistedBytes[item.id] = length;
                storeBytes += length;
            }
            catch (Exception exception)
                when (exception is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
            {
                quarantine(path, messages);
                messages.Add("EDDN could not load a pending upload: " + exception.Message);
            }
        }

        return loaded;
    }

    /// <summary>Validates one pending file and removes an already acknowledged replay without charging it to the backlog.</summary>
    private EddnQueuedMessage? ReadPendingMessage(string path, long length, HashSet<Guid> ids)
    {
        if (length <= 0)
        {
            throw new InvalidDataException("the queue contained an empty entry");
        }
        EddnQueuedMessage? item = JsonConvert.DeserializeObject<EddnQueuedMessage>(File.ReadAllText(path));
        normalize(item);
        if (!isValid(item) || !ids.Add(item!.id))
        {
            throw new InvalidDataException("the queue contained an invalid or duplicate entry");
        }
        if (
            discardedRecordIds.Contains(item.id)
            || completedRecordIds.Contains(item.id)
            || (item.contentIdentity is { } content && completedRecordIds.Contains(content))
        )
        {
            TryDeletePendingFile(path);
            return null;
        }
        return item;
    }

    private void migrateLegacyStore(List<EddnQueuedMessage> loaded, List<string> messages)
    {
        if (!File.Exists(filepath))
        {
            return;
        }

        try
        {
            if (new FileInfo(filepath).Length > maximumStoreBytes)
            {
                throw new InvalidDataException($"the queue exceeded {maximumStoreBytes / 1024 / 1024:N0} MiB");
            }

            List<EddnQueuedMessage> legacy =
                JsonConvert.DeserializeObject<List<EddnQueuedMessage>>(File.ReadAllText(filepath)) ?? [];
            if (legacy.Count + loaded.Count > maximumPendingMessages)
            {
                throw new InvalidDataException("the queue contained excessive entries");
            }

            if (migrateLegacyMessages(legacy, loaded, messages))
            {
                File.Delete(filepath);
            }
        }
        catch (Exception exception)
            when (exception is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            quarantine(filepath, messages);
            messages.Add("EDDN could not load its legacy pending uploads: " + exception.Message);
        }
    }

    private bool migrateLegacyMessages(
        IEnumerable<EddnQueuedMessage> legacy,
        List<EddnQueuedMessage> loaded,
        List<string> messages
    )
    {
        var ids = loaded.Select(item => item.id).ToHashSet();
        bool migrated = true;
        foreach (EddnQueuedMessage item in legacy)
        {
            normalize(item);
            if (!isValid(item))
            {
                throw new InvalidDataException("the queue contained invalid entries");
            }

            if (!ids.Add(item.id))
            {
                continue;
            }

            if (persistMessage(item, out string? error))
            {
                loaded.Add(item);
            }
            else
            {
                migrated = false;
                if (error is not null)
                {
                    messages.Add(error);
                }
            }
        }

        return migrated;
    }

    /// <summary>Recovers bounded source-derived receipt identities under the existing exclusive queue lease.</summary>
    private void LoadCompletedRecords(List<string> messages)
    {
        string receiptPath = filepath + ".receipts";
        if (!File.Exists(receiptPath))
        {
            return;
        }
        try
        {
            using var file = new FileStream(receiptPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            long committed = file.Length / 16 * 16;
            file.Position = Math.Max(0, committed - MaximumReceipts * 16L);
            Span<byte> bytes = stackalloc byte[16];
            while (file.Position < committed)
            {
                file.ReadExactly(bytes);
                var id = new Guid(bytes);
                if (completedRecordIds.Add(id))
                {
                    completedRecordOrder.Enqueue(id);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            messages.Add("EDDN could not read its replay receipts: " + exception.Message);
        }
    }

    /// <summary>Records source completion separately from provider-confirmed content acceptance.</summary>
    private List<Guid> RegisterCompletedReceipts(EddnQueuedMessage item, bool contentAccepted)
    {
        var added = new List<Guid>();
        if (item.replayProtected && completedRecordIds.Add(item.id))
        {
            added.Add(item.id);
        }
        if (contentAccepted && item.contentIdentity is { } content && completedRecordIds.Add(content))
        {
            added.Add(content);
        }
        return added;
    }

    /// <summary>Flushes a final outcome before removing its message and bounds acknowledged journal history.</summary>
    private string? RememberCompletedRecord(EddnQueuedMessage item, bool contentAccepted)
    {
        List<Guid> added = RegisterCompletedReceipts(item, contentAccepted);
        if (added.Count == 0)
        {
            return null;
        }
        foreach (Guid receipt in added)
        {
            completedRecordOrder.Enqueue(receipt);
        }
        while (completedRecordOrder.Count > MaximumReceipts)
        {
            completedRecordIds.Remove(completedRecordOrder.Dequeue());
        }
        string path = filepath + ".receipts";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            bool compact = File.Exists(path) && new FileInfo(path).Length >= 2L * MaximumReceipts * 16L;
            string target = compact ? path + ".tmp" : path;
            using (
                var file = new FileStream(
                    target,
                    compact ? FileMode.Create : FileMode.OpenOrCreate,
                    FileAccess.Write,
                    FileShare.Read,
                    4096,
                    FileOptions.WriteThrough
                )
            )
            {
                if (compact)
                {
                    foreach (Guid receipt in completedRecordOrder)
                    {
                        file.Write(receipt.ToByteArray());
                    }
                }
                else
                {
                    long committed = file.Length / 16 * 16;
                    file.SetLength(committed);
                    file.Position = committed;
                    foreach (Guid receipt in added)
                    {
                        file.Write(receipt.ToByteArray());
                    }
                }
                file.Flush(true);
            }
            if (compact)
            {
                File.Move(target, path, true);
            }
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "EDDN could not checkpoint an acknowledged journal record: " + exception.Message;
        }
    }

    /// <summary>Atomically writes and flushes one pending message within the byte quota while preserving the prior file on failure.</summary>
    private bool persistMessage(EddnQueuedMessage message, out string? errorLog)
    {
        errorLog = null;
        try
        {
            Directory.CreateDirectory(storeFolder);
            string json = JsonConvert.SerializeObject(message, Formatting.None);
            int bytes = Encoding.UTF8.GetByteCount(json);
            long previousBytes = persistedBytes.GetValueOrDefault(message.id);
            if (storeBytes - previousBytes + bytes > maximumStoreBytes)
            {
                errorLog = $"EDDN did not grow its local queue beyond {maximumStoreBytes / 1024 / 1024:N0} MiB.";
                return false;
            }

            string path = messagePath(message.id);
            string temporary = path + ".tmp";
            using (
                var file = new FileStream(
                    temporary,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.WriteThrough
                )
            )
            {
                file.Write(Encoding.UTF8.GetBytes(json));
                file.Flush(true);
            }
            File.Move(temporary, path, true);
            persistedBytes[message.id] = bytes;
            storeBytes = storeBytes - previousBytes + bytes;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errorLog = "EDDN could not persist a pending upload: " + exception.Message;
            return false;
        }
    }

    private void LoadDiscardedRecords(List<string> messages)
    {
        string path = filepath + ".discarded";
        bool fileFound = false;
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            fileFound = true;
            int count = bytes.Length / 16;
            for (int index = 0; index < count; index++)
            {
                discardedRecordIds.Add(new Guid(bytes.AsSpan(index * 16, 16)));
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // No persisted discard tombstones exist; keep any already-known in-memory tombstones.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            messages.Add("EDDN could not read discarded upload tombstones: " + exception.Message);
            return;
        }

        if (discardedRecordIds.Count == 0 && !fileFound)
        {
            return;
        }

        bool changed = discardedRecordIds.RemoveWhere(id => TryDeletePendingFile(messagePath(id))) > 0;
        if ((changed || (fileFound && discardedRecordIds.Count == 0)) && SaveDiscardedRecordsLocked() is { } saveError)
        {
            messages.Add(saveError);
        }
    }

    private string? SaveDiscardedRecordsLocked()
    {
        string path = filepath + ".discarded";
        string temporary = path + ".tmp";
        try
        {
            if (discardedRecordIds.Count == 0)
            {
                DeleteFileOrConfirmAbsent(path);
                DeleteFileOrConfirmAbsent(temporary);
                return null;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using (
                var file = new FileStream(
                    temporary,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.Read,
                    4096,
                    FileOptions.WriteThrough
                )
            )
            {
                foreach (Guid id in discardedRecordIds)
                {
                    file.Write(id.ToByteArray());
                }
                file.Flush(true);
            }

            File.Move(temporary, path, true);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "EDDN could not checkpoint discarded upload tombstones: " + exception.Message;
        }
    }

    private bool TryDeletePendingFile(string path)
    {
        try
        {
            DeleteFileOrConfirmAbsent(path, deletePendingFile);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void DeleteFileOrConfirmAbsent(string path, Action<string>? deleteAction = null)
    {
        try
        {
            ClearReadOnlyAttribute(path);
            (deleteAction ?? File.Delete)(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // File is positively absent.
        }
    }

    private static void ClearReadOnlyAttribute(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }

    private string? deleteMessage(EddnQueuedMessage message)
    {
        try
        {
            string path = messagePath(message.id);
            DeleteFileOrConfirmAbsent(path, deletePendingFile);
            DeleteFileOrConfirmAbsent(path + ".tmp", deletePendingFile);

            storeBytes -= persistedBytes.GetValueOrDefault(message.id);
            persistedBytes.Remove(message.id);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "EDDN could not remove a delivered upload: " + exception.Message;
        }
    }

    /// <summary>Clears retained payload storage; ordinary queue drainage preserves replay receipts.</summary>
    private string? deleteStore(bool discardReceipts = true)
    {
        try
        {
            if (discardReceipts)
            {
                File.Delete(filepath + ".receipts");
                completedRecordIds.Clear();
                completedRecordOrder.Clear();
            }
            if (File.Exists(filepath))
            {
                File.Delete(filepath);
            }

            string temporary = filepath + ".tmp";
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }

            if (Directory.Exists(storeFolder))
            {
                Directory.Delete(storeFolder, recursive: true);
            }

            discardedRecordIds.Clear();
            DeleteFileOrConfirmAbsent(filepath + ".discarded");
            DeleteFileOrConfirmAbsent(filepath + ".discarded.tmp");

            persistedBytes.Clear();
            loadCycleIds.Clear();
            storeBytes = 0;
            loadingTruncated = false;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"EDDN could not remove its empty queue: {ex.Message}";
        }
    }

    private string messagePath(Guid id)
    {
        return Path.Combine(storeFolder, id.ToString("N") + ".json");
    }

    private static void normalize(EddnQueuedMessage? item)
    {
        item?.normalizeSchemaMode();
    }

    private static void quarantine(string path, List<string> messages)
    {
        string backup =
            path
            + ".bad-"
            + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + "-"
            + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        try
        {
            File.Move(path, backup);
            messages.Add($"EDDN moved an unreadable queue entry to: {backup}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            messages.Add("EDDN could not preserve an unreadable queue entry: " + exception.Message);
        }
    }

    private void writeLog(string? message) => UploadPublisherHelpers.SafeLog(log, message);

    private void writeLogs(IEnumerable<string> messages)
    {
        foreach (string message in messages)
        {
            writeLog(message);
        }
    }

    private static void addLog(List<string> messages, string? message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            messages.Add(message);
        }
    }

    private void tryAcquireOwnershipLocked(List<string> messages)
    {
        if (ownershipLease is not null)
        {
            return;
        }

        try
        {
            string? folder = Path.GetDirectoryName(ownershipPath);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            ownershipLease = new FileStream(ownershipPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            pending = load(messages);
            if (ownershipWarningReported)
            {
                messages.Add("EDDN acquired the local outbox after the other SrvSurvey instance released it.");
                ownershipWarningReported = false;
            }

            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!ownershipWarningReported)
            {
                messages.Add("EDDN uploads are paused because another SrvSurvey instance owns the local outbox.");
                ownershipWarningReported = true;
            }

            return;
        }
    }

    private CancellationTokenSource replaceActivityCancellationLocked()
    {
        CancellationTokenSource previous = activityCancellation;
        activityCancellation = new CancellationTokenSource();
        return previous;
    }

    private void releaseOwnership()
    {
        FileStream? lease;
        lock (sync)
        {
            lease = ownershipLease;
            ownershipLease = null;
        }

        lease?.Dispose();
    }

    private static bool isValid(EddnQueuedMessage? message)
    {
        return message is not null
            && message.id != Guid.Empty
            && message.created != default
            && message.nextAttempt != default
            && message.attempts >= 0
            && !string.IsNullOrWhiteSpace(message.schemaRef)
            && message.schemaRef.StartsWith("https://eddn.edcd.io/schemas/", StringComparison.Ordinal)
            && message.header is not null
            && !string.IsNullOrWhiteSpace(message.header.uploaderID)
            && message.message is not null
            && !string.IsNullOrWhiteSpace(message.message.Value<string>("event"));
    }

    private static string getOwnershipPath(string filepath)
    {
        string normalizedPath = Path.GetFullPath(filepath);
        if (OperatingSystem.IsWindows())
        {
            normalizedPath = normalizedPath.ToUpperInvariant();
        }

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath)));
        return Path.Combine(Path.GetTempPath(), "SrvSurvey", "eddn-outbox-locks", hash + ".lock");
    }

    private FileSystemWatcher? createSharedConsentWatcher(List<string> messages)
    {
        try
        {
            string? folder = Path.GetDirectoryName(sharedDisablePath);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return null;
            }

            Directory.CreateDirectory(folder);
            var watcher = new FileSystemWatcher(folder, Path.GetFileName(sharedDisablePath))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
            };
            watcher.Created += onSharedConsentChanged;
            watcher.Changed += onSharedConsentChanged;
            watcher.Deleted += onSharedConsentChanged;
            watcher.Renamed += onSharedConsentChanged;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            messages.Add("EDDN could not monitor shared opt-out state: " + exception.Message);
            return null;
        }
    }

    private void onSharedConsentChanged(object sender, FileSystemEventArgs eventArgs)
    {
        refreshSharedConsent();
    }

    private void UpdateSharedConsentMonitoringLocked(List<string> messages)
    {
        bool shouldMonitor;
        lock (sync)
        {
            shouldMonitor = !disposed && (requestedEnabled == true || pending.Count > 0 || loadingTruncated);
        }

        if (!shouldMonitor)
        {
            DisposeSharedConsentMonitoringLocked();
            return;
        }

        if (sharedConsentWatcher is null && sharedConsentPollTimer is null)
        {
            sharedConsentWatcher = createSharedConsentWatcher(messages);
            if (sharedConsentWatcher is null)
            {
                sharedConsentPollTimer = new System.Threading.Timer(
                    _ => refreshSharedConsent(),
                    null,
                    sharedConsentPollingInterval,
                    sharedConsentPollingInterval
                );
            }
        }
    }

    private void DisposeSharedConsentMonitoringLocked()
    {
        sharedConsentWatcher?.Dispose();
        sharedConsentWatcher = null;
        sharedConsentPollTimer?.Dispose();
        sharedConsentPollTimer = null;
    }

    private void refreshSharedConsent()
    {
        lock (sharedConsentSync)
        {
            bool shouldEnable;
            bool currentlyEnabled;
            bool hasPendingUploads;
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }

                shouldEnable = requestedEnabled == true;
                currentlyEnabled = enabled;
                hasPendingUploads = pending.Count > 0 || loadingTruncated;
            }

            bool sharedDisabled = isSharedConsentDisabled();
            bool enable = shouldEnable && !sharedDisabled;
            if (!enable && !currentlyEnabled && (!sharedDisabled || !hasPendingUploads))
            {
                if (!shouldEnable && !hasPendingUploads)
                {
                    DisposeSharedConsentMonitoringLocked();
                }
                return;
            }

            applyEnabledState(enable, discardPendingWhenDisabled: sharedDisabled);
            List<string> monitorLogs = [];
            UpdateSharedConsentMonitoringLocked(monitorLogs);
            writeLogs(monitorLogs);
        }
    }

    private bool isSharedConsentDisabled()
    {
        return File.Exists(sharedDisablePath);
    }

    private string? writeSharedDisableMarker()
    {
        try
        {
            string? folder = Path.GetDirectoryName(sharedDisablePath);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(sharedDisablePath, "EDDN sharing is disabled for all SrvSurvey instances.");
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "EDDN could not publish the shared opt-out state: " + exception.Message;
        }
    }

    private string? acquireSharedDisableLease()
    {
        if (sharedDisableLease is not null)
        {
            return null;
        }

        try
        {
            string? folder = Path.GetDirectoryName(sharedDisableLeasePath);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                Directory.CreateDirectory(folder);
            }

            sharedDisableLease = new FileStream(
                sharedDisableLeasePath,
                FileMode.OpenOrCreate,
                FileAccess.Read,
                FileShare.Read
            );
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "EDDN could not acquire the shared opt-out lease: " + exception.Message;
        }
    }

    private void releaseSharedDisableLease()
    {
        sharedDisableLease?.Dispose();
        sharedDisableLease = null;
    }

    private string? tryClearSharedDisableMarker()
    {
        if (!File.Exists(sharedDisablePath))
        {
            return null;
        }

        FileStream activeOptOutProbe;
        try
        {
            string? folder = Path.GetDirectoryName(sharedDisableLeasePath);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                Directory.CreateDirectory(folder);
            }

            // Opted-out processes share read handles with one another.
            // FileShare.None is incompatible with every live reader, so
            // this probe succeeds only after all opt-out leases close.
            activeOptOutProbe = new FileStream(
                sharedDisableLeasePath,
                FileMode.OpenOrCreate,
                FileAccess.Read,
                FileShare.None
            );
        }
        catch (IOException)
        {
            // Another process still holds an active opt-out lease.
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            return "EDDN could not inspect the shared opt-out state: " + exception.Message;
        }

        using (activeOptOutProbe)
        {
            try
            {
                if (File.Exists(sharedDisablePath))
                {
                    File.Delete(sharedDisablePath);
                }

                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return "EDDN could not clear the shared opt-out state: " + exception.Message;
            }
        }
    }

    private void releaseOwnershipIfIdle()
    {
        if (!processing.Wait(0, CancellationToken.None))
        {
            return;
        }

        try
        {
            releaseOwnership();
        }
        finally
        {
            processing.Release();
        }
    }

    private static TimeSpan getRetryDelay(int attempts)
    {
        double multiplier = Math.Pow(2, Math.Clamp(attempts - 1, 0, 10));
        var delay = TimeSpan.FromTicks((long)(minimumRetryDelay.Ticks * multiplier));
        return delay > maximumRetryDelay ? maximumRetryDelay : delay;
    }

    private static string eventName(EddnQueuedMessage message)
    {
        return message.message.Value<string>("event")
            ?? message.schemaRef.Split('/').Reverse().Skip(1).FirstOrDefault()
            ?? "message";
    }

    private static string singleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "request failed";
        }

        string text = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= EddnTransport.MaximumResponseDetailBytes
            ? text
            : text[..EddnTransport.MaximumResponseDetailBytes];
    }
}

/// <summary>Keeps a queue's private payload path separate from consent shared by sibling commander queues.</summary>
internal sealed record EddnOutboxStorage(
    string FilePath,
    string? SharedConsentPath = null,
    Action<string>? DeletePendingFile = null
);
