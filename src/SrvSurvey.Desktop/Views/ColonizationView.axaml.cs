using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Network;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Views;

public sealed partial class ColonizationView : UserControl
{
    private ColonizationSystemEditorViewModel? systemEditorConfirmationModel;
    private const string DesktopLinkLauncherUnavailable = "The desktop link launcher is not available.";
    private const string DefaultBrowserDeclined = "The default browser declined the request.";

    public ColonizationView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindSystemEditorConfirmations();
    }

    private void BindSystemEditorConfirmations()
    {
        systemEditorConfirmationModel?.BodyRemovalConfirmationRequested -= ConfirmBodyRemovalAsync;
        systemEditorConfirmationModel?.SiteRemovalConfirmationRequested -= ConfirmSiteRemovalAsync;

        systemEditorConfirmationModel = (DataContext as MainWindowViewModel)?.Colonization.SystemEditor;
        systemEditorConfirmationModel?.BodyRemovalConfirmationRequested += ConfirmBodyRemovalAsync;
        systemEditorConfirmationModel?.SiteRemovalConfirmationRequested += ConfirmSiteRemovalAsync;
    }

    private Task<bool> ConfirmBodyRemovalAsync(RavenBodyRemovalWarning warning) =>
        TopLevel.GetTopLevel(this) is Window owner
            ? new RavenBodyRemovalDialog(warning).ShowDialog<bool>(owner)
            : Task.FromResult(false);

    private Task<bool> ConfirmSiteRemovalAsync(RavenSiteRemovalConfirmation confirmation) =>
        TopLevel.GetTopLevel(this) is Window owner
            ? new RavenSiteRemovalDialog(confirmation).ShowDialog<bool>(owner)
            : Task.FromResult(false);

    private void EditorSystemDropdown_Click(object? sender, RoutedEventArgs eventArgs)
    {
        AutoCompleteBox input = this.FindControl<AutoCompleteBox>("EditorSystemName")!;
        bool open = !input.IsDropDownOpen;
        input.Focus();
        input.FilterMode = AutoCompleteFilterMode.None;
        input.IsDropDownOpen = open;
    }

    private static void EditorSystemName_TextChanged(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is AutoCompleteBox input)
        {
            input.FilterMode = AutoCompleteFilterMode.StartsWith;
        }
    }

    internal void ShowProjectLinks() => ProjectManagementCard.BringIntoView();

    private async void EditCarriers_Click(object? sender, RoutedEventArgs args) => await EditLinksAsync(sender, true);

    private async void EditCommanders_Click(object? sender, RoutedEventArgs args) =>
        await EditLinksAsync(sender, false);

    private async Task EditLinksAsync(object? sender, bool carriers)
    {
        if (
            sender is Button { DataContext: ColonizationProjectRowViewModel { CanOpenLinks: true } row }
            && DataContext is MainWindowViewModel main
            && TopLevel.GetTopLevel(this) is Window owner
        )
        {
            main.Colonization.EditingProjectLinks = true;
            try
            {
                await new ProjectLinksDialog(
                    new ProjectLinksEditor(main.Colonization, row.Project, carriers)
                ).ShowDialog(owner);
            }
            finally
            {
                main.Colonization.EditingProjectLinks = false;
                main.Colonization.UpdateCarrierLinkWarning();
            }
        }
    }

    private void UncheckProjectSelection_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Colonization.UncheckProjectSelection();
        }
    }

    /// <summary>Opens the clicked project's read-only popout without changing project selection or primary status.</summary>
    private void OpenProjectPreview_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            sender is Control { DataContext: ColonizationProjectRowViewModel row }
            && DataContext is MainWindowViewModel viewModel
        )
        {
            viewModel.Colonization.OpenProjectPreview(row.Project);
        }
    }

    /// <summary>Opens the combined live report without saving or changing the current project selection.</summary>
    private void CombinedBuildReport_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Colonization.OpenCombinedReport();
        }
    }

    private async void OpenRavenApiKeyPage_Click(object? sender, RoutedEventArgs eventArgs)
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
                ?? throw new InvalidOperationException(DesktopLinkLauncherUnavailable);
            if (!await launcher.LaunchUriAsync(new Uri(RavenColonialClient.WebsiteUri, "user")))
            {
                throw new InvalidOperationException(DefaultBrowserDeclined);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            viewModel.Colonization.ReportLinkFailure(exception.Message);
        }
    }

    private async void OpenRavenBuilds_Click(object? sender, RoutedEventArgs eventArgs)
    {
        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            ILauncher launcher =
                TopLevel.GetTopLevel(this)?.Launcher
                ?? throw new InvalidOperationException(DesktopLinkLauncherUnavailable);
            if (!await launcher.LaunchUriAsync(new Uri(RavenColonialClient.WebsiteUri, "build")))
            {
                throw new InvalidOperationException(DefaultBrowserDeclined);
            }
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or UriFormatException or NotSupportedException)
        {
            if (DataContext is MainWindowViewModel viewModel)
            {
                viewModel.Colonization.ReportLinkFailure(exception.Message);
            }
        }
    }

    private async void OpenCreatedProject_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            ColonizationProjectEditorViewModel editor = viewModel.Colonization.ProjectEditor;
            await OpenBuildPageAsync(this, editor.CreatedProjectId, editor.ReportLinkFailure);
        }
    }

    private async void OpenBuildPage_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            sender is MenuItem { DataContext: ColonizationProjectRowViewModel row }
            && DataContext is MainWindowViewModel viewModel
        )
        {
            await OpenBuildPageAsync(this, row.Project.BuildId, viewModel.Colonization.ReportLinkFailure);
        }
    }

    internal static async Task OpenBuildPageAsync(Control source, string? projectId, Action<string> reportFailure)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return;
        }

        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            ILauncher launcher =
                TopLevel.GetTopLevel(source)?.Launcher
                ?? throw new InvalidOperationException(DesktopLinkLauncherUnavailable);
            string buildId = Uri.EscapeDataString(projectId);
            if (!await launcher.LaunchUriAsync(new Uri(RavenColonialClient.WebsiteUri, $"#build={buildId}")))
            {
                throw new InvalidOperationException(DefaultBrowserDeclined);
            }
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or UriFormatException or NotSupportedException)
        {
            reportFailure(exception.Message);
        }
    }

    private async void OpenRavenSystem_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (
            DataContext is not MainWindowViewModel viewModel
            || viewModel.Colonization.SystemEditor.LoadedSystemAddress is not { } systemAddress
        )
        {
            return;
        }

        await OpenSystemEditorUriAsync(new Uri(RavenColonialClient.WebsiteUri, $"#sys={systemAddress}"), viewModel);
    }

    private async void OpenRavenUpdaterGuide_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await OpenSystemEditorUriAsync(WellKnownUris.ColonisationWiki, viewModel);
        }
    }

    private async void OpenRavenVisualizer_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await OpenSystemEditorUriAsync(new Uri(RavenColonialClient.WebsiteUri, "vis"), viewModel);
        }
    }

    private async Task OpenSystemEditorUriAsync(Uri uri, MainWindowViewModel viewModel)
    {
        try
        {
            DesktopExternalEffectPolicy.ThrowIfDisabled();
            ILauncher launcher =
                TopLevel.GetTopLevel(this)?.Launcher
                ?? throw new InvalidOperationException(DesktopLinkLauncherUnavailable);
            if (!await launcher.LaunchUriAsync(uri))
            {
                throw new InvalidOperationException(DefaultBrowserDeclined);
            }
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or UriFormatException or NotSupportedException)
        {
            viewModel.Colonization.SystemEditor.ReportLinkFailure(exception.Message);
        }
    }
}
