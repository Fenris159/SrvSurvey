using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using SrvSurvey.Core.Exploration.History;
using SrvSurvey.Core.Mining;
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
    public void RingNotesFromABookmarkStayAsWritten()
    {
        const string words = "No notes";
        var ring = new MiningRing
        {
            System = "Sol",
            Body = "Sol 1 A Ring",
            Reserve = "Pristine",
            Overlaps = words,
            ResourceExtractionSites = words,
            Hotspots = { ["Platinum"] = 3 },
        };

        string[] rings = ShownText(new MiningSearchView(), "RingResults", ring);
        string[] spots = ShownText(new MiningSearchView(), "PlatinumResults", PlatinumSpotRowViewModel.Create(ring));

        Assert.Equal(2, rings.Count(text => text == words));
        Assert.Equal(2, spots.Count(text => text == words));
        Assert.Contains(spots, text => text.Contains($" · {words} · {words} · ", StringComparison.Ordinal));
        Assert.Contains(LocalizationCatalog.Translate("Pristine"), rings);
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

        // Start from the view, so that a card without a search entry fails too.
        TextBlock[] headings = view.GetLogicalDescendants()
            .OfType<TextBlock>()
            .Where(text => text.Classes.Contains("card-title") && !string.IsNullOrEmpty(text.Text))
            .ToArray();
        Assert.True(headings.Length > 20);
        Assert.All(
            headings,
            heading =>
            {
                string card = heading
                    .GetLogicalAncestors()
                    .OfType<Control>()
                    .Select(control => control.Name)
                    .First(name => !string.IsNullOrEmpty(name))!;
                settings.SearchQuery = LocalizationCatalog.Translate(heading.Text);

                Assert.Contains(
                    settings.GroupedSearchResults.SelectMany(group => group.Results),
                    result => result.HighlightControlName == card
                );
            }
        );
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
                .Where(text => text.IsEffectivelyVisible)
                .Select(text => text.Text ?? string.Empty)
                .ToArray();
        }
        finally
        {
            window.Close();
        }
    }
}
