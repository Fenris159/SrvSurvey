using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Exploration.History;
using SrvSurvey.Core.Mining;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Quests;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Tests.ViewModels;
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
    public void CarrierAndProjectNamesInTheCommodityOverlayStayAsWritten()
    {
        string[] shown = ShownOverlayText("Outpost - Gold", ["Outpost - Gold", "Solace at Dawn"], "Solace at Dawn");

        Assert.Contains("OUTPOST -\nGOLD", shown);
        Assert.Contains("› Solace at Dawn", shown);
        Assert.Contains(shown, text => text.EndsWith("\nSolace at Dawn", StringComparison.Ordinal));
    }

    /// <summary>A name can be the same as a commodity or another entry of the catalog.</summary>
    [AvaloniaFact]
    public void CarrierNamesInTheBuildPreviewStayAsWritten()
    {
        const string words = "No notes";

        string[] shown = ShownText(
            new ColonizationProjectPreviewWindow(),
            "CarrierReadyLegend",
            new PreviewCarrierReadiness(1, words, 12)
        );

        Assert.Equal([$"{words} · 12 t"], shown);
    }

    [AvaloniaTheory]
    [InlineData("Pride of Sol", "Pride of Sol")]
    [InlineData("Gold", "Gold")]
    [InlineData("Destination not reported", "Ziel nicht gemeldet")]
    public void OnlyAMissingPlaceNameIsTranslated(string name, string expected)
    {
        var heading = new TextBlock();
        LocalizationBehavior.SetIsName(heading, true);
        heading.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding { Source = name });

        Assert.Equal([expected], ShownText(heading));
    }

    [AvaloniaTheory]
    [InlineData("Construction site", "BAUSTELLE")]
    [InlineData("2 projects", "2 PROJEKTE")]
    public void CommodityOverlayTitlesOfTheAppAreTranslated(string title, string expected)
    {
        Assert.Contains(expected, ShownOverlayText(title, ["One", "Two"], "Carrier"));
    }

    [AvaloniaFact]
    public void CommodityOverlayTitleForManyProjectsIsTranslated()
    {
        string[] projects = Enumerable.Range(1, 9).Select(number => $"Project {number}").ToArray();

        Assert.Contains("9 PROJEKTE", ShownOverlayText("9 projects", projects, "Carrier"));
    }

    [AvaloniaFact]
    public void SuperpowersAreTranslated()
    {
        var row = new FrontierReputationRowViewModel("Federation", "100%", string.Empty);

        Assert.Contains("Föderation", ShownText(new FrontierCommanderTabView(), "CommanderFactionRows", row));
    }

    [AvaloniaFact]
    public void QuestMessagesStayAsWritten()
    {
        const string words = "No notes";
        var message = new QuestMessageRowViewModel(
            new QuestRuntimeMessageSnapshot(
                new RavenQuestReference("author", "quest", 1),
                "message",
                DateTimeOffset.UnixEpoch,
                words,
                words,
                words,
                null,
                new Dictionary<string, string>(),
                new HashSet<string>(),
                false,
                null
            )
        );

        string[] shown = ShownText(new QuestView(), "QuestMessageRows", message);

        Assert.Equal(2, shown.Count(text => text == words));
        Assert.Contains(LocalizationCatalog.Translate("UNREAD"), shown);
    }

    private static string[] ShownOverlayText(string title, string[] projects, string carrier)
    {
        var model = new ColonizationCommodityOverlayViewModel();
        model.Apply(
            new ColonizationCommodityPlan
            {
                Title = title,
                ProjectNames = projects,
                FleetCarriers = [new ColonizationFleetCarrier { Name = "ABC-123", DisplayName = carrier }],
                Rows = [],
            },
            null
        );
        return ShownText(new ColonizationCommodityOverlayPresentation { DataContext = model });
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

    /// <summary>These names are only shown if there is one, so a word such as "Unknown" is always a name.</summary>
    [AvaloniaTheory]
    [InlineData("Unknown", "Unknown")]
    [InlineData(null, "Kein Kommandant geladen")]
    public void CommanderNamesInTheUploadSettingsStayAsWritten(string? name, string expected)
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null);
        model.Inara.SetCommanderProfile(name is null ? null : "F123", name, true, null);
        model.Edsm.SetCommanderProfile(name is null ? null : "F123", name, true, null);
        var view = new SettingsView { DataContext = model };
        var window = new Window { Content = view };
        try
        {
            window.Show();
            Assert.Equal(expected, HeadingAbove(view, "InaraApiKeyTextBox"));
            Assert.Equal(expected, HeadingAbove(view, "EdsmApiKeyTextBox"));
        }
        finally
        {
            window.Close();
        }
    }

    private static string? HeadingAbove(SettingsView view, string textBox) =>
        view.FindControl<TextBox>(textBox)!
            .GetLogicalAncestors()
            .OfType<StackPanel>()
            .First()
            .Children.OfType<TextBlock>()
            .First()
            .Text;

    [AvaloniaFact]
    public void CarrierNamesInTheManifestStayAsWritten()
    {
        const string name = "No notes";

        Assert.Contains(
            name,
            ShownText(new ColonizationCarrierManifestWindow(), "CarrierSelector", new CarrierManifestChoice(42, name))
        );
    }

    /// <summary>A log holds file names and error texts, and it is searched again after every new entry.</summary>
    [AvaloniaFact]
    public void TheSessionLogIsNotTranslated()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null);
        var view = new DiagnosticsView { DataContext = model };

        TextBlock log = view.GetLogicalDescendants()
            .OfType<TextBlock>()
            .Single(text =>
                LocalizationBehavior.GetIsUserText(text) && text.FontFamily.FamilyNames.Contains("Consolas")
            );

        Assert.Equal(model.DiagnosticsLog.LogText, log.Text);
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
        return ShownText(new ContentControl { Content = item, ContentTemplate = list.ItemTemplate });
    }

    private static string[] ShownText(Control content)
    {
        var window = new Window { Content = content };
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
