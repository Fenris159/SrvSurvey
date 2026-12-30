using System.Globalization;
using System.Text.Json;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Combat;

public sealed record JournalRecordBoundary(string FileName, long ByteOffset, bool Inclusive, string? FilePath = null)
{
    public static JournalRecordBoundary? TryParse(
        string? sourceRecordIdentity,
        bool inclusive,
        string? sourceJournalPath = null
    )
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
        string? fullPath = string.IsNullOrWhiteSpace(sourceJournalPath) ? null : Path.GetFullPath(sourceJournalPath);
        return fileName.Length > 0 ? new JournalRecordBoundary(fileName, offset, inclusive, fullPath) : null;
    }

    internal bool ReachedBy(long offset) => Inclusive ? offset > ByteOffset : offset >= ByteOffset;
}

/// <summary>Recovers active massacre missions and their kill progress from recent commander journals.</summary>
public static class MassacreMissionJournalImporter
{
    private const string FileheaderEvent = "Fileheader";
    private const int MaximumJournalCount = 64;
    private const long MaximumJournalBytes = 64 * 1024 * 1024;
    private const int IdentityProbeLines = 32;

    public static Task<CombatSnapshot> ReadAsync(
        IReadOnlyList<string> journalDirectories,
        string frontierId,
        bool isOdyssey,
        JournalRecordBoundary? stopAt = null,
        CancellationToken cancellationToken = default
    ) => ReadAsync(journalDirectories, frontierId, isOdyssey, stopAt, openStream: null, cancellationToken);

    internal static async Task<CombatSnapshot> ReadAsync(
        IReadOnlyList<string> journalDirectories,
        string frontierId,
        bool isOdyssey,
        JournalRecordBoundary? stopAt,
        Func<FileInfo, Stream>? openStream,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(journalDirectories);
        if (journalDirectories.Count == 0 || string.IsNullOrWhiteSpace(frontierId))
        {
            return CombatSnapshot.Empty;
        }

        FileInfo[] files = SelectJournalFiles(journalDirectories, frontierId, isOdyssey, stopAt);
        if (files.Length == 0)
        {
            return CombatSnapshot.Empty;
        }

        var replay = new ReplayCursor(frontierId, isOdyssey);
        foreach (FileInfo file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReplayFileAsync(file, stopAt, replay, openStream, cancellationToken).ConfigureAwait(false);
        }

        return replay.HasUnreconciledFailure ? CombatSnapshot.Empty : replay.State.CreateSnapshot();
    }

    private static async Task ReplayFileAsync(
        FileInfo file,
        JournalRecordBoundary? stopAt,
        ReplayCursor replay,
        Func<FileInfo, Stream>? openStream,
        CancellationToken cancellationToken
    )
    {
        file.Refresh();
        if (!file.Exists || file.Length > MaximumJournalBytes)
        {
            replay.MarkInterrupted();
            return;
        }

        bool isStopFile = IsStopFile(file, stopAt);
        ReplayCheckpoint checkpoint = replay.CreateCheckpoint();
        try
        {
            await using Stream stream =
                openStream?.Invoke(file)
                ?? new FileStream(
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
            // Discard partial events from an interrupted file and require a subsequent Missions snapshot before publishing.
            replay.RestoreCheckpoint(checkpoint);
            replay.MarkInterrupted();
        }
    }

    private static bool IsStopFile(FileInfo file, JournalRecordBoundary? stopAt)
    {
        if (stopAt is null)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(stopAt.FilePath)
            ? PathsEqual(file.FullName, stopAt.FilePath)
            : string.Equals(file.Name, stopAt.FileName, StringComparison.OrdinalIgnoreCase);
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
                if (continuation && entry.EventName == FileheaderEvent)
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
        string frontierId,
        bool isOdyssey,
        JournalRecordBoundary? stopAt
    )
    {
        var byName = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in journalDirectories)
        {
            CollectDirectoryFiles(directory, byName);
        }

        JournalFileOrderKey? stopKey = stopAt is null ? null : CreateOrderKey(stopAt.FileName, DateTimeOffset.MaxValue);
        KeyValuePair<string, List<FileInfo>>[] orderedGroups = byName
            .Select(entry => (Entry: entry, Key: CreateOrderKey(entry.Key, LatestWriteTime(entry.Value))))
            .Where(candidate => stopKey is null || candidate.Key.CompareTo(stopKey.Value) <= 0)
            .OrderBy(candidate => candidate.Key)
            .Select(candidate => candidate.Entry)
            .ToArray();

        var selected = new List<FileInfo>();
        var compatiblePaths = new HashSet<string>(PathComparer);
        foreach (KeyValuePair<string, List<FileInfo>> group in orderedGroups)
        {
            FileInfo? chosen = ChooseCompatibleCopy(
                group.Key,
                group.Value,
                frontierId,
                isOdyssey,
                stopAt,
                compatiblePaths
            );
            if (chosen is not null)
            {
                selected.Add(chosen);
            }
        }

        return selected.Count > MaximumJournalCount
            ? selected.Skip(selected.Count - MaximumJournalCount).ToArray()
            : selected.ToArray();
    }

