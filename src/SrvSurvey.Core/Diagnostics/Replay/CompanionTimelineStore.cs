using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Diagnostics.Replay;

public enum ReplayInputKind
{
    Journal,
    Status,
    Cargo,
    ShipLocker,
    NavRoute,
    Market,
}

public sealed record CompanionTimelineEntry(DateTimeOffset Timestamp, ReplayInputKind Kind, string RawJson)
{
    public string FileName => CompanionTimelineFileNames.Resolve(Kind);
}

internal static class CompanionTimelineFileNames
{
    public static string Resolve(ReplayInputKind kind) =>
        kind switch
        {
            ReplayInputKind.Status => StatusFileReader.FileName,
            ReplayInputKind.Cargo => CargoFileReader.FileName,
            ReplayInputKind.ShipLocker => ShipLockerFileReader.FileName,
            ReplayInputKind.NavRoute => NavRouteFileReader.FileName,
            ReplayInputKind.Market => MarketFileReader.FileName,
            _ => throw new InvalidOperationException($"{kind} is not a companion-file input."),
        };
}

public sealed class CompanionTimelineStore : IDisposable
{
    public const string DirectoryName = "diagnostic-companion-history";
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(5);
    private readonly string directory;
    private readonly TimeProvider timeProvider;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<ReplayInputKind, string> lastPayloadHashes = [];
    private DateTimeOffset lastCleanup = DateTimeOffset.MinValue;
    private bool disposed;

