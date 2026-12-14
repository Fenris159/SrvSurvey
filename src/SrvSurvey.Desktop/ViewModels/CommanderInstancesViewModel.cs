using System.Windows.Input;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class CommanderInstancesViewModel : WorkspaceObservable, IDisposable
{
    private readonly Func<Task<CommanderProfileCatalogResult>> loadProfilesAsync;
    private readonly ICommanderInstanceLauncher launcher;
    private readonly string journalDirectory;
    private readonly IGameWindowSwitcher gameWindowSwitcher;
    private readonly IEliteGameProcessDetector? gameProcessDetector;
    private readonly WorkspaceAsyncCommand launchCommand;
    private readonly WorkspaceAsyncCommand refreshCommand;
    private IReadOnlyList<CommanderProfileIdentity> catalogProfiles = [];
    private IReadOnlyList<string> catalogWarnings = [];
    private IReadOnlyList<CommanderInstanceOptionViewModel> commanders = [];
    private CommanderInstanceOptionViewModel? selectedCommander;
    private string? currentFrontierId;
    private string? currentCommanderName;
    private string statusMessage = "Commander profiles have not been scanned yet.";
    private bool isBusy;
    private int availableGameWindowCount;
    private bool profilesScanned;

    public CommanderInstancesViewModel(
        CommanderProfileCatalog catalog,
        ICommanderInstanceLauncher launcher,
        string journalDirectory,
        string? currentFrontierId = null,
        IGameWindowSwitcher? gameWindowSwitcher = null,
        IEliteGameProcessDetector? gameProcessDetector = null
    )
    {
        loadProfilesAsync = () => catalog.LoadAsync();
        this.launcher = launcher;
        this.journalDirectory = journalDirectory;
        this.gameWindowSwitcher = gameWindowSwitcher ?? GameWindowSwitcher.CreateCurrent();
        this.gameProcessDetector = gameProcessDetector;
        this.currentFrontierId = currentFrontierId;
        launchCommand = new WorkspaceAsyncCommand(LaunchSelectedAsync, CanLaunchSelected, preventReentrancy: false);
        refreshCommand = new WorkspaceAsyncCommand(RefreshAsync, () => !IsBusy, preventReentrancy: false);
        LaunchCommand = launchCommand;
        RefreshCommand = refreshCommand;
        SwitchWindowCommand = new WorkspaceCommand(() => _ = SwitchToNextGameWindow());
        RefreshGameWindowCount();
    }

    internal CommanderInstancesViewModel(
        CommanderProfileCatalog catalog,
        ICommanderInstanceLauncher launcher,
        string journalDirectory,
        string? currentFrontierId,
        IGameWindowSwitcher gameWindowSwitcher,
        Func<Task<CommanderProfileCatalogResult>> loadProfilesAsync,
        IEliteGameProcessDetector? gameProcessDetector = null
    )
        : this(catalog, launcher, journalDirectory, currentFrontierId, gameWindowSwitcher, gameProcessDetector)
    {
        this.loadProfilesAsync = loadProfilesAsync ?? throw new ArgumentNullException(nameof(loadProfilesAsync));
    }

    public IReadOnlyList<CommanderInstanceOptionViewModel> Commanders
    {
        get => commanders;
        private set
        {
            if (SetField(ref commanders, value))
            {
                OnPropertyChanged(nameof(HasAvailableCommanders));
            }
        }
    }

    public bool HasAvailableCommanders => Commanders.Count > 0;

    public CommanderInstanceOptionViewModel? SelectedCommander
    {
        get => selectedCommander;
        set
        {
            if (SetField(ref selectedCommander, value))
            {
                launchCommand.Refresh();
            }
        }
    }

    public string CurrentCommander
    {
        get
        {
            if (string.IsNullOrWhiteSpace(currentCommanderName))
            {
                return currentFrontierId ?? "Waiting for journal identity";
            }

            return string.IsNullOrWhiteSpace(currentFrontierId)
                ? currentCommanderName
                : $"{currentCommanderName} ({currentFrontierId})";
        }
    }

    public string MultiGameOverlayLabel =>
        $"~ {(!string.IsNullOrWhiteSpace(currentCommanderName)
            ? currentCommanderName
            : currentFrontierId ?? "?")} ~";

    public int AvailableGameWindowCount
    {
        get => availableGameWindowCount;
        private set
        {
            if (SetField(ref availableGameWindowCount, value))
            {
                OnPropertyChanged(nameof(HasMultipleGameWindows));
            }
        }
    }

    public bool HasMultipleGameWindows => AvailableGameWindowCount > 1;

    public bool IsGameWindowEnumerationAvailable => gameWindowSwitcher.IsAvailable;

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetField(ref isBusy, value))
            {
                launchCommand.Refresh();
                refreshCommand.Refresh();
            }
        }
    }

    public ICommand LaunchCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand SwitchWindowCommand { get; }

    public bool SwitchToNextGameWindow()
    {
        bool switched = gameWindowSwitcher.TryActivateNext();
        RefreshGameWindowCount();
        StatusMessage = switched
            ? "Focused the next Elite Dangerous window; overlays will follow it."
            : "No available Elite Dangerous window could be focused.";
        return switched;
    }

    public void RefreshGameWindowCount()
    {
        int windowCount = Math.Max(0, gameWindowSwitcher.GetAvailableWindowCount());
        int processCount = Math.Max(0, gameProcessDetector?.TryGetRunningProcessCount() ?? 0);
        AvailableGameWindowCount = Math.Max(windowCount, processCount);
    }

    public void Dispose()
    {
        gameWindowSwitcher.Dispose();
    }

    public void UpdateCurrent(string? frontierId, string? commanderName)
    {
        currentFrontierId = string.IsNullOrWhiteSpace(frontierId) ? currentFrontierId : frontierId.Trim();
        currentCommanderName = string.IsNullOrWhiteSpace(commanderName) ? currentCommanderName : commanderName.Trim();
        RebuildOptions();
        if (profilesScanned)
        {
            UpdateProfileStatus();
        }
        OnPropertyChanged(nameof(CurrentCommander));
        OnPropertyChanged(nameof(MultiGameOverlayLabel));
    }

    public Task RefreshAsync() => RefreshAsync(preloadedCatalog: null);

    internal async Task RefreshAsync(Task<CommanderProfileCatalogResult>? preloadedCatalog)
    {
        if (IsBusy)
        {
            return;
        }

        try
        {
            IsBusy = true;
            profilesScanned = false;
            CommanderProfileCatalogResult result = await (preloadedCatalog ?? loadProfilesAsync());
            catalogProfiles = result.Profiles;
            catalogWarnings = result.Warnings;
            profilesScanned = true;
            RebuildOptions();
            UpdateProfileStatus();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusMessage = "Commander profiles could not be scanned: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LaunchSelectedAsync()
    {
        if (!CanLaunchSelected() || SelectedCommander is not { } selected)
        {
            return;
        }

        try
        {
            IsBusy = true;
            await launcher.LaunchAsync(selected.FrontierId, GetJournalDirectory(selected));
            StatusMessage = $"Started another SrvSurvey instance for {selected.DisplayName}.";
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidOperationException
                        or System.ComponentModel.Win32Exception
            )
        {
            StatusMessage = "The additional SrvSurvey instance could not start: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanLaunchSelected()
    {
        return !IsBusy
            && SelectedCommander is not null
            && Directory.Exists(GetJournalDirectory(SelectedCommander))
            && !string.Equals(SelectedCommander.FrontierId, currentFrontierId, StringComparison.OrdinalIgnoreCase);
    }

    private string GetJournalDirectory(CommanderInstanceOptionViewModel commander) =>
        commander.JournalDirectory ?? journalDirectory;

    private void UpdateProfileStatus()
    {
        if (catalogWarnings.Count > 0)
        {
            StatusMessage =
                $"Found {catalogProfiles.Count:N0} commander profile(s). " + string.Join(" ", catalogWarnings);
        }
        else if (!Directory.Exists(journalDirectory))
        {
            StatusMessage =
                "The Elite journal folder is unavailable; configure it before launching another commander instance.";
        }
        else if (catalogProfiles.Count == 0)
        {
            StatusMessage = "No saved commander profiles were found. Import the original profile or start Elite once.";
        }
        else if (!HasAvailableCommanders)
        {
            StatusMessage = "Only the current commander profile is available.";
        }
        else
        {
            StatusMessage = $"Choose one of {Commanders.Count:N0} other commander profile(s) to launch.";
        }
    }

    private void RebuildOptions()
    {
        string? selectedFrontierId = SelectedCommander?.FrontierId;
        Commanders = catalogProfiles
            .Where(profile => !string.Equals(profile.FrontierId, currentFrontierId, StringComparison.OrdinalIgnoreCase))
            .Select(profile => new CommanderInstanceOptionViewModel(profile))
            .ToArray();
        SelectedCommander =
            Commanders.FirstOrDefault(option =>
                string.Equals(option.FrontierId, selectedFrontierId, StringComparison.OrdinalIgnoreCase)
            ) ?? (Commanders.Count > 0 ? Commanders[0] : null);
    }
}

public sealed class CommanderInstanceOptionViewModel(CommanderProfileIdentity identity)
{
    public string FrontierId { get; } = identity.FrontierId;

    public string CommanderName { get; } = identity.CommanderName;

    public string? JournalDirectory { get; } = identity.JournalDirectory;

    public string Modes =>
        (identity.HasLiveProfile, identity.HasLegacyProfile) switch
        {
            (true, true) => "Odyssey and legacy",
            (true, false) => "Odyssey",
            _ => "Legacy",
        };

    public string DisplayName => $"{CommanderName} ({FrontierId})";
}
