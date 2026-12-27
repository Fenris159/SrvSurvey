using System.Windows.Input;
using SrvSurvey.Core.Inara;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class InaraSettingsViewModel : WorkspaceObservable
{
    private readonly Func<string, string?, bool, string?, CancellationToken, Task> saveInaraApiKeyAsync;
    private readonly WorkspaceAsyncCommand saveApiKeyCommand;
    private readonly WorkspaceAsyncCommand confirmClearApiKeyCommand;
    private readonly WorkspaceCommand requestClearApiKeyCommand;
    private readonly WorkspaceCommand cancelClearApiKeyCommand;
    private string apiKey = string.Empty;
    private string? storedApiKey;
    private string? profileFrontierId;
    private string? commanderName;
    private bool profileIsOdyssey = true;
    private int profileGeneration;
    private bool isClearKeyConfirmationVisible;
    private string credentialStatus = "Load a commander profile to configure an Inara API key.";
    private string publicationStatus = string.Empty;

    public InaraSettingsViewModel(CommanderProfileStore commanderProfileStore)
        : this(commanderProfileStore, null) { }

    internal InaraSettingsViewModel(
        CommanderProfileStore commanderProfileStore,
        Func<string, string?, bool, string?, CancellationToken, Task>? saveInaraApiKeyAsync
    )
    {
        ArgumentNullException.ThrowIfNull(commanderProfileStore);
        this.saveInaraApiKeyAsync = saveInaraApiKeyAsync ?? commanderProfileStore.SaveInaraApiKeyAsync;
        saveApiKeyCommand = new WorkspaceAsyncCommand(() => SaveApiKeyAsync(ApiKey.Trim()), CanSaveApiKey);
        confirmClearApiKeyCommand = new WorkspaceAsyncCommand(
            () => SaveApiKeyAsync(apiKey: null),
            () => HasStoredApiKey && IsClearKeyConfirmationVisible
        );
        requestClearApiKeyCommand = new WorkspaceCommand(
            RequestClearApiKey,
            () => HasStoredApiKey && !IsClearKeyConfirmationVisible
        );
        cancelClearApiKeyCommand = new WorkspaceCommand(CancelClearApiKey, () => IsClearKeyConfirmationVisible);
        SaveApiKeyCommand = saveApiKeyCommand;
        ConfirmClearApiKeyCommand = confirmClearApiKeyCommand;
        RequestClearApiKeyCommand = requestClearApiKeyCommand;
        CancelClearApiKeyCommand = cancelClearApiKeyCommand;
    }

    public event EventHandler? ApiKeyChanged;

    public ICommand SaveApiKeyCommand { get; }

    public ICommand RequestClearApiKeyCommand { get; }

    public ICommand ConfirmClearApiKeyCommand { get; }

    public ICommand CancelClearApiKeyCommand { get; }

    public string ApiKey
    {
        get => apiKey;
        set
        {
            if (!SetField(ref apiKey, value ?? string.Empty))
            {
                return;
            }

            saveApiKeyCommand.Refresh();
        }
    }

    public bool HasCommanderProfile => profileFrontierId is not null;

    public bool HasStoredApiKey => storedApiKey is not null;

    public bool IsClearKeyConfirmationVisible
    {
        get => isClearKeyConfirmationVisible;
        private set
        {
            if (!SetField(ref isClearKeyConfirmationVisible, value))
            {
                return;
            }

            confirmClearApiKeyCommand.Refresh();
            requestClearApiKeyCommand.Refresh();
            cancelClearApiKeyCommand.Refresh();
        }
    }

    public string CommanderDisplayName => commanderName ?? "No commander loaded";

    /// <summary>Gets the name for a longer text. Only the text for a missing commander is translated.</summary>
    private string CommanderText => commanderName ?? LocalizationCatalog.TranslateLabel("No commander loaded");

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
            if (!SetField(ref publicationStatus, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasPublicationStatus));
        }
    }

    public bool HasPublicationStatus => !string.IsNullOrWhiteSpace(PublicationStatus);

    internal string? StoredApiKey => storedApiKey;

    public void SetCommanderProfile(
        string? frontierId,
        string? activeCommanderName,
        bool isOdyssey,
        string? inaraApiKey
    )
    {
        profileGeneration++;
        profileFrontierId = string.IsNullOrWhiteSpace(frontierId) ? null : frontierId.Trim();
        commanderName = string.IsNullOrWhiteSpace(activeCommanderName) ? null : activeCommanderName.Trim();
        profileIsOdyssey = isOdyssey;
        storedApiKey = string.IsNullOrWhiteSpace(inaraApiKey) ? null : inaraApiKey.Trim();
        apiKey = storedApiKey ?? string.Empty;
        IsClearKeyConfirmationVisible = false;

        OnPropertyChanged(nameof(ApiKey));
        OnPropertyChanged(nameof(HasCommanderProfile));
        OnPropertyChanged(nameof(HasStoredApiKey));
        OnPropertyChanged(nameof(CommanderDisplayName));
        string noCommanderText = "Load a commander profile to configure an Inara API key.";
        if (profileFrontierId is null)
        {
            CredentialStatus = noCommanderText;
        }
        else
        {
            CredentialStatus = storedApiKey is null
                ? $"No Inara API key is saved for {CommanderText}."
                : $"An Inara API key is saved for {CommanderText}.";
        }
        saveApiKeyCommand.Refresh();
        confirmClearApiKeyCommand.Refresh();
        requestClearApiKeyCommand.Refresh();
    }

    public void ReportPublicationResult(InaraPublicationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Warnings.Count > 0)
        {
            PublicationStatus = string.Join(Environment.NewLine, result.Warnings);
        }
        else if (result.AcceptedEventCount > 0)
        {
            PublicationStatus = $"Inara accepted {result.AcceptedEventCount:N0} event(s).";
        }
        else if (result.QueuedEventCount > 0)
        {
            PublicationStatus =
                $"Queued {result.QueuedEventCount:N0} Inara event(s); "
                + $"{result.PendingEventCount:N0} waiting for the next batch.";
        }
    }

    public void ReportPublicationFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        PublicationStatus = "Inara processing was skipped without affecting journal tracking: " + exception.Message;
    }

    private void RequestClearApiKey()
    {
        IsClearKeyConfirmationVisible = true;
    }

    private void CancelClearApiKey()
    {
        IsClearKeyConfirmationVisible = false;
    }

    private async Task SaveApiKeyAsync(string? apiKey)
    {
        if (profileFrontierId is null)
        {
            return;
        }

        string? normalized = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        int saveGeneration = profileGeneration;
        string saveFrontierId = profileFrontierId;
        string? saveCommanderName = commanderName;
        bool saveIsOdyssey = profileIsOdyssey;
        try
        {
            await saveInaraApiKeyAsync(
                saveFrontierId,
                saveCommanderName,
                saveIsOdyssey,
                normalized,
                CancellationToken.None
            );
            if (saveGeneration != profileGeneration)
            {
                return;
            }

            storedApiKey = normalized;
            ApiKey = normalized ?? string.Empty;
            IsClearKeyConfirmationVisible = false;
            OnPropertyChanged(nameof(HasStoredApiKey));
            confirmClearApiKeyCommand.Refresh();
            requestClearApiKeyCommand.Refresh();
            CredentialStatus = normalized is null
                ? $"The Inara API key was removed from {CommanderText}."
                : $"The Inara API key was saved for {CommanderText}.";
            ApiKeyChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (saveGeneration == profileGeneration)
            {
                CredentialStatus = "The Inara API key was not saved: " + exception.Message;
            }
        }
        finally
        {
            saveApiKeyCommand.Refresh();
        }
    }

    private bool CanSaveApiKey()
    {
        string? normalized = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim();
        return profileFrontierId is not null
            && normalized is not null
            && !string.Equals(normalized, storedApiKey, StringComparison.Ordinal);
    }
}
