using System.ComponentModel;
using System.Diagnostics;

namespace SrvSurvey.Core.Journal;

/// <summary>Finds where a Mac keeps the Windows game: CrossOver, Steam, Whisky or the discontinued native client.</summary>
internal static class MacJournalFolders
{
    private static readonly string[] WhiskyContainers = ["com.isaacmarovitz.Whisky", "com.franke.Whisky"];
    private static readonly TimeSpan PreferenceTimeout = TimeSpan.FromSeconds(2);
    private static readonly Lazy<string?> ConfiguredCrossOverBottles = new(() =>
        OperatingSystem.IsMacOS() ? ReadCrossOverBottlePreference("/usr/bin/defaults") : null
    );

    /// <summary>The bottle folder chosen in CrossOver's settings, or null while it uses the standard one.</summary>
    public static string? CurrentCrossOverBottles => ConfiguredCrossOverBottles.Value;

    public static string ApplicationSupport(string home) => Path.Combine(home, "Library", "Application Support");

    public static string SteamRoot(string home) => Path.Combine(ApplicationSupport(home), "Steam");

    public static IReadOnlyList<string> CrossOverBottles(string home, string? configuredBottles)
    {
        string standard = Path.Combine(ApplicationSupport(home), "CrossOver", "Bottles");
        IReadOnlyList<string> roots = configuredBottles is null
            ? [standard]
            : [JournalFolderLocator.ExpandHome(configuredBottles, home), standard];
        return roots.SelectMany(EnumerateDirectoriesSafely).ToArray();
    }

    public static IReadOnlyList<string> WhiskyBottles(string home) =>
        WhiskyContainers
            .Select(container => Path.Combine(home, "Library", "Containers", container, "Bottles"))
            .SelectMany(EnumerateDirectoriesSafely)
            .ToArray();

    /// <summary>Finder hides the Library folder, so the folder picker opens beside the player's bottles instead.</summary>
    public static string? BrowseFolder(string home, string? configuredBottles) =>
        new[]
        {
            configuredBottles is null ? null : JournalFolderLocator.ExpandHome(configuredBottles, home),
            Path.Combine(ApplicationSupport(home), "CrossOver", "Bottles"),
            Path.Combine(SteamRoot(home), "steamapps", "compatdata"),
            ApplicationSupport(home),
        }.FirstOrDefault(Directory.Exists);

    internal static string? ReadCrossOverBottlePreference(string defaultsCommand)
    {
        try
        {
            using var process = Process.Start(
                new ProcessStartInfo(defaultsCommand, ["read", "com.codeweavers.CrossOver", "BottleDir"])
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                }
            );
            if (process is null || !process.WaitForExit(PreferenceTimeout))
            {
                return null;
            }

            string folder = process.StandardOutput.ReadToEnd().Trim();
            return folder.Length == 0 ? null : folder;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            // CrossOver's standard folder is still searched when its settings cannot be read.
            return null;
        }
    }

    private static string[] EnumerateDirectoriesSafely(string directory)
    {
        try
        {
            return Directory.Exists(directory) ? Directory.GetDirectories(directory) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
