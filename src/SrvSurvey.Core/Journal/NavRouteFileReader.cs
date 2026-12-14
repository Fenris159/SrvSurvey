using System.Text.Json;
using System.Text.Json.Serialization;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Journal;

public static class NavRouteFileReader
{
    public const string FileName = "NavRoute.json";

    public static async Task<NavRouteReadResult> ReadAsync(
        string path,
        int maximumAttempts = 3,
        TimeSpan? retryDelay = null,
        CancellationToken cancellationToken = default
    )
    {
        CompanionReadOutcome<NavRouteSnapshot> outcome = await CompanionFileReader
            .ReadAsync(path, Parse, null, maximumAttempts, retryDelay, cancellationToken)
            .ConfigureAwait(false);
        return new NavRouteReadResult(outcome.Value, outcome.ContentHash, outcome.Error, outcome.Attempts);
    }

    internal static NavRouteSnapshot Parse(ReadOnlySpan<byte> utf8Json)
    {
        NavRouteData data =
            JsonSerializer.Deserialize<NavRouteData>(utf8Json, CompanionFileReader.SerializerOptions)
            ?? throw new JsonException("NavRoute.json contained no JSON value.");
        NavRouteEntry[] entries = (data.Route ?? [])
            .Where(entry => !string.IsNullOrWhiteSpace(entry.StarSystem))
            .Select(entry => new NavRouteEntry(
                entry.StarSystem!,
                entry.SystemAddress,
                GetCoordinate(entry.StarPos),
                entry.StarClass
            ))
            .ToArray();
        return new NavRouteSnapshot(data.Timestamp, data.EventName ?? string.Empty, entries);
    }

    private static GalacticCoordinate? GetCoordinate(IReadOnlyList<double>? position)
    {
        return
            position is { Count: >= 3 }
            && double.IsFinite(position[0])
            && double.IsFinite(position[1])
            && double.IsFinite(position[2])
            ? new GalacticCoordinate(position[0], position[1], position[2])
            : null;
    }

    private sealed record NavRouteData(
        DateTimeOffset Timestamp,
        [property: JsonPropertyName("event")] string? EventName,
        IReadOnlyList<NavRouteEntryData>? Route
    );

    private sealed record NavRouteEntryData(
        string? StarSystem,
        long SystemAddress,
        IReadOnlyList<double>? StarPos,
        string? StarClass
    );
}

public sealed record NavRouteSnapshot(DateTimeOffset Timestamp, string EventName, IReadOnlyList<NavRouteEntry> Route);

public sealed record NavRouteEntry(
    string StarSystem,
    long SystemAddress,
    GalacticCoordinate? Position,
    string? StarClass
)
{
    public BoxelSystemObservation? ToBoxelObservation()
    {
        bool resolved = BoxelAddress.TryResolveSearchSystem(StarSystem, SystemAddress, out BoxelAddress? boxel);
        return resolved && boxel is not null ? new BoxelSystemObservation(boxel, Position, null, null, false) : null;
    }
}

public sealed record NavRouteReadResult(NavRouteSnapshot? Snapshot, string? ContentHash, string? Error, int Attempts)
{
    public bool IsSuccess => Snapshot is not null;
}
