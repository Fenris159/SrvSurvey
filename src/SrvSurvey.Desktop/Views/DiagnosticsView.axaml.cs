using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SrvSurvey.Core.Network;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Views;

public sealed partial class DiagnosticsView : UserControl
{
    private DiagnosticsLogViewModel? connectedViewModel;
    private JournalInspectorViewModel? connectedInspector;
    private ReleaseUpdateViewModel? connectedReleaseUpdates;

    public DiagnosticsView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => ConnectPlatformServices();
        DetachedFromVisualTree += (_, _) => DisconnectPlatformServices();
        DataContextChanged += (_, _) => ConnectPlatformServices();
    }

    private void DiagnosticsTabs_SelectionChanged(object? sender, SelectionChangedEventArgs eventArgs)
    {
        DiagnosticsPageScroller?.ScrollToHome();
    }

    /// <summary>
    /// Attaches clipboard and launcher delegates to the active diagnostics models when desktop effects are allowed.
    /// </summary>
    private void ConnectPlatformServices()
    {
        DisconnectPlatformServices();
        if (DataContext is MainWindowViewModel viewModel)
        {
            connectedViewModel = viewModel.DiagnosticsLog;
            connectedInspector = viewModel.JournalInspector;
            connectedReleaseUpdates = viewModel.ReleaseUpdates;
            if (DesktopExternalEffectPolicy.IsAllowed)
            {
                connectedViewModel.SetPlatformServices(WriteClipboardAsync, LaunchDirectoryAsync);
                connectedInspector.SetClipboardWriter(WriteClipboardAsync);
                connectedReleaseUpdates.SetUriLauncher(LaunchUriAsync);
                connectedReleaseUpdates.SetClipboardWriter(WriteClipboardAsync);
            }
        }
    }

    /// <summary>Releases platform delegates when the view detaches or switches diagnostics models.</summary>
    private void DisconnectPlatformServices()
    {
        connectedViewModel?.SetPlatformServices(null, null);
        connectedInspector?.SetClipboardWriter(null);
        connectedReleaseUpdates?.SetUriLauncher(null);
        connectedReleaseUpdates?.SetClipboardWriter(null);
        connectedViewModel = null;
        connectedInspector = null;
        connectedReleaseUpdates = null;
    }

    private async Task WriteClipboardAsync(string text)
    {
        IClipboard clipboard =
            TopLevel.GetTopLevel(this)?.Clipboard
            ?? throw new InvalidOperationException("The desktop clipboard is not available.");
        await clipboard.SetTextAsync(text);
        await clipboard.FlushAsync();
    }

    private Task<bool> LaunchDirectoryAsync(DirectoryInfo directory)
    {
        ILauncher launcher =
            TopLevel.GetTopLevel(this)?.Launcher
            ?? throw new InvalidOperationException("The desktop launcher is not available.");
        return launcher.LaunchDirectoryInfoAsync(directory);
    }

    private Task<bool> LaunchUriAsync(Uri uri)
    {
        ILauncher launcher =
            TopLevel.GetTopLevel(this)?.Launcher
            ?? throw new InvalidOperationException("The desktop launcher is not available.");
        return launcher.LaunchUriAsync(uri);
    }

    private async void ReleaseNotes_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is not MainWindowViewModel viewModel
            || !viewModel.ReleaseUpdates.HasReleaseNotes
            || TopLevel.GetTopLevel(this) is not Window owner
        )
        {
            return;
        }

        var dialog = new ReleaseNotesDialog(
            $"SrvSurvey-XP {viewModel.ReleaseUpdates.LatestVersion}",
            viewModel.ReleaseUpdates.ReleaseNotes
        );
        await dialog.ShowDialog(owner);
    }

    /// <summary>Opens the installed build's bundled notes in an owned dialog without an update check.</summary>
    private async void InstalledReleaseNotes_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel && TopLevel.GetTopLevel(this) is Window owner)
        {
            var dialog = new ReleaseNotesDialog(
                $"SrvSurvey-XP {viewModel.ReleaseUpdates.CurrentVersion}",
                ReleaseUpdateViewModel.InstalledReleaseNotes
            );
            await dialog.ShowDialog(owner);
        }
    }

    private async void ChooseVisitedStarsCache_Click(object? sender, RoutedEventArgs eventArgs)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = LocalizationCatalog.Translate("Choose Elite VisitedStarsCache.dat"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(LocalizationCatalog.Translate("Elite visited-stars cache"))
                    {
                        Patterns = ["VisitedStarsCache.dat"],
                    },
                ],
            }
        );
        IStorageFile? file = files.Count > 0 ? files[0] : null;
        if (file is not null)
        {
            viewModel.VisitedStarsCache.TargetPath = file.Path.LocalPath;
        }
    }

    private async void ExportJournalReplay_Click(object? sender, RoutedEventArgs eventArgs)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (
            topLevel?.StorageProvider is null
            || DataContext is not MainWindowViewModel viewModel
            || !viewModel.JournalHistory.HasEvents
        )
        {
            return;
        }

        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                Title = LocalizationCatalog.Translate("Export diagnostic journal replay"),
                SuggestedFileName = $"SrvSurvey-replay-{DateTime.UtcNow:yyyyMMdd-HHmmss}.srvreplay",
                DefaultExtension = "srvreplay",
                FileTypeChoices =
                [
                    new FilePickerFileType(LocalizationCatalog.Translate("SrvSurvey replay package"))
                    {
                        Patterns = ["*.srvreplay"],
                        MimeTypes = ["application/zip"],
                    },
                ],
            }
        );
        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await viewModel.JournalHistory.ExportAsync(path);
        }
    }

    private async void OpenVisitedStarsWebsite_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (!DesktopExternalEffectPolicy.IsAllowed)
        {
            return;
        }

        ILauncher? launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher is not null)
        {
            await launcher.LaunchUriAsync(WellKnownUris.EdGalaxyVisitedStars);
        }
    }
}
