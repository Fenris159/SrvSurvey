using System.Text.Json.Nodes;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Desktop.Configuration;

public sealed class ScreenshotProcessingSettingsStore
{
    private const string SettingsKey = "Screenshots";
    private const string SourceFolderKey = nameof(ScreenshotProcessingPreferences.SourceFolder);
    private const string TargetFolderKey = nameof(ScreenshotProcessingPreferences.TargetFolder);
    private readonly UiSettingsDocumentStore documentStore;

    public ScreenshotProcessingSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    internal string SettingsPath => documentStore.Path;

    public ScreenshotProcessingPreferences Load(string? journalDirectory = null) =>
        LoadWithFolderModes(journalDirectory).Preferences;

    internal (
        ScreenshotProcessingPreferences Preferences,
        bool AutomaticSource,
        bool AutomaticTarget
    ) LoadWithFolderModes(string? journalDirectory)
    {
        var defaults = ScreenshotProcessingPreferences.CreateDefaults(journalDirectory);
        return documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, SettingsKey);
            string? source = GetNonEmptyString(settings, SourceFolderKey);
            string? target = GetNonEmptyString(settings, TargetFolderKey);
            bool automaticSource = UsesAutomaticSource(settings);
            var preferences = new ScreenshotProcessingPreferences(
                UiSettingsJson.GetBool(settings, "Enabled", defaults.Enabled),
                UiSettingsJson.GetBool(settings, "AddBanner", defaults.AddBanner),
                UiSettingsJson.GetBool(settings, "DeleteOriginal", defaults.DeleteOriginal),
                UiSettingsJson.GetBool(settings, "UseGuardianAerialFolder", defaults.UseGuardianAerialFolder),
                automaticSource ? defaults.SourceFolder : source ?? defaults.SourceFolder,
                target ?? defaults.TargetFolder,
                UiSettingsJson.GetBool(settings, "RotateAlphaAerial", defaults.RotateAlphaAerial),
                GetBannerColor(settings?["BannerColor"], defaults.BannerColor),
                UiSettingsJson.GetBool(settings, "BannerLocalTime", defaults.BannerLocalTime),
                UiSettingsJson.GetDouble(settings, "AerialAltitudeAlpha", defaults.AerialAltitudeAlpha),
                UiSettingsJson.GetDouble(settings, "AerialAltitudeBeta", defaults.AerialAltitudeBeta),
                UiSettingsJson.GetDouble(settings, "AerialAltitudeGamma", defaults.AerialAltitudeGamma)
            )
            {
                ProcessSteamScreenshots = UiSettingsJson.GetBool(settings, "ProcessSteamScreenshots", false),
                SteamSourceFolder = GetNonEmptyString(settings, "SteamSourceFolder"),
            };
            return (preferences, automaticSource, target is null);
        });
    }

    internal string PinOutputFolder(string fallbackFolder)
    {
        string selected = fallbackFolder;
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateSection(root, SettingsKey);
            string? existing = GetNonEmptyString(settings, TargetFolderKey);
            selected = existing is not null && Path.IsPathFullyQualified(existing) ? existing : fallbackFolder;
            settings[TargetFolderKey] = selected;
        });
        return selected;
    }

    public void Save(
        ScreenshotProcessingPreferences preferences,
        string? journalDirectory = null,
        bool? useAutomaticSource = null,
        bool? useAutomaticTarget = null,
        bool preserveTargetFolder = false
    )
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var defaults = ScreenshotProcessingPreferences.CreateDefaults(journalDirectory);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, SettingsKey);
            settings["Enabled"] = preferences.Enabled;
            settings["ProcessSteamScreenshots"] = preferences.ProcessSteamScreenshots;
            settings["SteamSourceFolder"] = preferences.SteamSourceFolder;
            settings["AddBanner"] = preferences.AddBanner;
            settings["DeleteOriginal"] = preferences.DeleteOriginal;
            settings["UseGuardianAerialFolder"] = preferences.UseGuardianAerialFolder;
            bool automaticSource =
                useAutomaticSource
                ?? (UsesAutomaticSource(settings) && PathsEqual(preferences.SourceFolder, defaults.SourceFolder));
            settings["UseAutomaticSourceFolder"] = automaticSource;
            if (automaticSource)
            {
                settings.Remove(SourceFolderKey);
            }
            else
            {
                settings[SourceFolderKey] = preferences.SourceFolder;
            }
            if (!preserveTargetFolder)
            {
                SaveFolder(
                    settings,
                    TargetFolderKey,
                    preferences.TargetFolder,
                    defaults.TargetFolder,
                    useAutomaticTarget
                );
            }
            settings["RotateAlphaAerial"] = preferences.RotateAlphaAerial;
            settings["BannerColor"] = preferences.BannerColor;
            settings["BannerLocalTime"] = preferences.BannerLocalTime;
            settings["AerialAltitudeAlpha"] = preferences.AerialAltitudeAlpha;
            settings["AerialAltitudeBeta"] = preferences.AerialAltitudeBeta;
            settings["AerialAltitudeGamma"] = preferences.AerialAltitudeGamma;
        });
    }

    private static bool UsesAutomaticSource(JsonObject? settings)
    {
        if (UiSettingsJson.GetNullableBool(settings, "UseAutomaticSourceFolder") is { } automatic)
        {
            return automatic;
        }
        string? source = GetNonEmptyString(settings, SourceFolderKey);
        return source is null
            || PathsEqual(source, ScreenshotProcessingPreferences.CreateDefaults().SourceFolder)
            || PathsEqual(source, Path.Combine("Frontier Developments", "Elite Dangerous"));
    }

    private static bool PathsEqual(string first, string second) =>
        string.Equals(
            first,
            second,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
        );

    private static void SaveFolder(JsonObject settings, string name, string value, string defaultValue, bool? automatic)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        bool manual = automatic == false || (automatic is null && GetNonEmptyString(settings, name) is not null);
        if (!manual && string.Equals(value, defaultValue, comparison))
        {
            // Keep automatic folders linked to the journal instead of freezing today's derived path.
            settings.Remove(name);
        }
        else
        {
            settings[name] = value;
        }
    }

    private static string? GetNonEmptyString(JsonObject? root, string name)
    {
        string? value = UiSettingsJson.GetString(root, name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string GetBannerColor(JsonNode? value, string fallback)
    {
        if (value is JsonValue text && text.TryGetValue<string>(out string? color) && !string.IsNullOrWhiteSpace(color))
        {
            return color.Trim();
        }

        if (value is not JsonObject legacy)
        {
            return fallback;
        }

        byte? red = GetByte(legacy, "R");
        byte? green = GetByte(legacy, "G");
        byte? blue = GetByte(legacy, "B");
        return red is not null && green is not null && blue is not null
            ? $"#{red.Value:X2}{green.Value:X2}{blue.Value:X2}"
            : fallback;
    }

    private static byte? GetByte(JsonObject root, string name)
    {
        return
            root[name] is JsonValue value
            && value.TryGetValue<int>(out int result)
            && result is >= byte.MinValue and <= byte.MaxValue
            ? (byte)result
            : null;
    }
}

public sealed record ScreenshotProcessingPreferences(
    bool Enabled,
    bool AddBanner,
    bool DeleteOriginal,
    bool UseGuardianAerialFolder,
    string SourceFolder,
    string TargetFolder,
    bool RotateAlphaAerial,
    string BannerColor,
    bool BannerLocalTime,
    double AerialAltitudeAlpha,
    double AerialAltitudeBeta,
    double AerialAltitudeGamma
)
{
    public bool ProcessSteamScreenshots { get; init; }
    public string? SteamSourceFolder { get; init; }

    public static ScreenshotProcessingPreferences CreateDefaults(string? journalDirectory = null)
    {
        return CreateDefaults(
            journalDirectory,
            Environment.GetFolderPath(
                Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolderOption.DoNotVerify
            ),
            Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify
            )
        );
    }

    internal static ScreenshotProcessingPreferences CreateDefaults(
        string? journalDirectory,
        string picturesDirectory,
        string userProfileDirectory
    )
    {
        string pictures = Path.IsPathFullyQualified(picturesDirectory)
            ? picturesDirectory
            : Path.GetFullPath(Path.Combine(userProfileDirectory, "Pictures"));
        string source = JournalFolderLocator.ResolveScreenshotDirectory(journalDirectory, pictures);
        return new ScreenshotProcessingPreferences(
            false,
            true,
            false,
            true,
            source,
            Path.Combine(source, "converted"),
            true,
            "#FFFF00",
            false,
            1200,
            1550,
            1600
        );
    }
}
