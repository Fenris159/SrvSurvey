using System.Globalization;
using System.Text.Json;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Combat;

public sealed record JournalRecordBoundary(string FileName, long ByteOffset, bool Inclusive)
{
    public static JournalRecordBoundary? TryParse(string? sourceRecordIdentity, bool inclusive)
    {
        int separator = sourceRecordIdentity?.LastIndexOf(':') ?? -1;
        if (
            separator < 1
            || !long.TryParse(
                sourceRecordIdentity.AsSpan(separator + 1),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long offset
            )
        )
        {
            return null;
        }

        string fileName = Path.GetFileName(sourceRecordIdentity![..separator]);
        return fileName.Length > 0 ? new JournalRecordBoundary(fileName, offset, inclusive) : null;
    }

    internal bool ReachedBy(long offset) => Inclusive ? offset > ByteOffset : offset >= ByteOffset;
}

/// <summary>Recovers active massacre missions and their kill progress from recent commander journals.</summary>
public static class MassacreMissionJournalImporter
{
    private const int MaximumJournalCount = 64;
    private const long MaximumJournalBytes = 64 * 1024 * 1024;

    public static async Task<CombatSnapshot> ReadAsync(
        IReadOnlyList<string> journalDirectories,
        string frontierId,
        bool isOdyssey,
        JournalRecordBoundary? stopAt = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(journalDirectories);
        if (journalDirectories.Count == 0 || string.IsNullOrWhiteSpace(frontierId))
        {
            return CombatSnapshot.Empty;
        }

        FileInfo[] files = SelectJournalFiles(journalDirectories, stopAt);
        if (files.Length == 0)
        {
            return CombatSnapshot.Empty;
        }

        var replay = new ReplayCursor(frontierId, isOdyssey);
        foreach (FileInfo file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReplayFileAsync(file, stopAt, replay, cancellationToken).ConfigureAwait(false);
        }

        return replay.State.CreateSnapshot();
    }

