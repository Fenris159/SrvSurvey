using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SrvSurvey.Core.Network;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Views;

public sealed partial class BoxelView : UserControl
{
    private BoxelSearchLibraryWindow? boxelSearchLibraryWindow;
    private BoxelStatsWindow? boxelStatsWindow;
    private ExpectedSystemsInformationWindow? expectedSystemsInformationWindow;

    public BoxelView()
    {
        InitializeComponent();
        AddHandler(
            PointerWheelChangedEvent,
            BoxelView_PointerWheelChanged,
            RoutingStrategies.Tunnel,
            handledEventsToo: true
        );
        AttachedToVisualTree += (_, _) => ConnectClipboard();
        DetachedFromVisualTree += (_, _) =>
        {
            (DataContext as MainWindowViewModel)?.BoxelSearch.Galaxy.Cancel();
            DisconnectClipboard();
        };
        DataContextChanged += (_, _) => ConnectClipboard();
    }

    private static void BoxelView_PointerWheelChanged(object? sender, PointerWheelEventArgs eventArgs)
    {
        BoxelSystemActionMenu.DismissActiveMenuForScroll();
    }

    private void ConnectClipboard()
    {
        if (DesktopExternalEffectPolicy.IsAllowed && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.BoxelClipboard.SetWriter(WriteClipboardAsync);
        }
    }

