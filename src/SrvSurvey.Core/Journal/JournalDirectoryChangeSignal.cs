using System.Threading.Channels;

namespace SrvSurvey.Core.Journal;

/// <summary>Coalesces companion and journal notifications; periodic polling remains the recovery path.</summary>
public sealed class JournalDirectoryChangeSignal : IDisposable
{
    private const long PeriodicRescanIntervalMs = 5_000;

    private readonly Channel<byte> changes = Channel.CreateBounded<byte>(1);
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly Lock stateLock = new();
    private readonly int expectedDirectoryCount;
    private bool needsJournalDiscovery = true;
    private bool hadWatcherError;
    private string? changedJournalPath;
    private long lastFullDiscoveryTicks;

    public JournalDirectoryChangeSignal(IReadOnlyList<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        expectedDirectoryCount = directories.Count;
        foreach (string directory in directories)
        {
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(directory)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                watcher.Changed += OnChanged;
                watcher.Created += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Renamed += OnRenamed;
                watcher.Error += OnError;
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
                watcher = null;
            }
            catch (Exception exception)
                when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // Missing/unavailable folders or native watch failures retain normal polling.
            }
            finally
            {
                watcher?.Dispose();
            }
        }
    }

    public bool IsWatchingAllDirectories => watchers.Count == expectedDirectoryCount && expectedDirectoryCount > 0;

    /// <summary>Consumes pending watcher hints and reports whether full journal folder enumeration is needed.</summary>
    public bool ConsumeJournalDiscoveryHint(string? activeJournalPath, out bool watcherErrored)
    {
        lock (stateLock)
        {
            watcherErrored = hadWatcherError;
            hadWatcherError = false;
            bool discoveryNeeded = needsJournalDiscovery;
            string? modifiedJournal = changedJournalPath;
            needsJournalDiscovery = false;
            changedJournalPath = null;
            long now = Environment.TickCount64;
            bool shouldScan =
                !IsWatchingAllDirectories
                || discoveryNeeded
                || activeJournalPath is null
                || now - lastFullDiscoveryTicks >= PeriodicRescanIntervalMs
                || (modifiedJournal is not null && !PathsEqual(modifiedJournal, activeJournalPath));
            if (shouldScan)
            {
                lastFullDiscoveryTicks = now;
            }

            return shouldScan;
        }
    }

    public async Task WaitAsync(TimeSpan fallbackInterval, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(fallbackInterval);
        try
        {
            await changes.Reader.ReadAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The fallback poll also recovers from missed notifications and partial writes.
        }
    }

    public void Dispose()
    {
        foreach (FileSystemWatcher watcher in watchers)
        {
            watcher.Dispose();
        }
        watchers.Clear();
        changes.Writer.TryComplete();
    }

    private void OnChanged(object sender, FileSystemEventArgs args) =>
        HandleChange(args.ChangeType, args.Name, oldName: null, args.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs args) =>
        HandleChange(args.ChangeType, args.Name, args.OldName, args.FullPath);

    private void HandleChange(WatcherChangeTypes changeType, string? name, string? oldName, string fullPath)
    {
        bool journalAffected = IsJournalFile(name) || IsJournalFile(oldName);
        if (!journalAffected && !IsCompanionFile(name) && !IsCompanionFile(oldName))
        {
            return;
        }

        if (journalAffected)
        {
            RecordJournalEvent(changeType, fullPath);
        }

        changes.Writer.TryWrite(0);
    }

    private void OnError(object sender, ErrorEventArgs args)
    {
        lock (stateLock)
        {
            needsJournalDiscovery = true;
            hadWatcherError = true;
        }

        changes.Writer.TryWrite(0);
    }

    private void RecordJournalEvent(WatcherChangeTypes changeType, string fullPath)
    {
        lock (stateLock)
        {
            if (
                changeType != WatcherChangeTypes.Changed
                || (changedJournalPath is not null && !PathsEqual(changedJournalPath, fullPath))
            )
            {
                needsJournalDiscovery = true;
            }
            else
            {
                changedJournalPath = fullPath;
            }
        }
    }

    private static bool PathsEqual(string first, string second) =>
        string.Equals(
            Path.GetFullPath(first),
            Path.GetFullPath(second),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
        );

    internal static bool IsRelevant(string name) => IsCompanionFile(name) || IsJournalFile(name);

    private static bool IsCompanionFile(string? name) =>
        name is not null
        && (
            name.Equals("Status.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Cargo.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NavRoute.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("ShipLocker.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Market.json", StringComparison.OrdinalIgnoreCase)
        );

    private static bool IsJournalFile(string? name) =>
        name is not null
        && name.StartsWith("Journal.", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
}
