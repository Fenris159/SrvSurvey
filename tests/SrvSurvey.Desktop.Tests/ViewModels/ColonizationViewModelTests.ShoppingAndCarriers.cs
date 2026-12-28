using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class ColonizationViewModelTests
{
    [Fact]
    public async Task DisposingTheWorkspaceAlsoStopsItsShoppingModel()
    {
        using ColonizationViewModel model = Create(ShoppingClient(100));
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.True(shopping.CanSearch);
        model.Dispose();
        Assert.False(shopping.CanSearch);
    }

    [Theory]
    [InlineData(false, 40)]
    [InlineData(true, 100)]
    public async Task LegacyCarrierPreferenceIsConsistentBeforeAndAfterReopeningSearch(bool hasPreference, int expected)
    {
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        store.SaveEnabled(true);
        store.SaveShopping(
            "Test Cmdr",
            new ColonizationShoppingSession(
                ["one"],
                new()
                {
                    ReferenceSystem = "Sol",
                    CompletedSystem = "Sol",
                    CompletedRadius = 100,
                    CompletedAt = DateTimeOffset.UtcNow,
                    UseCarrierDifference = false,
                    HasCarrierDifferencePreference = hasPreference,
                    Quotes = [ColonizationShoppingViewModelTests.Quote(1, "steel", 500)],
                    WishList = [new("1", "steel", 100)],
                }
            )
        );
        StubRavenColonialClient client = ShoppingClient(100);
        client.Workspace = client.Workspace with
        {
            FleetCarriers =
            [
                new()
                {
                    MarketId = 42,
                    Name = "ABC-123",
                    Cargo = new() { ["steel"] = 60 },
                },
            ],
        };
        using ColonizationViewModel model = Create(client);
        await model.SetCommanderAsync("Test Cmdr");
        string before = Assert.Single(model.WishList.Stations).Children[0].Label;
        Assert.Equal($"Steel: {expected}", before);
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal(expected, Assert.Single(shopping.CaptureState().WishList).Quantity);
        Assert.Equal(before, Assert.Single(model.WishList.Stations).Children[0].Label);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CarrierDifferenceReconcilesSimultaneousProjectAndManifestUpdates(bool closeSearch)
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "AAA-111",
            Cargo = new() { ["steel"] = 100 },
        };
        StubRavenColonialClient client = ShoppingClient(300);
        client.Workspace = client.Workspace with { FleetCarriers = [carrier] };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 500),
            ])
        );
        shopping.ReferenceSystem = "Sol";
        model.SelectedPlanningCarrier = model.PlanningCarrierOptions.Single(choice => choice.MarketId == 42);
        shopping.SelectedCarrier = shopping.CarrierOptions.Single(choice => choice.MarketId == 42);
        shopping.UseCarrierDifference = true;
        await shopping.SearchAsync();
        shopping.Results[0].ToggleWishListCommand.Execute(null);
        Assert.Equal("Steel: 200", Assert.Single(model.WishList.Stations).Children[0].Label);
        if (closeSearch)
        {
            shopping.Dispose();
        }
        client.Workspace = ShoppingWorkspace(250) with
        {
            FleetCarriers = [carrier with { Cargo = new() { ["steel"] = 50 } }],
        };
        await model.RefreshAsync();
        Assert.Equal("Steel: 200", Assert.Single(model.WishList.Stations).Children[0].Label);
        client.Workspace = client.Workspace with
        {
            FleetCarriers = [carrier with { Cargo = new() { ["steel"] = 150 } }],
        };
        await model.RefreshAsync();
        Assert.Equal("Steel: 100", Assert.Single(model.WishList.Stations).Children[0].Label);
        using ColonizationViewModel restarted = Create(client);
        await restarted.SetCommanderAsync("Test Cmdr");
        using ColonizationShoppingViewModel reopened = restarted.CreateShopping(
            [restarted.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.True(reopened.UseCarrierDifference);
        Assert.Equal(42, reopened.SelectedCarrier.MarketId);
        Assert.True(reopened.IsFullyPlanned);
        Assert.Equal(100, Assert.Single(reopened.CaptureState().WishList).Quantity);
        reopened.Dispose();
        client.Workspace = client.Workspace with { FleetCarriers = [] };
        await restarted.RefreshAsync();
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal(0, store.LoadShopping("Test Cmdr")!.Search!.SelectedCarrierMarketId);
        Assert.Equal("Steel: 100", Assert.Single(restarted.WishList.Stations).Children[0].Label);
    }

    [Fact]
    public async Task ShoppingSurvivesApplicationRestartWithSelectedProjectsAndCommanderIsolation()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [Project("one", "Port", remaining: 100), Project("two", "Planned", remaining: 200)],
                [],
                null,
                []
            ),
        };
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            model.Projects[0].IsShoppingSelected = true;
            model.Projects[1].IsShoppingSelected = true;
            using ColonizationShoppingViewModel shopping = model.CreateShopping(
                model.Projects.Select(row => row.Project).ToArray(),
                new ColonizationShoppingViewModelTests.SearchStub([
                    ColonizationShoppingViewModelTests.Quote(1, "steel", 500),
                ])
            );
            shopping.ReferenceSystem = "Sol";
            await shopping.SearchAsync();
            shopping.Results[0].ToggleWishListCommand.Execute(null);
            Assert.True(model.WishList.HasItems);
            shopping.MaximumArrivalText = "250";
            Assert.Equal("Reopen Search", model.SearchMarketsButtonText);
        }
        using ColonizationViewModel restarted = Create(client);
        await restarted.SetCommanderAsync("test cmdr");
        Assert.All(restarted.Projects, row => Assert.True(row.IsShoppingSelected));
        Assert.Equal("Reopen Search", restarted.SearchMarketsButtonText);
        Assert.Single(restarted.WishList.Stations);
        var offline = new ColonizationShoppingViewModelTests.SearchStub([]);
        using (
            ColonizationShoppingViewModel reopened = restarted.CreateShopping(
                restarted.Projects.Reverse().Select(row => row.Project).ToArray(),
                offline
            )
        )
        {
            Assert.True(Assert.Single(reopened.Results).IsWishListed);
            Assert.True(reopened.IsFullyPlanned);
            Assert.Equal("250", reopened.MaximumArrivalText);
            Assert.Equal(0, offline.Calls);
        }
        await restarted.SetCommanderAsync("Other Cmdr");
        Assert.False(restarted.WishList.HasItems);
        Assert.All(restarted.Projects, row => Assert.False(row.IsShoppingSelected));
        Assert.Equal("Search Markets", restarted.SearchMarketsButtonText);
        await restarted.SetCommanderAsync("Test Cmdr");
        Assert.Equal("Reopen Search", restarted.SearchMarketsButtonText);
    }

    [Fact]
    public async Task ChangedSelectionRetainsCriteriaAndRejectsObsoleteSessionWrites()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [Project("one", "Port", remaining: 100), Project("two", "Planned", remaining: 200)],
                [],
                null,
                []
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        using ColonizationShoppingViewModel first = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal("Reopen Search", model.SearchMarketsButtonText);
        first.RadiusText = "25";
        model.Projects[1].IsShoppingSelected = true;
        first.RadiusText = "500";
        first.SaveWorkspace();
        first.Dispose();
        Assert.Equal("Reopen Search", model.SearchMarketsButtonText);
        using ColonizationViewModel restarted = Create(client);
        await restarted.SetCommanderAsync("Test Cmdr");
        Assert.Equal("Reopen Search", restarted.SearchMarketsButtonText);
        Assert.All(restarted.Projects, row => Assert.True(row.IsShoppingSelected));
        using ColonizationShoppingViewModel second = restarted.CreateShopping(
            restarted.Projects.Select(row => row.Project).ToArray(),
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Empty(second.Results);
        Assert.Equal("25", second.RadiusText);
        client.Workspace = new ColonizationCommanderProjects([Project("one", "Port", remaining: 100)], [], null, []);
        await restarted.RefreshAsync();
        Assert.Equal("Reopen Search", restarted.SearchMarketsButtonText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WishListRemovalsStayRemovedAcrossSearchCloseAndApplicationRestart(bool closeSearchFirst)
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("one", "Port", remaining: 100)], [], null, []),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 50),
                ColonizationShoppingViewModelTests.Quote(2, "steel", 50),
            ])
        );
        shopping.ReferenceSystem = "Sol";
        await shopping.SearchAsync();
        shopping.Results.Single(row => row.Station == "Port 1").ToggleWishListCommand.Execute(null);
        shopping.Results.Single(row => row.Station == "Port 2").ToggleWishListCommand.Execute(null);
        if (closeSearchFirst)
        {
            shopping.Dispose();
        }
        model.WishList.Stations[0].Children[0].RemoveCommand.Execute(null);
        Assert.Equal("Port 2", Assert.Single(model.WishList.Stations).Label);
        if (!closeSearchFirst)
        {
            Assert.False(shopping.Results[0].IsWishListed);
            Assert.False(shopping.Results[0].AvailableSupplies[0].IsWishListed);
        }
        model.WishList.Stations[0].RemoveCommand.Execute(null);
        Assert.False(model.WishList.HasItems);
        shopping.Dispose();
        using ColonizationViewModel restarted = Create(client);
        await restarted.SetCommanderAsync("Test Cmdr");
        Assert.False(restarted.WishList.HasItems);
        using ColonizationShoppingViewModel reopened = restarted.CreateShopping(
            [restarted.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal(2, reopened.Results.Count);
        Assert.All(reopened.Results, row => Assert.False(row.IsWishListed));
        Assert.Empty(reopened.CaptureState().WishList);
    }

    [Fact]
    public async Task LegacyWishListsMigrateBeforeClosedWindowRemovalsWithoutGrowingOtherPurchases()
    {
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        store.SaveEnabled(true);
        store.SaveShopping(
            "Test Cmdr",
            new ColonizationShoppingSession(
                ["one"],
                new ColonizationShoppingState
                {
                    ReferenceSystem = "Sol",
                    Quotes =
                    [
                        ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
                        ColonizationShoppingViewModelTests.Quote(2, "steel", 500),
                    ],
                    WishList = [new("1", "steel"), new("2", "steel")],
                }
            )
        );
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("one", "Port", remaining: 300)], [], null, []),
        };
        using ColonizationViewModel model = Create(client);
        await model.SetCommanderAsync("Test Cmdr");
        Assert.Equal("Steel: 200", model.WishList.Stations[1].Children[0].Label);
        model.WishList.Stations[0].RemoveCommand.Execute(null);
        Assert.Equal("Steel: 200", Assert.Single(model.WishList.Stations).Children[0].Label);
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal("Steel: 100", shopping.NeedsText);
        Assert.Equal(200, Assert.Single(shopping.CaptureState().WishList).Quantity);
    }

    [Theory]
    [InlineData(false, 150)]
    [InlineData(true, 150)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    public async Task ProjectRefreshPermanentlyCapsPurchasesWhetherSearchIsOpenOrClosed(bool closeSearch, int remaining)
    {
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 100),
                ColonizationShoppingViewModelTests.Quote(2, "steel", 500),
            ])
        );
        shopping.ReferenceSystem = "Sol";
        await shopping.SearchAsync();
        shopping.Results.Single(row => row.Station == "Port 1").ToggleWishListCommand.Execute(null);
        shopping.Results.Single(row => row.Station == "Port 2").ToggleWishListCommand.Execute(null);
        if (closeSearch)
        {
            shopping.Dispose();
        }
        client.Workspace = ShoppingWorkspace(remaining);
        await model.RefreshAsync();
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal(remaining, store.LoadShopping("Test Cmdr")!.Search!.WishList.Sum(item => item.Quantity));
        client.Workspace = ShoppingWorkspace(300);
        await model.RefreshAsync();
        Assert.Equal(remaining, store.LoadShopping("Test Cmdr")!.Search!.WishList.Sum(item => item.Quantity));
        using ColonizationViewModel restarted = Create(client);
        await restarted.SetCommanderAsync("Test Cmdr");
        Assert.Equal(remaining > 0, restarted.WishList.HasItems);
        using ColonizationShoppingViewModel reopened = restarted.CreateShopping(
            [restarted.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal(300 - remaining, Assert.Single(reopened.Needs).Remaining);
        Assert.Equal(remaining, reopened.CaptureState().WishList.Sum(item => item.Quantity));
    }

    [Fact]
    public async Task EmptyAuthoritativeProjectSnapshotInvalidatesTheSavedSelection()
    {
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal("Reopen Search", model.SearchMarketsButtonText);
        client.Workspace = new ColonizationCommanderProjects([], [], null, []);
        await model.RefreshAsync();
        Assert.Equal("Search Markets", model.SearchMarketsButtonText);
        Assert.False(model.CanSearchMarkets);
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Empty(store.LoadShopping("Test Cmdr")!.ProjectIds);
        Assert.Null(store.LoadShopping("Test Cmdr")!.Search);
        shopping.Dispose();
        Assert.Null(store.LoadShopping("Test Cmdr")!.Search);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleLegacyCacheCannotShrinkPurchasesOrRemoveNewerSelectedProjects(bool omitSelectedBuild)
    {
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        store.SaveEnabled(true);
        store.SaveShopping(
            "Test Cmdr",
            new ColonizationShoppingSession(
                ["one"],
                new ColonizationShoppingState
                {
                    ReferenceSystem = "Sol",
                    Quotes = [ColonizationShoppingViewModelTests.Quote(1, "steel", 500)],
                    WishList = [new("1", "steel", 300)],
                }
            )
        );
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "F123-colony.json"),
            JsonSerializer.Serialize(
                new
                {
                    cmdr = "Test Cmdr",
                    projects = new[] { Project(omitSelectedBuild ? "older" : "one", "Cached Port", 100) },
                }
            )
        );
        StubRavenColonialClient client = ShoppingClient(300);
        var response = new TaskCompletionSource<ColonizationCommanderProjects>();
        var started = new TaskCompletionSource();
        client.LoadWorkspace = _ =>
        {
            started.SetResult();
            return response.Task;
        };
        using var model = new ColonizationViewModel(
            store,
            client,
            legacyProfileStore: new LegacyColonizationProfileStore(directory)
        );
        model.SetCommanderProfile("F123", true, apiKey: null);
        Task load = model.SetCommanderAsync("Test Cmdr");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(100, Assert.Single(model.Projects).Project.Commodities["steel"]);
        Assert.False(model.CanSearchMarkets);
        model.OpenShopping();
        Assert.Null(model.MarketSearchWorkspace);
        Assert.Throws<InvalidOperationException>(() =>
            model.CreateShopping([model.Projects[0].Project], new ColonizationShoppingViewModelTests.SearchStub([]))
        );
        Assert.Equal(300, Assert.Single(store.LoadShopping("Test Cmdr")!.Search!.WishList).Quantity);
        Assert.Equal("one", Assert.Single(store.LoadShopping("Test Cmdr")!.ProjectIds));
        response.SetResult(client.Workspace);
        await load;
        Assert.True(Assert.Single(model.Projects).IsShoppingSelected);
        Assert.True(model.CanSearchMarkets);
        using ColonizationShoppingViewModel reopened = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal(300, Assert.Single(reopened.CaptureState().WishList).Quantity);
        Assert.Equal("Steel: 300", Assert.Single(Assert.Single(model.WishList.Stations).Children).Label);
        Assert.Equal(300, Assert.Single(store.LoadShopping("Test Cmdr")!.Search!.WishList).Quantity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LateProjectResponsesCannotChangeSavedPurchasesAfterShutdown(
        bool disposeWorkspace,
        bool failRequest
    )
    {
        StubRavenColonialClient client = ShoppingClient(300);
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.Projects[0].IsShoppingSelected = true;
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects[0].Project],
            new ColonizationShoppingViewModelTests.SearchStub([
                ColonizationShoppingViewModelTests.Quote(1, "steel", 500),
            ])
        );
        shopping.ReferenceSystem = "Sol";
        await shopping.SearchAsync();
        shopping.Results[0].ToggleWishListCommand.Execute(null);
        shopping.Dispose();
        var response = new TaskCompletionSource<ColonizationCommanderProjects>();
        client.LoadWorkspace = _ => response.Task;
        Task refresh = model.RefreshAsync();
        if (disposeWorkspace)
        {
            model.Dispose();
        }
        else
        {
            model.IsEnabled = false;
        }
        string status = model.StatusMessage;
        if (failRequest)
        {
            response.SetException(new HttpRequestException("offline"));
        }
        else
        {
            response.SetResult(ShoppingWorkspace(100));
        }
        await refresh;
        Assert.Equal(status, model.StatusMessage);
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal(300, Assert.Single(store.LoadShopping("Test Cmdr")!.Search!.WishList).Quantity);
        if (disposeWorkspace)
        {
            Assert.Equal(300, Assert.Single(model.Projects).Project.Commodities["steel"]);
        }
        else
        {
            Assert.Empty(model.Projects);
        }
    }

    [Fact]
    public void ShoppingStoreRejectsInvalidDataAndPreservesOtherCommandersAndUiSettings()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);
        store.SaveEnabled(true);
        Assert.Null(store.LoadShopping("Test"));
        var session = new ColonizationShoppingSession(["one"], new ColonizationShoppingState());
        store.SaveShopping("Test", session);
        store.SaveShopping("Other", new ColonizationShoppingSession(["two"], null));
        Assert.True(store.LoadEnabled());
        Assert.Equal("one", Assert.Single(store.LoadShopping("TEST")!.ProjectIds));
        Assert.Equal("two", Assert.Single(store.LoadShopping("other")!.ProjectIds));
        string shoppingPath = path + ".shopping.json";
        foreach (
            string invalid in new[]
            {
                "broken",
                "[]",
                "{\"Version\":2}",
                "{\"Version\":\"bad\"}",
                "{\"Version\":1,\"TEST\":{\"ProjectIds\":null}}",
                "{\"Version\":1,\"TEST\":{\"ProjectIds\":[null]}}",
            }
        )
        {
            File.WriteAllText(shoppingPath, invalid);
            Assert.Null(store.LoadShopping("Test"));
        }
        JsonObject validState = JsonSerializer.SerializeToNode(session.Search)!.AsObject();
        foreach (
            string property in new[]
            {
                "ReferenceSystem",
                "RadiusText",
                "MaximumAgeText",
                "MaximumArrivalText",
                "MinimumPad",
                "Sort",
                "Warnings",
                "WarningEntries",
                "CompletedSystem",
                "ExcludedCommodities",
                "ExpandedMarkets",
                "SearchedCommodities",
                "Quotes",
                "WishList",
            }
        )
        {
            JsonObject invalidState = validState.DeepClone().AsObject();
            invalidState[property] = null;
            WriteShopping(invalidState);
            Assert.Null(store.LoadShopping("Test"));
        }
        foreach (string? warning in new string?[] { null, "", " " })
        {
            JsonObject invalidState = validState.DeepClone().AsObject();
            invalidState["WarningEntries"] = new JsonArray(JsonValue.Create(warning));
            WriteShopping(invalidState);
            Assert.Null(store.LoadShopping("Test"));
        }
        validState["Quotes"] = new JsonArray((JsonNode?)null);
        WriteShopping(validState);
        Assert.Null(store.LoadShopping("Test"));

        void WriteShopping(JsonObject state)
        {
            File.WriteAllText(
                shoppingPath,
                new JsonObject
                {
                    ["Version"] = 1,
                    ["TEST"] = new JsonObject { ["ProjectIds"] = new JsonArray("one"), ["Search"] = state },
                }.ToJsonString()
            );
        }
    }

    [Fact]
    public async Task UnlockingReconcilesTheWorkspaceBeforeTheNextPurchaseIsDeducted()
    {
        StubRavenColonialClient client = SavePurchaseList();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.OpenShopping();
        ColonizationShoppingViewModel shopping = model.MarketSearchWorkspace!;
        shopping.IsWishListLocked = true;
        client.Workspace = new([Project("one", "Port", 50)], [], null, []);
        await model.RefreshAsync();
        Assert.Equal(220, shopping.CaptureState().WishList.Sum(item => item.Quantity));

        shopping.IsWishListLocked = false;

        Assert.Equal(50, shopping.CaptureState().WishList.Sum(item => item.Quantity));
        Assert.Equal(50, model.WishList.Stations.Sum(station => station.Tonnes));
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal(50, store.LoadShopping("Test Cmdr")!.Search!.WishList.Sum(item => item.Quantity));
        await model.SynchronizeLiveProjectsAsync([Event("MarketBuy", "\"Type\":\"steel\",\"Count\":30")], true);
        Assert.Equal(20, Assert.Single(shopping.CaptureState().WishList).Quantity);
        Assert.Equal("Steel: 20", Assert.Single(model.WishList.Stations).Children[0].Label);
        Assert.Equal(20, Assert.Single(store.LoadShopping("Test Cmdr")!.Search!.WishList).Quantity);
    }

    [Fact]
    public async Task LockedShoppingListSurvivesNewProjectsAndRestartsAndStillConsumesPurchases()
    {
        StubRavenColonialClient client = SavePurchaseList();
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            model.OpenShopping();
            model.MarketSearchWorkspace!.IsWishListLocked = true;
            model.Projects[0].IsShoppingSelected = false;
            Assert.Null(model.MarketSearchWorkspace);
            Assert.Equal(2, model.WishList.Stations.Count);
            client.Workspace = new(
                [Project("two", "Water project", 120) with { Commodities = new() { ["water"] = 120 } }],
                [],
                null,
                []
            );
            await model.RefreshAsync();
            model.MarketSearchFactory = () =>
                new ColonizationShoppingViewModelTests.SearchStub([
                    ColonizationShoppingViewModelTests.Quote(3, "water", 200),
                ]);
            model.Projects[0].IsShoppingSelected = true;
            await model.MarketSearchWorkspace!.SearchAsync();
            Assert.True(model.MarketSearchWorkspace.IsWishListLocked);
            Assert.Equal(220, model.MarketSearchWorkspace.CaptureState().WishList.Sum(item => item.Quantity));
            Assert.All(model.WishList.Stations, station => Assert.StartsWith("Steel:", station.Children[0].Label));
        }
        using ColonizationViewModel restored = Create(client);
        restored.IsEnabled = true;
        await restored.SetCommanderAsync("Test Cmdr");
        restored.OpenShopping();
        Assert.True(restored.MarketSearchWorkspace!.IsWishListLocked);
        Assert.Equal(2, restored.WishList.Stations.Count);
        await restored.SynchronizeLiveProjectsAsync([Event("MarketBuy", "\"Type\":\"steel\",\"Count\":30")], true);
        Assert.Equal("Steel: 190", Assert.Single(restored.WishList.Stations).Children[0].Label);
        restored.MarketSearchWorkspace.ClearWishListCommand.Execute(null);
        Assert.False(restored.WishList.HasItems);
        Assert.True(restored.MarketSearchWorkspace.IsWishListLocked);
        ColonizationShoppingState saved = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"))
            .LoadShopping("Test Cmdr")!
            .Search!;
        Assert.Empty(saved.WishList);
        Assert.True(saved.IsWishListLocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShoppingPurchasesUpdateClosedAndOpenSearchesAndSurviveRestartWithoutDoubleCounting(
        bool openSearch
    )
    {
        StubRavenColonialClient client = SavePurchaseList();
        JournalEventEnvelope purchase = Event(
            "MarketBuy",
            "\"MarketID\":9999,\"Type\":\"$Steel_Name;\",\"Count\":30"
        ) with
        {
            SourceRecordIdentity = "purchase.log:100",
        };
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            model.ApplyJournalEvents([Event("Loadout", "\"CargoCapacity\":100")]);
            Assert.Equal(3, model.WishList.TotalTripsInCurrentShip);
            if (openSearch)
            {
                model.OpenShopping();
            }
            await model.SynchronizeLiveProjectsAsync([purchase], allowPublishing: false);
            Assert.Equal(2, model.WishList.Stations.Count);
            await model.SynchronizeLiveProjectsAsync([purchase], allowPublishing: true);
            await model.SynchronizeLiveProjectsAsync([purchase], allowPublishing: true);

            Assert.Equal("Steel: 190", Assert.Single(model.WishList.Stations).Children[0].Label);
            Assert.Equal(2, model.WishList.TotalTripsInCurrentShip);
            Assert.Equal(220, Assert.Single(model.Projects).Project.RemainingRequired);
            if (openSearch)
            {
                Assert.Equal(190, Assert.Single(model.MarketSearchWorkspace!.CaptureState().WishList).Quantity);
                model.MarketSearchWorkspace.SaveWorkspace();
            }
            model.ApplyJournalEvents([Event("Loadout", "\"CargoCapacity\":400")]);
            Assert.Equal(1, model.WishList.TotalTripsInCurrentShip);
        }
        using ColonizationViewModel restarted = Create(client);
        restarted.IsEnabled = true;
        await restarted.SetCommanderAsync("Test Cmdr");
        await restarted.SynchronizeLiveProjectsAsync([purchase], allowPublishing: true);
        Assert.Equal("Steel: 190", Assert.Single(restarted.WishList.Stations).Children[0].Label);
        await restarted.SetCommanderAsync("Other Cmdr");
        await restarted.SynchronizeLiveProjectsAsync([purchase], allowPublishing: true);
        Assert.False(restarted.WishList.HasItems);
        await restarted.SetCommanderAsync("Test Cmdr");
        restarted.OpenShopping();
        ColonizationShoppingState saved = restarted.MarketSearchWorkspace!.CaptureState();
        Assert.Equal(190, Assert.Single(saved.WishList).Quantity);
        Assert.Single(saved.AppliedPurchaseIds);
        await restarted.SynchronizeLiveProjectsAsync(
            [Event("MarketBuy", "\"MarketID\":10000,\"Type\":\"Steel\",\"Count\":220")],
            allowPublishing: true
        );
        Assert.False(restarted.WishList.HasItems);
        Assert.Empty(restarted.MarketSearchWorkspace.CaptureState().WishList);
    }

    [Fact]
    public async Task SeparateIdenticalPurchasesAtDifferentJournalOffsetsBothCountAndRemovalsUpdateTrips()
    {
        StubRavenColonialClient client = SavePurchaseList();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.ApplyJournalEvents([Event("Loadout", "\"CargoCapacity\":100")]);
        JournalEventEnvelope first = Event("MarketBuy", "\"Type\":\"steel\",\"Count\":10") with
        {
            SourceRecordIdentity = "journal:10",
        };
        await model.SynchronizeLiveProjectsAsync([first, first with { SourceRecordIdentity = "journal:20" }], true);
        Assert.Equal("Steel: 200", Assert.Single(model.WishList.Stations).Children[0].Label);
        model.WishList.Stations[0].RemoveCommand.Execute(null);
        Assert.False(model.WishList.HasItems);
        Assert.Equal(0, model.WishList.TotalTripsInCurrentShip);
    }

    [Fact]
    public async Task InvalidTransactionsAndDisabledProfilesDoNotConsumeSavedPurchases()
    {
        StubRavenColonialClient client = SavePurchaseList();
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        await model.SynchronizeLiveProjectsAsync(
            [
                Event("MarketSell", "\"Type\":\"steel\",\"Count\":10"),
                Event("MarketBuy", "\"Count\":10"),
                Event("MarketBuy", "\"Type\":\"steel\""),
                Event("MarketBuy", "\"Type\":\"steel\",\"Count\":\"10\""),
                Event("MarketBuy", "\"Type\":\"steel\",\"Count\":1.5"),
                Event("MarketBuy", "\"Type\":\"steel\",\"Count\":-1"),
                Event("MarketBuy", "\"Type\":\"steel\",\"Count\":0"),
            ],
            true
        );
        Assert.Equal(2, model.WishList.Stations.Count);
        model.IsEnabled = false;
        await model.SynchronizeLiveProjectsAsync([Event("MarketBuy", "\"Type\":\"steel\",\"Count\":220")], true);
        ColonizationShoppingState saved = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"))
            .LoadShopping("Test Cmdr")!
            .Search!;
        Assert.Equal(220, saved.WishList.Sum(item => item.Quantity));
        Assert.Empty(saved.AppliedPurchaseIds);
    }

    [Fact]
    public async Task PurchaseReplayProtectionIsBoundedAndSurvivesOrdinaryWorkspaceSaves()
    {
        using ColonizationViewModel model = Create(SavePurchaseList());
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.OpenShopping();
        JournalEventEnvelope[] purchases = Enumerable
            .Range(0, 520)
            .Select(index =>
                Event("MarketBuy", "\"Type\":\"water\",\"Count\":1") with
                {
                    SourceRecordIdentity = $"journal:{index}",
                }
            )
            .ToArray();
        await model.SynchronizeLiveProjectsAsync(purchases, true);
        model.MarketSearchWorkspace!.ShowShortSupply = false;
        model.MarketSearchWorkspace.SaveWorkspace();

        ColonizationShoppingState saved = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"))
            .LoadShopping("Test Cmdr")!
            .Search!;
        Assert.Equal(512, saved.AppliedPurchaseIds.Count);
        Assert.Equal(220, saved.WishList.Sum(item => item.Quantity));
    }

    private StubRavenColonialClient SavePurchaseList()
    {
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        store.SaveShopping(
            "Test Cmdr",
            new(
                ["one"],
                new ColonizationShoppingState
                {
                    ReferenceSystem = "Sol",
                    Quotes =
                    [
                        ColonizationShoppingViewModelTests.Quote(1, "steel", 20),
                        ColonizationShoppingViewModelTests.Quote(2, "steel", 200),
                    ],
                    WishList = [new("2", "steel", 200), new("1", "steel", 20)],
                }
            )
        );
        return new() { Workspace = new([Project("one", "Port", 220)], [], null, []) };
    }

    [Fact]
    public async Task ShoppingSelectionIsIndependentAndSurvivesRefreshUntilCommanderChanges()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects(
                [Project("one", "Port", remaining: 100), Project("two", "Planned", remaining: 200)],
                ["one"],
                "two",
                []
            ),
        };
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        store.SaveShopping("Test Cmdr", new ColonizationShoppingSession([], null));
        using ColonizationViewModel model = Create(client);
        model.OpenShopping();
        Assert.Null(model.MarketSearchWorkspace);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        Assert.False(model.CanSearchMarkets);
        ColonizationProjectRowViewModel row = model.Projects.Single(row => row.Project.BuildId == "one");
        row.IsShoppingSelected = true;
        row.IsShoppingSelected = true;
        Assert.True(model.SearchMarketsCommand.CanExecute(null));
        model.SearchMarketsCommand.Execute(null);
        Assert.Equal(row.Project.BuildId, Assert.Single(model.MarketSearchWorkspace!.ProjectIds));
        Assert.False(row.IsShown);
        Assert.False(model.HasUnsavedProjectVisibility);
        Assert.Equal(0, client.SaveCount);
        await model.RefreshAsync();
        Assert.True(model.Projects.Single(row => row.Project.BuildId == "one").IsShoppingSelected);
        row.IsShoppingSelected = false;
        Assert.True(model.CanSearchMarkets);
        model.Projects.Single(row => row.Project.BuildId == "one").IsShoppingSelected = false;
        Assert.False(model.CanSearchMarkets);
        model.Projects[1].IsShoppingSelected = true;
        model.IsEnabled = false;
        Assert.False(model.CanSearchMarkets);
        await model.SetCommanderAsync(null);
        Assert.Empty(model.Projects);
    }

    [Theory]
    [InlineData(null, "one,two")]
    [InlineData("one", "one")]
    [InlineData("two", "two")]
    [InlineData("hidden", "hidden")]
    [InlineData("complete", "one,two")]
    [InlineData("missing", "one,two")]
    public async Task FirstMarketVisitSelectsFocusedOrShownIncompleteProjects(string? focus, string expected)
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [
                    Project("one", "Building", 100),
                    Project("two", "Planned", 200) with
                    {
                        IsPlanned = true,
                        SystemName = "Other System",
                    },
                    Project("hidden", "Hidden", 300),
                    Project("complete", "Complete", 0) with
                    {
                        IsComplete = true,
                    },
                ],
                ["hidden"],
                focus,
                []
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(option => option.SystemName == "Test System");
        model.ProjectBuildFilter = model.ProjectBuildOptions[1];
        model.OpenShopping();
        string[] selected = expected.Split(',');
        Assert.Equal(
            selected,
            model
                .Projects.Where(row => row.IsShoppingSelected)
                .Select(row => row.Project.BuildId)
                .Order(StringComparer.Ordinal)
        );
        Assert.Equal(selected, model.MarketSearchWorkspace!.ProjectIds.Order(StringComparer.Ordinal));
        Assert.True(model.CanSearchMarkets);
        Assert.False(model.HasUnsavedProjectVisibility);
        Assert.False(model.Projects.Single(row => row.Project.BuildId == "hidden").IsShown);
        Assert.Equal(0, client.SaveCount);
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Equal(selected, store.LoadShopping("Test Cmdr")!.ProjectIds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task FirstMarketVisitUsesLatestShowChoicesAndKeepsAnExplicitlyClearedSelection()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("one", "First", 100), Project("two", "Second", 200)], [], null, []),
        };
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            model.Projects[0].IsShown = false;
            model.OpenShopping();
            Assert.Equal("two", Assert.Single(model.MarketSearchWorkspace!.ProjectIds));
            model.Projects[1].IsShoppingSelected = false;
            model.SelectedWorkspaceTabIndex = 0;
            model.OpenShopping();
            await model.RefreshAsync();
            Assert.Null(model.MarketSearchWorkspace);
            Assert.All(model.Projects, row => Assert.False(row.IsShoppingSelected));
        }
        using ColonizationViewModel restarted = Create(client);
        await restarted.SetCommanderAsync("Test Cmdr");
        restarted.OpenShopping();
        Assert.Null(restarted.MarketSearchWorkspace);
        Assert.All(restarted.Projects, row => Assert.False(row.IsShoppingSelected));
        await restarted.SetCommanderAsync("Other Cmdr");
        Assert.Equal(2, restarted.MarketSearchWorkspace!.ProjectIds.Count);
        await restarted.SetCommanderAsync("Test Cmdr");
        Assert.Null(restarted.MarketSearchWorkspace);
    }

    [Fact]
    public async Task MarketDefaultsWaitForCurrentProjectsAndForAtLeastOneTrackedProject()
    {
        var response = new TaskCompletionSource<ColonizationCommanderProjects>();
        var client = new StubRavenColonialClient { LoadWorkspace = _ => response.Task };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        Task load = model.SetCommanderAsync("Test Cmdr");
        model.OpenShopping();
        Assert.Null(model.MarketSearchWorkspace);
        var store = new ColonizationSettingsStore(Path.Combine(directory, "ui.json"));
        Assert.Null(store.LoadShopping("Test Cmdr"));
        response.SetResult(new([Project("one", "Hidden", 100)], ["one"], null, []));
        await load;
        Assert.Null(model.MarketSearchWorkspace);
        Assert.Null(store.LoadShopping("Test Cmdr"));
        model.Projects[0].IsShown = true;
        model.OpenShopping();
        Assert.Equal("one", Assert.Single(model.MarketSearchWorkspace!.ProjectIds));
    }

    [Fact]
    public async Task ShoppingAutofillsLatestJournalLocationWithoutApplyingPrimarySelection()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([Project("one", "Port", remaining: 100)], [], "one", []),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.UpdateSystemContext("Sol", null, 10477373803);
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            model.Projects.Select(row => row.Project).ToArray(),
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal("Sol", shopping.ReferenceSystem);
        model.UpdateSystemContext("Achenar", null, 1);
        shopping.UseCurrentLocation();
        Assert.Equal("Achenar", shopping.ReferenceSystem);
    }

    /// <summary>Roster changes retain checked identities and never include newly discovered carriers implicitly.</summary>
    [Fact]
    public void CarrierCheckboxSelectionSurvivesRenamingReorderingAndAddedCarriersWithoutWidening()
    {
        var selection = new ColonizationCarrierSelectionViewModel();
        selection.UpdateCarriers(SevenCheckboxCarriers());
        selection.ClearCommand.Execute(null);
        foreach (long id in new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 })
        {
            selection.Items.Single(item => item.MarketId == id).IsSelected = true;
        }
        selection.UpdateCarriers([
            new() { MarketId = 3_700_000_008, Name = "New carrier" },
            .. SevenCheckboxCarriers()
                .Reverse()
                .Select(carrier => carrier with { DisplayName = "Renamed " + carrier.Name }),
        ]);
        Assert.Equal(
            new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 },
            selection.ResolveCarriers().Select(carrier => carrier.MarketId).Order()
        );
        Assert.Equal("3 carriers selected", selection.SelectionNote);
        Assert.False(selection.Items.Single(item => item.MarketId == 3_700_000_008).IsSelected);
        selection.UpdateCarriers(SevenCheckboxCarriers().Where(carrier => carrier.MarketId != 3_700_000_003).ToArray());
        Assert.Equal(new long[] { 3_700_000_001, 3_700_000_007 }, selection.CaptureSelectedIds().Order());
        Assert.Equal("2 carriers selected", selection.SelectionNote);
    }

    [Fact]
    public async Task ThreeCheckedCarriersDriveLoadedCargoMarketNeedsBulkLinksAndCommanderPersistence()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("build-1", "Port", 1_000)], [], null, SevenCheckboxCarriers()),
        };
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            CheckThreeCarriers(model.CarrierSelection);
            Assert.Equal("30.00%", Assert.Single(model.Projects).CarrierCoverageText);
            using ColonizationShoppingViewModel shopping = model.CreateShopping(
                model.Projects.Select(row => row.Project).ToArray(),
                new ColonizationShoppingViewModelTests.SearchStub([])
            );
            Assert.Equal(700, Assert.Single(shopping.Needs).Remaining);
            Assert.Equal(
                new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 },
                shopping.CarrierSelection.CaptureSelectedIds().Order()
            );
            model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Building
            );
            await model.LinkCarrierToSelectedProjectsAsync();
            Assert.Equal(
                new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 },
                client.ProjectCarrierRequests.Select(request => request.MarketId).Order()
            );
            Assert.Equal(
                new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 },
                Assert.Single(model.Projects).Project.LinkedFleetCarriers.Select(carrier => carrier.MarketId).Order()
            );
            Assert.Equal(300, Assert.Single(model.CommodityOverlay.Plan.Rows).OnFleetCarriers);
            Assert.Equal(700, model.CommodityOverlay.Plan.FleetCarrierDeficit);
            shopping.CarrierSelection.Items.Single(item => item.MarketId == 3_700_000_003).IsSelected = false;
            Assert.Equal(800, Assert.Single(shopping.Needs).Remaining);
            Assert.Equal("20.00%", Assert.Single(model.Projects).CarrierCoverageText);
            Assert.Equal("2 carriers selected", model.CarrierSelection.SelectionNote);
        }
        using ColonizationViewModel reopened = Create(client);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.Equal(
            new long[] { 3_700_000_001, 3_700_000_007 },
            reopened.CarrierSelection.CaptureSelectedIds().Order()
        );
        Assert.Equal("20.00%", Assert.Single(reopened.Projects).CarrierCoverageText);
        await reopened.SetCommanderAsync("Other Cmdr");
        Assert.Equal(7, reopened.CarrierSelection.SelectedCount);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.Equal(
            new long[] { 3_700_000_001, 3_700_000_007 },
            reopened.CarrierSelection.CaptureSelectedIds().Order()
        );
    }

    [Fact]
    public async Task ClearedCarrierCheckboxesStayEmptyAcrossRestartAndNeverExpandToAll()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new([Project("build-1", "Port", 1_000)], [], null, SevenCheckboxCarriers()),
        };
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            model.CarrierSelection.ClearCommand.Execute(null);
            model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Building
            );
            Assert.Equal("0 carriers selected", model.CarrierSelection.SelectionNote);
            Assert.Equal("0.00%", Assert.Single(model.Projects).CarrierCoverageText);
            Assert.False(model.LinkCarrierToSelectedProjectsCommand.CanExecute(null));
            await model.LinkCarrierToSelectedProjectsAsync();
            Assert.Empty(client.ProjectCarrierRequests);
            using ColonizationShoppingViewModel shopping = model.CreateShopping(
                model.Projects.Select(row => row.Project).ToArray(),
                new ColonizationShoppingViewModelTests.SearchStub([])
            );
            Assert.Equal(1_000, Assert.Single(shopping.Needs).Remaining);
        }
        using ColonizationViewModel reopened = Create(client);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.Empty(reopened.CarrierSelection.ResolveCarriers());
        Assert.Equal("0 carriers selected", reopened.CarrierSelection.SelectionNote);
    }

    [Fact]
    public async Task CarrierCheckboxSubsetSurvivesMarketProjectTagChanges()
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [Project("first", "First", 1_000), Project("second", "Second", 1_000)],
                [],
                null,
                SevenCheckboxCarriers()
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.MarketSearchFactory = () => new ColonizationShoppingViewModelTests.SearchStub([]);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        CheckThreeCarriers(model.CarrierSelection);
        model.SelectedWorkspaceTabIndex = 1;
        Assert.NotNull(model.MarketSearchWorkspace);
        Assert.Equal(1_700, Assert.Single(model.MarketSearchWorkspace.Needs).Remaining);
        model.Projects.Single(row => row.Project.BuildId == "second").IsShoppingSelected = false;
        Assert.Equal(700, Assert.Single(model.MarketSearchWorkspace.Needs).Remaining);
        Assert.Equal(
            new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 },
            model.MarketSearchWorkspace.CarrierSelection.CaptureSelectedIds().Order()
        );
        model.Projects.Single(row => row.Project.BuildId == "second").IsShoppingSelected = true;
        Assert.Equal(1_700, Assert.Single(model.MarketSearchWorkspace.Needs).Remaining);
        Assert.Equal("3 carriers selected", model.CarrierSelection.SelectionNote);
    }

    /// <summary>Selects the hand-picked first, third and seventh carriers used by cargo and persistence scenarios.</summary>
    private static void CheckThreeCarriers(ColonizationCarrierSelectionViewModel selection)
    {
        selection.ClearCommand.Execute(null);
        foreach (long id in new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 })
        {
            selection.Items.Single(item => item.MarketId == id).IsSelected = true;
        }
    }

    private static ColonizationFleetCarrier[] SevenCheckboxCarriers() =>
        Enumerable
            .Range(1, 7)
            .Select(index => new ColonizationFleetCarrier
            {
                MarketId = 3_700_000_000L + index,
                Name = $"ABC-00{index}",
                DisplayName = $"Carrier {index}",
                Cargo = new() { ["steel"] = 100 },
            })
            .ToArray();

    /// <summary>Carrier detection sorts the whole list and docking transitions restore normal market categories.</summary>
    [Theory]
    [InlineData("FleetCarrier", "[]", true)]
    [InlineData("fleetcarrier", "[]", true)]
    [InlineData("FleetCarrier", "[\"squadronBank\"]", true)]
    [InlineData(null, "[\"SquadronBank\"]", true)]
    [InlineData("Coriolis", "[]", false)]
    [InlineData("Outpost", "[]", false)]
    [InlineData(null, "[]", false)]
    public async Task CarrierNeedsSortingOnlyAppliesWhileDockedAtCarriers(
        string? stationType,
        string services,
        bool isCarrier
    )
    {
        ColonizationProject project = Project("needs-sort", "Port", 505, marketId: 44, systemAddress: 99) with
        {
            Commodities = new Dictionary<string, int>
            {
                ["aluminium"] = 400,
                ["copper"] = 50,
                ["steel"] = 50,
                ["water"] = 5,
            },
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new ColonizationCommanderProjects([project], [], null, []),
        };
        using ColonizationViewModel viewModel = Create(client);
        viewModel.IsEnabled = true;
        await viewModel.SetCommanderAsync("Test Cmdr");
        string[] normalOrder = CommodityOrder(viewModel);
        string[] normalCategories = viewModel.CommodityOverlay.Groups.Select(group => group.Name).ToArray();
        viewModel.SortNeedsAscendingAtCarriers = true;
        Assert.Equal(normalOrder, CommodityOrder(viewModel));

        string dockProperties = $$"""
            "MarketID":42,"SystemAddress":99,"StarSystem":"Test System","StationName":"Test dock",
            "StationType":{{JsonSerializer.Serialize(stationType)}},"StationServices":{{services}}
            """;
        viewModel.ApplyJournalEvents([Event("Docked", dockProperties)]);
        string[] expectedOrder = isCarrier ? ["water", "copper", "steel", "aluminium"] : normalOrder;
        Assert.Equal(expectedOrder, CommodityOrder(viewModel));
        Assert.Equal(
            isCarrier ? ["Commodities"] : normalCategories,
            viewModel.CommodityOverlay.Groups.Select(group => group.Name)
        );

        viewModel.SortNeedsAscendingAtCarriers = false;
        Assert.Equal(normalOrder, CommodityOrder(viewModel));
        viewModel.SortNeedsAscendingAtCarriers = true;
        Assert.Equal(expectedOrder, CommodityOrder(viewModel));

        viewModel.ApplyJournalEvents([Event("Undocked", "")]);
        Assert.Equal(normalOrder, CommodityOrder(viewModel));
        viewModel.ApplyJournalEvents([Event("Location", dockProperties + ",\"Docked\":true")]);
        Assert.Equal(expectedOrder, CommodityOrder(viewModel));
        viewModel.ApplyJournalEvents([Event("Location", "\"Docked\":false")]);
        Assert.Equal(normalOrder, CommodityOrder(viewModel));
        viewModel.ApplyJournalEvents([Event("Docked", dockProperties)]);
        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":43,"SystemAddress":99,"StarSystem":"Test System","StationName":"Normal station",
                "StationType":"Coriolis","StationServices":["commodities"]
                """
            ),
        ]);
        Assert.Equal(normalOrder, CommodityOrder(viewModel));
        Assert.Equal(normalCategories, viewModel.CommodityOverlay.Groups.Select(group => group.Name));
        viewModel.ApplyJournalEvents([
            Event(
                "Docked",
                """
                "MarketID":44,"SystemAddress":99,"StarSystem":"Test System",
                "StationName":"Orbital Construction Site: Test","StationType":"SpaceConstructionDepot",
                "StationServices":["colonisationcontribution"]
                """
            ),
        ]);
        Assert.True(viewModel.CommodityOverlay.Plan.IsAtConstructionSite);
        Assert.Equal(normalOrder, CommodityOrder(viewModel));
        Assert.Equal(normalCategories, viewModel.CommodityOverlay.Groups.Select(group => group.Name));
    }

    private static string[] CommodityOrder(ColonizationViewModel viewModel) =>
        viewModel.CommodityOverlay.Groups.SelectMany(group => group.Rows).Select(row => row.Commodity).ToArray();

    /// <summary>Restores Use Carrier independently of whether Search Markets was opened.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlanningCarrierSurvivesRestartWithoutShopping(bool restoreProfileFirst)
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [Project("one", "Port", 1_000)],
                [],
                null,
                [
                    new()
                    {
                        MarketId = 42,
                        Name = "AAA-111",
                        Cargo = new() { ["steel"] = 50 },
                    },
                ]
            ),
        };
        using (ColonizationViewModel model = Create(client))
        {
            model.IsEnabled = true;
            await model.SetCommanderAsync("Test Cmdr");
            model.SelectedPlanningCarrier = model.PlanningCarrierOptions.Single(choice => choice.MarketId == 42);
        }

        using ColonizationViewModel reopened = Create(client);
        if (restoreProfileFirst)
        {
            reopened.SetCommanderProfile("F123", true, "test-key");
        }

        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.Equal(42, reopened.SelectedPlanningCarrier.MarketId);
        Assert.Equal("5.00%", Assert.Single(reopened.Projects).CarrierCoverageText);
    }

    /// <summary>Recalculates Loaded against remaining needs and only the carrier selected in Use Carrier.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadedCoverageRecalculatesAfterConstructionDelivery(bool depotSnapshot)
    {
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [Project("one", "Port", 9_922, marketId: 10, systemAddress: 20)],
                [],
                null,
                [
                    new()
                    {
                        MarketId = 42,
                        Name = "AAA-111",
                        Cargo = new() { ["steel"] = 465 },
                    },
                    new()
                    {
                        MarketId = 43,
                        Name = "BBB-222",
                        Cargo = new() { ["steel"] = 400 },
                    },
                ]
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        model.SetCommanderProfile("F123", true, "test-key");
        await model.SetCommanderAsync("Test Cmdr");
        model.SelectedPlanningCarrier = model.PlanningCarrierOptions.Single(choice => choice.MarketId == 42);
        Assert.Equal("4.69%", Assert.Single(model.Projects).CarrierCoverageText);
        JournalEventEnvelope[] delivery =
        [
            Event("Docked", "\"MarketID\":10,\"SystemAddress\":20,\"StationName\":\"Orbital Construction Site: Port\""),
            Event(
                depotSnapshot ? "ColonisationConstructionDepot" : "ColonisationContribution",
                depotSnapshot
                    ? "\"MarketID\":10,\"ConstructionProgress\":0.12054,\"ResourcesRequired\":[{\"Name\":\"$steel_name;\",\"RequiredAmount\":9922,\"ProvidedAmount\":1196}]"
                    : "\"MarketID\":10,\"Contributions\":[{\"Name\":\"$steel_name;\",\"Amount\":1196}]"
            ),
        ];
        model.ApplyJournalEvents(delivery);
        await model.SynchronizeLiveProjectsAsync(delivery, allowPublishing: true);
        Assert.Equal(8_726, Assert.Single(model.Projects).Project.RemainingRequired);
        Assert.Equal("5.33%", Assert.Single(model.Projects).CarrierCoverageText);
        Assert.Equal(42, model.SelectedPlanningCarrier.MarketId);
    }

    [Fact]
    public async Task PlanningCarrierDrivesCoverageAndOpenOrClosedSearchAndPersistsPerCommander()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Name = "AAA-111",
            DisplayName = "Personal",
            Cargo = new() { ["steel"] = 60 },
        };
        var teammate = new ColonizationFleetCarrier
        {
            MarketId = 43,
            Name = "BBB-222",
            DisplayName = "Team",
            Owner = "Someone else",
            Cargo = new() { ["steel"] = 20 },
        };
        var client = new StubRavenColonialClient
        {
            Workspace = new(
                [Project("one", "Port", 100), Project("two", "Planned", 200)],
                [],
                null,
                [carrier, teammate]
            ),
        };
        using ColonizationViewModel model = Create(client);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        Assert.Equal("ALL", model.SelectedPlanningCarrier.Label);
        Assert.Equal(3, model.PlanningCarrierOptions.Count);
        Assert.Equal("80.00%", model.Projects.Single(row => row.Project.BuildId == "one").CarrierCoverageText);
        Assert.Equal("40.00%", model.Projects.Single(row => row.Project.BuildId == "two").CarrierCoverageText);
        model.Projects.Single(row => row.Project.BuildId == "one").IsShoppingSelected = true;
        using ColonizationShoppingViewModel shopping = model.CreateShopping(
            [model.Projects.Single(row => row.Project.BuildId == "one").Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal("Steel: 20", shopping.NeedsText);
        model.SelectedPlanningCarrier = model.PlanningCarrierOptions.Single(choice => choice.MarketId == 43);
        Assert.Equal("20.00%", model.Projects.Single(row => row.Project.BuildId == "one").CarrierCoverageText);
        Assert.Equal(43, shopping.SelectedCarrier.MarketId);
        Assert.Equal("Steel: 80", shopping.NeedsText);
        shopping.Dispose();
        model.SelectedPlanningCarrier = model.PlanningCarrierOptions.Single(choice => choice.MarketId == 42);
        Assert.Equal(
            42,
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json"))
                .LoadShopping("Test Cmdr")!
                .Search!.SelectedCarrierMarketId
        );
        using ColonizationViewModel reopened = Create(client);
        await reopened.SetCommanderAsync("test cmdr");
        Assert.Equal(42, reopened.SelectedPlanningCarrier.MarketId);
        using ColonizationShoppingViewModel search = reopened.CreateShopping(
            [reopened.Projects.Single(row => row.Project.BuildId == "one").Project],
            new ColonizationShoppingViewModelTests.SearchStub([])
        );
        Assert.Equal(42, search.SelectedCarrier.MarketId);
        Assert.Equal("Steel: 40", search.NeedsText);
        client.Workspace = client.Workspace with
        {
            FleetCarriers = [carrier with { Cargo = new() { ["steel"] = 90 } }, teammate],
        };
        await reopened.RefreshAsync();
        Assert.Equal("90.00%", reopened.Projects.Single(row => row.Project.BuildId == "one").CarrierCoverageText);
        Assert.Equal("Steel: 10", search.NeedsText);
        await reopened.SetCommanderAsync("Other Cmdr");
        Assert.Equal("ALL", reopened.SelectedPlanningCarrier.Label);
        await reopened.SetCommanderAsync("Test Cmdr");
        Assert.Equal(42, reopened.SelectedPlanningCarrier.MarketId);
        client.Workspace = client.Workspace with { FleetCarriers = [teammate] };
        await reopened.RefreshAsync();
        Assert.Equal("ALL", reopened.SelectedPlanningCarrier.Label);
        Assert.Equal("20.00%", reopened.Projects.Single(row => row.Project.BuildId == "one").CarrierCoverageText);
    }

    [Fact]
    public void PlanningCarrierStoreHandlesMalformedAndCommanderSpecificPreferences()
    {
        string path = Path.Combine(directory, "ui.json");
        var store = new ColonizationSettingsStore(path);
        Assert.Equal(0, store.LoadPlanningCarrier("Cmdr"));
        store.SavePlanningCarrier("Cmdr", 42);
        Assert.Equal(42, store.LoadPlanningCarrier("CMDR"));
        Assert.Equal(0, store.LoadPlanningCarrier("Other Cmdr"));
        File.WriteAllText(path, """{"Colonization":{"PlanningCarriers":{"CMDR":-1}}}""");
        Assert.Equal(0, store.LoadPlanningCarrier("Cmdr"));
        File.WriteAllText(path, """{"Colonization":{"PlanningCarriers":0}}""");
        Assert.Equal(0, store.LoadPlanningCarrier("Cmdr"));
        store.SavePlanningCarrier("Cmdr", 43);
        Assert.Equal(43, store.LoadPlanningCarrier("Cmdr"));
    }

    private static readonly string[] ProjectCarrierBuildIds =
    [
        "first",
        "second",
        "unchecked",
        "other-system",
        "complete",
        "plan:42:cached",
    ];

    /// <summary>ALL links or unlinks each distinct positive market ID once per eligible shown build.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BulkCarrierAllAppliesEveryDistinctCarrierToEveryCheckedBuildingProject(bool link)
    {
        StubRavenColonialClient client = ProjectCarrierClient();
        client.Workspace = client.Workspace with
        {
            FleetCarriers =
            [
                .. client.Workspace.FleetCarriers,
                new() { MarketId = 42, Name = "Duplicate" },
                new() { MarketId = 0 },
            ],
        };
        using ColonizationViewModel model = await CreateProjectCarrierModelAsync(client);
        model.SelectedPlanningCarrierMarketId = 0;
        await ChangeProjectCarriersAsync(model, link);
        Assert.Equal(
            new[] { ("first", 42L, link), ("first", 43L, link), ("second", 42L, link), ("second", 43L, link) },
            client.ProjectCarrierRequests
        );
        Assert.All(
            model.Projects.Where(row => row.Project.BuildId is "first" or "second"),
            row =>
                Assert.Equal(
                    link ? new long[] { 42, 43 } : [],
                    row.Project.LinkedFleetCarriers.Select(carrier => carrier.MarketId).Order()
                )
        );
        Assert.Equal(
            link ? "Carrier links added: 4. Failed: 0." : "Carrier links removed: 4. Failed: 0.",
            model.StatusMessage
        );
    }

    /// <summary>Bulk actions use the visible Show selection, preserving other carrier links and assignment metadata.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BulkCarrierLinksUseVisibleShowSelectionAndPreserveOtherCarriers(bool link)
    {
        StubRavenColonialClient client = ProjectCarrierClient();
        using ColonizationViewModel model = await CreateProjectCarrierModelAsync(client, "secret-key");
        model.Projects.Single(row => row.Project.BuildId == "unchecked").IsShoppingSelected = true;
        Assert.Contains(model.Projects, row => row.Project.IsPlanned);

        await ChangeProjectCarriersAsync(model, link);

        Assert.Equal(new[] { ("first", 42L, link), ("second", 42L, link) }, client.ProjectCarrierRequests);
        Assert.Equal(["secret-key", "secret-key"], client.ProjectCarrierKeys);
        foreach (
            ColonizationProjectRowViewModel row in model.Projects.Where(row =>
                row.Project.BuildId is "first" or "second"
            )
        )
        {
            Assert.Equal(
                link ? new long[] { 42, 43 } : [43],
                row.Project.LinkedFleetCarriers.Select(carrier => carrier.MarketId).Order()
            );
        }
        if (link)
        {
            Assert.Equal(
                "steel",
                Assert.Single(
                    model
                        .Projects.Single(row => row.Project.BuildId == "first")
                        .Project.LinkedFleetCarriers.Single(carrier => carrier.MarketId == 42)
                        .AssignedCommodities
                )
            );
        }
        ColonizationProject untouched = model.Projects.Single(row => row.Project.BuildId == "unchecked").Project;
        Assert.Equal(new long[] { 42, 43 }, untouched.LinkedFleetCarriers.Select(carrier => carrier.MarketId));
        Assert.False(model.HasUnsavedProjectVisibility);
        Assert.Equal(0, client.SaveCount);
        Assert.Equal(
            link ? "Carrier links added: 2. Failed: 0." : "Carrier links removed: 2. Failed: 0.",
            model.StatusMessage
        );
    }

    /// <summary>Building and Loading require checked projects and available carriers; All Projects and Planning reject bulk writes.</summary>
    [Theory]
    [InlineData("Building")]
    [InlineData("Loading")]
    public async Task BulkCarrierCommandsRequireWriteFilterAvailableCarriersAndCheckedProject(string status)
    {
        StubRavenColonialClient client = ProjectCarrierClient();
        client.Workspace = client.Workspace with
        {
            Projects = [.. client.Workspace.Projects, LoadingProject("loading-command", "Sol")],
        };
        using ColonizationViewModel model = await CreateProjectCarrierModelAsync(client);
        Assert.True(model.LinkCarrierToSelectedProjectsCommand.CanExecute(null));
        foreach (
            ColonizationProjectBuildOption filter in model.ProjectBuildOptions.Where(option =>
                option.Label is not ("Building" or "Loading")
            )
        )
        {
            model.ProjectBuildFilter = filter;
            Assert.False(model.ShowProjectCarrierActions);
            Assert.False(model.LinkCarrierToSelectedProjectsCommand.CanExecute(null));
            await model.LinkCarrierToSelectedProjectsAsync();
            await model.UnlinkCarrierFromSelectedProjectsAsync();
        }
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option => option.Label == status);
        model.SelectedPlanningCarrierMarketId = 0;
        Assert.True(model.ShowProjectCarrierActions);
        Assert.True(model.LinkCarrierToSelectedProjectsCommand.CanExecute(null));
        model.SelectedPlanningCarrierMarketId = 999;
        await model.UnlinkCarrierFromSelectedProjectsAsync();
        model.SelectedPlanningCarrierMarketId = 42;
        model.UncheckProjectSelection();
        Assert.False(model.UnlinkCarrierFromSelectedProjectsCommand.CanExecute(null));
        await model.UnlinkCarrierFromSelectedProjectsAsync();
        Assert.Empty(client.ProjectCarrierRequests);
        model
            .Projects.Single(row => row.Project.BuildId == (status == "Loading" ? "loading-command" : "first"))
            .IsShown = true;
        Assert.True(model.LinkCarrierToSelectedProjectsCommand.CanExecute(null));
    }

    /// <summary>A rejected request preserves that project and reports its failure while subsequent projects continue.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BulkCarrierFailureLeavesRejectedProjectUnchangedAndContinuesWithRemainingProjects(bool link)
    {
        StubRavenColonialClient client = ProjectCarrierClient();
        client.ChangeProjectCarrier = (buildId, _, _) =>
            buildId == "first" ? Task.FromException(new HttpRequestException("Rejected by Raven")) : Task.CompletedTask;
        using ColonizationViewModel model = await CreateProjectCarrierModelAsync(client);

        await ChangeProjectCarriersAsync(model, link);

        Assert.Equal(new[] { ("first", 42L, link), ("second", 42L, link) }, client.ProjectCarrierRequests);
        Assert.Equal(
            new long[] { 42, 43 },
            model
                .Projects.Single(row => row.Project.BuildId == "first")
                .Project.LinkedFleetCarriers.Select(carrier => carrier.MarketId)
        );
        Assert.Equal(
            link ? new long[] { 42, 43 } : [43],
            model
                .Projects.Single(row => row.Project.BuildId == "second")
                .Project.LinkedFleetCarriers.Select(carrier => carrier.MarketId)
                .Order()
        );
        Assert.Contains(
            link ? "Carrier links added: 1. Failed: 1." : "Carrier links removed: 1. Failed: 1.",
            model.StatusMessage
        );
        Assert.Contains("First / AAA-111: Rejected by Raven", model.StatusMessage);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task BulkCarrierOperationCapturesCarrierAndSelectionAndBlocksOverlappingWrites()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StubRavenColonialClient client = ProjectCarrierClient();
        client.ChangeProjectCarrier = (_, _, _) => pending.Task;
        using ColonizationViewModel model = await CreateProjectCarrierModelAsync(client);

        Task change = model.UnlinkCarrierFromSelectedProjectsAsync();
        Assert.True(model.IsBusy);
        Assert.False(model.LinkCarrierToSelectedProjectsCommand.CanExecute(null));
        Assert.False(model.UnlinkCarrierFromSelectedProjectsCommand.CanExecute(null));
        await model.LinkCarrierToSelectedProjectsAsync();
        model.SelectedPlanningCarrierMarketId = 43;
        model.Projects.Single(row => row.Project.BuildId == "second").IsShown = false;
        pending.SetResult();
        await change;

        Assert.Equal(new[] { ("first", 42L, false), ("second", 42L, false) }, client.ProjectCarrierRequests);
        Assert.False(model.Projects.Single(row => row.Project.BuildId == "second").IsShown);
        Assert.True(model.HasUnsavedProjectVisibility);
        Assert.Equal(43, model.SelectedPlanningCarrierMarketId);
        Assert.False(model.IsBusy);
    }

    /// <summary>Commander changes, disabling and disposal stop the remaining writes and discard late local updates.</summary>
    [Theory]
    [InlineData("commander")]
    [InlineData("disabled")]
    [InlineData("disposed")]
    public async Task BulkCarrierOperationStopsWhenItsCommanderContextIsLost(string change)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StubRavenColonialClient client = ProjectCarrierClient();
        client.ChangeProjectCarrier = (_, _, _) => pending.Task;
        using ColonizationViewModel model = await CreateProjectCarrierModelAsync(client);
        Task update = model.UnlinkCarrierFromSelectedProjectsAsync();
        switch (change)
        {
            case "commander":
                await model.SetCommanderAsync("Other Cmdr");
                break;
            case "disabled":
                model.IsEnabled = false;
                break;
            default:
                model.Dispose();
                break;
        }
        pending.SetResult();
        await update;

        Assert.Equal(("first", 42L, false), Assert.Single(client.ProjectCarrierRequests));
        Assert.DoesNotContain("Carrier links removed", model.StatusMessage);
        if (change == "disabled")
        {
            Assert.Empty(model.Projects);
        }
        else
        {
            Assert.Equal(
                new long[] { 42, 43 },
                model
                    .Projects.Single(row => row.Project.BuildId == "first")
                    .Project.LinkedFleetCarriers.Select(carrier => carrier.MarketId)
            );
        }
    }

    private async Task<ColonizationViewModel> CreateProjectCarrierModelAsync(
        StubRavenColonialClient client,
        string? apiKey = null
    )
    {
        ColonizationViewModel model = Create(client);
        if (apiKey is not null)
        {
            model.SetCommanderProfile("F123", true, apiKey);
        }
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        model.ProjectSystemFilter = model.ProjectSystemOptions.Single(option => option.SystemName == "Sol");
        model.ProjectBuildFilter = model.ProjectBuildOptions.Single(option =>
            option.Value == ColonizationProjectBuildFilter.Building
        );
        model.SelectedPlanningCarrierMarketId = 42;
        return model;
    }

    /// <summary>Exercises the same bulk selection and failure scenarios for linking and unlinking.</summary>
    private static Task ChangeProjectCarriersAsync(ColonizationViewModel model, bool link) =>
        link ? model.LinkCarrierToSelectedProjectsAsync() : model.UnlinkCarrierFromSelectedProjectsAsync();

    /// <summary>Provides shown, hidden, completed, synthetic and out-of-system projects with existing carrier assignments.</summary>
    private static StubRavenColonialClient ProjectCarrierClient() =>
        new()
        {
            Workspace = new(
                ProjectCarrierBuildIds
                    .Select(id =>
                        Project(id, id == "first" ? "First" : id, 100) with
                        {
                            SystemName = id == "other-system" ? "Achenar" : "Sol",
                            SystemAddress = id == "other-system" ? 43 : 42,
                            IsComplete = id == "complete",
                            LinkedFleetCarriers =
                                id == "second"
                                    ? [new() { MarketId = 43 }]
                                    :
                                    [
                                        new() { MarketId = 42, AssignedCommodities = ["steel"] },
                                        new() { MarketId = 43 },
                                    ],
                        }
                    )
                    .ToArray(),
                ["unchecked"],
                null,
                [new() { MarketId = 42, Name = "AAA-111" }, new() { MarketId = 43, Name = "BBB-222" }]
            ),
            PlanningSystems = new() { ["Sol"] = FilterPlanningSystem("Sol", 42) },
        };

    internal sealed partial class StubRavenColonialClient : IRavenColonialProjectCarrierClient
    {
        public List<(string BuildId, long MarketId, bool Link)> ProjectCarrierRequests { get; } = [];
        public List<string?> ProjectCarrierKeys { get; } = [];
        public Func<string, long, bool, Task>? ChangeProjectCarrier { get; set; }

        public Task LinkProjectCarrierAsync(
            string buildId,
            long marketId,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => RecordProjectCarrierAsync(buildId, marketId, true, apiKey);

        public Task UnlinkProjectCarrierAsync(
            string buildId,
            long marketId,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => RecordProjectCarrierAsync(buildId, marketId, false, apiKey);

        private Task RecordProjectCarrierAsync(string buildId, long marketId, bool link, string? apiKey)
        {
            ProjectCarrierKeys.Add(apiKey);
            ProjectCarrierRequests.Add((buildId, marketId, link));
            return ChangeProjectCarrier?.Invoke(buildId, marketId, link) ?? Task.CompletedTask;
        }
    }
}

public sealed partial class ColonizationProjectEditorViewModelTests
{
    /// <summary>Manual and planned creation wait for a real build ID before linking the three checked carrier identities.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CarrierCheckboxCreationLinksOnlyTheCheckedSubsetAfterTheBuildIdExists(bool fromPlan)
    {
        var response = new TaskCompletionSource<ColonizationProject?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new StubRavenColonialClient { CreationResponse = response.Task, CreationStarted = started };
        ColonizationProject? installed = null;
        ColonizationProjectEditorViewModel editor = await PrepareCarrierCreationAsync(
            client,
            fromPlan,
            project =>
            {
                installed = project;
                return Task.CompletedTask;
            }
        );
        editor.UpdateCarrierOptions(
            Enumerable
                .Range(1, 7)
                .Select(index => new ColonizationFleetCarrier
                {
                    MarketId = 3_700_000_000L + index,
                    Name = $"ABC-00{index}",
                })
                .ToArray()
        );
        editor.IncludeCarrierLinks = true;
        editor.CarrierSelection.ClearCommand.Execute(null);
        foreach (long id in new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 })
        {
            editor.CarrierSelection.Items.Single(item => item.MarketId == id).IsSelected = true;
        }
        await editor.ReviewAsync();
        Assert.Contains("Link 3 carriers after creation.", editor.ConfirmationSummary);
        Task publish = editor.ConfirmCreateAsync();
        await started.Task;
        int premature = client.CreatedCarrierLinks.Count;
        response.SetResult(CreatedCarrierBuild());
        await publish;
        Assert.Equal(0, premature);
        Assert.Equal(
            new[]
            {
                ("created-build", 3_700_000_001L),
                ("created-build", 3_700_000_003L),
                ("created-build", 3_700_000_007L),
            },
            client.CreatedCarrierLinks.OrderBy(link => link.MarketId)
        );
        Assert.NotNull(installed);
        Assert.Equal(
            new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 },
            installed.LinkedFleetCarriers.Select(carrier => carrier.MarketId).Order()
        );
    }
}

public sealed class ColonizationCarrierNeedsSortingOverlayTests
{
    /// <summary>The single ascending list remains readable when linked carriers cover every category.</summary>
    [Fact]
    public void SortedCarrierListStaysExpandedAndUsesNeedRatherThanCargoDeficit()
    {
        var viewModel = new ColonizationCommodityOverlayViewModel();
        var plan = new ColonizationCommodityPlan
        {
            Title = "Test build",
            ProjectNames = ["Test build"],
            Rows =
            [
                new()
                {
                    Commodity = "steel",
                    DisplayName = "Steel",
                    Category = "Metals",
                    Needed = 100,
                    OnFleetCarriers = 300,
                },
                new()
                {
                    Commodity = "water",
                    DisplayName = "Water",
                    Category = "Chemicals",
                    Needed = 10,
                    OnFleetCarriers = 10,
                },
            ],
            FleetCarriers = [new() { MarketId = 1 }],
        };
        viewModel.ApplyPreferences(
            ColonizationOverlayPreferences.Default with
            {
                SortNeedsAscendingAtCarriers = true,
                HideCollapsedGroups = true,
            }
        );
        viewModel.Apply(plan, null, updatedIsDockedAtCarrier: true);

        ColonizationCommodityGroupViewModel group = Assert.Single(viewModel.Groups);
        Assert.False(group.IsCollapsed);
        Assert.Equal(["water", "steel"], group.Rows.Select(row => row.Commodity));
        Assert.True(group.Rows[0].IsAlternateRow);
        Assert.False(group.Rows[1].IsAlternateRow);
        viewModel.ToggleSatisfiedGroups();
        Assert.Equal(group.Rows, Assert.Single(viewModel.Groups).Rows);
        viewModel.ApplyPendingFleetCarrierCargo(["water"]);
        Assert.Equal(["water", "steel"], Assert.Single(viewModel.Groups).Rows.Select(row => row.Commodity));
    }
}
