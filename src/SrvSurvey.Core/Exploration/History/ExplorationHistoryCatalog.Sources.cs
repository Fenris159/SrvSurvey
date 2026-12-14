using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Exploration.History;

public sealed partial class ExplorationHistoryCatalog
{
    private const int MaximumLineBytes = 1024 * 1024;
    private static readonly UTF8Encoding JournalEncoding = new(false, true);
    private static readonly JsonSerializerOptions ContextJson = new() { PropertyNameCaseInsensitive = true };
    private readonly ConcurrentDictionary<(JournalSource First, JournalSource Second), bool> verifiedPrefixes = new();

    private sealed record JournalLine(long Offset, long NextOffset, string? Content);

    private sealed record OriginalReference(long SourceId, long Offset, string Hash);

    private sealed record SourceBaseline(long StartOffset, string Hash);

    private sealed record JournalSource(
        string Name,
        string Path,
        DateTimeOffset? FirstTime,
        string PrefixHash,
        long ModifiedTicks,
        long Length,
        long CompleteLength,
        long CreatedTicks,
        JournalFilePart? FilePart,
        bool? IsLive
    )
    {
        public SourceBaseline? Baseline { get; init; }
        public SourceBaseline? FullBaseline { get; init; }
        public bool IsUnchangedFromCatalog { get; init; }
        public bool LastLineVerified { get; init; }
    }

    private sealed record PersistedSource(
        long Id,
        string Name,
        string Path,
        string? FirstTimeRaw,
        DateTimeOffset? FirstTime,
        string PrefixHash,
        long Length,
        long ModifiedTicks,
        long NextOffset,
        long LastOffset,
        string LastHash,
        string ContextJsonText,
        bool HasNotableBackfill
    );

    private sealed record DiscoveryOptions(
        IReadOnlyDictionary<string, PersistedSource>? PersistedSources = null,
        bool IncludeFullBaseline = false,
        bool AllowUnchangedFastPath = false,
        IProgress<ExplorationHistoryProgress>? Progress = null,
        DiscoveryObserver? Observer = null
    );

    private sealed class RangeHashCapture(long endOffset) : IDisposable
    {
        private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public long EndOffset { get; } = endOffset;
        public long HashedBytes { get; private set; }

        public void Append(byte[] buffer, int read, long chunkStartOffset)
        {
            if (chunkStartOffset < EndOffset)
            {
                int count = (int)Math.Min(read, EndOffset - chunkStartOffset);
                hash.AppendData(buffer, 0, count);
                HashedBytes += count;
            }
        }

        public string Complete() => Convert.ToHexString(hash.GetHashAndReset());

        public void Dispose() => hash.Dispose();
    }

    private sealed record CommanderProof(string Name, long Offset, string Hash);

    private sealed class SourceContext
    {
        public string? FrontierId { get; set; }
        public CommanderProof? CommanderRecord { get; set; }
        public int? JournalPartNumber { get; set; }
        public bool? IsLive { get; set; }
        public string? SystemName { get; set; }
        public long? SystemAddress { get; set; }
        public double? X { get; set; }
        public double? Y { get; set; }
        public double? Z { get; set; }
        public string? StationName { get; set; }
    }

    private sealed record SourceCheckpoint(
        long Id,
        long NextOffset,
        long LastOffset,
        long Length,
        string LastHash,
        SourceContext Context
    );

