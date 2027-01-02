using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SrvSurvey.Core.Journal;

public sealed record JournalFolderResolution(string? SelectedPath, IReadOnlyList<string> CandidatePaths)
{
    public bool IsFound => SelectedPath is not null;

    public IReadOnlyList<string> AvailablePaths { get; init; } = SelectedPath is null ? [] : [SelectedPath];
}

public static class JournalFolderLocator
{
    public const string EnvironmentVariableName = "SRVSURVEY_JOURNAL_DIR";

    private const string LocalDirectoryName = ".local";
    private const string ShareDirectoryName = "share";
    private const string SteamDirectoryName = "Steam";
    private const string SteamAppsDirectoryName = "steamapps";
    private const string CompatDataDirectoryName = "compatdata";
    private const string WineDriveDirectoryName = "drive_c";
    private const string WineUsersDirectoryName = "users";
    private const string FlatpakSteamApplicationId = "com.valvesoftware.Steam";
    private const string BottlesDirectoryName = "bottles";

    private static readonly string[] JournalSegments = ["Saved Games", "Frontier Developments", "Elite Dangerous"];
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Uses the configured Wine profile's Pictures directory, with the platform's native Pictures as fallback.</summary>
    public static string ResolveScreenshotDirectory(string? journalDirectory, string picturesDirectory)
    {
        string fallback = Path.Combine(picturesDirectory, JournalSegments[1], JournalSegments[2]);
        string? path = journalDirectory?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return fallback;
        }
        DirectoryInfo journal;
        try
        {
            journal = new DirectoryInfo(path);
        }
        catch (ArgumentException)
        {
            return fallback;
        }
        DirectoryInfo? profile = journal.Parent?.Parent?.Parent;
        return
            string.Equals(journal.Name, JournalSegments[2], StringComparison.OrdinalIgnoreCase)
            && string.Equals(journal.Parent?.Name, JournalSegments[1], StringComparison.OrdinalIgnoreCase)
            && string.Equals(journal.Parent?.Parent?.Name, JournalSegments[0], StringComparison.OrdinalIgnoreCase)
            && string.Equals(profile?.Parent?.Name, WineUsersDirectoryName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(profile?.Parent?.Parent?.Name, WineDriveDirectoryName, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(profile!.FullName, "Pictures", JournalSegments[1], JournalSegments[2])
            : fallback;
    }

    public static JournalFolderResolution ResolveCurrent(string? configuredPath = null)
    {
        return ResolveCurrentWithSettings(configuredPath is null ? [] : [configuredPath], null);
    }

    public static JournalFolderResolution ResolveCurrentWithSettings(
        IReadOnlyList<string> configuredPaths,
        string? commandLineOverride
    )
    {
        ArgumentNullException.ThrowIfNull(configuredPaths);
        DesktopPlatform platform = GetCurrentPlatform();

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        bool hasOverride = !string.IsNullOrWhiteSpace(commandLineOverride);
        return ResolveWithSettings(
            hasOverride ? [commandLineOverride!] : configuredPaths,
            Environment.GetEnvironmentVariable(EnvironmentVariableName),
            userProfile,
            platform,
            Directory.Exists,
            hasOverride || string.IsNullOrWhiteSpace(userProfile) ? null : GetPlatformCandidates(userProfile, platform),
            exclusiveConfiguredPath: hasOverride
        );
    }

    public static JournalFolderResolution Resolve(
        string? configuredPath,
        string? environmentPath,
        string? userProfile,
        DesktopPlatform platform,
        Func<string, bool> directoryExists,
        IReadOnlyList<string>? platformCandidates = null
    ) =>
        ResolveWithSettings(
            configuredPath is null ? [] : [configuredPath],
            environmentPath,
            userProfile,
            platform,
            directoryExists,
            platformCandidates
        );

    public static JournalFolderResolution ResolveWithSettings(
        IReadOnlyList<string> configuredPaths,
        string? environmentPath,
        string? userProfile,
        DesktopPlatform platform,
        Func<string, bool> directoryExists,
        IReadOnlyList<string>? platformCandidates = null,
        bool exclusiveConfiguredPath = false
    )
    {
        ArgumentNullException.ThrowIfNull(configuredPaths);
        ArgumentNullException.ThrowIfNull(directoryExists);

        // Mac disks normally ignore letter case too, so two spellings of a bottle's name are one folder.
        StringComparer comparer = platform is DesktopPlatform.Windows or DesktopPlatform.MacOS
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var candidates = new List<string>();
        var seen = new HashSet<string>(comparer);

        foreach (string path in configuredPaths)
        {
            AddResolvedCandidate(path, candidates, seen);
        }

        if (!exclusiveConfiguredPath)
        {
            AddResolvedCandidate(environmentPath, candidates, seen);

            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                foreach (string candidate in platformCandidates ?? GetPlatformDefaults(userProfile.Trim(), platform))
                {
                    AddResolvedCandidate(candidate, candidates, seen);
                }
            }
        }

        string[] available = exclusiveConfiguredPath
            ? candidates.Take(1).Where(directoryExists).ToArray()
            : candidates.Where(directoryExists).ToArray();
        return new JournalFolderResolution(available.FirstOrDefault(), candidates.AsReadOnly())
        {
            AvailablePaths = available,
        };
    }

