using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class CommanderConsolePresentationTests
{
    private static readonly (string Power, string ColorHex)[] PowerplayPalettes =
    [
        ("Aisling Duval", "#0099FF"),
        ("Archon Delaine", "#FF0000"),
        ("A. Lavigny-Duval", "#7F00FF"),
        ("Denton Patreus", "#00FFFF"),
        ("Edmund Mahon", "#019C00"),
        ("Felicia Winters", "#FFC400"),
        ("Jerome Archer", "#DF1DE4"),
        ("Li Yong-Rui", "#33D688"),
        ("Nakato Kaine", "#A3F127"),
        ("Pranav Antal", "#FFFF00"),
        ("Yuri Grom", "#FF8000"),
        ("Zachary Hudson", "#FF0000"),
        ("Zemina Torval", "#0040FF"),
    ];

    /// <summary>Shows the partial-profile notice in the console and removes it after a full refresh.</summary>
    [AvaloniaFact]
    public async Task PartialProfileBannerClearsWhenTheFullProfileRecovers()
    {
        const string warning = "Showing partial Frontier website data.";
        FrontierAccountSnapshot partial = CommanderProfileViewModelTests.CreateSnapshot(DateTimeOffset.UnixEpoch) with
        {
            ProfileWarning = warning,
        };
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(
                new FrontierAccountState(true, partial, partial.FetchedAt),
                partial with
                {
                    ProfileWarning = string.Empty,
                }
            ),
            () => DateTimeOffset.UnixEpoch
        );
        await model.OpenAsync();
        var view = new CommanderProfileView { DataContext = model };
        var window = new Window
        {
            Content = view,
            Width = 1000,
            Height = 800,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            TextBlock banner = Assert.Single(
                view.FindControl<StackPanel>("CommanderFeedback")!.Children.OfType<TextBlock>(),
                block => block.Text == warning
            );
            Assert.True(banner.IsEffectivelyVisible);
            Assert.Equal(warning, banner.Text);

            await model.RefreshAsync();
            HeadlessLayout.Flush(window);

            Assert.False(banner.IsEffectivelyVisible);
            Assert.Equal(string.Empty, banner.Text);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Exercises commander readouts, tab navigation and preserved actions across all six palettes and both breakpoints.</summary>
    [AvaloniaFact]
    public async Task CommanderConsoleKeepsReadoutsAndNavigationReadableAcrossAllPalettes()
    {
        FrontierAccountSnapshot snapshot = ConsoleSnapshot();
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(
                new FrontierAccountState(true, snapshot, snapshot.FetchedAt)
            )
        );
        await model.OpenAsync();
        model.PaneStates.CommanderFactionReputation.IsExpanded = false;
        model.PaneStates.CurrentShipModules.IsExpanded = true;
        model.PaneStates.ShipyardModules.IsExpanded = true;
        var view = new CommanderProfileView { DataContext = model };
        var window = new Window
        {
            Classes = { "app-window" },
            Content = view,
            Width = 1000,
            Height = 960,
        };
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-console-{Guid.NewGuid():N}");
        var theme = new RavenThemeService(
            Application.Current!,
            new ThemePreferenceStore(Path.Combine(root, "ui.json"))
        );
        string previous = theme.Current.Key;
        try
        {
            window.Show();
            foreach (RavenThemeDefinition palette in RavenThemeCatalog.All)
            {
                theme.Select(palette.Key);
                theme.ApplyCurrent();
                foreach (int width in new[] { 1000, 600 })
                {
                    window.Width = width;
                    model.PaneStates.CommanderOwnedFleet.IsExpanded = true;
                    HeadlessLayout.Flush(window);

                    FrontierCommanderTabView commander = Assert.Single(
                        view.GetVisualDescendants().OfType<FrontierCommanderTabView>()
                    );
                    ScrollViewer scroller = commander.FindControl<ScrollViewer>("CommanderScroller")!;
                    Assert.NotNull(scroller);
                    Assert.True(scroller.Extent.Width <= scroller.Viewport.Width + 1);
                    Assert.Equal(model.CommanderName, view.FindControl<TextBlock>("CommanderIdentity")!.Text);
                    Assert.Equal(32, view.FindControl<TextBlock>("CommanderIdentity")!.FontSize);
                    Assert.Equal(model.CurrentLocation, commander.FindControl<TextBlock>("CommanderLocation")!.Text);
                    Assert.Equal(34, commander.FindControl<TextBlock>("CommanderLocation")!.FontSize);
                    Assert.Equal(
                        new Thickness(3, 0, 0, 0),
                        commander.FindControl<Border>("CommanderFlightReadout")!.BorderThickness
                    );
                    Assert.Same(model.RefreshCommand, view.FindControl<Button>("RefreshFrontier")!.Command);
                    Assert.NotNull(view.FindControl<ComboBox>("CommanderSelector")!.SelectedItem);
                    Border[] themedEmblems = commander
                        .GetVisualDescendants()
                        .OfType<Border>()
                        .Where(border => border.Classes.Contains("theme-rank-emblem") && border.IsVisible)
                        .ToArray();
                    Assert.Equal(3, themedEmblems.Length);
                    Assert.All(
                        themedEmblems,
                        emblem =>
                            Assert.Equal(
                                Color.Parse(theme.Current.TextColor),
                                Assert.IsType<ISolidColorBrush>(emblem.Background, exactMatch: false).Color
                            )
                    );
                    ResponsiveColumnsPanel finances = commander.FindControl<ResponsiveColumnsPanel>(
                        "CommanderFinance"
                    )!;
                    Assert.Equal(3, finances.Children.Count(child => child.IsVisible));
                    Assert.False(commander.FindControl<StackPanel>("CommanderDebt")!.IsVisible);
                    foreach (
                        TextBlock value in finances
                            .GetVisualDescendants()
                            .OfType<TextBlock>()
                            .Where(value => value.IsEffectivelyVisible)
                    )
                    {
                        Assert.True(value.Bounds.Height > 0);
                        Point position = value.TranslatePoint(default, finances)!.Value;
                        Assert.True(position.X + value.Bounds.Width <= finances.Bounds.Width + 1);
                    }

                    TabControl tabs = view.FindControl<TabControl>("CommanderProfileTabs")!;
                    Assert.Equal(6, tabs.Items.Count);
                    Expander fleet = commander.FindControl<Expander>("CommanderFleet")!;
                    Control reputation = commander.FindControl<Control>("CommanderReputation")!;
                    Assert.IsNotType<Expander>(reputation);
                    ItemsControl factions = commander.FindControl<ItemsControl>("CommanderFactionRows")!;
                    UniformGrid factionRow = Assert.IsType<UniformGrid>(factions.ItemsPanelRoot);
                    Assert.Equal(3, factionRow.Columns);
                    Assert.Equal(3, factionRow.Children.Count);
                    Assert.All(factionRow.Children, faction => Assert.True(faction.IsEffectivelyVisible));
                    Assert.Single(factionRow.Children.Select(faction => faction.Bounds.Y).Distinct());
                    Assert.True(factionRow.Children[2].Bounds.X > factionRow.Children[0].Bounds.X);
                    ItemsControl ranks = commander.FindControl<ItemsControl>("CommanderRanks")!;
                    Point reputationPosition = reputation.TranslatePoint(default, commander)!.Value;
                    Point ranksPosition = ranks.TranslatePoint(default, commander)!.Value;
                    Point fleetPosition = fleet.TranslatePoint(default, commander)!.Value;
                    Assert.True(reputationPosition.Y >= ranksPosition.Y + ranks.Bounds.Height);
                    Assert.True(fleetPosition.Y >= reputationPosition.Y + reputation.Bounds.Height);
                    Assert.Equal(reputation.Bounds.Width, fleet.Bounds.Width, precision: 1);
                    Assert.Equal(reputationPosition.X, fleetPosition.X, precision: 1);
                    Assert.True(fleet.Bounds.Width >= scroller.Viewport.Width - 10);

                    if (palette.Key == RavenThemeCatalog.All[0].Key)
                    {
                        scroller.Offset = new Vector(0, Math.Max(0, reputationPosition.Y - 20));
                        HeadlessLayout.Flush(window);
                        scroller.Offset = default;
                        fleet.IsExpanded = false;
                        Assert.False(model.PaneStates.CommanderOwnedFleet.IsExpanded);
                        for (int index = 1; index < tabs.Items.Count; index++)
                        {
                            tabs.SelectedIndex = index;
                            HeadlessLayout.Flush(window);
                            Assert.True(Assert.IsType<TabItem>(tabs.SelectedItem).IsSelected);
                            Control page = Assert.IsType<Control>(
                                Assert.IsType<TabItem>(tabs.SelectedItem).Content,
                                exactMatch: false
                            );
                            ScrollViewer pageScroller = page.FindControl<ScrollViewer>("FrontierPageScroller")!;
                            Assert.True(
                                pageScroller.Extent.Width <= pageScroller.Viewport.Width + 1,
                                $"Tab {index} overflows the {width}px workspace: {pageScroller.Extent.Width} > {pageScroller.Viewport.Width}."
                            );
                            pageScroller.Offset = new Vector(
                                0,
                                Math.Max(0, pageScroller.Extent.Height - pageScroller.Viewport.Height)
                            );
                            HeadlessLayout.Flush(window);
                            Assert.True(pageScroller.Extent.Width <= pageScroller.Viewport.Width + 1);
                            foreach (
                                ScrollViewer table in page.GetVisualDescendants()
                                    .OfType<ScrollViewer>()
                                    .Where(control =>
                                        control.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto
                                        && control.IsEffectivelyVisible
                                    )
                            )
                            {
                                table.Offset = new Vector(Math.Max(0, table.Extent.Width - table.Viewport.Width), 0);
                                HeadlessLayout.Flush(window);
                                Assert.True(table.Offset.X >= 0);
                            }
                        }
                        tabs.SelectedIndex = 0;
                        HeadlessLayout.Flush(window);
                        Assert.False(
                            Assert
                                .Single(view.GetVisualDescendants().OfType<FrontierCommanderTabView>())
                                .FindControl<Expander>("CommanderFleet")!
                                .IsExpanded
                        );
                        Button account = view.FindControl<Button>("CommanderAccountMenu")!;
                        account.Flyout!.ShowAt(account);
                        HeadlessLayout.Flush(window);
                        MenuFlyout flyout = Assert.IsType<MenuFlyout>(account.Flyout);
                        MenuItem unlink = Assert.Single(flyout.Items.OfType<MenuItem>());
                        Assert.Same(model.UnlinkCommand, unlink.Command);
                        Assert.True(unlink.IsEffectivelyVisible);
                        flyout.Hide();
                    }
                }
            }
        }
        finally
        {
            window.Close();
            theme.Select(previous);
            theme.ApplyCurrent();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>Checks that a zero debt balance disappears while positive and negative reported balances remain visible.</summary>
    [AvaloniaTheory]
    [InlineData(0, 125000)]
    [InlineData(125000, 0)]
    [InlineData(0, -1)]
    public async Task DebtOnlyUsesSpaceWhenTheReportedAmountIsNonzero(long initialDebt, long refreshedDebt)
    {
        FrontierAccountSnapshot first = ConsoleSnapshot() with { Debt = initialDebt };
        FrontierAccountSnapshot refreshed = first with
        {
            Debt = refreshedDebt,
            FetchedAt = first.FetchedAt.AddMinutes(1),
        };
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(
                new FrontierAccountState(true, first, first.FetchedAt),
                refreshed
            )
        );
        Assert.False(model.HasDebt);
        Assert.False(model.HasMarketServices);
        Assert.False(model.HasMarketEconomies);
        await model.OpenAsync();
        Assert.True(model.HasMarketServices);
        Assert.True(model.HasMarketEconomies);
        var view = new FrontierCommanderTabView { DataContext = model };
        var window = new Window
        {
            Content = view,
            Width = 1000,
            Height = 800,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            StackPanel debt = view.FindControl<StackPanel>("CommanderDebt")!;
            ResponsiveColumnsPanel finances = view.FindControl<ResponsiveColumnsPanel>("CommanderFinance")!;
            Assert.Equal(initialDebt != 0, debt.IsVisible);
            Assert.Equal(initialDebt == 0 ? 3 : 4, finances.Children.Count(child => child.IsVisible));
            await model.RefreshAsync();
            HeadlessLayout.Flush(window);
            Assert.Equal(refreshedDebt != 0, model.HasDebt);
            Assert.Equal(refreshedDebt != 0, debt.IsVisible);
            Assert.Equal(refreshedDebt == 0 ? 3 : 4, finances.Children.Count(child => child.IsVisible));
            Assert.Equal(model.Debt, debt.GetVisualDescendants().OfType<TextBlock>().Last().Text);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Checks long commander readouts and account controls remain usable across responsive breakpoints.</summary>
    [AvaloniaFact]
    public async Task CommanderConsoleReflowsLongReadoutsWhenTheWindowIsResized()
    {
        FrontierAccountSnapshot snapshot = ConsoleSnapshot() with
        {
            CommanderName = "Fenris of the Perseus Survey Expedition",
            LastSystem = "Swoilz NL-N c23-416",
            LastStation = "Perseus Science and Survey Anchorage",
        };
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(
                new FrontierAccountState(true, snapshot, snapshot.FetchedAt)
            )
        );
        await model.OpenAsync();
        var view = new CommanderProfileView { DataContext = model };
        var window = new Window
        {
            Classes = { "app-window" },
            Content = view,
            Width = 1000,
            Height = 900,
        };
        try
        {
            window.Show();
            foreach (int width in new[] { 1000, 600, 1000 })
            {
                window.Width = width;
                HeadlessLayout.Flush(window);
                FrontierCommanderTabView commander = Assert.Single(
                    view.GetVisualDescendants().OfType<FrontierCommanderTabView>()
                );
                ScrollViewer scroller = commander.FindControl<ScrollViewer>("CommanderScroller")!;
                Assert.True(scroller.Extent.Width <= scroller.Viewport.Width + 1);
                Assert.Equal(width < 820 ? 1 : 0, Grid.GetRow(commander.FindControl<StackPanel>("FlightShip")!));
                Expander fleet = commander.FindControl<Expander>("CommanderFleet")!;
                StackPanel reputation = commander.FindControl<StackPanel>("CommanderReputation")!;
                Assert.Equal(reputation.Bounds.Width, fleet.Bounds.Width, precision: 1);
                Assert.True(
                    fleet.TranslatePoint(default, commander)!.Value.Y
                        >= reputation.TranslatePoint(default, commander)!.Value.Y + reputation.Bounds.Height
                );
                Assert.Equal(
                    width < 860 ? 1 : 0,
                    Grid.GetRow(view.FindControl<StackPanel>("CommanderAccountSelection")!)
                );
                Assert.Equal(model.CurrentLocation, commander.FindControl<TextBlock>("CommanderLocation")!.Text);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(600)]
    [InlineData(1000)]
    public async Task CommanderConsoleConnectionScreenKeepsSelectionAndSignInAvailable(int width)
    {
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(new FrontierAccountState(false, null, null))
        );
        await model.OpenAsync();
        var view = new CommanderProfileView { DataContext = model };
        var window = new Window
        {
            Classes = { "app-window" },
            Content = view,
            Width = width,
            Height = 700,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Button connect = view.FindControl<Button>("ConnectFrontier")!;
            Assert.True(connect.IsEffectivelyVisible);
            Assert.Same(model.ConnectCommand, connect.Command);
            Assert.True(view.FindControl<ComboBox>("UnlinkedCommanderSelector")!.IsEffectivelyVisible);
            ScrollViewer scroller = view.GetVisualDescendants()
                .OfType<ScrollViewer>()
                .First(control => control.IsEffectivelyVisible);
            Assert.True(scroller.Extent.Width <= scroller.Viewport.Width + 1);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Verifies rank progress bars and superpower ordering across all six palettes and live journal updates.</summary>
    [AvaloniaFact]
    public async Task RankProgressAndFactionOrderRemainReadableAcrossAllThemes()
    {
        using var culture = new CommanderProfileViewModelTests.RankProgressCultureScope();
        FrontierAccountSnapshot snapshot = CommanderProfileViewModelTests.RankProgressSnapshot();
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(new(true, snapshot, snapshot.FetchedAt))
        );
        await model.SetCommanderContextAsync("F123", "Fenris", false);
        await model.OpenAsync();
        CommanderProfileViewModelTests.SupplyRankProgress(model);
        Assert.Equal(
            CommanderProfileViewModelTests.CommanderFactionDisplayOrder,
            model.CommanderReputation.Select(row => row.Faction)
        );
        FrontierRankCardViewModel combat = model.Ranks.Single(rank => rank.Category == "Combat");
        Assert.Equal(37.625, combat.ProgressValue);
        Assert.Equal("37.63%", combat.ProgressText);
        Assert.Equal("Highest rank", model.Ranks.Single(rank => rank.Category == "Trade").ProgressText);
        Assert.Equal("0%", model.Ranks.Single(rank => rank.Category == "Exobiology").ProgressText);
        Assert.Equal("Progress unavailable", model.Ranks.Single(rank => rank.Category == "CQC").ProgressText);
        Assert.Equal(37, model.Ranks.Single(rank => rank.Category == "Federation").ProgressValue);
        Assert.Equal(82, model.Ranks.Single(rank => rank.Category == "Empire").ProgressValue);

        var view = new FrontierCommanderTabView { DataContext = model };
        var window = new Window
        {
            Classes = { "app-window" },
            Content = view,
            Width = 1000,
            Height = 1050,
        };
        string themeRoot = Path.Combine(Path.GetTempPath(), $"SrvSurvey-rank-{Guid.NewGuid():N}");
        var theme = new RavenThemeService(
            Application.Current!,
            new ThemePreferenceStore(Path.Combine(themeRoot, "ui.json"))
        );
        string previous = theme.Current.Key;
        try
        {
            window.Show();
            for (int index = 0; index < RavenThemeCatalog.All.Count; index++)
            {
                RavenThemeDefinition palette = RavenThemeCatalog.All[index];
                theme.Select(palette.Key);
                theme.ApplyCurrent();
                window.Width = index % 2 == 0 ? 1000 : 600;
                HeadlessLayout.Flush(window);
                ScrollViewer scroller = view.FindControl<ScrollViewer>("CommanderScroller")!;
                scroller.Offset = new Vector(0, 200);
                HeadlessLayout.Flush(window);
                Assert.True(scroller.Extent.Width <= scroller.Viewport.Width + 1);
                ItemsControl pilotRanks = view.FindControl<ItemsControl>("CommanderRanks")!;
                Assert.Equal(7, pilotRanks.Items.Count);
                Assert.DoesNotContain(
                    pilotRanks.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text is "Rear Admiral" or "Duke"
                );
                ItemsControl superpowers = view.FindControl<ItemsControl>("CommanderFactionRows")!;
                ProgressBar[] navyBars = superpowers
                    .GetVisualDescendants()
                    .OfType<ProgressBar>()
                    .Where(bar => bar.IsEffectivelyVisible)
                    .ToArray();
                Assert.Equal(new double[] { 37, 82 }, navyBars.Select(bar => bar.Value));
                ProgressBar[] bars = view.GetVisualDescendants()
                    .OfType<ProgressBar>()
                    .Where(bar => bar.IsEffectivelyVisible)
                    .ToArray();
                Assert.Equal(8, bars.Length);
                Assert.Equal(new double[] { 37.625, 100, 4.35, 12.5, 0, 0, 37, 82 }, bars.Select(bar => bar.Value));
                Assert.All(
                    bars,
                    bar =>
                    {
                        Assert.Equal(
                            Color.Parse(theme.Current.AccentColor),
                            Assert.IsType<SolidColorBrush>(bar.Foreground, exactMatch: false).Color
                        );
                        Border card = bar.GetVisualAncestors()
                            .OfType<Border>()
                            .First(border =>
                                border.Classes.Contains("commander-rank")
                                || border.Classes.Contains("commander-faction")
                            );
                        TextBlock rankName = Assert.Single(
                            card.GetVisualDescendants().OfType<TextBlock>(),
                            text => text.Classes.Contains("rank-name")
                        );
                        Point namePosition = rankName.TranslatePoint(default, card)!.Value;
                        Point position = bar.TranslatePoint(default, card)!.Value;
                        Assert.True(bar.Bounds.Width >= 50);
                        Assert.True(position.X >= namePosition.X - 1);
                        Assert.True(position.X + bar.Bounds.Width <= namePosition.X + rankName.Bounds.Width + 1);
                        Assert.True(position.Y >= namePosition.Y + rankName.Bounds.Height + 3);
                        Assert.True(position.Y + bar.Bounds.Height <= card.Bounds.Height + 1);
                    }
                );
            }
            model.UpdateJournalState(
                "F123",
                [
                    CommanderProfileViewModelTests.ParseJournalEvent(
                        """{"timestamp":"1970-01-01T00:03:00Z","event":"Progress","Federation":38,"Empire":83}"""
                    ),
                ]
            );
            HeadlessLayout.Flush(window);
            ItemsControl updatedSuperpowers = view.FindControl<ItemsControl>("CommanderFactionRows")!;
            Assert.Equal(
                new double[] { 38, 83 },
                updatedSuperpowers
                    .GetVisualDescendants()
                    .OfType<ProgressBar>()
                    .Where(bar => bar.IsEffectivelyVisible)
                    .Select(bar => bar.Value)
            );
        }
        finally
        {
            window.Close();
            theme.Select(previous);
            theme.ApplyCurrent();
            if (Directory.Exists(themeRoot))
            {
                Directory.Delete(themeRoot, recursive: true);
            }
        }
    }

    /// <summary>Verifies power colors, the corner badge, numeric rank, and merits in the rendered commander card for every power.</summary>
    [AvaloniaFact]
    public async Task PowerplayCardRendersEveryPowerAndModernRankWithoutClipping()
    {
        var view = new FrontierCommanderTabView();
        var window = new Window
        {
            Content = view,
            Width = 900,
            Height = 900,
        };
        try
        {
            window.Show();
            foreach ((string power, string colorHex) in PowerplayPalettes)
            {
                FrontierAccountSnapshot snapshot = CommanderProfileViewModelTests.CreateSnapshot(
                    DateTimeOffset.UnixEpoch
                ) with
                {
                    Ranks = [new("power", "Powerplay", 0, "None")],
                    Powerplay = new(power, 160, 1260198, DateTimeOffset.UnixEpoch),
                };
                using var model = new CommanderProfileViewModel(
                    new CommanderProfileViewModelTests.StubAccountService(
                        new FrontierAccountState(true, snapshot, snapshot.FetchedAt)
                    )
                );
                await model.OpenAsync();
                view.DataContext = model;
                HeadlessLayout.Flush(window);
                using WriteableBitmap? frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Border card = Assert.Single(
                    view.GetVisualDescendants().OfType<Border>(),
                    border => border.Classes.Contains("rank-card")
                );
                TextBlock[] labels = card.GetVisualDescendants().OfType<TextBlock>().ToArray();
                Assert.Contains(labels, label => label.Text == power);
                TextBlock detail = Assert.Single(labels, label => label.Text == "Rank 160");
                TextBlock merits = Assert.Single(labels, label => label.Text == "1,260,198 merits");
                Assert.True(merits.IsVisible);
                Image rankBadge = Assert.Single(
                    card.GetVisualDescendants().OfType<Image>(),
                    image => image.IsVisible && image.Width is > 0 and <= 28
                );
                Assert.NotNull(rankBadge.Source);
                Assert.InRange(rankBadge.Bounds.Width, 27.9, 28.1);
                Assert.InRange(rankBadge.Bounds.Height, 27.9, 28.1);
                Assert.Equal(BitmapInterpolationMode.HighQuality, RenderOptions.GetBitmapInterpolationMode(rankBadge));
                Point badgePosition = rankBadge.TranslatePoint(default, card)!.Value;
                Point rankPosition = detail.TranslatePoint(default, card)!.Value;
                Assert.True(badgePosition.X > card.Bounds.Width / 2);
                Assert.True(badgePosition.Y < rankPosition.Y);
                Assert.InRange(badgePosition.X + rankBadge.Bounds.Width, card.Bounds.Width - 20, card.Bounds.Width);
                Assert.EndsWith("/powerplay/rank-5.png", Assert.Single(model.Ranks).RankBadgeIconPath);
                Assert.True(detail.IsVisible);
                Assert.True(detail.Bounds.Height > 0);
                Assert.True(card.Bounds.Height >= card.DesiredSize.Height - card.Margin.Top - card.Margin.Bottom - 0.1);
                Assert.Contains("Frontier journal", Assert.IsType<string>(ToolTip.GetTip(card)));
                Border emblem = Assert.Single(
                    card.GetVisualDescendants().OfType<Border>(),
                    border => border.IsVisible && border.OpacityMask is ImageBrush
                );
                var color = Color.Parse(colorHex);
                Assert.Equal(color, Assert.IsType<ISolidColorBrush>(emblem.Background, exactMatch: false).Color);
                Assert.True(
                    CountMatchingPixels(frame, color) > 40,
                    $"The {power} emblem was not visible in its power color in the rendered card."
                );
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static int CountMatchingPixels(WriteableBitmap bitmap, Color expected)
    {
        using ILockedFramebuffer locked = bitmap.Lock();
        byte[] buffer = new byte[locked.RowBytes * locked.Size.Height];
        Marshal.Copy(locked.Address, buffer, 0, buffer.Length);
        bool rgba = locked.Format == PixelFormats.Rgba8888;
        int redOffset = rgba ? 0 : 2;
        int blueOffset = rgba ? 2 : 0;
        int matches = 0;
        for (int y = 0; y < locked.Size.Height; y++)
        {
            int rowStart = y * locked.RowBytes;
            for (int x = 0; x < locked.Size.Width; x++)
            {
                int index = rowStart + (x * 4);
                if (
                    Math.Abs(buffer[index + redOffset] - expected.R) < 8
                    && Math.Abs(buffer[index + 1] - expected.G) < 8
                    && Math.Abs(buffer[index + blueOffset] - expected.B) < 8
                )
                {
                    matches++;
                }
            }
        }
        return matches;
    }

    private static FrontierAccountSnapshot ConsoleSnapshot()
    {
        FrontierAccountSnapshot snapshot = CommanderProfileViewModelTests.CreateSnapshot(DateTimeOffset.UtcNow);
        return snapshot with
        {
            CommanderId = 472567,
            Credits = 12_604_928_718,
            Debt = 0,
            CurrentShip = snapshot.CurrentShip! with
            {
                HullValue = 200_000,
                ModulesValue = 50_000,
                Integrity = 0.96,
                ShieldUp = true,
                Modules =
                [
                    new(
                        "FrameShiftDrive",
                        1,
                        "Frame Shift Drive",
                        "4A Frame Shift Drive",
                        160000,
                        false,
                        1,
                        true,
                        1,
                        "Felicity Farseer",
                        "Increased FSD Range",
                        5,
                        ["Mass Manager"],
                        "Int_Hyperdrive_Size4_Class5"
                    ),
                ],
            },
            Market = snapshot.Market! with
            {
                Services = [new("Market", "Available"), new("Refuel", "Available"), new("Repair", "Available")],
                Economies = [new(1, "Industrial", .7), new(2, "Refinery", .3)],
                Imported = ["Basic Medicines", "Food Cartridges"],
                Exported = ["Gold", "Silver"],
                Prohibited = ["Narcotics"],
            },
            Ranks =
            [
                new("combat", "Combat", 7, "Deadly"),
                new("trade", "Trade", 8, "Elite"),
                new("explore", "Exploration", 8, "Elite"),
                new("soldier", "Mercenary", 3, "Soldier"),
                new("exobiologist", "Exobiology", 7, "Geneticist"),
                new("cqc", "CQC", 2, "Amateur"),
                new("federation", "Federation", 8, "Post Commander"),
                new("empire", "Empire", 9, "Earl"),
            ],
            Powerplay = new("Aisling Duval", 160, 1_260_198, snapshot.FetchedAt),
            CommanderReputation =
            [
                new("Federation", 100),
                new("Empire", 78),
                new("Alliance", 42),
                new("Independent", 68),
            ],
        };
    }
}