    public CompanionTimelineStore(string directory, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = Path.GetFullPath(directory);
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static TimeSpan Retention { get; } = TimeSpan.FromHours(24);

    public string DirectoryPath => directory;

    public static string ResolveDirectory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), DirectoryName);
    }

    private static bool HasCompanionUpdate(JournalMonitorUpdate update) =>
        update.Status is not null
        || update.Cargo is not null
        || update.ShipLocker is not null
        || update.NavRoute is not null
        || update.Market is not null;

    private static void SortEntries(List<EncodedCompanionEntry> entries)
    {
        if (entries.Count <= 1)
        {
            return;
        }

        entries.Sort(
            static (left, right) =>
            {
                int byTime = left.Entry.Timestamp.CompareTo(right.Entry.Timestamp);
                return byTime != 0 ? byTime : left.Entry.Kind.CompareTo(right.Entry.Kind);
            }
        );
    }

    public async Task AppendAsync(JournalMonitorUpdate update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!HasCompanionUpdate(update))
        {
            return;
        }

        DateTimeOffset observedAt = timeProvider.GetUtcNow();
        List<EncodedCompanionEntry> entries = CompanionTimelineCodec.EncodeWithHashes(update, observedAt);
        SortEntries(entries);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool directoryEnsured = false;
            DateTimeOffset cutoff = observedAt - Retention;
            foreach (EncodedCompanionEntry encoded in entries)
            {
                CompanionTimelineEntry entry = encoded.Entry;
                if (entry.Timestamp < cutoff || IsDuplicate(entry.Kind, encoded.StateHash))
                {
                    continue;
                }

                if (!directoryEnsured)
                {
                    Directory.CreateDirectory(directory);
                    directoryEnsured = true;
                }

                string path = ResolveSegmentPath(entry.Timestamp);
                byte[] bytes = CompanionTimelineCodec.SerializeEntryUtf8Line(entry);
                await using var stream = new FileStream(
                    path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.Read,
                    bufferSize: 16 * 1024,
                    useAsync: true
                );
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (observedAt - lastCleanup >= CleanupInterval)
            {
                if (directoryEnsured || Directory.Exists(directory))
                {
                    await PruneAsync(cutoff, cancellationToken).ConfigureAwait(false);
                }

                lastCleanup = observedAt;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task CleanupAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            await PruneAsync(now - Retention, cancellationToken).ConfigureAwait(false);
            lastCleanup = now;
        }
        finally
        {
            gate.Release();
        }
    }

    private bool IsDuplicate(ReplayInputKind kind, string hash)
    {
        if (
            lastPayloadHashes.TryGetValue(kind, out string? previous)
            && string.Equals(previous, hash, StringComparison.Ordinal)
        )
        {
            return true;
        }

        lastPayloadHashes[kind] = hash;
        return false;
    }

    private string ResolveSegmentPath(DateTimeOffset timestamp)
    {
        string name = timestamp.UtcDateTime.ToString("yyyyMMddHH'.jsonl'", CultureInfo.InvariantCulture);
        return Path.Combine(directory, name);
    }

    private async Task PruneAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        foreach (string path in Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileNameWithoutExtension(path);
            if (
                !DateTimeOffset.TryParseExact(
                    name,
                    "yyyyMMddHH",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset segmentStart
                )
            )
            {
                continue;
            }

            if (segmentStart.AddHours(1) <= cutoff)
            {
                File.Delete(path);
                continue;
            }

            if (segmentStart <= cutoff && cutoff < segmentStart.AddHours(1))
            {
                await RewriteBoundarySegmentAsync(path, cutoff, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task RewriteBoundarySegmentAsync(
        string path,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken
    )
    {
        string temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (
                var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 16 * 1024,
                    useAsync: true
                )
            )
            {
                await foreach (CompanionTimelineEntry entry in StreamFileAsync(path, cancellationToken))
                {
                    if (entry.Timestamp < cutoff)
                    {
                        continue;
                    }

                    byte[] bytes = CompanionTimelineCodec.SerializeEntryUtf8Line(entry);
                    await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static async IAsyncEnumerable<CompanionTimelineEntry> StreamAsync(
        string directory,
        DateTimeOffset? from,
        DateTimeOffset? to,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string fullDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(fullDirectory))
        {
            yield break;
        }

        foreach (
            string? path in Directory
                .EnumerateFiles(fullDirectory, "*.jsonl", SearchOption.TopDirectoryOnly)
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
        )
        {
            await foreach (CompanionTimelineEntry entry in StreamFileAsync(path, cancellationToken))
            {
                if ((from is null || entry.Timestamp >= from) && (to is null || entry.Timestamp <= to))
                {
                    yield return entry;
                }
            }
        }
    }

    internal static async IAsyncEnumerable<CompanionTimelineEntry> StreamFileAsync(
        string path,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            useAsync: true
        );
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        while (line is not null)
        {
            string? nextLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                line = nextLine;
                continue;
            }

            CompanionTimelineEntry entry;
            try
            {
                entry = CompanionTimelineCodec.DeserializeEntry(line);
            }
            catch (JsonException) when (nextLine is null)
            {
                yield break;
            }

            yield return entry;
            line = nextLine;
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        gate.Dispose();
    }
}

internal readonly record struct EncodedCompanionEntry(CompanionTimelineEntry Entry, string StateHash);

internal static class CompanionTimelineCodec
{
    private const string EventProperty = "event";
    private const string LocalizedNameProperty = "Name_Localised";
    private const string StarSystemProperty = "StarSystem";
    private const string TimestampProperty = "timestamp";
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new JournalTimestampConverter() },
    };
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        Converters = { new JournalTimestampConverter() },
    };

    public static List<EncodedCompanionEntry> EncodeWithHashes(JournalMonitorUpdate update, DateTimeOffset observedAt)
    {
        var entries = new List<EncodedCompanionEntry>(5);
        Add(entries, ReplayInputKind.Status, update.Status, observedAt);
        Add(entries, ReplayInputKind.Cargo, update.Cargo, observedAt);
        Add(entries, ReplayInputKind.ShipLocker, update.ShipLocker, observedAt);
        Add(entries, ReplayInputKind.NavRoute, update.NavRoute, observedAt);
        Add(entries, ReplayInputKind.Market, update.Market, observedAt);
        return entries;
    }

    private static void Add<T>(
        List<EncodedCompanionEntry> entries,
        ReplayInputKind kind,
        T? snapshot,
        DateTimeOffset observedAt
    )
        where T : class
    {
        if (snapshot is null)
        {
            return;
        }

        DateTimeOffset timestamp = GetTimestamp(snapshot);
        if (timestamp == default)
        {
            timestamp = observedAt;
        }

        JsonObject payload = BuildPayload(kind, snapshot, timestamp);
        string rawJson = payload.ToJsonString(Json);
        _ = payload.Remove(TimestampProperty);
        string stateHash = ComputePayloadStateHash(payload);
        entries.Add(
            new EncodedCompanionEntry(new CompanionTimelineEntry(timestamp.ToUniversalTime(), kind, rawJson), stateHash)
        );
    }

    private static DateTimeOffset GetTimestamp(object snapshot) =>
        snapshot switch
        {
            EliteStatus status => status.Timestamp,
            CargoSnapshot cargo => cargo.Timestamp,
            ShipLockerSnapshot locker => locker.Timestamp,
            NavRouteSnapshot route => route.Timestamp,
            MarketSnapshot market => market.Timestamp,
            _ => default,
        };

    private static JsonObject BuildPayload<T>(ReplayInputKind kind, T snapshot, DateTimeOffset timestamp)
        where T : class =>
        kind switch
        {
            ReplayInputKind.Status => JsonSerializer
                .SerializeToNode(((EliteStatus)(object)snapshot) with { Timestamp = timestamp }, PayloadJson)!
                .AsObject(),
            ReplayInputKind.Cargo => EncodeCargo((CargoSnapshot)(object)snapshot, timestamp),
            ReplayInputKind.ShipLocker => EncodeShipLocker((ShipLockerSnapshot)(object)snapshot, timestamp),
            ReplayInputKind.NavRoute => EncodeNavRoute((NavRouteSnapshot)(object)snapshot, timestamp),
            ReplayInputKind.Market => EncodeMarket((MarketSnapshot)(object)snapshot, timestamp),
            _ => throw new InvalidOperationException($"{kind} is not a companion-file input."),
        };

    public static string SerializeEntry(CompanionTimelineEntry entry)
    {
        var buffer = new ArrayBufferWriter<byte>(entry.RawJson.Length + 96);
        WriteEntry(buffer, entry);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static byte[] SerializeEntryUtf8Line(CompanionTimelineEntry entry)
    {
        var buffer = new ArrayBufferWriter<byte>(entry.RawJson.Length + 97);
        WriteEntry(buffer, entry);
        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteEntry(ArrayBufferWriter<byte> buffer, CompanionTimelineEntry entry)
    {
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString(
            TimestampProperty,
            entry.Timestamp.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture)
        );
        writer.WriteString("kind", FormatKind(entry.Kind));
        writer.WritePropertyName("payload");
        writer.WriteRawValue(entry.RawJson, skipInputValidation: true);
        writer.WriteEndObject();
    }

    private static string FormatKind(ReplayInputKind kind) =>
        kind switch
        {
            ReplayInputKind.Status => "status",
            ReplayInputKind.Cargo => "cargo",
            ReplayInputKind.ShipLocker => "shipLocker",
            ReplayInputKind.NavRoute => "navRoute",
            ReplayInputKind.Market => "market",
            _ => throw new InvalidOperationException($"{kind} is not a companion-file input."),
        };

    public static CompanionTimelineEntry DeserializeEntry(string line)
    {
        using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 64 });
        JsonElement root = document.RootElement;
        DateTimeOffset timestamp = root.GetProperty(TimestampProperty).Deserialize<DateTimeOffset>(Json);
        ReplayInputKind kind = root.GetProperty("kind").Deserialize<ReplayInputKind>(Json);
        if (kind == ReplayInputKind.Journal)
        {
            throw new JsonException("A companion timeline cannot contain journal inputs.");
        }

        JsonElement payload = root.GetProperty("payload");
        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("A companion timeline payload must be an object.");
        }

        return new CompanionTimelineEntry(timestamp, kind, payload.GetRawText());
    }

    private static string ComputePayloadStateHash(JsonObject payloadWithoutTimestamp)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            payloadWithoutTimestamp.WriteTo(writer, Json);
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    public static CompanionTimelineEntry Redact(CompanionTimelineEntry entry)
    {
        JsonObject payload =
            JsonNode.Parse(entry.RawJson)?.AsObject()
            ?? throw new JsonException("A companion payload must be an object.");
        switch (entry.Kind)
        {
            case ReplayInputKind.Status:
                Zero(payload, "Latitude");
                Zero(payload, "Longitude");
                Replace(payload, "BodyName", "Replay Body");
                if (payload["Destination"] is JsonObject destination)
                {
                    Zero(destination, "System");
                    Zero(destination, "Body");
                    Replace(destination, "Name", "Replay Destination");
                    Replace(destination, LocalizedNameProperty, "Replay Destination");
                }
                break;
            case ReplayInputKind.NavRoute:
                if (payload["Route"] is JsonArray route)
                {
                    int index = 0;
                    foreach (JsonObject item in route.OfType<JsonObject>())
                    {
                        index++;
                        Replace(item, StarSystemProperty, $"Replay Route {index:000}");
                        item["SystemAddress"] = 9_100_000_000_000_000L + index;
                        if (item["StarPos"] is JsonArray position)
                        {
                            item["StarPos"] = new JsonArray(
                                position.Select(_ => (JsonNode?)JsonValue.Create(0d)).ToArray()
                            );
                        }
                    }
                }
                break;
            case ReplayInputKind.Market:
                Replace(payload, "StationName", "Replay Station");
                Replace(payload, StarSystemProperty, "Replay System");
                payload["MarketId"] = 9_200_000_000_000_000L;
                break;
            case ReplayInputKind.Cargo:
            case ReplayInputKind.ShipLocker:
                break;
            default:
                throw new InvalidOperationException($"{entry.Kind} is not a companion-file input.");
        }

        return entry with
        {
            RawJson = payload.ToJsonString(Json),
        };
    }

    private static void Zero(JsonObject payload, string propertyName)
    {
        if (payload.ContainsKey(propertyName))
        {
            payload[propertyName] = 0;
        }
    }

    private static void Replace(JsonObject payload, string propertyName, string replacement)
    {
        if (payload[propertyName] is not null)
        {
            payload[propertyName] = replacement;
        }
    }

    private static JsonObject EncodeCargo(CargoSnapshot snapshot, DateTimeOffset timestamp) =>
        new()
        {
            [TimestampProperty] = JsonSerializer.SerializeToNode(timestamp, Json),
            [EventProperty] = snapshot.EventName,
            ["Vessel"] = snapshot.Vessel,
            ["Inventory"] = new JsonArray(
                snapshot
                    .Inventory.Select(item =>
                        (JsonNode)
                            new JsonObject
                            {
                                ["Name"] = item.Name,
                                [LocalizedNameProperty] = item.LocalizedName,
                                ["Count"] = item.Count,
                                ["Stolen"] = item.Stolen,
                            }
                    )
                    .ToArray()
            ),
        };

    private static JsonObject EncodeShipLocker(ShipLockerSnapshot snapshot, DateTimeOffset timestamp)
    {
        var payload = new JsonObject
        {
            [TimestampProperty] = JsonSerializer.SerializeToNode(timestamp, Json),
            [EventProperty] = snapshot.EventName,
        };
        foreach (string? category in new[] { "Items", "Components", "Consumables", "Data" })
        {
            payload[category] = new JsonArray(
                snapshot
                    .Items.Where(item => string.Equals(item.Category, category, StringComparison.OrdinalIgnoreCase))
                    .Select(item =>
                        (JsonNode)
                            new JsonObject
                            {
                                ["Name"] = item.Name,
                                [LocalizedNameProperty] = item.LocalizedName,
                                ["Count"] = item.Count,
                            }
                    )
                    .ToArray()
            );
        }

        return payload;
    }

    private static JsonObject EncodeNavRoute(NavRouteSnapshot snapshot, DateTimeOffset timestamp) =>
        new()
        {
            [TimestampProperty] = JsonSerializer.SerializeToNode(timestamp, Json),
            [EventProperty] = snapshot.EventName,
            ["Route"] = new JsonArray(
                snapshot
                    .Route.Select(item =>
                        (JsonNode)
                            new JsonObject
                            {
                                [StarSystemProperty] = item.StarSystem,
                                ["SystemAddress"] = item.SystemAddress,
                                ["StarPos"] = item.Position is not { } position
                                    ? null
                                    : new JsonArray(position.X, position.Y, position.Z),
                                ["StarClass"] = item.StarClass,
                            }
                    )
                    .ToArray()
            ),
        };

    private static JsonObject EncodeMarket(MarketSnapshot snapshot, DateTimeOffset timestamp) =>
        new()
        {
            [TimestampProperty] = JsonSerializer.SerializeToNode(timestamp, Json),
            [EventProperty] = snapshot.EventName,
            ["MarketId"] = snapshot.MarketId,
            ["StationName"] = snapshot.StationName,
            ["StationType"] = snapshot.StationType,
            ["CarrierDockingAccess"] = snapshot.CarrierDockingAccess,
            [StarSystemProperty] = snapshot.StarSystem,
            ["Items"] = new JsonArray(
                snapshot
                    .Items.Select(item =>
                        (JsonNode)
                            new JsonObject
                            {
                                ["id"] = item.Id,
                                ["Name"] = item.Name,
                                [LocalizedNameProperty] = item.LocalizedName,
                                ["Category"] = item.Category,
                                ["Category_Localised"] = item.LocalizedCategory,
                                ["BuyPrice"] = item.BuyPrice,
                                ["SellPrice"] = item.SellPrice,
                                ["MeanPrice"] = item.MeanPrice,
                                ["StockBracket"] = item.StockBracket,
                                ["DemandBracket"] = item.DemandBracket,
                                ["Stock"] = item.Stock,
                                ["Demand"] = item.Demand,
                                ["Producer"] = item.Producer,
                                ["Consumer"] = item.Consumer,
                                ["Rare"] = item.Rare,
                            }
                    )
                    .ToArray()
            ),
        };

    private sealed class JournalTimestampConverter : JsonConverter<DateTimeOffset>
    {
        private const string Format = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

        public override DateTimeOffset Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        )
        {
            return DateTimeOffset.Parse(
                reader.GetString() ?? throw new JsonException("A replay timestamp is empty."),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
            );
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture));
        }
    }
}
