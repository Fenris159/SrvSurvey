using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Core.Search;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The store is application-scoped and its semaphore may still have in-flight waiters."
)]
public sealed class SavedBoxelSearchStore : IBoxelSearchLibraryStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly string rootDirectory;
    private readonly SemaphoreSlim writeLock = new(1, 1);

    public SavedBoxelSearchStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        rootDirectory = Path.Combine(Path.GetFullPath(dataDirectory), "savedBoxelSearches");
    }

    public async Task<IReadOnlyList<SavedBoxelSearchCatalogEntry>> ListAsync(
        string frontierId,
        CancellationToken cancellationToken = default
    )
    {
        string directory = GetCommanderDirectory(frontierId);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var entries = new List<SavedBoxelSearchCatalogEntry>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                SavedBoxelSearchDocument document = await LoadFromPathAsync(frontierId, path, cancellationToken)
                    .ConfigureAwait(false);
                entries.Add(ToCatalogEntry(document));
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                // One damaged library entry must not make every saved search unavailable.
            }
        }

        return entries;
    }

    public async Task<SavedBoxelSearchDocument> CreateAsync(
        string frontierId,
        string name,
        string? notes,
        BoxelSearchSnapshot search,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(search);
        string normalizedName = NormalizeName(name);
        string directory = GetCommanderDirectory(frontierId);
        string fileName = $"{CreateFileStem(normalizedName)}-{Guid.NewGuid():N}.json";
        string path = Path.Combine(directory, fileName);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        BoxelSearchSnapshot linkedSearch = search with { SavedSearchFileName = fileName };
        var document = new SavedBoxelSearchDocument(
            frontierId,
            normalizedName,
            NormalizeNotes(notes),
            IsFavorite: false,
            now,
            now,
            linkedSearch,
            fileName,
            path
        );

        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(directory);
            await WriteAsync(document, cancellationToken).ConfigureAwait(false);
            return document;
        }
        finally
        {
            writeLock.Release();
        }
    }

    public Task<bool> ExistsAsync(string frontierId, string fileName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(GetPath(frontierId, fileName)));
    }

    public Task<SavedBoxelSearchDocument> LoadAsync(
        string frontierId,
        string fileName,
        CancellationToken cancellationToken = default
    )
    {
        return LoadFromPathAsync(frontierId, GetPath(frontierId, fileName), cancellationToken);
    }

    public async Task<SavedBoxelSearchDocument> SaveProgressAsync(
        string frontierId,
        string fileName,
        BoxelSearchSnapshot search,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(search);
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SavedBoxelSearchDocument document = await LoadFromPathAsync(
                    frontierId,
                    GetPath(frontierId, fileName),
                    cancellationToken
                )
                .ConfigureAwait(false);
            SavedBoxelSearchDocument updated = document with
            {
                UpdatedAt = DateTimeOffset.UtcNow,
                Search = search with { SavedSearchFileName = document.FileName },
            };
            await WriteAsync(updated, cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            writeLock.Release();
        }
    }

    public Task<SavedBoxelSearchDocument> RenameAsync(
        string frontierId,
        string fileName,
        string name,
        CancellationToken cancellationToken = default
    )
    {
        return UpdateMetadataAsync(
            frontierId,
            fileName,
            document => document with { Name = NormalizeName(name) },
            cancellationToken
        );
    }

    public Task<SavedBoxelSearchDocument> SaveNotesAsync(
        string frontierId,
        string fileName,
        string? notes,
        CancellationToken cancellationToken = default
    )
    {
        return UpdateMetadataAsync(
            frontierId,
            fileName,
            document => document with { Notes = NormalizeNotes(notes) },
            cancellationToken
        );
    }

    public Task<SavedBoxelSearchDocument> SetFavoriteAsync(
        string frontierId,
        string fileName,
        bool isFavorite,
        CancellationToken cancellationToken = default
    )
    {
        return UpdateMetadataAsync(
            frontierId,
            fileName,
            document => document with { IsFavorite = isFavorite },
            cancellationToken
        );
    }

    public async Task<string> DeleteAsync(
        string frontierId,
        string fileName,
        CancellationToken cancellationToken = default
    )
    {
        string path = GetPath(frontierId, fileName);
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("The saved boxel search no longer exists.", path);
            }

            string trashDirectory = Path.Combine(GetCommanderDirectory(frontierId), ".trash");
            Directory.CreateDirectory(trashDirectory);
            string trashPath = Path.Combine(
                trashDirectory,
                $"{Path.GetFileNameWithoutExtension(fileName)}-" + $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}.json"
            );
            File.Move(path, trashPath);
            return trashPath;
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task<SavedBoxelSearchDocument> UpdateMetadataAsync(
        string frontierId,
        string fileName,
        Func<SavedBoxelSearchDocument, SavedBoxelSearchDocument> update,
        CancellationToken cancellationToken
    )
    {
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SavedBoxelSearchDocument document = await LoadFromPathAsync(
                    frontierId,
                    GetPath(frontierId, fileName),
                    cancellationToken
                )
                .ConfigureAwait(false);
            SavedBoxelSearchDocument updated = update(document) with { UpdatedAt = DateTimeOffset.UtcNow };
            await WriteAsync(updated, cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            writeLock.Release();
        }
    }

    private static async Task<SavedBoxelSearchDocument> LoadFromPathAsync(
        string frontierId,
        string path,
        CancellationToken cancellationToken
    )
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The saved boxel search no longer exists.", path);
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
        JsonObject root =
            await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false) as JsonObject
            ?? throw new InvalidDataException("The saved boxel search did not contain a JSON object.");
        string? storedFrontierId = GetString(root, "frontierId");
        if (!string.Equals(storedFrontierId, frontierId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The saved boxel search belongs to a different commander profile.");
        }

        string? name = GetString(root, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidDataException("The saved boxel search does not have a name.");
        }

        JsonObject searchNode =
            root["search"] as JsonObject
            ?? throw new InvalidDataException("The saved boxel search does not contain progress data.");
        string fileName = Path.GetFileName(path);
        DateTimeOffset createdAt =
            GetDateTimeOffset(root, "createdAt") ?? new DateTimeOffset(File.GetCreationTimeUtc(path), TimeSpan.Zero);
        DateTimeOffset updatedAt =
            GetDateTimeOffset(root, "updatedAt") ?? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        return new SavedBoxelSearchDocument(
            frontierId,
            name.Trim(),
            NormalizeNotes(GetString(root, "notes")),
            GetBoolean(root, "favorite") ?? false,
            createdAt,
            updatedAt,
            ReadSnapshot(searchNode, fileName),
            fileName,
            path
        );
    }

    private static SavedBoxelSearchCatalogEntry ToCatalogEntry(SavedBoxelSearchDocument document)
    {
        (int Completed, int Total) progress = CalculateProgress(document.Search);
        var prefixes = new List<string>();
        if (!string.IsNullOrWhiteSpace(document.Search.TopBoxel?.Prefix))
        {
            prefixes.Add(document.Search.TopBoxel.Prefix);
        }

        prefixes.AddRange(document.Search.ProgressByPrefix.Keys);
        return new SavedBoxelSearchCatalogEntry(
            document.Name,
            document.Notes,
            document.IsFavorite,
            document.CreatedAt,
            document.UpdatedAt,
            progress.Completed,
            progress.Total,
            HasUncountedBoxels(document.Search),
            document.FileName,
            document.FilePath,
            document.Search.TopBoxel?.Prefix,
            document.Search.LowMassCode,
            prefixes.Where(prefix => !string.IsNullOrWhiteSpace(prefix)).Distinct(StringComparer.Ordinal).ToArray()
        );
    }

    private static bool HasUncountedBoxels(BoxelSearchSnapshot search)
    {
        // Sector searches record boxels only as they are opened, so missing entries are uncounted too.
        if (
            search.TopBoxel is { MassCode: BoxelAddress.MaximumMassCode } top
            && search.ProgressByPrefix.Count < BoxelAddress.GetTotalChildCount(top.MassCode - search.LowMassCode)
        )
        {
            return true;
        }

        // A prediction knows whether its count is final, even when that count is zero.
        Dictionary<string, BoxelTargetSnapshot> predictions = GetPredictions(search);
        return search.ProgressByPrefix.Any(entry =>
            entry.Value >= 0
            && (
                predictions.TryGetValue(entry.Key, out BoxelTargetSnapshot? targets)
                    ? targets.Complete == false
                    : entry.Value == 0
            )
        );
    }

    private static Dictionary<string, BoxelTargetSnapshot> GetPredictions(BoxelSearchSnapshot search)
    {
        var predictions = new Dictionary<string, BoxelTargetSnapshot>(StringComparer.Ordinal);
        foreach (BoxelTargetSnapshot targets in search.Targets.Where(targets => targets.Complete.HasValue))
        {
            predictions[targets.Prefix] = targets;
        }
        return predictions;
    }

    public static (int Completed, int Total) CalculateProgress(BoxelSearchSnapshot search)
    {
        ArgumentNullException.ThrowIfNull(search);
        IReadOnlyDictionary<string, int> expectedCounts = search.ProgressByPrefix;
        int total = expectedCounts.Values.Where(count => count > 0).Sum();
        if (total == 0)
        {
            total = Math.Max(0, search.CurrentCount);
            if (expectedCounts.Count == 0 && search.Current is { } current)
            {
                // A save without any counts for its boxels still knows the size of the current one.
                expectedCounts = new Dictionary<string, int>(StringComparer.Ordinal) { [current.Prefix] = total };
            }
        }

        var completedPrefixes = search.CompletedPrefixes.ToHashSet(StringComparer.Ordinal);
        int completed = completedPrefixes.Sum(prefix => Math.Max(0, expectedCounts.GetValueOrDefault(prefix)));
        Dictionary<string, BoxelTargetSnapshot> predictions = GetPredictions(search);
        completed += search
            .GetHandledSystems()
            .Count(system =>
                !completedPrefixes.Contains(system.Boxel.Prefix)
                && system.CountsToward(
                    predictions.GetValueOrDefault(system.Boxel.Prefix),
                    expectedCounts.GetValueOrDefault(system.Boxel.Prefix)
                )
            );
        return (Math.Min(completed, total), total);
    }

    private static BoxelSearchSnapshot ReadSnapshot(JsonObject node, string fileName)
    {
        _ = BoxelAddress.TryParse(GetString(node, "topBoxel"), out BoxelAddress? topBoxel);
        _ = BoxelAddress.TryParse(GetString(node, "currentBoxel"), out BoxelAddress? current);
        if (topBoxel is not null && (current is null || !topBoxel.Contains(current)))
        {
            current = topBoxel;
        }

        var search = new BoxelSearchSnapshot
        {
            Active = GetBoolean(node, "active") ?? false,
            TopBoxel = topBoxel,
            StartedOn = GetDateTimeOffset(node, "startedOn") ?? DateTimeOffset.MinValue,
            Current = current,
            CurrentCount = GetInt32(node, "currentCount") ?? 0,
            LowMassCode = BoxelAddress.ParseLowMassCode(GetString(node, "lowMassCode")),
            CompletedPrefixes = ReadStringArray(node, "completedPrefixes"),
            CompletedSystems = ReadStringArray(node, "completedSystems"),
            EmptySystems = ReadStringArray(node, "emptySystems"),
            DeferredSystems = ReadStringArray(node, "deferredSystems"),
            DeferredRanges = BoxelDeferredRangeJson.Read(node, "deferredRanges"),
            ProgressByPrefix = ReadProgress(node),
            AutoCopy = GetBoolean(node, "autoCopy") ?? false,
            SortDescending = GetBoolean(node, "sortDescending") ?? false,
            Collapsed = GetBoolean(node, "collapsed") ?? false,
            SkipAlreadyVisited = GetBoolean(node, "skipAlreadyVisited") ?? false,
            SkipKnownToSpansh = GetBoolean(node, "skipKnownToSpansh") ?? false,
            CompletionMode =
                GetBoolean(node, "completeOnFssAllBodies") == true
                    ? BoxelCompletionMode.FssAllBodies
                    : BoxelCompletionMode.EnterSystem,
            SavedSearchFileName = fileName,
        };
        return BoxelTargetJson.Read(node, search);
    }

    private static async Task WriteAsync(SavedBoxelSearchDocument document, CancellationToken cancellationToken)
    {
        var root = new JsonObject
        {
            ["version"] = 1,
            ["frontierId"] = document.FrontierId,
            ["name"] = document.Name,
            ["notes"] = document.Notes,
            ["favorite"] = document.IsFavorite,
            ["createdAt"] = document.CreatedAt,
            ["updatedAt"] = document.UpdatedAt,
            ["search"] = WriteSnapshot(document.Search),
        };
        string temporaryPath = $"{document.FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (
                var stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    16 * 1024,
                    FileOptions.Asynchronous | FileOptions.WriteThrough
                )
            )
            {
                await JsonSerializer
                    .SerializeAsync(stream, root, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, document.FilePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static JsonObject WriteSnapshot(BoxelSearchSnapshot search)
    {
        var node = new JsonObject
        {
            ["active"] = search.Active,
            ["topBoxel"] = search.TopBoxel?.ToStoredString(),
            ["startedOn"] = search.StartedOn,
            ["currentBoxel"] = search.Current?.ToStoredString(),
            ["currentCount"] = search.CurrentCount,
            ["lowMassCode"] = search.LowMassCode.ToString(),
            ["completedPrefixes"] = WriteStringArray(search.CompletedPrefixes),
            ["completedSystems"] = WriteStringArray(search.CompletedSystems),
            ["emptySystems"] = WriteStringArray(search.EmptySystems),
            ["deferredSystems"] = WriteStringArray(search.DeferredSystems),
            ["deferredRanges"] = BoxelDeferredRangeJson.Write(search.DeferredRanges),
            ["progress"] = WriteProgress(search.ProgressByPrefix),
            ["autoCopy"] = search.AutoCopy,
            ["sortDescending"] = search.SortDescending,
            ["collapsed"] = search.Collapsed,
            ["skipAlreadyVisited"] = search.SkipAlreadyVisited,
            ["skipKnownToSpansh"] = search.SkipKnownToSpansh,
            ["completeOnFssAllBodies"] = search.CompletionMode == BoxelCompletionMode.FssAllBodies,
        };
        BoxelTargetJson.Write(node, search);
        return node;
    }

    private string GetCommanderDirectory(string frontierId)
    {
        ValidateFileName(frontierId, nameof(frontierId));
        return Path.Combine(rootDirectory, frontierId);
    }

    private string GetPath(string frontierId, string fileName)
    {
        ValidateFileName(fileName, nameof(fileName));
        if (!string.Equals(Path.GetExtension(fileName), ".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The saved boxel search file must be JSON.", nameof(fileName));
        }

        return Path.Combine(GetCommanderDirectory(frontierId), fileName);
    }

    private static void ValidateFileName(string value, string parameterName)
    {
        if (value is null)
        {
            throw new ArgumentNullException(parameterName);
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(
                "The value cannot be an empty string or composed entirely of whitespace.",
                parameterName
            );
        }

        if (
            !string.Equals(value, Path.GetFileName(value), StringComparison.Ordinal)
            || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
        )
        {
            throw new ArgumentException("The file name is invalid.", parameterName);
        }
    }

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string normalized = name.Trim();
        if (normalized.Length > 120)
        {
            throw new ArgumentException("The saved search name must be 120 characters or fewer.", nameof(name));
        }

        return normalized;
    }

    private static string CreateFileStem(string name)
    {
        HashSet<char> invalid = Path.GetInvalidFileNameChars().ToHashSet();
        char[] characters = name.Select(character => invalid.Contains(character) ? '-' : character).ToArray();
        string stem = new string(characters).Trim().Trim('.');
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "boxel-search";
        }

        return stem.Length <= 60 ? stem : stem[..60].TrimEnd();
    }

    private static string? NormalizeNotes(string? notes)
    {
        return string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    private static JsonArray WriteStringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (
            string? value in values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
        )
        {
            array.Add(value);
        }

        return array;
    }

    private static string[] ReadStringArray(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonArray array
            ? array
                .Select(node => node is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Select(text => text!)
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    private static JsonObject WriteProgress(IReadOnlyDictionary<string, int> progress)
    {
        var node = new JsonObject();
        foreach (KeyValuePair<string, int> entry in progress.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            node[entry.Key] = entry.Value;
        }

        return node;
    }

    private static Dictionary<string, int> ReadProgress(JsonObject root)
    {
        if (root["progress"] is not JsonObject progress)
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }

        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, JsonNode?> entry in progress)
        {
            if (entry.Value is JsonValue value && value.TryGetValue<int>(out int count))
            {
                result[entry.Key] = count;
            }
        }

        return result;
    }

    private static string? GetString(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonValue value && value.TryGetValue<string>(out string? result) ? result : null;
    }

    private static bool? GetBoolean(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonValue value && value.TryGetValue<bool>(out bool result) ? result : null;
    }

    private static int? GetInt32(JsonObject root, string propertyName)
    {
        return root[propertyName] is JsonValue value && value.TryGetValue<int>(out int result) ? result : null;
    }

    private static DateTimeOffset? GetDateTimeOffset(JsonObject root, string propertyName)
    {
        string? text = GetString(root, propertyName);
        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTimeOffset result
        )
            ? result
            : null;
    }
}

public sealed record SavedBoxelSearchDocument(
    string FrontierId,
    string Name,
    string? Notes,
    bool IsFavorite,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    BoxelSearchSnapshot Search,
    string FileName,
    string FilePath
);

public sealed record SavedBoxelSearchCatalogEntry(
    string Name,
    string? Notes,
    bool IsFavorite,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int CompletedSystems,
    int TotalSystems,
    bool HasUncountedBoxels,
    string FileName,
    string FilePath,
    string? TopBoxelPrefix = null,
    char LowMassCode = 'c',
    IReadOnlyList<string>? MatchingPrefixes = null
)
{
    public IReadOnlyList<string> Prefixes =>
        MatchingPrefixes ?? (string.IsNullOrWhiteSpace(TopBoxelPrefix) ? [] : [TopBoxelPrefix]);
}
