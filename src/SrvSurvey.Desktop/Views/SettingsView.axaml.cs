using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Network;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Views;

public sealed partial class SettingsView : UserControl
{
    private const string SearchHighlightClass = "settings-search-highlight";
    private Control? highlightedControl;
    private int searchHighlightVersion;

    public SettingsView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => ClearSearchHighlight();
    }

    private void StealthMode_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is CheckBox checkbox && DataContext is MainWindowViewModel model)
        {
            model.NetworkPrivacy.StealthModeEnabled = checkbox.IsChecked == true;
            checkbox.SetCurrentValue(CheckBox.IsCheckedProperty, model.NetworkPrivacy.StealthModeEnabled);
        }
    }

    private async void ScrollToLegacyImport_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SettingsWorkspace.SelectCategory("data");
        }

        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
        LegacyImportSection.BringIntoView();
        LegacyProfilePathTextBox.Focus();
    }

    private void OpenThemeWorkspace_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "theme");
        }
    }

    private async void SettingsSearchResult_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is Button { DataContext: SettingsSearchResultViewModel result })
        {
            await OpenSearchResultAsync(result);
        }
    }

    private async void SettingsSearchBox_KeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        switch (eventArgs.Key)
        {
            case Key.Down:
                viewModel.SettingsWorkspace.MoveSearchSelection(1);
                eventArgs.Handled = true;
                break;
            case Key.Up:
                viewModel.SettingsWorkspace.MoveSearchSelection(-1);
                eventArgs.Handled = true;
                break;
            case Key.Enter:
            {
                SettingsSearchResultViewModel? result = viewModel.SettingsWorkspace.SelectedSearchResult;
                if (result is not null)
                {
                    await OpenSearchResultAsync(result);
                }

                eventArgs.Handled = true;
                break;
            }
            case Key.Escape:
                viewModel.SettingsWorkspace.ClearSearch();
                SettingsSearchBox.Focus();
                eventArgs.Handled = true;
                break;
        }
    }

    private async Task OpenSearchResultAsync(SettingsSearchResultViewModel result)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.SettingsWorkspace.ActivateSearchResult(result);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded);

        if (result.TargetControlName == nameof(ShortcutBindingsExpander))
        {
            ShortcutBindingsExpander.IsExpanded = true;
        }

        Control? target = this.FindControl<Control>(result.TargetControlName);
        Control? highlight = this.FindControl<Control>(result.HighlightControlName);
        target?.BringIntoView();
        target?.Focus();
        if (highlight is null)
        {
            return;
        }

        ClearSearchHighlight();
        int highlightVersion = searchHighlightVersion;
        highlightedControl = highlight;
        highlight.Classes.Add(SearchHighlightClass);
        await Task.Delay(TimeSpan.FromSeconds(1.4), CancellationToken.None);
        if (highlightVersion == searchHighlightVersion)
        {
            ClearSearchHighlight();
        }
    }

    private void ClearSearchHighlight()
    {
        searchHighlightVersion++;
        highlightedControl?.Classes.Remove(SearchHighlightClass);
        highlightedControl = null;
    }

    private async void ChooseLegacyProfileFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (viewModel.IsDiagnosticReplay)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = LocalizationCatalog.Translate("Choose an SrvSurvey profile or application-data folder"),
                AllowMultiple = false,
            }
        );
        IStorageFolder? folder = folders.Count > 0 ? folders[0] : null;
        if (folder is not null)
        {
            viewModel.LegacyProfileSourcePath = folder.Path.LocalPath;
        }
    }

    private async void ChooseJournalFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        string? folder = await ChooseFolderAsync(
            "Choose the Elite Dangerous journal folder",
            JournalFolderLocator.GetBrowseFolder()
        );
        if (folder is not null && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.JournalSettings.DirectoryPath = folder;
        }
    }

    private void ClearJournalFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.JournalSettings.ClearSelection();
        }
    }

    private void EditJournalFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is Button { DataContext: string path } && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.JournalSettings.EditFolder(path);
        }
    }

    private void RemoveJournalFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is Button { DataContext: string path } && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.JournalSettings.RemoveFolder(path);
        }
    }

    private async void ChooseNhoeFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        string? folder = await ChooseFolderAsync("Choose the folder containing dinput8.dll and nhoe.ini");
        if (folder is not null && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.NhoeTelemetry.SelectFolder(folder);
        }
    }

    private async void OpenNhoeReleases_Click(object? sender, RoutedEventArgs eventArgs) =>
        await OpenSettingsUriAsync(WellKnownUris.RequireUri("NhoeReleases"), "EDUP-NHOE releases");

    private async void ChooseScreenshotSourceFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        string? folder = await ChooseFolderAsync("Choose the Elite Dangerous screenshot folder");
        if (folder is not null && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ScreenshotProcessing.SelectSourceFolder(folder);
        }
    }

    private async void OpenScreenshotTargetFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.ScreenshotProcessing.OpenOutputFolderAsync(async directory =>
            {
                ILauncher launcher =
                    TopLevel.GetTopLevel(this)?.Launcher
                    ?? throw new InvalidOperationException("The desktop folder launcher is not available.");
                return await launcher.LaunchDirectoryInfoAsync(directory);
            });
        }
    }

    private async void ChooseSteamScreenshotSourceFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        string? folder = await ChooseFolderAsync(
            "Choose Elite Dangerous screenshots in your Steam account's 760/remote/359320/screenshots folder"
        );
        if (folder is not null && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ScreenshotProcessing.SelectSteamSourceFolder(folder);
        }
    }

    private void DetectSteamScreenshotSourceFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ScreenshotProcessing.DetectSteamSourceFolder();
        }
    }

    private async void ChooseCodexCacheFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        string? folder = await ChooseFolderAsync("Choose the Codex image cache folder");
        if (folder is not null && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.CodexImages.CacheDirectory = folder;
        }
    }

    private async void ChooseLocalFloraFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        string? folder = await ChooseFolderAsync("Choose the local flora image folder");
        if (folder is not null && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.CodexImages.LocalFloraDirectory = folder;
        }
    }

    private async Task<string?> ChooseFolderAsync(string title, string? startDirectory = null)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
        {
            return null;
        }

        IReadOnlyList<IStorageFolder> folders = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = LocalizationCatalog.Translate(title),
                AllowMultiple = false,
                SuggestedStartLocation = startDirectory is null
                    ? null
                    : await topLevel.StorageProvider.TryGetFolderFromPathAsync(startDirectory),
            }
        );
        return folders.Count > 0 ? folders[0].Path.LocalPath : null;
    }

    private async void OpenGreenGasGiantGuide_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenSettingsUriAsync(
            new Uri(RavenColonialClient.WebsiteUri, "#ggg"),
            "the Raven Colonial Green Gas Giant guide"
        );
    }

    private async void OpenInaraApiKeyPage_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenSettingsUriAsync(WellKnownUris.InaraCommanderApiSettings, "the Inara API key page");
    }

    private async void OpenEdsmApiKeyPage_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenSettingsUriAsync(WellKnownUris.EdsmCommanderApiSettings, "the EDSM API key page");
    }

    private void EditDiscordCarrierMessage_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (TopLevel.GetTopLevel(this) is Window owner && DataContext is MainWindowViewModel viewModel)
        {
            var editor = new DiscordCarrierMessageEditorWindow(
                new DiscordCarrierMessageEditorViewModel(
                    viewModel.DiscordCarrierAnnouncements.MessageSettings,
                    viewModel.FrontierProfile.Snapshot
                ),
                viewModel.DiscordCarrierAnnouncements.ApplyMessageSettings
            );
            editor.ShowDialog(owner);
        }
    }

    private async void ConfigureEddnSharing_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var dialog = new EddnIntegrationDialog(viewModel.NetworkPrivacy);
        await dialog.ShowDialog<bool>(owner);
    }

    /// <summary>Opens EDAstro's disclosure window for reviewing and saving the independent opt-in.</summary>
    private async void ConfigureEdAstroSharing_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var dialog = new EdAstroIntegrationDialog(viewModel.NetworkPrivacy);
        await dialog.ShowDialog<bool>(owner);
    }

    private async Task OpenSettingsUriAsync(Uri uri, string description)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            ILauncher launcher =
                TopLevel.GetTopLevel(this)?.Launcher
                ?? throw new InvalidOperationException("The desktop link launcher is not available.");
            bool launched = await launcher.LaunchUriAsync(uri);
            viewModel.ReportSettingsLinkResult(description, launched);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            viewModel.ReportSettingsLinkResult(description, false, exception.Message);
        }
    }
}
