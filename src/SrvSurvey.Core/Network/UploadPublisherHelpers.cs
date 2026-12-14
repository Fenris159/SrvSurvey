using System.Net.Http.Headers;
using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Diagnostics;

namespace SrvSurvey.Core.Network;

/// <summary>Shared transport-classification, retry, identity, and diagnostic helpers for journal upload publishers.</summary>
internal static class UploadPublisherHelpers
{
    public static void SafeLog(Action<string> log, string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        try
        {
            log(message);
        }
        catch
        {
            // Diagnostics must never interrupt journal publication.
        }
    }

    public static bool IsTransientHttpStatus(int statusCode) => statusCode is 408 or 429 or >= 500;

    public static TimeSpan? GetRetryAfter(RetryConditionHeaderValue? retryAfter, DateTimeOffset now)
    {
        if (retryAfter?.Delta is { } delta)
        {
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }

        if (retryAfter?.Date is not { } date)
        {
            return null;
        }

        TimeSpan delay = date - now;
        return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
    }

    public static TimeSpan ComputeBackoffDelay(TimeSpan baseInterval, int consecutiveFailures)
    {
        int exponent = Math.Min(Math.Max(consecutiveFailures - 1, 0), 4);
        return TimeSpan.FromTicks(baseInterval.Ticks * (1L << exponent));
    }

    public static string SafeStatusText(string? value)
    {
        const int maximumLength = 300;
        if (string.IsNullOrWhiteSpace(value))
        {
            return "no status text supplied";
        }

        string normalized = string.Join(
            " ",
            value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        );
        return normalized.Length <= maximumLength ? normalized : $"{normalized[..maximumLength]}...";
    }

    public static bool IsBetaVersion(string? gameVersion)
    {
        return !string.IsNullOrWhiteSpace(gameVersion)
            && (
                gameVersion.Contains("beta", StringComparison.OrdinalIgnoreCase)
                || gameVersion.Contains("alpha", StringComparison.OrdinalIgnoreCase)
            );
    }

    public static bool IsLiveVersion(string? gameVersion, bool isOdyssey)
    {
        if (isOdyssey)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(gameVersion))
        {
            return false;
        }

        string numeric = new string(
            gameVersion.TakeWhile(character => character is (>= '0' and <= '9') or '.').ToArray()
        );
        return Version.TryParse(numeric.TrimEnd('.'), out Version? version) && version.Major >= 4;
    }

    public static bool JournalIdentityMatchesSession(JObject entry, string expectedCommander, string expectedFrontierId)
    {
        string? eventName = entry.Value<string>("event");
        string? commander = eventName switch
        {
            "Commander" => entry.Value<string>("Name"),
            "LoadGame" => entry.Value<string>("Commander"),
            _ => null,
        };
        string? frontierId = eventName is "Commander" or "LoadGame" ? entry.Value<string>("FID") : null;
        if (
            !string.IsNullOrWhiteSpace(commander)
            && !string.Equals(commander.Trim(), expectedCommander, StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(frontierId)
            || string.Equals(frontierId.Trim(), expectedFrontierId, StringComparison.OrdinalIgnoreCase);
    }

    public static void ClearRetainedAccount<T>(
        JournalUploadOutbox<T>? outbox,
        string? account,
        Action<string> log,
        string providerName
    )
        where T : class
    {
        if (outbox is null || account is null)
        {
            return;
        }

        try
        {
            if (outbox.TryOpen(account, out _))
            {
                outbox.Clear();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SafeLog(log, $"{providerName} could not clear this account's retained uploads: {exception.Message}");
        }
    }

    public static string? TryFormatSuccessWindow(
        UploadSuccessLogAggregator aggregator,
        int count,
        string providerName,
        string singularLabel,
        string pluralLabel
    )
    {
        if (count <= 0 || aggregator.Record(count) is not { } completedCount)
        {
            return null;
        }

        string label = completedCount == 1 ? singularLabel : pluralLabel;
        return $"{providerName} uploaded {completedCount:N0} {label} in the previous 15-minute activity window.";
    }
}

/// <summary>Coordinates a single background upload task and its cancellation lifecycle under a caller-owned lock.</summary>
internal sealed class ActiveSendCoordinator<TResult>(Lock sync, TResult empty, Func<TResult, TResult, TResult> combine)
    : IDisposable
{
    private Task<TResult>? activeTask;
    private CancellationTokenSource? activeCancellation;

    public bool HasActiveLocked => activeTask is not null;

    public CancellationTokenSource? ActiveCancellationLocked => activeCancellation;

    public void StartLocked(Func<CancellationToken, Task<TResult>> run, CancellationToken lifetimeToken)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        activeCancellation = cancellation;
        activeTask = Task.Run(() => run(cancellation.Token), CancellationToken.None);
    }

    public TResult TakeCompleted()
    {
        Task<TResult>? completed;
        CancellationTokenSource? completedCancellation;
        lock (sync)
        {
            if (activeTask?.IsCompleted != true)
            {
                return empty;
            }

            completed = activeTask;
            activeTask = null;
            completedCancellation = activeCancellation;
            activeCancellation = null;
        }

        try
        {
            return completed.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return empty;
        }
        finally
        {
            completedCancellation?.Dispose();
        }
    }

    public async Task<TResult> WaitAsync(CancellationToken cancellationToken)
    {
        TResult completed = TakeCompleted();
        Task<TResult>? active;
        lock (sync)
        {
            active = activeTask;
        }

        if (active is null)
        {
            return completed;
        }

        TResult sent = await active.WaitAsync(cancellationToken).ConfigureAwait(false);
        CancellationTokenSource? completedCancellation = null;
        lock (sync)
        {
            if (ReferenceEquals(activeTask, active))
            {
                activeTask = null;
                completedCancellation = activeCancellation;
                activeCancellation = null;
            }
        }

        completedCancellation?.Dispose();
        return combine(completed, sent);
    }

    public void Dispose()
    {
        CancellationTokenSource? cancellation;
        lock (sync)
        {
            cancellation = activeCancellation;
            activeCancellation = null;
        }

        cancellation?.Dispose();
    }
}
