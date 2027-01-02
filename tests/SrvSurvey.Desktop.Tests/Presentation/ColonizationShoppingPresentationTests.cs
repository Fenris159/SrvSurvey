using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Behaviors;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Platform;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed partial class ColonizationShoppingPresentationTests
{
    private static readonly string[] workspaceTabOrder =
    [
        "Projects",
        "Market Search",
        "System Editor",
        "Nexus",
        "Settings",
    ];

    [AvaloniaTheory]
    [InlineData(1180)]
    [InlineData(820)]
    [InlineData(680)]
    [InlineData(640)]
    public async Task RendersInteractiveNeedsSupplyColorsAndSearchControls(int width)
    {
        var search = new ColonizationShoppingViewModelTests.SearchStub([
            ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
            ColonizationShoppingViewModelTests.Quote(1, "water", 20),
            ColonizationShoppingViewModelTests.Quote(2, "water", 80),
        ]);
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            search
        );
        await model.SearchAsync();
        var window = new ColonizationShoppingTestWindow(model) { Width = width };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal("Sol", window.FindControl<TextBox>("ShoppingReferenceSystem")!.Text);
            Assert.Equal("100", window.FindControl<TextBox>("ShoppingRadius")!.Text);
            Assert.Equal(2, window.FindControl<ItemsControl>("ShoppingResults")!.ItemCount);
            Assert.False(model.ShowSearchCriteria);
            Assert.Same(
                window.FindControl<Button>("RefreshMarketSearch")!.Parent,
                window.FindControl<ToggleButton>("ShowShortSupply")!.Parent
            );
            Grid header = window.FindControl<Grid>("ShoppingResultsHeader")!;
            Assert.InRange(header.Bounds.Width, 1, 790);
            Grid row = window
                .GetVisualDescendants()
                .OfType<Grid>()
                .First(grid => grid.Classes.Contains("market-summary"));
            Assert.InRange(row.Bounds.Height, 1, 28);
            Assert.True(row.Bounds.Width <= header.Bounds.Width + 1);
            Button station = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(button => button.Command == model.Results[0].ToggleExpandedCommand);
            station.Command!.Execute(null);
            Assert.False(model.Results[0].IsExpanded);
            station.Command.Execute(null);
            Button expand = window.FindControl<Button>("ExpandAllMarkets")!;
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(model.Results, result => Assert.False(result.IsExpanded));
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(model.Results, result => Assert.True(result.IsExpanded));
            Button distance = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(button => Equals(button.Tag, "Distance"));
            distance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(20, model.Results[0].Distance);
            distance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            TextBlock[] supplies = window
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Where(text => text.Classes.Contains("supply"))
                .ToArray();
            Assert.Contains(
                supplies,
                supply =>
                    supply.Classes.Contains("enough") && supply.Text!.StartsWith("Steel", StringComparison.Ordinal)
            );
            Assert.Contains(supplies, supply => !supply.Classes.Contains("enough") && supply.Text == "Water: 20");
            ToggleButton shortSupply = window.FindControl<ToggleButton>("ShowShortSupply")!;
            Assert.True(shortSupply.IsChecked);
            LeftClick(window, shortSupply);
            Assert.False(model.ShowShortSupply);
            Assert.All(
                model.Results.SelectMany(result => result.AvailableSupplies),
                supply => Assert.True(supply.IsEnough)
            );
            ComboBox sort = window.FindControl<ComboBox>("ShoppingSort")!;
            sort.SelectedItem = "Most commodities available";
            Assert.Equal("Most commodities available", model.Sort);
            sort.SelectedItem = "Distance";
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.All(
                window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("supply")),
                text => Assert.Contains("enough", text.Classes)
            );
            LeftClick(window, shortSupply);
            Assert.True(model.ShowShortSupply);
            ToggleButton[] toggles = window
                .GetVisualDescendants()
                .OfType<ToggleButton>()
                .Where(toggle => toggle.DataContext is ShoppingNeedViewModel)
                .ToArray();
            Assert.Equal(2, toggles.Length);
            toggles[1].IsChecked = false;
            Assert.Single(model.Results);
            Assert.False(model.Needs[1].IsSelected);
            Assert.Equal(1, search.Calls);
            Button refresh = window.FindControl<Button>("RefreshMarketSearch")!;
            Assert.True(refresh.IsEffectivelyVisible);
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, search.Calls);
            model.ShowSearchCriteria = true;
            TextBox radius = window.FindControl<TextBox>("ShoppingRadius")!;
            radius.Text = "25";
            Assert.Single(model.Results);
            Button run = window.FindControl<Button>("RunMarketSearch")!;
            Assert.Equal("Refresh", run.Content);
            run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(25, search.LastQuery!.Radius);
            model.ShowSearchCriteria = true;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Button current = Assert.Single(
                window.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Use current location")
            );
            window.FindControl<TextBox>("ShoppingReferenceSystem")!.Text = "Achenar";
            current.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Sol", model.ReferenceSystem);
        }
        finally
        {
            window.Close();
        }
        Assert.False(model.CanSearch);
    }

    [AvaloniaFact]
    public async Task RendersCompactTableWithLongStationAndSystemNames()
    {
        string[] stations =
        [
            "Galileo",
            "Daedalus",
            "Gorbachev",
            "Abraham Lincoln",
            "Burnell Station",
            "Feynman Terminal",
            "Boulle Gateway",
            "Richardson's Base",
            "Hutton Orbital",
            "Millerport",
        ];
        string[] systems =
        [
            "Sol",
            "Sol",
            "Sol",
            "Sol",
            "Sol",
            "Wolf 359",
            "Wolf 359",
            "Ross 128",
            "Alpha Centauri",
            "Col 285 Sector BA-P c6-18",
        ];
        ColonizationMarketQuote[] quotes = stations
            .SelectMany(
                (station, index) =>
                    new[]
                    {
                        ColonizationShoppingViewModelTests.Quote(index + 1, "steel", index % 3 == 0 ? 80 : 300) with
                        {
                            Station = station,
                            System = systems[index],
                            Distance = index * 3.7,
                            Arrival = 120 + index * 570,
                        },
                        ColonizationShoppingViewModelTests.Quote(index + 1, "water", index % 2 == 0 ? 20 : 500) with
                        {
                            Station = station,
                            System = systems[index],
                            Distance = index * 3.7,
                            Arrival = 120 + index * 570,
                        },
                    }
            )
            .ToArray();
        var search = new ColonizationShoppingViewModelTests.SearchStub(quotes)
        {
            Run = (_, _) => Task.FromResult(new ColonizationMarketSearchResult(quotes, [])),
        };
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            search
        );
        await model.SearchAsync();
        model.Results[2].IsExpanded = true;
        var window = new ColonizationShoppingTestWindow(model) { Height = 560 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.IsType<ScrollViewer>(window.Content).ScrollToEnd();
            window.UpdateLayout();
            window.FindControl<ListBox>("ShoppingResults")!.ScrollIntoView(model.Results[^1]);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Grid header = window.FindControl<Grid>("ShoppingResultsHeader")!;
            Assert.InRange(header.Bounds.Width, 1, 790);
            Assert.InRange(window.FindControl<ListBox>("ShoppingResults")!.Bounds.Width, 1, 790);
            Assert.Contains(
                window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "Col 285 Sector BA-P c6-18"
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BoundsLargeResultListsAndLongProviderWarnings()
    {
        ColonizationMarketQuote[] quotes = Enumerable
            .Range(1, 2000)
            .Select(id => ColonizationShoppingViewModelTests.Quote(id, "steel", 100))
            .ToArray();
        var search = new ColonizationShoppingViewModelTests.SearchStub(quotes)
        {
            Run = (_, _) =>
                Task.FromResult(
                    new ColonizationMarketSearchResult(
                        quotes,
                        Enumerable.Repeat("Provider result limit reached. Narrow the radius.", 60).ToArray()
                    )
                ),
        };
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            search
        );
        await model.SearchAsync();
        var window = new ColonizationShoppingTestWindow(model);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ListBox results = window.FindControl<ListBox>("ShoppingResults")!;
            results.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal(2000, results.ItemCount);
            Assert.InRange(results.Bounds.Height, 1, 720);
            Assert.InRange(window.FindControl<ScrollViewer>("ShoppingWarnings")!.Bounds.Height, 1, 72);
            int realized = results.GetVisualDescendants().OfType<ListBoxItem>().Count();
            Assert.InRange(realized, 1, 100);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EmbeddedSearchSurvivesTabChangesAndStopsOnCommanderOrConsentChanges()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SrvSurvey-shopping-" + Guid.NewGuid().ToString("N"));
        using var http = new HttpClient(
            new RavenHandler { LinkedCarriers = [new() { MarketId = 42, Name = "AAA-111" }] }
        );
        using var model = new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")),
            new RavenColonialClient(http)
        );
        try
        {
            Assert.Equal(0, model.SelectedWorkspaceTabIndex);
            model.SelectedWorkspaceTabIndex = -1;
            Assert.Equal(0, model.SelectedWorkspaceTabIndex);
            model.IsEnabled = true;
            await model.SetCommanderAsync("Example Cmdr");
            model.Projects[0].IsShoppingSelected = true;
            model.OpenShopping();
            ColonizationShoppingViewModel first = Assert.IsType<ColonizationShoppingViewModel>(
                model.MarketSearchWorkspace
            );
            Assert.Equal("First", first.ProjectSummary);
            first.ReferenceSystem = "Sol";
            first.RadiusText = "25";
            first.SelectedCarrier = first.CarrierOptions.Single(choice => choice.MarketId == 42);
            model.SelectedWorkspaceTabIndex = 0;
            model.OpenShopping();
            Assert.Same(first, model.MarketSearchWorkspace);
            Assert.Equal("Sol", first.ReferenceSystem);
            model.Projects[1].IsShoppingSelected = true;
            ColonizationShoppingViewModel revised = Assert.IsType<ColonizationShoppingViewModel>(
                model.MarketSearchWorkspace
            );
            Assert.NotSame(first, revised);
            Assert.False(first.CanSearch);
            Assert.Equal("First, Second", revised.ProjectSummary);
            Assert.Equal("Sol", revised.ReferenceSystem);
            Assert.Equal("25", revised.RadiusText);
            Assert.Equal(42, revised.SelectedCarrier.MarketId);
            Assert.Equal(42, model.SelectedPlanningCarrierMarketId);
            model.IsEnabled = false;
            Assert.Null(model.MarketSearchWorkspace);
            Assert.False(revised.CanSearch);
            model.IsEnabled = true;
            await model.RefreshAsync();
            model.Projects[0].IsShoppingSelected = true;
            model.OpenShopping();
            Assert.NotNull(model.MarketSearchWorkspace);
            await model.SetCommanderAsync(null);
            Assert.Null(model.MarketSearchWorkspace);
            model.SelectedWorkspaceTabIndex = 99;
            Assert.Equal(4, model.SelectedWorkspaceTabIndex);
        }
        finally
        {
            model.Dispose();
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaFact]
    public async Task ProjectTagsLoadMarketNeedsWithoutChangingOverlaySelection()
    {
        using var http = new HttpClient(new RavenHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        var view = new Views.ColonizationView { DataContext = main };
        var owner = new Window
        {
            Content = view,
            Width = 1400,
            Height = 1000,
        };
        try
        {
            owner.Show();
            Assert.Null(view.FindControl<Button>("SearchMarketsButton"));
            Assert.Null(view.FindControl<Button>("OpenWishListButton"));
            TabControl tabs = view.FindControl<TabControl>("ColonizationTabs")!;
            Assert.Equal(workspaceTabOrder, tabs.Items.OfType<TabItem>().Select(item => item.Header));
            tabs.SelectedIndex = 1;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
            ToggleButton[] tags = view.FindControl<ItemsControl>("MarketSearchProjects")!
                .GetVisualDescendants()
                .OfType<ToggleButton>()
                .ToArray();
            Assert.Equal(2, tags.Length);
            Assert.True(main.Colonization.CanSearchMarkets);
            Assert.All(tags, tag => Assert.True(tag.IsChecked));
            Assert.Equal(["1", "2"], main.Colonization.MarketSearchWorkspace!.ProjectIds);
            tags[1].IsChecked = false;
            Assert.True(main.Colonization.CanSearchMarkets);
            Assert.Equal("1", Assert.Single(main.Colonization.MarketSearchWorkspace.ProjectIds));
            Assert.False(main.Colonization.HasUnsavedProjectVisibility);
            Assert.All(main.Colonization.Projects, row => Assert.True(row.IsShown));
            tags[0].IsChecked = false;
            Assert.Null(main.Colonization.MarketSearchWorkspace);
            tags[1].IsChecked = true;
            Assert.Equal("2", Assert.Single(main.Colonization.MarketSearchWorkspace!.ProjectIds));
            foreach (int index in new[] { 0, 2, 3, 1 })
            {
                tabs.SelectedIndex = index;
                SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
                Assert.DoesNotContain(
                    view.GetVisualDescendants().OfType<Expander>(),
                    item => item.IsEffectivelyVisible
                );
            }
            Assert.Equal(1, main.Colonization.SelectedWorkspaceTabIndex);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task ShoppingSearchUsesTheApplicationNetworkTransport()
    {
        var handler = new RavenHandler();
        using var http = new HttpClient(handler);
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        handler.MarketSources.Clear();
        using ColonizationShoppingViewModel shopping = main.Colonization.CreateShopping(
            main.Colonization.Projects.Select(row => row.Project).ToArray()
        );
        shopping.ReferenceSystem = "Sol";
        await shopping.SearchAsync();
        Assert.Contains("spansh.co.uk", handler.MarketSources);
        Assert.Contains("api.ardent-insight.com", handler.MarketSources);
        Assert.Empty(shopping.Warnings);
    }

    [AvaloniaFact]
    public void DesignerWindowClosesWithoutStartingRequests()
    {
        var window = new ColonizationShoppingTestWindow();
        window.Show();
        Assert.False(window.FindControl<Button>("RunMarketSearch")!.IsEnabled);
        window.Close();
    }

    private sealed class RavenHandler : HttpMessageHandler
    {
        public string SystemMapJson { get; init; } = "{\"systems\":[]}";
        public int SystemCatalogReads { get; private set; }
        public ConcurrentBag<string> MarketSources { get; } = [];
        public IReadOnlyList<ColonizationFleetCarrier> LinkedCarriers { get; init; } = [];
        public ColonizationSystemRecord? SystemRecord { get; init; }
        public string? SystemArchitect { get; init; }
        public Dictionary<string, ColonizationSystemRecord> AdditionalSystems { get; init; } = [];
        public IReadOnlyList<ColonizationProject> ActiveProjects { get; set; } =
            ColonizationShoppingViewModelTests.Projects();

        /// <summary>Routes specific architect-map responses before generic architect routes and returns isolated market-search fixtures.</summary>
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            if (request.RequestUri!.Host is "spansh.co.uk" or "api.ardent-insight.com")
            {
                MarketSources.Add(request.RequestUri.Host);
                string response = request.Method == HttpMethod.Post ? "{\"count\":0,\"results\":[]}" : "[]";
                return Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(response, Encoding.UTF8, "application/json"),
                    }
                );
            }
            string path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("/map/architect", StringComparison.Ordinal))
            {
                SystemCatalogReads++;
            }
            string json = path switch
            {
                _ when path.EndsWith("/map/architect", StringComparison.Ordinal) => SystemMapJson,
                _ when path.EndsWith("/architect", StringComparison.Ordinal) && SystemArchitect is not null =>
                    JsonSerializer.Serialize(SystemArchitect),
                _ when AdditionalSystems.TryGetValue(path, out ColonizationSystemRecord? system) =>
                    JsonSerializer.Serialize(system),
                _ when (
                        path.EndsWith("/system/Sol", StringComparison.Ordinal)
                        || path.EndsWith("/system/42", StringComparison.Ordinal)
                    ) && SystemRecord is not null => JsonSerializer.Serialize(SystemRecord),
                _ when path.EndsWith("/active", StringComparison.Ordinal) => JsonSerializer.Serialize(ActiveProjects),
                _ when path.EndsWith("/primary", StringComparison.Ordinal) => "null",
                _ when path.EndsWith("/fc/all", StringComparison.Ordinal) => JsonSerializer.Serialize(LinkedCarriers),
                _ when path.StartsWith("/api/fc/", StringComparison.Ordinal) => JsonSerializer.Serialize(
                    LinkedCarriers.FirstOrDefault(carrier =>
                        path.EndsWith("/" + carrier.MarketId, StringComparison.Ordinal)
                    )
                ),
                _ => "[]",
            };
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                }
            );
        }
    }

    [AvaloniaTheory]
    [InlineData(640)]
    [InlineData(1180)]
    public async Task BulkSelectionButtonsFilterExistingMarketsAndFitTheWindow(int width)
    {
        var search = new ColonizationShoppingViewModelTests.SearchStub([
            ColonizationShoppingViewModelTests.Quote(1, "steel", 100) with
            {
                Station = "Galileo",
            },
            ColonizationShoppingViewModelTests.Quote(2, "water", 50) with
            {
                Station = "Daedalus",
            },
        ]);
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            search
        );
        await model.SearchAsync();
        var window = new ColonizationShoppingTestWindow(model) { Width = width };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Button all = window.FindControl<Button>("SelectAllShoppingNeeds")!;
            Button none = window.FindControl<Button>("SelectNoShoppingNeeds")!;
            foreach (Button button in new[] { all, none })
            {
                double right = button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X;
                Assert.InRange(right, 1, window.ClientSize.Width - 8);
            }
            LeftClick(window, none);
            Assert.Empty(model.Results);
            Assert.All(model.Needs, need => Assert.False(need.IsSelected));
            LeftClick(window, all);
            Assert.Equal(2, model.Results.Count);
            Assert.All(model.Needs, need => Assert.True(need.IsSelected));
            Assert.Equal(1, search.Calls);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Clearing and selecting carriers through the view recalculates needs and preserves the difference toggle.</summary>
    [AvaloniaFact]
    public async Task CarrierDifferenceSelectorShowsAllLinkedChoicesAndRecalculatesTags()
    {
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 60) with
                {
                    Station = "Galileo",
                },
                ColonizationShoppingViewModelTests.Quote(1, "water", 200) with
                {
                    Station = "Galileo",
                },
            ])
        );
        model.UpdateCarriers([
            new()
            {
                MarketId = 42,
                Name = "N4W-T0Z",
                DisplayName = "Dire Eclipse",
                Owner = "Teammate",
                Cargo = new() { ["steel"] = 25 },
            },
        ]);
        await model.SearchAsync();
        var window = new ColonizationShoppingTestWindow(model) { Width = 700 };
        try
        {
            window.Show();
            CarrierMultiSelect selector = window.FindControl<CarrierMultiSelect>("ShoppingCarrier")!;
            Assert.True(selector.IsEffectivelyVisible);
            Assert.True(model.UseCarrierDifference);
            ToggleSwitch toggle = window.FindControl<ToggleSwitch>("CarrierDifferenceToggle")!;
            LeftClick(window, toggle);
            Assert.False(model.UseCarrierDifference);
            Assert.False(selector.IsEffectivelyVisible);
            LeftClick(window, toggle);
            Assert.True(model.UseCarrierDifference);
            Assert.True(selector.IsEffectivelyVisible);
            Assert.Equal(
                "All carriers",
                Assert.IsType<ColonizationCarrierSelectionViewModel>(selector.DataContext).Summary
            );
            Assert.Single(Assert.IsType<ColonizationCarrierSelectionViewModel>(selector.DataContext).Items);
            ColonizationCarrierSelectionViewModel selection = Assert.IsType<ColonizationCarrierSelectionViewModel>(
                selector.DataContext
            );
            selection.ClearCommand.Execute(null);
            Assert.Contains("Steel: 100", model.NeedsText);
            SetCarrierChecks(selector, 42);
            Assert.Contains("Steel: 75", model.NeedsText);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MonochromeNeedsHaveReadableSelectedTextAndSpaceBetweenTagRows()
    {
        using var model = new ColonizationShoppingViewModel(
            [
                ColonizationShoppingViewModelTests.Projects()[0] with
                {
                    Commodities = ColonizationManifestCommodity.All.Take(22).ToDictionary(item => item.Key, _ => 100),
                },
            ],
            () => "Sol"
        );
        var window = new ColonizationShoppingTestWindow(model) { Width = 640 };
        window.Resources["RavenControlAccentBrush"] = new SolidColorBrush(Color.Parse("#F5F5F5"));
        window.Resources["RavenTagFillBrush"] = new SolidColorBrush(Color.Parse("#B8AA7B"));
        window.Resources["RavenAccentBrush"] = new SolidColorBrush(Color.Parse("#E6D59A"));
        window.Resources["RavenAccentForegroundBrush"] = new SolidColorBrush(Color.Parse("#0A0A0A"));
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ToggleButton[] tags = window
                .FindControl<ItemsControl>("ShoppingNeeds")!
                .GetVisualDescendants()
                .OfType<ToggleButton>()
                .ToArray();
            ContentPresenter presenter = tags[0]
                .GetVisualDescendants()
                .OfType<ContentPresenter>()
                .First(item => Equals(item.Content, tags[0].Content));
            Assert.Equal(
                Color.Parse("#0A0A0A"),
                Assert.IsType<ISolidColorBrush>(presenter.Foreground, exactMatch: false).Color
            );
            IGrouping<double, Rect>[] rows = tags.Select(tag => new Rect(
                    tag.TranslatePoint(default, window)!.Value,
                    tag.Bounds.Size
                ))
                .GroupBy(bounds => Math.Round(bounds.Y, 1))
                .OrderBy(group => group.Key)
                .ToArray();
            Assert.True(rows.Length > 1);
            for (int index = 1; index < rows.Length; index++)
            {
                Assert.True(
                    rows[index - 1].Max(bounds => bounds.Bottom) < rows[index].Key,
                    "Tag rows must have a visible gap."
                );
            }
            Assert.DoesNotContain(
                window.FindControl<ItemsControl>("ShoppingNeeds")!.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == ", "
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SearchUsesOneFullWidthLoadingBarWithCriteriaOpenOrClosed()
    {
        var response = new TaskCompletionSource<ColonizationMarketSearchResult>();
        var search = new ColonizationShoppingViewModelTests.SearchStub([]) { Run = (_, _) => response.Task };
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            search
        );
        var window = new ColonizationShoppingTestWindow(model);
        Task? pending = null;
        try
        {
            window.Show();
            pending = model.SearchAsync();
            window.UpdateLayout();
            ProgressBar loading = Assert.Single(
                window.GetVisualDescendants().OfType<ProgressBar>(),
                bar => bar.IsEffectivelyVisible
            );
            Assert.True(loading.Bounds.Width >= window.ClientSize.Width - 30);
            model.ShowSearchCriteria = false;
            window.UpdateLayout();
            Assert.True(loading.IsEffectivelyVisible);
        }
        finally
        {
            response.TrySetResult(new([], []));
            if (pending is not null)
            {
                await pending;
            }
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RowBodyExpandsWithoutTreatingSystemLinksAsExpansionClicks()
    {
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
            ])
        );
        await model.SearchAsync();
        var window = new ColonizationShoppingTestWindow(model);
        try
        {
            window.Show();
            window.UpdateLayout();
            ShoppingMarketRowViewModel row = model.Results[0];
            Grid summary = window
                .GetVisualDescendants()
                .OfType<Grid>()
                .First(grid => grid.Classes.Contains("market-summary"));
            TextBlock pad = summary.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 1);
            LeftClick(window, pad);
            Assert.False(row.IsExpanded);
            LeftClick(window, pad);
            Assert.True(row.IsExpanded);
            Button system = summary.Children.OfType<Button>().Single(button => Grid.GetColumn(button) == 4);
            LeftClick(window, system);
            Assert.True(row.IsExpanded);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Each station shows one port icon beside its pad, and the legend names both icons.</summary>
    [AvaloniaTheory]
    [InlineData("Coriolis Starport", "Space port")]
    [InlineData("Drake-Class Carrier", "Space port")]
    [InlineData("Planetary Port", "Surface port")]
    [InlineData("", "?")]
    public async Task TypeColumnShowsWhetherTheStationIsOnASurfaceOrInSpace(string stationType, string expected)
    {
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100) with
                {
                    StationType = stationType,
                },
            ])
        );
        model.ExcludeCarriers = false;
        await model.SearchAsync();
        var window = new ColonizationShoppingTestWindow(model);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Grid header = window.FindControl<Grid>("ShoppingResultsHeader")!;
            TextBlock heading = header.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 2);
            Assert.Equal("Type", heading.Text);
            Panel cell = window
                .GetVisualDescendants()
                .OfType<Grid>()
                .First(grid => grid.Classes.Contains("market-summary"))
                .Children.OfType<Panel>()
                .Single(panel => Grid.GetColumn(panel) == 2);
            Control shown = Assert.Single(cell.Children, child => child.IsVisible);
            Assert.Equal(
                expected,
                shown is TextBlock unknown ? unknown.Text : AutomationProperties.GetName(Assert.IsType<PathIcon>(shown))
            );

            StackPanel legend = window.FindControl<StackPanel>("PortTypeLegend")!;
            Assert.Equal(2, legend.Children.OfType<PathIcon>().Count());
            Assert.Equal(["Surface port", "Space port"], legend.Children.OfType<TextBlock>().Select(text => text.Text));
            CheckBox supply = Assert.IsType<CheckBox>(((WrapPanel)legend.Parent!).Children[^2]);
            Assert.Equal("Can fulfill all selected needs", supply.Content);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ArrivalColumnRemainsReachableAfterShrinkingAndExpanding()
    {
        ColonizationMarketQuote[] quotes = Enumerable
            .Range(1, 30)
            .Select(id =>
                ColonizationShoppingViewModelTests.Quote(id, "steel", 100) with
                {
                    Station = "Kawczynski Geograf Port Long Station",
                    System = "Col 285 Sector BA-P c6-18",
                    Arrival = 1_234_567_890,
                }
            )
            .ToArray();
        using var model = new ColonizationShoppingViewModel(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            new ColonizationShoppingViewModelTests.SearchStub(quotes)
        );
        await model.SearchAsync();
        var window = new ColonizationShoppingTestWindow(model);
        try
        {
            window.Show();
            foreach (int width in new[] { 1100, 640, 900, 640, 1100 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
                ListBox list = window.FindControl<ListBox>("ShoppingResults")!;
                Grid row = list.GetVisualDescendants()
                    .OfType<Grid>()
                    .First(grid => grid.Classes.Contains("market-summary"));
                TextBlock arrival = row.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 6);
                double right = arrival.TranslatePoint(new Point(arrival.Bounds.Width, 0), list)!.Value.X;
                Assert.True(
                    right <= list.Bounds.Width - 8,
                    $"The Arrival column is clipped at window width {width}: {right} > {list.Bounds.Width - 8}."
                );
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("blue-light")]
    [InlineData("blue-dark")]
    [InlineData("orange-dark")]
    [InlineData("green-light")]
    [InlineData("green-dark")]
    [InlineData("monochrome-dark")]
    public async Task ShoppingListActionsMatchButtonStyleAndLockUsesTheSecondaryHighlight(string themeKey)
    {
        using ColonizationShoppingViewModel model = SupplyThemeModel();
        await model.SearchAsync();
        model.Results[0].ToggleWishListCommand.Execute(null);
        RavenThemeDefinition theme = RavenThemeCatalog.Get(themeKey);
        var window = new ColonizationShoppingTestWindow(model) { Width = 1180 };
        ApplySupplyTheme(window, theme);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Button open = window.FindControl<Button>("OpenShoppingWishList")!;
            ToggleButton toggle = window.FindControl<ToggleButton>("LockShoppingList")!;
            Button clear = window.FindControl<Button>("ClearShoppingList")!;
            Assert.True(toggle.Bounds.Left > open.Bounds.Right);
            Assert.True(clear.Bounds.Left > toggle.Bounds.Right);
            Assert.Equal(open.FontSize, toggle.FontSize);
            Assert.Equal(open.Padding, toggle.Padding);
            Assert.Equal(open.MinHeight, clear.MinHeight);
            LeftClick(window, toggle);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(model.IsWishListLocked);
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(toggle.Background));
            Assert.Equal(Color.Parse(theme.TextColor), SupplyBrushColor(toggle.Foreground));
            Assert.Equal(Color.Parse(theme.AccentColor), SupplyBrushColor(toggle.BorderBrush));
            ContentPresenter presenter = toggle.GetVisualDescendants().OfType<ContentPresenter>().First();
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(presenter.Background));
            LeftClick(window, clear);
            Assert.Empty(model.CaptureState().WishList);
            Assert.True(model.IsWishListLocked);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("blue-light")]
    [InlineData("blue-dark")]
    [InlineData("orange-dark")]
    [InlineData("green-light")]
    [InlineData("green-dark")]
    [InlineData("monochrome-dark")]
    public async Task MarketSupplyTagsHighlightShoppingSelectionsAndKeepShortSupplyDistinct(string themeKey)
    {
        using ColonizationShoppingViewModel model = SupplyThemeModel();
        await model.SearchAsync();
        RavenThemeDefinition theme = RavenThemeCatalog.Get(themeKey);
        var window = new ColonizationShoppingTestWindow(model) { Width = 1000 };
        ApplySupplyTheme(window, theme);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Button shortage = SupplyTag(window, "water");
            Button enough = SupplyTag(window, "steel");
            ToggleButton legend = window.FindControl<ToggleButton>("ShowShortSupply")!;
            ToggleButton filter = window
                .FindControl<ItemsControl>("ShoppingNeeds")!
                .GetVisualDescendants()
                .OfType<ToggleButton>()
                .First();
            Assert.Equal(Color.Parse(theme.TagFillColor), SupplyBrushColor(filter.Background));
            Assert.Equal(SupplyBrushColor(legend.Foreground), SupplyBrushColor(shortage.BorderBrush));
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(shortage.Background));
            Assert.Equal(Color.Parse(theme.TextColor), SupplyBrushColor(shortage.Foreground));
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(enough.Background));
            Assert.Equal(Color.Parse(theme.TextColor), SupplyBrushColor(enough.Foreground));
            Assert.Equal(Color.Parse(theme.AccentColor), SupplyBrushColor(enough.BorderBrush));
            shortage.Command!.Execute(null);
            model
                .Results[0]
                .AvailableSupplies.Single(supply => supply.Need.Commodity == "steel")
                .ToggleWishListCommand.Execute(null);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            shortage = SupplyTag(window, "water");
            enough = SupplyTag(window, "steel");
            Assert.Equal(SupplyBrushColor(legend.Foreground), SupplyBrushColor(shortage.Background));
            Assert.Equal(Color.Parse(theme.DangerColor), SupplyBrushColor(shortage.BorderBrush));
            Assert.Equal(Color.Parse(theme.DangerForegroundColor), SupplyBrushColor(shortage.Foreground));
            Assert.Equal(Color.Parse(theme.TagFillColor), SupplyBrushColor(enough.Background));
            Assert.Equal(Color.Parse(theme.AccentForegroundColor), SupplyBrushColor(enough.Foreground));
            Assert.Equal(Colors.Transparent, SupplyBrushColor(enough.BorderBrush));
            shortage.Command!.Execute(null);
            model
                .Results[0]
                .AvailableSupplies.Single(supply => supply.Need.Commodity == "steel")
                .ToggleWishListCommand.Execute(null);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            shortage = SupplyTag(window, "water");
            enough = SupplyTag(window, "steel");
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(shortage.Background));
            Assert.Equal(Color.Parse(theme.TextColor), SupplyBrushColor(shortage.Foreground));
            Assert.Equal(Color.Parse(theme.DangerColor), SupplyBrushColor(shortage.BorderBrush));
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(enough.Background));
            Assert.Equal(Color.Parse(theme.TextColor), SupplyBrushColor(enough.Foreground));
            Assert.Equal(Color.Parse(theme.AccentColor), SupplyBrushColor(enough.BorderBrush));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("blue-light", "en")]
    [InlineData("blue-dark", "en")]
    [InlineData("orange-dark", "en")]
    [InlineData("green-light", "en")]
    [InlineData("green-dark", "en")]
    [InlineData("monochrome-dark", "en")]
    [InlineData("monochrome-dark", "de")]
    public async Task MarketSupplyTooltipsUseTheirOwnThemeTextColor(string themeKey, string language)
    {
        using ColonizationShoppingViewModel model = SupplyThemeModel();
        await model.SearchAsync();
        RavenThemeDefinition theme = RavenThemeCatalog.Get(themeKey);
        var window = new ColonizationShoppingTestWindow(model) { Width = 1000 };
        ApplySupplyTheme(window, theme);
        string previousLanguage = LocalizationCatalog.CurrentLanguage;
        try
        {
            LocalizationCatalog.Initialize(language);
            window.Show();
            foreach (string commodity in new[] { "steel", "water" })
            {
                SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
                Button tag = SupplyTag(window, commodity);
                ToolTip.SetIsOpen(tag, true);
                SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
                ToolTip tooltip = Assert.Single(window.GetVisualDescendants().OfType<ToolTip>());
                string detail = Assert.IsType<ShoppingSupplyViewModel>(tag.DataContext).Detail;
                TextBlock[] texts = tooltip
                    .GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Where(block => !string.IsNullOrEmpty(block.Text))
                    .ToArray();
                string[] lines = detail.Split('\n');
                string[] translated = lines.Select(LocalizationCatalog.Translate).ToArray();
                Assert.Equal(translated, texts.SelectMany(text => text.Text!.Split('\n')));
                if (language != "en")
                {
                    Assert.All(lines, line => Assert.NotEqual(line, LocalizationCatalog.Translate(line)));
                }
                Assert.Equal(Color.Parse(theme.HighestSurfaceColor), SupplyBrushColor(tooltip.Background));
                Assert.All(
                    texts,
                    text => Assert.Equal(Color.Parse(theme.TextColor), SupplyBrushColor(text.Foreground))
                );
                ToolTip.SetIsOpen(tag, false);
            }
        }
        finally
        {
            window.Close();
            LocalizationCatalog.Initialize(previousLanguage);
        }
    }

    private static ColonizationShoppingViewModel SupplyThemeModel() =>
        new(
            ColonizationShoppingViewModelTests.Projects(),
            () => "Sol",
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
                ColonizationShoppingViewModelTests.Quote(1, "water", 20),
            ])
        );

    private static Button SupplyTag(Window window, string commodity) =>
        Assert.Single(
            window.GetVisualDescendants().OfType<Button>(),
            button =>
                button.Classes.Contains("supply-button")
                && button.DataContext is ShoppingSupplyViewModel supply
                && supply.Need.Commodity == commodity
        );

    private static Color SupplyBrushColor(IBrush? brush) =>
        Assert.IsType<ISolidColorBrush>(brush, exactMatch: false).Color;

    private static void ApplySupplyTheme(Window window, RavenThemeDefinition theme)
    {
        window.RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        foreach (
            KeyValuePair<string, string> entry in new Dictionary<string, string>
            {
                ["RavenWindowBrush"] = theme.WindowColor,
                ["RavenControlAccentBrush"] = theme.ControlAccentColor,
                ["RavenTagFillBrush"] = theme.TagFillColor,
                ["RavenAccentForegroundBrush"] = theme.AccentForegroundColor,
                ["RavenAccentBrush"] = theme.AccentColor,
                ["RavenSecondaryFillBrush"] = theme.SecondaryFillColor,
                ["RavenDangerBrush"] = theme.DangerColor,
                ["RavenDangerForegroundBrush"] = theme.DangerForegroundColor,
                ["RavenTextBrush"] = theme.TextColor,
                ["RavenHighestSurfaceBrush"] = theme.HighestSurfaceColor,
                ["RavenStrongBorderBrush"] = theme.StrongBorderColor,
            }
        )
        {
            window.Resources[entry.Key] = new SolidColorBrush(Color.Parse(entry.Value));
        }
    }

    [AvaloniaFact]
    public void MarketDataSourceCheckboxesAppearAfterArrivalAndControlSearchAvailability()
    {
        using var model = new ColonizationShoppingViewModel(ColonizationLocalMarketTests.Projects(), () => "Sol");
        var window = new ColonizationShoppingTestWindow(model) { Width = 1180 };
        ApplySupplyTheme(window, RavenThemeCatalog.Get("monochrome-dark"));
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            StackPanel sources = window.FindControl<StackPanel>("MarketDataSources")!;
            TextBlock arrival = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == "Arrival ls (0 = any)"
            );
            Control arrivalField = Assert.IsType<Control>(arrival.Parent, exactMatch: false);
            Assert.Same(arrivalField.Parent, sources.Parent);
            Assert.Equal(arrivalField.Bounds.Y, sources.Bounds.Y);
            Assert.True(sources.Bounds.X >= arrivalField.Bounds.Right);
            CheckBox includeOutdated = window.FindControl<CheckBox>("IncludeOutdatedLocalMarkets")!;
            CheckBox ardentPosition = window.FindControl<CheckBox>("UseArdentMarkets")!;
            Assert.Same(ardentPosition.Parent, includeOutdated.Parent);
            Assert.True(includeOutdated.Bounds.Left > ardentPosition.Bounds.Left);
            model.ShowSearchCriteria = false;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            foreach (
                string label in new[]
                {
                    "Exclude Fleet Carriers",
                    "Exclude surface ports",
                    "Can fulfill all selected needs",
                }
            )
            {
                CheckBox filter = window
                    .GetVisualDescendants()
                    .OfType<CheckBox>()
                    .Single(box => Equals(box.Content, label));
                Assert.True(filter.IsEffectivelyVisible);
            }
            model.ShowSearchCriteria = true;
            CheckBox spansh = window.FindControl<CheckBox>("UseSpanshMarkets")!;
            CheckBox ardent = window.FindControl<CheckBox>("UseArdentMarkets")!;
            Assert.True(spansh.IsChecked);
            Assert.True(ardent.IsChecked);
            spansh.IsChecked = false;
            Assert.False(model.UseSpansh);
            Assert.True(model.CanSearch);
            ardent.IsChecked = false;
            Assert.False(model.UseArdent);
            Assert.False(model.CanSearch);
            spansh.IsChecked = true;
            Assert.True(model.CanSearch);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OutdatedLocalMarketsHaveVisibleWarningsAndCanBeHiddenWithoutAnotherRequest()
    {
        var search = new ColonizationLocalMarketTests.LocalSearch(
            (_, _) =>
                Task.FromResult(
                    new ColonizationMarketSearchResult(
                        [
                            ColonizationLocalMarketTests.Quote(1, "steel", 100) with
                            {
                                UpdatedAt = DateTimeOffset.UtcNow.AddDays(-103),
                            },
                        ],
                        []
                    )
                )
        );
        using var model = new ColonizationShoppingViewModel(
            ColonizationLocalMarketTests.Projects(),
            () => "Sol",
            search
        );
        await model.SearchAsync();
        model.ShowSearchCriteria = true;
        var window = new ColonizationShoppingTestWindow(model) { Width = 1180 };
        ApplySupplyTheme(window, RavenThemeCatalog.Get("monochrome-dark"));
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            TextBlock warning = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == "Outdated" && block.IsEffectivelyVisible
            );
            Assert.Contains("Verify stock", Assert.IsType<string>(ToolTip.GetTip(warning)));
            CheckBox include = window.FindControl<CheckBox>("IncludeOutdatedLocalMarkets")!;
            Assert.True(include.IsChecked);
            include.IsChecked = false;
            Assert.False(model.IncludeOutdatedLocalMarkets);
            Assert.Empty(model.Results);
            Assert.Single(search.Queries);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MarketAgeZeroIsAllowedAndInvalidCriteriaDisplayInlineAboveResults()
    {
        var search = new ColonizationLocalMarketTests.LocalSearch(
            (_, _) =>
                Task.FromResult(
                    new ColonizationMarketSearchResult(
                        [
                            ColonizationLocalMarketTests.Quote(1, "steel", 100) with
                            {
                                System = "Sifi YP-I b9-2",
                                Station = "Nightingale Gateway",
                                Distance = 16.5,
                                UpdatedAt = DateTimeOffset.UtcNow.AddDays(-20),
                            },
                        ],
                        []
                    )
                )
        );
        using var model = new ColonizationShoppingViewModel(
            ColonizationLocalMarketTests.Projects(),
            () => "Sol",
            search
        );
        var window = new ColonizationShoppingTestWindow(model) { Width = 1180 };
        ApplySupplyTheme(window, RavenThemeCatalog.Get("monochrome-dark"));
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            TextBlock ageLabel = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == "Market age (days, 0 = any)"
            );
            Assert.True(ageLabel.IsEffectivelyVisible);
            Assert.Equal(TextWrapping.Wrap, ageLabel.TextWrapping);
            TextBox ageBox = window.FindControl<TextBox>("ShoppingMaximumAge")!;
            TextBox arrivalBox = window.FindControl<TextBox>("ShoppingMaximumArrival")!;
            TextBlock error = window.FindControl<TextBlock>("ShoppingCriteriaValidationError")!;
            Assert.False(error.IsEffectivelyVisible);

            ageBox.Text = "-1";
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(error.IsEffectivelyVisible);
            Assert.Contains("0 (any)", error.Text);

            ageBox.Text = "0";
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.False(error.IsEffectivelyVisible);

            arrivalBox.Text = "bad";
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(error.IsEffectivelyVisible);
            Assert.Contains("arrival distance", error.Text);

            arrivalBox.Text = "0";
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.False(error.IsEffectivelyVisible);

            await model.SearchAsync();
            Assert.Equal(0, Assert.Single(search.Queries).MaximumAgeDays);
            Assert.Equal("Nightingale Gateway", Assert.Single(model.Results).Station);
            Assert.True(Assert.Single(model.Results).IsOutdated);

            model.RadiusText = "0";
            model.ShowSearchCriteria = false;
            await model.SearchAsync();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(model.ShowSearchCriteria);
            Assert.True(error.IsEffectivelyVisible);

            model.RadiusText = "100";
            arrivalBox.Text = "bad";
            model.ShowSearchCriteria = false;
            await model.SearchAsync();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(model.ShowSearchCriteria);
            Assert.True(error.IsEffectivelyVisible);
            Assert.Contains("arrival distance", error.Text);
            Assert.Single(search.Queries);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("blue-light")]
    [InlineData("blue-dark")]
    [InlineData("orange-dark")]
    [InlineData("green-light")]
    [InlineData("green-dark")]
    [InlineData("monochrome-dark")]
    public async Task LocalMarketButtonUsesTheExistingProgressBarAndSecondaryHighlight(string themeKey)
    {
        var pending = new TaskCompletionSource<ColonizationMarketSearchResult>();
        var search = new ColonizationLocalMarketTests.LocalSearch((_, _) => pending.Task);
        using var model = new ColonizationShoppingViewModel(
            ColonizationLocalMarketTests.Projects(),
            () => "Sol",
            search
        );
        var finished = new TaskCompletionSource();
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.IsBusy) && !model.IsBusy)
            {
                finished.TrySetResult();
            }
        };
        RavenThemeDefinition theme = RavenThemeCatalog.Get(themeKey);
        var window = new ColonizationShoppingTestWindow(model) { Width = 1180 };
        ApplySupplyTheme(window, theme);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ToggleButton toggle = window.FindControl<ToggleButton>("ExcludeLocalCommodities")!;
            Button selectNone = window.FindControl<Button>("SelectNoShoppingNeeds")!;
            Assert.Equal("Exclude Local Commodities", toggle.Content);
            Assert.True(toggle.Bounds.Left > selectNone.Bounds.Right);
            Assert.Equal(selectNone.FontSize, toggle.FontSize);
            Assert.Equal(selectNone.Padding, toggle.Padding);
            LeftClick(window, toggle);
            Assert.True(model.IsBusy);
            Assert.False(toggle.IsEnabled);
            Assert.True(Assert.Single(window.GetVisualDescendants().OfType<ProgressBar>()).IsVisible);
            pending.SetResult(new([ColonizationLocalMarketTests.Quote(1, "steel", 100)], []));
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(toggle.IsChecked);
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(toggle.Background));
            Assert.Equal(Color.Parse(theme.TextColor), SupplyBrushColor(toggle.Foreground));
            ContentPresenter presenter = toggle.GetVisualDescendants().OfType<ContentPresenter>().First();
            Assert.Equal(Color.Parse(theme.SecondaryFillColor), SupplyBrushColor(presenter.Background));
            ToggleButton steel = window
                .FindControl<ItemsControl>("ShoppingNeeds")!
                .GetVisualDescendants()
                .OfType<ToggleButton>()
                .Single(tag => tag.DataContext is ShoppingNeedViewModel need && need.Need.Commodity == "steel");
            Assert.False(steel.IsChecked);
            Assert.False(steel.IsEnabled);
            LeftClick(window, toggle);
            Assert.False(toggle.IsChecked);
            Assert.True(model.Needs.Single(need => need.Need.Commodity == "steel").IsSelected);
            Assert.True(steel.IsEnabled);
            Assert.Equal(2, search.Queries.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LeftClicksAllocateTonnesUpdateTheTreeAndRestoreNeedsWhenRemoved()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SrvSurvey-wishlist-" + Guid.NewGuid().ToString("N"));
        using var http = new HttpClient(new RavenHandler());
        using var model = new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")),
            new RavenColonialClient(http)
        );
        model.MarketSearchFactory = () =>
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 60),
                ColonizationShoppingViewModelTests.Quote(1, "water", 20),
                ColonizationShoppingViewModelTests.Quote(2, "steel", 500),
                ColonizationShoppingViewModelTests.Quote(2, "water", 80),
            ]);
        var owner = new Window();
        using var coordinator = new ColonizationProjectPreviewWindowCoordinator(model, owner);
        using var overlayHost = new HostedOverlayTestHarness(new OverlayWindowRegistry());
        using var overlay = new ColonizationWishListOverlayCoordinator(model.WishList, overlayHost.Session);
        try
        {
            owner.Show();
            model.IsEnabled = true;
            await model.SetCommanderAsync("Example Cmdr");
            model.UpdateSystemContext("Sol", null, 1);
            foreach (ColonizationProjectRowViewModel project in model.Projects)
            {
                project.IsShoppingSelected = true;
            }
            model.OpenShopping();
            ColonizationShoppingViewModel search = model.MarketSearchWorkspace!;
            var window = new ColonizationShoppingTestWindow(search);
            window.Show(owner);
            await search.SearchAsync();
            model.OpenWishListCommand.Execute(null);
            ColonizationWishListWindow wish = coordinator.WishListWindow!;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ShoppingMarketRowViewModel first = search.Results[0];
            Button system = window
                .GetVisualDescendants()
                .OfType<Button>()
                .First(button => button.DataContext == first && ClipboardCopyBehavior.GetText(button) is string);
            LeftClick(window, system);
            Assert.Equal("Sol", await window.Clipboard!.TryGetTextAsync());
            Button station = window
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Command == first.ToggleWishListCommand);
            LeftClick(window, station);
            Assert.True(overlay.IsVisible);
            Assert.Equal("Steel: 40, Water: 30", search.NeedsText);
            Assert.Equal(2, search.Results.Count);
            Assert.Equal("Steel: 60", model.WishList.Stations[0].Children[0].Label);
            Assert.Equal("Water: 20", model.WishList.Stations[0].Children[1].Label);
            search.Results.Single(row => row.Station == "Port 2").IsExpanded = true;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ShoppingSupplyViewModel steel = search
                .Results.Single(row => row.Station == "Port 2")
                .AvailableSupplies.Single(supply => supply.Need.Commodity == "steel");
            Assert.Equal("Steel: 40", steel.TableLabel);
            Button steelButton = window
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Command == steel.ToggleWishListCommand);
            LeftClick(window, steelButton);
            Assert.Equal("Water: 30", search.NeedsText);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ShoppingSupplyViewModel water = search
                .Results.Single(row => row.Station == "Port 2")
                .AvailableSupplies.Single(supply => supply.Need.Commodity == "water");
            Button waterButton = window
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Command == water.ToggleWishListCommand);
            LeftClick(window, waterButton);
            Assert.True(search.IsFullyPlanned);
            Assert.All(search.Results, row => Assert.True(row.IsWishListed));
            Assert.Empty(window.FindControl<ItemsControl>("ShoppingNeeds")!.ItemsSource!);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(wish);
            Assert.Equal("Steel: 40", model.WishList.Stations[1].Children[0].Label);
            Button wishSystem = wish.GetVisualDescendants()
                .OfType<Button>()
                .First(button => Equals(ClipboardCopyBehavior.GetText(button), "Sol"));
            IClipboard clipboard = Assert.IsType<IClipboard>(wish.Clipboard, exactMatch: false);
            await clipboard.SetTextAsync("before");
            LeftClick(wish, wishSystem);
            Assert.Equal("Sol", await clipboard.TryGetTextAsync());
            window.Hide();
            model.SelectedWorkspaceTabIndex = 0;
            Assert.True(overlay.IsVisible);
            Assert.True(wish.IsVisible);
            model.OpenShopping();
            ColonizationShoppingViewModel restored = model.MarketSearchWorkspace!;
            Assert.Same(search, restored);
            Assert.True(restored.IsFullyPlanned);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(wish);
            ColonizationWishListNode commodity = model.WishList.Stations[0].Children[0];
            ColonizationWishListOverlayWindow live = Assert.IsType<ColonizationWishListOverlayWindow>(
                overlayHost.PreparedWindows.Single()
            );
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(live);
            Button overlaySystem = live.GetVisualDescendants()
                .OfType<Button>()
                .First(button =>
                    ReferenceEquals(button.DataContext, model.WishList.Stations[0])
                    && ClipboardCopyBehavior.GetText(button) is string
                );
            IClipboard overlayClipboard = Assert.IsType<IClipboard>(live.Clipboard, exactMatch: false);
            await overlayClipboard.SetTextAsync("before");
            LeftClick(live, overlaySystem);
            Assert.Equal("Sol", await overlayClipboard.TryGetTextAsync());
            Button remove = live.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Command == commodity.RemoveCommand);
            LeftClick(live, remove);
            Assert.Equal("Steel: 60", restored.NeedsText);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(wish);
            ColonizationWishListNode port = model.WishList.Stations[1];
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(live);
            Button removePort = live.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Command == port.RemoveCommand);
            LeftClick(live, removePort);
            Assert.Equal("Steel: 100, Water: 30", restored.NeedsText);
            window.FindControl<Button>("ClearMarketSearch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(model.WishList.HasItems);
            Assert.False(overlay.IsVisible);
            Assert.Empty(restored.Results);
        }
        finally
        {
            owner.Close();
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaFact]
    public async Task WishListPopoutReopensIndependentlyAndClosesOnCommanderConsentAndOwnerChanges()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SrvSurvey-wishlist-" + Guid.NewGuid().ToString("N"));
        using var http = new HttpClient(new RavenHandler());
        using var model = new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")),
            new RavenColonialClient(http)
        );
        var owner = new Window();
        using var coordinator = new ColonizationProjectPreviewWindowCoordinator(model, owner);
        try
        {
            owner.Show();
            coordinator.ShowWishList();
            Assert.Null(coordinator.WishListWindow);
            Assert.False(model.OpenWishListCommand.CanExecute(null));
            model.IsEnabled = true;
            coordinator.ShowWishList();
            Assert.Null(coordinator.WishListWindow);
            await model.SetCommanderAsync("Example Cmdr");
            model.OpenWishListCommand.Execute(null);
            ColonizationWishListWindow first = coordinator.WishListWindow!;
            first.WindowState = WindowState.Minimized;
            model.OpenWishListCommand.Execute(null);
            Assert.Same(first, coordinator.WishListWindow);
            Assert.Equal(WindowState.Normal, first.WindowState);
            first.Close();
            Assert.Null(coordinator.WishListWindow);
            model.OpenWishListCommand.Execute(null);
            Assert.NotSame(first, coordinator.WishListWindow);
            await model.SetCommanderAsync(null);
            Assert.Null(coordinator.WishListWindow);
            await model.SetCommanderAsync("Example Cmdr");
            model.OpenWishListCommand.Execute(null);
            model.IsEnabled = false;
            Assert.Null(coordinator.WishListWindow);
            model.IsEnabled = true;
            model.OpenWishListCommand.Execute(null);
            owner.Close();
            Assert.Null(coordinator.WishListWindow);
            coordinator.ShowWishList();
            Assert.Null(coordinator.WishListWindow);
            var designer = new ColonizationWishListWindow();
            designer.Show();
            designer.Close();
        }
        finally
        {
            owner.Close();
            Directory.Delete(directory, true);
        }
    }

    private static void LeftClick(Window window, Control control)
    {
        Point point =
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("The control is not attached to the window.");
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
    }

    [AvaloniaTheory]
    [InlineData(680)]
    [InlineData(1180)]
    public async Task KiloReviewManyCommodityTagsWrapWithinTheViewport(int width)
    {
        ColonizationBuildCost build = ColonizationBuildCatalog.LoadEmbedded().FindByBuildType("asteroid")!;
        ColonizationProject project = ColonizationShoppingViewModelTests.Projects()[0] with
        {
            Commodities = build.CommodityCosts.ToDictionary(pair => pair.Key, pair => pair.Value),
        };
        using var model = new ColonizationShoppingViewModel(
            [project],
            () => "Sol",
            new ColonizationShoppingViewModelTests.SearchStub(
                project
                    .Commodities.Select(pair => ColonizationShoppingViewModelTests.Quote(1, pair.Key, pair.Value))
                    .ToArray()
            )
        );
        await model.SearchAsync();
        model.Results[0].IsExpanded = true;
        var window = new ColonizationShoppingTestWindow(model) { Width = width, Height = 900 };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ItemsControl supplies = window
                .GetVisualDescendants()
                .OfType<ItemsControl>()
                .Single(control => control.Classes.Contains("market-supplies"));
            Button[] tags = supplies
                .GetVisualDescendants()
                .OfType<Button>()
                .Where(button => button.Classes.Contains("supply-button"))
                .ToArray();
            Assert.True(tags.Length > 10);
            Assert.True(
                tags.Select(tag => Math.Round(tag.TranslatePoint(default, supplies)!.Value.Y)).Distinct().Count() > 1
            );
            Assert.True(supplies.Bounds.Width < width);
            Assert.All(
                tags,
                tag => Assert.True(tag.TranslatePoint(new Point(tag.Bounds.Width, 0), window)!.Value.X <= width)
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task KiloReviewManyUnconfirmedDeliveriesKeepRecoveryAndTabsReachable()
    {
        string directory = Path.Combine(Path.GetTempPath(), "srvsurvey-kilo-recovery-" + Guid.NewGuid().ToString("N"));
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
                    "Test Cmdr|F123|True",
                    "build-" + index,
                    "Test Cmdr",
                    new() { ["steel"] = 10 },
                    "delivery-" + index,
                    true
                ))
                .ToArray()
        );
        using var http = new HttpClient(new RavenHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        main.Colonization.SetCommanderProfile("F123", true, "test-key");
        await main.Colonization.SetCommanderAsync("Test Cmdr");
        Assert.Equal(40, main.Colonization.UnconfirmedContributions.Count);
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Width = 900,
            Height = 700,
            Content = view,
        };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            TabControl tabs = view.FindControl<TabControl>("ColonizationTabs")!;
            Assert.True(
                tabs.Bounds.Height >= 150,
                $"Recovery left only {tabs.Bounds.Height} pixels for workspace tabs."
            );
            Button retry = view.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, "Retry selected deliveries"));
            ScrollViewer recovery = Assert.IsType<ScrollViewer>(
                retry.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(),
                exactMatch: false
            );
            Assert.True(recovery.Extent.Height > recovery.Viewport.Height);
            recovery.ScrollToEnd();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.InRange(retry.TranslatePoint(default, window)!.Value.Y, 0, window.Height - retry.Bounds.Height);
        }
        finally
        {
            window.Close();
            await main.DisposeAsync();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