    private static void AddResolvedCandidate(string? path, List<string> candidates, HashSet<string> seen)
    {
        string? candidate = path?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(candidate) && seen.Add(candidate))
        {
            candidates.Add(candidate);
        }
    }

    public static IReadOnlyList<string> GetPlatformDefaults(string userProfile, DesktopPlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userProfile);

        if (platform == DesktopPlatform.Windows)
        {
            return [Join(DesktopPlatform.Windows, userProfile, JournalSegments)];
        }

        if (platform == DesktopPlatform.MacOS)
        {
            string[] applicationSupport = ["Library", "Application Support"];
            return
            [
                Join(
                    platform,
                    userProfile,
                    [
                        .. applicationSupport,
                        "CrossOver",
                        "Bottles",
                        JournalSegments[2],
                        WineDriveDirectoryName,
                        WineUsersDirectoryName,
                        "crossover",
                        .. JournalSegments,
                    ]
                ),
                Join(
                    platform,
                    userProfile,
                    [
                        .. applicationSupport,
                        SteamDirectoryName,
                        SteamAppsDirectoryName,
                        CompatDataDirectoryName,
                        "359320",
                        "pfx",
                        WineDriveDirectoryName,
                        WineUsersDirectoryName,
                        "steamuser",
                        .. JournalSegments,
                    ]
                ),
                Join(platform, userProfile, [.. applicationSupport, JournalSegments[1], JournalSegments[2]]),
            ];
        }

        if (platform != DesktopPlatform.Linux)
        {
            return [];
        }

        string[] protonJournalSegments =
        [
            SteamAppsDirectoryName,
            CompatDataDirectoryName,
            "359320",
            "pfx",
            WineDriveDirectoryName,
            WineUsersDirectoryName,
            "steamuser",
            .. JournalSegments,
        ];

        return
        [
            Join(DesktopPlatform.Linux, userProfile, [".steam", "steam", .. protonJournalSegments]),
            Join(
                DesktopPlatform.Linux,
                userProfile,
                [LocalDirectoryName, ShareDirectoryName, SteamDirectoryName, .. protonJournalSegments]
            ),
            Join(
                DesktopPlatform.Linux,
                userProfile,
                [
                    ".var",
                    "app",
                    FlatpakSteamApplicationId,
                    LocalDirectoryName,
                    ShareDirectoryName,
                    SteamDirectoryName,
                    .. protonJournalSegments,
                ]
            ),
            Join(
                DesktopPlatform.Linux,
                userProfile,
                [".var", "app", FlatpakSteamApplicationId, "data", SteamDirectoryName, .. protonJournalSegments]
            ),
        ];
    }

    public static IReadOnlyList<string> GetPlatformCandidates(string userProfile, DesktopPlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userProfile);
        if (platform == DesktopPlatform.MacOS)
        {
            return GetMacCandidates(userProfile, MacJournalFolders.CurrentCrossOverBottles);
        }

        StringComparer comparer =
            platform == DesktopPlatform.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var candidates = new List<string>();
        var seen = new HashSet<string>(comparer);

        foreach (string candidate in GetPlatformDefaults(userProfile, platform))
        {
            AddCandidate(candidate);
        }

        if (platform != DesktopPlatform.Linux)
        {
            return candidates;
        }

        string home = Path.GetFullPath(userProfile);
        DiscoverGamePrefixJournalDirectories(Path.Combine(home, "Games"), AddCandidate);
        foreach ((string Path, int MaximumDepth) root in GetLinuxPrefixRoots(home))
        {
            DiscoverJournalDirectories(root.Path, root.MaximumDepth, AddCandidate);
        }

        foreach (string? prefix in ReadHeroicPrefixes(home).Concat(ReadLutrisPrefixes(home)))
        {
            DiscoverJournalDirectories(prefix, maximumDepth: 2, AddCandidate);
        }

        foreach (string steamLibrary in GetSteamLibraryRoots(home))
        {
            DiscoverJournalDirectories(
                Path.Combine(steamLibrary, SteamAppsDirectoryName, CompatDataDirectoryName),
                maximumDepth: 3,
                AddCandidate
            );
        }

        return candidates;

        void AddCandidate(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string normalized = Directory.Exists(path) ? Path.GetFullPath(path) : path;
            if (seen.Add(normalized))
            {
                candidates.Add(normalized);
            }
        }
    }

    /// <summary>Lists every journal folder on a Mac with the one the game wrote to last first, then the usual places.</summary>
    internal static IReadOnlyList<string> GetMacCandidates(string userProfile, string? configuredBottles)
    {
        string home = Path.GetFullPath(userProfile);
        IReadOnlyList<string> defaults = GetPlatformDefaults(home, DesktopPlatform.MacOS);
        string retiredMacClient = defaults[^1];
        var found = new HashSet<string>(defaults.Where(Directory.Exists), StringComparer.OrdinalIgnoreCase);
        DiscoverIn(MacJournalFolders.CrossOverBottles(home, configuredBottles), maximumDepth: 1);
        DiscoverIn([Path.Combine(home, ".wine")], maximumDepth: 1);
        DiscoverGamePrefixJournalDirectories(Path.Combine(home, "Games"), path => found.Add(path));
        DiscoverIn(ReadHeroicPrefixes(home), maximumDepth: 2);
        DiscoverIn(
            GetSteamLibraryRoots(home)
                .Select(library => Path.Combine(library, SteamAppsDirectoryName, CompatDataDirectoryName)),
            maximumDepth: 3
        );
        if (!found.Any(path => path != retiredMacClient && GetLatestJournalWriteTimeUtc(path) > DateTime.MinValue))
        {
            // macOS asks the player for permission before another app may look inside Whisky's container.
            DiscoverIn(MacJournalFolders.WhiskyBottles(home), maximumDepth: 1);
        }

        return
        [
            .. found.OrderByDescending(GetLatestJournalWriteTimeUtc),
            .. defaults.Where(path => !found.Contains(path)),
        ];

        void DiscoverIn(IEnumerable<string> prefixes, int maximumDepth)
        {
            foreach (string prefix in prefixes)
            {
                DiscoverJournalDirectories(prefix, maximumDepth, path => found.Add(path));
            }
        }
    }

    /// <summary>When the game last wrote to a journal in this folder, or the earliest date when it holds none.</summary>
    public static DateTime GetLatestJournalWriteTimeUtc(string directory)
    {
        try
        {
            return Directory
                .EnumerateFiles(directory, "Journal.*.log", SearchOption.TopDirectoryOnly)
                .Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>Suggests where the journal folder picker should open, or null to keep the system's choice.</summary>
    public static string? GetBrowseFolder() =>
        GetCurrentPlatform() == DesktopPlatform.MacOS
            ? MacJournalFolders.BrowseFolder(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                MacJournalFolders.CurrentCrossOverBottles
            )
            : null;

    private static IEnumerable<(string Path, int MaximumDepth)> GetLinuxPrefixRoots(string home)
    {
        yield return (Path.Combine(home, ".wine"), 2);
        yield return (
            Path.Combine(home, LocalDirectoryName, ShareDirectoryName, BottlesDirectoryName, BottlesDirectoryName),
            3
        );
        yield return (
            Path.Combine(
                home,
                ".var",
                "app",
                "com.usebottles.bottles",
                "data",
                BottlesDirectoryName,
                BottlesDirectoryName
            ),
            3
        );
    }

    private static void DiscoverGamePrefixJournalDirectories(string gamesRoot, Action<string> addCandidate) =>
        DiscoverGamePrefixDirectories(
            gamesRoot,
            (prefix, depth) => DiscoverJournalDirectories(prefix, depth, addCandidate)
        );

    private static void DiscoverGamePrefixDirectories(string gamesRoot, Action<string, int> discover)
    {
        if (!Directory.Exists(gamesRoot))
        {
            return;
        }

        try
        {
            foreach (string prefix in Directory.EnumerateDirectories(gamesRoot))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(prefix);
                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        discover(prefix, 5);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Continue with the remaining launcher prefixes.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The Games root itself is unavailable or changed while it was enumerated.
        }
    }

    internal static IReadOnlyList<string> GetWineUserDirectories(
        string userProfile,
        Func<string, string?> getEnvironmentVariable
    )
    {
        string home = Path.GetFullPath(userProfile);
        var users = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string Path, int MaximumDepth) root in GetLinuxPrefixRoots(home))
        {
            DiscoverWineUserDirectories(root.Path, root.MaximumDepth, path => users.Add(path));
        }
        DiscoverGamePrefixDirectories(
            Path.Combine(home, "Games"),
            (prefix, depth) => DiscoverWineUserDirectories(prefix, depth, path => users.Add(path))
        );
        foreach (string prefix in ReadHeroicPrefixes(home).Concat(ReadLutrisPrefixes(home)))
        {
            DiscoverWineUserDirectories(prefix, 2, path => users.Add(path));
        }
        foreach (string library in GetSteamLibraryRoots(home))
        {
            DiscoverWineUserDirectories(
                Path.Combine(library, SteamAppsDirectoryName, CompatDataDirectoryName),
                3,
                path => users.Add(path)
            );
        }
        foreach (string variable in new[] { "WINEPREFIX", "STEAM_COMPAT_DATA_PATH" })
        {
            string? prefix = getEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                DiscoverWineUserDirectories(ExpandHome(prefix, home), 2, path => users.Add(path));
            }
        }
        return users.Order(StringComparer.Ordinal).ToArray();
    }

    private static void DiscoverJournalDirectories(string root, int maximumDepth, Action<string> addCandidate) =>
        DiscoverWineUserDirectories(
            root,
            maximumDepth,
            user =>
            {
                string journal = Path.Combine(user, JournalSegments[0], JournalSegments[1], JournalSegments[2]);
                if (Directory.Exists(journal))
                {
                    addCandidate(journal);
                }
            }
        );

    internal static void DiscoverWineUserDirectories(string root, int maximumDepth, Action<string> addCandidate)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        const int maximumDirectories = 4096;
        var pending = new Stack<(string Path, int Depth)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        pending.Push((Path.GetFullPath(root), 0));
        while (pending.Count > 0 && visited.Count < maximumDirectories)
        {
            (string Path, int Depth) current = pending.Pop();
            if (!visited.Add(current.Path))
            {
                continue;
            }

            if (Path.GetFileName(current.Path).Equals(WineDriveDirectoryName, StringComparison.OrdinalIgnoreCase))
            {
                AddWineUserDirectories(current.Path, addCandidate);
                continue;
            }

            if (current.Depth >= maximumDepth)
            {
                continue;
            }

            AddChildDirectories(pending, current.Path, current.Depth + 1);
        }
    }

    private static void AddChildDirectories(Stack<(string Path, int Depth)> pending, string path, int depth)
    {
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(path))
            {
                FileAttributes attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) == 0)
                {
                    pending.Push((directory, depth));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // One inaccessible launcher prefix must not block other candidates.
        }
    }

    private static void AddWineUserDirectories(string driveC, Action<string> addCandidate)
    {
        string users = Path.Combine(driveC, WineUsersDirectoryName);
        if (!Directory.Exists(users))
        {
            return;
        }

        try
        {
            foreach (string user in Directory.EnumerateDirectories(users))
            {
                addCandidate(user);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Continue with candidates discovered from other launcher roots.
        }
    }

    private static IEnumerable<string> ReadHeroicPrefixes(string home)
    {
        string[] configRoots = new[]
        {
            Path.Combine(home, ".config", "heroic", "GamesConfig"),
            Path.Combine(home, ".var", "app", "com.heroicgameslauncher.hgl", "config", "heroic", "GamesConfig"),
            Path.Combine(MacJournalFolders.ApplicationSupport(home), "heroic", "GamesConfig"),
        };

        foreach (string? configRoot in configRoots)
        {
            foreach (string path in EnumerateFilesSafely(configRoot, "*.json"))
            {
                string[] prefixes;
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(path));
                    prefixes = FindJsonStrings(document.RootElement, "winePrefix").ToArray();
                }
                catch (Exception exception)
                    when (exception is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Malformed launcher metadata is ignored like an unavailable prefix.
                    continue;
                }

                foreach (string prefix in prefixes)
                {
                    string expanded = ExpandHome(prefix, home);
                    if (!string.IsNullOrWhiteSpace(expanded))
                    {
                        yield return expanded;
                    }
                }
            }
        }
    }

    private static IEnumerable<string> FindJsonStrings(JsonElement element, string propertyName)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (string value in FindJsonObjectStrings(element, propertyName))
            {
                yield return value;
            }

            yield break;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (JsonElement item in element.EnumerateArray())
        {
            foreach (string nested in FindJsonStrings(item, propertyName))
            {
                yield return nested;
            }
        }
    }

    private static IEnumerable<string> FindJsonObjectStrings(JsonElement element, string propertyName)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (
                property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String
                && property.Value.GetString() is { } value
            )
            {
                yield return value;
            }

            foreach (string nested in FindJsonStrings(property.Value, propertyName))
            {
                yield return nested;
            }
        }
    }

    private static IEnumerable<string> ReadLutrisPrefixes(string home)
    {
        string[] configRoots = new[]
        {
            Path.Combine(home, ".config", "lutris", "games"),
            Path.Combine(home, LocalDirectoryName, ShareDirectoryName, "lutris", "games"),
            Path.Combine(home, ".var", "app", "net.lutris.Lutris", "config", "lutris", "games"),
        };
        foreach (string? configRoot in configRoots)
        {
            foreach (
                string? path in EnumerateFilesSafely(configRoot, "*.yml")
                    .Concat(EnumerateFilesSafely(configRoot, "*.yaml"))
            )
            {
                if (!TryReadAllLines(path, out IReadOnlyList<string> lines))
                {
                    continue;
                }

                foreach (string line in lines)
                {
                    if (TryGetLutrisPrefix(line, home, out string expanded))
                    {
                        yield return expanded;
                    }
                }
            }
        }
    }

    private static bool TryReadAllLines(string path, out IReadOnlyList<string> lines)
    {
        try
        {
            lines = File.ReadLines(path).ToArray();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            lines = [];
            return false;
        }
    }

    private static bool TryGetLutrisPrefix(string line, string home, out string expanded)
    {
        Match match = Regex.Match(
            line,
            "^\\s*prefix:\\s*(?<path>.+?)\\s*$",
            RegexOptions.CultureInvariant,
            RegexTimeout
        );
        if (!match.Success)
        {
            expanded = string.Empty;
            return false;
        }

        string prefix = match.Groups["path"].Value.Trim().Trim('\'', '"');
        expanded = ExpandHome(prefix, home);
        return !string.IsNullOrWhiteSpace(expanded);
    }

    private static IEnumerable<string> GetSteamLibraryRoots(string home)
    {
        string[] steamRoots = new[]
        {
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, LocalDirectoryName, ShareDirectoryName, SteamDirectoryName),
            Path.Combine(
                home,
                ".var",
                "app",
                FlatpakSteamApplicationId,
                LocalDirectoryName,
                ShareDirectoryName,
                SteamDirectoryName
            ),
            Path.Combine(home, ".var", "app", FlatpakSteamApplicationId, "data", SteamDirectoryName),
            MacJournalFolders.SteamRoot(home),
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? steamRoot in steamRoots)
        {
            if (seen.Add(steamRoot))
            {
                yield return steamRoot;
            }

            string libraryFile = Path.Combine(steamRoot, SteamAppsDirectoryName, "libraryfolders.vdf");
            string text;
            try
            {
                text = File.ReadAllText(libraryFile);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (
                Match match in Regex.Matches(
                    text,
                    "\\\"path\\\"\\s+\\\"(?<path>(?:\\\\\\\\|[^\\\"])*)\\\"",
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                    RegexTimeout
                )
            )
            {
                string path = match.Groups["path"].Value.Replace("\\\\", "\\", StringComparison.Ordinal);
                string expanded = ExpandHome(path, home);
                if (!string.IsNullOrWhiteSpace(expanded) && seen.Add(expanded))
                {
                    yield return expanded;
                }
            }
        }
    }

    private static string[] EnumerateFilesSafely(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static string ExpandHome(string path, string home)
    {
        string value = path.Trim();
        if (value.Equals("~", StringComparison.Ordinal))
        {
            return home;
        }

        if (value.StartsWith("~/", StringComparison.Ordinal))
        {
            return Path.Combine(home, value[2..]);
        }

        return value
            .Replace("${HOME}", home, StringComparison.Ordinal)
            .Replace("$HOME", home, StringComparison.Ordinal);
    }

    private static DesktopPlatform GetCurrentPlatform()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return DesktopPlatform.Windows;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return DesktopPlatform.Linux;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return DesktopPlatform.MacOS;
        }

        return DesktopPlatform.Other;
    }

    private static string Join(DesktopPlatform platform, string root, IReadOnlyList<string> segments)
    {
        char separator = platform == DesktopPlatform.Windows ? '\\' : '/';
        string trimmedRoot = root.TrimEnd('\\', '/');
        return $"{trimmedRoot}{separator}{string.Join(separator, segments)}";
    }
}
