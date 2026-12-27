using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Views;

public sealed partial class GuardianView : UserControl
{
    private static readonly Uri GuardianSurveyDiscordChannelUri = new(
        "discord://-/channels/1055035389791969352/1200547428303122522"
    );
    private static readonly Uri GuardianSurveyDiscordInviteUri = new("https://discord.gg/9PhBwwDAbV");

    public GuardianView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => ConnectClipboard();
        DetachedFromVisualTree += (_, _) => DisconnectClipboard();
        DataContextChanged += (_, _) => ConnectClipboard();
    }

    private void ConnectClipboard()
    {
        if (DesktopExternalEffectPolicy.IsAllowed && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Guardian.SetClipboardWriter(WriteClipboardAsync);
        }
    }

    private void DisconnectClipboard()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Guardian.SetClipboardWriter(null);
        }
    }

    private async Task WriteClipboardAsync(string text)
    {
        IClipboard clipboard =
            TopLevel.GetTopLevel(this)?.Clipboard
            ?? throw new InvalidOperationException("The desktop clipboard is not available.");
        await clipboard.SetTextAsync(text);
        await clipboard.FlushAsync();
    }

    private async void CopySystem_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Guardian.CopySystemNameAsync();
        }
    }

    private async void CopyBody_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Guardian.CopyBodyNameAsync();
        }
    }

    private async void CopyNotes_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Guardian.CopyNotesAsync();
        }
    }

    private async void CopyAddress_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Guardian.CopySystemAddressAsync();
        }
    }

    private async void CopyPosition_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Guardian.CopyGalacticPositionAsync();
        }
    }

    private async void CopySurface_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Guardian.CopySurfaceLocationAsync();
        }
    }

    private async void OpenRuinsGuide_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenGuideAsync("https://canonn.science/codex/ram-tahs-mission/", "mission 1");
    }

    private async void OpenLogsGuide_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenGuideAsync("https://canonn.science/codex/ram-tah-decrypting-the-guardian-logs/", "mission 2");
    }

    private async void OpenCanonn_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenSelectedSiteLinkAsync(viewModel => viewModel.SelectedCanonnUri, "Canonn Signals");
    }

    private async void OpenSpansh_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenSelectedSiteLinkAsync(viewModel => viewModel.SelectedSpanshUri, "Spansh");
    }

    private async void OpenEdsm_Click(object? sender, RoutedEventArgs eventArgs)
    {
        await OpenSelectedSiteLinkAsync(viewModel => viewModel.SelectedEdsmUri, "EDSM");
    }

    private async void OpenImages_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is not MainWindowViewModel viewModel || viewModel.Guardian.SelectedSite is not { } selectedSite)
        {
            return;
        }

        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            string folderPath = ScreenshotProcessingService.GetSystemFolderPath(
                viewModel.ScreenshotProcessing.TargetFolder,
                selectedSite.Reference.SystemName
            );
            if (!Directory.Exists(folderPath))
            {
                viewModel.Guardian.ReportSelectedSiteLaunch(
                    $"No screenshot folder exists for {selectedSite.Reference.SystemName}."
                );
                return;
            }

            ILauncher launcher =
                TopLevel.GetTopLevel(this)?.Launcher
                ?? throw new InvalidOperationException("The desktop folder launcher is not available.");
            bool launched = await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folderPath));
            viewModel.Guardian.ReportSelectedSiteLaunch(
                launched
                    ? "Opened the selected system screenshot folder."
                    : "The selected system screenshot folder could not be opened."
            );
        }
        catch (Exception exception)
            when (exception
                    is ArgumentException
                        or InvalidOperationException
                        or IOException
                        or NotSupportedException
                        or UnauthorizedAccessException
            )
        {
            viewModel.Guardian.ReportSelectedSiteLaunch(
                "The selected system screenshot folder could not be opened: " + exception.Message
            );
        }
    }

    private async void ExportGuardianTemplate_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is not MainWindowViewModel viewModel
            || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage
        )
        {
            return;
        }

        string defaultPath = viewModel.Guardian.TemplateAuthoring.DefaultCatalogPath;
        string defaultDirectory = Path.GetDirectoryName(defaultPath)!;
        IStorageFolder? suggestedFolder = null;
        try
        {
            Directory.CreateDirectory(defaultDirectory);
            suggestedFolder = await storage.TryGetFolderFromPathAsync(defaultDirectory);
        }
        catch (Exception exception)
            when (exception is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // The picker remains usable even if its suggested folder cannot be prepared.
        }
        IStorageFile? file = await storage.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                Title = LocalizationCatalog.Translate("Save Guardian map catalog"),
                SuggestedStartLocation = suggestedFolder,
                SuggestedFileName = Path.GetFileName(defaultPath),
                DefaultExtension = "json",
                FileTypeChoices =
                [
                    new FilePickerFileType(LocalizationCatalog.Translate("JSON catalog")) { Patterns = ["*.json"] },
                ],
            }
        );
        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await viewModel.Guardian.TemplateAuthoring.ExportAsync(path);
        }
    }

    private async void ChooseGuardianTemplateBackground_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is not MainWindowViewModel viewModel
            || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage
        )
        {
            return;
        }

        string backgroundDirectory = viewModel.Guardian.TemplateAuthoring.ManagedBackgroundDirectory;
        IStorageFolder? suggestedFolder = null;
        try
        {
            Directory.CreateDirectory(backgroundDirectory);
            suggestedFolder = await storage.TryGetFolderFromPathAsync(backgroundDirectory);
        }
        catch (Exception exception)
            when (exception is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // The picker remains usable even if its suggested folder cannot be prepared.
        }
        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = LocalizationCatalog.Translate("Choose Guardian map background"),
                AllowMultiple = false,
                SuggestedStartLocation = suggestedFolder,
                FileTypeFilter =
                [
                    new FilePickerFileType(LocalizationCatalog.Translate("PNG image"))
                    {
                        Patterns = ["*.png"],
                        MimeTypes = ["image/png"],
                    },
                ],
            }
        );
        string? path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            viewModel.Guardian.TemplateAuthoring.ImportBackgroundImage(path);
        }
    }

    private async void CopyShareBundle_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Guardian.CopyShareArchivePathAsync();
        }
    }

    private async void OpenShareFolder_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is not MainWindowViewModel viewModel
            || viewModel.Guardian.ShareArchivePath is not string archivePath
        )
        {
            return;
        }

        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            ILauncher launcher =
                TopLevel.GetTopLevel(this)?.Launcher
                ?? throw new InvalidOperationException("The desktop launcher is not available.");
            var directory = new DirectoryInfo(Path.GetDirectoryName(archivePath)!);
            bool launched = await launcher.LaunchDirectoryInfoAsync(directory);
            viewModel.Guardian.ReportShareLaunch(
                launched
                    ? "Opened the Guardian survey bundle folder."
                    : "The Guardian survey bundle folder could not be opened."
            );
        }
        catch (Exception exception)
            when (exception
                    is InvalidOperationException
                        or IOException
                        or NotSupportedException
                        or UnauthorizedAccessException
            )
        {
            viewModel.Guardian.ReportShareLaunch(
                "The Guardian survey bundle folder could not be opened: " + exception.Message
            );
        }
    }

    private async void CopyShareBundleFile_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is not MainWindowViewModel viewModel
            || viewModel.Guardian.ShareArchivePath is not string archivePath
        )
        {
            return;
        }

        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            TopLevel topLevel =
                TopLevel.GetTopLevel(this)
                ?? throw new InvalidOperationException("The desktop clipboard is not available.");
            IClipboard clipboard =
                topLevel.Clipboard ?? throw new InvalidOperationException("The desktop clipboard is not available.");
            IStorageFile file =
                await topLevel.StorageProvider.TryGetFileFromPathAsync(archivePath)
                ?? throw new FileNotFoundException(
                    "The prepared Guardian survey bundle no longer exists.",
                    archivePath
                );
            await clipboard.SetFileAsync(file);
            viewModel.Guardian.ReportShareLaunch("Copied the Guardian survey ZIP as a file attachment.");
        }
        catch (Exception exception)
            when (exception
                    is InvalidOperationException
                        or IOException
                        or NotSupportedException
                        or UnauthorizedAccessException
            )
        {
            viewModel.Guardian.ReportShareLaunch(
                "The Guardian survey bundle file could not be copied: " + exception.Message
            );
        }
    }

    private async void OpenShareDiscord_Click(object? sender, RoutedEventArgs eventArgs)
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
            bool launched;
            try
            {
                launched = await launcher.LaunchUriAsync(GuardianSurveyDiscordChannelUri);
            }
            catch (NotSupportedException)
            {
                launched = false;
            }

            if (!launched)
            {
                launched = await launcher.LaunchUriAsync(GuardianSurveyDiscordInviteUri);
            }
            viewModel.Guardian.ReportShareLaunch(
                launched
                    ? "Opened the Guardian survey Discord channel."
                    : "The Guardian survey Discord channel could not be opened."
            );
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            viewModel.Guardian.ReportShareLaunch(
                "The Guardian survey Discord channel could not be opened: " + exception.Message
            );
        }
    }

    private async Task OpenGuideAsync(string address, string label)
    {
        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            ILauncher launcher =
                TopLevel.GetTopLevel(this)?.Launcher
                ?? throw new InvalidOperationException("The desktop link launcher is not available.");
            await launcher.LaunchUriAsync(new Uri(address));
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or UriFormatException or NotSupportedException)
        {
            if (DataContext is MainWindowViewModel viewModel)
            {
                viewModel.RamTah.ReportGuideLaunchFailure(
                    $"The {LocalizationCatalog.TranslateLabel(label)} guide could not be opened: {exception.Message}"
                );
            }
        }
    }

    private async Task OpenSelectedSiteLinkAsync(Func<GuardianViewModel, Uri?> addressSelector, string label)
    {
        if (DataContext is not MainWindowViewModel main || addressSelector(main.Guardian) is not { } address)
        {
            return;
        }

        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            ILauncher launcher =
                TopLevel.GetTopLevel(this)?.Launcher
                ?? throw new InvalidOperationException("The desktop link launcher is not available.");
            bool launched = await launcher.LaunchUriAsync(address);
            main.Guardian.ReportSelectedSiteLaunch(
                launched
                    ? $"Opened the selected system at {LocalizationCatalog.TranslateLabel(label)}."
                    : $"The selected system could not be opened at {LocalizationCatalog.TranslateLabel(label)}."
            );
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or UriFormatException or NotSupportedException)
        {
            main.Guardian.ReportSelectedSiteLaunch(
                $"The selected system could not be opened at {LocalizationCatalog.TranslateLabel(label)}: "
                    + exception.Message
            );
        }
    }
}
