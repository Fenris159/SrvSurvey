using System.Globalization;
using System.Text;
using System.Text.Json;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Journeys;

public sealed partial class JourneyJournalHistoryReader
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly string[] journalDirectories;

    public JourneyJournalHistoryReader(string journalDirectory)
        : this([journalDirectory]) { }

    public JourneyJournalHistoryReader(IReadOnlyList<string> journalDirectories)
    {
        ArgumentNullException.ThrowIfNull(journalDirectories);
        var paths = new HashSet<string>(PathComparer);
        foreach (string path in journalDirectories)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            paths.Add(Path.GetFullPath(path));
        }
        if (paths.Count == 0)
        {
            throw new ArgumentException("At least one journal folder is required.", nameof(journalDirectories));
        }
        this.journalDirectories = paths.ToArray();
    }

    public Task<JourneyJournalSystemSearchResult> FindLatestFsdJumpAsync(
        string frontierId,
        bool isOdyssey,
        long systemAddress,
        CancellationToken cancellationToken = default
    ) => FindLatestEntryAsync(frontierId, isOdyssey, systemAddress, fsdJumpsOnly: true, cancellationToken);

    public Task<JourneyJournalSystemVisitsResult> FindArrivalsAsync(
        string frontierId,
        bool isOdyssey,
        long systemAddress,
        DateOnly? onOrAfter = null,
        CancellationToken cancellationToken = default
    ) =>
        FindMatchingArrivalsAsync(
            frontierId,
            isOdyssey,
            system => system.SystemAddress == systemAddress,
            onOrAfter,
            cancellationToken
        );

    public Task<JourneyJournalSystemVisitsResult> FindArrivalsAsync(
        string frontierId,
        bool isOdyssey,
        string systemName,
        DateOnly? onOrAfter = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(systemName);
        string query = systemName.Trim();
        return FindMatchingArrivalsAsync(
            frontierId,
            isOdyssey,
            system => system.Name.Contains(query, StringComparison.OrdinalIgnoreCase),
            onOrAfter,
            cancellationToken
        );
    }

    private async Task<JourneyJournalSystemVisitsResult> FindMatchingArrivalsAsync(
        string frontierId,
        bool isOdyssey,
        Func<JourneySystemReference, bool> matches,
        DateOnly? onOrAfter,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frontierId);
        EnsureDirectoriesExist();

        var diagnostics = new ReadDiagnostics();
        var entries = new List<JourneyJournalSystemEntry>();
        foreach (FileInfo file in EnumerateJournalFiles(descending: true, diagnostics))
        {
            cancellationToken.ThrowIfCancellationRequested();
            JournalFileReadResult? read = await TryReadFileAsync(file, onOrAfter, diagnostics, cancellationToken)
                .ConfigureAwait(false);
            if (read is null)
            {
                continue;
            }
            entries.AddRange(MatchingSystems(read, frontierId, isOdyssey, matches, onOrAfter, includeLocations: false));
        }

        return new(
            entries
                .OrderByDescending(entry => entry.Event.Timestamp)
                .ThenBy(entry => entry.JournalFileName, StringComparer.Ordinal)
                .DistinctBy(entry => (entry.System.SystemAddress, entry.Event.Timestamp))
                .ToArray(),
            diagnostics.Errors
        );
    }

    private static IEnumerable<JourneyJournalSystemEntry> MatchingSystems(
        JournalFileReadResult read,
        string frontierId,
        bool isOdyssey,
        Func<JourneySystemReference, bool> matches,
        DateOnly? onOrAfter,
        bool includeLocations
    )
    {
        foreach (JournalEventEnvelope entry in CommanderEvents(read, frontierId, isOdyssey))
        {
            if (
                IsSystemEvent(entry, includeLocations)
                && entry.Timestamp is { } timestamp
                && (onOrAfter is null || DateOnly.FromDateTime(timestamp.UtcDateTime) >= onOrAfter)
                && TryGetSystemReference(entry.Payload, out JourneySystemReference? system)
                && matches(system)
            )
            {
                yield return new(read.FileName, entry, system);
            }
        }
    }

    private static bool IsSystemEvent(JournalEventEnvelope entry, bool includeLocations) =>
        entry.EventName is "FSDJump" or "CarrierJump" || (includeLocations && entry.EventName == "Location");

    public Task<JourneyJournalSystemSearchResult> FindCurrentLocationAsync(
        string frontierId,
        bool isOdyssey,
        long systemAddress,
        CancellationToken cancellationToken = default
    ) => FindLatestEntryAsync(frontierId, isOdyssey, systemAddress, fsdJumpsOnly: false, cancellationToken);

    private async Task<JourneyJournalSystemSearchResult> FindLatestEntryAsync(
        string frontierId,
        bool isOdyssey,
        long systemAddress,
        bool fsdJumpsOnly,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(frontierId);
        EnsureDirectoriesExist();
        var diagnostics = new ReadDiagnostics();
        JourneyJournalSystemEntry? latest = null;
        foreach (FileInfo file in EnumerateJournalFiles(descending: true, diagnostics))
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateOnly? minimum = latest?.Event.Timestamp is { } timestamp
                ? DateOnly.FromDateTime(timestamp.UtcDateTime)
                : null;
            JournalFileReadResult? read = await TryReadFileAsync(file, minimum, diagnostics, cancellationToken)
                .ConfigureAwait(false);
            if (read is null)
            {
                continue;
            }
            JourneyJournalSystemEntry? location = MatchingSystems(
                    read,
                    frontierId,
                    isOdyssey,
                    system => system.SystemAddress == systemAddress,
                    null,
                    includeLocations: true
                )
                .Where(entry => !fsdJumpsOnly || entry.Event.EventName == "FSDJump")
                .OrderByDescending(entry => entry.Event.Timestamp)
                .FirstOrDefault();
            if (location is not null && (latest is null || location.Event.Timestamp > latest.Event.Timestamp))
            {
                latest = location;
            }
        }
        return new(latest, diagnostics.Errors);
    }

    private static async Task<bool> IsEntirelyBeforeAsync(
        FileInfo file,
        DateOnly minimum,
        CancellationToken cancellationToken
    )
    {
        if (
            JournalHistoryAnalyzer.TryGetJournalTimestamp(file.Name, out DateTimeOffset opened)
            && DateOnly.FromDateTime(opened.UtcDateTime) >= minimum
        )
        {
            return false;
        }
        await using var stream = new FileStream(
            file.FullName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (
                TryReadLineTimestamp(line, out DateTimeOffset timestamp)
                && DateOnly.FromDateTime(timestamp.UtcDateTime) >= minimum
            )
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryReadLineTimestamp(string line, out DateTimeOffset timestamp)
    {
        timestamp = default;
        ReadOnlySpan<char> span = line.AsSpan();
        int keyIndex = span.IndexOf("\"timestamp\"", StringComparison.Ordinal);
        if (keyIndex >= 0)
        {
            int pos = keyIndex + "\"timestamp\"".Length;
            while (pos < span.Length && (span[pos] == ' ' || span[pos] == '\t' || span[pos] == ':'))
            {
                pos++;
            }
            if (pos < span.Length && span[pos] == '"')
            {
                ReadOnlySpan<char> rest = span[(pos + 1)..];
                int closeQuote = rest.IndexOf('"');
                if (
                    closeQuote > 0
                    && DateTimeOffset.TryParse(
                        rest[..closeQuote],
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out timestamp
                    )
                )
                {
                    return true;
                }
            }
        }
        if (
            span.IndexOf('\\') >= 0
            && JournalEventEnvelope.TryParse(line, out JournalEventEnvelope? entry, out _)
            && entry?.Timestamp is { } parsed
        )
        {
            timestamp = parsed;
            return true;
        }
        return false;
    }

    private static IEnumerable<JournalEventEnvelope> CommanderEvents(
        JournalFileReadResult read,
        string frontierId,
        bool isOdyssey
    )
    {
        string? owner = null;
        bool odyssey = true;
        JournalEventEnvelope? header = null;
        foreach (JournalEventEnvelope entry in read.Events)
        {
            if (entry.EventName == "Fileheader")
            {
                odyssey = GetBoolean(entry.Payload, "Odyssey") ?? true;
                owner = null;
                header = entry;
                continue;
            }
            if (entry.EventName is "Commander" or "LoadGame")
            {
                owner = GetString(entry.Payload, "FID") ?? owner;
            }
            if (odyssey != isOdyssey || !string.Equals(owner, frontierId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (header is not null)
            {
                yield return header;
                header = null;
            }
            yield return entry;
        }
    }

    public Task<JourneyJournalReadResult> ReadFromAsync(
        string startingJournal,
        string frontierId,
        bool isOdyssey,
        CancellationToken cancellationToken = default
    ) => ReadFromAsync(startingJournal, frontierId, isOdyssey, null, cancellationToken);

    public async Task<JourneyJournalReadResult> ReadFromAsync(
        string startingJournal,
        string frontierId,
        bool isOdyssey,
        DateTimeOffset? startingTimestamp,
        CancellationToken cancellationToken = default
    )
    {
        ValidateJournalFileName(startingJournal);
        ArgumentException.ThrowIfNullOrWhiteSpace(frontierId);
        EnsureDirectoriesExist();

        var events = new List<JournalEventEnvelope>();
        var diagnostics = new ReadDiagnostics();
        var seen = new Dictionary<(string Journal, int Occurrence, string Json), int>();
        FileInfo[] files = EnumerateJournalFiles(descending: false, diagnostics).ToArray();
        string missingMessage = $"The starting journal was not found for this commander: {startingJournal}";
        FileInfo startingFile =
            files.FirstOrDefault(file => PathComparer.Equals(file.Name, startingJournal))
            ?? throw new FileNotFoundException(missingMessage, startingJournal);
        DateTimeOffset boundary = startingTimestamp ?? JournalOrder(startingFile);
        var minimum = DateOnly.FromDateTime(boundary.UtcDateTime);
        bool foundStartingJournal = false;
        foreach (FileInfo file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JournalFileReadResult? read = await TryReadFileAsync(file, minimum, diagnostics, cancellationToken)
                .ConfigureAwait(false);
            if (read is null)
            {
                continue;
            }
            JournalEventEnvelope[] owned = CommanderEvents(read, frontierId, isOdyssey).ToArray();
            bool isStartingFile = PathComparer.Equals(file.Name, startingJournal);
            foundStartingJournal |= isStartingFile && HasStartingArrival(owned, startingTimestamp);
            AddUniqueEvents(owned, read.FileName, isStartingFile, boundary, seen, events);
        }
        if (!foundStartingJournal)
        {
            throw new FileNotFoundException(missingMessage, startingJournal);
        }

        return new JourneyJournalReadResult(events.OrderBy(entry => entry.Timestamp).ToArray(), diagnostics.Errors)
        {
            IsComplete = !diagnostics.HasSkippedSources,
        };
    }

    private static void AddUniqueEvents(
        JournalEventEnvelope[] owned,
        string fileName,
        bool isStartingFile,
        DateTimeOffset boundary,
        Dictionary<(string Journal, int Occurrence, string Json), int> seen,
        List<JournalEventEnvelope> events
    )
    {
        // Match occurrence counts rather than positions, since copied files can contain extra records.
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (JournalEventEnvelope entry in owned)
        {
            int occurrence = occurrences.GetValueOrDefault(entry.RawJson);
            occurrences[entry.RawJson] = occurrence + 1;
            // Keep the starting preamble for scan context; overlapping files contribute from the time boundary.
            if (!isStartingFile && entry.Timestamp < boundary)
            {
                continue;
            }
            (string, int, string) key = (fileName, occurrence, entry.RawJson);
            if (seen.TryGetValue(key, out int existingIndex))
            {
                JournalEventEnvelope existing = events[existingIndex];
                var predecessors = new HashSet<string>(
                    existing.SourcePreviousContentIdentities ?? new HashSet<string>(),
                    StringComparer.Ordinal
                );
                if (existing.SourcePreviousContentIdentity is { } prior)
                {
                    predecessors.Add(prior);
                }
                if (entry.SourcePreviousContentIdentity is { } incoming)
                {
                    predecessors.Add(incoming);
                }
                predecessors.UnionWith(entry.SourcePreviousContentIdentities ?? new HashSet<string>());
                events[existingIndex] = existing with
                {
                    SourcePreviousContentIdentities = predecessors,
                    SourceOrderEvidence = (existing.SourceOrderEvidence ?? [])
                        .Concat(entry.SourceOrderEvidence ?? [])
                        .Distinct()
                        .ToArray(),
                    SourceWitnessOccurrences = MergeWitnessOccurrences(
                        existing.SourceWitnessOccurrences,
                        entry.SourceWitnessOccurrences
                    ),
                    SourceOccurrenceCount = Math.Max(
                        existing.SourceOccurrenceCount ?? 1,
                        entry.SourceOccurrenceCount ?? 1
                    ),
                };
            }
            else
            {
                seen[key] = events.Count;
                events.Add(entry);
            }
        }
    }

    private static Dictionary<string, int> MergeWitnessOccurrences(
        IReadOnlyDictionary<string, int>? first,
        IReadOnlyDictionary<string, int>? second
    )
    {
        var result = new Dictionary<string, int>(
            first ?? System.Collections.Immutable.ImmutableDictionary<string, int>.Empty,
            StringComparer.Ordinal
        );
        foreach (
            (string witness, int count) in second ?? System.Collections.Immutable.ImmutableDictionary<string, int>.Empty
        )
        {
            result[witness] = Math.Max(result.GetValueOrDefault(witness), count);
        }
        return result;
    }

    // JourneyStore saves the start 10 milliseconds before the selected arrival.
    private static bool HasStartingArrival(JournalEventEnvelope[] owned, DateTimeOffset? startingTimestamp) =>
        startingTimestamp is not { } boundary
            ? owned.Length > 0
            : owned.Any(entry =>
                IsSystemEvent(entry, includeLocations: true)
                && entry.Timestamp >= boundary
                && entry.Timestamp <= boundary.AddMilliseconds(10)
                && TryGetSystemReference(entry.Payload, out _)
            );

    private sealed class ReadDiagnostics
    {
        public List<string> Errors { get; } = [];
        public bool HasSkippedSources { get; private set; }

        public void RecordSkippedSource(string error)
        {
            HasSkippedSources = true;
            Errors.Add(error);
        }
    }

    private void EnsureDirectoriesExist()
    {
        if (!journalDirectories.Any(Directory.Exists))
        {
            throw new DirectoryNotFoundException(
                $"The journal folders do not exist: {string.Join(", ", journalDirectories)}"
            );
        }
    }

    private IEnumerable<FileInfo> EnumerateJournalFiles(bool descending, ReadDiagnostics diagnostics)
    {
        var files = new List<FileInfo>();
        foreach (string directory in journalDirectories)
        {
            try
            {
                files.AddRange(
                    new DirectoryInfo(directory).EnumerateFiles("Journal.*.log", SearchOption.TopDirectoryOnly)
                );
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                diagnostics.RecordSkippedSource($"Could not read journal folder {directory}: {exception.Message}");
            }
        }
        return descending
            ? files
                .OrderByDescending(JournalOrder)
                .ThenByDescending(file => file.Name, StringComparer.Ordinal)
                .ThenBy(file => file.FullName, PathComparer)
            : files
                .OrderBy(JournalOrder)
                .ThenBy(file => file.Name, StringComparer.Ordinal)
                .ThenBy(file => file.FullName, PathComparer);
    }

    private static DateTime JournalOrder(FileInfo file) =>
        JournalHistoryAnalyzer.TryGetJournalTimestamp(file.Name, out DateTimeOffset timestamp)
            ? timestamp.UtcDateTime
            : file.LastWriteTimeUtc;

    private static async Task<JournalFileReadResult?> TryReadFileAsync(
        FileInfo file,
        DateOnly? onOrAfter,
        ReadDiagnostics diagnostics,
        CancellationToken cancellationToken
    )
    {
        try
        {
            if (
                onOrAfter is { } minimum
                && await IsEntirelyBeforeAsync(file, minimum, cancellationToken).ConfigureAwait(false)
            )
            {
                return null;
            }
            JournalFileReadResult read = await ReadFileAsync(file, cancellationToken).ConfigureAwait(false);
            diagnostics.Errors.AddRange(read.Errors);
            return read;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.RecordSkippedSource($"Could not read journal {file.FullName}: {exception.Message}");
            return null;
        }
    }

    private static async Task<JournalFileReadResult> ReadFileAsync(FileInfo file, CancellationToken cancellationToken)
    {
        var events = new List<JournalEventEnvelope>();
        var errors = new List<string>();

        await using var stream = new FileStream(
            file.FullName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        int lineNumber = 0;
        string? previousIdentity = null;
        await foreach (
            (string line, long offset) in ReadSourceRecordsAsync(stream, cancellationToken).ConfigureAwait(false)
        )
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (
                !JournalEventEnvelope.TryParse(line, out JournalEventEnvelope? journalEvent, out string? error)
                || journalEvent is null
            )
            {
                errors.Add($"{file.Name}, line {lineNumber}: " + (error ?? "The journal entry could not be parsed."));
                continue;
            }

            journalEvent = journalEvent with
            {
                SourcePreviousContentIdentity = previousIdentity,
                SourceRecordIdentity =
                    file.Name + ":" + offset.ToString(System.Globalization.CultureInfo.InvariantCulture),
                SourceContentIdentity = journalEvent.CaptureContentIdentity(file.Name, occurrences),
            };
            previousIdentity = journalEvent.SourceContentIdentity;
            events.Add(journalEvent);
        }

        JournalSourceOrdering.Attach(events, 0, occurrences);
        return new JournalFileReadResult(file.Name, events, errors);
    }

    private static void ValidateJournalFileName(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (
            !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal)
            || !fileName.StartsWith("Journal.", StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new ArgumentException("The starting journal must be a Journal.*.log file name.", nameof(fileName));
        }
    }

    internal static bool TryGetSystemReference(JsonElement root, out JourneySystemReference systemReference)
    {
        systemReference = null!;
        string? name = GetString(root, "StarSystem");
        long? address = GetInt64(root, "SystemAddress");
        if (
            string.IsNullOrWhiteSpace(name)
            || address is null
            || !root.TryGetProperty("StarPos", out JsonElement position)
            || position.ValueKind != JsonValueKind.Array
            || position.GetArrayLength() != 3
        )
        {
            return false;
        }

        JsonElement[] coordinates = position.EnumerateArray().ToArray();
        if (
            coordinates.Any(coordinate => coordinate.ValueKind != JsonValueKind.Number)
            || !coordinates[0].TryGetDouble(out double x)
            || !coordinates[1].TryGetDouble(out double y)
            || !coordinates[2].TryGetDouble(out double z)
        )
        {
            return false;
        }

        try
        {
            systemReference = new JourneySystemReference(name, address.Value, new GalacticCoordinate(x, y, z));
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool? GetBoolean(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
    }

    private static long? GetInt64(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number)
            ? number
            : null;
    }

    private sealed record JournalFileReadResult(
        string FileName,
        IReadOnlyList<JournalEventEnvelope> Events,
        IReadOnlyList<string> Errors
    );
}

public sealed record JourneyJournalSystemEntry(
    string JournalFileName,
    JournalEventEnvelope Event,
    JourneySystemReference System
);

public sealed record JourneyJournalSystemSearchResult(JourneyJournalSystemEntry? Entry, IReadOnlyList<string> Errors);

public sealed record JourneyJournalSystemVisitsResult(
    IReadOnlyList<JourneyJournalSystemEntry> Entries,
    IReadOnlyList<string> Errors
);

public sealed record JourneyJournalReadResult(IReadOnlyList<JournalEventEnvelope> Events, IReadOnlyList<string> Errors)
{
    public bool IsComplete { get; init; } = true;
}
