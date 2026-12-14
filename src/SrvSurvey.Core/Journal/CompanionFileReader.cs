using System.Security.Cryptography;
using System.Text.Json;

namespace SrvSurvey.Core.Journal;

internal delegate T CompanionPayloadParser<out T>(ReadOnlySpan<byte> utf8Json);

internal readonly record struct CompanionReadOutcome<T>(
    T? Value,
    string? ContentHash,
    string? Error,
    int Attempts,
    bool IsUnchanged
);

internal static class CompanionFileReader
{
    internal static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNameCaseInsensitive = true };

    internal static async Task<CompanionReadOutcome<T>> ReadAsync<T>(
        string path,
        CompanionPayloadParser<T> parse,
        string? previousContentHash = null,
        int maximumAttempts = 3,
        TimeSpan? retryDelay = null,
        CancellationToken cancellationToken = default
    )
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumAttempts, 1);
        TimeSpan delay = retryDelay ?? TimeSpan.FromMilliseconds(25);
        Exception? lastException = null;

        for (int attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
                int capacity = (int)Math.Min(stream.Length, 1024 * 1024);
                using var content = new MemoryStream(capacity);
                await stream.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
                return ProcessPayload(content, parse, previousContentHash, attempt);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or JsonException or OverflowException)
            {
                lastException = exception;
                if (attempt < maximumAttempts)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return new CompanionReadOutcome<T>(
            null,
            null,
            $"Could not read {path} after {maximumAttempts} attempts: " + lastException?.Message,
            maximumAttempts,
            IsUnchanged: false
        );
    }

    private static CompanionReadOutcome<T> ProcessPayload<T>(
        MemoryStream content,
        CompanionPayloadParser<T> parse,
        string? previousContentHash,
        int attempt
    )
        where T : class
    {
        ReadOnlySpan<byte> bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (previousContentHash is not null && string.Equals(hash, previousContentHash, StringComparison.Ordinal))
        {
            return new CompanionReadOutcome<T>(null, hash, null, attempt, IsUnchanged: true);
        }

        return new CompanionReadOutcome<T>(parse(bytes), hash, null, attempt, IsUnchanged: false);
    }
}
