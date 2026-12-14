using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Network;

public sealed class EddnApplyRequest
{
    public required IReadOnlyList<JournalEventEnvelope> JournalEvents { get; init; }

    public EliteStatus? Status { get; init; }

    public bool Enabled { get; init; }

    public bool AllowPublishing { get; init; }

    public string? JournalDirectory { get; init; }

    public string? JournalPath { get; init; }

    public bool AllowSharedData { get; init; } = true;

    public string? CommanderName { get; init; }

    public string? FrontierId { get; init; }

    public string? GameVersion { get; init; }

    public string? GameBuild { get; init; }
}

public interface IEddnPublisher : IJournalUploadPrivacyAware
{
    Task<EddnPublicationResult> ApplyAsync(EddnApplyRequest request, CancellationToken cancellationToken = default);

    void SetEnabled(bool enabled);

    void SetSuspended(bool suspended);

    /// <summary>Invalidates outstanding companion reads independently of delivery of immutable retained reports.</summary>
    void SetCompanionDataAllowed(bool allowed);
}

/// <summary>
/// Application-lifetime EDDN delivery module. Commander and journal state live
/// in a replaceable <see cref="EddnSessionPublisher"/>; this module owns the
/// single durable outbox, consent generation, transport, and persistence writer.
/// </summary>
public sealed class EddnPublisher : IEddnPublisher, IEddnSessionSink, IDisposable
{
    private readonly Lock sync = new();
    private readonly Lock applySync = new();
    private readonly Lock discardSync = new();
    private readonly EddnTransport transport;
    private readonly EddnOutbox outbox;
    private Channel<OutboxWriteCommand>? outboxWrites;
    private Task? outboxWriterTask;
    private readonly Action<string> log;
    private readonly string softwareVersion;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly Dictionary<Guid, int> stagedWriteCounts = [];
    private readonly HashSet<Guid> discardedMessageIds = [];
    private EddnSessionPublisher? session;
    private EddnSessionKey? sessionKey;
    private bool sharingEnabled;
    private bool publishingSuspended;
    private bool companionDataAllowed = true;
    private bool acceptingWrites = true;
    private bool disposed;
    private int disposeStarted;
    private long ingestionGeneration;
    private long consentGeneration;
    private int stagedWriteCount;

    internal Func<string, JObject, CancellationToken, Task<EddnCompanionReadResult>>? CompanionReader { get; init; }

    /// <summary>Creates a sender using the existing single-queue storage contract.</summary>
    public EddnPublisher(
        string softwareVersion,
        HttpClient? client = null,
        Uri? endpoint = null,
        string? outboxPath = null,
        Action<string>? log = null,
        Func<DateTimeOffset>? utcNow = null,
        bool automaticProcessing = true
    )
        : this(
            softwareVersion,
            new EddnOutboxStorage(outboxPath ?? Path.Combine(Path.GetTempPath(), "SrvSurvey", "eddn-outbox-v1.json")),
            client,
            endpoint,
            log,
            utcNow,
            automaticProcessing
        ) { }

    /// <summary>Creates an independently owned queue with consent shared across this settings profile.</summary>
    internal EddnPublisher(
        string softwareVersion,
        EddnOutboxStorage storage,
        HttpClient? client = null,
        Uri? endpoint = null,
        Action<string>? log = null,
        Func<DateTimeOffset>? utcNow = null,
        bool automaticProcessing = true
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(softwareVersion);
        this.softwareVersion = softwareVersion.Trim();
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        this.log = log ?? (_ => { });
        transport = new EddnTransport(client, endpoint, $"SrvSurvey/{this.softwareVersion}");
        outbox = new EddnOutbox(storage, transport, WriteLog, utcNow, automaticProcessing);
    }

    public void SetUploadPrivacy(JournalUploadPrivacy policy) => outbox.SetUploadPrivacy(policy);

    public int PendingCount => outbox.pendingCount + Math.Max(0, Volatile.Read(ref stagedWriteCount));

    public void SetEnabled(bool enabled)
    {
        EddnSessionPublisher? currentSession;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            if (sharingEnabled != enabled)
            {
                sharingEnabled = enabled;
                ingestionGeneration++;
                consentGeneration++;
            }

            currentSession = session;
        }

