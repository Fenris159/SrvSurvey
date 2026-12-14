using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Core.Storage;

public sealed class SystemNotesSettingsStore(string dataDirectory)
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetFullPath(dataDirectory), "settings.json");

    public SystemNotesSettingsLoadResult Load()
    {
        if (!File.Exists(Path))
        {
            return new SystemNotesSettingsLoadResult(Path, false, SystemNotesSettingsSnapshot.Default, null);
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
                return new SystemNotesSettingsLoadResult(Path, true, null, $"{Path} does not contain a JSON object.");
            }

            return new SystemNotesSettingsLoadResult(
                Path,
                true,
                new SystemNotesSettingsSnapshot(
                    GetBoolean(root, "systemNotesTopMost") ?? false,
                    GetString(root, "screenshotTargetFolder"),
                    GetBoolean(root, "viewJourneyTopMost") ?? false,
                    GetBoolean(root, "viewJourneyGalacticTime") ?? false
                ),
                null
            );
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SystemNotesSettingsLoadResult(Path, true, null, $"Could not read {Path}: {exception.Message}");
        }
    }

    public Task SaveAlwaysOnTopAsync(bool alwaysOnTop, CancellationToken cancellationToken = default)
    {
        return SettingsJsonFile.UpdateAsync(Path, root => root["systemNotesTopMost"] = alwaysOnTop, cancellationToken);
    }

    public Task SaveJourneyPreferencesAsync(
        bool alwaysOnTop,
        bool useGalacticTime,
        CancellationToken cancellationToken = default
    )
    {
        return SettingsJsonFile.UpdateAsync(
            Path,
            root =>
            {
                root["viewJourneyTopMost"] = alwaysOnTop;
                root["viewJourneyGalacticTime"] = useGalacticTime;
            },
            cancellationToken
        );
    }

    public string? GetImagesDirectory(string systemName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(systemName);
        SystemNotesSettingsLoadResult result = Load();
        if (!result.IsSuccess || string.IsNullOrWhiteSpace(result.Snapshot!.ScreenshotTargetFolder))
        {
            return null;
        }

        return System.IO.Path.Combine(
            result.Snapshot.ScreenshotTargetFolder,
            SystemNoteStore.MakeSafeFileName(systemName)
        );
    }

    private static bool? GetBoolean(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonValue value && value.TryGetValue<bool>(out bool result) ? result : null;
    }

    private static string? GetString(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonValue value && value.TryGetValue<string>(out string? result) ? result : null;
    }
}

public sealed record SystemNotesSettingsSnapshot(
    bool AlwaysOnTop,
    string? ScreenshotTargetFolder,
    bool JourneyAlwaysOnTop = false,
    bool JourneyUseGalacticTime = false
)
{
    public static SystemNotesSettingsSnapshot Default { get; } = new(false, null, false, false);
}

public sealed record SystemNotesSettingsLoadResult(
    string Path,
    bool Exists,
    SystemNotesSettingsSnapshot? Snapshot,
    string? Error
)
{
    public bool IsSuccess => Snapshot is not null;
}
