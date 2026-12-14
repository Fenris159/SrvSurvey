using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Network;

// Behavioral reference:
// https://github.com/EDCD/EDMarketConnector/blob/2b6a0ce1ee3ba60c21f3f4e9fa093046da8825e4/plugins/inara.py
// Copyright (c) EDCD, licensed under GNU GPL v2 or later.

namespace SrvSurvey.Core.Inara;

public interface IInaraPublisher : IDisposable, IJournalUploadPrivacyAware
{
    Task<InaraPublicationResult> ApplyAsync(
        InaraPublicationUpdate update,
        CancellationToken cancellationToken = default
    );

    Task<InaraPublicationResult> StopAsync(CancellationToken cancellationToken = default);

    /// <summary>Cancels active publication and optionally discards only this account's retained reports on explicit credential removal.</summary>
    void CancelPendingPublication(bool discardRetainedReports = false);
}

/// <summary>
/// Maps opted-in live journal activity to Inara events and batches API writes.
/// Mapping behavior follows EDMarketConnector's Inara integration and Inara's
/// published API documentation; raw journal events are never forwarded.
/// </summary>
public sealed class InaraPublisher : IInaraPublisher
{
    public const string Endpoint = "https://inara.cz/inapi/v1/";
    public static readonly TimeSpan SendInterval = TimeSpan.FromSeconds(35);

    /// <summary>
    /// Sliding window for commander-write POSTs to <see cref="Endpoint"/>.
    /// At most <see cref="MaximumPostsPerWindow"/> attempted POSTs may occur in any
    /// <see cref="RateLimitWindow"/>; overflow stays queued until the next slot.
    /// </summary>
    public static readonly TimeSpan RateLimitWindow = TimeSpan.FromMinutes(1);
    public const int MaximumPostsPerWindow = 2;
    public static readonly TimeSpan InventoryIdleInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(45);
    private const string TimestampKey = "timestamp";
    private const string EventKey = "event";
    private const int MaximumEventsPerRequest = 128;
    private const int MaximumPayloadBytes = 1024 * 1024;
    private const int MaximumResponseBytes = 1024 * 1024;

