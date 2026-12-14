using System.Text.Json;

namespace SrvSurvey.Core.Journal;

public static class StatusFileReader
{
    public const string FileName = "Status.json";

    public static async Task<StatusReadResult> ReadAsync(
        string path,
        int maximumAttempts = 3,
        TimeSpan? retryDelay = null,
        CancellationToken cancellationToken = default
    )
    {
        CompanionReadOutcome<EliteStatus> outcome = await CompanionFileReader
            .ReadAsync(path, Parse, null, maximumAttempts, retryDelay, cancellationToken)
            .ConfigureAwait(false);
        return new StatusReadResult(outcome.Value, outcome.ContentHash, outcome.Error, outcome.Attempts);
    }

    internal static EliteStatus Parse(ReadOnlySpan<byte> utf8Json) =>
        JsonSerializer.Deserialize<EliteStatus>(utf8Json, CompanionFileReader.SerializerOptions)
        ?? throw new JsonException("Status.json contained no JSON value.");
}

public sealed record StatusReadResult(EliteStatus? Status, string? ContentHash, string? Error, int Attempts)
{
    public bool IsSuccess => Status is not null;
}