        currentSession?.SetEnabled(enabled);
        outbox.setEnabled(enabled, discardPendingWhenDisabled: !enabled);
    }

    public void SetSuspended(bool suspended)
    {
        EddnSessionPublisher? currentSession;
        lock (sync)
        {
            if (disposed || publishingSuspended == suspended)
            {
                return;
            }

            publishingSuspended = suspended;
            ingestionGeneration++;
            currentSession = session;
        }

        currentSession?.SetSuspended(suspended);
        outbox.setSuspended(suspended);
    }

    /// <summary>Projects opted-in live journal activity and returns queue outcomes without submitting bootstrap history.</summary>
    public Task<EddnPublicationResult> ApplyAsync(
        EddnApplyRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.JournalEvents);
        lock (applySync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (sync)
            {
                if (disposed)
                {
                    return Task.FromResult(EddnPublicationResult.Empty);
                }
            }

            SetEnabled(request.Enabled);
            SetCompanionDataAllowed(request.AllowSharedData);
            EddnSessionPublisher? currentSession = ReplaceSessionIfNeeded(request);
            if (currentSession is null)
            {
                return Task.FromResult(EddnPublicationResult.Empty);
            }

            EddnPublicationResult result = currentSession.Apply(request, cancellationToken);
            return Volatile.Read(ref stagedWriteCount) == 0
                ? Task.FromResult(result)
                : FinishCapturedWritesAsync(result, cancellationToken);
        }
    }

    /// <summary>Ends the active capture session and cancels unfinished companion reads without touching durable outbox items.</summary>
    internal void RetireActiveSession()
    {
        lock (applySync)
        {
            EddnSessionPublisher? previousSession;
            lock (sync)
            {
                if (disposed || session is null)
                {
                    return;
                }

                previousSession = session;
                session = null;
                sessionKey = null;
            }

            previousSession.Dispose();
            lock (sync)
            {
                ingestionGeneration++;
            }
        }
    }

    /// <summary>Serializes companion authorization with session replacement without suspending the durable transport.</summary>
    public void SetCompanionDataAllowed(bool allowed)
    {
        lock (applySync)
        {
            EddnSessionPublisher? current;
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }
                companionDataAllowed = allowed;
                current = session;
            }
            current?.SetCompanionDataAllowed(allowed);
        }
    }

    /// <summary>Does not finish a captured journal update until its prepared messages have reached durable storage.</summary>
    private async Task<EddnPublicationResult> FinishCapturedWritesAsync(
        EddnPublicationResult result,
        CancellationToken cancellationToken
    )
    {
        await FlushOutboxWritesAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    internal async Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        await FlushOutboxWritesAsync(cancellationToken).ConfigureAwait(false);
        await outbox.processDue(cancellationToken).ConfigureAwait(false);
    }

    internal async Task WaitForCompanionReadsAsync(CancellationToken cancellationToken = default)
    {
        EddnSessionPublisher? currentSession;
        lock (sync)
        {
            currentSession = session;
        }

        if (currentSession is not null)
        {
            await currentSession.WaitForCompanionReadsAsync(cancellationToken).ConfigureAwait(false);
        }

        await FlushOutboxWritesAsync(cancellationToken).ConfigureAwait(false);
    }

    bool IEddnSessionSink.TryBeginIngestion(out long generation)
    {
        lock (sync)
        {
            generation = ingestionGeneration;
            return !disposed && sharingEnabled && !publishingSuspended;
        }
    }

    /// <summary>Sanitizes a projected EDDN event and captures it with a stable source-record identity.</summary>
    bool IEddnSessionSink.TryEnqueue(
        EddnPreparedMessage prepared,
        UploadPayloadHeader header,
        long expectedGeneration,
        string eventName,
        out Guid messageId,
        Action? rejected
    )
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(header);
        messageId = Guid.Empty;

        long acceptedConsentGeneration;
        lock (sync)
        {
            if (
                !acceptingWrites
                || disposed
                || !sharingEnabled
                || publishingSuspended
                || ingestionGeneration != expectedGeneration
            )
            {
                return false;
            }

            acceptedConsentGeneration = consentGeneration;
        }

        EddnQueuedMessage item = EddnTransport.prepare(prepared.message, prepared.schemaRef, header, utcNow());
        item.contentIdentity = JournalUploadIdentity.CaptureContentId(
            prepared.message,
            header.uploaderID.ToUpperInvariant()
                + "\n"
                + header.gameversion
                + "\n"
                + header.gamebuild
                + "\n"
                + item.schemaRef
        );
        if (prepared.SourceRecordIdentity is not null)
        {
            byte[] digest = SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    header.uploaderID + "\n" + prepared.SourceRecordIdentity + "\n" + prepared.schemaRef
                )
            );
            item.id = new Guid(digest.AsSpan(0, 16));
            item.replayProtected = true;
        }
        Channel<OutboxWriteCommand> writes;
        lock (sync)
        {
            if (!acceptingWrites || disposed)
            {
                return false;
            }

            writes = EnsureOutboxWriterLocked();
            stagedWriteCounts[item.id] = stagedWriteCounts.GetValueOrDefault(item.id) + 1;
            Interlocked.Increment(ref stagedWriteCount);
        }

        if (writes.Writer.TryWrite(new PersistOutboxWrite(item, acceptedConsentGeneration, eventName, rejected)))
        {
            messageId = item.id;
            return true;
        }

        Interlocked.Decrement(ref stagedWriteCount);
        lock (sync)
        {
            DecrementStagedWriteCountLocked(item.id);
        }
        return false;
    }

    void IEddnSessionSink.DiscardPendingMessages(IReadOnlyCollection<Guid> messageIds)
    {
        if (messageIds.Count == 0)
        {
            return;
        }

        Guid[] ids = messageIds.ToArray();
        lock (discardSync)
        {
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }

                foreach (Guid id in ids.Where(stagedWriteCounts.ContainsKey))
                {
                    discardedMessageIds.Add(id);
                }
            }

            outbox.discardPending(ids);
        }
    }

    public void Dispose()
    {
        lock (applySync)
        {
            if (Interlocked.Exchange(ref disposeStarted, 1) != 0)
            {
                return;
            }

            EddnSessionPublisher? currentSession;
            lock (sync)
            {
                currentSession = session;
                session = null;
                sessionKey = null;
            }

            // Let the captured session finish or reject its own pending work
            // while the application-owned sink and immutable header still exist.
            currentSession?.Dispose();

            Channel<OutboxWriteCommand>? writes;
            Task? writerTask;
            lock (sync)
            {
                disposed = true;
                acceptingWrites = false;
                sharingEnabled = false;
                ingestionGeneration++;
                consentGeneration++;
                writes = outboxWrites;
                writerTask = outboxWriterTask;
            }

            writes?.Writer.TryComplete();
            if (writerTask is not null)
            {
                try
                {
                    writerTask.GetAwaiter().GetResult();
                }
                catch (Exception exception)
                {
                    WriteLog("EDDN queue writer stopped during shutdown: " + exception.GetBaseException().Message);
                }
            }

            outbox.Dispose();
            transport.Dispose();
        }
    }

    private EddnSessionPublisher? ReplaceSessionIfNeeded(EddnApplyRequest request)
    {
        var descriptor = EddnSessionDescriptor.TryCreate(request, softwareVersion);
        EddnSessionPublisher? previousSession;
        lock (sync)
        {
            if (descriptor is not null && descriptor.Key == sessionKey)
            {
                return session;
            }

            previousSession = session;
            session = null;
            sessionKey = null;
        }

        // Session disposal cancels companion reads and may flush a valid batch
        // under its captured header before the generation is advanced.
        previousSession?.Dispose();

        bool enabled;
        bool suspended;
        lock (sync)
        {
            ingestionGeneration++;
            enabled = sharingEnabled;
            suspended = publishingSuspended;
        }

        if (descriptor is null)
        {
            return null;
        }

        var replacement = new EddnSessionPublisher(
            this,
            descriptor.Header,
            descriptor.JournalDirectory,
            WriteLog,
            companionReader: CompanionReader,
            hasJournalSeries: !string.IsNullOrEmpty(descriptor.Key.JournalSeries)
        );
        replacement.SetEnabled(enabled);
        replacement.SetSuspended(suspended);

        lock (sync)
        {
            session = replacement;
            sessionKey = descriptor.Key;
            replacement.SetEnabled(sharingEnabled);
            replacement.SetSuspended(publishingSuspended);
        }
        // Session replacement and companion authorization are serialized by applySync.
        replacement.SetCompanionDataAllowed(companionDataAllowed);

        return replacement;
    }

    private Channel<OutboxWriteCommand> EnsureOutboxWriterLocked()
    {
        if (outboxWrites is null)
        {
            var channel = Channel.CreateBounded<OutboxWriteCommand>(
                new BoundedChannelOptions(4096)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait,
                    AllowSynchronousContinuations = false,
                }
            );
            outboxWrites = channel;
            outboxWriterTask = Task.Run(() => RunOutboxWriterAsync(channel), CancellationToken.None);
        }

        return outboxWrites;
    }

    private async Task RunOutboxWriterAsync(Channel<OutboxWriteCommand> writes)
    {
        await foreach (
            OutboxWriteCommand? command in writes.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false)
        )
        {
            if (command is FlushOutboxWrites flush)
            {
                flush.Completion.TrySetResult();
            }
            else
            {
                PersistOutboxMessage((PersistOutboxWrite)command);
            }
        }
    }

    private void PersistOutboxMessage(PersistOutboxWrite write)
    {
        try
        {
            bool discarded;
            bool persisted = false;
            lock (discardSync)
            {
                lock (sync)
                {
                    discarded = discardedMessageIds.Contains(write.Item.id);
                    DecrementStagedWriteCountLocked(write.Item.id);
                }

                if (!discarded)
                {
                    persisted =
                        IsConsentCurrent(write.ConsentGeneration)
                        && outbox.enqueue(write.Item, allowWhileSuspended: true);
                }
            }

            if (discarded)
            {
                write.Rejected?.Invoke();
                return;
            }

            if (!persisted)
            {
                write.Rejected?.Invoke();
                if (IsConsentCurrent(write.ConsentGeneration))
                {
                    WriteLog($"EDDN could not persist {write.EventName} for upload.");
                }
            }
        }
        catch (Exception exception)
        {
            write.Rejected?.Invoke();
            WriteLog($"EDDN could not persist {write.EventName} for upload: " + exception.Message);
        }
        finally
        {
            Interlocked.Decrement(ref stagedWriteCount);
        }
    }

    private void DecrementStagedWriteCountLocked(Guid messageId)
    {
        if (!stagedWriteCounts.TryGetValue(messageId, out int remaining))
        {
            return;
        }

        if (remaining <= 1)
        {
            stagedWriteCounts.Remove(messageId);
            discardedMessageIds.Remove(messageId);
        }
        else
        {
            stagedWriteCounts[messageId] = remaining - 1;
        }
    }

    private Task FlushOutboxWritesAsync(CancellationToken cancellationToken)
    {
        Channel<OutboxWriteCommand>? writes;
        Task? writerTask;
        lock (sync)
        {
            if (outboxWrites is null || Volatile.Read(ref stagedWriteCount) == 0)
            {
                return Task.CompletedTask;
            }

            writes = outboxWrites;
            writerTask = outboxWriterTask;
        }

        return FlushOutboxWritesCoreAsync(writes, writerTask, cancellationToken);
    }

    private static async Task FlushOutboxWritesCoreAsync(
        Channel<OutboxWriteCommand> writes,
        Task? writerTask,
        CancellationToken cancellationToken
    )
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await writes.Writer.WriteAsync(new FlushOutboxWrites(completion), cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            if (writerTask is not null)
            {
                await writerTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            return;
        }

        await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool IsConsentCurrent(long generation)
    {
        lock (sync)
        {
            return !disposed && sharingEnabled && consentGeneration == generation;
        }
    }

    private void WriteLog(string? message) => UploadPublisherHelpers.SafeLog(log, message);

    private abstract record OutboxWriteCommand;

    private sealed record PersistOutboxWrite(
        EddnQueuedMessage Item,
        long ConsentGeneration,
        string EventName,
        Action? Rejected
    ) : OutboxWriteCommand;

    private sealed record FlushOutboxWrites(TaskCompletionSource Completion) : OutboxWriteCommand;

    private sealed record EddnSessionDescriptor(
        EddnSessionKey Key,
        UploadPayloadHeader Header,
        string? JournalDirectory
    )
    {
        internal static EddnSessionDescriptor? TryCreate(EddnApplyRequest request, string softwareVersion)
        {
            if (string.IsNullOrWhiteSpace(request.CommanderName))
            {
                return null;
            }

            string commander = request.CommanderName.Trim();
            string journalSeries = JournalFilePart.GetSeriesKey(request.JournalPath) ?? string.Empty;
            var key = new EddnSessionKey(
                commander.ToUpperInvariant(),
                request.FrontierId?.Trim().ToUpperInvariant() ?? string.Empty,
                journalSeries
            );
            string? journalDirectory = string.IsNullOrWhiteSpace(request.JournalDirectory)
                ? Path.GetDirectoryName(request.JournalPath)
                : request.JournalDirectory;
            return new EddnSessionDescriptor(
                key,
                new UploadPayloadHeader(commander, request.GameVersion, request.GameBuild, softwareVersion),
                journalDirectory
            );
        }
    }

    private sealed record EddnSessionKey(string Commander, string FrontierId, string JournalSeries);
}

/// <summary>Small seam consumed by one immutable Commander session.</summary>
internal interface IEddnSessionSink
{
    bool TryBeginIngestion(out long generation);

    bool TryEnqueue(
        EddnPreparedMessage prepared,
        UploadPayloadHeader header,
        long expectedGeneration,
        string eventName,
        out Guid messageId,
        Action? rejected = null
    );

    void DiscardPendingMessages(IReadOnlyCollection<Guid> messageIds);
}

public sealed record EddnPublishedEvent(string EventName, string SchemaReference, bool UsesTestSchemas);

public sealed record EddnPublicationResult(IReadOnlyList<EddnPublishedEvent> Published, IReadOnlyList<string> Warnings)
{
    public static EddnPublicationResult Empty { get; } = new([], []);
}
