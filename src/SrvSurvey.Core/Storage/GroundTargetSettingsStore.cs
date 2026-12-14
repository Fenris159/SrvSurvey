using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Navigation;

namespace SrvSurvey.Core.Storage;

public sealed class GroundTargetSettingsStore(string dataDirectory)
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetFullPath(dataDirectory), "settings.json");

    public GroundTargetSettingsLoadResult Load()
    {
        if (!File.Exists(Path))
        {
            return new GroundTargetSettingsLoadResult(Path, false, GroundTargetSnapshot.Empty, null);
        }

        try
        {
            using var stream = new FileStream(
                Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
            if (JsonNode.Parse(stream) is not JsonObject root)
            {
                return new GroundTargetSettingsLoadResult(Path, true, null, $"{Path} does not contain a JSON object.");
            }

            bool active = GetBoolean(root, "targetLatLongActive") ?? false;
            var coordinate = root["targetLatLong"] as JsonObject;
            double latitude = coordinate is null ? 0 : GetDouble(coordinate, "lat") ?? 0;
            double longitude = coordinate is null ? 0 : GetDouble(coordinate, "long") ?? 0;
            try
            {
                return new GroundTargetSettingsLoadResult(
                    Path,
                    true,
                    new GroundTargetSnapshot(active, new SurfaceCoordinate(latitude, longitude)),
                    null
                );
            }
            catch (ArgumentOutOfRangeException exception)
            {
                return new GroundTargetSettingsLoadResult(
                    Path,
                    true,
                    null,
                    $"The saved ground target is invalid: {exception.Message}"
                );
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new GroundTargetSettingsLoadResult(Path, true, null, $"Could not read {Path}: {exception.Message}");
        }
    }

    public Task SaveAsync(GroundTargetSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return SettingsJsonFile.UpdateAsync(
            Path,
            root =>
            {
                if (root["targetLatLong"] is not JsonObject coordinate)
                {
                    coordinate = [];
                    root["targetLatLong"] = coordinate;
                }

                coordinate["lat"] = snapshot.Target.Latitude;
                coordinate["long"] = snapshot.Target.Longitude;
                root["targetLatLongActive"] = snapshot.IsActive;
            },
            cancellationToken
        );
    }

    private static bool? GetBoolean(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonValue value && value.TryGetValue<bool>(out bool result) ? result : null;
    }

    private static double? GetDouble(JsonObject root, string propertyName)
    {
        if (root[propertyName] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<double>(out double result))
        {
            return result;
        }

        return value.TryGetValue<long>(out long integer) ? integer : null;
    }
}

public sealed record GroundTargetSettingsLoadResult(
    string Path,
    bool Exists,
    GroundTargetSnapshot? Snapshot,
    string? Error
)
{
    public bool IsSuccess => Snapshot is not null;
}
