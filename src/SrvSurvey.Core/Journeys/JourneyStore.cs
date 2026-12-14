using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Journeys;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The store is application-scoped and its semaphore may still have in-flight waiters."
)]
public sealed partial class JourneyStore(
    string dataDirectory,
    Func<string, CancellationToken, Task<FileStream>>? acquireMutationLease = null
)
{
    private const string JsonFileExtension = ".json";
    private const string CodexNewPropertyName = "codexNew";
    private const int CurrentSchemaVersion = 1;
    private const string VisitedSystemsPropertyName = "visitedSystems";
    private const string WatermarkRecordsPropertyName = "watermarkRecords";

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly ConcurrentDictionary<string, long> LatestProcessWriteSequences = new(PathComparer);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private static long nextProcessWriteSequence;

    private readonly string dataDirectory = GetFullPath(dataDirectory);
    private readonly SemaphoreSlim saveLock = new(1, 1);
    private readonly Dictionary<string, SavedJourneySnapshot> savedSnapshots = new(PathComparer);

    internal Task<FileStream> AcquireMutationAsync(string frontierId, CancellationToken cancellationToken)
    {
        ValidateFolderName(frontierId, nameof(frontierId));
        return (acquireMutationLease ?? FileMutationLease.AcquireAsync)(
            Path.Combine(GetJourneyDirectory(frontierId), ".journey"),
            cancellationToken
        );
    }

    public async Task<JourneyCatalogResult> LoadAllAsync(
        string frontierId,
        CancellationToken cancellationToken = default
    )
    {
        ValidateFolderName(frontierId, nameof(frontierId));
        string directory = GetJourneyDirectory(frontierId);
        if (!Directory.Exists(directory))
        {
            return new JourneyCatalogResult([], []);
        }

        var journeys = new List<JourneyDocument>();
        var errors = new List<string>();
        foreach (
            string? path in Directory
                .EnumerateFiles(directory, "*" + JsonFileExtension, SearchOption.TopDirectoryOnly)
                .Order(StringComparer.Ordinal)
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            JourneyLoadResult result = await LoadPathAsync(frontierId, path, cancellationToken).ConfigureAwait(false);
            if (result.Journey is not null)
            {
                journeys.Add(result.Journey);
            }
            else if (result.Error is not null)
            {
                errors.Add(result.Error);
            }
        }

        return new JourneyCatalogResult(
            journeys
                .OrderByDescending(journey => journey.StartTime)
                .ThenBy(journey => journey.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            errors
        );
    }

    public Task<JourneyLoadResult> LoadAsync(
        string frontierId,
        string fileName,
        CancellationToken cancellationToken = default
    )
    {
        ValidateFolderName(frontierId, nameof(frontierId));
        string normalizedFileName = NormalizeFileName(fileName);
        string path = Path.Combine(GetJourneyDirectory(frontierId), normalizedFileName + JsonFileExtension);
        return LoadPathAsync(frontierId, path, cancellationToken);
    }

    public async Task<JourneyDocument> CreateAsync(
        JourneyCreationRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateFolderName(request.FrontierId, nameof(request.FrontierId));
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("The journey name cannot be blank.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.StartingJournal))
        {
            throw new ArgumentException("The starting journal file is required.", nameof(request));
        }

        string fileName = request.StartingEventTimestamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string path = Path.Combine(GetJourneyDirectory(request.FrontierId), fileName + JsonFileExtension);
        DateTimeOffset legacyStartTime = request.StartingEventTimestamp.AddMilliseconds(-10);
        var journey = new JourneyDocument(
            fileName,
            path,
            request.FrontierId,
            request.CommanderName,
            request.Name.Trim(),
            request.Description ?? string.Empty,
            Path.GetFileName(request.StartingJournal),
            legacyStartTime,
            null,
            legacyStartTime,
            []
        );

        await saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using FileStream lease = await AcquireMutationAsync(request.FrontierId, cancellationToken)
                .ConfigureAwait(false);
            JourneyLoadResult existing = await LoadPathAsync(request.FrontierId, path, cancellationToken)
                .ConfigureAwait(false);
            if (existing.Exists)
            {
                // A starting visit can be reused without overwriting any earlier saved record.
                fileName += "_" + Guid.NewGuid().ToString("N");
                path = Path.Combine(GetJourneyDirectory(request.FrontierId), fileName + JsonFileExtension);
                journey = journey with { FileName = fileName, FilePath = path };
            }

            while (true)
            {
                try
                {
                    JsonObject root = [];
                    await WriteJourneyAsync(path, root, journey, cancellationToken, overwrite: false)
                        .ConfigureAwait(false);
                    RecordSavedSnapshot(path, root);
                    break;
                }
                catch (IOException) when (File.Exists(path))
                {
                    fileName =
                        request.StartingEventTimestamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
                        + "_"
                        + Guid.NewGuid().ToString("N");
                    path = Path.Combine(GetJourneyDirectory(request.FrontierId), fileName + JsonFileExtension);
                    journey = journey with { FileName = fileName, FilePath = path };
                }
            }
        }
        finally
        {
            saveLock.Release();
        }

        return journey;
    }

    public async Task<JourneyDocument> SaveAsync(JourneyDocument journey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journey);
        ValidateFolderName(journey.FrontierId, nameof(journey));
        string fileName = NormalizeFileName(journey.FileName);
        string path = Path.Combine(GetJourneyDirectory(journey.FrontierId), fileName + JsonFileExtension);
        await saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using FileStream lease = await AcquireMutationAsync(journey.FrontierId, cancellationToken)
                .ConfigureAwait(false);
            JsonObject root;
            JsonObjectReadResult readResult = await ReadObjectAsync(path, cancellationToken).ConfigureAwait(false);
            if (readResult.Exists && readResult.Root is null)
            {
                throw new InvalidDataException("The journey file was not overwritten: " + readResult.Error);
            }
            root = readResult.Root ?? [];

            JourneyDocument saved = journey with
            {
                IsArchived =
                    root["archived"] is JsonValue archived && archived.TryGetValue<bool>(out bool value)
                        ? value
                        : journey.IsArchived,
                RequiresMetadataUpgrade = false,
            };
            InvalidateSavedSnapshot(path);
            await WriteJourneyAsync(path, root, saved, cancellationToken).ConfigureAwait(false);
            RecordSavedSnapshot(path, root);
            return saved;
        }
        finally
        {
            saveLock.Release();
        }
    }

    internal async Task<JourneyDocument> UpdateAsync(
        string frontierId,
        string fileName,
        Func<JourneyDocument, JourneyDocument> update,
        CancellationToken cancellationToken,
        CancellationToken? leaseCancellationToken = null
    )
    {
        ValidateFolderName(frontierId, nameof(frontierId));
        string normalized = NormalizeFileName(fileName);
        string path = Path.Combine(GetJourneyDirectory(frontierId), normalized + JsonFileExtension);
        CancellationToken acquisition = leaseCancellationToken ?? cancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        await saveLock.WaitAsync(acquisition).ConfigureAwait(false);
        try
        {
            await using FileStream lease = await AcquireMutationAsync(frontierId, acquisition).ConfigureAwait(false);
            JsonObjectReadResult read = await ReadObjectAsync(path, cancellationToken).ConfigureAwait(false);
            JsonObject root =
                read.Root
                ?? throw new InvalidDataException(read.Error ?? "The Journey could not be loaded for editing.");
            JourneyDocument latest = ParseJourney(frontierId, path, root);
            JourneyDocument saved = update(latest);
            if (saved.FrontierId != latest.FrontierId || saved.FileName != latest.FileName)
            {
                throw new InvalidOperationException("A Journey update cannot change its owner or file identity.");
            }
            if (!ReferenceEquals(saved, latest))
            {
                InvalidateSavedSnapshot(path);
                await WriteJourneyAsync(path, root, saved, cancellationToken).ConfigureAwait(false);
                saved = saved with { RequiresMetadataUpgrade = false };
            }
            RecordSavedSnapshot(path, root);
            return saved;
        }
        finally
        {
            saveLock.Release();
        }
    }

    internal async Task<(JourneyDocument Saved, bool UsedFastPath, object? Revision)> SaveLiveFastAsync(
        JourneyDocument candidate,
        object? expectedRevision,
        Func<JourneyDocument, JourneyDocument> fallbackMerge,
        CancellationToken cancellationToken
    )
    {
        ValidateFolderName(candidate.FrontierId, nameof(candidate));
        string normalized = NormalizeFileName(candidate.FileName);
        string path = Path.Combine(GetJourneyDirectory(candidate.FrontierId), normalized + JsonFileExtension);
        string fullPath = Path.GetFullPath(path);
        cancellationToken.ThrowIfCancellationRequested();
        await saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using FileStream lease = await AcquireMutationAsync(candidate.FrontierId, cancellationToken)
                .ConfigureAwait(false);
            if (
                savedSnapshots.TryGetValue(fullPath, out SavedJourneySnapshot? cached)
                // A different operation on this store may have refreshed the cache under the live processor.
                && ReferenceEquals(cached.Revision, expectedRevision)
                && GetCurrentProcessWriteSequence(fullPath) == cached.WriteSequence
                && CaptureFileStamp(fullPath) is { } currentStamp
                && currentStamp == cached.Stamp
            )
            {
                savedSnapshots.Remove(fullPath);
                JourneyDocument normalizedCandidate = candidate with { RequiresMetadataUpgrade = false };
                await WriteJourneyAsync(path, cached.Root, normalizedCandidate, cancellationToken)
                    .ConfigureAwait(false);
                return (normalizedCandidate, true, RecordSavedSnapshot(fullPath, cached.Root));
            }

            JsonObjectReadResult read = await ReadObjectAsync(path, cancellationToken).ConfigureAwait(false);
            JsonObject root =
                read.Root
                ?? throw new InvalidDataException(read.Error ?? "The Journey could not be loaded for editing.");
            JourneyDocument latest = ParseJourney(candidate.FrontierId, path, root);
            JourneyDocument saved = fallbackMerge(latest);
            if (saved.FrontierId != latest.FrontierId || saved.FileName != latest.FileName)
            {
                throw new InvalidOperationException("A Journey update cannot change its owner or file identity.");
            }
            if (!ReferenceEquals(saved, latest))
            {
                savedSnapshots.Remove(fullPath);
                await WriteJourneyAsync(path, root, saved, cancellationToken).ConfigureAwait(false);
                saved = saved with { RequiresMetadataUpgrade = false };
            }
            return (saved, false, RecordSavedSnapshot(fullPath, root));
        }
        finally
        {
            saveLock.Release();
        }
    }

    public async Task<bool> IncrementNoteCountAsync(
        string frontierId,
        string journeyFileName,
        long systemAddress,
        CancellationToken cancellationToken = default
    )
    {
        bool found = false;
        await UpdateAsync(
                frontierId,
                journeyFileName,
                journey =>
                {
                    JourneySystemVisit[] visits = journey.VisitedSystems.ToArray();
                    int index = Array.FindLastIndex(visits, visit => visit.StarSystem.SystemAddress == systemAddress);
                    if (index < 0)
                    {
                        return journey;
                    }
                    found = true;
                    JourneySystemVisit visit = visits[index];
                    visits[index] = visit with
                    {
                        Counts = visit.Counts with { Notes = checked(visit.Counts.Notes + 1) },
                    };
                    return journey with { VisitedSystems = visits };
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        return found;
    }

    private static async Task<JourneyLoadResult> LoadPathAsync(
        string frontierId,
        string path,
        CancellationToken cancellationToken
    )
    {
        JsonObjectReadResult readResult = await ReadObjectAsync(path, cancellationToken).ConfigureAwait(false);
        if (readResult.Root is null)
        {
            return new JourneyLoadResult(path, readResult.Exists, null, readResult.Error);
        }

        try
        {
            return new JourneyLoadResult(path, true, ParseJourney(frontierId, path, readResult.Root), null);
        }
        catch (InvalidDataException exception)
        {
            return new JourneyLoadResult(path, true, null, exception.Message);
        }
    }

    private static JourneyDocument ParseJourney(string frontierId, string path, JsonObject root)
    {
        int schemaVersion = GetSchemaVersion(root, path);
        string owner = GetString(root, "fid") ?? frontierId;
        if (!string.Equals(owner, frontierId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"The journey {path} belongs to another commander.");
        }
        string fileName = Path.GetFileNameWithoutExtension(path);
        DateTimeOffset startTime =
            GetDateTimeOffset(root, "startTime")
            ?? throw new InvalidDataException($"The journey {path} has no valid startTime.");
        var visits = new List<JourneySystemVisit>();
        if (root[VisitedSystemsPropertyName] is not null and not JsonArray)
        {
            throw new InvalidDataException($"The journey {path} has invalid visitedSystems.");
        }
        if (root[VisitedSystemsPropertyName] is JsonArray visitedSystems)
        {
            for (int index = 0; index < visitedSystems.Count; index++)
            {
                if (visitedSystems[index] is not JsonObject visit)
                {
                    throw new InvalidDataException($"The journey {path} has an invalid visitedSystems[{index}].");
                }

                visits.Add(ParseVisit(path, index, visit));
            }
        }

        DateTimeOffset watermark = GetDateTimeOffset(root, "watermark") ?? startTime;
        RecordedProgress? progress = ReadRecordedProgress(root, watermark);
        string? rawStartingJournal = GetString(root, "startingJournal");
        string startingJournal = PortableFileName(rawStartingJournal ?? string.Empty);
        return new JourneyDocument(
            fileName,
            path,
            owner,
            GetString(root, "commander") ?? string.Empty,
            GetString(root, "name") ?? fileName,
            GetString(root, "description") ?? string.Empty,
            startingJournal,
            startTime,
            GetDateTimeOffset(root, "endTime"),
            watermark,
            visits
        )
        {
            ObservationHistory = ReadObservationHistory(root, path),
            WatermarkRecords = ReadWatermarkRecords(root, watermark),
            WatermarkRecordsComplete = ReadBoundaryCompleteness(root, watermark),
            RecordTrackingStart = progress?.From,
            RecordTrackingStartComplete = progress?.Complete ?? false,
            RecordedJournalRecords = progress?.Records,
            IsArchived = root["archived"] is JsonValue archived && archived.TryGetValue<bool>(out bool value) && value,
            RequiresMetadataUpgrade = schemaVersion != CurrentSchemaVersion || rawStartingJournal != startingJournal,
        };
    }

    private static HashSet<string>? ReadWatermarkRecords(JsonObject root, DateTimeOffset watermark) =>
        root[WatermarkRecordsPropertyName] is JsonObject boundary
        && GetDateTimeOffset(boundary, "timestamp") == watermark
            ? ReadStringSet(boundary, "records")
            : null;

    private static JourneySystemVisit ParseVisit(string path, int index, JsonObject root)
    {
        JourneySystemReference starSystem =
            ParseStarReference(root["starRef"])
            ?? throw new InvalidDataException($"The journey {path} has an invalid visitedSystems[{index}].starRef.");
        DateTimeOffset arrived =
            GetDateTimeOffset(root, "arrived")
            ?? throw new InvalidDataException($"The journey {path} has an invalid visitedSystems[{index}].arrived.");
        return new JourneySystemVisit(
            starSystem,
            arrived,
            GetDateTimeOffset(root, "departed"),
            ParseCounts(root["count"] as JsonObject),
            ReadStringIntDictionary(root, "landedOn"),
            ReadInt64Set(root, "codexScanned"),
            ReadInt32Set(root, "bodiesScanned"),
            ReadStringSet(root, CodexNewPropertyName),
            ReadStringIntDictionary(root, "subCats"),
            ReadStringIntDictionary(root, "saaSignals"),
            ReadStringIntDictionary(root, "fssSignals")
        )
        {
            BodyCountObservedAt = GetDateTimeOffset(root, "bodyCountObservedAt"),
            BodyCountIsFinal =
                root["bodyCountIsFinal"] is JsonValue flag && flag.TryGetValue<bool>(out bool final) && final,
        };
    }

    private static JourneySystemReference? ParseStarReference(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out string? compact))
        {
            string[] parts = compact.Split('|');
            if (
                parts.Length != 5
                || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long address)
                || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || !double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double z)
                || string.IsNullOrWhiteSpace(parts[0])
            )
            {
                return null;
            }

            return TryCreateStarReference(parts[0], address, x, y, z);
        }

        if (node is not JsonObject legacy)
        {
            return null;
        }

        string? name = GetString(legacy, "name");
        long? systemAddress = GetInt64(legacy, "id64");
        double? legacyX = GetDouble(legacy, "x");
        double? legacyY = GetDouble(legacy, "y");
        double? legacyZ = GetDouble(legacy, "z");
        return
            string.IsNullOrWhiteSpace(name)
            || systemAddress is null
            || legacyX is null
            || legacyY is null
            || legacyZ is null
            ? null
            : TryCreateStarReference(name, systemAddress.Value, legacyX.Value, legacyY.Value, legacyZ.Value);
    }

    private static JourneySystemReference? TryCreateStarReference(
        string name,
        long systemAddress,
        double x,
        double y,
        double z
    )
    {
        try
        {
            return new JourneySystemReference(name, systemAddress, new GalacticCoordinate(x, y, z));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static JourneyCounts ParseCounts(JsonObject? root)
    {
        if (root is null)
        {
            return JourneyCounts.Empty;
        }

        return new JourneyCounts(
            GetInt32(root, "bodyScans") ?? 0,
            GetInt32(root, "dss") ?? 0,
            GetInt32(root, CodexNewPropertyName) ?? 0,
            GetInt32(root, "organic") ?? 0,
            GetInt32(root, "touchdown") ?? 0,
            GetInt32(root, "bodyCount") ?? 0,
            GetInt32(root, "screenshots") ?? 0,
            GetInt32(root, "notes") ?? 0,
            GetInt64(root, "rewardBio") ?? 0,
            GetInt64(root, "rewardExp") ?? 0,
            GetInt32(root, "stars") ?? 0
        );
    }

    private static async Task WriteJourneyAsync(
        string path,
        JsonObject root,
        JourneyDocument journey,
        CancellationToken cancellationToken,
        bool overwrite = true
    )
    {
        if (GetSchemaVersion(root, path) == 0 && root.Count > 0)
        {
            await BackUpLegacyJourneyAsync(path, cancellationToken).ConfigureAwait(false);
        }
        root["schemaVersion"] = CurrentSchemaVersion;
        root["fid"] = journey.FrontierId;
        root["commander"] = journey.CommanderName;
        root["name"] = journey.Name;
        root["description"] = journey.Description;
        root["archived"] = journey.IsArchived;
        root["startingJournal"] = PortableFileName(journey.StartingJournal);
        root["startTime"] = journey.StartTime;
        if (journey.EndTime is { } endTime)
        {
            root["endTime"] = endTime;
        }
        else
        {
            root.Remove("endTime");
        }

        root["watermark"] = journey.Watermark;
        if (journey.WatermarkRecords is { } records)
        {
            root[WatermarkRecordsPropertyName] = new JsonObject
            {
                ["timestamp"] = journey.Watermark,
                ["complete"] = journey.WatermarkRecordsComplete ?? true,
                ["records"] = new JsonArray(records.Select(record => (JsonNode?)JsonValue.Create(record)).ToArray()),
            };
        }
        else
        {
            root.Remove(WatermarkRecordsPropertyName);
        }
        WriteRecordedProgress(root, journey);
        WriteObservationHistory(root, journey);
        root[VisitedSystemsPropertyName] = MergeVisits(
            root[VisitedSystemsPropertyName] as JsonArray,
            journey.VisitedSystems
        );
        await WriteObjectAsync(path, root, cancellationToken, overwrite).ConfigureAwait(false);
    }

    private static JsonArray MergeVisits(JsonArray? existing, IReadOnlyList<JourneySystemVisit> visits)
    {
        ExistingVisit[] existingRows =
            existing
                ?.Select(
                    (node, index) =>
                        new ExistingVisit(
                            index,
                            node as JsonObject,
                            node is JsonObject row ? GetVisitIdentity(row) : null
                        )
                )
                .ToArray()
            ?? [];
        var used = new HashSet<int>();
        var result = new JsonArray();
        foreach (JourneySystemVisit visit in visits)
        {
            string identity = GetVisitIdentity(visit);
            ExistingVisit? match = existingRows.FirstOrDefault(candidate =>
                !used.Contains(candidate.Index) && string.Equals(candidate.Identity, identity, StringComparison.Ordinal)
            );
            JsonObject row;
            if (match?.Root is not null)
            {
                used.Add(match.Index);
                row = match.Root.DeepClone().AsObject();
            }
            else
            {
                row = [];
            }

            WriteVisit(row, visit);
            result.Add(row);
        }

        return result;
    }

    private static void WriteVisit(JsonObject root, JourneySystemVisit visit)
    {
        JourneySystemReference star = visit.StarSystem;
        root["starRef"] = string.Join(
            '|',
            star.Name,
            star.SystemAddress.ToString(CultureInfo.InvariantCulture),
            star.Position.X.ToString(CultureInfo.InvariantCulture),
            star.Position.Y.ToString(CultureInfo.InvariantCulture),
            star.Position.Z.ToString(CultureInfo.InvariantCulture)
        );
        root["arrived"] = visit.Arrived;
        if (visit.BodyCountObservedAt is { } observed)
        {
            root["bodyCountObservedAt"] = observed;
            root["bodyCountIsFinal"] = visit.BodyCountIsFinal;
        }
        else
        {
            root.Remove("bodyCountObservedAt");
            root.Remove("bodyCountIsFinal");
        }
        if (visit.Departed is { } departed)
        {
            root["departed"] = departed;
        }
        else
        {
            root.Remove("departed");
        }

        JsonObject counts = root["count"] is JsonObject existingCounts ? existingCounts : [];
        WriteCounts(counts, visit.Counts);
        root["count"] = counts;
        WriteDictionary(root, "landedOn", visit.LandedOn);
        WriteSet(root, "codexScanned", visit.CodexScanned);
        WriteSet(root, "bodiesScanned", visit.BodiesScanned);
        WriteSet(root, CodexNewPropertyName, visit.CodexNew);
        WriteDictionary(root, "subCats", visit.SubCategories);
        WriteDictionary(root, "saaSignals", visit.SurfaceSignals);
        WriteDictionary(root, "fssSignals", visit.FssSignals);
    }

    private static void WriteCounts(JsonObject root, JourneyCounts counts)
    {
        root["bodyScans"] = counts.BodyScans;
        root["dss"] = counts.DetailedSurfaceScans;
        root[CodexNewPropertyName] = counts.NewCodexEntries;
        root["organic"] = counts.Organisms;
        root["touchdown"] = counts.Touchdowns;
        root["bodyCount"] = counts.BodyCount;
        root["screenshots"] = counts.Screenshots;
        root["notes"] = counts.Notes;
        root["rewardBio"] = counts.ExobiologyRewards;
        root["rewardExp"] = counts.ExplorationRewards;
        root["stars"] = counts.Stars;
    }

    private static void WriteDictionary(JsonObject root, string propertyName, IReadOnlyDictionary<string, int>? values)
    {
        if (values is null)
        {
            root.Remove(propertyName);
            return;
        }

        var result = new JsonObject();
        foreach ((string? key, int value) in values.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            result[key] = value;
        }

        root[propertyName] = result;
    }

    private static void WriteSet<T>(JsonObject root, string propertyName, IReadOnlySet<T>? values)
    {
        if (values is null)
        {
            root.Remove(propertyName);
            return;
        }

        var array = new JsonArray();
        foreach (T? value in values.Order())
        {
            array.Add(JsonValue.Create(value));
        }

        root[propertyName] = array;
    }

    private static string GetVisitIdentity(JourneySystemVisit visit)
    {
        return $"{visit.StarSystem.SystemAddress}|{visit.Arrived:O}";
    }

    private static string? GetVisitIdentity(JsonObject visit)
    {
        JourneySystemReference? star = ParseStarReference(visit["starRef"]);
        DateTimeOffset? arrived = GetDateTimeOffset(visit, "arrived");
        return star is null || arrived is null ? null : $"{star.SystemAddress}|{arrived.Value:O}";
    }

    private string GetJourneyDirectory(string frontierId)
    {
        return Path.Combine(dataDirectory, "journey", frontierId);
    }

    private static string NormalizeFileName(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ValidateFolderName(fileName, nameof(fileName));
        string normalized = fileName.EndsWith(JsonFileExtension, StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(fileName)
            : fileName;
        ValidateFolderName(normalized, nameof(fileName));
        return normalized;
    }

    private static void ValidateFolderName(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("The folder name cannot be empty.", parameterName);
        }

        if (
            value is "." or ".."
            || !string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal)
            || value.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0
        )
        {
            throw new ArgumentException("The value must be a file or folder name, not a path.", parameterName);
        }
    }

    private static string GetFullPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.GetFullPath(path);
    }

    private static string? GetString(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonValue value && value.TryGetValue<string>(out string? result) ? result : null;
    }

    private static int? GetInt32(JsonObject root, string propertyName)
    {
        long? value = GetInt64(root, propertyName);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
    }

    private static long? GetInt64(JsonObject root, string propertyName)
    {
        if (root[propertyName] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<long>(out long result))
        {
            return result;
        }

        return value.TryGetValue<double>(out double number) && number is >= long.MinValue and <= long.MaxValue
            ? Convert.ToInt64(number)
            : null;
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

    private static DateTimeOffset? GetDateTimeOffset(JsonObject root, string propertyName)
    {
        if (root[propertyName] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<DateTimeOffset>(out DateTimeOffset result))
        {
            return result;
        }

        return
            value.TryGetValue<string>(out string? text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out result)
            ? result
            : null;
    }

    private static Dictionary<string, int>? ReadStringIntDictionary(JsonObject root, string propertyName)
    {
        if (root[propertyName] is not JsonObject dictionary)
        {
            return null;
        }

        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string? key, JsonNode? node) in dictionary)
        {
            if (node is JsonValue value && value.TryGetValue<int>(out int number))
            {
                result[key] = number;
            }
        }

        return result;
    }

    private static HashSet<long>? ReadInt64Set(JsonObject root, string propertyName)
    {
        if (root[propertyName] is not JsonArray array)
        {
            return null;
        }

        return array
            .OfType<JsonValue>()
            .Select(value => value.TryGetValue<long>(out long number) ? number : (long?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToHashSet();
    }

    private static HashSet<int>? ReadInt32Set(JsonObject root, string propertyName)
    {
        if (root[propertyName] is not JsonArray array)
        {
            return null;
        }

        return array
            .OfType<JsonValue>()
            .Select(value => value.TryGetValue<int>(out int number) ? number : (int?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToHashSet();
    }

    private static HashSet<string>? ReadStringSet(JsonObject root, string propertyName)
    {
        if (root[propertyName] is not JsonArray array)
        {
            return null;
        }

        return array
            .OfType<JsonValue>()
            .Select(value => value.TryGetValue<string>(out string? text) ? text : null)
            .Where(text => text is not null)
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<JsonObjectReadResult> ReadObjectAsync(string path, CancellationToken cancellationToken)
    {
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
            JsonNode? node = await JsonNode
                .ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return node is JsonObject root
                ? new JsonObjectReadResult(root, null)
                : new JsonObjectReadResult(null, $"{path} does not contain a JSON object.");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new JsonObjectReadResult(null, null, Exists: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new JsonObjectReadResult(null, $"Could not read {path}: {exception.Message}");
        }
    }

    private static async Task WriteObjectAsync(
        string path,
        JsonObject root,
        CancellationToken cancellationToken,
        bool overwrite = true
    )
    {
        string directory =
            Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException($"The journey path has no parent directory: {path}");
        Directory.CreateDirectory(directory);
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (
                var stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    16 * 1024,
                    FileOptions.Asynchronous
                )
            )
            {
                await JsonSerializer
                    .SerializeAsync(stream, root, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, path, overwrite);
            RecordProcessWrite(path);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static JourneyFileStamp? CaptureFileStamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new JourneyFileStamp(info.Length, info.LastWriteTimeUtc.Ticks) : null;
    }

    private static long GetCurrentProcessWriteSequence(string path) =>
        LatestProcessWriteSequences.GetValueOrDefault(Path.GetFullPath(path));

    private static void RecordProcessWrite(string path) =>
        LatestProcessWriteSequences[Path.GetFullPath(path)] = Interlocked.Increment(ref nextProcessWriteSequence);

    private object? RecordSavedSnapshot(string path, JsonObject root)
    {
        string fullPath = Path.GetFullPath(path);
        if (CaptureFileStamp(fullPath) is { } stamp)
        {
            var snapshot = new SavedJourneySnapshot(stamp, GetCurrentProcessWriteSequence(fullPath), root);
            savedSnapshots[fullPath] = snapshot;
            return snapshot.Revision;
        }
        return null;
    }

    private void InvalidateSavedSnapshot(string path) => savedSnapshots.Remove(Path.GetFullPath(path));

    private readonly record struct JourneyFileStamp(long Length, long LastWriteTimeUtcTicks);

    private sealed record SavedJourneySnapshot(JourneyFileStamp Stamp, long WriteSequence, JsonObject Root)
    {
        public object Revision { get; } = new();
    }

    private sealed record ExistingVisit(int Index, JsonObject? Root, string? Identity);

    private sealed record JsonObjectReadResult(JsonObject? Root, string? Error, bool Exists = true);
}