    private void DisconnectClipboard()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.BoxelClipboard.SetWriter(null);
        }
    }

    private void LastSystemAvailable_LostFocus(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (!ApplyLastSystemAvailableButton.IsFocused)
                    {
                        viewModel.BoxelSearch.RestoreLastSystemAvailable();
                    }
                },
                DispatcherPriority.Background
            );
        }
    }

    private void ApplyLastSystemAvailable_LostFocus(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (!LastSystemAvailableTextBox.IsFocused)
                    {
                        viewModel.BoxelSearch.RestoreLastSystemAvailable();
                    }
                },
                DispatcherPriority.Background
            );
        }
    }

    private void SystemPageList_SelectionChanged(object? sender, SelectionChangedEventArgs eventArgs)
    {
        if (eventArgs.AddedItems.Count > 0 && SystemPagePickerButton.Flyout is PopupFlyoutBase flyout)
        {
            flyout.Hide();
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

    private void TopBoxelTextBox_KeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (eventArgs.Key == Key.Down)
        {
            viewModel.BoxelSearch.MoveSystemSuggestionSelection(1);
            eventArgs.Handled = viewModel.BoxelSearch.HasSystemNameSuggestions;
        }
        else if (eventArgs.Key == Key.Up)
        {
            viewModel.BoxelSearch.MoveSystemSuggestionSelection(-1);
            eventArgs.Handled = viewModel.BoxelSearch.HasSystemNameSuggestions;
        }
        else if (eventArgs.Key == Key.Enter)
        {
            eventArgs.Handled = viewModel.BoxelSearch.SelectCurrentSystemSuggestion();
        }
        else if (eventArgs.Key == Key.Escape && viewModel.BoxelSearch.HasSystemNameSuggestions)
        {
            viewModel.BoxelSearch.DismissSystemSuggestions();
            eventArgs.Handled = true;
        }
    }

    private void SystemSuggestion_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is MainWindowViewModel viewModel
            && sender is Button { DataContext: SystemNameSuggestion suggestion }
        )
        {
            viewModel.BoxelSearch.SelectSystemSuggestion(suggestion);
            TopBoxelTextBox.Focus();
        }
    }

    private void UseGalaxySystem_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is MainWindowViewModel main
            && sender is Button { DataContext: GalaxySearchHit hit }
            && main.BoxelSearch.PrepareGalaxySurvey(hit)
        )
        {
            BoxelTabs.SelectedIndex = 0;
            Dispatcher.UIThread.Post(
                () =>
                {
                    TopBoxelTextBox.Focus();
                    TopBoxelTextBox.BringIntoView();
                },
                DispatcherPriority.Loaded
            );
        }
    }

    private async void SaveProgress_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        try
        {
            SaveBoxelProgressResult result = await viewModel.BoxelSearch.SaveProgressAsync();
            if (result != SaveBoxelProgressResult.RequiresDetails || TopLevel.GetTopLevel(this) is not Window owner)
            {
                return;
            }

            var dialog = new SaveBoxelSearchDialog(viewModel.BoxelSearch.SuggestedSaveName);
            BoxelSearchSaveDialogResult? details = await dialog.ShowDialog<BoxelSearchSaveDialogResult?>(owner);
            if (details is not null)
            {
                await viewModel.BoxelSearch.SaveProgressAsync(details.Name, details.Notes);
            }
        }
        catch (Exception exception)
        {
            viewModel.BoxelSearch.ReportSaveProgressFailure(exception.Message);
        }
    }

    private void ResumeSearch_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is not MainWindowViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        if (boxelSearchLibraryWindow is not null)
        {
            boxelSearchLibraryWindow.Activate();
            return;
        }

        var library = new BoxelSearchLibraryViewModel(viewModel.BoxelSearchSession, viewModel.BoxelSurveyStats);
        library.StatisticsRequested += async (_, request) =>
        {
            try
            {
                await OpenStatisticsAsync(viewModel, owner, request);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                ReportStatsFailure(viewModel, exception);
            }
        };
        boxelSearchLibraryWindow = new BoxelSearchLibraryWindow { DataContext = library };
        boxelSearchLibraryWindow.Closed += (_, _) =>
        {
            library.Dispose();
            boxelSearchLibraryWindow = null;
        };
        boxelSearchLibraryWindow.Show(owner);
    }

    internal async void BoxelStats_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is not MainWindowViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        try
        {
            if (boxelStatsWindow is not null)
            {
                if (boxelStatsWindow.DataContext is BoxelSurveyStatsViewModel existing)
                {
                    await existing.InitializeAsync();
                }

                boxelStatsWindow.Activate();
                return;
            }

            (BoxelSurveyStatsViewModel? stats, BoxelStatsWindow? window) = CreateStatsWindow(viewModel);
            await InitializeStatsWindowAsync(stats, () => stats.InitializeAsync());
            ShowStatsWindow(window, owner);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReportStatsFailure(viewModel, exception);
        }
    }

    private async Task OpenStatisticsAsync(
        MainWindowViewModel viewModel,
        Window owner,
        BoxelSurveyStatsFocusRequest request
    )
    {
        if (boxelStatsWindow?.DataContext is BoxelSurveyStatsViewModel existing)
        {
            await existing.FocusPrefixesAsync(request.Prefixes, request.LowMassCode);
            boxelStatsWindow.Activate();
            return;
        }

        (BoxelSurveyStatsViewModel? stats, BoxelStatsWindow? window) = CreateStatsWindow(viewModel);
        await InitializeStatsWindowAsync(stats, () => stats.FocusPrefixesAsync(request.Prefixes, request.LowMassCode));
        ShowStatsWindow(window, owner);
    }

    private (BoxelSurveyStatsViewModel Stats, BoxelStatsWindow Window) CreateStatsWindow(MainWindowViewModel viewModel)
    {
        var stats = new BoxelSurveyStatsViewModel(
            viewModel.BoxelSurveyStats,
            new BoxelSurveyStatsSettingsStore(viewModel.AppDataPaths.UiSettingsPath),
            viewModel.BoxelSearch,
            viewModel.JournalFolderPath,
            () => viewModel.CurrentJournalPath
        );
        var window = new BoxelStatsWindow { DataContext = stats };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(boxelStatsWindow, window))
            {
                boxelStatsWindow = null;
            }
        };
        return (stats, window);
    }

    private static async Task InitializeStatsWindowAsync(BoxelSurveyStatsViewModel stats, Func<Task> initialize)
    {
        try
        {
            await initialize();
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            stats.ReportStatus("Could not open boxel statistics: " + exception.Message);
        }
    }

    private void ShowStatsWindow(BoxelStatsWindow window, Window owner)
    {
        window.Show(owner);
        boxelStatsWindow = window;
    }

    private void ReportStatsFailure(MainWindowViewModel viewModel, Exception exception)
    {
        if (boxelStatsWindow?.DataContext is BoxelSurveyStatsViewModel stats)
        {
            stats.ReportStatus("Could not open boxel statistics: " + exception.Message);
            return;
        }

        viewModel.BoxelSearch.ReportStatisticsFailure(exception.Message);
    }

    private async void VoxStellar_Click(object? sender, RoutedEventArgs eventArgs)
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
            if (!await launcher.LaunchUriAsync(WellKnownUris.VoxStellarWebsite))
            {
                throw new InvalidOperationException("The default browser declined the request.");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            viewModel.VoxStellar.ReportLinkFailure(exception.Message);
        }
    }

    private void VoxStellarInfo_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new VoxStellarInformationWindow().Show(owner);
        }
    }

    private void ExpectedSystemsInfo_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        if (expectedSystemsInformationWindow is not null)
        {
            expectedSystemsInformationWindow.Activate();
            return;
        }

        expectedSystemsInformationWindow = new ExpectedSystemsInformationWindow();
        expectedSystemsInformationWindow.Closed += (_, _) => expectedSystemsInformationWindow = null;
        expectedSystemsInformationWindow.Show(owner);
    }
}
