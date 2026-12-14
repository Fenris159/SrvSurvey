using System.Text.Json;
using System.Text.Json.Serialization;

namespace SrvSurvey.Core.Journal;

public static class CargoFileReader
{
    public const string FileName = "Cargo.json";

    public static async Task<CargoReadResult> ReadAsync(
        string path,
        int maximumAttempts = 3,
        TimeSpan? retryDelay = null,
        CancellationToken cancellationToken = default
    )
    {
        CompanionReadOutcome<CargoSnapshot> outcome = await CompanionFileReader
            .ReadAsync(path, Parse, null, maximumAttempts, retryDelay, cancellationToken)
            .ConfigureAwait(false);
        return new CargoReadResult(outcome.Value, outcome.ContentHash, outcome.Error, outcome.Attempts);
    }

    internal static CargoSnapshot Parse(ReadOnlySpan<byte> utf8Json)
    {
        CargoData data =
            JsonSerializer.Deserialize<CargoData>(utf8Json, CompanionFileReader.SerializerOptions)
            ?? throw new JsonException("Cargo.json contained no JSON value.");
        CargoItem[] items = (data.Inventory ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.Name) && item.Count > 0)
            .GroupBy(item => item.Name!, StringComparer.OrdinalIgnoreCase)
            .Select(group => new CargoItem(
                group.Key,
                group.Select(item => item.LocalizedName).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)),
                group.Sum(item => item.Count),
                group.Sum(item => item.Stolen)
            ))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new CargoSnapshot(
            data.Timestamp,
            data.EventName ?? string.Empty,
            data.Vessel ?? string.Empty,
            items.Sum(item => item.Count),
            items
        );
    }

    private sealed record CargoData(
        DateTimeOffset Timestamp,
        [property: JsonPropertyName("event")] string? EventName,
        string? Vessel,
        IReadOnlyList<CargoItemData>? Inventory
    );

    private sealed record CargoItemData(
        string? Name,
        [property: JsonPropertyName("Name_Localised")] string? LocalizedName,
        int Count,
        int Stolen
    );
}

public sealed record CargoSnapshot(
    DateTimeOffset Timestamp,
    string EventName,
    string Vessel,
    int Count,
    IReadOnlyList<CargoItem> Inventory
)
{
    public int GetCount(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Inventory
                .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
                ?.Count
            ?? 0;
    }
}

public sealed record CargoItem(string Name, string? LocalizedName, int Count, int Stolen);

public sealed record CargoReadResult(CargoSnapshot? Snapshot, string? ContentHash, string? Error, int Attempts)
{
    public bool IsSuccess => Snapshot is not null;
}
