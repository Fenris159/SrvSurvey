using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using SrvSurvey.Core.Exploration.History;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Localization;

/// <summary>Checks which text the real views keep as written and which they translate.</summary>
[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizedViewNamesTests : IDisposable
{
    public LocalizedViewNamesTests()
    {
        LocalizationCatalog.Initialize("de");
    }

    [AvaloniaFact]
    public void PresetNamesAndBookmarkNotesStayAsWritten()
    {
        const string words = "No notes";
        Assert.NotEqual(words, LocalizationCatalog.Translate(words));

        Assert.Contains(
            words,
            ShownText(
                new MiningView(),
                "AnnouncementPresetRows",
                new MiningAnnouncementPresetRowViewModel(words, "Summary")
            )
        );
        Assert.Contains(
            words,
            ShownText(new BookmarksView(), "BookmarkRows", new GalacticBookmark { System = "Sol", Notes = words })
        );
    }

    [AvaloniaFact]
    public void ProjectStatusFiltersAreTranslated()
    {
        string[] shown = ShownText(
            new ColonizationView(),
            "ProjectBuildFilter",
            new ColonizationProjectBuildOption(ColonizationProjectBuildFilter.Building, "Building")
        );

        Assert.Equal(["Im Bau"], shown);
    }

    [AvaloniaFact]
    public async Task PaidReceiptsTranslateTheirTotals()
    {
        string data = Path.Combine(Path.GetTempPath(), "SrvSurvey-paid-view-" + Guid.NewGuid());
        await using var model = new ExplorationHistoryViewModel(data, new CommanderProfileStore(data), () => []);
        var row = new ExplorationHistoryRowViewModel(
            new()
            {
                Status = ExplorationDataStatus.Paid,
                ScannedBodies = 1,
                Payment = new(100, 1, 1, 0, ["Alpha"], true),
            },
            model.CloseDetailsCommand
        );

        string[] shown = ShownText(new ExplorationHistoryView(), "ExplorationHistoryRows", row);

        foreach (string total in new[] { row.Title, row.ReceiptTravel, row.Contents })
        {
            Assert.NotEqual(total, LocalizationCatalog.Translate(total));
            Assert.Contains(LocalizationCatalog.Translate(total), shown);
        }
    }

    [AvaloniaFact]
    public void CarrierSystemEntryTranslatesItsOwnMessages()
    {
        var window = new ColonizationCarrierManifestWindow();

        Assert.False(LocalizationBehavior.GetIsName(window.FindControl<SystemNameEntry>("CarrierSystem")!));
    }

    [AvaloniaFact]
    public void SettingsSearchFindsEveryCardByItsTranslatedHeading()
    {
        var view = new SettingsView();
        var settings = new SettingsWorkspaceViewModel();

        foreach (SettingsSearchEntry entry in settings.SearchCatalog)
        {
            TextBlock? heading = view.FindControl<Control>(entry.HighlightControlName)!
                .GetLogicalDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(text => text.Classes.Contains("card-title"));
            if (heading?.Text is not { } shown)
            {
                continue;
            }

            settings.SearchQuery = LocalizationCatalog.Translate(shown);
            Assert.Contains(
                settings.GroupedSearchResults.SelectMany(group => group.Results),
                result => result.Title == entry.Title
            );
        }
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
    }

    private static string[] ShownText(Control view, string listName, object item)
    {
        ItemsControl list = view.FindControl<ItemsControl>(listName)!;
        var window = new Window
        {
            Content = new ContentControl { Content = item, ContentTemplate = list.ItemTemplate },
        };
        try
        {
            window.Show();
            return window
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(text => text.Text ?? string.Empty)
                .ToArray();
        }
        finally
        {
            window.Close();
        }
    }
}
