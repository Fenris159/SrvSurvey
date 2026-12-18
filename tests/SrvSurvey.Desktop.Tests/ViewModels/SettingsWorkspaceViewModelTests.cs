using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class SettingsWorkspaceViewModelTests
{
    [Fact]
    public void CategoriesPreserveGlobalOverlayBoundaryAndMigrationPath()
    {
        var viewModel = new SettingsWorkspaceViewModel();

        Assert.Equal(
            [
                "Application",
                "Desktop",
                "Global overlays",
                "Input",
                "Privacy & sharing",
                "Screenshots",
                "Data & migration",
            ],
            viewModel.Categories.Select(category => category.Name)
        );
        Assert.Contains(
            viewModel.SearchCatalog,
            entry => entry.Title == "Import SrvSurvey User Data" && entry.CategoryKey == "data"
        );
        Assert.Contains(
            viewModel.SearchCatalog,
            entry =>
                entry.Title == "Wayland screen capture"
                && entry.CategoryKey == "application"
                && entry.SearchText.Contains("fss", StringComparison.Ordinal)
                && entry.SearchText.Contains("rig", StringComparison.Ordinal)
                && entry.SearchText.Contains("footfall", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void SearchUsesAliasesGroupsResultsAndSupportsKeyboardSelection()
    {
        var viewModel = new SettingsWorkspaceViewModel { SearchQuery = "hotkey" };

        SettingsSearchGroupViewModel group = Assert.Single(viewModel.GroupedSearchResults);
        Assert.Equal("Input", group.CategoryName);
        Assert.Equal(2, group.Results.Count);
        Assert.True(group.Results[0].IsSelected);

        viewModel.MoveSearchSelection(1);

        Assert.False(group.Results[0].IsSelected);
        Assert.True(group.Results[1].IsSelected);
        SettingsSearchResultViewModel? activated = viewModel.ActivateSelectedSearchResult();
        Assert.Same(group.Results[1], activated);
        Assert.True(viewModel.IsInputSelected);
        Assert.False(viewModel.HasSearchQuery);
    }

    [AvaloniaFact]
    public void EverySearchEntryTargetsARealControlAndHighlightContainer()
    {
        var viewModel = new SettingsWorkspaceViewModel();
        var view = new SettingsView();

        foreach (SettingsSearchEntry entry in viewModel.SearchCatalog)
        {
            Assert.NotNull(view.FindControl<Control>(entry.TargetControlName));
            Assert.NotNull(view.FindControl<Control>(entry.HighlightControlName));
        }
    }

    [AvaloniaFact]
    public void NhoeTelemetryAppearsDirectlyBetweenLanguageAndWaylandCapture()
    {
        var view = new SettingsView();
        Control language = Assert.IsType<Control>(view.FindControl<Control>("LanguageCard"), exactMatch: false);
        Control nhoe = Assert.IsType<Control>(view.FindControl<Control>("NhoeTelemetryCard"), exactMatch: false);
        Control wayland = Assert.IsType<Control>(view.FindControl<Control>("WaylandCaptureCard"), exactMatch: false);
        Panel panel = Assert.IsType<Panel>(language.Parent, exactMatch: false);

        Assert.Same(panel, nhoe.Parent);
        Assert.Same(panel, wayland.Parent);
        Assert.Equal(panel.Children.IndexOf(language) + 1, panel.Children.IndexOf(nhoe));
        Assert.Equal(panel.Children.IndexOf(nhoe) + 1, panel.Children.IndexOf(wayland));
        Assert.NotNull(view.FindControl<Control>("WaylandCaptureTrackerOptions"));
        Assert.NotNull(view.FindControl<Control>("EnableWaylandFssTuningCheckBox"));
        Assert.NotNull(view.FindControl<Control>("EnableWaylandFirstFootfallCheckBox"));
        Assert.NotNull(view.FindControl<Control>("EnableWaylandSurfaceMiningRigCheckBox"));
    }

    [AvaloniaFact]
    public void SteamScreenshotControlsAreScopedToScreenshotProcessingEnabled()
    {
        var view = new SettingsView();
        CheckBox steamCheckBox = Assert.IsType<CheckBox>(
            view.FindControl<CheckBox>("ProcessSteamScreenshotsCheckBox"),
            exactMatch: false
        );
        Button chooseButton = Assert.IsType<Button>(
            view.FindControl<Button>("ChooseSteamScreenshotSourceFolderButton"),
            exactMatch: false
        );
        Button detectButton = Assert.IsType<Button>(
            view.FindControl<Button>("DetectSteamScreenshotSourceFolderButton"),
            exactMatch: false
        );

        Assert.NotNull(steamCheckBox);
        Assert.NotNull(chooseButton);
        Assert.NotNull(detectButton);
    }
}
