using System.ComponentModel;
using System.Runtime.CompilerServices;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class ScreenshotProcessingViewModel : INotifyPropertyChanged
{
    private readonly ScreenshotProcessingSettingsStore settingsStore;
    private readonly IScreenshotProcessingService processingService;
    private ScreenshotProcessingDiagnostics diagnostics = new(null);
    private ScreenshotProcessingPreferences preferences;
    private string statusMessage;
    private string? journalDirectory;
    private bool automaticSource;
    private bool outputUninitialized;
    private bool outputPinPending;

    public ScreenshotProcessingViewModel(
        ScreenshotProcessingSettingsStore settingsStore,
        IScreenshotProcessingService? processingService = null,
        string? journalDirectory = null,
        string? pendingQueueDirectory = null,
        bool deferOutputInitialization = false,
        SteamScreenshotSource? steamScreenshotSource = null,
        TimeProvider? timeProvider = null
    )
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.processingService =
            processingService ?? new ScreenshotProcessingService(pendingQueueDirectory: pendingQueueDirectory);
        this.journalDirectory = journalDirectory;
        steamSource = steamScreenshotSource ?? new SteamScreenshotSource();
        steamClock = timeProvider ?? TimeProvider.System;
        bool automaticOutput;
        (preferences, automaticSource, automaticOutput) = settingsStore.LoadWithFolderModes(journalDirectory);
        statusMessage = CreateReadyStatus(preferences);
        RefreshSteamSource();
        outputUninitialized = automaticOutput || !Path.IsPathFullyQualified(preferences.TargetFolder);
        if (outputUninitialized)
        {
            preferences = preferences with
            {
                TargetFolder = ScreenshotProcessingPreferences.CreateDefaults(journalDirectory).TargetFolder,
            };
            if (!deferOutputInitialization)
            {
                InitializeOutputFolder();
            }
        }
    }

    internal bool IsGameWindowAvailable => processingService.IsGameWindowAvailable;

    public void UseDiagnosticLog(Action<string>? log)
    {
        diagnostics = new ScreenshotProcessingDiagnostics(log);
        diagnostics.WriteLoaded(
            settingsStore.SettingsPath,
            CreateSettingsDiagnostic(),
            processingService.PendingNativeCount,
            processingService.PendingSteamCount
        );
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void InitializeOutputFolder()
    {
        if (outputUninitialized)
        {
            outputUninitialized = false;
            outputPinPending = true;
            preferences = preferences with
            {
                TargetFolder = ScreenshotProcessingPreferences.CreateDefaults(journalDirectory).TargetFolder,
            };
        }
        if (!outputPinPending)
        {
            return;
        }
        try
        {
            preferences = preferences with { TargetFolder = settingsStore.PinOutputFolder(preferences.TargetFolder) };
            outputPinPending = false;
            StatusMessage = CreateReadyStatus(preferences);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusMessage =
                "The screenshot output folder is fixed for this session but could not be saved: " + exception.Message;
            diagnostics.WriteSaveFailed(ScreenshotProcessingDiagnostics.PinOutputFolderOperation, exception.Message);
        }
        OnPropertyChanged(nameof(TargetFolder));
    }

    public void UpdateJournalDirectory(string directory)
    {
        if (!string.Equals(journalDirectory, directory, PathComparison))
        {
            journalDirectory = directory;
            lastSteamScan = null;
            RefreshSteamSource();
            var defaults = ScreenshotProcessingPreferences.CreateDefaults(directory);
            ScreenshotProcessingPreferences updated = preferences with
            {
                SourceFolder = automaticSource ? defaults.SourceFolder : preferences.SourceFolder,
            };
            if (preferences != updated)
            {
                preferences = updated;
                OnPropertyChanged(nameof(SourceFolder));
                StatusMessage = CreateReadyStatus(preferences);
            }
        }
        InitializeOutputFolder();
    }

    public void SelectSourceFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        automaticSource = false;
        string next = folder.Trim();
        if (next == preferences.SourceFolder)
        {
            SavePreferences(nameof(SourceFolder));
        }
        else
        {
            SourceFolder = next;
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public bool Enabled
    {
        get => preferences.Enabled;
        set
        {
            if (value == preferences.Enabled)
            {
                return;
            }
            Update(preferences with { Enabled = value });
            OnPropertyChanged(nameof(SteamSourceDescription));
        }
    }

    public bool AddBanner
    {
        get => preferences.AddBanner;
        set => Update(preferences with { AddBanner = value });
    }

    public bool DeleteOriginal
    {
        get => preferences.DeleteOriginal;
        set => Update(preferences with { DeleteOriginal = value });
    }

    public bool UseGuardianAerialFolder
    {
        get => preferences.UseGuardianAerialFolder;
        set => Update(preferences with { UseGuardianAerialFolder = value });
    }

    public bool RotateAlphaAerial
    {
        get => preferences.RotateAlphaAerial;
        set => Update(preferences with { RotateAlphaAerial = value });
    }

    public string SourceFolder
    {
        get => preferences.SourceFolder;
        set
        {
            string next = value?.Trim() ?? string.Empty;
            if (next == preferences.SourceFolder)
            {
                return;
            }
            automaticSource = false;
            Update(preferences with { SourceFolder = next });
        }
    }

    public string TargetFolder
    {
        get => preferences.TargetFolder;
        set
        {
            string next = value?.Trim() ?? string.Empty;
            bool pinExplicitTarget = outputUninitialized;
            outputUninitialized = false;
            if (next == preferences.TargetFolder)
            {
                if (pinExplicitTarget)
                {
                    SavePreferences(nameof(TargetFolder));
                }
                return;
            }
            Update(preferences with { TargetFolder = next });
        }
    }

    public string BannerColor
    {
        get => preferences.BannerColor;
        set => Update(preferences with { BannerColor = value?.Trim() ?? string.Empty });
    }

    public bool BannerLocalTime
    {
        get => preferences.BannerLocalTime;
        set => Update(preferences with { BannerLocalTime = value });
    }

    public double AerialAltitudeAlpha
    {
        get => preferences.AerialAltitudeAlpha;
        set => Update(preferences with { AerialAltitudeAlpha = NormalizeAerialAltitude(value) });
    }

    public double AerialAltitudeBeta
    {
        get => preferences.AerialAltitudeBeta;
        set => Update(preferences with { AerialAltitudeBeta = NormalizeAerialAltitude(value) });
    }

    public double AerialAltitudeGamma
    {
        get => preferences.AerialAltitudeGamma;
        set => Update(preferences with { AerialAltitudeGamma = NormalizeAerialAltitude(value) });
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public async Task OpenOutputFolderAsync(Func<DirectoryInfo, Task<bool>> directoryLauncher)
    {
        ArgumentNullException.ThrowIfNull(directoryLauncher);
        try
        {
            Runtime.DesktopExternalEffectPolicy.ThrowIfDisabled();
            if (!Path.IsPathFullyQualified(TargetFolder))
            {
                throw new InvalidOperationException("The converted screenshot folder must be an absolute path.");
            }
            DirectoryInfo directory = Directory.CreateDirectory(TargetFolder);
            bool launched = await directoryLauncher(directory);
            StatusMessage = launched
                ? "Opened the converted screenshot folder."
                : "The converted screenshot folder could not be opened.";
        }
        catch (Exception exception)
            when (exception
                    is ArgumentException
                        or InvalidOperationException
                        or IOException
                        or NotSupportedException
                        or UnauthorizedAccessException
                        or System.Runtime.InteropServices.ExternalException
            )
        {
            StatusMessage = "The converted screenshot folder could not be opened: " + exception.Message;
        }
    }

    public bool ToggleBanner()
    {
        AddBanner = !AddBanner;
        StatusMessage = AddBanner ? "Screenshot data banners are enabled." : "Screenshot data banners are disabled.";
        return true;
    }

    public async Task<ScreenshotProcessingResult> ProcessJournalEventsAsync(
        IReadOnlyList<JournalEventEnvelope> journalEvents,
        string? commanderName,
        IReadOnlyDictionary<JournalEventEnvelope, ScreenshotGuardianContext>? guardianContexts = null,
        ScreenshotNavigationContext? navigationContext = null,
        string? frontierId = null,
        SteamScreenshotLiveSession? liveSession = null,
        CancellationToken cancellationToken = default
    )
    {
        if (outputPinPending)
        {
            InitializeOutputFolder();
        }
        if (!preferences.Enabled)
        {
            foreach (JournalEventEnvelope entry in journalEvents.Where(entry => entry.EventName == "Screenshot"))
            {
                diagnostics.WriteSkippedNative(
                    ScreenshotProcessingDiagnostics.DisabledReason,
                    ScreenshotProcessingService.GetEventFilename(entry),
                    preferences.Enabled
                );
            }
        }
        ScreenshotProcessingResult result =
            processingService.HasPendingWorkFor(preferences.ProcessSteamScreenshots)
            || journalEvents.Any(entry => entry.EventName == "Screenshot")
                ? await processingService.ProcessLiveAsync(
                    journalEvents,
                    preferences,
                    commanderName,
                    guardianContexts,
                    navigationContext,
                    cancellationToken
                )
                : ScreenshotProcessingResult.Empty;
        // A completed image should reach the overlay before a Steam history scan or another conversion starts.
        ScreenshotProcessingResult steam =
            result.Conversions.Count == 0
                ? await ProcessSteamScreenshotsAsync(frontierId, liveSession, cancellationToken)
                : ScreenshotProcessingResult.Empty;
        result = new(
            result.Conversions.Concat(steam.Conversions).ToArray(),
            result.Warnings.Concat(steam.Warnings).ToArray()
        )
        {
            PendingCount = processingService.PendingCount,
        };
        if (result.Conversions.Count == 0 && result.Warnings.Count == 0)
        {
            return result;
        }

        LogProcessingResult(result);
        string converted = result.Conversions.Count switch
        {
            0 => "No screenshots were converted.",
            1 => $"Saved screenshot: {result.Conversions[0].OutputPath}",
            _ => $"Saved {result.Conversions.Count:N0} screenshots.",
        };
        StatusMessage =
            result.Warnings.Count == 0
                ? converted
                : LocalizationCatalog.TranslateLabel(converted) + " " + string.Join(" ", result.Warnings);
        return result;
    }

    private void LogProcessingResult(ScreenshotProcessingResult result)
    {
        int pendingNative = processingService.PendingNativeCount;
        int pendingSteam = processingService.PendingSteamCount;
        HashSet<string>? conversionWarnings = null;
        foreach (ScreenshotConversion conversion in result.Conversions)
        {
            if (!string.IsNullOrWhiteSpace(conversion.Warning))
            {
                conversionWarnings ??= new HashSet<string>(StringComparer.Ordinal);
                conversionWarnings.Add(conversion.Warning);
            }
            diagnostics.WriteConversion(
                new ScreenshotConversionDiagnostic
                {
                    IsSteam = conversion.IsSteam,
                    SourcePath = conversion.SourcePath,
                    OutputPath = conversion.OutputPath,
                    IncludedBanner = conversion.IncludedBanner ?? preferences.AddBanner,
                    SourceDeleted = conversion.SourceDeleted,
                    AerialOutputPath = conversion.AerialOutputPath,
                    Warning = conversion.Warning,
                    PendingNative = pendingNative,
                    PendingSteam = pendingSteam,
                }
            );
        }
        foreach (
            string warning in result.Warnings.Where(warning =>
                conversionWarnings is null || !conversionWarnings.Contains(warning)
            )
        )
        {
            diagnostics.WriteWarning(warning);
        }
    }

    private ScreenshotSettingsDiagnostic CreateSettingsDiagnostic() =>
        new()
        {
            Enabled = preferences.Enabled,
            ProcessSteamScreenshots = preferences.ProcessSteamScreenshots,
            AddBanner = preferences.AddBanner,
            DeleteOriginal = preferences.DeleteOriginal,
            AutomaticSource = automaticSource,
            SourceFolder = preferences.SourceFolder,
            SteamSourceFolder = SteamSourceFolder,
            TargetFolder = preferences.TargetFolder,
        };

    private void Update(ScreenshotProcessingPreferences updated, [CallerMemberName] string? propertyName = null)
    {
        if (preferences == updated)
        {
            return;
        }

        preferences = updated;
        OnPropertyChanged(propertyName);
        SavePreferences(propertyName);
    }

    private void SavePreferences(string? changedProperty = null)
    {
        try
        {
            settingsStore.Save(
                preferences,
                journalDirectory,
                useAutomaticSource: automaticSource,
                useAutomaticTarget: false,
                preserveTargetFolder: outputUninitialized
            );
            outputPinPending = false;
            StatusMessage = CreateReadyStatus(preferences);
            if (changedProperty is not null)
            {
                diagnostics.WriteSettingsChanged(changedProperty, CreateSettingsDiagnostic());
            }
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusMessage =
                "The screenshot preference changed for this session but could not be saved: " + exception.Message;
            diagnostics.WriteSaveFailed(ScreenshotProcessingDiagnostics.SavePreferencesOperation, exception.Message);
        }
    }

    private static string CreateReadyStatus(ScreenshotProcessingPreferences preferences)
    {
        if (!preferences.Enabled)
        {
            return "Screenshot conversion is off.";
        }

        if (
            !preferences.ProcessSteamScreenshots
            && (!Path.IsPathFullyQualified(preferences.SourceFolder) || !Directory.Exists(preferences.SourceFolder))
        )
        {
            return "Choose an existing absolute screenshot source folder.";
        }

        if (!Path.IsPathFullyQualified(preferences.TargetFolder))
        {
            return "The converted screenshot folder must be an absolute path.";
        }

        return preferences.ProcessSteamScreenshots
            ? "Elite BMP and Steam JPEG screenshots will be converted to verified PNG files."
            : "New Elite BMP screenshots will be converted to verified PNG files.";
    }

    private static double NormalizeAerialAltitude(double value)
    {
        return double.IsFinite(value) ? Math.Clamp(value, 0, 5_000) : 0;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
