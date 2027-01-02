using System.Text.Json;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Tests.Journal;

public sealed class MacJournalFoldersTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(), $"SrvSurvey-mac-journals-{Guid.NewGuid():N}");

    [Fact]
    public void CandidatesCoverEveryWayTheGameRunsOnAMac()
    {
        string crossOver = CreateJournals("Library/Application Support/CrossOver/Bottles/My games", "crossover");
        string steam = CreateJournals("Library/Application Support/Steam/steamapps/compatdata/359320/pfx", "steamuser");
        string wine = CreateJournals(".wine", "cmdr");
        string heroic = CreateJournals("Games/Heroic/Prefixes/default/Elite Dangerous", "cmdr");
        string external = CreateJournals("External/Elite bottle", "cmdr");
        string heroicSettings = CreateFolder("Library/Application Support/heroic/GamesConfig");
        File.WriteAllText(
            Path.Combine(heroicSettings, "elite.json"),
            JsonSerializer.Serialize(
                new { elite = new { winePrefix = Path.GetFullPath(Path.Combine(home, "External/Elite bottle")) } }
            )
        );

        IReadOnlyList<string> candidates = JournalFolderLocator.GetMacCandidates(home, configuredBottles: null);

        Assert.All([crossOver, steam, wine, heroic, external], path => Assert.Contains(path, Normalized(candidates)));
    }

    [Fact]
    public void AGameInstalledOnAnotherSteamDriveIsFound()
    {
        string game = CreateJournals("External/SteamLibrary/steamapps/compatdata/359320/pfx", "steamuser");
        string library = Path.Combine(home, "External", "SteamLibrary").Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(CreateFolder("Library/Application Support/Steam/steamapps"), "libraryfolders.vdf"),
            $"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{library}\" }} }}"
        );

        Assert.Contains(game, Normalized(JournalFolderLocator.GetMacCandidates(home, configuredBottles: null)));
    }

    [Fact]
    public void TheUsualPlacesAreStillListedBeforeTheGameHasRun()
    {
        Assert.Equal(
            Normalized(JournalFolderLocator.GetPlatformDefaults(home, DesktopPlatform.MacOS)),
            Normalized(JournalFolderLocator.GetMacCandidates(home, configuredBottles: null))
        );
    }

    [Fact]
    public void TheFolderTheGameWroteToLastComesFirst()
    {
        string retired = CreateJournals("Library/Application Support/CrossOver/Bottles/Old", "crossover");
        string current = CreateJournals("Library/Application Support/CrossOver/Bottles/New", "crossover");
        string native = CreateFolder("Library/Application Support/Frontier Developments/Elite Dangerous");
        WriteJournal(native, new DateTime(2018, 9, 12, 0, 0, 0, DateTimeKind.Utc));
        WriteJournal(retired, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        WriteJournal(current, new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc));
        // Finder leaves a settings file behind, so an old folder can look newer than the one in use.
        Directory.SetLastWriteTimeUtc(retired, new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(current, new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc));

        IReadOnlyList<string> candidates = JournalFolderLocator.GetMacCandidates(home, configuredBottles: null);

        Assert.Equal([current, retired, native], Normalized(candidates).Take(3));
    }

    [Fact]
    public void ABottleNamedWithOtherCapitalLettersIsListedOnce()
    {
        if (OperatingSystem.IsWindows())
        {
            // The Mac defaults use / while Windows lists folders with \, so the two never match there.
            return;
        }

        string bottle = CreateJournals("Library/Application Support/CrossOver/Bottles/elite dangerous", "crossover");

        string[] candidates = Normalized(JournalFolderLocator.GetMacCandidates(home, configuredBottles: null));
        JournalFolderResolution resolution = JournalFolderLocator.ResolveWithSettings(
            [bottle],
            environmentPath: null,
            home,
            DesktopPlatform.MacOS,
            _ => true,
            JournalFolderLocator.GetPlatformDefaults(home, DesktopPlatform.MacOS)
        );

        Assert.Single(candidates, path => path.Equals(bottle, StringComparison.OrdinalIgnoreCase));
        Assert.Single(resolution.AvailablePaths, path => path.Equals(bottle, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ABottleFolderMovedInCrossOverIsSearchedAsWellAsTheStandardOne()
    {
        string moved = CreateJournals("Drives/Games SSD/Bottles/Elite", "crossover");
        string standard = CreateJournals("Library/Application Support/CrossOver/Bottles/Elite", "crossover");

        IReadOnlyList<string> candidates = JournalFolderLocator.GetMacCandidates(home, "~/Drives/Games SSD/Bottles");

        Assert.Contains(moved, Normalized(candidates));
        Assert.Contains(standard, Normalized(candidates));
        Assert.DoesNotContain(moved, Normalized(JournalFolderLocator.GetMacCandidates(home, configuredBottles: null)));
    }

    [Theory]
    [InlineData("com.isaacmarovitz.Whisky")]
    [InlineData("com.franke.Whisky")]
    public void WhiskyIsSearchedOnlyWhenNothingElseHoldsJournals(string container)
    {
        string whisky = CreateJournals($"Library/Containers/{container}/Bottles/Elite", "crossover");
        Assert.Contains(whisky, Normalized(JournalFolderLocator.GetMacCandidates(home, configuredBottles: null)));

        WriteJournal(
            CreateFolder("Library/Application Support/Frontier Developments/Elite Dangerous"),
            new DateTime(2018, 9, 12, 0, 0, 0, DateTimeKind.Utc)
        );
        string crossOver = CreateJournals("Library/Application Support/CrossOver/Bottles/Elite", "crossover");
        Assert.Contains(whisky, Normalized(JournalFolderLocator.GetMacCandidates(home, configuredBottles: null)));

        WriteJournal(crossOver, new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc));

        Assert.DoesNotContain(whisky, Normalized(JournalFolderLocator.GetMacCandidates(home, configuredBottles: null)));
    }

    [Fact]
    public void ThePickerOpensBesideThePlayersBottles()
    {
        Assert.Null(MacJournalFolders.BrowseFolder(home, configuredBottles: null));

        string applicationSupport = CreateFolder("Library/Application Support");
        Assert.Equal(applicationSupport, MacJournalFolders.BrowseFolder(home, configuredBottles: null));

        string steam = CreateFolder("Library/Application Support/Steam/steamapps/compatdata");
        Assert.Equal(steam, MacJournalFolders.BrowseFolder(home, configuredBottles: null));

        string crossOver = CreateFolder("Library/Application Support/CrossOver/Bottles");
        Assert.Equal(crossOver, MacJournalFolders.BrowseFolder(home, configuredBottles: null));

        string moved = CreateFolder("Drives/Bottles");
        Assert.Equal(moved, MacJournalFolders.BrowseFolder(home, moved));
        Assert.Equal(moved, Path.GetFullPath(MacJournalFolders.BrowseFolder(home, "~/Drives/Bottles")!));
    }

    [Fact]
    public void JournalDiscoveryUsesTheMacSearch()
    {
        string journals = CreateJournals("Library/Application Support/CrossOver/Bottles/Any name", "crossover");

        Assert.Contains(journals, Normalized(JournalFolderLocator.GetPlatformCandidates(home, DesktopPlatform.MacOS)));
    }

    [Fact]
    public void OnlyAMacSuggestsWhereThePickerOpens()
    {
        Assert.Equal(OperatingSystem.IsMacOS(), JournalFolderLocator.GetBrowseFolder() is not null);
    }

    [Fact]
    public void AMissingPreferenceCommandKeepsTheStandardBottleFolder()
    {
        Assert.Null(MacJournalFolders.ReadCrossOverBottlePreference(Path.Combine(home, "missing-defaults")));
    }

    [Fact]
    public void TheCrossOverPreferenceIsReadFromItsOwnDomain()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // echo repeats the arguments it was given, which shows what the preference command is asked for.
        Assert.Equal(
            "read com.codeweavers.CrossOver BottleDir",
            MacJournalFolders.ReadCrossOverBottlePreference("/bin/echo")
        );
        Assert.Null(MacJournalFolders.ReadCrossOverBottlePreference("/usr/bin/false"));
    }

    public void Dispose()
    {
        if (Directory.Exists(home))
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static string[] Normalized(IEnumerable<string> paths) => paths.Select(Path.GetFullPath).ToArray();

    private static void WriteJournal(string folder, DateTime writtenAt)
    {
        string journal = Path.Combine(folder, "Journal.2026-12-31T000000.01.log");
        File.WriteAllText(journal, "{}");
        File.SetLastWriteTimeUtc(journal, writtenAt);
    }

    private string CreateJournals(string prefix, string user) =>
        CreateFolder($"{prefix}/drive_c/users/{user}/Saved Games/Frontier Developments/Elite Dangerous");

    private string CreateFolder(string relativePath) =>
        Directory.CreateDirectory(Path.GetFullPath(Path.Combine(home, relativePath))).FullName;
}
