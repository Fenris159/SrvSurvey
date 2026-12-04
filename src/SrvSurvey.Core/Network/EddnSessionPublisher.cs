using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Network;

// EDDN contract: https://github.com/EDCD/EDDN/blob/live/docs/Developers.md
// Event selection, companion validation, and signal batching follow the proven
// EDMarketConnector implementation in plugins/eddn.py.
/// <summary>
/// Publishes one immutable Commander journal session. The application publisher
/// replaces and disposes this module when journal series or Commander changes.
/// </summary>
internal sealed class EddnSessionPublisher : IDisposable
{
    private const string EventProperty = "event";
    private const string FileheaderEvent = "Fileheader";
    private const string LoadGameEvent = "LoadGame";
    private const string GameVersionProperty = "gameversion";
    private const string BuildProperty = "build";

    private static readonly HashSet<string> JournalEvents = new(StringComparer.Ordinal)
    {
        "CodexEntry",
        "ScanOrganic",
        "ApproachSettlement",
        "DockingGranted",
        "DockingDenied",
        "FSSAllBodiesFound",
        "FSSBodySignals",
        "FSSDiscoveryScan",
        "NavBeaconScan",
        "ScanBaryCentre",
        "Docked",
        "FSDJump",
        "CarrierJump",
        "Scan",
        "Location",
        "SAASignalsFound",
    };

    private readonly Lock sync = new();
    private readonly Lock companionTasksSync = new();
    private readonly Lock enqueueSync = new();
    private readonly IEddnSessionSink sink;
    private readonly string commander;
    private readonly string softwareName;
    private readonly string softwareVersion;
    private readonly string? journalDirectory;
    private readonly bool hasJournalSeries;
    private readonly Action<string> log;
    private readonly Func<string, JObject, CancellationToken, Task<EddnCompanionReadResult>> companionReader;
    private readonly CancellationTokenSource disposal = new();
    private CancellationTokenSource companionActivity = new();
    private readonly List<JObject> pendingSignals = [];
    private readonly List<string> pendingSignalIdentities = [];
    private readonly List<Guid> unverifiedBuildMessageIds = [];
    private readonly Dictionary<string, (string Value, DateTimeOffset? Timestamp)> stationSignatures = new(
        StringComparer.Ordinal
    );
    private readonly HashSet<Task> companionTasks = [];
    private EddnSignalBatchContext? pendingSignalContext;
    private EddnLocationContext? location;
    private DateTimeOffset? systemEnteredAt;
    private string? statusBodyName;
    private EliteStatus? currentStatus;
    private string? trackedBodyName;
    private int? trackedBodyId;
    private string gameVersion;
    private string gameBuild;
    private bool hasEventGameMetadata;
    private bool hasFileheaderGameVersion;
    private bool hasFileheaderGameBuild;
    private bool confirmedBetaClient;
    private int? lastJournalPart;
    private bool? fileheaderIsLegacy;
    private bool? horizons;
    private bool? odyssey;
    private bool isCrewMember;
    private bool sharingEnabled;
    private bool publishingSuspended;
    private bool companionDataAllowed = true;
    private int disposeStarted;
    private bool accepting = true;
    private bool disposed;
    private long sessionGeneration;

    internal EddnSessionPublisher(
        IEddnSessionSink sink,
        UploadPayloadHeader header,
        string? journalDirectory,
        Action<string>? log = null,
        Func<string, JObject, CancellationToken, Task<EddnCompanionReadResult>>? companionReader = null,
        bool hasJournalSeries = false
    )
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(header);
        if (string.IsNullOrWhiteSpace(header.uploaderID))
        {
            throw new ArgumentException("An EDDN session requires a Commander name.", nameof(header));
        }