    private static IEnumerable<JournalLine> ReadLines(
        string path,
        long offset,
        CancellationToken cancellationToken,
        long? maximumOffset = null,
        bool requireCapturedLength = false,
        RangeHashCapture? rangeHash = null
    )
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            64 * 1024
        );
        stream.Seek(offset, SeekOrigin.Begin);
        using var pending = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        long lineOffset = offset;
        long position = offset;
        long chunkStart = offset;
        bool oversized = false;
        // Index only the captured file length so concurrent journal appends belong
        // to the next checkpoint, with their own matching size and modification time.
        long remaining = Math.Max(0, (maximumOffset ?? stream.Length) - offset);
        int read;
        while (remaining > 0 && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining))) > 0)
        {
            remaining -= read;
            cancellationToken.ThrowIfCancellationRequested();
            rangeHash?.Append(buffer, read, chunkStart);
            chunkStart += read;
            int start = 0;
            while (start < read)
            {
                int newline = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                int count = newline < 0 ? read - start : newline - start;
                oversized = AppendBytes(pending, buffer, start, count, oversized);
                position += count;
                start += count;
                if (newline < 0)
                {
                    break;
                }
                position++;
                start++;
                yield return new JournalLine(lineOffset, position, oversized ? null : DecodeLine(pending));
                pending.SetLength(0);
                oversized = false;
                lineOffset = position;
            }
        }
        EnsureCapturedBytesAvailable(remaining, requireCapturedLength);
        if (ReadTail(pending, oversized) is { } tail)
        {
            yield return new JournalLine(lineOffset, position, tail);
        }
    }

    private static JournalLine? ReadFirstLine(
        Stream stream,
        long offset,
        long maximumOffset,
        bool requireCapturedLength,
        CancellationToken cancellationToken
    )
    {
        stream.Seek(offset, SeekOrigin.Begin);
        using var pending = new MemoryStream();
        byte[] buffer = new byte[4096];
        long position = offset;
        long remaining = Math.Max(0, maximumOffset - offset);
        bool oversized = false;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                break;
            }
            remaining -= read;
            int newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            int count = newline < 0 ? read : newline;
            oversized = AppendBytes(pending, buffer, 0, count, oversized);
            position += count;
            if (newline >= 0)
            {
                return new JournalLine(offset, position + 1, oversized ? null : DecodeLine(pending));
            }
        }
        EnsureCapturedBytesAvailable(remaining, requireCapturedLength);
        return ReadTail(pending, oversized) is { } tail ? new JournalLine(offset, position, tail) : null;
    }

    private static void EnsureCapturedBytesAvailable(long remaining, bool requireCapturedLength)
    {
        if (requireCapturedLength && remaining > 0)
        {
            throw new EndOfStreamException(
                "Captured journal bytes are missing; recovery boundaries have been retained."
            );
        }
    }

    private static bool AppendBytes(MemoryStream pending, byte[] buffer, int start, int count, bool oversized)
    {
        if (!oversized && pending.Length + count <= MaximumLineBytes)
        {
            pending.Write(buffer, start, count);
            return false;
        }
        return true;
    }

    private static string? ReadTail(MemoryStream pending, bool oversized)
    {
        if (pending.Length == 0 || oversized)
        {
            return null;
        }
        string? text = DecodeLine(pending);
        return text is not null && JournalEventEnvelope.TryParse(text, out _, out _) ? text : null;
    }

    private static string? DecodeLine(MemoryStream buffer)
    {
        try
        {
            return JournalEncoding
                .GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length))
                .TrimEnd('\r')
                .TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static string ContentHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static JournalEventEnvelope? ReadOriginal(
        SqliteConnection connection,
        OriginalReference reference,
        CancellationToken token = default
    )
    {
        using SqliteCommand command = Command(
            connection,
            "SELECT path FROM sources WHERE id=@source;",
            ("@source", reference.SourceId)
        );
        if (command.ExecuteScalar() is not string path)
        {
            return null;
        }
        try
        {
            JournalLine? line = ReadLines(path, reference.Offset, token).FirstOrDefault();
            if (
                line?.Content is { } text
                && ContentHash(text) == reference.Hash
                && JournalEventEnvelope.TryParse(text, out JournalEventEnvelope? entry, out _)
                && entry is not null
            )
            {
                return entry with
                {
                    SourceRecordIdentity =
                        Path.GetFileName(path) + ":" + reference.Offset.ToString(CultureInfo.InvariantCulture),
                };
            }
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record DiscoveryObserver(
        Action<JournalSource> OnObserved,
        Action<JournalSource> OnProvisional,
        Action<JournalSource, JournalSource> OnConflict
    );

    private static Dictionary<string, PersistedSource> ReadPersistedSources(SqliteConnection connection)
    {
        var sources = new Dictionary<string, PersistedSource>(StringComparer.OrdinalIgnoreCase);
        using SqliteCommand command = Command(
            connection,
            """
            SELECT s.id,s.name,s.path,s.first_time,s.prefix_hash,s.length,s.modified_ticks,
                s.next_offset,s.last_offset,s.last_hash,s.context,m.key IS NOT NULL
            FROM sources s
            LEFT JOIN metadata m ON m.key='notable_source:' || s.id;
            """
        );
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string name = reader.GetString(1);
            string? firstTimeRaw = reader.IsDBNull(3) ? null : reader.GetString(3);
            sources[name] = new PersistedSource(
                reader.GetInt64(0),
                name,
                reader.GetString(2),
                firstTimeRaw,
                ParseTimestamp(firstTimeRaw),
                reader.GetString(4),
                reader.GetInt64(5),
                reader.GetInt64(6),
                reader.GetInt64(7),
                reader.GetInt64(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetBoolean(11)
            );
        }
        return sources;
    }

    private JournalSource[] DiscoverSources(
        IReadOnlyList<string> directories,
        DiscoveryOptions options,
        CancellationToken cancellationToken
    )
    {
        var found = new Dictionary<string, JournalSource>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in directories.Where(Directory.Exists))
        {
            foreach (string path in Directory.EnumerateFiles(directory, "Journal.*.log", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = Path.GetFileName(path);
                PersistedSource? persisted =
                    options.PersistedSources is not null
                    && options.PersistedSources.TryGetValue(name, out PersistedSource? known)
                        ? known
                        : null;
                found.TryGetValue(name, out JournalSource? existing);
                Action<JournalSource>? copyObserver = CreateCopyObserver(existing, options.Observer, cancellationToken);
                JournalSource candidate =
                    (
                        existing is null && persisted is not null
                            ? TryCreateUnchangedSource(path, name, persisted, options, copyObserver, cancellationToken)
                            : null
                    ) ?? ReadJournalSource(path, options, copyObserver, persisted, cancellationToken);
                found[name] = existing is not null
                    ? ChooseCompleteSource(existing, candidate, options.PersistedSources, cancellationToken)
                    : candidate;
            }
        }
        return found
            .Values.OrderBy(source => source.FirstTime)
            .ThenBy(source => source.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private static JournalSource? TryCreateUnchangedSource(
        string path,
        string name,
        PersistedSource persisted,
        DiscoveryOptions options,
        Action<JournalSource>? onObserved,
        CancellationToken token
    )
    {
        if (
            !options.AllowUnchangedFastPath
            || options.IncludeFullBaseline
            || persisted.PrefixHash.Length == 0
            || !persisted.HasNotableBackfill
        )
        {
            return null;
        }
        string fullPath = Path.GetFullPath(path);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(fullPath, persisted.Path, pathComparison))
        {
            return null;
        }
        var snapshot = new FileInfo(path);
        if (
            !snapshot.Exists
            || snapshot.Length != persisted.Length
            || snapshot.Length != persisted.NextOffset
            || snapshot.LastWriteTimeUtc.Ticks != persisted.ModifiedTicks
        )
        {
            return null;
        }
        var source = new JournalSource(
            name,
            fullPath,
            persisted.FirstTime,
            persisted.PrefixHash,
            persisted.ModifiedTicks,
            persisted.Length,
            persisted.Length,
            snapshot.CreationTimeUtc.Ticks,
            null,
            null
        )
        {
            IsUnchangedFromCatalog = true,
        };
        onObserved?.Invoke(source);
        options.Progress?.Report(new ExplorationHistoryProgress(0, 0, name, IsPreparing: true, IsDiscovering: true));
        token.ThrowIfCancellationRequested();
        return source;
    }

    private Action<JournalSource>? CreateCopyObserver(
        JournalSource? existing,
        DiscoveryObserver? observer,
        CancellationToken token
    )
    {
        if (observer is null)
        {
            return null;
        }
        if (existing is null)
        {
            return observer.OnObserved;
        }
        return observed =>
        {
            if (observed.Baseline is null && observed.FullBaseline is null)
            {
                observer.OnProvisional(observed);
                return;
            }
            if (MatchingPrefix(existing, observed, token))
            {
                observer.OnObserved(observed);
            }
            else
            {
                observer.OnConflict(existing, observed);
            }
        };
    }

    private sealed class JournalSnapshotUnstableException(string name, long completeLength)
        : IOException("Journal " + name + " changed during discovery. Refresh history when the file is stable.")
    {
        public string SourceName { get; } = name;
        public long CompleteLength { get; } = completeLength;
    }

    private static JournalSource ReadJournalSource(
        string path,
        DiscoveryOptions options,
        Action<JournalSource>? onObserved,
        PersistedSource? persisted,
        CancellationToken token
    )
    {
        long minimumCompleteLength = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                JournalSource candidate = ReadJournalSnapshot(path, options, onObserved, persisted, token);
                if (candidate.CompleteLength < minimumCompleteLength)
                {
                    throw new JournalSnapshotUnstableException(candidate.Name, minimumCompleteLength);
                }
                return candidate;
            }
            catch (JournalSnapshotUnstableException failure)
            {
                minimumCompleteLength = Math.Max(minimumCompleteLength, failure.CompleteLength);
                if (attempt == 2)
                {
                    throw new JournalSnapshotUnstableException(failure.SourceName, minimumCompleteLength);
                }
                token.ThrowIfCancellationRequested();
            }
        }
        throw new IOException("The journal snapshot could not be captured.");
    }

    private static JournalSource ReadJournalSnapshot(
        string path,
        DiscoveryOptions options,
        Action<JournalSource>? onObserved,
        PersistedSource? persisted,
        CancellationToken token
    )
    {
        var snapshot = new FileInfo(path);
        snapshot.Refresh();
        JournalSource source;
        using (
            var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                64 * 1024
            )
        )
        {
            long completeLength = ReadCompleteLengthOrUnstable(stream, path, snapshot.Length, token);
            JournalLine? first = ReadFirstLine(stream, 0, snapshot.Length, requireCapturedLength: false, token);
            JournalEventEnvelope? header =
                first?.Content is { } text
                && JournalEventEnvelope.TryParse(text, out JournalEventEnvelope? parsed, out _)
                    ? parsed
                    : null;
            string prefixHash = ContentHash(first?.Content ?? string.Empty);
            bool lastLineVerified = VerifyPersistedLastLine(
                stream,
                persisted,
                prefixHash,
                snapshot.Length,
                options.IncludeFullBaseline,
                token
            );
            var metadata = new JournalSource(
                Path.GetFileName(path),
                Path.GetFullPath(path),
                header?.Timestamp,
                prefixHash,
                snapshot.LastWriteTimeUtc.Ticks,
                snapshot.Length,
                completeLength,
                snapshot.CreationTimeUtc.Ticks,
                JournalFilePart.Read(path, header),
                header is null ? null : IsLiveHeader(header.Payload)
            )
            {
                LastLineVerified = lastLineVerified,
            };
            onObserved?.Invoke(metadata);
            long baselineStart = persisted is { NextOffset: > 0 } ? persisted.NextOffset : 0;
            (SourceBaseline? baseline, SourceBaseline? fullBaseline) = ReadSourceBaselines(
                stream,
                path,
                completeLength,
                baselineStart,
                options.IncludeFullBaseline,
                token
            );
            source = metadata with { Baseline = baseline, FullBaseline = fullBaseline };
        }
        if (!SameSourceVersion(source))
        {
            throw new JournalSnapshotUnstableException(source.Name, source.CompleteLength);
        }
        onObserved?.Invoke(source);
        options.Progress?.Report(
            new ExplorationHistoryProgress(0, 0, source.Name, IsPreparing: true, IsDiscovering: true)
        );
        token.ThrowIfCancellationRequested();
        if (!SameSourceVersion(source))
        {
            throw new JournalSnapshotUnstableException(source.Name, source.CompleteLength);
        }
        return source;
    }

    private static long ReadCompleteLengthOrUnstable(Stream stream, string path, long length, CancellationToken token)
    {
        try
        {
            return ReadCompleteLength(stream, length, token);
        }
        catch (EndOfStreamException)
        {
            throw new JournalSnapshotUnstableException(Path.GetFileName(path), 0);
        }
    }

    private static bool VerifyPersistedLastLine(
        Stream stream,
        PersistedSource? persisted,
        string prefixHash,
        long snapshotLength,
        bool includeFullBaseline,
        CancellationToken token
    )
    {
        if (
            includeFullBaseline
            || persisted is null
            || persisted.LastOffset < 0
            || persisted.LastHash.Length == 0
            || persisted.LastOffset >= snapshotLength
            || persisted.PrefixHash != prefixHash
        )
        {
            return false;
        }
        JournalLine? lastLine = ReadFirstLine(
            stream,
            persisted.LastOffset,
            snapshotLength,
            requireCapturedLength: false,
            token
        );
        return lastLine?.Content is { } content && ContentHash(content) == persisted.LastHash;
    }

    private static (SourceBaseline? Baseline, SourceBaseline? FullBaseline) ReadSourceBaselines(
        Stream stream,
        string path,
        long completeLength,
        long baselineStart,
        bool includeFullBaseline,
        CancellationToken token
    )
    {
        try
        {
            if (completeLength <= 0)
            {
                return (null, null);
            }
            if (!includeFullBaseline || baselineStart == 0)
            {
                SourceBaseline? single =
                    completeLength > baselineStart
                        ? new(baselineStart, HashStreamRange(stream, baselineStart, completeLength, token))
                        : null;
                return (single, null);
            }
            return HashFullAndTailBaselines(stream, completeLength, baselineStart, token);
        }
        catch (EndOfStreamException)
        {
            throw new JournalSnapshotUnstableException(Path.GetFileName(path), completeLength);
        }
    }

    private static (SourceBaseline? Baseline, SourceBaseline FullBaseline) HashFullAndTailBaselines(
        Stream stream,
        long completeLength,
        long baselineStart,
        CancellationToken token
    )
    {
        stream.Seek(0, SeekOrigin.Begin);
        using var fullHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using IncrementalHash? tailHash =
            completeLength > baselineStart ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        byte[] buffer = new byte[64 * 1024];
        long offset = 0;
        long remaining = completeLength;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                throw new EndOfStreamException("A journal became incomplete during baseline capture.");
            }
            fullHash.AppendData(buffer, 0, read);
            if (tailHash is not null && offset + read > baselineStart)
            {
                int tailStart = (int)Math.Max(0, baselineStart - offset);
                tailHash.AppendData(buffer, tailStart, read - tailStart);
            }
            offset += read;
            remaining -= read;
        }
        SourceBaseline? baseline = tailHash is not null
            ? new(baselineStart, Convert.ToHexString(tailHash.GetHashAndReset()))
            : null;
        return (baseline, new(0, Convert.ToHexString(fullHash.GetHashAndReset())));
    }

    private static string HashStreamRange(Stream stream, long start, long end, CancellationToken token)
    {
        stream.Seek(start, SeekOrigin.Begin);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        long remaining = end - start;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                throw new EndOfStreamException("A deferred journal became incomplete during recovery verification.");
            }
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Finds the terminal complete record using bounded tail reads, without decoding the committed journal prefix.</summary>
    private static long ReadCompleteLength(Stream stream, long length, CancellationToken token)
    {
        byte[] buffer = new byte[64 * 1024];
        long position = length;
        long boundary = 0;
        while (position > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(buffer.Length, position);
            position -= count;
            stream.Position = position;
            stream.ReadExactly(buffer.AsSpan(0, count));
            int newline = Array.LastIndexOf(buffer, (byte)'\n', count - 1, count);
            if (newline >= 0)
            {
                boundary = position + newline + 1;
                break;
            }
        }
        if (boundary == length)
        {
            return length;
        }
        return
            length - boundary <= MaximumLineBytes
            && ReadFirstLine(stream, boundary, length, requireCapturedLength: true, token) is not null
            ? length
            : boundary;
    }

    private JournalSource? ResolveSourceCopies(
        IEnumerable<string> paths,
        DiscoveryOptions options,
        CancellationToken token
    )
    {
        JournalSource? selected = null;
        foreach (string path in paths.Where(File.Exists))
        {
            string name = Path.GetFileName(path);
            PersistedSource? persisted =
                options.PersistedSources is not null
                && options.PersistedSources.TryGetValue(name, out PersistedSource? known)
                    ? known
                    : null;
            Action<JournalSource>? copyObserver = CreateCopyObserver(selected, options.Observer, token);
            JournalSource candidate =
                (
                    selected is null && persisted is not null
                        ? TryCreateUnchangedSource(path, name, persisted, options, copyObserver, token)
                        : null
                ) ?? ReadJournalSource(path, options, copyObserver, persisted, token);
            selected = selected is null
                ? candidate
                : ChooseCompleteSource(selected, candidate, options.PersistedSources, token);
        }
        return selected;
    }

    private JournalSource ChooseCompleteSource(
        JournalSource first,
        JournalSource second,
        IReadOnlyDictionary<string, PersistedSource>? persistedSources,
        CancellationToken token
    )
    {
        if (!MatchingPrefix(first, second, token))
        {
            throw new InvalidDataException(
                "Conflicting copies of journal "
                    + first.Name
                    + " were found. Choose compatible journal folders and refresh history; the existing catalog has been retained."
            );
        }
        if (first.Length != second.Length)
        {
            return first.Length > second.Length ? first : second;
        }
        // Keep a verified equal-length canonical copy stable when an archive catches up.
        // Switching solely because of copy timestamps can needlessly replay retained history.
        string? known =
            persistedSources is not null && persistedSources.TryGetValue(first.Name, out PersistedSource? stored)
                ? stored.Path
                : null;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(first.Path, known, comparison))
        {
            return first;
        }
        if (string.Equals(second.Path, known, comparison))
        {
            return second;
        }
        return first.ModifiedTicks >= second.ModifiedTicks ? first : second;
    }

    /// <summary>Reuses only unchanged file snapshots; appends, replacements, and timestamp changes require a fresh full comparison.</summary>
    private bool MatchingPrefix(JournalSource first, JournalSource second, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (verifiedPrefixes.TryGetValue((first, second), out bool previous))
        {
            return previous;
        }
        bool matching = ReadMatchingPrefix(first, second, token);
        if (SameSourceVersion(first) && SameSourceVersion(second))
        {
            if (verifiedPrefixes.Count >= 64)
            {
                verifiedPrefixes.Clear();
            }
            verifiedPrefixes.TryAdd((first, second), matching);
        }
        return matching;
    }

    private static bool SameSourceVersion(JournalSource source)
    {
        var current = new FileInfo(source.Path);
        return current.Exists
            && current.Length == source.Length
            && current.LastWriteTimeUtc.Ticks == source.ModifiedTicks
            && current.CreationTimeUtc.Ticks == source.CreatedTicks;
    }

    private static bool ReadMatchingPrefix(JournalSource first, JournalSource second, CancellationToken token)
    {
        using var left = new FileStream(
            first.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );
        using var right = new FileStream(
            second.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );
        byte[] leftBytes = new byte[64 * 1024];
        byte[] rightBytes = new byte[64 * 1024];
        long remaining = Math.Min(first.Length, second.Length);
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(leftBytes.Length, remaining);
            left.ReadExactly(leftBytes.AsSpan(0, count));
            right.ReadExactly(rightBytes.AsSpan(0, count));
            if (!leftBytes.AsSpan(0, count).SequenceEqual(rightBytes.AsSpan(0, count)))
            {
                return false;
            }
            remaining -= count;
        }
        return true;
    }

    private static SourceCheckpoint ReadSource(SqliteConnection connection, JournalSource source)
    {
        Execute(
            connection,
            "INSERT INTO sources(name,path,first_time,prefix_hash) VALUES(@name,@path,@time,@hash) ON CONFLICT(name) DO UPDATE SET path=excluded.path;",
            ("@name", source.Name),
            ("@path", source.Path),
            (TimeParameter, Timestamp(source.FirstTime)),
            ("@hash", source.PrefixHash)
        );
        using SqliteCommand command = Command(
            connection,
            "SELECT id,next_offset,last_offset,length,last_hash,context FROM sources WHERE name=@name;",
            ("@name", source.Name)
        );
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return new SourceCheckpoint(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetString(4),
            JsonSerializer.Deserialize<SourceContext>(reader.GetString(5), ContextJson) ?? new()
        );
    }

    private static void SaveSource(SqliteConnection connection, JournalSource source, SourceCheckpoint checkpoint) =>
        Execute(
            connection,
            "UPDATE sources SET next_offset=@next,last_offset=@last,last_hash=@lastHash,length=@length,modified_ticks=@modified,context=@context,prefix_hash=@hash WHERE id=@id;",
            ("@next", checkpoint.NextOffset),
            ("@last", checkpoint.LastOffset),
            ("@lastHash", checkpoint.LastHash),
            ("@length", Math.Max(source.Length, checkpoint.NextOffset)),
            ("@modified", source.ModifiedTicks),
            ("@context", JsonSerializer.Serialize(checkpoint.Context, ContextJson)),
            ("@hash", source.PrefixHash),
            ("@id", checkpoint.Id)
        );

    private static string? Timestamp(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseTimestamp(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out DateTimeOffset parsed
        )
            ? parsed
            : null;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long? Integer(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long parsed)
            ? parsed
            : null;

    private static double? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out double parsed)
            ? parsed
            : null;

    private static bool Flag(JsonElement root, string name, bool fallback = false) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;
}
