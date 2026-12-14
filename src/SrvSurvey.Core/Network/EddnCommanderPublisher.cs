using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SrvSurvey.Core.Network;

/// <summary>Gives concurrent commanders independent durable EDDN queues while preserving legacy pending reports.</summary>
public sealed class EddnCommanderPublisher : IEddnPublisher, IDisposable
{
    private readonly Lock sync = new();
    private readonly Lock applySync = new();
    private readonly Dictionary<string, EddnPublisher> publishers = new(StringComparer.Ordinal);
    private readonly Func<string, string?, EddnPublisher> create;
    private readonly string directory;
    private readonly string legacyOutboxPath;
    private EddnPublisher? legacy;
    private JournalUploadPrivacy? privacy;
    private string? activeAccount;
    private long explicitConsentGeneration;
    private bool enabled;
    private bool suspended;
    private bool companionDataAllowed = true;
    private bool disposed;

    internal Func<string, JObject, CancellationToken, Task<EddnCompanionReadResult>>? CompanionReader { get; init; }

    /// <summary>Restores account queues with shared consent scoped to this settings profile and a legacy drain-only queue.</summary>
    public EddnCommanderPublisher(
        string softwareVersion,
        string directory,
        string legacyOutboxPath,
        HttpClient? client = null,
        Action<string>? log = null,
        Func<DateTimeOffset>? utcNow = null,
        bool automaticProcessing = true
    )
    {
        this.directory = directory;
        this.legacyOutboxPath = legacyOutboxPath;
        create = (path, consent) =>
            new EddnPublisher(
                softwareVersion,
                new EddnOutboxStorage(path, consent),
                client,
                log: log,
                utcNow: utcNow,
                automaticProcessing: automaticProcessing
            )
            {
                CompanionReader = CompanionReader,
            };
        if (HasPersistedOutbox(legacyOutboxPath))
        {
            legacy = create(legacyOutboxPath, null);
        }
    }

    /// <summary>Routes an immutable commander session to its own queue rather than competing for another client's lease.</summary>
    public Task<EddnPublicationResult> ApplyAsync(
        EddnApplyRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        long seenConsentGeneration;
        lock (sync)
        {
            if (disposed)
            {
                return Task.FromResult(EddnPublicationResult.Empty);
            }

            seenConsentGeneration = explicitConsentGeneration;
        }

        lock (applySync)
        {
            EddnPublisher? retired;
            lock (sync)
            {
                if (disposed)
                {
                    return Task.FromResult(EddnPublicationResult.Empty);
                }

                retired = SelectRetiredPublisherLocked(request.FrontierId);
            }

            retired?.RetireActiveSession();

            lock (sync)
            {
                if (
                    disposed
                    || string.IsNullOrWhiteSpace(request.FrontierId)
                    || (explicitConsentGeneration != seenConsentGeneration && request.Enabled != enabled)
                )
                {
                    return Task.FromResult(EddnPublicationResult.Empty);
                }

                SetEnabledLocked(request.Enabled);
                string account = AccountKey(request.FrontierId);
                if (
                    !request.Enabled
                    && !publishers.ContainsKey(account)
                    && !HasPersistedOutbox(AccountOutboxPath(account))
                )
                {
                    activeAccount = null;
                    return Task.FromResult(EddnPublicationResult.Empty);
                }

                activeAccount = account;
                EddnPublisher publisher = GetOrCreatePublisher(account);
                return publisher.ApplyAsync(request, cancellationToken);
            }
        }
    }

    private EddnPublisher? SelectRetiredPublisherLocked(string? frontierId)
    {
        if (activeAccount is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(frontierId))
        {
            publishers.TryGetValue(activeAccount, out EddnPublisher? retired);
            activeAccount = null;
            return retired;
        }

        string account = AccountKey(frontierId);
        return
            !string.Equals(activeAccount, account, StringComparison.Ordinal)
            && publishers.TryGetValue(activeAccount, out EddnPublisher? switched)
            ? switched
            : null;
    }

    public void SetUploadPrivacy(JournalUploadPrivacy policy)
    {
        lock (sync)
        {
            privacy = policy;
            legacy?.SetUploadPrivacy(policy);
            foreach (EddnPublisher publisher in publishers.Values)
            {
                publisher.SetUploadPrivacy(policy);
            }
        }
    }