    private static async Task ReplayFileAsync(
        FileInfo file,
        JournalRecordBoundary? stopAt,
        ReplayCursor replay,
        CancellationToken cancellationToken
    )
    {
        file.Refresh();
        if (!file.Exists || file.Length > MaximumJournalBytes)
        {
            return;
        }

        bool isStopFile =
            stopAt is not null && string.Equals(file.Name, stopAt.FileName, StringComparison.OrdinalIgnoreCase);
        try
        {
            await using var stream = new FileStream(
                file.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            await ReplayStreamAsync(file, stream, isStopFile ? stopAt : null, replay, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Skip unreadable or transiently locked journal files so live tracking still recovers healthy sessions.
        }
    }

    private static async Task ReplayStreamAsync(
        FileInfo file,
        Stream stream,
        JournalRecordBoundary? fileStopAt,
        ReplayCursor replay,
        CancellationToken cancellationToken
    )
    {
        bool initialized = false;
        bool continuation = false;
        JournalFilePart? part = null;
        bool? fileGalaxy = null;
        await foreach (
            (string line, long offset) in JournalSourceRecordReader
                .ReadAsync(stream, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            if (fileStopAt?.ReachedBy(offset) == true)
            {
                break;
            }

            if (!JournalEventEnvelope.TryParse(line, out JournalEventEnvelope? entry, out _) || entry is null)
            {
                continue;
            }

            if (!initialized)
            {
                initialized = true;
                (part, fileGalaxy, continuation) = replay.BeginFile(file.FullName, entry);
                if (continuation && entry.EventName == "Fileheader")
                {
                    continue;
                }
            }

            replay.ApplyEntry(entry, fileGalaxy, continuation);
        }

        if (initialized)
        {
            replay.CompleteFile(file.Name, part, fileGalaxy, continuation);
        }
    }

    private static FileInfo[] SelectJournalFiles(
        IReadOnlyList<string> journalDirectories,
        JournalRecordBoundary? stopAt
    )
    {
        var byName = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in journalDirectories)
        {
            CollectDirectoryFiles(directory, byName);
        }

        JournalFileOrderKey? stopKey = stopAt is null ? null : CreateOrderKey(stopAt.FileName, DateTimeOffset.MaxValue);
        return byName
            .Values.Select(file => (File: file, Key: CreateOrderKey(file.Name, new(file.LastWriteTimeUtc))))
            .Where(candidate => stopKey is null || candidate.Key.CompareTo(stopKey.Value) <= 0)
            .OrderByDescending(candidate => candidate.Key)
            .Take(MaximumJournalCount)
            .Reverse()
            .Select(candidate => candidate.File)
            .ToArray();
    }

    private static void CollectDirectoryFiles(string directory, Dictionary<string, FileInfo> byName)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            foreach (
                FileInfo file in new DirectoryInfo(directory)
                    .EnumerateFiles("Journal.*.log")
                    .Where(candidate => IsPreferredCopy(candidate, byName.GetValueOrDefault(candidate.Name)))
            )
            {
                byName[file.Name] = file;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Ignore inaccessible journal directories when other directories remain readable.
        }
    }

    private static bool IsPreferredCopy(FileInfo candidate, FileInfo? existing) =>
        existing is null
        || candidate.Length > existing.Length
        || (candidate.Length == existing.Length && candidate.LastWriteTimeUtc > existing.LastWriteTimeUtc);

    private static JournalFileOrderKey CreateOrderKey(string fileName, DateTimeOffset fallbackOpenedAt)
    {
        DateTimeOffset openedAt = JournalHistoryAnalyzer.TryGetJournalTimestamp(fileName, out DateTimeOffset stamp)
            ? stamp
            : fallbackOpenedAt;
        string[] pieces = fileName.Split('.');
        int part =
            pieces.Length > 2 && int.TryParse(pieces[2], NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                ? value
                : 0;
        return new(openedAt, part, fileName);
    }

    private readonly record struct JournalFileOrderKey(DateTimeOffset OpenedAt, int Part, string FileName)
        : IComparable<JournalFileOrderKey>
    {
        public int CompareTo(JournalFileOrderKey other)
        {
            int timeComparison = OpenedAt.CompareTo(other.OpenedAt);
            if (timeComparison != 0)
            {
                return timeComparison;
            }

            int partComparison = Part.CompareTo(other.Part);
            return partComparison != 0
                ? partComparison
                : string.Compare(FileName, other.FileName, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class ReplayCursor(string targetFrontierId, bool targetIsOdyssey)
    {
        public CombatState State { get; } = new();
        private JournalSessionState session = new();
        private bool? shipContext;
        private string? previousFrontierId;
        private bool? fighterParentShipContext;
        private JournalFilePart? previousPart;
        private string? previousFileName;
        private bool? previousGalaxy;

        public (JournalFilePart? Part, bool? Galaxy, bool Continuation) BeginFile(
            string fullPath,
            JournalEventEnvelope firstEntry
        )
        {
            var part = JournalFilePart.Read(fullPath, firstEntry);
            bool? galaxy = firstEntry.EventName == "Fileheader" ? JournalGalaxy.IsLive(firstEntry.Payload) : null;
            bool continuation =
                string.Equals(
                    Path.GetFileName(part?.PreviousPath),
                    previousFileName,
                    StringComparison.OrdinalIgnoreCase
                )
                && previousPart is not null
                && part?.Number == previousPart.Number + 1
                && galaxy == previousGalaxy;
            if (!continuation)
            {
                session = new();
                shipContext = null;
                fighterParentShipContext = null;
                State.ClearSettlementState();
            }

            return (part, galaxy, continuation);
        }

        public void ApplyEntry(JournalEventEnvelope entry, bool? fileGalaxy, bool continuation)
        {
            ApplyVehicle(entry);
            string? activeFrontierId = session.FrontierId ?? (continuation ? previousFrontierId : null);
            bool activeIsOdyssey = fileGalaxy ?? (session.IsLegacy != true);
            if (
                string.Equals(activeFrontierId, targetFrontierId, StringComparison.OrdinalIgnoreCase)
                && activeIsOdyssey == targetIsOdyssey
            )
            {
                State.Apply(entry, countProgress: true, countFootCombat: false, countShipCombat: shipContext == true);
            }
        }

        public void CompleteFile(string fileName, JournalFilePart? part, bool? galaxy, bool continuation)
        {
            previousFrontierId = session.FrontierId ?? (continuation ? previousFrontierId : null);
            previousPart = part;
            previousFileName = fileName;
            previousGalaxy = galaxy;
        }

        private void ApplyVehicle(JournalEventEnvelope entry)
        {
            session.Apply(entry);
            shipContext = entry.EventName switch
            {
                "Fileheader" => ResetShipContext(),
                "LoadGame" => ApplyLoadGame(entry.Payload),
                "Disembark" or "LaunchSRV" => false,
                "Embark" => !IsTrue(entry.Payload, "SRV") && !IsTrue(entry.Payload, "Taxi"),
                "DockSRV" => true,
                "SRVDestroyed" => null,
                "LaunchFighter" when IsTrue(entry.Payload, "PlayerControlled") => ApplyLaunchFighter(),
                "DockFighter" => ApplyDockFighter(),
                _ => shipContext,
            };
        }

        private bool? ResetShipContext()
        {
            fighterParentShipContext = null;
            return null;
        }

        private bool? ApplyLoadGame(JsonElement payload)
        {
            fighterParentShipContext = null;
            return payload.TryGetProperty("Ship", out JsonElement ship) && ship.ValueKind == JsonValueKind.String
                ? CombatState.IsShipSymbol(ship.GetString())
                : shipContext;
        }

        private bool ApplyLaunchFighter()
        {
            fighterParentShipContext = shipContext;
            return session.IsFighterLaunched;
        }

        private bool ApplyDockFighter()
        {
            bool? parent = fighterParentShipContext;
            fighterParentShipContext = null;
            return parent ?? true;
        }

        private static bool IsTrue(JsonElement root, string key) =>
            root.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.True;
    }
}
