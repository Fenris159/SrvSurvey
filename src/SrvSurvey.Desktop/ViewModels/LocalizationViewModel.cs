using System.Windows.Input;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class LocalizationViewModel : WorkspaceObservable
{
    private readonly LocalizationSettingsStore settingsStore;
    private readonly WorkspaceAsyncCommand restartCommand;
    private Func<Task>? restartHandler;
    private LocalizationLanguage selectedLanguage;
    private string statusMessage = string.Empty;
    private bool isRestartRequired;

    public LocalizationViewModel(LocalizationSettingsStore settingsStore)
    {
        this.settingsStore = settingsStore;
        Languages = LocalizationCatalog.Languages;
        string selectedCode = settingsStore.Load();
        selectedLanguage = Languages.Single(language => language.Code == selectedCode);
        restartCommand = new WorkspaceAsyncCommand(RestartAsync, () => IsRestartRequired && restartHandler is not null);
        RestartCommand = restartCommand;
    }

    public IReadOnlyList<LocalizationLanguage> Languages { get; }

    public ICommand RestartCommand { get; }

    public LocalizationLanguage SelectedLanguage
    {
        get => selectedLanguage;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (selectedLanguage == value)
            {
                return;
            }

            selectedLanguage = value;
            OnPropertyChanged();
            try
            {
                settingsStore.Save(value.Code);
                IsRestartRequired = value.Code != LocalizationCatalog.CurrentLanguage;
                StatusMessage = IsRestartRequired ? "Restart SrvSurvey to apply the selected language." : string.Empty;
            }
            catch (Exception exception)
                when (exception
                        is IOException
                            or UnauthorizedAccessException
                            or InvalidDataException
                            or InvalidOperationException
                )
            {
                StatusMessage = "The language changed for this session but could not be saved: " + exception.Message;
            }
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public bool IsRestartRequired
    {
        get => isRestartRequired;
        private set
        {
            if (SetField(ref isRestartRequired, value))
            {
                restartCommand.Refresh();
            }
        }
    }

    public void SetRestartHandler(Func<Task>? handler)
    {
        restartHandler = handler;
        restartCommand.Refresh();
    }

    private async Task RestartAsync()
    {
        if (restartHandler is not null && IsRestartRequired)
        {
            await restartHandler();
        }
    }
}