    private JournalUploadPrivacy? privacy;
    private volatile bool privacyCancellationRequested;
    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly string appVersion;
    private readonly TimeProvider timeProvider;
    private readonly Action<string> log;
    private readonly InaraAcceptedEventLog? acceptedEventLog;
    private readonly UploadSuccessLogAggregator successfulUploads;
    private readonly InaraWriteRateLimiter rateLimiter = new();
    private readonly InaraEventMapper mapper = new();
    private readonly InaraEventQueue queue = new();
    private readonly JournalUploadOutbox<InaraEvent>? outbox;
    private long storageGeneration = -1;

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "SemaphoreSlim does not allocate a wait handle here and may still have shutdown waiters."
    )]
    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private readonly Lock sendStateSync = new();
    private readonly Lock stopSync = new();
    private readonly ActiveSendCoordinator<InaraPublicationResult> activeSend;
    private readonly CancellationTokenSource lifetimeCancellation = new();
    private JournalSessionState publicationState = new();
    private InaraSession? session;
    private Task<InaraPublicationResult>? stopTask;
    private string? authorizedApiKey;
    private long authorizationGeneration;
    private DateTimeOffset? nextSendAt;
    private int activeBatchCount;
    private int consecutiveTransientFailures;
    private volatile bool stopping;
    private volatile bool disposed;

    /// <summary>Creates an account-scoped journal sender with injectable transport, timing, diagnostics, and private durable storage.</summary>
    public InaraPublisher(
        string appVersion,
        HttpClient? httpClient = null,
        TimeProvider? timeProvider = null,
        Action<string>? log = null,
        InaraAcceptedEventLog? acceptedEventLog = null,
        string? outboxDirectory = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);
        this.appVersion = appVersion;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.log = log ?? (_ => { });
        this.acceptedEventLog = acceptedEventLog;
        outbox = outboxDirectory is null
            ? null
            : new JournalUploadOutbox<InaraEvent>(
                outboxDirectory,
                "inara",
                item => item.UploadIdentity,
                item =>
                    !string.IsNullOrWhiteSpace(item.UploadIdentity)
                    && !string.IsNullOrWhiteSpace(item.Name)
                    && !string.IsNullOrWhiteSpace(item.Timestamp)
                    && item.Data is not null,
                this.log
            );
        successfulUploads = new UploadSuccessLogAggregator(() => this.timeProvider.GetUtcNow());
        activeSend = new ActiveSendCoordinator<InaraPublicationResult>(
            sendStateSync,
            InaraPublicationResult.Empty,
            Combine
        );
        if (httpClient is null)
        {
            this.httpClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(20),
            };
            this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"SrvSurvey/{appVersion}");
            ownsHttpClient = true;
        }
        else
        {
            this.httpClient = httpClient;
        }
    }

    public void SetUploadPrivacy(JournalUploadPrivacy policy)
    {
        privacy?.Changed -= PrivacyChanged;
        privacy = policy;
        outbox?.EnableExpeditionRetention();
        privacy.Changed += PrivacyChanged;
    }

    private void PrivacyChanged(bool restricting)
    {
        lock (sendStateSync)
        {
            if (restricting)
            {
                privacyCancellationRequested = true;
                activeSend.ActiveCancellationLocked?.Cancel();
            }
            else
            {
                nextSendAt ??= timeProvider.GetUtcNow();
            }
        }
    }

    public async Task<InaraPublicationResult> ApplyAsync(
        InaraPublicationUpdate update,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(update);
        if (stopping || disposed)
        {
            return InaraPublicationResult.Empty;
        }

        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (stopping || disposed)
            {
                return InaraPublicationResult.Empty;
            }

            return await ApplyCoreAsync(update, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    /// <summary>Reconciles authorization, restores captured mapped events, and collects eligible live Inara activity.</summary>
    private async Task<InaraPublicationResult> ApplyCoreAsync(
        InaraPublicationUpdate update,
        CancellationToken cancellationToken
    )
    {
        var warnings = new List<string>();
        InaraPublicationOptions options = update.Options;
        InaraPublicationResult sessionTransition = await EnsureSessionAsync(
                options,
                update.JournalPath,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (session is null)
        {
            return sessionTransition;
        }

        bool publicationAuthorized = PreparePublicationAuthorization(options);
        if (outbox is not null && storageGeneration != authorizationGeneration)
        {
            await activeSend.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        if (publicationAuthorized && !RestoreUploads(options))
        {
            ClearPublicationAuthorization();
            publicationAuthorized = false;
        }
        List<string> queuedNames = await CollectAllJournalEventsAsync(
                update,
                options,
                publicationAuthorized,
                warnings,
                cancellationToken
            )
            .ConfigureAwait(false);

        InaraPublicationResult completed = activeSend.TakeCompleted();
        warnings.AddRange(completed.Warnings);
        MaybeStartBackgroundSend(update);
        var current = new InaraPublicationResult(
            queuedNames.Count,
            completed.AcceptedEventCount,
            GetPendingCount(),
            queuedNames.Distinct(StringComparer.Ordinal).ToArray(),
            warnings
        );
        return Combine(sessionTransition, current);
    }

    private bool PreparePublicationAuthorization(InaraPublicationOptions options)
    {
        bool publicationAuthorized = UpdatePublicationAuthorization(options, out bool authorizationChanged);
        if (!publicationAuthorized || authorizationChanged)
        {
            queue.TakeAll();
            lock (sendStateSync)
            {
                nextSendAt = null;
            }
        }

        return publicationAuthorized;
    }

    private async Task<InaraPublicationResult> EnsureSessionAsync(
        InaraPublicationOptions options,
        string? journalPath,
        CancellationToken cancellationToken
    )
    {
        var candidate = InaraSession.Create(options, journalPath);
        if (candidate is null)
        {
            if (session is null)
            {
                return InaraPublicationResult.Empty;
            }

            InaraPublicationResult finalizedInvalidSession = await FinalizeCurrentSessionAsync(cancellationToken)
                .ConfigureAwait(false);
            ResetSession(next: null);
            return finalizedInvalidSession;
        }

        if (session?.Matches(candidate) == true)
        {
            return InaraPublicationResult.Empty;
        }

        InaraPublicationResult finalized = await FinalizeCurrentSessionAsync(cancellationToken).ConfigureAwait(false);
        ResetSession(candidate);
        return finalized;
    }

    private void ResetSession(InaraSession? next)
    {
        ClearPublicationAuthorization();
        queue.TakeAll();
        publicationState = new JournalSessionState();
        mapper.Reset();
        session = next;
    }

    /// <summary>Processes only the attributable prefix of a captured batch, stopping at a foreign commander boundary.</summary>
    private async Task<List<string>> CollectAllJournalEventsAsync(
        InaraPublicationUpdate update,
        InaraPublicationOptions options,
        bool publicationAuthorized,
        List<string> warnings,
        CancellationToken cancellationToken
    )
    {
        var queuedNames = new List<string>();
        foreach (JournalEventEnvelope journalEvent in update.JournalEvents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (
                !await CollectJournalEventAsync(
                        update,
                        options,
                        journalEvent,
                        publicationAuthorized,
                        queuedNames,
                        warnings,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                break;
            }
        }

        return queuedNames;
    }

    private void MaybeStartBackgroundSend(InaraPublicationUpdate update)
    {
        bool forceFlush =
            update.AllowPublishing && update.JournalEvents.Any(item => item.EventName is "Shutdown" or "Docked");
        if (forceFlush || IsSendDue())
        {
            _ = TryStartBackgroundSend(force: forceFlush, out _);
        }
    }

    /// <summary>Applies journal context and maps eligible activity without mixing another commander into this session.</summary>
    private async Task<bool> CollectJournalEventAsync(
        InaraPublicationUpdate update,
        InaraPublicationOptions options,
        JournalEventEnvelope journalEvent,
        bool publicationAuthorized,
        List<string> queuedNames,
        List<string> warnings,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var entry = JObject.Parse(journalEvent.RawJson);
            if (!JournalIdentityMatchesSession(entry))
            {
                warnings.Add(
                    $"Inara ignored {journalEvent.EventName} because its commander identity did not match the active journal session."
                );
                return false;
            }

            if (publicationAuthorized)
            {
                entry = await AddSidecarDataAsync(
                        entry,
                        journalEvent,
                        update.Cargo,
                        update.JournalPath,
                        update.AllowSharedData,
                        warnings,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }

            // Newtonsoft's automatic date conversion must not turn the journal timestamp into culture-dependent text.
            if (journalEvent.Payload.TryGetProperty(TimestampKey, out System.Text.Json.JsonElement timestamp))
            {
                entry[TimestampKey] = timestamp.GetString();
            }
            ApplyPublicationState(journalEvent, entry);
            QueueMappedEvents(update, options, journalEvent, entry, queuedNames, warnings);
        }
        catch (JsonException exception)
        {
            warnings.Add($"Inara ignored {journalEvent.EventName}: {exception.Message}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Inara could not prepare {journalEvent.EventName}: {exception.Message}");
        }
        return true;
    }

    /// <summary>Maps attributable live evidence and reports only newly captured provider events.</summary>
    private void QueueMappedEvents(
        InaraPublicationUpdate update,
        InaraPublicationOptions options,
        JournalEventEnvelope journalEvent,
        JObject entry,
        List<string> queuedNames,
        List<string> warnings
    )
    {
        InaraContext context = CreateContext(update);
        InaraSession? currentSession = session;
        bool canCollect =
            update.AllowPublishing
            && IsPublicationAuthorized(authorizationGeneration)
            && currentSession is not null
            && CanUpload(options.ApiKey, currentSession.IsLive, currentSession.IsBeta, mapper.InMulticrew);
        IReadOnlyList<InaraEvent> mapped = mapper.Process(entry, context, canCollect);
        InaraCredentials? credentials = currentSession?.GetCredentials(options.ApiKey);
        if (credentials is null || mapped.Count == 0)
        {
            return;
        }

        mapped = mapped
            .Select(
                (item, index) =>
                    item with
                    {
                        UploadIdentity = JournalUploadIdentity.Capture(
                            journalEvent,
                            item.Name + ":" + mapped.Take(index).Count(previous => previous.Name == item.Name)
                        ),
                    }
            )
            .ToArray();
        int dropped = EnqueueCaptured(credentials.ApiKey, mapped, out IReadOnlyList<InaraEvent> captured);
        if (dropped > 0)
        {
            warnings.Add($"Inara discarded {dropped} oldest queued event(s) to keep its local backlog bounded.");
        }

        queuedNames.AddRange(captured.Select(item => item.Name));
        ArmOutgoingSend(queue.HasOnlyInventoryReplaceKeys());
    }

    /// <summary>Reopens only the active commander's retained mapped events under current credentials.</summary>
    private bool RestoreUploads(InaraPublicationOptions options)
    {
        if (outbox is null || session is null)
        {
            return true;
        }
        if (
            !outbox.TryOpen(
                session.FrontierId.ToUpperInvariant() + ":" + session.Commander.ToUpperInvariant(),
                out IReadOnlyList<InaraEvent>? recovered
            )
        )
        {
            return false;
        }
        if (recovered is not null || storageGeneration != authorizationGeneration)
        {
            queue.TakeAll();
            queue.Enqueue(
                options.ApiKey!.Trim(),
                (recovered ?? outbox.ReadPending()).OrderBy(CapturedAt),
                PendingLimit
            );
            storageGeneration = authorizationGeneration;
            nextSendAt = outbox.NotBefore ?? timeProvider.GetUtcNow();
        }
        return true;
    }

    /// <summary>Flushes new mapped payloads before queueing them and retires superseded absolute snapshots.</summary>
    private int EnqueueCaptured(string apiKey, IReadOnlyList<InaraEvent> events, out IReadOnlyList<InaraEvent> captured)
    {
        captured = outbox?.Enqueue(events) ?? events;
        if (outbox is not null)
        {
            InaraEvent[] replacements = captured.Where(item => !string.IsNullOrWhiteSpace(item.ReplaceKey)).ToArray();
            if (replacements.Length > 0)
            {
                outbox.Complete(
                    outbox
                        .ReadPending()
                        .Where(old =>
                            replacements.Any(current =>
                                current.ReplaceKey == old.ReplaceKey && current.UploadIdentity != old.UploadIdentity
                            )
                        )
                        .Select(old => old.UploadIdentity)
                );
            }
        }
        return queue.Enqueue(apiKey, captured, PendingLimit);
    }

    /// <summary>Checkpoints final outcomes while preserving the items the provider explicitly deferred.</summary>
    private void CheckpointBatch(InaraQueuedEvent[] batch, long generation, List<string> warnings)
    {
        if (outbox is null || !IsPublicationAuthorized(generation))
        {
            return;
        }
        try
        {
            lock (sendStateSync)
            {
                string[] waiting = queue.PendingIdentities();
                outbox.Complete(
                    batch.Select(item => item.Event.UploadIdentity).Except(waiting, StringComparer.Ordinal)
                );
                outbox.DeferUntil(nextSendAt is { } next && next > outbox.NotBefore ? next : outbox.NotBefore);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add("Inara retained uploads could not be checkpointed: " + exception.Message);
        }
    }

    private void ArmOutgoingSend(bool inventoryOnly)
    {
        lock (sendStateSync)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            DateTimeOffset slot = rateLimiter.NextAllowedAt(now);
            if (consecutiveTransientFailures > 0 && nextSendAt is { } retry && retry > slot)
            {
                return;
            }

            if (inventoryOnly)
            {
                DateTimeOffset idle = now + InventoryIdleInterval;
                nextSendAt ??= idle > slot ? idle : slot;
                return;
            }

            if (nextSendAt is { } scheduled && scheduled >= now + InventoryIdleInterval)
            {
                nextSendAt = slot > now ? slot : now;
                return;
            }

            DateTimeOffset sendDeadline = now + SendInterval;
            DateTimeOffset due = slot > sendDeadline ? slot : sendDeadline;
            if (nextSendAt is null || nextSendAt.Value > due)
            {
                nextSendAt = due;
            }
        }
    }

    public async Task<InaraPublicationResult> FlushAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return stopping
                ? InaraPublicationResult.Empty
                : await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    private async Task<InaraPublicationResult> FlushCoreAsync(CancellationToken cancellationToken)
    {
        InaraPublicationResult completed = activeSend.TakeCompleted();
        bool hasActive;
        lock (sendStateSync)
        {
            hasActive = activeSend.HasActiveLocked;
        }

        if (!hasActive)
        {
            DateTimeOffset? waitUntil;
            while (!TryStartBackgroundSend(force: true, out waitUntil))
            {
                if (stopping || waitUntil is not { } deadline)
                {
                    return Combine(completed, CreateSendResult(0, []));
                }

                await WaitUntilAsync(deadline, cancellationToken).ConfigureAwait(false);
            }
        }

        InaraPublicationResult sent = await activeSend.WaitAsync(cancellationToken).ConfigureAwait(false);
        return Combine(completed, sent);
    }

    private Task WaitUntilAsync(DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        TimeSpan delay = deadline - timeProvider.GetUtcNow();
        return delay > TimeSpan.Zero ? Task.Delay(delay, timeProvider, cancellationToken) : Task.CompletedTask;
    }

    public Task<InaraPublicationResult> StopAsync(CancellationToken cancellationToken = default)
    {
        Task<InaraPublicationResult> sharedStop;
        lock (stopSync)
        {
            sharedStop = stopTask ??= StopCoreAsync();
        }

        return cancellationToken.CanBeCanceled ? sharedStop.WaitAsync(cancellationToken) : sharedStop;
    }

    /// <inheritdoc />
    public void CancelPendingPublication(bool discardRetainedReports = false)
    {
        if (stopping || disposed)
        {
            return;
        }

        InaraSession? capturedSession = session;
        string? account = capturedSession is not null
            ? capturedSession.FrontierId.ToUpperInvariant() + ":" + capturedSession.Commander.ToUpperInvariant()
            : null;
        ClearPublicationAuthorization();
        queue.TakeAll();
        if (discardRetainedReports)
        {
            UploadPublisherHelpers.ClearRetainedAccount(outbox, account, log, "Inara");
        }
    }

    /// <summary>Finalizes authorized session work and releases resources while preserving durable pending reports.</summary>
    private async Task<InaraPublicationResult> StopCoreAsync()
    {
        stopping = true;
        await lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        using var shutdownCancellation = new CancellationTokenSource(ShutdownTimeout);
        try
        {
            return await FinalizeCurrentSessionAsync(shutdownCancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                disposed = true;
                ClearPublicationAuthorization();
                queue.TakeAll();
                await lifetimeCancellation.CancelAsync().ConfigureAwait(false);
                activeSend.Dispose();
                if (ownsHttpClient)
                {
                    httpClient.Dispose();
                }

                lifetimeCancellation.Dispose();
                outbox?.Dispose();
            }
            finally
            {
                lifecycleGate.Release();
            }
        }
    }

    public void Dispose()
    {
        privacy?.Changed -= PrivacyChanged;
        using var shutdownCancellation = new CancellationTokenSource(ShutdownTimeout);
        try
        {
            StopAsync(shutdownCancellation.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // The shared stop continues safely after the bounded synchronous wait.
        }
    }

    internal static bool CanPrepareUpload(string? apiKey, bool isLive, bool isBeta)
    {
        return !string.IsNullOrWhiteSpace(apiKey) && isLive && !isBeta;
    }

    internal static bool CanUpload(string? apiKey, bool isLive, bool isBeta, bool inMulticrew)
    {
        return CanPrepareUpload(apiKey, isLive, isBeta) && !inMulticrew;
    }

    internal static bool IsBetaVersion(string? gameVersion) => UploadPublisherHelpers.IsBetaVersion(gameVersion);

    internal static bool IsLiveVersion(string? gameVersion, bool isOdyssey) =>
        UploadPublisherHelpers.IsLiveVersion(gameVersion, isOdyssey);

    /// <summary>Rejects declared journal identities that do not match the active commander session.</summary>
    private bool JournalIdentityMatchesSession(JObject entry) =>
        session is not null
        && UploadPublisherHelpers.JournalIdentityMatchesSession(entry, session.Commander, session.FrontierId);

    private void ApplyPublicationState(JournalEventEnvelope journalEvent, JObject entry)
    {
        string eventName = journalEvent.EventName;
        JToken? multicrewToken = entry["Multicrew"];
        bool journalSaysMulticrew = multicrewToken?.Type == JTokenType.Boolean && multicrewToken.Value<bool>();
        bool entersOrContinuesMulticrew =
            mapper.InMulticrew || eventName is "JoinACrew" or "ChangeCrewRole" || journalSaysMulticrew;
        if (entersOrContinuesMulticrew && eventName is not "QuitACrew" and not "LoadGame" and not "Fileheader")
        {
            return;
        }

        publicationState.Apply(journalEvent);
    }

    private InaraContext CreateContext(InaraPublicationUpdate? update)
    {
        bool useSharedFallback = update is not null && update.AllowSharedData && update.JournalEvents.Count == 1;
        return new InaraContext(
            session?.Commander,
            session?.FrontierId,
            publicationState.SystemName,
            publicationState.StationName,
            publicationState.BodyName ?? (useSharedFallback ? update!.Status?.BodyName ?? update.BodyName : null),
            publicationState.ShipType,
            publicationState.ShipId,
            publicationState.ShipName,
            publicationState.ShipIdent,
            useSharedFallback ? update!.Status?.InTaxi : null
        );
    }

    private bool IsSendDue()
    {
        lock (sendStateSync)
        {
            return !activeSend.HasActiveLocked && nextSendAt is { } deadline && timeProvider.GetUtcNow() >= deadline;
        }
    }

    private bool UpdatePublicationAuthorization(InaraPublicationOptions options, out bool authorizationChanged)
    {
        bool canPrepare = session is not null && CanPrepareUpload(options.ApiKey, session.IsLive, session.IsBeta);
        string? normalizedApiKey = canPrepare ? options.ApiKey!.Trim() : null;
        CancellationTokenSource? cancellation;
        lock (sendStateSync)
        {
            if (string.Equals(authorizedApiKey, normalizedApiKey, StringComparison.Ordinal))
            {
                authorizationChanged = false;
                return canPrepare;
            }

            authorizationChanged = true;
            authorizedApiKey = normalizedApiKey;
            authorizationGeneration++;
            cancellation = activeSend.ActiveCancellationLocked;
            if (!canPrepare)
            {
                nextSendAt = null;
            }
        }

        cancellation?.Cancel();
        return canPrepare;
    }

    private void ClearPublicationAuthorization()
    {
        CancellationTokenSource? cancellation;
        lock (sendStateSync)
        {
            authorizedApiKey = null;
            authorizationGeneration++;
            nextSendAt = null;
            cancellation = activeSend.ActiveCancellationLocked;
        }

        cancellation?.Cancel();
    }

    private bool IsPublicationAuthorized(long generation)
    {
        lock (sendStateSync)
        {
            return !disposed && authorizedApiKey is not null && authorizationGeneration == generation;
        }
    }

    private int PendingLimit =>
        privacy is null ? InaraEventQueue.DefaultMaximumCount : JournalUploadPrivacy.ExpeditionMaximumReports;

    private bool HasReleasableEvents() =>
        queue.HasSendable(item => privacy?.CanSend(session?.Commander, item.Timestamp) ?? true);

    /// <summary>Restores event chronology so held reports cannot hide earlier released reports after recovery.</summary>
    private static DateTimeOffset CapturedAt(InaraEvent item) =>
        DateTimeOffset.TryParse(
            item.Timestamp,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTimeOffset at
        )
            ? at
            : DateTimeOffset.MaxValue;

    /// <summary>Starts one authorized batch within the provider rate limit and current retry deadline.</summary>
    private bool TryStartBackgroundSend(bool force, out DateTimeOffset? rateLimitedUntil)
    {
        lock (sendStateSync)
        {
            rateLimitedUntil = null;
            if (disposed || activeSend.HasActiveLocked)
            {
                return activeSend.HasActiveLocked;
            }

            if (!HasReleasableEvents())
            {
                return false;
            }
            DateTimeOffset now = timeProvider.GetUtcNow();
            if (outbox?.NotBefore is { } retainedDeadline && now < retainedDeadline)
            {
                return false;
            }
            if (IsRateLimited(now, force, out rateLimitedUntil))
            {
                return false;
            }

            if (!force && (nextSendAt is null || now < nextSendAt.Value))
            {
                return false;
            }

            if (authorizedApiKey is not { } apiKey)
            {
                return false;
            }

            InaraSession? sendSession = session;
            if (sendSession is null)
            {
                return false;
            }

            long generation = authorizationGeneration;
            privacyCancellationRequested = false;
            activeSend.StartLocked(
                token => SendPendingAsync(sendSession, apiKey, generation, token),
                lifetimeCancellation.Token
            );
            return true;
        }
    }

    private bool IsRateLimited(DateTimeOffset now, bool force, out DateTimeOffset? until)
    {
        until = null;
        DateTimeOffset allowedAt = rateLimiter.NextAllowedAt(now);
        if (allowedAt <= now)
        {
            return false;
        }
        if (nextSendAt is null || allowedAt < nextSendAt.Value)
        {
            nextSendAt = allowedAt;
        }
        if (force)
        {
            until = allowedAt;
        }
        return true;
    }

    /// <summary>Captures final session updates and flushes authorized work before a session transition or shutdown.</summary>
    private async Task<InaraPublicationResult> FinalizeCurrentSessionAsync(CancellationToken cancellationToken)
    {
        if (session is null)
        {
            return InaraPublicationResult.Empty;
        }

        InaraPublicationResult completed = await activeSend.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? apiKey;
        lock (sendStateSync)
        {
            apiKey = authorizedApiKey;
        }

        InaraCredentials? credentials = apiKey is null ? null : session.GetCredentials(apiKey);
        if (
            credentials is not null
            && CanUpload(credentials.ApiKey, session.IsLive, session.IsBeta, mapper.InMulticrew)
        )
        {
            IReadOnlyList<InaraEvent> finalEvents = mapper.Process(
                new JObject { [TimestampKey] = timeProvider.GetUtcNow().ToString("O"), [EventKey] = "Shutdown" },
                CreateContext(update: null),
                collectEvents: true
            );
            if (finalEvents.Count > 0)
            {
                EnqueueCaptured(credentials.ApiKey, finalEvents, out _);
            }
        }

        InaraPublicationResult flushed = await FlushCoreAsync(cancellationToken).ConfigureAwait(false);
        return Combine(completed, flushed);
    }

    private static InaraPublicationResult Combine(InaraPublicationResult first, InaraPublicationResult second)
    {
        return new InaraPublicationResult(
            first.QueuedEventCount + second.QueuedEventCount,
            first.AcceptedEventCount + second.AcceptedEventCount,
            second.PendingEventCount,
            first.QueuedEventNames.Concat(second.QueuedEventNames).ToArray(),
            first.Warnings.Concat(second.Warnings).ToArray()
        );
    }

    /// <summary>Submits mapped events and checkpoints only final outcomes while preserving deferred reports.</summary>
    private async Task<InaraPublicationResult> SendPendingAsync(
        InaraSession sendSession,
        string apiKey,
        long generation,
        CancellationToken cancellationToken
    )
    {
        List<InaraQueuedEvent> batch = queue.TakeBatch(
            apiKey,
            MaximumEventsPerRequest,
            out int discarded,
            item => privacy?.CanSend(sendSession.Commander, item.Timestamp) ?? true
        );
        lock (sendStateSync)
        {
            nextSendAt = null;
            activeBatchCount = batch.Count;
        }

        if (batch.Count == 0)
        {
            return discarded == 0
                ? InaraPublicationResult.Empty
                : CreateSendResult(
                    0,
                    [$"Inara discarded {discarded} queued event(s) after the commander API key changed or was cleared."]
                );
        }

        var warnings = new List<string>();
        if (discarded > 0)
        {
            warnings.Add(
                $"Inara discarded {discarded} queued event(s) after the commander API key changed or was cleared."
            );
        }
        InaraQueuedEvent[] capturedBatch = batch.ToArray();
        var attempt = new InaraUploadAttempt(apiKey);
        InaraPublicationResult result;
        try
        {
            outbox?.DeferUntil(timeProvider.GetUtcNow() + SendInterval);
            result = await SendBatchAsync(sendSession, apiKey, generation, batch, warnings, attempt, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            result = HandleSendCancellation(generation, batch, warnings, exception);
        }
        catch (Exception exception)
        {
            result = HandleSendException(batch, warnings, exception, attempt);
        }
        finally
        {
            CheckpointBatch(capturedBatch, generation, warnings);
            lock (sendStateSync)
            {
                activeBatchCount = 0;
            }
        }

        return result with
        {
            Warnings = result.Warnings.Select(attempt.Redact).ToArray(),
        };
    }

    private async Task<InaraPublicationResult> SendBatchAsync(
        InaraSession sendSession,
        string apiKey,
        long generation,
        List<InaraQueuedEvent> batch,
        List<string> warnings,
        InaraUploadAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        if (!IsPublicationAuthorized(generation))
        {
            return DiscardUnauthorizedBatch(batch, warnings);
        }

        if (!CanPrepareUpload(apiKey, sendSession.IsLive, sendSession.IsBeta))
        {
            return InaraPublicationResult.Empty;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(apiKey, batch[0].ApiKey, StringComparison.Ordinal))
        {
            warnings.Add($"Inara discarded {batch.Count} queued event(s) after the commander API key changed.");
            ScheduleNextAttempt(transientFailure: false);
            return CreateSendResult(0, warnings);
        }

        InaraCredentials? credentials = sendSession.GetCredentials(apiKey);
        if (credentials is null)
        {
            return InaraPublicationResult.Empty;
        }

        byte[]? payloadBytes = BuildBoundedPayload(credentials, batch, warnings);
        if (payloadBytes is null)
        {
            ScheduleNextAttempt(transientFailure: false);
            return CreateSendResult(0, warnings);
        }

        return await SendPayloadAsync(generation, batch, payloadBytes, warnings, attempt, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<InaraPublicationResult> SendPayloadAsync(
        long generation,
        List<InaraQueuedEvent> batch,
        byte[] payloadBytes,
        List<string> warnings,
        InaraUploadAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new ByteArrayContent(payloadBytes),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        if (!IsPublicationAuthorized(generation))
        {
            return DiscardUnauthorizedBatch(batch, warnings);
        }

        cancellationToken.ThrowIfCancellationRequested();
        rateLimiter.Record(timeProvider.GetUtcNow());
        attempt.Stage = "sending request";
        using HttpResponseMessage response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        attempt.HttpStatusCode = (int)response.StatusCode;
        return await InterpretSendResponseAsync(response, batch, warnings, attempt, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<InaraPublicationResult> InterpretSendResponseAsync(
        HttpResponseMessage response,
        List<InaraQueuedEvent> batch,
        List<string> warnings,
        InaraUploadAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        string reason = UploadPublisherHelpers.SafeStatusText(attempt.Redact(response.ReasonPhrase ?? string.Empty));
        if (IsTransient((int)response.StatusCode, reason))
        {
            return DeferBatch(
                batch,
                warnings,
                $"Inara upload was deferred after HTTP {(int)response.StatusCode} ({reason}); {batch.Count} event(s) were retained.",
                UploadPublisherHelpers.GetRetryAfter(response.Headers.RetryAfter, timeProvider.GetUtcNow())
            );
        }

        if (!IsSuccess((int)response.StatusCode) && response.StatusCode != System.Net.HttpStatusCode.BadRequest)
        {
            warnings.Add($"Inara rejected {batch.Count} event(s) with HTTP {(int)response.StatusCode} ({reason}).");
            ScheduleNextAttempt(transientFailure: false);
            return CreateSendResult(0, warnings);
        }

        attempt.Stage = "reading response";
        string body = await BoundedHttpContent
            .ReadStringAsync(response.Content, MaximumResponseBytes, "Inara response", cancellationToken)
            .ConfigureAwait(false);
        attempt.Stage = "parsing response";
        return ProcessInaraResponseBody(body, batch, warnings, attempt);
    }

    private InaraPublicationResult DiscardUnauthorizedBatch(List<InaraQueuedEvent> batch, List<string> warnings)
    {
        warnings.Add($"Inara discarded {batch.Count} event(s) after publication authorization changed.");
        return CreateSendResult(0, warnings);
    }

    private InaraPublicationResult HandleSendCancellation(
        long generation,
        List<InaraQueuedEvent> batch,
        List<string> warnings,
        OperationCanceledException exception
    )
    {
        if (!IsPublicationAuthorized(generation))
        {
            warnings.Add(
                $"Inara cancelled {batch.Count} event(s) after publication was disabled or its authorization changed."
            );
            return CreateSendResult(0, warnings);
        }

        Requeue(batch, warnings);
        if (privacyCancellationRequested)
        {
            return CreateSendResult(0, warnings);
        }
        throw exception;
    }

    private InaraPublicationResult HandleSendException(
        List<InaraQueuedEvent> batch,
        List<string> warnings,
        Exception exception,
        InaraUploadAttempt attempt
    )
    {
        Requeue(batch, warnings);
        ScheduleNextAttempt(transientFailure: true);
        string detail =
            attempt.Stage == "parsing response" && exception is InvalidDataException
                ? " " + exception.Message
                : string.Empty;
        warnings.Add(
            $"Inara upload was deferred ({exception.GetType().Name}; {attempt.Describe()}); {batch.Count} event(s) were retained.{detail}"
        );
        string stack = string.Join(
            " <- ",
            new StackTrace(exception, false)
                .GetFrames()
                .Take(8)
                .Select(frame => frame.GetMethod())
                .Where(method => method is not null)
                .Select(method => $"{method!.DeclaringType?.Name}.{method.Name}")
        );
        WriteLog(
            $"Inara upload diagnostic: {attempt.Describe()}; exception={exception.GetType().Name}; stack={stack}.{detail}"
        );
        return CreateSendResult(0, warnings);
    }

    private byte[]? BuildBoundedPayload(
        InaraCredentials credentials,
        List<InaraQueuedEvent> batch,
        List<string> warnings
    )
    {
        while (true)
        {
            JObject payload = InaraPayloadBuilder.Build(
                appVersion,
                credentials,
                batch.Select(item => item.Event).ToArray()
            );
            byte[] payloadBytes = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
            if (payloadBytes.Length <= MaximumPayloadBytes)
            {
                lock (sendStateSync)
                {
                    activeBatchCount = batch.Count;
                }

                return payloadBytes;
            }

            if (batch.Count == 1)
            {
                warnings.Add(
                    $"Inara skipped one oversized event ({payloadBytes.Length:N0} bytes). No journal processing was affected."
                );
                batch.Clear();
                lock (sendStateSync)
                {
                    activeBatchCount = 0;
                }

                return null;
            }

            int splitAt = batch.Count / 2;
            InaraQueuedEvent[] tail = batch.Skip(splitAt).ToArray();
            batch.RemoveRange(splitAt, batch.Count - splitAt);
            Requeue(tail, warnings);
        }
    }

    private void Requeue(IReadOnlyCollection<InaraQueuedEvent> batch, List<string> warnings)
    {
        int dropped = queue.Requeue(batch, PendingLimit);
        if (dropped > 0)
        {
            warnings.Add($"Inara discarded {dropped} oldest queued event(s) to keep its local backlog bounded.");
        }
    }

    private void ScheduleNextAttempt(bool transientFailure, TimeSpan? retryAfter = null)
    {
        lock (sendStateSync)
        {
            if (transientFailure)
            {
                consecutiveTransientFailures++;
            }
            else
            {
                consecutiveTransientFailures = 0;
            }

            if (queue.Count == 0)
            {
                nextSendAt = null;
                return;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            TimeSpan delay = transientFailure
                ? UploadPublisherHelpers.ComputeBackoffDelay(SendInterval, consecutiveTransientFailures)
                : TimeSpan.Zero;
            if (!transientFailure && queue.HasOnlyInventoryReplaceKeys())
            {
                delay = InventoryIdleInterval;
            }

            if (retryAfter is { } requestedDelay && requestedDelay > delay)
            {
                delay = requestedDelay;
            }

            DateTimeOffset candidate = now + delay;
            DateTimeOffset allowedAt = rateLimiter.NextAllowedAt(now);
            if (allowedAt > candidate)
            {
                candidate = allowedAt;
            }

            if (nextSendAt is null || candidate > nextSendAt.Value)
            {
                nextSendAt = candidate;
            }
        }
    }

    private InaraPublicationResult DeferBatch(
        IReadOnlyList<InaraQueuedEvent> batch,
        List<string> warnings,
        string warning,
        TimeSpan? retryAfter = null
    )
    {
        Requeue(batch, warnings);
        ScheduleNextAttempt(transientFailure: true, retryAfter);
        warnings.Add(warning);
        return CreateSendResult(0, warnings);
    }

    private InaraPublicationResult ProcessInaraResponseBody(
        string? body,
        List<InaraQueuedEvent> batch,
        List<string> warnings,
        InaraUploadAttempt attempt
    )
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new InvalidDataException("Inara returned an empty response.");
        }

        var result = JObject.Parse(body);
        JObject header = ReadResponseObject(result["header"], "header");
        int headerStatus = ReadResponseStatus(header["eventStatus"], "header.eventStatus");
        InaraStatusText headerText = ReadResponseText(
            header["eventStatusText"],
            "header.eventStatusText",
            warnings,
            attempt
        );
        if (!IsSuccess(headerStatus))
        {
            return HandleUnsuccessfulHeader(headerStatus, headerText, batch, warnings);
        }

        if (result["events"] is not JArray responseEvents)
        {
            throw InvalidResponseField("events", "Array", result["events"]);
        }

        if (responseEvents.Count != batch.Count)
        {
            throw new InvalidDataException(
                $"Inara response field events expected {batch.Count} results; received {responseEvents.Count}."
            );
        }

        return ApplyEventStatuses(responseEvents, batch, warnings, attempt);
    }

    private InaraPublicationResult HandleUnsuccessfulHeader(
        int headerStatus,
        InaraStatusText headerStatusText,
        List<InaraQueuedEvent> batch,
        List<string> warnings
    )
    {
        string detail = headerStatusText.Value;
        if (ShouldRetryStatus(headerStatus, headerStatusText))
        {
            Requeue(batch, warnings);
            ScheduleNextAttempt(transientFailure: true);
            warnings.Add($"Inara deferred {batch.Count} event(s) with API status {headerStatus}: {detail}.");
        }
        else
        {
            warnings.Add($"Inara rejected a batch of {batch.Count} event(s) with API status {headerStatus}: {detail}.");
            ScheduleNextAttempt(transientFailure: false);
        }

        return CreateSendResult(0, warnings);
    }

    private InaraPublicationResult ApplyEventStatuses(
        JArray responseEvents,
        List<InaraQueuedEvent> batch,
        List<string> warnings,
        InaraUploadAttempt attempt
    )
    {
        InaraEventStatus[] statuses = responseEvents
            .Select((eventResult, index) => ReadEventStatus(eventResult, index, warnings, attempt))
            .ToArray();
        InaraQueuedEvent[] transient = statuses
            .Where(item => ShouldRetryStatus(item.Status, item.Text))
            .Select(item => batch[item.Index])
            .ToArray();
        InaraEventStatus[] rejected = statuses
            .Where(item => !IsSuccess(item.Status) && !ShouldRetryStatus(item.Status, item.Text))
            .ToArray();
        if (transient.Length > 0)
        {
            Requeue(transient, warnings);
            ScheduleNextAttempt(transientFailure: true);
            warnings.Add($"Inara deferred {transient.Length} event(s); they were retained for retry.");
        }
        else
        {
            ScheduleNextAttempt(transientFailure: false);
        }

        if (rejected.Length > 0)
        {
            const int maximumReportedFailures = 10;
            foreach (InaraEventStatus item in rejected.Take(maximumReportedFailures))
            {
                warnings.Add(
                    $"Inara rejected {batch[item.Index].Event.Name} with API status {item.Status}: {item.Text.Value}."
                );
            }

            if (rejected.Length > maximumReportedFailures)
            {
                warnings.Add($"Inara rejected {rejected.Length - maximumReportedFailures} additional event(s).");
            }
        }

        InaraEvent[] acceptedEvents = statuses
            .Where(status => IsSuccess(status.Status))
            .Select(item => batch[item.Index].Event)
            .ToArray();
        RecordAcceptedEvents(acceptedEvents);

        return CreateSendResult(acceptedEvents.Length, warnings);
    }

    private static InaraEventStatus ReadEventStatus(
        JToken token,
        int index,
        List<string> warnings,
        InaraUploadAttempt attempt
    )
    {
        string field = $"events[{index}]";
        JObject response = ReadResponseObject(token, field);
        return new InaraEventStatus(
            index,
            ReadResponseStatus(response["eventStatus"], field + ".eventStatus"),
            ReadResponseText(response["eventStatusText"], field + ".eventStatusText", warnings, attempt)
        );
    }

    private static JObject ReadResponseObject(JToken? token, string field)
    {
        return token as JObject ?? throw InvalidResponseField(field, "Object", token);
    }

    private static int ReadResponseStatus(JToken? token, string field)
    {
        return token is JValue { Type: JTokenType.Integer, Value: long status } && status is >= 100 and <= 599
            ? (int)status
            : throw InvalidResponseField(field, "Integer status between 100 and 599", token);
    }

    private static InaraStatusText ReadResponseText(
        JToken? token,
        string field,
        List<string> warnings,
        InaraUploadAttempt attempt
    )
    {
        if (token is null or { Type: JTokenType.Null })
        {
            return new InaraStatusText(UploadPublisherHelpers.SafeStatusText(null), true);
        }

        if (token is JValue { Type: JTokenType.String, Value: string text })
        {
            return new InaraStatusText(
                UploadPublisherHelpers.SafeStatusText(attempt.Redact(text)),
                string.IsNullOrWhiteSpace(text)
            );
        }

        warnings.Add(
            $"Inara response field {field} expected String or Null; received {token.Type}. Optional status text was ignored."
        );
        return new InaraStatusText(UploadPublisherHelpers.SafeStatusText(null), true);
    }

    private static InvalidDataException InvalidResponseField(string field, string expected, JToken? token)
    {
        return new InvalidDataException(
            $"Inara response field {field} expected {expected}; received {token?.Type.ToString() ?? "Missing"}."
        );
    }

    private static bool ShouldRetryStatus(int statusCode, InaraStatusText statusText)
    {
        // An unexplained 400 may be a temporary rate limit. Preserve its reports
        // and use ScheduleNextAttempt's capped exponential retry cadence.
        return (statusCode == 400 && statusText.IsAmbiguous) || IsTransient(statusCode, statusText.Value);
    }

    private sealed record InaraStatusText(string Value, bool IsAmbiguous);

    private sealed record InaraEventStatus(int Index, int Status, InaraStatusText Text);

    private sealed class InaraUploadAttempt(string apiKey)
    {
        public string Stage { get; set; } = "preparing request";

        public int? HttpStatusCode { get; set; }

        public string Redact(string value) => value.Replace(apiKey, "<REDACTED>", StringComparison.Ordinal);

        public string Describe() =>
            $"stage={Stage}; http={HttpStatusCode?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}";
    }

    private void RecordAcceptedEvents(InaraEvent[] acceptedEvents)
    {
        if (acceptedEventLog is null || acceptedEvents.Length == 0)
        {
            return;
        }

        try
        {
            acceptedEventLog.RecordRange(
                acceptedEvents.Select(item => (item.Name, item.Timestamp, SummarizeAcceptedEvent(item)))
            );
        }
        catch
        {
            // Detail logging must never interrupt journal publication or requeue
            // an already-accepted batch.
        }
    }

    private InaraPublicationResult CreateSendResult(int accepted, IReadOnlyList<string> warnings)
    {
        if (
            UploadPublisherHelpers.TryFormatSuccessWindow(
                successfulUploads,
                accepted,
                "Inara",
                "Inara event",
                "Inara events"
            ) is
            { } summary
        )
        {
            WriteLog(summary);
        }

        return new InaraPublicationResult(0, accepted, queue.Count, [], warnings);
    }

    private void WriteLog(string message) => UploadPublisherHelpers.SafeLog(log, message);

    private static string? SummarizeAcceptedEvent(InaraEvent acceptedEvent)
    {
        if (acceptedEvent.Data is not JObject data)
        {
            return null;
        }

        return data.Value<string>("starsystemName") ?? data.Value<string>("stationName");
    }

    private int GetPendingCount()
    {
        lock (sendStateSync)
        {
            return authorizedApiKey is null ? 0 : queue.Count + activeBatchCount;
        }
    }

    /// <summary>Adds eligible cargo, materials, and backpack snapshots from the current monitor update.</summary>
    private static async Task<JObject> AddSidecarDataAsync(
        JObject entry,
        JournalEventEnvelope journalEvent,
        CargoSnapshot? cargo,
        string? journalPath,
        bool allowSharedData,
        List<string> warnings,
        CancellationToken cancellationToken
    )
    {
        bool needsCargo =
            journalEvent.EventName == "Cargo"
            && string.Equals(entry.Value<string>("Vessel"), "Ship", StringComparison.OrdinalIgnoreCase)
            && entry["Inventory"] is not JArray;
        string[] lockerSections = new[] { "Items", "Components", "Data", "Consumables" };
        bool needsLocker =
            journalEvent.EventName == "ShipLocker" && lockerSections.Any(section => entry[section] is not JArray);
        if (!allowSharedData && (needsCargo || needsLocker))
        {
            return entry;
        }

        if (
            needsCargo
            && cargo is not null
            && string.Equals(cargo.Vessel, "Ship", StringComparison.OrdinalIgnoreCase)
            && journalEvent.Timestamp is { } cargoEventTime
            && cargo.Timestamp >= cargoEventTime
        )
        {
            var augmented = (JObject)entry.DeepClone();
            augmented["Inventory"] = new JArray(
                cargo.Inventory.Select(item => new JObject
                {
                    ["Name"] = item.Name,
                    ["Name_Localised"] = item.LocalizedName,
                    ["Count"] = item.Count,
                    ["Stolen"] = item.Stolen,
                })
            );
            return augmented;
        }

        if (!needsLocker || string.IsNullOrWhiteSpace(journalPath))
        {
            return entry;
        }

        string? directory = Path.GetDirectoryName(journalPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return entry;
        }

        string path = Path.Combine(directory, "ShipLocker.json");
        if (!File.Exists(path))
        {
            return entry;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            var sidecar = JObject.Parse(content);
            if (
                sidecar.Value<string>(EventKey) != "ShipLocker"
                || !DateTimeOffset.TryParse(
                    sidecar.Value<string>(TimestampKey),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,
                    out DateTimeOffset capturedAt
                )
                || journalEvent.Timestamp is not { } eventTime
                || capturedAt < eventTime
            )
            {
                warnings.Add("Inara ignored a stale or mismatched ShipLocker.json snapshot.");
                return entry;
            }
            sidecar[EventKey] = journalEvent.EventName;
            sidecar[TimestampKey] = entry[TimestampKey]?.DeepClone();
            return sidecar;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            warnings.Add($"Inara could not read ShipLocker.json: {exception.Message}");
            return entry;
        }
    }

    private static bool IsTransient(int statusCode, string? statusText = null)
    {
        if (UploadPublisherHelpers.IsTransientHttpStatus(statusCode))
        {
            return true;
        }

        if (statusCode != 400 || string.IsNullOrWhiteSpace(statusText))
        {
            return false;
        }

        return statusText.Contains("rate", StringComparison.OrdinalIgnoreCase)
            || statusText.Contains("revoke", StringComparison.OrdinalIgnoreCase)
            || statusText.Contains("too many", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSuccess(int statusCode)
    {
        return statusCode is >= 200 and <= 299;
    }

    /// <summary>
    /// Caps attempted Inara POSTs to <see cref="MaximumPostsPerWindow"/> per rolling
    /// <see cref="RateLimitWindow"/>. Timestamps are pruned when <c>now - t &gt;= window</c>.
    /// </summary>
    private sealed class InaraWriteRateLimiter
    {
        private readonly Lock sync = new();
        private readonly Queue<DateTimeOffset> posts = new();

        public void Record(DateTimeOffset utcNow)
        {
            lock (sync)
            {
                Prune(utcNow);
                posts.Enqueue(utcNow);
            }
        }

        public DateTimeOffset NextAllowedAt(DateTimeOffset utcNow)
        {
            lock (sync)
            {
                Prune(utcNow);
                if (posts.Count < MaximumPostsPerWindow)
                {
                    return utcNow;
                }

                return posts.Peek() + RateLimitWindow;
            }
        }

        private void Prune(DateTimeOffset utcNow)
        {
            while (posts.Count > 0 && utcNow - posts.Peek() >= RateLimitWindow)
            {
                posts.Dequeue();
            }
        }
    }
}

public sealed record InaraPublicationOptions(
    string? ApiKey,
    string? CommanderName,
    string? FrontierId,
    string? GameVersion,
    bool IsOdyssey
)
{
    public override string ToString() =>
        $"InaraPublicationOptions {{ HasApiKey = {!string.IsNullOrWhiteSpace(ApiKey)}, CommanderName = {CommanderName}, FrontierId = {FrontierId}, GameVersion = {GameVersion}, IsOdyssey = {IsOdyssey} }}";
}

public sealed record InaraPublicationUpdate(
    IReadOnlyList<JournalEventEnvelope> JournalEvents,
    EliteStatus? Status,
    CargoSnapshot? Cargo,
    string? JournalPath,
    bool AllowPublishing,
    bool AllowSharedData,
    string? SystemName,
    string? StationName,
    string? BodyName,
    string? ShipType,
    long? ShipId,
    string? ShipName,
    string? ShipIdent,
    InaraPublicationOptions Options
);

public sealed record InaraPublicationResult(
    int QueuedEventCount,
    int AcceptedEventCount,
    int PendingEventCount,
    IReadOnlyList<string> QueuedEventNames,
    IReadOnlyList<string> Warnings
)
{
    public static InaraPublicationResult Empty { get; } = new(0, 0, 0, [], []);
}