        this.sink = sink;
        commander = header.uploaderID;
        softwareName = header.softwareName;
        softwareVersion = header.softwareVersion;
        gameVersion = NormalizeHeaderValue(header.gameversion);
        gameBuild = NormalizeHeaderValue(header.gamebuild);
        this.journalDirectory = journalDirectory;
        this.hasJournalSeries = hasJournalSeries;
        this.log = log ?? (_ => { });
        this.companionReader =
            companionReader
            ?? (
                (folder, journalEvent, cancellationToken) =>
                    EddnCompanionFileReader.read(folder, journalEvent, cancellationToken: cancellationToken)
            );
    }

    internal string Commander => commander;

    internal void SetEnabled(bool enabled)
    {
        bool cancelCompanionReads = false;
        lock (sync)
        {
            if (disposed || sharingEnabled == enabled)
            {
                return;
            }

            sharingEnabled = enabled;
            sessionGeneration++;
            if (!enabled)
            {
                ClearTransientStateLocked();
                cancelCompanionReads = true;
            }
        }

        if (cancelCompanionReads)
        {
            ResetCompanionActivity();
        }
    }

    internal void SetSuspended(bool suspended)
    {
        bool cancelCompanionReads = false;
        lock (sync)
        {
            if (disposed || publishingSuspended == suspended)
            {
                return;
            }

            publishingSuspended = suspended;
            sessionGeneration++;
            if (suspended)
            {
                ClearTransientStateLocked();
                cancelCompanionReads = true;
            }
        }

        if (cancelCompanionReads)
        {
            ResetCompanionActivity();
        }
    }

    /// <summary>Updates session context and projects eligible journal activity while flushing completed signal batches.</summary>
    internal EddnPublicationResult Apply(EddnApplyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        SetCompanionDataAllowed(request.AllowSharedData);
        var published = new List<EddnPublishedEvent>();
        var warnings = new List<string>();

        bool suspended;
        lock (sync)
        {
            SyncFallbackGameMetadataLocked(request);
            suspended = publishingSuspended;
        }

        if (request.Enabled && request.AllowPublishing && suspended && request.JournalEvents.Count > 0)
        {
            warnings.Add(
                "EDDN sharing is paused while multiple Elite windows are active; pending uploads were preserved."
            );
        }

        int? requestJournalPart = GetJournalPartNumber(request.JournalPath);
        foreach (JournalEventEnvelope journalEvent in request.JournalEvents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JObject raw;
            try
            {
                raw = ParseRawJson(journalEvent.RawJson);
            }
            catch (JsonException exception)
            {
                warnings.Add($"EDDN skipped {journalEvent.EventName}: {exception.Message}");
                continue;
            }

            int? eventJournalPart = GetEnvelopeJournalPartNumber(journalEvent, requestJournalPart);
            if (!ProcessJournalEvent(journalEvent, raw, request, published, warnings, eventJournalPart))
            {
                break;
            }

            if (eventJournalPart.HasValue)
            {
                lock (sync)
                {
                    if (lastJournalPart is null || journalEvent.IsVerifiedJournalContinuation)
                    {
                        lastJournalPart = eventJournalPart;
                    }
                }
            }
        }

        // Flush each monitor batch, including trailing signals, before the publisher completes its durable write barrier.
        SignalBatch? remaining;
        lock (sync)
        {
            remaining = TakeSignalBatchLocked();
        }
        if (remaining is not null)
        {
            PublishSignalBatch(remaining, published, warnings);
        }

        return new EddnPublicationResult(published, warnings);
    }

    /// <summary>Revokes pending companion reads without pausing delivery of captured reports or clearing journal context.</summary>
    internal void SetCompanionDataAllowed(bool allowed)
    {
        lock (enqueueSync)
        {
            lock (sync)
            {
                if (disposed || companionDataAllowed == allowed)
                {
                    return;
                }
                companionDataAllowed = allowed;
                sessionGeneration++;
            }
        }
        if (!allowed)
        {
            ResetCompanionActivity();
        }
    }

    internal async Task WaitForCompanionReadsAsync(CancellationToken cancellationToken = default)
    {
        Task[] tasks;
        lock (companionTasksSync)
        {
            tasks = companionTasks.ToArray();
        }

        if (tasks.Length > 0)
        {
            await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeStarted, 1) != 0)
        {
            return;
        }

        SignalBatch? batch;
        lock (enqueueSync)
        {
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }

                batch = TakeSignalBatchLocked();
                disposed = true;
                accepting = false;
                stationSignatures.Clear();
            }

            disposal.Cancel();
        }

        Task[] tasks;
        lock (companionTasksSync)
        {
            tasks = companionTasks.ToArray();
        }

        try
        {
            Task.WhenAll(tasks).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            WriteLog(
                "EDDN companion-file processing stopped during session shutdown: "
                    + exception.GetBaseException().Message
            );
        }

        if (batch is not null)
        {
            PublishSignalBatch(batch, null, null, allowDisposedBatch: true);
        }

        disposal.Dispose();
        lock (companionTasksSync)
        {
            companionActivity.Dispose();
        }
    }

    /// <summary>Projects one captured source record with its session context and replay identity.</summary>
    private bool ProcessJournalEvent(
        JournalEventEnvelope journalEvent,
        JObject raw,
        EddnApplyRequest request,
        List<EddnPublishedEvent> published,
        List<string> warnings,
        int? requestJournalPart
    )
    {
        string eventName = journalEvent.EventName;
        if (!MatchesCapturedCommander(eventName, raw, warnings))
        {
            return false;
        }

        if (eventName == FileheaderEvent)
        {
            FlushPendingSignals(published, warnings);
        }

        CapturedEventState? captured = CaptureEventState(
            eventName,
            raw,
            request,
            journalEvent.IsVerifiedJournalContinuation,
            requestJournalPart
        );
        if (captured is null)
        {
            return false;
        }

        string? sourceRecordIdentity = journalEvent.SourceRecordIdentity is null
            ? null
            : JournalUploadIdentity.Capture(journalEvent);
        captured = captured with { SourceRecordIdentity = sourceRecordIdentity };
        if (captured.SignalBatch is not null)
        {
            PublishSignalBatch(captured.SignalBatch, published, warnings);
        }

        if (eventName == "FSSSignalDiscovered")
        {
            BufferSignal(
                raw,
                captured.Context,
                captured.Header,
                request.AllowPublishing,
                captured.SessionGeneration,
                sourceRecordIdentity
            );
            return true;
        }

        if (
            captured.SuppressForCrew
            || !CanPublishNow(request.AllowPublishing, captured.SessionGeneration, out long ingestionGeneration)
        )
        {
            return true;
        }

        if (EddnMessageSanitizer.isCompanionEvent(eventName))
        {
            return ProcessCompanionEvent(eventName, raw, request, captured, ingestionGeneration, warnings);
        }

        if (
            JournalEvents.Contains(eventName)
            && !(eventName == "ScanOrganic" && raw.Value<string>("ScanType") == "Analyse")
        )
        {
            PublishJournalEvent(eventName, raw, captured, ingestionGeneration, published, warnings);
        }

        return true;
    }

    private bool MatchesCapturedCommander(string eventName, JObject raw, List<string> warnings)
    {
        if (eventName != LoadGameEvent)
        {
            return true;
        }

        string? eventCommander = raw.Value<string>("Commander");
        if (
            string.IsNullOrWhiteSpace(eventCommander)
            || eventCommander.Equals(commander, StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }

        StopForCommanderChange(eventCommander);
        warnings.Add(
            $"EDDN stopped the captured '{commander}' session because LoadGame identified Commander '{eventCommander}'."
        );
        return false;
    }

    /// <summary>Captures session and body evidence under the session lock without borrowing stale Status after a jump.</summary>
    private CapturedEventState? CaptureEventState(
        string eventName,
        JObject raw,
        EddnApplyRequest request,
        bool isVerifiedContinuation,
        int? requestJournalPart
    )
    {
        bool cancelCompanionReads = false;
        Guid[]? betaDiscardIds = null;
        CapturedEventState? captured;
        if (eventName is FileheaderEvent or LoadGameEvent)
        {
            lock (enqueueSync)
            {
                captured = CaptureEventStateLocked(
                    eventName,
                    raw,
                    request,
                    isVerifiedContinuation,
                    requestJournalPart,
                    out cancelCompanionReads,
                    out betaDiscardIds
                );
            }
        }
        else
        {
            captured = CaptureEventStateLocked(
                eventName,
                raw,
                request,
                isVerifiedContinuation,
                requestJournalPart,
                out cancelCompanionReads,
                out betaDiscardIds
            );
        }

        if (betaDiscardIds is { Length: > 0 })
        {
            sink.DiscardPendingMessages(betaDiscardIds);
        }

        if (cancelCompanionReads)
        {
            ResetCompanionActivity();
        }

        return captured;
    }

    private CapturedEventState? CaptureEventStateLocked(
        string eventName,
        JObject raw,
        EddnApplyRequest request,
        bool isVerifiedContinuation,
        int? requestJournalPart,
        out bool cancelCompanionReads,
        out Guid[]? betaDiscardIds
    )
    {
        cancelCompanionReads = false;
        betaDiscardIds = null;
        lock (sync)
        {
            if (disposed || !accepting)
            {
                return null;
            }

            SignalBatch? signalBatch = eventName == "FSSSignalDiscovered" ? null : TakeSignalBatchLocked();
            DateTimeOffset? eventTimestamp = EddnMessageSanitizer.GetEventTimestamp(raw);
            EddnLocationContext? eventLocation = EddnMessageSanitizer.getLocation(raw);
            if (eventLocation is not null)
            {
                if (
                    location?.systemAddress != eventLocation.systemAddress
                    || location.systemName != eventLocation.systemName
                )
                {
                    systemEnteredAt = eventTimestamp;
                }
                location = eventLocation;
                ClearTrackedBodyLocked();
            }
            else if (eventName is "FSDJump" or "CarrierJump" or "Location")
            {
                location = null;
                systemEnteredAt = null;
                ClearTrackedBodyLocked();
            }

            currentStatus = request.AllowSharedData ? request.Status : null;
            UpdateBodyContextLocked(raw);
            statusBodyName = IsStatusBodyCurrent(eventTimestamp) ? currentStatus?.BodyName : null;
            cancelCompanionReads = UpdateSessionMetadataLocked(
                raw,
                isVerifiedContinuation,
                requestJournalPart,
                out betaDiscardIds
            );
            if (confirmedBetaClient)
            {
                signalBatch = null;
            }
            UpdateCrewMembershipLocked(eventName);
            return new CapturedEventState(
                signalBatch,
                CreateContextLocked(),
                CreateHeaderLocked(),
                isCrewMember,
                sessionGeneration
            );
        }
    }

    private void FlushPendingSignals(List<EddnPublishedEvent> published, List<string> warnings)
    {
        SignalBatch? batch;
        lock (sync)
        {
            if (disposed || !accepting)
            {
                return;
            }

            batch = TakeSignalBatchLocked();
        }

        if (batch is not null)
        {
            PublishSignalBatch(batch, published, warnings);
        }
    }

    /// <summary>Accepts a Status name only with current tracked-body evidence or a matching post-arrival event time.</summary>
    private bool IsStatusBodyCurrent(DateTimeOffset? eventTimestamp) =>
        currentStatus is { } status
        && (
            (!string.IsNullOrWhiteSpace(trackedBodyName) && trackedBodyName == status.BodyName)
            || (status.Timestamp == eventTimestamp && status.Timestamp > systemEnteredAt)
        );

    /// <summary>Applies companion-file context before emitting its eligible EDDN projections.</summary>
    private bool ProcessCompanionEvent(
        string eventName,
        JObject raw,
        EddnApplyRequest request,
        CapturedEventState captured,
        long ingestionGeneration,
        List<string> warnings
    )
    {
        if (!request.AllowSharedData)
        {
            warnings.Add(
                $"EDDN skipped {eventName}: shared companion files are suppressed while multiple Elite instances are active."
            );
            return true;
        }

        string? directory = string.IsNullOrWhiteSpace(request.JournalDirectory)
            ? journalDirectory
            : request.JournalDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            warnings.Add($"EDDN skipped {eventName}: the journal directory was unavailable.");
            return true;
        }

        StartCompanionRead(
            new CompanionCandidate(
                new JObject(raw),
                captured.Context,
                captured.Header,
                captured.SessionGeneration,
                ingestionGeneration,
                directory
            )
            {
                SourceRecordIdentity = captured.SourceRecordIdentity,
            }
        );
        return true;
    }

    /// <summary>Projects a live journal event into its allowed EDDN schema while preserving its source identity.</summary>
    private void PublishJournalEvent(
        string eventName,
        JObject raw,
        CapturedEventState captured,
        long ingestionGeneration,
        List<EddnPublishedEvent> published,
        List<string> warnings
    )
    {
        if (
            !EddnMessageSanitizer.tryBuildJournal(
                raw,
                captured.Context,
                out EddnPreparedMessage? prepared,
                out string? reason
            )
        )
        {
            warnings.Add($"EDDN skipped {eventName}: {reason}.");
            return;
        }

        prepared = prepared! with { SourceRecordIdentity = captured.SourceRecordIdentity };
        if (TryEnqueue(prepared, captured.Header, captured.SessionGeneration, ingestionGeneration))
        {
            published.Add(
                new EddnPublishedEvent(
                    prepared.eventName,
                    EddnTransport.NormalizeSchemaReference(prepared.schemaRef),
                    UsesTestSchemas: EddnTransport.TestSchemasEnabled
                )
            );
        }
        else if (IsCurrentSession(captured.SessionGeneration))
        {
            warnings.Add($"EDDN could not queue {eventName} for upload.");
        }
    }

    /// <summary>Collects public signal evidence and its source identities for one durable monitor batch.</summary>
    private void BufferSignal(
        JObject raw,
        EddnMessageContext context,
        UploadPayloadHeader capturedHeader,
        bool allowPublishing,
        long currentSessionGeneration,
        string? sourceRecordIdentity
    )
    {
        if (!CanPublishNow(allowPublishing, currentSessionGeneration, out long ingestionGeneration))
        {
            ClearSignals();
            return;
        }

        lock (sync)
        {
            if (!IsCurrentSessionLocked(currentSessionGeneration))
            {
                return;
            }

            pendingSignalContext ??= new EddnSignalBatchContext(
                context.location,
                context.horizons,
                context.odyssey,
                context.isLegacy,
                capturedHeader,
                currentSessionGeneration,
                ingestionGeneration
            );
            if (
                pendingSignalContext.SessionGeneration != currentSessionGeneration
                || pendingSignalContext.IngestionGeneration != ingestionGeneration
            )
            {
                pendingSignals.Clear();
                pendingSignalIdentities.Clear();
                pendingSignalContext = new EddnSignalBatchContext(
                    context.location,
                    context.horizons,
                    context.odyssey,
                    context.isLegacy,
                    capturedHeader,
                    currentSessionGeneration,
                    ingestionGeneration
                );
            }

            pendingSignals.Add(new JObject(raw));
            if (sourceRecordIdentity is not null)
            {
                pendingSignalIdentities.Add(sourceRecordIdentity);
            }
        }
    }

    /// <summary>Combines accumulated body signals with stable identities for their captured source records.</summary>
    private void PublishSignalBatch(
        SignalBatch batch,
        List<EddnPublishedEvent>? published,
        List<string>? warnings,
        bool allowDisposedBatch = false
    )
    {
        if (
            !EddnMessageSanitizer.tryBuildSignalBatch(
                batch.Signals,
                batch.Context.Location,
                batch.Context.Horizons,
                batch.Context.Odyssey,
                out EddnPreparedMessage? prepared,
                out string? reason,
                batch.Context.IsLegacy
            )
        )
        {
            if (reason != "no public signals remained after filtering")
            {
                string warning = "EDDN skipped FSSSignalDiscovered batch: " + reason;
                warnings?.Add(warning);
                if (warnings is null)
                {
                    WriteLog(warning);
                }
            }

            return;
        }

        prepared = prepared! with { SourceRecordIdentity = batch.SourceRecordIdentity };
        if (
            TryEnqueue(
                prepared,
                batch.Context.Header,
                batch.Context.SessionGeneration,
                batch.Context.IngestionGeneration,
                allowDisposedBatch
            )
        )
        {
            published?.Add(
                new EddnPublishedEvent(
                    prepared.eventName,
                    EddnTransport.NormalizeSchemaReference(prepared.schemaRef),
                    UsesTestSchemas: EddnTransport.TestSchemasEnabled
                )
            );
        }
        else if (!allowDisposedBatch && IsCurrentSession(batch.Context.SessionGeneration))
        {
            const string warning = "EDDN could not queue FSSSignalDiscovered for upload.";
            warnings?.Add(warning);
            if (warnings is null)
            {
                WriteLog(warning);
            }
        }
    }

    private bool CanPublishNow(bool allowPublishing, long expectedSessionGeneration, out long ingestionGeneration)
    {
        lock (sync)
        {
            if (
                !allowPublishing
                || !sharingEnabled
                || publishingSuspended
                || isCrewMember
                || confirmedBetaClient
                || EddnTransport.IsBetaOrAlphaGameClient(gameVersion, gameBuild)
                || !IsCurrentSessionLocked(expectedSessionGeneration)
            )
            {
                ingestionGeneration = default;
                return false;
            }
        }

        return sink.TryBeginIngestion(out ingestionGeneration);
    }

    private bool TryEnqueue(
        EddnPreparedMessage prepared,
        UploadPayloadHeader capturedHeader,
        long expectedSessionGeneration,
        long expectedIngestionGeneration,
        bool allowDisposedBatch = false,
        Action? rejected = null
    )
    {
        lock (enqueueSync)
        {
            bool trackForLateBeta;
            lock (sync)
            {
                if (!allowDisposedBatch && !IsCurrentSessionLocked(expectedSessionGeneration))
                {
                    return false;
                }

                trackForLateBeta = string.IsNullOrEmpty(gameVersion) || string.IsNullOrEmpty(gameBuild);
            }

            if (
                !sink.TryEnqueue(
                    prepared,
                    capturedHeader,
                    expectedIngestionGeneration,
                    prepared.eventName,
                    out Guid messageId,
                    rejected
                )
            )
            {
                return false;
            }

            if (trackForLateBeta && messageId != Guid.Empty)
            {
                lock (sync)
                {
                    if (
                        !disposed
                        && !confirmedBetaClient
                        && (string.IsNullOrEmpty(gameVersion) || string.IsNullOrEmpty(gameBuild))
                    )
                    {
                        unverifiedBuildMessageIds.Add(messageId);
                    }
                }
            }

            return true;
        }
    }

    private void StartCompanionRead(CompanionCandidate candidate)
    {
        lock (companionTasksSync)
        {
            if (disposal.IsCancellationRequested || !IsCurrentSession(candidate.SessionGeneration))
            {
                return;
            }

            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(disposal.Token, companionActivity.Token);
            Task task = ProcessCompanionFileWithCancellationAsync(candidate, cancellation);
            companionTasks.Add(task);
            _ = task.ContinueWith(
                CompleteCompanionTask,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
        }
    }

    private async Task ProcessCompanionFileWithCancellationAsync(
        CompanionCandidate candidate,
        CancellationTokenSource cancellation
    )
    {
        using (cancellation)
        {
            await ProcessCompanionFileAsync(candidate, cancellation.Token).ConfigureAwait(false);
        }
    }

    private void ResetCompanionActivity()
    {
        CancellationTokenSource previous;
        lock (companionTasksSync)
        {
            if (disposal.IsCancellationRequested)
            {
                return;
            }

            previous = companionActivity;
            companionActivity = new CancellationTokenSource();
        }

        try
        {
            previous.Cancel();
        }
        finally
        {
            previous.Dispose();
        }
    }

    private void CompleteCompanionTask(Task task)
    {
        lock (companionTasksSync)
        {
            companionTasks.Remove(task);
        }

        if (task.IsFaulted)
        {
            WriteLog("EDDN companion-file processing failed safely: " + task.Exception?.GetBaseException().Message);
        }
    }

    /// <summary>Reads a bounded companion snapshot once per source change and publishes only under current consent.</summary>
    private async Task ProcessCompanionFileAsync(CompanionCandidate candidate, CancellationToken cancellationToken)
    {
        string eventName = candidate.JournalEvent.Value<string>(EventProperty) ?? "companion file";
        try
        {
            EddnCompanionReadResult read = await companionReader(
                    candidate.JournalDirectory,
                    candidate.JournalEvent,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!CanUseCompanionRead(read, candidate.SessionGeneration, eventName, cancellationToken))
            {
                return;
            }

            if (
                !EddnMessageSanitizer.tryBuildCompanion(
                    read.content!,
                    candidate.Context,
                    out EddnPreparedMessage? prepared,
                    out string? reason
                )
            )
            {
                WriteLog($"EDDN skipped {eventName}: {reason}");
                return;
            }

            QueueCompanionMessage(
                prepared! with
                {
                    SourceRecordIdentity = candidate.SourceRecordIdentity,
                },
                candidate,
                eventName
            );
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Session replacement and application shutdown intentionally cancel
            // reads so a shared companion file cannot cross Commander sessions.
        }
        catch (Exception exception) when (IsExpectedCompanionException(exception))
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                WriteLog($"EDDN skipped {eventName}: {exception.Message}");
            }
        }
    }

    private bool CanUseCompanionRead(
        EddnCompanionReadResult read,
        long expectedSessionGeneration,
        string eventName,
        CancellationToken cancellationToken
    )
    {
        if (!read.isSuccess)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                WriteLog($"EDDN skipped {eventName}: {read.error}");
            }

            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return IsCurrentSession(expectedSessionGeneration);
    }

    private void QueueCompanionMessage(EddnPreparedMessage prepared, CompanionCandidate candidate, string eventName)
    {
        CompanionSignature signature = GetCompanionSignature(prepared);
        if (!ReserveSignature(signature, candidate.SessionGeneration))
        {
            return;
        }

        bool queued = TryEnqueue(
            prepared,
            candidate.Header,
            candidate.SessionGeneration,
            candidate.IngestionGeneration,
            rejected: () => ReleaseSignature(signature)
        );
        if (queued)
        {
            return;
        }

        ReleaseSignature(signature);
        if (IsCurrentSession(candidate.SessionGeneration))
        {
            WriteLog($"EDDN could not queue {eventName} for upload.");
        }
    }

    private static bool IsExpectedCompanionException(Exception exception)
    {
        return exception is IOException or JsonException or UnauthorizedAccessException or InvalidDataException;
    }

    private static CompanionSignature GetCompanionSignature(EddnPreparedMessage prepared)
    {
        DateTimeOffset? timestamp = EddnMessageSanitizer.GetEventTimestamp(prepared.message);
        var comparable = new JObject(prepared.message);
        comparable.Remove("timestamp");
        string key =
            prepared.eventName == "NavRoute"
                ? prepared.schemaRef
                : prepared.schemaRef + ":" + GetMarketSignatureKey(prepared.message);
        return new CompanionSignature(
            key,
            comparable.ToString(Formatting.None),
            timestamp,
            EddnTransport.IsTimelyStationSchema(prepared.schemaRef)
        );
    }

    private static string GetMarketSignatureKey(JObject message)
    {
        MarketIdInfo marketId = EddnMessageSanitizer.ReadMarketId(message);
        return marketId.Status == MarketIdStatus.Valid ? marketId.Value.ToString(CultureInfo.InvariantCulture) : "0";
    }

    private bool ReserveSignature(CompanionSignature signature, long expectedSessionGeneration)
    {
        lock (sync)
        {
            if (!IsCurrentSessionLocked(expectedSessionGeneration))
            {
                return false;
            }

            if (
                stationSignatures.TryGetValue(signature.Key, out (string Value, DateTimeOffset? Timestamp) existing)
                && existing.Value == signature.Value
                && !IsTimelySignatureExpired(existing.Timestamp, signature.Timestamp, signature.IsTimelyStation)
            )
            {
                return false;
            }

            stationSignatures[signature.Key] = (signature.Value, signature.Timestamp);
            return true;
        }
    }

    private void ReleaseSignature(CompanionSignature signature)
    {
        lock (sync)
        {
            if (
                stationSignatures.TryGetValue(signature.Key, out (string Value, DateTimeOffset? Timestamp) existing)
                && existing.Value == signature.Value
                && existing.Timestamp == signature.Timestamp
            )
            {
                stationSignatures.Remove(signature.Key);
            }
        }
    }

    private static bool IsTimelySignatureExpired(
        DateTimeOffset? existingTimestamp,
        DateTimeOffset? nextTimestamp,
        bool isTimelyStation
    ) =>
        isTimelyStation
        && existingTimestamp.HasValue
        && nextTimestamp.HasValue
        && nextTimestamp.Value - existingTimestamp.Value >= EddnTransport.TimelyStationMaxAge;

    private void StopForCommanderChange(string eventCommander)
    {
        lock (enqueueSync)
        {
            lock (sync)
            {
                if (disposed || !accepting)
                {
                    return;
                }

                accepting = false;
                sessionGeneration++;
                ClearTransientStateLocked();
            }

            disposal.Cancel();
        }

        WriteLog(
            $"EDDN stopped session '{commander}' after LoadGame identified Commander '{eventCommander}'; "
                + "a new journal session must capture the new Commander before uploads resume."
        );
    }

    /// <summary>Drains accumulated signal records with their source identities while holding the session lock.</summary>
    private SignalBatch? TakeSignalBatchLocked()
    {
        if (pendingSignals.Count == 0 || pendingSignalContext is null)
        {
            return null;
        }

        var batch = new SignalBatch(
            pendingSignals.Select(signal => new JObject(signal)).ToArray(),
            pendingSignalContext
        )
        {
            SourceRecordIdentity =
                pendingSignalIdentities.Count == pendingSignals.Count
                    ? string.Join("\n", pendingSignalIdentities)
                    : null,
        };
        pendingSignals.Clear();
        pendingSignalIdentities.Clear();
        pendingSignalContext = null;
        return batch;
    }

    /// <summary>Clears accumulated body signal data and its captured source identities.</summary>
    private void ClearSignals()
    {
        lock (sync)
        {
            pendingSignals.Clear();
            pendingSignalIdentities.Clear();
            pendingSignalContext = null;
        }
    }

    /// <summary>Resets transient system and signal state at a commander or journal boundary.</summary>
    private void ClearTransientStateLocked()
    {
        pendingSignals.Clear();
        pendingSignalIdentities.Clear();
        pendingSignalContext = null;
        stationSignatures.Clear();
    }

    private void UpdateCrewMembershipLocked(string eventName)
    {
        if (eventName == "JoinACrew")
        {
            isCrewMember = true;
        }
        else if (eventName is "QuitACrew" or LoadGameEvent)
        {
            isCrewMember = false;
        }
    }

    private void SyncFallbackGameMetadataLocked(EddnApplyRequest request)
    {
        if (hasEventGameMetadata)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(request.GameVersion))
        {
            gameVersion = request.GameVersion;
        }

        if (!string.IsNullOrWhiteSpace(request.GameBuild))
        {
            gameBuild = request.GameBuild;
        }
    }

    private bool UpdateSessionMetadataLocked(
        JObject raw,
        bool isVerifiedContinuation,
        int? requestJournalPart,
        out Guid[]? betaDiscardIds
    )
    {
        betaDiscardIds = null;
        string? eventName = raw.Value<string>(EventProperty);
        if (eventName == FileheaderEvent)
        {
            return ApplyFileheaderMetadataLocked(raw, isVerifiedContinuation, requestJournalPart, out betaDiscardIds);
        }

        if (eventName != LoadGameEvent)
        {
            return false;
        }

        string? loadVersion = ReadNonWhitespaceString(raw, GameVersionProperty);
        string? loadBuild = ReadNonWhitespaceString(raw, BuildProperty);
        if (!hasFileheaderGameVersion && loadVersion is not null)
        {
            gameVersion = loadVersion;
            hasEventGameMetadata = true;
        }

        if (!hasFileheaderGameBuild && loadBuild is not null)
        {
            gameBuild = loadBuild;
            hasEventGameMetadata = true;
        }

        bool wasBeta = confirmedBetaClient;
        confirmedBetaClient |=
            EddnTransport.IsBetaOrAlphaGameClient(loadVersion, loadBuild)
            || EddnTransport.IsBetaOrAlphaGameClient(gameVersion, gameBuild);

        horizons = EddnMessageSanitizer.ReadNullableBoolean(raw, "Horizons");
        odyssey = EddnMessageSanitizer.ReadNullableBoolean(raw, "Odyssey");
        if (!wasBeta && confirmedBetaClient)
        {
            betaDiscardIds = TakeUnverifiedBuildMessageIdsLocked();
            stationSignatures.Clear();
            sessionGeneration++;
            return true;
        }

        if (!confirmedBetaClient && !string.IsNullOrEmpty(gameVersion) && !string.IsNullOrEmpty(gameBuild))
        {
            unverifiedBuildMessageIds.Clear();
        }

        return false;
    }

    private bool ApplyFileheaderMetadataLocked(
        JObject raw,
        bool isVerifiedContinuation,
        int? requestJournalPart,
        out Guid[]? betaDiscardIds
    )
    {
        betaDiscardIds = null;
        bool isContinuation = IsVerifiedPartContinuationLocked(raw, isVerifiedContinuation, requestJournalPart);
        string? eventVersion = ReadNonWhitespaceString(raw, GameVersionProperty);
        string? eventBuild = ReadNonWhitespaceString(raw, BuildProperty);
        bool? eventIsLegacy = EddnMessageSanitizer.ReadNullableBoolean(raw, "Odyssey") is { } isLive ? !isLive : null;
        if (requestJournalPart.HasValue)
        {
            lastJournalPart = requestJournalPart;
        }

        if (!isContinuation)
        {
            gameVersion = eventVersion ?? string.Empty;
            gameBuild = eventBuild ?? string.Empty;
            hasEventGameMetadata = true;
            hasFileheaderGameVersion = eventVersion is not null;
            hasFileheaderGameBuild = eventBuild is not null;
            confirmedBetaClient = EddnTransport.IsBetaOrAlphaGameClient(gameVersion, gameBuild);
            fileheaderIsLegacy = eventIsLegacy;
            horizons = null;
            odyssey = null;
            isCrewMember = false;
            stationSignatures.Clear();
            unverifiedBuildMessageIds.Clear();
            sessionGeneration++;
            return true;
        }

        if (!hasFileheaderGameVersion && string.IsNullOrEmpty(gameVersion) && eventVersion is not null)
        {
            gameVersion = eventVersion;
            hasEventGameMetadata = true;
            hasFileheaderGameVersion = true;
        }

        if (!hasFileheaderGameBuild && string.IsNullOrEmpty(gameBuild) && eventBuild is not null)
        {
            gameBuild = eventBuild;
            hasEventGameMetadata = true;
            hasFileheaderGameBuild = true;
        }

        bool wasBeta = confirmedBetaClient;
        confirmedBetaClient |=
            EddnTransport.IsBetaOrAlphaGameClient(eventVersion, eventBuild)
            || EddnTransport.IsBetaOrAlphaGameClient(gameVersion, gameBuild);

        if (!fileheaderIsLegacy.HasValue && eventIsLegacy.HasValue)
        {
            fileheaderIsLegacy = eventIsLegacy;
        }

        if (!wasBeta && confirmedBetaClient)
        {
            betaDiscardIds = TakeUnverifiedBuildMessageIdsLocked();
            stationSignatures.Clear();
            sessionGeneration++;
            return true;
        }

        if (!confirmedBetaClient && !string.IsNullOrEmpty(gameVersion) && !string.IsNullOrEmpty(gameBuild))
        {
            unverifiedBuildMessageIds.Clear();
        }

        return false;
    }

    private Guid[]? TakeUnverifiedBuildMessageIdsLocked()
    {
        if (unverifiedBuildMessageIds.Count == 0)
        {
            return null;
        }

        Guid[] ids = unverifiedBuildMessageIds.ToArray();
        unverifiedBuildMessageIds.Clear();
        return ids;
    }

    private bool IsVerifiedPartContinuationLocked(JObject raw, bool isVerifiedContinuation, int? requestJournalPart) =>
        isVerifiedContinuation
        || (
            hasJournalSeries
            && requestJournalPart is { } partNumber
            && partNumber > 1
            && HasMatchingPartNumber(raw, partNumber)
            && lastJournalPart is { } previousPart
            && partNumber == previousPart + 1
        );

    private static bool HasMatchingPartNumber(JObject raw, int expectedPart) =>
        raw["part"] is JValue { Type: JTokenType.Integer, Value: var value }
        && value switch
        {
            int i => i == expectedPart,
            long l => l == expectedPart,
            _ => false,
        };

    private static int? GetJournalPartNumber(string? journalPath) => JournalFilePart.GetPartNumber(journalPath);

    private static int? GetEnvelopeJournalPartNumber(JournalEventEnvelope journalEvent, int? requestJournalPart)
    {
        if (JournalFilePart.GetPartNumber(journalEvent.SourceJournalPath) is { } sourcePathPart)
        {
            return sourcePathPart;
        }

        if (journalEvent.SourceRecordIdentity is { Length: > 0 } identity)
        {
            int colonIndex = identity.LastIndexOf(':');
            if (colonIndex > 0 && JournalFilePart.GetPartNumber(identity[..colonIndex]) is { } identityPart)
            {
                return identityPart;
            }
        }

        return requestJournalPart;
    }

    /// <summary>Tracks journal-confirmed bodies and clears body evidence when leaving a body or changing systems.</summary>
    private void UpdateBodyContextLocked(JObject raw)
    {
        string? eventName = raw.Value<string>(EventProperty);
        if (eventName is "FSDJump" or "CarrierJump" or "StartJump" or "LeaveBody")
        {
            ClearTrackedBodyLocked();
            return;
        }

        if (eventName is "ApproachBody" or "SupercruiseExit" or "Location")
        {
            string? bodyName = raw.Value<string>("BodyName") ?? raw.Value<string>("Body");
            int? bodyId = raw.Value<int?>("BodyID");
            if (!string.IsNullOrWhiteSpace(bodyName) && bodyId is >= 0)
            {
                trackedBodyName = bodyName;
                trackedBodyId = bodyId;
            }
        }
    }

    private void ClearTrackedBodyLocked()
    {
        trackedBodyName = null;
        trackedBodyId = null;
    }

    private bool IsLegacyClientLocked() => fileheaderIsLegacy == true || EddnTransport.IsLegacyGameClient(gameVersion);

    private UploadPayloadHeader CreateHeaderLocked() =>
        new(commander, gameVersion, gameBuild, softwareVersion) { softwareName = softwareName };

    private EddnMessageContext CreateContextLocked()
    {
        return new EddnMessageContext(
            location,
            horizons,
            odyssey,
            statusBodyName,
            trackedBodyName,
            trackedBodyId,
            currentStatus,
            IsLegacyClientLocked()
        );
    }

    private static JObject ParseRawJson(string rawJson)
    {
        using var stringReader = new StringReader(rawJson);
        using var jsonReader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(jsonReader);
    }

    private static string NormalizeHeaderValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value;

    private static string? ReadNonWhitespaceString(JObject raw, string propertyName)
    {
        if (raw[propertyName] is not { Type: JTokenType.String } token)
        {
            return null;
        }

        string? value = token.Value<string>();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private bool IsCurrentSession(long generation)
    {
        lock (sync)
        {
            return IsCurrentSessionLocked(generation);
        }
    }

    private bool IsCurrentSessionLocked(long generation)
    {
        return !disposed && accepting && sharingEnabled && !publishingSuspended && sessionGeneration == generation;
    }

    private void WriteLog(string message)
    {
        try
        {
            log(message);
        }
        catch
        {
            // Diagnostics must not interrupt journal processing.
        }
    }

    private readonly record struct CompanionSignature(
        string Key,
        string Value,
        DateTimeOffset? Timestamp,
        bool IsTimelyStation
    );

    private sealed record EddnSignalBatchContext(
        EddnLocationContext? Location,
        bool? Horizons,
        bool? Odyssey,
        bool IsLegacy,
        UploadPayloadHeader Header,
        long SessionGeneration,
        long IngestionGeneration
    );

    private sealed record CapturedEventState(
        SignalBatch? SignalBatch,
        EddnMessageContext Context,
        UploadPayloadHeader Header,
        bool SuppressForCrew,
        long SessionGeneration
    )
    {
        /// <summary>Retains the source record identity with asynchronous projection context.</summary>
        public string? SourceRecordIdentity { get; init; }
    }

    private sealed record SignalBatch(IReadOnlyList<JObject> Signals, EddnSignalBatchContext Context)
    {
        /// <summary>Identifies the ordered physical records contributing to one committed signal batch.</summary>
        public string? SourceRecordIdentity { get; init; }
    }

    private sealed record CompanionCandidate(
        JObject JournalEvent,
        EddnMessageContext Context,
        UploadPayloadHeader Header,
        long SessionGeneration,
        long IngestionGeneration,
        string JournalDirectory
    )
    {
        /// <summary>Retains the originating journal identity during an asynchronous sidecar read.</summary>
        public string? SourceRecordIdentity { get; init; }
    }
}
