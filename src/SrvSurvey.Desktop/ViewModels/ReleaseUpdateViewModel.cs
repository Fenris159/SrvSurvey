using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using SrvSurvey.Core.Updates;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class ReleaseUpdateViewModel : INotifyPropertyChanged
{
    private readonly IReleaseUpdateService service;
    private readonly ReleaseVersion currentVersion;
    private readonly ReleaseUpdateSettingsStore? settingsStore;
    private readonly AsyncCommand checkCommand;
    private readonly AsyncCommand openReleaseCommand;
    private readonly AsyncCommand installCommand;
    private readonly AsyncCommand dismissNotificationCommand;
    private readonly AsyncCommand openUpdateDiagnosticsCommand;
    private Func<Uri, Task<bool>>? uriLauncher;
    private Action? diagnosticsNavigator;
    private IReleaseInstallationWorkflow? installationWorkflow;
    private Uri? releaseUri;
    private CrossPlatformReleasePackage? releasePackage;
    private ReleaseVersion? releaseVersion;
    private string releaseNotes = string.Empty;
    private ReleaseVersion? dismissedReleaseVersion;
    private string latestVersion = "Not checked";
    private string statusMessage = "Update status has not been checked.";
    private string installProgressText = string.Empty;
    private string? previousInstallationOutcomeMessage;
    private bool isChecking;
    private bool hasCompletedCheck;
    private bool hasAttemptedCheck;
    private bool isUpdateAvailable;
    private bool isInstalling;
    private bool installConfirmed;
    private bool useDevelopmentReleases;
    private bool recheckRequested;
    private double installProgressPercent;
    private Task? activeCheckTask;
    private Task<ReleaseUpdateSessionState>? inheritedPendingCheck;

    /// <summary>
    /// Initializes update actions and support-copy commands for the installed version and saved release channel.
    /// </summary>
    public ReleaseUpdateViewModel(
        IReleaseUpdateService service,
        ReleaseVersion currentVersion,
        ReleaseUpdateSettingsStore? settingsStore = null
    )
    {
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.currentVersion = currentVersion;
        this.settingsStore = settingsStore;
        useDevelopmentReleases = settingsStore?.LoadUseDevelopmentReleases() ?? true;
        checkCommand = new AsyncCommand(CheckAsync, () => !IsChecking && !IsInstalling);
        openReleaseCommand = new AsyncCommand(
            OpenReleaseAsync,
            () => IsUpdateAvailable && releaseUri is not null && uriLauncher is not null && !IsInstalling
        );
        installCommand = new AsyncCommand(InstallAsync, () => CanInstall);
        dismissNotificationCommand = new AsyncCommand(
            DismissUpdateNotificationAsync,
            () => ShouldShowUpdateNotification
        );
        openUpdateDiagnosticsCommand = new AsyncCommand(
            OpenUpdateDiagnosticsAsync,
            () => ShouldShowUpdateNotification && diagnosticsNavigator is not null
        );
        copySupportDetailsCommand = new AsyncCommand(CopySupportDetailsAsync, () => clipboardWriter is not null);
        CheckCommand = checkCommand;
        OpenReleaseCommand = openReleaseCommand;
        InstallCommand = installCommand;
        DismissNotificationCommand = dismissNotificationCommand;
        OpenUpdateDiagnosticsCommand = openUpdateDiagnosticsCommand;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand CheckCommand { get; }

    public ICommand OpenReleaseCommand { get; }

    public ICommand InstallCommand { get; }

    public ICommand DismissNotificationCommand { get; }

    public ICommand OpenUpdateDiagnosticsCommand { get; }

    public string CurrentVersion => currentVersion.ToString();

    public string LatestVersion
    {
        get => latestVersion;
        private set => SetField(ref latestVersion, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public bool IsChecking
    {
        get => isChecking;
        private set
        {
            if (SetField(ref isChecking, value))
            {
                OnPropertyChanged(nameof(CheckButtonText));
                checkCommand.RaiseCanExecuteChanged();
                installCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool UseDevelopmentReleases
    {
        get => useDevelopmentReleases;
        set
        {
            if (!SetField(ref useDevelopmentReleases, value))
            {
                return;
            }

            dismissedReleaseVersion = null;
            hasCompletedCheck = false;
            hasAttemptedCheck = false;
            LatestVersion = "Not checked";
            ClearAvailableRelease();
            RaiseChannelPropertiesChanged();
            try
            {
                settingsStore?.SaveUseDevelopmentReleases(value);
                StatusMessage = $"Switched to the {SelectedChannelName} release channel; checking now.";
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                StatusMessage =
                    "The release channel changed for this session but could not be saved: " + exception.Message;
            }

            if (IsChecking)
            {
                recheckRequested = true;
            }
            else
            {
                _ = CheckAsync();
            }
        }
    }

    public string SelectedChannelName => UseDevelopmentReleases ? "development" : "stable";

    public string ReleaseSourceDescription =>
        UseDevelopmentReleases
            ? "Development releases are read from Fenris159/SrvSurvey, including RC builds."
            : "Stable SrvSurvey-XP releases are read from Fenris159/SrvSurvey.";

    public string OpenReleaseButtonText => UseDevelopmentReleases ? "Open development release" : "Open stable release";

    public bool IsUpdateAvailable
    {
        get => isUpdateAvailable;
        private set
        {
            if (SetField(ref isUpdateAvailable, value))
            {
                OnPropertyChanged(nameof(IsCurrent));
                OnPropertyChanged(nameof(ShowInstallUnavailable));
                OnPropertyChanged(nameof(ShowGenericInstallUnavailable));
                OnPropertyChanged(nameof(ShowAppImageManualInstall));
                OnPropertyChanged(nameof(ShowPackageManagerManualInstall));
                OnPropertyChanged(nameof(HasReleaseNotes));
                RaiseNotificationPropertiesChanged();
                openReleaseCommand.RaiseCanExecuteChanged();
                installCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsInstalling
    {
        get => isInstalling;
        private set
        {
            if (SetField(ref isInstalling, value))
            {
                OnPropertyChanged(nameof(InstallButtonText));
                checkCommand.RaiseCanExecuteChanged();
                openReleaseCommand.RaiseCanExecuteChanged();
                installCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool InstallConfirmed
    {
        get => installConfirmed;
        set
        {
            if (SetField(ref installConfirmed, value))
            {
                installCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public double InstallProgressPercent
    {
        get => installProgressPercent;
        private set => SetField(ref installProgressPercent, value);
    }

    public string InstallProgressText
    {
        get => installProgressText;
        private set => SetField(ref installProgressText, value);
    }

    public bool CanInstallCurrentInstallation => installationWorkflow?.Capability.CanInstall == true;

    private bool IsDebianPackageInstall =>
        installationWorkflow?.Capability.PackageManager == LinuxPackageManagerKind.Deb;

    public bool ShowInstallUnavailable => IsUpdateAvailable && !CanInstallCurrentInstallation;

    public bool ShowGenericInstallUnavailable =>
        ShowInstallUnavailable && !ShowAppImageManualInstall && !ShowPackageManagerManualInstall;

    public bool ShowAppImageManualInstall =>
        IsUpdateAvailable
        && installationWorkflow?.Capability.Status == ReleaseInstallationCapabilityStatus.ReadOnlyAppImage;

    public bool ShowPackageManagerManualInstall =>
        IsUpdateAvailable
        && installationWorkflow?.Capability.Status == ReleaseInstallationCapabilityStatus.PackageManagerManual;

    public static string AppImageManualInstallInstructions =>
        "Download the AppImage from this release, make it executable, replace your existing AppImage file, and launch it again.";

    public string PackageManagerManualInstallInstructions
    {
        get
        {
            ReleaseInstallationCapability? capability = installationWorkflow?.Capability;
            if (capability?.PackageManager == LinuxPackageManagerKind.Aur)
            {
                string packageName = string.IsNullOrWhiteSpace(capability.PackageName)
                    ? "srvsurvey-bin"
                    : capability.PackageName;
                return $"This copy is managed through the Arch User Repository (AUR). Update it with your AUR helper (for example, yay -Syu {packageName} or paru -Syu {packageName}).";
            }

            return "This copy is managed by APT without a desktop privilege prompt. Download the .deb package from this release and install it with sudo apt install.";
        }
    }

    public string InstallConfirmationText =>
        CanInstallCurrentInstallation && IsDebianPackageInstall
            ? "I understand SrvSurvey will prompt for administrator permission to install the verified .deb package and restart."
            : "I understand SrvSurvey will close, verify the replacement, and automatically roll back if startup fails.";

    public bool CanInstall =>
        IsUpdateAvailable
        && CanInstallCurrentInstallation
        && releasePackage is not null
        && releaseVersion is not null
        && InstallConfirmed
        && !IsChecking
        && !IsInstalling;

    public bool IsCurrent => !IsUpdateAvailable;

    public string ReleaseNotes => releaseNotes;

    public bool HasReleaseNotes => IsUpdateAvailable && !string.IsNullOrWhiteSpace(ReleaseNotes);

    public bool ShouldShowUpdateNotification =>
        IsUpdateAvailable && releaseVersion is { } available && dismissedReleaseVersion != available;

    public string UpdateNotificationText =>
        releaseVersion is { } available
            ? $"SrvSurvey-XP {available} is available on the {SelectedChannelName} channel."
            : string.Empty;

    public string UpdateNotificationActionText =>
        ShowAppImageManualInstall || ShowPackageManagerManualInstall ? "Review manual update" : "Review update";

    public string CheckButtonText => IsChecking ? "Checking..." : "Check for updates";

    public string InstallButtonText => IsInstalling ? "Preparing update..." : "Download, verify, and install";

    public void SetUriLauncher(Func<Uri, Task<bool>>? launchUri)
    {
        uriLauncher = launchUri;
        openReleaseCommand.RaiseCanExecuteChanged();
    }

    public void SetDiagnosticsNavigator(Action? navigate)
    {
        diagnosticsNavigator = navigate;
        openUpdateDiagnosticsCommand.RaiseCanExecuteChanged();
    }

    internal void ConfigureInstallationWorkflow(IReleaseInstallationWorkflow workflow)
    {
        installationWorkflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
        RaiseCapabilityPropertiesChanged();
        RaiseNotificationPropertiesChanged();
        installCommand.RaiseCanExecuteChanged();
    }

    private void RaiseCapabilityPropertiesChanged()
    {
        OnPropertyChanged(nameof(CanInstallCurrentInstallation));
        OnPropertyChanged(nameof(ShowInstallUnavailable));
        OnPropertyChanged(nameof(ShowGenericInstallUnavailable));
        OnPropertyChanged(nameof(ShowAppImageManualInstall));
        OnPropertyChanged(nameof(ShowPackageManagerManualInstall));
        OnPropertyChanged(nameof(PackageManagerManualInstallInstructions));
        OnPropertyChanged(nameof(InstallConfirmationText));
    }

    public void SetPreviousInstallationOutcome(ReleaseInstallationOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        previousInstallationOutcomeMessage = outcome.Status switch
        {
            ReleaseInstallationOutcomeStatus.RolledBack =>
                $"Update {outcome.Version} was rolled back; the previous installation was restored."
                    + (string.IsNullOrWhiteSpace(outcome.Error) ? string.Empty : " " + outcome.Error),
            ReleaseInstallationOutcomeStatus.Aborted =>
                $"Update {outcome.Version} was aborted before completion; the active installation was preserved."
                    + (string.IsNullOrWhiteSpace(outcome.Error) ? string.Empty : " " + outcome.Error),
            _ => $"Update {outcome.Version} installed successfully."
                + (
                    string.IsNullOrWhiteSpace(outcome.BackupDirectory)
                        ? string.Empty
                        : " Rollback backup: " + outcome.BackupDirectory
                ),
        };
        StatusMessage = AppendPreviousOutcome(StatusMessage);
    }

    internal ReleaseUpdateSessionState CaptureSessionState() =>
        new(
            hasCompletedCheck,
            useDevelopmentReleases,
            latestVersion,
            statusMessage,
            isUpdateAvailable,
            releaseUri,
            releasePackage,
            releaseVersion,
            releaseNotes,
            dismissedReleaseVersion,
            previousInstallationOutcomeMessage,
            hasAttemptedCheck
        );

    internal Task<ReleaseUpdateSessionState>? CapturePendingCheckAsync()
    {
        if (inheritedPendingCheck is { IsCompleted: false } inherited)
        {
            return inherited;
        }

        Task? active = activeCheckTask;
        return active is not null && !active.IsCompleted ? AwaitSessionStateAsync(active) : null;
    }

    internal Task AttachPendingCheckAsync(
        Task<ReleaseUpdateSessionState> pending,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (activeCheckTask is { IsCompleted: false } existing)
        {
            return existing;
        }

        inheritedPendingCheck = pending;
        Task attached = RunAttachedPendingCheckAsync(pending, cancellationToken);
        activeCheckTask = attached;
        return attached;
    }

    private async Task RunAttachedPendingCheckAsync(
        Task<ReleaseUpdateSessionState> pending,
        CancellationToken cancellationToken
    )
    {
        IsChecking = true;
        bool needsFollowUpCheck = false;
        bool runFollowUp = false;
        try
        {
            ReleaseUpdateSessionState state = await pending;
            if (recheckRequested || state.UseDevelopmentReleases != UseDevelopmentReleases)
            {
                previousInstallationOutcomeMessage ??= state.PreviousInstallationOutcomeMessage;
                needsFollowUpCheck = true;
            }
            else if (state.HasCompletedCheck)
            {
                TryRestoreSessionState(state);
            }
            else if (state.HasAttemptedCheck)
            {
                hasAttemptedCheck = true;
                previousInstallationOutcomeMessage = state.PreviousInstallationOutcomeMessage;
                ClearAvailableRelease();
                LatestVersion = state.LatestVersion;
                StatusMessage = state.StatusMessage;
            }
            else
            {
                needsFollowUpCheck = true;
            }
        }
        catch (Exception)
        {
            needsFollowUpCheck = true;
        }
        finally
        {
            if (ReferenceEquals(inheritedPendingCheck, pending))
            {
                inheritedPendingCheck = null;
            }

            runFollowUp = needsFollowUpCheck && !cancellationToken.IsCancellationRequested && !IsInstalling;
            if (!runFollowUp)
            {
                IsChecking = false;
                openReleaseCommand.RaiseCanExecuteChanged();
            }
        }

        if (runFollowUp)
        {
            recheckRequested = false;
            await RunCheckAsync();
        }
    }

    private async Task<ReleaseUpdateSessionState> AwaitSessionStateAsync(Task active)
    {
        try
        {
            await active.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // RunCheckAsync catches expected failures; any unexpected fault falls back to a fresh check.
        }

        return CaptureSessionState();
    }

    internal bool TryRestoreSessionState(ReleaseUpdateSessionState? state)
    {
        if (state is null)
        {
            return false;
        }

        previousInstallationOutcomeMessage = state.PreviousInstallationOutcomeMessage;
        if (!state.HasCompletedCheck || state.UseDevelopmentReleases != UseDevelopmentReleases)
        {
            StatusMessage = AppendPreviousOutcome(StatusMessage);
            return false;
        }

        releaseUri = state.ReleaseUri;
        releasePackage = state.ReleasePackage;
        releaseVersion = state.ReleaseVersion;
        releaseNotes = state.ReleaseNotes;
        dismissedReleaseVersion = state.DismissedReleaseVersion;
        hasCompletedCheck = true;
        hasAttemptedCheck = true;
        OnPropertyChanged(nameof(ReleaseNotes));
        OnPropertyChanged(nameof(HasReleaseNotes));
        InstallConfirmed = false;
        LatestVersion = state.LatestVersion;
        IsUpdateAvailable = state.IsUpdateAvailable;
        RaiseNotificationPropertiesChanged();
        StatusMessage = state.StatusMessage;
        openReleaseCommand.RaiseCanExecuteChanged();
        installCommand.RaiseCanExecuteChanged();
        return true;
    }

    public Task CheckAsync()
    {
        if (IsInstalling)
        {
            return Task.CompletedTask;
        }

        if (IsChecking)
        {
            recheckRequested = true;
            return activeCheckTask ?? Task.CompletedTask;
        }

        Task check = RunCheckAsync();
        activeCheckTask = check;
        return check;
    }

    private ReleaseChannel CurrentReleaseChannel =>
        UseDevelopmentReleases ? ReleaseChannel.Development : ReleaseChannel.Stable;

    private async Task RunCheckAsync()
    {
        IsChecking = true;
        try
        {
            while (!IsInstalling)
            {
                recheckRequested = false;
                bool channelChangedDuringCheck = await RunSingleCheckPassAsync();
                if (!channelChangedDuringCheck && !recheckRequested)
                {
                    break;
                }
            }
        }
        finally
        {
            recheckRequested = false;
            IsChecking = false;
            openReleaseCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task<bool> RunSingleCheckPassAsync()
    {
        ReleaseChannel channel = CurrentReleaseChannel;
        try
        {
            RefreshInstallationCapability();
            ReleaseUpdateResult result = await service.CheckAsync(currentVersion, channel);
            if (channel != CurrentReleaseChannel)
            {
                return true;
            }

            ApplyCheckResult(result);
            return false;
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            if (channel != CurrentReleaseChannel)
            {
                return true;
            }

            ApplyCheckFailure(exception);
            return false;
        }
    }

    private void RefreshInstallationCapability()
    {
        if (installationWorkflow is null)
        {
            return;
        }

        installationWorkflow.RefreshCapability();
        RaiseCapabilityPropertiesChanged();
        installCommand.RaiseCanExecuteChanged();
    }

    private void ApplyCheckResult(ReleaseUpdateResult result)
    {
        releaseUri = result.ReleaseUri;
        releasePackage = result.Package;
        releaseVersion = result.IsUpdateAvailable ? result.LatestVersion : null;
        releaseNotes = result.IsUpdateAvailable ? result.ReleaseNotes : string.Empty;
        OnPropertyChanged(nameof(ReleaseNotes));
        OnPropertyChanged(nameof(HasReleaseNotes));
        InstallConfirmed = false;
        LatestVersion = result.LatestVersion?.ToString() ?? "N/A";
        IsUpdateAvailable = result.IsUpdateAvailable;
        hasCompletedCheck = true;
        hasAttemptedCheck = true;
        RaiseNotificationPropertiesChanged();
        StatusMessage = AppendPreviousOutcome(GetReleaseStatus(result));
    }

    private void ApplyCheckFailure(Exception exception)
    {
        hasAttemptedCheck = true;
        ClearAvailableRelease();
        LatestVersion = "Unavailable";
        StatusMessage = AppendPreviousOutcome(
            "The update check was unavailable: " + exception.Message + " The installation and profile were not changed."
        );
    }

    public async Task InstallAsync()
    {
        if (!CanInstall || installationWorkflow is null || releasePackage is null || releaseVersion is null)
        {
            StatusMessage = CanInstallCurrentInstallation
                ? "Confirm the guarded update installation first. No files were changed."
                : GetInstallationUnavailableMessage() + " No files were changed.";
            return;
        }

        IsInstalling = true;
        ReleaseVersion targetVersion = releaseVersion.Value;
        InstallProgressPercent = 0;
        InstallProgressText = "Checking for other running SrvSurvey instances...";
        StatusMessage = "Checking whether another SrvSurvey instance must close before the update.";
        var progress = new GuardedProgress<ReleaseInstallationWorkflowProgress>(ApplyInstallationProgress);
        try
        {
            ReleaseInstallationWorkflowResult result = await installationWorkflow.ExecuteAsync(
                new ReleaseInstallationRequest(targetVersion, releasePackage),
                progress
            );
            ApplyInstallationResult(result);
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            IsInstalling = false;
            InstallProgressText = "Update preparation stopped safely.";
            StatusMessage =
                "The update workflow could not complete: "
                + exception.Message
                + " Review Update Diagnostics before retrying.";
        }
        finally
        {
            progress.Close();
        }
    }

    private void ApplyInstallationProgress(ReleaseInstallationWorkflowProgress progress)
    {
        switch (progress.Stage)
        {
            case ReleaseInstallationWorkflowStage.ScanningInstances:
                if (progress.Checkpoint == ReleaseInstallationCheckpoint.BeforeDownload)
                {
                    InstallProgressText = "Checking for other running SrvSurvey instances...";
                    StatusMessage = "Checking whether another SrvSurvey instance must close before the update.";
                }
                else
                {
                    InstallProgressText = "Rechecking for SrvSurvey instances before update handoff...";
                }

                break;
            case ReleaseInstallationWorkflowStage.AwaitingInstanceConfirmation:
                ApplyInstanceConfirmationProgress(progress.InstanceScan);
                break;
            case ReleaseInstallationWorkflowStage.ClosingInstances:
                ApplyInstanceClosingProgress(progress.InstanceScan);
                break;
            case ReleaseInstallationWorkflowStage.Downloading:
                ApplyDownloadProgress(progress);
                break;
            case ReleaseInstallationWorkflowStage.ValidatingPackage:
                InstallProgressPercent = 100;
                InstallProgressText = "Download hash verified; validating package...";
                StatusMessage = "The package hash is valid. Preparing an isolated update candidate.";
                break;
            case ReleaseInstallationWorkflowStage.Staging:
                break;
            case ReleaseInstallationWorkflowStage.PreparingRollback:
                InstallProgressText = $"Verified {progress.StagedFileCount:N0} staged files; preparing rollback...";
                StatusMessage =
                    "The staged package is valid. Preparing a same-volume candidate without changing the running installation.";
                break;
            case ReleaseInstallationWorkflowStage.StartingHelper:
                ApplyStartingHelperProgress(progress.RequiresElevation);
                break;
            case ReleaseInstallationWorkflowStage.AwaitingApplicationExit:
                InstallConfirmed = false;
                StatusMessage = IsDebianPackageInstall
                    ? "The verified Debian package is installed. SrvSurvey is restarting into the updated version."
                    : "The verified update helper is waiting. Close SrvSurvey to continue the update; the current installation remains available for rollback.";
                break;
            case ReleaseInstallationWorkflowStage.None:
            default:
                break;
        }
    }

    private void ApplyStartingHelperProgress(bool requiresElevation)
    {
        if (IsDebianPackageInstall)
        {
            InstallProgressText = "Installing verified Debian package; approve the administrator prompt...";
            StatusMessage =
                "Administrator approval is required to install the verified .deb package via APT. The player profile remains untouched.";
            return;
        }

        InstallProgressText = requiresElevation
            ? "Starting elevated update helper; approve the Windows prompt..."
            : "Rollback candidate verified; starting external helper...";
        if (requiresElevation)
        {
            StatusMessage =
                "Windows administrator approval is required to update this protected installation. The player profile remains untouched.";
        }
    }

    private void ApplyDownloadProgress(ReleaseInstallationWorkflowProgress progress)
    {
        if (progress.TotalBytes <= 0)
        {
            InstallProgressText = "Starting verified package download...";
            StatusMessage = "Downloading into the update cache. The installation and profile are still untouched.";
            return;
        }

        InstallProgressPercent = progress.DownloadedBytes * 100d / progress.TotalBytes;
        InstallProgressText = $"Downloaded {progress.DownloadedBytes:N0} of " + $"{progress.TotalBytes:N0} bytes";
    }

    private void ApplyInstanceConfirmationProgress(ApplicationInstanceScan? scan)
    {
        if (scan is null)
        {
            return;
        }

        if (scan.UnverifiedCount > 0)
        {
            StatusMessage =
                $"SrvSurvey found {scan.TotalCount:N0} matching process(es), including "
                + $"{scan.UnverifiedCount:N0} that the operating system would not let it verify. "
                + "Confirm the warning; the update will stop safely if any process remains unverified.";
        }
        else if (scan.TotalCount == 1)
        {
            StatusMessage =
                "Another SrvSurvey instance is running. Confirm whether all instances should close before updating.";
        }
        else
        {
            StatusMessage =
                $"{scan.TotalCount:N0} other SrvSurvey instances are running. Confirm whether all instances should close before updating.";
        }
    }

    private void ApplyInstanceClosingProgress(ApplicationInstanceScan? scan)
    {
        if (scan is null)
        {
            return;
        }

        InstallProgressText =
            scan.TotalCount == 1
                ? "Closing the other SrvSurvey instance..."
                : $"Closing {scan.TotalCount:N0} other SrvSurvey instances...";
        StatusMessage = "Closing other SrvSurvey instances before continuing the update.";
    }

    private void ApplyInstallationResult(ReleaseInstallationWorkflowResult result)
    {
        switch (result.Status)
        {
            case ReleaseInstallationWorkflowStatus.HandoffStarted:
                InstallConfirmed = false;
                break;
            case ReleaseInstallationWorkflowStatus.OwnershipUnresolved:
                InstallConfirmed = false;
                StatusMessage =
                    "The update helper started, but its status could not be confirmed. Close SrvSurvey before retrying; do not start another update.";
                InstallProgressText = "Update helper ownership is unresolved.";
                break;
            case ReleaseInstallationWorkflowStatus.CleanupFailed:
                InstallConfirmed = false;
                StatusMessage =
                    "The update stopped, but its prepared files could not be cleaned up safely. Restart SrvSurvey or inspect Update Diagnostics before retrying. "
                    + GetInstallationError(result);
                InstallProgressText = "Update candidate cleanup requires attention.";
                break;
            case ReleaseInstallationWorkflowStatus.Rejected:
                ApplyRejectedInstallationResult(result);
                IsInstalling = false;
                break;
            case ReleaseInstallationWorkflowStatus.Cancelled:
                StatusMessage =
                    "The guarded update was canceled. The active installation and player profile were not changed.";
                InstallProgressText = "Update preparation stopped safely.";
                IsInstalling = false;
                break;
            case ReleaseInstallationWorkflowStatus.Failed:
                ApplyFailedInstallationResult(result);
                IsInstalling = false;
                break;
            default:
                throw new InvalidOperationException($"Unsupported installation result: {result.Status}");
        }
    }

    private void ApplyRejectedInstallationResult(ReleaseInstallationWorkflowResult result)
    {
        if (result.RejectionReason == ReleaseInstallationRejectionReason.InstancesDeclined)
        {
            bool afterPreparation = result.CleanupStatus == ReleaseInstallationCleanupStatus.Succeeded;
            InstallProgressText = afterPreparation
                ? "Update canceled before installation handoff."
                : "Update canceled before download.";
            StatusMessage = afterPreparation
                ? "Update canceled before installation handoff. The prepared candidate was removed and no files were changed."
                : "Update canceled. The other SrvSurvey instances remain open and no files were changed.";
            return;
        }

        StatusMessage =
            result.RejectionReason == ReleaseInstallationRejectionReason.Unsupported
                ? GetInstallationUnavailableMessage() + " No files were changed."
                : "Another update operation is already active.";
        InstallProgressText = "Update was not started.";
    }

    private void ApplyFailedInstallationResult(ReleaseInstallationWorkflowResult result)
    {
        if (
            result.Stage == ReleaseInstallationWorkflowStage.AwaitingApplicationExit
            && result.CleanupStatus == ReleaseInstallationCleanupStatus.Succeeded
        )
        {
            InstallConfirmed = false;
            StatusMessage =
                "The update helper stopped because SrvSurvey did not close. The prepared update was removed and no installation files were changed. Confirm again to retry.";
            InstallProgressText = "Update helper stopped safely.";
            return;
        }

        StatusMessage =
            "The guarded update was not started: "
            + GetInstallationError(result)
            + " The active installation and player profile were not changed.";
        InstallProgressText = "Update preparation stopped safely.";
    }

    private static string GetInstallationError(ReleaseInstallationWorkflowResult result)
    {
        string error = result.Error?.Message ?? "The operation did not complete.";
        return result.CleanupError is null ? error : error + " Cleanup also failed: " + result.CleanupError.Message;
    }

    private async Task OpenReleaseAsync()
    {
        if (releaseUri is null || uriLauncher is null)
        {
            return;
        }

        if (!await uriLauncher(releaseUri))
        {
            StatusMessage = "The releases page could not be opened. No files were changed.";
        }
    }

    private Task DismissUpdateNotificationAsync()
    {
        dismissedReleaseVersion = releaseVersion;
        RaiseNotificationPropertiesChanged();
        return Task.CompletedTask;
    }

    private Task OpenUpdateDiagnosticsAsync()
    {
        diagnosticsNavigator?.Invoke();
        return DismissUpdateNotificationAsync();
    }

    private string GetReleaseStatus(ReleaseUpdateResult result)
    {
        if (result.LatestVersion is null)
        {
            return result.Channel == ReleaseChannel.Stable
                ? "N/A: no stable SrvSurvey-XP release is published in Fenris159/SrvSurvey yet."
                : "N/A: no SrvSurvey-XP development release is published in Fenris159/SrvSurvey yet.";
        }

        if (result.IsUpdateAvailable)
        {
            return CanInstallCurrentInstallation
                ? $"SrvSurvey-XP {LatestVersion} is available. Confirm the guarded install when ready."
                : $"SrvSurvey-XP {LatestVersion} is available. {GetInstallationUnavailableMessage()}";
        }

        return $"SrvSurvey-XP {CurrentVersion} is current on the {SelectedChannelName} channel.";
    }

    private static bool IsExpectedFailure(Exception exception)
    {
        return exception
            is HttpRequestException
                or IOException
                or UnauthorizedAccessException
                or Win32Exception
                or InvalidDataException
                or JsonException
                or TaskCanceledException
                or InvalidOperationException
                or PlatformNotSupportedException;
    }

    private void ClearAvailableRelease()
    {
        releaseUri = null;
        releasePackage = null;
        releaseVersion = null;
        releaseNotes = string.Empty;
        OnPropertyChanged(nameof(ReleaseNotes));
        OnPropertyChanged(nameof(HasReleaseNotes));
        InstallConfirmed = false;
        IsUpdateAvailable = false;
        RaiseNotificationPropertiesChanged();
        openReleaseCommand.RaiseCanExecuteChanged();
    }

    private void RaiseChannelPropertiesChanged()
    {
        OnPropertyChanged(nameof(SelectedChannelName));
        OnPropertyChanged(nameof(ReleaseSourceDescription));
        OnPropertyChanged(nameof(OpenReleaseButtonText));
        RaiseNotificationPropertiesChanged();
    }

    private void RaiseNotificationPropertiesChanged()
    {
        OnPropertyChanged(nameof(ShouldShowUpdateNotification));
        OnPropertyChanged(nameof(UpdateNotificationText));
        OnPropertyChanged(nameof(UpdateNotificationActionText));
        dismissNotificationCommand.RaiseCanExecuteChanged();
        openUpdateDiagnosticsCommand.RaiseCanExecuteChanged();
    }

    private string AppendPreviousOutcome(string message)
    {
        return
            previousInstallationOutcomeMessage is null
            || message.Contains(previousInstallationOutcomeMessage, StringComparison.Ordinal)
            ? message
            : message + " " + previousInstallationOutcomeMessage;
    }

    private string GetInstallationUnavailableMessage()
    {
        ReleaseInstallationCapability? capability = installationWorkflow?.Capability;
        if (capability?.Status == ReleaseInstallationCapabilityStatus.ReadOnlyAppImage)
        {
            return "This AppImage is mounted read-only and cannot replace itself; open the selected release and install its AppImage manually.";
        }

        if (capability?.Status == ReleaseInstallationCapabilityStatus.PackageManagerManual)
        {
            return capability.PackageManager == LinuxPackageManagerKind.Aur
                ? "This AUR installation is updated through your Arch package manager; open the selected release for details."
                : "This Debian package requires administrator approval via APT; open the selected release to install the .deb package manually.";
        }

        return "This development or unpackaged build cannot replace itself; use Open releases.";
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

    private sealed class GuardedProgress<T> : IProgress<T>
    {
        private readonly Lock gate = new();
        private readonly Action<T> report;
        private readonly SynchronizationContext? synchronizationContext;
        private bool closed;

        public GuardedProgress(Action<T> report)
        {
            this.report = report ?? throw new ArgumentNullException(nameof(report));
            synchronizationContext = SynchronizationContext.Current;
        }

        public void Report(T value)
        {
            lock (gate)
            {
                if (closed)
                {
                    return;
                }
            }

            if (
                synchronizationContext is null
                || ReferenceEquals(SynchronizationContext.Current, synchronizationContext)
            )
            {
                ReportIfOpen(value);
                return;
            }

            synchronizationContext.Send(_ => ReportIfOpen(value), null);
        }

        public void Close()
        {
            lock (gate)
            {
                closed = true;
            }
        }

        private void ReportIfOpen(T value)
        {
            lock (gate)
            {
                if (!closed)
                {
                    report(value);
                }
            }
        }
    }

    private sealed class AsyncCommand(Func<Task> execute, Func<bool> canExecute) : ICommand
    {
        private bool isExecuting;

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => !isExecuting && canExecute();

        public async void Execute(object? parameter)
        {
            if (!CanExecute(parameter))
            {
                return;
            }

            isExecuting = true;
            RaiseCanExecuteChanged();
            try
            {
                await execute();
            }
            finally
            {
                isExecuting = false;
                RaiseCanExecuteChanged();
            }
        }

        public void RaiseCanExecuteChanged()
        {
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
