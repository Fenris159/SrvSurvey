using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

public sealed partial class ColonizationShoppingPresentationTests
{
    [AvaloniaTheory]
    [InlineData(1400, "monochrome-dark")]
    [InlineData(640, "monochrome-dark")]
    [InlineData(1400, "blue-light")]
    public async Task ProjectToolbarAndCarrierActionsStayOrderedWithinTheWorkspace(int width, string theme)
    {
        using var http = new HttpClient(DesignHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"event":"Loadout","CargoCapacity":500}""",
                out JournalEventEnvelope? loadout,
                out _
            )
        );
        main.Colonization.ApplyJournalEvents([loadout!]);
        main.Colonization.ProjectBuildFilter = main.Colonization.ProjectBuildOptions.Single(option =>
            option.Label == "Building"
        );
        using var preview = new DesignTheme(theme);
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 1050,
        };
        window.Classes.Add("app-window");
        try
        {
            window.Show();
            view.FindControl<ComboBox>("ProjectSystemFilter")!.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Control filters = view.FindControl<Control>("ProjectFilterFields")!;
            Control tools = view.FindControl<Control>("ProjectViewActions")!;
            Control summary = view.FindControl<Control>("ProjectSelectionSummary")!;
            Control carriers = view.FindControl<Control>("ProjectCarrierActions")!;
            Assert.NotNull(filters);
            Assert.NotNull(tools);
            Assert.NotNull(summary);
            Assert.NotNull(carriers);
            TextBlock cargo = Assert.Single(
                summary.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "Cargo required: 243,834 | 488 trips in current ship"
            );
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, cargo.TextWrapping);
            Assert.True(filters.TranslatePoint(default, summary)!.Value.Y < 0);
            Assert.True(tools.TranslatePoint(default, summary)!.Value.Y < 0);
            Assert.True(carriers.TranslatePoint(default, summary)!.Value.Y >= summary.Bounds.Height);
            AssertFitsPage(filters, view);
            AssertFitsPage(tools, view);
            AssertFitsPage(carriers, view);
            Assert.True(view.FindControl<Button>("LinkCarrierToSelectedProjectsButton")!.IsEffectivelyVisible);
            Assert.True(view.FindControl<Button>("UnlinkCarrierFromSelectedProjectsButton")!.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1400, true, "monochrome-dark")]
    [InlineData(640, false, "monochrome-dark")]
    [InlineData(1400, true, "blue-light")]
    public async Task PreparationFieldsReflowAndRetainTheReviewStep(int width, bool paired, string theme)
    {
        using var http = new HttpClient(DesignHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        ColonizationProjectEditorViewModel editor = main.Colonization.ProjectEditor;
        editor.UpdateContext(
            new(
                true,
                "Example Cmdr",
                "Sol",
                [1, 2, 3],
                new(10, 42, "Sol", "Orbital Construction Site: Hope", null, ["colonisationcontribution"]),
                new(
                    new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero),
                    10,
                    0,
                    false,
                    false,
                    [new("steel", "Steel", 100, 0, 1)]
                ),
                CurrentBodyId: 12,
                CurrentBodyName: "Sol 1"
            )
        );
        await editor.PrepareAsync();
        editor.SelectedBuild = editor.BuildOptions.Single(option => option.Build.BuildType == "no_truss");
        editor.SelectedLayout = "no_truss";
        using var preview = new DesignTheme(theme);
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 1100,
        };
        window.Classes.Add("app-window");
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Control site = view.FindControl<ComboBox>("ProjectPlannedSiteInput")!;
            TextBox name = view.FindControl<TextBox>("ProjectNameInput")!;
            Assert.NotNull(site);
            Assert.NotNull(name);
            Point offset = name.TranslatePoint(default, site)!.Value;
            if (paired)
            {
                Assert.Equal(0, offset.Y, 1);
                Assert.True(offset.X > site.Bounds.Width);
            }
            else
            {
                Assert.Equal(0, offset.X, 1);
                Assert.True(offset.Y >= site.Bounds.Height);
            }
            AssertFitsPage(name, view);
            AssertFitsPage(view.FindControl<ComboBox>("ProjectBuildTypeInput")!, view);
            AssertFitsPage(view.FindControl<TextBox>("ProjectBodyNameInput")!, view);
            name.Text = "Hope orbital port";
            Assert.Equal("Hope orbital port", editor.ProjectName);
            CheckBox include = view.FindControl<CheckBox>("LinkBuildCarriersCheckBox")!;
            include.IsChecked = true;
            Assert.True(editor.IncludeCarrierLinks);
            await editor.ReviewAsync();
            Assert.True(editor.IsConfirmationPending);
            Control confirmation = view.FindControl<Border>("ProjectPublishConfirmation")!;
            confirmation.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            confirmation.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(confirmation.IsEffectivelyVisible);
            AssertFitsPage(confirmation, view);
            Point bottom = confirmation.TranslatePoint(new Point(0, confirmation.Bounds.Height), window)!.Value;
            Assert.InRange(bottom.Y, confirmation.Bounds.Height, window.ClientSize.Height);
            Assert.Contains("Hope orbital port", editor.ConfirmationSummary);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1400, "monochrome-dark")]
    [InlineData(640, "monochrome-dark")]
    [InlineData(1400, "blue-light")]
    public async Task SystemEditorKeepsReviewReachableAndFieldsAligned(int width, string theme)
    {
        using var http = new HttpClient(DesignHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        main.Colonization.UpdateSystemContext("Sol", null, 42);
        await main.Colonization.SystemEditor.LoadAsync();
        Assert.True(main.Colonization.SystemEditor.IsLoaded);
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        using var preview = new DesignTheme(theme);
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 1050,
        };
        window.Classes.Add("app-window");
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Control review = view.FindControl<Control>("SystemReviewActions")!;
            Assert.NotNull(review);
            AssertFitsPage(review, view);
            TextBox systemInput = Assert.Single(
                view.FindControl<AutoCompleteBox>("EditorSystemName")!.GetVisualDescendants().OfType<TextBox>()
            );
            Button useCurrent = view.FindControl<Button>("UseCurrentEditorSystem")!;
            Assert.Equal(useCurrent.Bounds.Height, systemInput.Bounds.Height, 1);
            Assert.Equal(0, systemInput.TranslatePoint(default, useCurrent)!.Value.Y, 1);
            Point top = review.TranslatePoint(default, window)!.Value;
            Assert.InRange(top.Y, 0, window.ClientSize.Height - review.Bounds.Height);
            Assert.InRange(window.ClientSize.Height - top.Y - review.Bounds.Height, 0, 60);
            ScrollViewer pageScroll = Assert.Single(
                view.FindControl<StackPanel>("SystemEditorPage")!.GetVisualAncestors().OfType<ScrollViewer>()
            );
            pageScroll.Offset = new Vector(0, double.MaxValue);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal(top.Y, review.TranslatePoint(default, window)!.Value.Y, 1);
            if (width == 640)
            {
                Assert.True(pageScroll.Offset.Y > 0);
            }
            Grid header = view.FindControl<Grid>("SystemSitesHeaders")!;
            ListBox sites = view.FindControl<ListBox>("SystemSites")!;
            Grid row = sites
                .GetVisualDescendants()
                .OfType<Grid>()
                .First(grid =>
                    grid.DataContext is ColonizationSystemSiteRowViewModel && grid.ColumnDefinitions.Count == 5
                );
            Assert.Equal(header.Bounds.Width, row.Bounds.Width, 1);
            for (int i = 0; i < 5; i++)
            {
                Assert.Equal(header.ColumnDefinitions[i].ActualWidth, row.ColumnDefinitions[i].ActualWidth, 1);
            }
            TextBox input = row.Children.OfType<TextBox>().First();
            input.Text = "Hope orbital port";
            Assert.Equal("Hope orbital port", main.Colonization.SystemEditor.Sites[0].Name);
            Assert.True(main.Colonization.SystemEditor.HasLocalChanges);
            Button button = review
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(control => Equals(control.Content, "Review Raven changes"));
            Assert.True(button.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("monochrome-dark")]
    [InlineData("blue-light")]
    public async Task AShortSystemEditorKeepsPublishConfirmationReachableWithDeliveryRecovery(string theme)
    {
        string directory = Path.Combine(Path.GetTempPath(), "srvsurvey-short-review-" + Guid.NewGuid().ToString("N"));
        var paths = new AppDataPaths(
            Path.Combine(directory, "config"),
            Path.Combine(directory, "data"),
            Path.Combine(directory, "cache"),
            []
        );
        new ColonizationSettingsStore(paths.UiSettingsPath).SavePendingContributions(
            Enumerable
                .Range(0, 40)
                .Select(index => new ColonizationPendingContribution(
                    "Example Cmdr|F123|True",
                    "build-" + index,
                    "Example Cmdr",
                    new() { ["steel"] = 10 },
                    "delivery-" + index,
                    true
                ))
                .ToArray()
        );
        using var http = new HttpClient(DesignHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        main.Colonization.SetCommanderProfile("F123", true, "test-key");
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        Assert.Equal(40, main.Colonization.UnconfirmedContributions.Count);
        main.Colonization.UpdateSystemContext("Sol", null, 42);
        await main.Colonization.SystemEditor.LoadAsync();
        main.Colonization.SystemEditor.Sites[0].Name = "Reviewed orbital port";
        await main.Colonization.SystemEditor.ReviewAsync();
        Assert.True(
            main.Colonization.SystemEditor.IsPublishConfirmationPending,
            main.Colonization.SystemEditor.StatusMessage
        );
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        using var preview = new DesignTheme(theme);
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 860,
            Height = 600,
        };
        window.Classes.Add("app-window");
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ScrollViewer page = Assert.Single(
                view.FindControl<StackPanel>("SystemEditorPage")!.GetVisualAncestors().OfType<ScrollViewer>()
            );
            Assert.True(page.Viewport.Height > 0, "Publish confirmation consumed the editor viewport.");
            Border confirmation = view.FindControl<Border>("SystemPublishConfirmation")!;
            ScrollViewer footer = Assert.Single(confirmation.GetVisualAncestors().OfType<ScrollViewer>());
            Assert.True(footer.Extent.Height > footer.Viewport.Height);
            footer.ScrollToEnd();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            foreach (Button button in confirmation.GetVisualDescendants().OfType<Button>())
            {
                Assert.InRange(
                    button.TranslatePoint(default, footer)!.Value.Y,
                    0,
                    footer.Viewport.Height - button.Bounds.Height
                );
                Assert.InRange(
                    button.TranslatePoint(default, window)!.Value.Y,
                    0,
                    window.ClientSize.Height - button.Bounds.Height
                );
            }
        }
        finally
        {
            window.Close();
            await main.DisposeAsync();
            Directory.Delete(directory, true);
        }
    }

    private static RavenHandler DesignHandler() =>
        new()
        {
            ActiveProjects =
            [
                new()
                {
                    BuildId = "one",
                    BuildName = "Onufriyenko Vision",
                    BuildType = "dodec",
                    SystemName = "Synuefai CX-V c18-6",
                    SystemAddress = 1732784263842,
                    MaximumRequired = 236304,
                    RemainingRequired = 235108,
                    Commodities = new() { ["steel"] = 100000, ["water"] = 135108 },
                },
                new()
                {
                    BuildId = "two",
                    BuildName = "Chomsky Enterprise",
                    BuildType = "ares",
                    SystemName = "Synuefai CX-V c18-6",
                    SystemAddress = 1732784263842,
                    MaximumRequired = 9922,
                    RemainingRequired = 8726,
                    Commodities = new() { ["steel"] = 4000, ["water"] = 4726 },
                },
            ],
            SystemArchitect = "Example Cmdr",
            AdditionalSystems = new()
            {
                ["/api/v2/system/Synuefai%20CX-V%20c18-6"] = new ColonizationSystemRecord
                {
                    Name = "Synuefai CX-V c18-6",
                    SystemAddress = 1732784263842,
                    Architect = "Example Cmdr",
                    Bodies = [],
                    Sites = [],
                },
            },
            SystemRecord = new ColonizationSystemRecord
            {
                Name = "Sol",
                SystemAddress = 42,
                Architect = "Example Cmdr",
                Bodies = [],
                Sites =
                [
                    new()
                    {
                        Id = "one",
                        Name = "Onufriyenko Vision",
                        BodyNumber = 36,
                        BuildType = "military_settlement_medium",
                        MarketId = 4_315_444_579,
                        Status = ColonizationSystemSiteStatus.Complete,
                    },
                    new()
                    {
                        Id = "plan",
                        Name = "Hope orbital port",
                        BodyNumber = 12,
                        BuildType = "no_truss",
                        Status = ColonizationSystemSiteStatus.Plan,
                    },
                ],
            },
            LinkedCarriers =
            [
                new()
                {
                    MarketId = 42,
                    Name = "N4W-T0Z",
                    DisplayName = "DIRE ECLIPSE",
                },
                new()
                {
                    MarketId = 43,
                    Name = "BBB-222",
                    DisplayName = "Colony supplies",
                },
            ],
        };

    private static void AssertFitsPage(Control control, ColonizationView view)
    {
        Assert.NotNull(control);
        Point left = control.TranslatePoint(default, view)!.Value;
        Assert.InRange(left.X, 0, view.Bounds.Width);
        Assert.True(
            left.X + control.Bounds.Width <= view.Bounds.Width,
            $"{control.Name} extends beyond the workspace."
        );
    }

    private sealed class DesignTheme : IDisposable
    {
        private readonly string directory = Path.Combine(
            Path.GetTempPath(),
            "colonization-design-theme-" + Guid.NewGuid()
        );
        private readonly RavenThemeService themes;
        private readonly string original;

        public DesignTheme(string theme)
        {
            themes = new RavenThemeService(
                Application.Current!,
                new ThemePreferenceStore(Path.Combine(directory, "theme.json"))
            );
            original = themes.Current.Key;
            themes.Select(theme);
        }

        public void Dispose()
        {
            themes.Select(original);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(820)]
    [InlineData(1180)]
    public async Task EmbeddedMarketUsesProjectTagsReadableWishListTagsAndAResultsSummaryRow(int width)
    {
        using var http = new HttpClient(new RavenHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.MarketSearchFactory = () =>
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
                ColonizationShoppingViewModelTests.Quote(1, "water", 100),
                ColonizationShoppingViewModelTests.Quote(2, "steel", 200),
                ColonizationShoppingViewModelTests.Quote(2, "water", 200),
            ]);
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        main.Colonization.UpdateSystemContext("Sol", null, 1);
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 1000,
        };
        window.Resources["RavenControlAccentBrush"] = new SolidColorBrush(Color.Parse("#F5F5F5"));
        window.Resources["RavenTagFillBrush"] = new SolidColorBrush(Color.Parse("#B8AA7B"));
        window.Resources["RavenAccentForegroundBrush"] = new SolidColorBrush(Color.Parse("#0A0A0A"));
        window.Resources["RavenSecondaryFillBrush"] = new SolidColorBrush(Color.Parse("#262626"));
        window.Resources["RavenInteractiveHoverBrush"] = new SolidColorBrush(Color.Parse("#262626"));
        window.Resources["RavenTextBrush"] = new SolidColorBrush(Color.Parse("#E5E5E5"));
        using var coordinator = new ColonizationProjectPreviewWindowCoordinator(main.Colonization, window);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Border[] cards = view.FindControl<StackPanel>("ProjectsPage")!.Children.OfType<Border>().ToArray();
            Assert.Equal(3, cards.Length);
            Assert.Contains(
                cards[0].GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "Create a project"
            );
            Assert.Contains(
                cards[1].GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "My build projects"
            );
            Assert.Contains(cards[2].GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "LIVE DEPOT");
            view.FindControl<TabControl>("ColonizationTabs")!.SelectedIndex = 1;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            SetProjectTagSelection(view, 1, false);
            ColonizationShoppingViewModel search = main.Colonization.MarketSearchWorkspace!;
            await search.SearchAsync();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ColonizationShoppingView market = Assert.Single(
                view.GetVisualDescendants().OfType<ColonizationShoppingView>()
            );
            Button copy = market.FindControl<Button>("CopyShoppingNeeds")!;
            Button criteria = market.FindControl<Button>("ChangeShoppingCriteria")!;
            Button wishlist = market.FindControl<Button>("OpenShoppingWishList")!;
            TextBlock total = market.FindControl<TextBlock>("RemainingShoppingNeeds")!;
            Assert.Equal("110 tonnes remaining across 2 commodities", total.Text);
            Assert.Same(total.Parent, wishlist.Parent);
            Assert.Equal(criteria.Padding, copy.Padding);
            Assert.Equal(criteria.Padding, wishlist.Padding);
            Assert.DoesNotContain("link", copy.Classes);
            Grid headers = market.FindControl<Grid>("ShoppingResultsHeader")!;
            Assert.True(
                total.TranslatePoint(default, market)!.Value.Y < headers.TranslatePoint(default, market)!.Value.Y
            );
            ShoppingSupplyViewModel steel = search
                .Results[0]
                .AvailableSupplies.Single(supply => supply.Need.Commodity == "steel");
            LeftClick(
                window,
                market
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .Single(button => button.Command == steel.ToggleWishListCommand)
            );
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ShoppingSupplyViewModel chosen = search
                .Results[0]
                .AvailableSupplies.Single(supply => supply.Need.Commodity == "steel");
            Assert.True(chosen.IsWishListed);
            Button chosenTag = market
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Command == chosen.ToggleWishListCommand);
            Assert.Contains("wished", chosenTag.Classes);
            Assert.Equal(
                Color.Parse("#B8AA7B"),
                Assert.IsType<ISolidColorBrush>(chosenTag.Background, exactMatch: false).Color
            );
            TextBlock chosenLabel = Assert.Single(chosenTag.GetVisualDescendants().OfType<TextBlock>());
            Assert.Equal(
                Color.Parse("#0A0A0A"),
                Assert.IsType<ISolidColorBrush>(chosenLabel.Foreground, exactMatch: false).Color
            );
            LeftClick(window, wishlist);
            Assert.NotNull(coordinator.WishListWindow);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            LeftClick(window, chosenTag);
            Assert.Empty(search.CaptureState().WishList);
            Assert.Equal("Steel: 60, Water: 50", search.NeedsText);
        }
        finally
        {
            window.Close();
        }
    }

    private static void SetProjectTagSelection(ColonizationView view, int index, bool selected)
    {
        view.FindControl<ItemsControl>("MarketSearchProjects")!
            .GetVisualDescendants()
            .OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .ElementAt(index)
            .IsChecked = selected;
    }

    [AvaloniaFact]
    public async Task EmbeddedMarketHasTwentyRowsFullWidthTagsAndNoSelectionHighlight()
    {
        using var http = new HttpClient(new RavenHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        ColonizationMarketQuote[] quotes = Enumerable
            .Range(1, 30)
            .Select(id => ColonizationShoppingViewModelTests.Quote(id, "steel", 100))
            .ToArray();
        main.Colonization.MarketSearchFactory = () => new ColonizationShoppingViewModelTests.SearchStub(quotes);
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        main.Colonization.UpdateSystemContext("Sol", null, 1);
        main.Colonization.Projects[0].IsShoppingSelected = true;
        main.Colonization.SelectedWorkspaceTabIndex = 1;
        ColonizationShoppingViewModel model = main.Colonization.MarketSearchWorkspace!;
        await model.SearchAsync();
        Assert.Equal(30, model.Results.Count);
        foreach (ShoppingMarketRowViewModel row in model.Results)
        {
            row.IsExpanded = false;
        }
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 900,
        };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ColonizationShoppingView market = Assert.Single(
                view.GetVisualDescendants().OfType<ColonizationShoppingView>()
            );
            ListBox results = market.FindControl<ListBox>("ShoppingResults")!;
            Assert.InRange(results.Bounds.Height, 560, 720);
            Assert.True(results.Bounds.Width > market.FindControl<Grid>("ShoppingResultsHeader")!.Bounds.Width + 100);
            Assert.Equal(1180, window.Width);
            ListBoxItem collapsed = results.GetVisualDescendants().OfType<ListBoxItem>().First();
            Assert.True(
                20 * collapsed.Bounds.Height + 1 <= results.Bounds.Height,
                $"Twenty rows need {20 * collapsed.Bounds.Height + 1} pixels, past the {results.Bounds.Height} viewport."
            );
            TextBlock instruction = market.FindControl<TextBlock>("ShoppingListInstructions")!;
            Assert.Contains("click again", instruction.Text!, StringComparison.OrdinalIgnoreCase);
            results.SelectedIndex = 0;
            model.Results[0].IsExpanded = true;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ListBoxItem item = results.GetVisualDescendants().OfType<ListBoxItem>().First();
            ContentPresenter presenter = item.GetVisualDescendants().OfType<ContentPresenter>().First();
            Assert.True(presenter.Background is null or ISolidColorBrush { Color.A: 0 });
            ScrollBar bar = results
                .GetVisualDescendants()
                .OfType<ScrollBar>()
                .Single(scroll => scroll.Orientation == Avalonia.Layout.Orientation.Vertical);
            double barLeft = bar.TranslatePoint(default, results)!.Value.X;
            Button supply = results
                .GetVisualDescendants()
                .OfType<Button>()
                .First(button => button.Classes.Contains("supply-button"));
            Assert.True(supply.TranslatePoint(new Point(supply.Bounds.Width, 0), results)!.Value.X < barLeft);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SystemEditorFieldsStaySingleLineAndKeepBodyNumberReadable()
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                SystemRecord = new ColonizationSystemRecord
                {
                    Name = "Sol",
                    SystemAddress = 42,
                    Architect = "Example Cmdr",
                    Bodies = [],
                    Sites =
                    [
                        new()
                        {
                            Id = "one",
                            Name = "Emem Munitions Hub",
                            BodyNumber = 36,
                            BuildType = "military_settlement_medium",
                            MarketId = 4315444579,
                            Status = ColonizationSystemSiteStatus.Complete,
                        },
                    ],
                },
            }
        );
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        main.Colonization.UpdateSystemContext("Sol", null, 42);
        await main.Colonization.SystemEditor.LoadAsync();
        Assert.True(main.Colonization.SystemEditor.IsLoaded);
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 1000,
        };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ListBox rows = view.GetVisualDescendants()
                .OfType<ListBox>()
                .Single(list => ReferenceEquals(list.ItemsSource, main.Colonization.SystemEditor.Sites));
            ListBoxItem row = rows.GetVisualDescendants().OfType<ListBoxItem>().First();
            Assert.InRange(row.Bounds.Height, 36, 52);
            NumericUpDown body = Assert.Single(row.GetVisualDescendants().OfType<NumericUpDown>());
            Assert.InRange(body.Bounds.Width, 100, 110);
            Assert.InRange(body.Bounds.Height, 30, 40);
            Assert.Equal(36, body.Value);
            TextBox number = body.GetVisualDescendants().OfType<TextBox>().First();
            Assert.True(number.Bounds.Width >= 35);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PlannedProjectPreviewShowsCatalogNeedsWithoutALiveBuildRequest()
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                ActiveProjects = [],
                SystemRecord = new ColonizationSystemRecord
                {
                    Name = "Sol",
                    SystemAddress = 42,
                    Architect = "Example Cmdr",
                    Sites =
                    [
                        new()
                        {
                            Id = "p",
                            Name = "Test Project",
                            BuildType = "asteroid",
                            Status = ColonizationSystemSiteStatus.Plan,
                        },
                    ],
                },
            }
        );
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        main.Colonization.UpdateSystemContext("Sol", null, 42);
        Assert.Empty(main.Colonization.Projects);
        main.Colonization.ShowUnaffiliatedProjectsInCurrentSystem = true;
        await main.Colonization.CurrentSystemPlanningTask;
        ColonizationProjectRowViewModel plan = Assert.Single(main.Colonization.Projects);
        using ColonizationProjectPreviewViewModel preview = main.Colonization.CreateProjectPreview(
            plan.Project.BuildId
        );
        await preview.RefreshAsync();
        Assert.Equal("Test Project (Plan)", preview.Title);
        Assert.NotEmpty(preview.Rows);
        using ColonizationProjectPreviewViewModel combined = main.Colonization.CreateCombinedReport();
        await combined.RefreshAsync();
        Assert.NotEmpty(combined.Rows);
    }

    /// <summary>A label with its own transform must not be initialized by another label's spinner animation.</summary>
    [AvaloniaFact]
    public void SpinnerAnimationDoesNotInitializeForUnrelatedTextBlocks()
    {
        ILogSink? previousSink = Logger.Sink;
        var animationLog = new AnimationLogSink();
        Logger.Sink = animationLog;
        var view = new Views.ColonizationView();
        var transform = new ScaleTransform(1.1, 1.1);
        var label = new TextBlock { Text = "Unrelated label", RenderTransform = transform };
        Assert.IsType<Grid>(view.Content).Children.Add(label);
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 800,
        };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Assert.Same(transform, label.RenderTransform);
            Assert.Empty(animationLog.Messages);
        }
        finally
        {
            window.Close();
            Logger.Sink = previousSink;
        }
    }

    [AvaloniaFact]
    public async Task AutoRefreshButtonShowsActivityAndExplainsSessionLimits()
    {
        using var http = new HttpClient(new RavenHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        ILogSink? previousSink = Logger.Sink;
        var animationLog = new AnimationLogSink();
        Logger.Sink = animationLog;
        var view = new Views.ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 800,
        };
        window.Resources["RavenControlAccentBrush"] = new SolidColorBrush(Color.Parse("#F5F5F5"));
        window.Resources["RavenAccentForegroundBrush"] = new SolidColorBrush(Color.Parse("#0A0A0A"));
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ToggleButton toggle = view.FindControl<ToggleButton>("AutoRefreshProjects")!;
            TextBlock spinner = view.FindControl<TextBlock>("AutoRefreshSpinner")!;
            Assert.Same(view.FindControl<Button>("RefreshProjects")!.Parent, toggle.Parent);
            Assert.True(toggle.IsEnabled);
            Assert.False(toggle.IsChecked);
            Assert.False(spinner.IsVisible);
            string help = Assert.IsType<string>(ToolTip.GetTip(toggle));
            Assert.Contains("60 seconds", help);
            Assert.Contains("Session only", help);
            Assert.Contains("one hour", help);
            toggle.IsChecked = true;
            Assert.True(main.Colonization.IsAutoRefreshEnabled);
            Assert.True(spinner.IsVisible);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.All(
                toggle.GetVisualDescendants().OfType<TextBlock>(),
                label =>
                    Assert.Equal(
                        Color.Parse("#0A0A0A"),
                        Assert.IsType<ISolidColorBrush>(label.Foreground, exactMatch: false).Color
                    )
            );
            // The spinner must own the transform targeted by its animation, including after restyling.
            RotateTransform rotation = Assert.IsType<RotateTransform>(spinner.RenderTransform);
            double initialAngle = rotation.Angle;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(15);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.NotEqual(initialAngle, rotation.Angle);
            toggle.IsChecked = false;
            await main.Colonization.AutoRefreshTask;
            Assert.False(spinner.IsVisible);
            main.Colonization.IsEnabled = false;
            Assert.False(toggle.IsEnabled);
            Assert.Empty(animationLog.Messages);
        }
        finally
        {
            window.Close();
            Logger.Sink = previousSink;
        }
    }

    private sealed class AnimationLogSink : ILogSink
    {
        public List<string> Messages { get; } = [];

        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Warning && area == "Animations";

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        {
            if (IsEnabled(level, area))
            {
                Messages.Add(messageTemplate);
            }
        }

        public void Log(
            LogEventLevel level,
            string area,
            object? source,
            string messageTemplate,
            params object?[] propertyValues
        )
        {
            if (IsEnabled(level, area))
            {
                Messages.Add(messageTemplate + " " + string.Join(" ", propertyValues));
            }
        }
    }

    /// <summary>Market choices share the Projects view while filters leave the shopping selection intact.</summary>
    [AvaloniaFact]
    public async Task MarketProjectChoicesFollowProjectFiltersAndRefreshWithoutClearingSelection()
    {
        var handler = new RavenHandler
        {
            ActiveProjects =
            [
                new()
                {
                    BuildId = "one",
                    BuildName = "Sol Build",
                    SystemName = "Sol",
                },
                new()
                {
                    BuildId = "two",
                    BuildName = "Achenar Build",
                    SystemName = "Achenar",
                },
                new()
                {
                    BuildId = "complete",
                    BuildName = "Completed Build",
                    SystemName = "Sol",
                    IsComplete = true,
                },
            ],
            SystemRecord = new()
            {
                Name = "Sol",
                SystemAddress = 42,
                Architect = "Example Cmdr",
                Sites =
                [
                    new()
                    {
                        Id = "p",
                        Name = "Future Port",
                        BuildType = "asteroid",
                        Status = ColonizationSystemSiteStatus.Plan,
                    },
                ],
            },
        };
        using var http = new HttpClient(handler);
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 1000,
        };
        try
        {
            window.Show();
            TabControl tabs = view.FindControl<TabControl>("ColonizationTabs")!;
            ComboBox systems = view.FindControl<ComboBox>("ProjectSystemFilter")!;
            ComboBox stages = view.FindControl<ComboBox>("ProjectBuildFilter")!;
            stages.SelectedItem = main.Colonization.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Planning
            );
            tabs.SelectedIndex = 1;
            Assert.Single(RenderMarketProjectChoices(view, window));
            string[] selected = main.Colonization.MarketSearchWorkspace!.ProjectIds.Order().ToArray();

            tabs.SelectedIndex = 0;
            stages.SelectedItem = main.Colonization.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Building
            );
            tabs.SelectedIndex = 1;
            Assert.Equal(2, RenderMarketProjectChoices(view, window).Length);

            tabs.SelectedIndex = 0;
            systems.SelectedItem = main.Colonization.ProjectSystemOptions.Single(option => option.SystemName == "Sol");
            tabs.SelectedIndex = 1;
            Assert.Equal("Sol Build", Assert.Single(RenderMarketProjectChoices(view, window)).Content);

            tabs.SelectedIndex = 0;
            systems.SelectedItem = main.Colonization.ProjectSystemOptions.Single(option =>
                option.SystemName == "Achenar"
            );
            stages.SelectedItem = main.Colonization.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Planning
            );
            tabs.SelectedIndex = 1;
            Assert.Empty(RenderMarketProjectChoices(view, window));
            Assert.Contains(
                view.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "No projects match these filters."
            );
            Expander hiddenProjects = view.FindControl<Expander>("MarketSearchHiddenSelectionExpander")!;
            Assert.False(hiddenProjects.IsExpanded);
            hiddenProjects.IsExpanded = true;
            RenderMarketProjectChoices(view, window);
            ToggleButton hiddenSelection = view.FindControl<ItemsControl>("MarketSearchHiddenSelections")!
                .GetVisualDescendants()
                .OfType<ToggleButton>()
                .Single(button => Equals(button.Content, "Achenar Build"));
            hiddenSelection.IsChecked = false;
            RenderMarketProjectChoices(view, window);
            Assert.DoesNotContain("two", main.Colonization.MarketSearchWorkspace.ProjectIds);
            Assert.DoesNotContain(main.Colonization.HiddenShoppingSelections, row => row.Project.BuildId == "two");
            main.Colonization.Projects.Single(row => row.Project.BuildId == "two").IsShoppingSelected = true;

            main.Colonization.ProjectSystemFilter = main.Colonization.ProjectSystemOptions[0];
            Assert.Single(RenderMarketProjectChoices(view, window));
            main.Colonization.ProjectBuildFilter = main.Colonization.ProjectBuildOptions[0];
            Assert.Equal(4, RenderMarketProjectChoices(view, window).Length);
            main.Colonization.SortProjectsCommand.Execute(nameof(ColonizationProjectRowViewModel.BuildName));
            Assert.Equal(selected, main.Colonization.MarketSearchWorkspace.ProjectIds.Order());
            main.Colonization.ProjectSystemFilter = main.Colonization.ProjectSystemOptions.Single(option =>
                option.SystemName == "Sol"
            );
            main.Colonization.ProjectBuildFilter = main.Colonization.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Building
            );
            handler.ActiveProjects = handler.ActiveProjects.Where(project => project.SystemName != "Sol").ToArray();
            await main.Colonization.RefreshAsync();
            ToggleButton[] refreshed = RenderMarketProjectChoices(view, window);
            Assert.Empty(refreshed);
            Assert.Equal("Sol", main.Colonization.ProjectSystemFilter.SystemName);
            Assert.Contains("two", main.Colonization.MarketSearchWorkspace.ProjectIds);
            Assert.All(main.Colonization.Projects, row => Assert.True(row.IsShown));
        }
        finally
        {
            window.Close();
        }
    }

    private static ToggleButton[] RenderMarketProjectChoices(ColonizationView view, Window window)
    {
        SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
        return view.FindControl<ItemsControl>("MarketSearchProjects")!
            .GetVisualDescendants()
            .OfType<ToggleButton>()
            .ToArray();
    }

    [AvaloniaTheory]
    [InlineData(820)]
    [InlineData(1180)]
    public async Task ProjectToolbarFiltersBindAndKeepTheRequestedOrder(int width)
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                AdditionalSystems = new Dictionary<string, ColonizationSystemRecord>
                {
                    ["/api/v2/system/Achenar"] = new() { Name = "Achenar", SystemAddress = 43 },
                },
                ActiveProjects =
                [
                    new()
                    {
                        BuildId = "one",
                        BuildName = "Sol Build",
                        SystemName = "Sol",
                    },
                    new()
                    {
                        BuildId = "two",
                        BuildName = "Achenar Build",
                        SystemName = "Achenar",
                    },
                ],
                SystemRecord = new()
                {
                    Name = "Sol",
                    SystemAddress = 42,
                    Architect = "Example Cmdr",
                    Sites =
                    [
                        new()
                        {
                            Id = "p",
                            Name = "Future Port",
                            BuildType = "asteroid",
                            Status = ColonizationSystemSiteStatus.Plan,
                        },
                    ],
                },
            }
        );
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 1000,
        };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ComboBox systems = view.FindControl<ComboBox>("ProjectSystemFilter")!;
            ComboBox stages = view.FindControl<ComboBox>("ProjectBuildFilter")!;
            Button uncheck = view.FindControl<Button>("UncheckProjectSelectionButton")!;
            Button manifest = view.FindControl<Button>("EditCarrierManifestButton")!;
            systems.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Point systemPosition = systems.TranslatePoint(default, view)!.Value;
            Point stagePosition = stages.TranslatePoint(default, view)!.Value;
            Point uncheckPosition = uncheck.TranslatePoint(default, view)!.Value;
            Point manifestPosition = manifest.TranslatePoint(default, view)!.Value;
            Assert.True(systemPosition.X < stagePosition.X && stagePosition.X < uncheckPosition.X);
            Assert.InRange(Math.Abs(systemPosition.Y - uncheckPosition.Y), 0, 3);
            Assert.True(manifestPosition.Y > uncheckPosition.Y || manifestPosition.X > uncheckPosition.X);
            Assert.Equal("<--Uncheck Selection", uncheck.Content);
            CheckBox browse = view.FindControl<CheckBox>("ShowUnaffiliatedProjectsCheckBox")!;
            Assert.False(browse.IsChecked);
            WrapPanel toolbar = Assert.IsType<WrapPanel>(browse.Parent);
            Assert.Equal(
                "Open Raven builds",
                Assert.IsType<Button>(toolbar.Children[toolbar.Children.IndexOf(browse) - 1]).Content
            );
            main.Colonization.UpdateSystemContext("Achenar", null, 43);
            browse.IsChecked = true;
            await main.Colonization.CurrentSystemPlanningTask;
            Assert.True(main.Colonization.ShowUnaffiliatedProjectsInCurrentSystem);
            Assert.Equal("Achenar", main.Colonization.ProjectSystemFilter!.SystemName);
            Assert.Equal(ColonizationProjectBuildFilter.All, main.Colonization.ProjectBuildFilter!.Value);
            browse.IsChecked = false;
            systems.SelectedItem = main.Colonization.ProjectSystemOptions[0];
            stages.SelectedItem = main.Colonization.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Planning
            );
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(Assert.Single(main.Colonization.VisibleProjects).Project.IsPlanned);
            uncheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(main.Colonization.Projects.Single(row => row.Project.IsPlanned).IsShown);
            Assert.All(
                main.Colonization.Projects.Where(row => !row.Project.IsPlanned),
                row => Assert.True(row.IsShown)
            );
            systems.SelectedItem = main.Colonization.ProjectSystemOptions.Single(option =>
                option.SystemName == "Achenar"
            );
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(main.Colonization.HasNoMatchingProjects);
            uncheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(main.Colonization.Projects.Single(row => row.Project.IsPlanned).IsShown);
            Assert.All(
                main.Colonization.Projects.Where(row => !row.Project.IsPlanned),
                row => Assert.True(row.IsShown)
            );
            stages.SelectedItem = main.Colonization.ProjectBuildOptions[0];
            Assert.Equal("Achenar Build", Assert.Single(main.Colonization.VisibleProjects).BuildName);
            systems.SelectedItem = main.Colonization.ProjectSystemOptions[0];
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal(3, main.Colonization.VisibleProjects.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ProjectHeaderClicksReorderRenderedRowsAndShowOnlyTheActiveArrow()
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                ActiveProjects =
                [
                    new()
                    {
                        BuildId = "a",
                        BuildName = "Alpha",
                        BuildType = "zeta-type",
                        SystemName = "Sol",
                        MaximumRequired = 10_000,
                        RemainingRequired = 1_000,
                        Commodities = new() { ["steel"] = 1_000 },
                    },
                    new()
                    {
                        BuildId = "b",
                        BuildName = "Bravo",
                        BuildType = "alpha-type",
                        SystemName = "Achenar",
                        MaximumRequired = 10_000,
                        RemainingRequired = 9_000,
                        Commodities = new() { ["water"] = 9_000 },
                    },
                ],
                LinkedCarriers =
                [
                    new()
                    {
                        MarketId = 42,
                        Cargo = new() { ["steel"] = 100, ["water"] = 4_000 },
                    },
                ],
            }
        );
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 900,
        };
        try
        {
            window.Show();
            Grid headers = view.FindControl<Grid>("ProjectTableHeaders")!;
            headers.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Button[] buttons = headers.Children.OfType<Button>().ToArray();
            Assert.Equal(5, buttons.Length);
            Assert.Equal("↓", HeaderArrow(view.FindControl<Button>("ProjectSortProgress")!).Text);
            foreach (Button button in buttons)
            {
                Point click = button.TranslatePoint(new Point(4, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(click, MouseButton.Left);
                window.MouseUp(click, MouseButton.Left);
                SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
                string[] expected = button.Name is "ProjectSortProject" or "ProjectSortLoaded"
                    ? ["a", "b"]
                    : ["b", "a"];
                Assert.Equal(expected, RenderedProjects(view));
                Assert.Equal("↑", HeaderArrow(button).Text);
                Assert.All(
                    buttons.Where(other => other != button),
                    other => Assert.Equal(string.Empty, HeaderArrow(other).Text)
                );

                window.MouseDown(click, MouseButton.Left);
                window.MouseUp(click, MouseButton.Left);
                SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
                Assert.Equal(expected.Reverse(), RenderedProjects(view));
                Assert.Equal("↓", HeaderArrow(button).Text);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static TextBlock HeaderArrow(Button button) =>
        Assert.IsType<TextBlock>(Assert.IsType<StackPanel>(button.Content).Children[1]);

    private static IEnumerable<string> RenderedProjects(ColonizationView view) =>
        view.GetVisualDescendants()
            .OfType<Border>()
            .Where(border => border.Classes.Contains("colonization-project-card"))
            .Select(border => Assert.IsType<ColonizationProjectRowViewModel>(border.DataContext).Project.BuildId);

    [AvaloniaTheory]
    [InlineData(1180, "blue-dark")]
    [InlineData(800, "monochrome-dark")]
    public async Task SystemPickerShowsSixRowsFiltersByTypingAndUsesCurrentLocation(int width, string themeKey)
    {
        string[] names = ["Other A", "Other B", .. Enumerable.Range(1, 8).Select(index => $"Synuefai {index}")];
        int[] categories = [0];
        var handler = new RavenHandler
        {
            SystemMapJson = JsonSerializer.Serialize(
                new { systems = names.Select(name => new { name, cat = categories }) }
            ),
        };
        using var http = new HttpClient(handler);
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        string themeDirectory = Path.Combine(
            Path.GetTempPath(),
            "SrvSurvey-system-picker-theme-" + Guid.NewGuid().ToString("N")
        );
        var theme = new RavenThemeService(
            Application.Current!,
            new ThemePreferenceStore(Path.Combine(themeDirectory, "theme.json"))
        );
        string previousTheme = theme.Current.Key;
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        main.Colonization.UpdateSystemContext("Current Outside Catalog", null, 999);
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        await main.Colonization.SystemEditor.SystemCatalogRefreshTask;
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 900,
        };
        try
        {
            theme.Select(themeKey);
            theme.ApplyCurrent();
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            AutoCompleteBox input = view.FindControl<AutoCompleteBox>("EditorSystemName")!;
            Button dropdown = view.FindControl<Button>("EditorSystemDropdown")!;
            dropdown.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(input.IsDropDownOpen);
            Popup popup = input.GetVisualDescendants().OfType<Popup>().Single();
            ListBox list = popup.Child!.GetVisualDescendants().OfType<ListBox>().Single();
            Assert.Equal(10, list.ItemCount);
            Assert.InRange(list.Bounds.Height, 192, 193);
            ListBoxItem[] rows = list.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
            Assert.All(rows, row => Assert.Equal(32, row.Bounds.Height));
            Assert.Equal(
                6,
                rows.Count(row =>
                    row.TranslatePoint(default, list)!.Value.Y >= 0
                    && row.TranslatePoint(default, list)!.Value.Y + row.Bounds.Height <= list.Bounds.Height + 0.1
                )
            );
            ScrollViewer scroller = list.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
            TextBox textBox = input.GetVisualDescendants().OfType<TextBox>().Single();
            textBox.Text = "syn";
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(input.IsDropDownOpen);
            Assert.Equal(8, list.ItemCount);
            Assert.All(list.Items.Cast<string>(), name => Assert.StartsWith("Synuefai", name));
            input.Text = "Synuefai 2";
            input.IsDropDownOpen = false;
            Assert.Equal("Synuefai 2", main.Colonization.SystemEditor.SystemNameInput);
            LeftClick(window, view.FindControl<Button>("UseCurrentEditorSystem")!);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal("Current Outside Catalog", input.Text);
            Button refresh = view.FindControl<Button>("RefreshEditorSystems")!;
            Assert.Equal("Open on Raven", Assert.IsType<Button>(((WrapPanel)refresh.Parent!).Children[1]).Content);
            LeftClick(window, refresh);
            await main.Colonization.SystemEditor.SystemCatalogRefreshTask;
            Assert.Equal(2, handler.SystemCatalogReads);
            main.Colonization.SelectedWorkspaceTabIndex = 0;
            main.Colonization.SelectedWorkspaceTabIndex = 2;
            await main.Colonization.SystemEditor.SystemCatalogRefreshTask;
            Assert.Equal(2, handler.SystemCatalogReads);
        }
        finally
        {
            window.Close();
            theme.Select(previousTheme);
            theme.ApplyCurrent();
            if (Directory.Exists(themeDirectory))
            {
                Directory.Delete(themeDirectory, true);
            }
        }
    }
}