    /// <summary>Restores only the selected commander's persisted queue before journal activity, without leasing another instance's account.</summary>
    public void RestorePendingAccount(string? frontierId)
    {
        lock (sync)
        {
            if (disposed || string.IsNullOrWhiteSpace(frontierId))
            {
                return;
            }
            string account = AccountKey(frontierId);
            if (HasPersistedOutbox(AccountOutboxPath(account)))
            {
                GetOrCreatePublisher(account);
            }
        }
    }

    private static bool HasPersistedOutbox(string path) => File.Exists(path) || Directory.Exists(path + ".d");

    private string AccountOutboxPath(string account) => Path.Combine(directory, account, "outbox.json");

    /// <summary>Uses the same bounded, normalized account path for both startup recovery and live capture.</summary>
    private static string AccountKey(string frontierId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(frontierId.Trim().ToUpperInvariant())));

    /// <summary>Opens a selected account with the current consent and suspension state while the routing lock is held.</summary>
    private EddnPublisher GetOrCreatePublisher(string account)
    {
        if (!publishers.TryGetValue(account, out EddnPublisher? publisher))
        {
            publisher = create(AccountOutboxPath(account), Path.Combine(directory, "consent"));
            if (privacy is not null)
            {
                publisher.SetUploadPrivacy(privacy);
            }
            publisher.SetSuspended(suspended);
            publisher.SetCompanionDataAllowed(companionDataAllowed);
            publisher.SetEnabled(enabled);
            publishers.Add(account, publisher);
        }
        return publisher;
    }

    private EddnPublisher? EnsureLegacyPublisherLocked()
    {
        if (legacy is null && HasPersistedOutbox(legacyOutboxPath))
        {
            legacy = create(legacyOutboxPath, null);
            if (privacy is not null)
            {
                legacy.SetUploadPrivacy(privacy);
            }
            legacy.SetSuspended(suspended);
            legacy.SetCompanionDataAllowed(companionDataAllowed);
        }

        return legacy;
    }

    /// <summary>Propagates consent to loaded queues; the shared marker also protects queues owned by other instances.</summary>
    public void SetEnabled(bool enabled)
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            explicitConsentGeneration++;
            SetEnabledLocked(enabled);
        }
    }

    private void SetEnabledLocked(bool enabled)
    {
        this.enabled = enabled;
        EnsureLegacyPublisherLocked()?.SetEnabled(enabled);
        foreach (EddnPublisher publisher in publishers.Values)
        {
            publisher.SetEnabled(enabled);
        }
    }

    /// <summary>Pauses uncertain live attribution without discarding already captured payloads.</summary>
    public void SetSuspended(bool suspended)
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            this.suspended = suspended;
            legacy?.SetSuspended(suspended);
            foreach (EddnPublisher publisher in publishers.Values)
            {
                publisher.SetSuspended(suspended);
            }
        }
    }

    /// <summary>Revokes companion reads across loaded accounts while their attributed outboxes continue draining.</summary>
    public void SetCompanionDataAllowed(bool allowed)
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            companionDataAllowed = allowed;
            foreach (EddnPublisher publisher in publishers.Values)
            {
                publisher.SetCompanionDataAllowed(allowed);
            }
        }
    }

    /// <summary>Waits for captured companion evidence and attempts due reports without bypassing retry deadlines.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        EddnPublisher[] captured;
        lock (sync)
        {
            captured = legacy is null ? [.. publishers.Values] : [legacy, .. publishers.Values];
        }
        foreach (EddnPublisher publisher in captured)
        {
            await publisher.WaitForCompanionReadsAsync(cancellationToken).ConfigureAwait(false);
            await publisher.ProcessPendingAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Releases every owned queue without deleting pending reports or receipts.</summary>
    public void Dispose()
    {
        EddnPublisher[] captured;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            activeAccount = null;
            captured = legacy is null ? [.. publishers.Values] : [legacy, .. publishers.Values];
            legacy = null;
            publishers.Clear();
        }
        foreach (EddnPublisher publisher in captured)
        {
            publisher.Dispose();
        }
    }
}