    private static FileInfo? ChooseCompatibleCopy(
        string fileName,
        List<FileInfo> copies,
        string frontierId,
        bool isOdyssey,
        JournalRecordBoundary? stopAt,
        HashSet<string> compatiblePaths
    )
    {
        if (
            stopAt is not null
            && string.Equals(fileName, stopAt.FileName, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(stopAt.FilePath)
        )
        {
            if (!File.Exists(stopAt.FilePath))
            {
                return null;
            }

            var stopFile = new FileInfo(stopAt.FilePath);
            if (!IsCompatibleCopy(stopFile, frontierId, isOdyssey, compatiblePaths))
            {
                return null;
            }

            compatiblePaths.Add(stopFile.FullName);
            return stopFile;
        }

        FileInfo[] compatibleCopies = copies
            .Where(candidate => IsCompatibleCopy(candidate, frontierId, isOdyssey, compatiblePaths))
            .ToArray();
        foreach (FileInfo compatible in compatibleCopies)
        {
            compatiblePaths.Add(compatible.FullName);
        }

        return compatibleCopies
            .OrderByDescending(candidate => candidate.Length)
            .ThenByDescending(candidate => candidate.LastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static bool IsCompatibleCopy(
        FileInfo file,
        string frontierId,
        bool isOdyssey,
        HashSet<string> compatiblePaths
    )
    {
        FileIdentity identity = ReadFileIdentity(file);
        bool copyIsOdyssey = identity.FileGalaxy ?? (identity.IsLegacy != true);
        if (copyIsOdyssey != isOdyssey)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(identity.FrontierId))
        {
            return string.Equals(identity.FrontierId, frontierId, StringComparison.OrdinalIgnoreCase);
        }

        return identity.Part is { Number: > 1, PreviousPath: { } previousPath }
            && compatiblePaths.Contains(Path.GetFullPath(previousPath));
    }

    private static FileIdentity ReadFileIdentity(FileInfo file)
    {
        try
        {
            using var stream = new FileStream(
                file.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
            using var reader = new StreamReader(stream);
            var session = new JournalSessionState();
            bool? fileGalaxy = null;
            JournalFilePart? part = null;
            for (int lineIndex = 0; lineIndex < IdentityProbeLines && reader.ReadLine() is { } line; lineIndex++)
            {
                if (!JournalEventEnvelope.TryParse(line, out JournalEventEnvelope? entry, out _) || entry is null)
                {
                    continue;
                }

                if (part is null)
                {
                    part = JournalFilePart.Read(file.FullName, entry);
                    fileGalaxy = entry.EventName == FileheaderEvent ? JournalGalaxy.IsLive(entry.Payload) : null;
                }

                session.Apply(entry);
                if (!string.IsNullOrWhiteSpace(session.FrontierId))
                {
                    break;
                }
            }

            return new FileIdentity(session.FrontierId, fileGalaxy, session.IsLegacy, part);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static void CollectDirectoryFiles(string directory, Dictionary<string, List<FileInfo>> byName)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles("Journal.*.log"))
            {
                if (!byName.TryGetValue(file.Name, out List<FileInfo>? list))
                {
                    list = [];
                    byName[file.Name] = list;
                }

                list.Add(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Ignore inaccessible journal directories when other directories remain readable.
        }
    }

    private static DateTimeOffset LatestWriteTime(List<FileInfo> copies) =>
        new(copies.Max(file => file.LastWriteTimeUtc));

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static bool PathsEqual(string left, string right) => PathComparer.Equals(left, right);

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

    private readonly record struct FileIdentity(
        string? FrontierId,
        bool? FileGalaxy,
        bool? IsLegacy,
        JournalFilePart? Part
    );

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

    private readonly record struct ReplayCheckpoint(
        CombatSnapshot Snapshot,
        bool? ShipContext,
        string? PreviousFrontierId,
        bool? FighterParentShipContext,
        JournalFilePart? PreviousPart,
        string? PreviousFileName,
        bool? PreviousGalaxy
    );

    private sealed class ReplayCursor(string targetFrontierId, bool targetIsOdyssey)
    {
        public CombatState State { get; } = new();
        public bool HasUnreconciledFailure { get; private set; }
        private JournalSessionState session = new();
        private bool? shipContext;
        private string? previousFrontierId;
        private bool? fighterParentShipContext;
        private JournalFilePart? previousPart;
        private string? previousFileName;
        private bool? previousGalaxy;

        public ReplayCheckpoint CreateCheckpoint() =>
            new(
                State.CreateSnapshot(),
                shipContext,
                previousFrontierId,
                fighterParentShipContext,
                previousPart,
                previousFileName,
                previousGalaxy
            );

        public void RestoreCheckpoint(ReplayCheckpoint checkpoint)
        {
            State.Reset(checkpoint.Snapshot);
            session = new();
            shipContext = checkpoint.ShipContext;
            previousFrontierId = checkpoint.PreviousFrontierId;
            fighterParentShipContext = checkpoint.FighterParentShipContext;
            previousPart = checkpoint.PreviousPart;
            previousFileName = checkpoint.PreviousFileName;
            previousGalaxy = checkpoint.PreviousGalaxy;
        }

        public void MarkInterrupted()
        {
            HasUnreconciledFailure = true;
            previousPart = null;
            previousFileName = null;
            previousGalaxy = null;
        }

        public (JournalFilePart? Part, bool? Galaxy, bool Continuation) BeginFile(
            string fullPath,
            JournalEventEnvelope firstEntry
        )
        {
            var part = JournalFilePart.Read(fullPath, firstEntry);
            bool? galaxy = firstEntry.EventName == FileheaderEvent ? JournalGalaxy.IsLive(firstEntry.Payload) : null;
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
                if (
                    entry.EventName == "Missions"
                    && State.FindUntrackedMassacreMissionIds(entry.Payload).Length == 0
                    && CombatState.ReadActiveMassacreMissionIds(entry.Payload).Length == 0
                )
                {
                    HasUnreconciledFailure = false;
                }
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
            shipContext = JournalSessionState.GetVehicleEventName(entry) switch
            {
                FileheaderEvent => ResetShipContext(),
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
