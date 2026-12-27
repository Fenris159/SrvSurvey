using System.Windows.Input;
using SrvSurvey.Core.Edsm;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class EdsmSettingsViewModel : WorkspaceObservable
{
    private readonly Func<string, string?, bool, string?, string?, CancellationToken, Task> saveCredentialsAsync;
    private readonly WorkspaceAsyncCommand saveCredentialsCommand;
    private readonly WorkspaceAsyncCommand confirmClearCredentialsCommand;
    private readonly WorkspaceCommand requestClearCredentialsCommand;
    private readonly WorkspaceCommand cancelClearCredentialsCommand;
    private string apiKey = string.Empty;
    private string? storedApiKey;
    private string? profileFrontierId;
    private string? activeCommanderName;
    private bool profileIsOdyssey = true;
    private int profileGeneration;
    private bool isClearCredentialsConfirmationVisible;
    private string credentialStatus = "Load a commander profile to configure EDSM synchronization.";
    private string publicationStatus = string.Empty;

    public EdsmSettingsViewModel(CommanderProfileStore commanderProfileStore)
        : this(commanderProfileStore, null) { }

    internal EdsmSettingsViewModel(
        CommanderProfileStore commanderProfileStore,
        Func<string, string?, bool, string?, string?, CancellationToken, Task>? saveCredentialsAsync
    )
    {
        ArgumentNullException.ThrowIfNull(commanderProfileStore);
        this.saveCredentialsAsync = saveCredentialsAsync ?? commanderProfileStore.SaveEdsmCredentialsAsync;
        saveCredentialsCommand = new WorkspaceAsyncCommand(SaveCredentialsAsync, CanSaveCredentials);
        confirmClearCredentialsCommand = new WorkspaceAsyncCommand(
            ClearCredentialsAsync,
            () => HasStoredCredentials && IsClearCredentialsConfirmationVisible
        );
        requestClearCredentialsCommand = new WorkspaceCommand(
            RequestClearCredentials,
            () => HasStoredCredentials && !IsClearCredentialsConfirmationVisible
        );
        cancelClearCredentialsCommand = new WorkspaceCommand(
            CancelClearCredentials,
            () => IsClearCredentialsConfirmationVisible
        );
    }

    public event EventHandler? CredentialsChanged;

    public ICommand SaveCredentialsCommand => saveCredentialsCommand;

    public ICommand RequestClearCredentialsCommand => requestClearCredentialsCommand;

    public ICommand ConfirmClearCredentialsCommand => confirmClearCredentialsCommand;

    public ICommand CancelClearCredentialsCommand => cancelClearCredentialsCommand;

    public string ApiKey
    {
        get => apiKey;
        set
        {
            if (SetField(ref apiKey, value ?? string.Empty))
            {
                saveCredentialsCommand.Refresh();
            }
        }
    }

    public bool HasCommanderProfile => profileFrontierId is not null;

    public bool HasStoredCredentials => storedApiKey is not null;

    public string ActiveCommanderDisplayName => activeCommanderName ?? "No commander loaded";

    /// <summary>Gets the name for a longer text. Only the text for a missing commander is translated.</summary>
    private string ActiveCommanderText =>
        activeCommanderName ?? LocalizationCatalog.TranslateLabel("No commander loaded");

    public bool IsClearCredentialsConfirmationVisible
    {
        get => isClearCredentialsConfirmationVisible;
        private set
        {
            if (!SetField(ref isClearCredentialsConfirmationVisible, value))
            {
                return;
            }

            confirmClearCredentialsCommand.Refresh();
            requestClearCredentialsCommand.Refresh();
            cancelClearCredentialsCommand.Refresh();
        }
    }

    public string CredentialStatus
    {
        get => credentialStatus;
        private set => SetField(ref credentialStatus, value);
    }

    public string PublicationStatus
    {
        get => publicationStatus;
        private set
        {
            if (SetField(ref publicationStatus, value))
            {
                OnPropertyChanged(nameof(HasPublicationStatus));
            }
        }
    }

    public bool HasPublicationStatus => !string.IsNullOrWhiteSpace(PublicationStatus);

    internal string? UploadCommanderName => HasStoredCredentials ? activeCommanderName : null;

    internal string? StoredApiKey => storedApiKey;

    public void SetCommanderProfile(string? frontierId, string? commanderName, bool isOdyssey, string? savedApiKey)
    {
        profileGeneration++;
        profileFrontierId = Normalize(frontierId);
        activeCommanderName = Normalize(commanderName);
        profileIsOdyssey = isOdyssey;
        storedApiKey = Normalize(savedApiKey);
        apiKey = storedApiKey ?? string.Empty;
        IsClearCredentialsConfirmationVisible = false;
        PublicationStatus = string.Empty;

        OnPropertyChanged(nameof(ApiKey));
        OnPropertyChanged(nameof(HasCommanderProfile));
        OnPropertyChanged(nameof(HasStoredCredentials));
        OnPropertyChanged(nameof(ActiveCommanderDisplayName));
        CredentialStatus = BuildCredentialStatus();
        RaiseCommandStates();
    }

    public void ReportPublicationResult(EdsmPublicationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Warnings.Count > 0)
        {
            PublicationStatus = string.Join(Environment.NewLine, result.Warnings);
        }
        else if (result.AcceptedEventCount > 0)
        {
            PublicationStatus = $"EDSM accepted {result.AcceptedEventCount:N0} journal event(s).";
        }
        else if (result.QueuedEventCount > 0)
        {
            PublicationStatus =
                $"Queued {result.QueuedEventCount:N0} EDSM journal event(s); "
                + $"{result.PendingEventCount:N0} waiting for the next batch.";
        }
    }

    public void ReportPublicationFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        PublicationStatus = "EDSM processing was skipped without affecting journal tracking: " + exception.Message;
    }

    private async Task SaveCredentialsAsync()
    {
        await PersistCredentialsAsync(activeCommanderName, Normalize(ApiKey));
    }

    private async Task ClearCredentialsAsync()
    {
        await PersistCredentialsAsync(null, null);
    }

    private async Task PersistCredentialsAsync(string? commanderName, string? key)
    {
        if (profileFrontierId is null)
        {
            return;
        }

        int saveGeneration = profileGeneration;
        string saveFrontierId = profileFrontierId;
        string? saveActiveCommanderName = activeCommanderName;
        bool saveIsOdyssey = profileIsOdyssey;
        try
        {
            await saveCredentialsAsync(
                saveFrontierId,
                saveActiveCommanderName,
                saveIsOdyssey,
                commanderName,
                key,
                CancellationToken.None
            );
            if (saveGeneration != profileGeneration)
            {
                return;
            }

            storedApiKey = key;
            ApiKey = key ?? string.Empty;
            IsClearCredentialsConfirmationVisible = false;
            OnPropertyChanged(nameof(HasStoredCredentials));
            CredentialStatus =
                commanderName is null || key is null
                    ? $"EDSM synchronization was disabled for {ActiveCommanderText}."
                    : $"EDSM synchronization was enabled for {ActiveCommanderText}.";
            CredentialsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (saveGeneration == profileGeneration)
            {
                CredentialStatus = "The EDSM credentials were not saved: " + exception.Message;
            }
        }
        finally
        {
            RaiseCommandStates();
        }
    }

    private bool CanSaveCredentials()
    {
        string? key = Normalize(ApiKey);
        return profileFrontierId is not null
            && activeCommanderName is not null
            && key is not null
            && !string.Equals(key, storedApiKey, StringComparison.Ordinal);
    }

    private string BuildCredentialStatus()
    {
        if (profileFrontierId is null)
        {
            return "Load a commander profile to configure EDSM synchronization.";
        }

        return HasStoredCredentials
            ? $"EDSM synchronization is enabled for {ActiveCommanderText}."
            : $"No EDSM API key is saved for {ActiveCommanderText}.";
    }

    private void RequestClearCredentials()
    {
        IsClearCredentialsConfirmationVisible = true;
    }

    private void CancelClearCredentials()
    {
        IsClearCredentialsConfirmationVisible = false;
    }

    private void RaiseCommandStates()
    {
        saveCredentialsCommand.Refresh();
        confirmClearCredentialsCommand.Refresh();
        requestClearCredentialsCommand.Refresh();
        cancelClearCredentialsCommand.Refresh();
    }

    private static string? Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
