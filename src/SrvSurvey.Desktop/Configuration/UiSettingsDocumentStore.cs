using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class UiSettingsDocumentStore
{
    private static readonly ConcurrentDictionary<string, PathState> PathStates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
    );
    private static readonly long RacyMtimeGuardTicks = TimeSpan.FromMilliseconds(50).Ticks;
    private readonly PathState state;
    private readonly bool flushToDisk;

    /// <summary>Configures atomic settings updates with optional disk flushing for recovery-critical data.</summary>
    public UiSettingsDocumentStore(string path, bool flushToDisk = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.flushToDisk = flushToDisk;
        Path = System.IO.Path.GetFullPath(path);
        state = PathStates.GetOrAdd(Path, static _ => new PathState());
    }

    public string Path { get; }

    public JsonObject Load()
    {
        lock (state.Gate)
        {
            return (JsonObject)GetOrLoadLocked(out _).DeepClone();
        }
    }

    /// <summary>Reads the cached settings document under the per-path lock without cloning it; callers must not mutate it.</summary>
    public T Read<T>(Func<JsonObject, T> reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        lock (state.Gate)
        {
            return reader(GetOrLoadLocked(out _));
        }
    }

    public void Update(Action<JsonObject> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (state.Gate)
        {
            JsonObject current = GetOrLoadLocked(out bool hasValidDiskDocument);
            var working = (JsonObject)current.DeepClone();
            update(working);
            if (hasValidDiskDocument && JsonNode.DeepEquals(current, working))
            {
                return;
            }

            byte[] written = WriteObject(working);
            FileStamp updatedStamp = ReadStamp(Path);
            state.Document = JsonNode.Parse(written) as JsonObject ?? working;
            state.Stamp = updatedStamp;
            state.HasCache = updatedStamp.Exists;
            state.WrittenByProcess = updatedStamp.Exists;
        }
    }

    private JsonObject GetOrLoadLocked(out bool hasValidDiskDocument)
    {
        FileStamp currentStamp = ReadStamp(Path);
        if (!currentStamp.Exists)
        {
            state.HasCache = false;
            state.WrittenByProcess = false;
            state.Document = [];
            hasValidDiskDocument = false;
            return state.Document;
        }

        if (
            state.HasCache
            && state.Stamp == currentStamp
            && (
                state.WrittenByProcess
                || DateTime.UtcNow.Ticks - currentStamp.LastWriteTimeUtcTicks >= RacyMtimeGuardTicks
            )
        )
        {
            hasValidDiskDocument = true;
            return state.Document;
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path)) is JsonObject parsed)
            {
                state.Document = parsed;
                state.Stamp = currentStamp;
                state.HasCache = true;
                state.WrittenByProcess = false;
                hasValidDiskDocument = true;
                return parsed;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Transient I/O or malformed files are never cached so recovery reads fresh bytes.
        }

        state.HasCache = false;
        state.WrittenByProcess = false;
        state.Document = [];
        hasValidDiskDocument = false;
        return state.Document;
    }

    private static FileStamp ReadStamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists
            ? new FileStamp(true, info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks)
            : default;
    }

    /// <summary>Replaces the settings document atomically and flushes it to disk when durability is requested.</summary>
    private byte[] WriteObject(JsonObject root)
    {
        string directory =
            System.IO.Path.GetDirectoryName(Path)
            ?? throw new InvalidOperationException("The UI settings path has no directory.");
        Directory.CreateDirectory(directory);

        byte[] payload;
        using (var buffer = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                root.WriteTo(writer);
            }

            payload = buffer.ToArray();
        }

        string temporaryPath = $"{Path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload);
                if (flushToDisk)
                {
                    stream.Flush(flushToDisk: true);
                }
            }

            File.Move(temporaryPath, Path, true);
            return payload;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private sealed class PathState
    {
        public Lock Gate { get; } = new();
        public bool HasCache { get; set; }
        public FileStamp Stamp { get; set; }
        public bool WrittenByProcess { get; set; }
        public JsonObject Document { get; set; } = [];
    }

    private readonly record struct FileStamp(
        bool Exists,
        long Length,
        long LastWriteTimeUtcTicks,
        long CreationTimeUtcTicks
    );
}

internal static class UiSettingsJson
{
    public static JsonObject? GetSection(JsonObject? root, string name) => root?[name] as JsonObject;

    public static JsonObject GetOrCreateSection(JsonObject root, string name)
    {
        if (root[name] is JsonObject section)
        {
            return section;
        }

        JsonObject created = [];
        root[name] = created;
        return created;
    }

    public static JsonObject GetOrCreateVersionedSection(JsonObject root, string name)
    {
        root["Version"] = 1;
        return GetOrCreateSection(root, name);
    }

    public static bool GetBool(JsonObject? section, string name, bool fallback) =>
        section?[name] is JsonValue value && value.TryGetValue<bool>(out bool result) ? result : fallback;

    public static bool? GetNullableBool(JsonObject? section, string name) =>
        section?[name] is JsonValue value && value.TryGetValue<bool>(out bool result) ? result : null;

    public static int GetInt(JsonObject? section, string name, int fallback) =>
        section?[name] is JsonValue value && value.TryGetValue<int>(out int result) ? result : fallback;

    public static int GetInt(JsonObject? section, string name, int fallback, int minimum, int maximum = int.MaxValue) =>
        section?[name] is JsonValue value && value.TryGetValue<int>(out int result)
            ? Math.Clamp(result, minimum, maximum)
            : fallback;

    public static double GetDouble(JsonObject? section, string name, double fallback) =>
        section?[name] is JsonValue value && value.TryGetValue<double>(out double result) && double.IsFinite(result)
            ? result
            : fallback;

    public static double GetDouble(JsonObject? section, string name, double fallback, double minimum, double maximum) =>
        section?[name] is JsonValue value && value.TryGetValue<double>(out double result) && double.IsFinite(result)
            ? Math.Clamp(result, minimum, maximum)
            : fallback;

    public static string? GetString(JsonObject? section, string name) =>
        section?[name] is JsonValue value && value.TryGetValue<string>(out string? result) ? result : null;

    public static string GetString(JsonObject? section, string name, string fallback) =>
        GetTrimmedString(section, name) ?? fallback;

    public static string? GetTrimmedString(JsonObject? section, string name) =>
        section?[name] is JsonValue value
        && value.TryGetValue<string>(out string? result)
        && !string.IsNullOrWhiteSpace(result)
            ? result.Trim()
            : null;
}
