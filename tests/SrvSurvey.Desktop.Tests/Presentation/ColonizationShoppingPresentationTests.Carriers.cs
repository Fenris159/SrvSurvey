using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

public sealed partial class ColonizationShoppingPresentationTests
{
    /// <summary>Checks only the requested market identities, independently of display names and roster ordering.</summary>
    private static void SetCarrierChecks(CarrierMultiSelect picker, long marketId)
    {
        ColonizationCarrierSelectionViewModel selection = Assert.IsType<ColonizationCarrierSelectionViewModel>(
            picker.DataContext
        );
        if (marketId == 0)
        {
            selection.SelectAllCommand.Execute(null);
            return;
        }
        selection.ClearCommand.Execute(null);
        selection.Items.Single(item => item.MarketId == marketId).IsSelected = true;
    }

    /// <summary>Pointer and keyboard changes keep the popup open and preserve the three-carrier subset when reopened.</summary>
    [AvaloniaFact]
    public void CarrierCheckboxPickerKeepsThreeOfSevenCheckedAcrossClicksKeyboardAndReopening()
    {
        var selection = new ColonizationCarrierSelectionViewModel();
        selection.UpdateCarriers(
            Enumerable
                .Range(1, 7)
                .Select(index => new ColonizationFleetCarrier
                {
                    MarketId = 3_700_000_000L + index,
                    Name = $"ABC-00{index}",
                    DisplayName = $"Carrier {index}",
                })
                .ToArray()
        );
        var picker = new CarrierMultiSelect { DataContext = selection, Width = 300 };
        var window = new Window
        {
            Width = 620,
            Height = 500,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Children =
                {
                    picker,
                    new TextBox { Margin = new Thickness(0, 20, 0, 0), PlaceholderText = "Another field" },
                },
            },
        };
        try
        {
            window.Show();
            Button button = picker.FindControl<Button>("CarrierPickerButton")!;
            ClickCarrierControl(button);
            Flyout flyout = Assert.IsType<Flyout>(button.Flyout);
            Assert.True(flyout.IsOpen);
            Control content = Assert.IsType<Control>(flyout.Content, exactMatch: false);
            CheckBox[] boxes = content.GetVisualDescendants().OfType<CheckBox>().ToArray();
            Assert.Equal(7, boxes.Length);
            foreach (
                CheckBox box in boxes.Where(box =>
                    Assert.IsType<ColonizationCarrierSelectionItem>(box.DataContext).MarketId
                        is 3_700_000_002
                            or 3_700_000_004
                            or 3_700_000_005
                            or 3_700_000_006
                )
            )
            {
                ClickCarrierControl(box);
                Assert.False(box.IsChecked);
                Assert.True(flyout.IsOpen);
            }
            CheckBox first = boxes.Single(box =>
                Assert.IsType<ColonizationCarrierSelectionItem>(box.DataContext).MarketId == 3_700_000_001
            );
            first.Focus();
            TopLevel popup = TopLevel.GetTopLevel(first)!;
            popup.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            popup.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Assert.Equal(2, selection.SelectedCount);
            Assert.True(flyout.IsOpen);
            popup.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            popup.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Assert.Equal(new long[] { 3_700_000_001, 3_700_000_003, 3_700_000_007 }, selection.CaptureSelectedIds());
            Assert.Equal("3 carriers selected", picker.FindControl<TextBlock>("CarrierSelectionNote")!.Text);
            Assert.Contains(
                content.GetVisualDescendants().OfType<TextBlock>(),
                label => label.Text == "3 carriers selected"
            );
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(popup);
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(flyout.IsOpen);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ClickCarrierControl(button);
            Assert.True(flyout.IsOpen);
            Assert.Equal(3, content.GetVisualDescendants().OfType<CheckBox>().Count(box => box.IsChecked == true));
            flyout.Hide();
        }
        finally
        {
            window.Close();
        }
    }

    private static void ClickCarrierControl(Control control)
    {
        TopLevel top = TopLevel.GetTopLevel(control)!;
        SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(top);
        Point point = control
            .TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!
            .Value;
        top.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        top.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
    }

    [AvaloniaTheory]
    [InlineData(820)]
    [InlineData(1180)]
    public async Task CarrierCreationFormOffersOptInAllOrOneCarrierAndReviewsTheChosenCount(int width)
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                SystemArchitect = "Example Cmdr",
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
            }
        );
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
                    DateTimeOffset.Parse("2026-11-05T12:00:00Z", CultureInfo.InvariantCulture),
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
        var view = new ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 900,
        };
        try
        {
            window.Show();
            CheckBox include = view.FindControl<CheckBox>("LinkBuildCarriersCheckBox")!;
            CarrierMultiSelect selector = view.FindControl<CarrierMultiSelect>("BuildCarrierSelector")!;
            Assert.False(include.IsChecked);
            Assert.True(include.IsEffectivelyEnabled);
            Assert.False(selector.IsEffectivelyEnabled);
            Assert.Equal(new long[] { 0, 43, 42 }, editor.CarrierOptions.Select(choice => choice.MarketId));
            include.IsChecked = true;
            Assert.True(selector.IsEffectivelyEnabled);
            Assert.Equal("Link 2 carriers after this build is created.", editor.CarrierLinkHint);
            SetCarrierChecks(selector, 43);
            await editor.ReviewAsync();
            Assert.True(editor.IsConfirmationPending);
            Assert.Contains("Link 1 carrier after creation.", editor.ConfirmationSummary);
            SetCarrierChecks(selector, 0);
            Assert.False(editor.IsConfirmationPending);
            await editor.ReviewAsync();
            Assert.Contains("Link 2 carriers after creation.", editor.ConfirmationSummary);
            view.FindControl<StackPanel>("BuildCarrierLinkOptions")!.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            WrapPanel row = Assert.IsType<WrapPanel>(selector.Parent);
            Assert.True(include.Bounds.Right <= row.Bounds.Width + 1);
            Assert.True(selector.Bounds.Right <= row.Bounds.Width + 1);
            SetCarrierChecks(selector, 43);
            await editor.ReviewAsync();
            editor.UpdateCarrierOptions([
                new()
                {
                    MarketId = 42,
                    Name = "N4W-T0Z",
                    DisplayName = "DIRE ECLIPSE",
                },
            ]);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal(43, editor.SelectedCreationCarrierMarketId);
            Assert.False(editor.IsConfirmationPending);
            await editor.ReviewAsync();
            Assert.False(editor.IsConfirmationPending);
            Assert.Contains("Choose an available carrier", editor.StatusMessage);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Keeps sortable headings aligned with their values as the window resizes.</summary>
    [AvaloniaTheory]
    [InlineData(820)]
    [InlineData(1180)]
    [InlineData(1440)]
    public async Task ProjectHeadersAlignWithTheirColumns(int width)
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                ActiveProjects =
                [
                    new()
                    {
                        BuildId = "one",
                        BuildName = "Chomsky Enterprise",
                        BuildType = "ares",
                        SystemName = "Synuefai CX-V c18-6",
                        SystemAddress = 1732784263842,
                        MaximumRequired = 9_922,
                        RemainingRequired = 8_726,
                        Commodities = new() { ["steel"] = 8_726 },
                    },
                ],
                LinkedCarriers =
                [
                    new()
                    {
                        MarketId = 42,
                        Name = "N4W-T0Z",
                        Cargo = new() { ["steel"] = 465 },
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
        var view = new Views.ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 800,
        };
        try
        {
            window.Show();
            StackPanel table = view.FindControl<StackPanel>("ProjectTable")!;
            table.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Grid headers = view.FindControl<Grid>("ProjectTableHeaders")!;
            Grid row = Assert.Single(
                table.GetVisualDescendants().OfType<Grid>(),
                grid => grid.Classes.Contains("colonization-project-columns")
            );
            Assert.Equal(headers.Bounds.Width, row.Bounds.Width, precision: 1);
            Assert.Equal(7, headers.Children.Count);
            foreach (Control header in headers.Children)
            {
                int column = Grid.GetColumn(header);
                Control cell = Assert.Single(row.Children, child => Grid.GetColumn(child) == column);
                TextBlock label = header as TextBlock ?? header.GetVisualDescendants().OfType<TextBlock>().First();
                double headerX = label.TranslatePoint(default, table)!.Value.X;
                double cellX = cell.TranslatePoint(default, table)!.Value.X;
                if (column is 0 or 6)
                {
                    Assert.InRange(Math.Abs(headerX + header.Bounds.Width / 2 - cellX - cell.Bounds.Width / 2), 0, 1);
                }
                else
                {
                    TextBlock value = cell as TextBlock ?? cell.GetVisualDescendants().OfType<TextBlock>().First();
                    Assert.Equal(headerX, value.TranslatePoint(default, table)!.Value.X, precision: 1);
                }
                Assert.True(header.Bounds.Width >= header.DesiredSize.Width, "Column headings must remain readable.");
                Assert.True(cellX + cell.Bounds.Width <= table.Bounds.Width + 1, "Columns must fit inside the table.");
            }
            Assert.Equal("5.33%", Assert.Single(main.Colonization.Projects).CarrierCoverageText);
            using var preview = new RenderTargetBitmap(
                new PixelSize((int)Math.Ceiling(table.Bounds.Width), (int)Math.Ceiling(table.Bounds.Height)),
                new Vector(96, 96)
            );
            preview.Render(table);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Updates the rendered Loaded percentage from the latest remaining needs and the selected carrier.</summary>
    [AvaloniaTheory]
    [InlineData(0, "45.00%", "90.00%")]
    [InlineData(42, "5.00%", "10.00%")]
    [InlineData(43, "40.00%", "80.00%")]
    public async Task LoadedUsesSelectedCarrierAndRefreshesWhenRemainingNeedsChange(
        long selectedMarketId,
        string before,
        string after
    )
    {
        var project = new ColonizationProject
        {
            BuildId = "one",
            BuildName = "Port",
            MaximumRequired = 1_000,
            RemainingRequired = 1_000,
            Commodities = new() { ["steel"] = 1_000 },
        };
        var handler = new RavenHandler
        {
            ActiveProjects = [project],
            LinkedCarriers =
            [
                new()
                {
                    MarketId = 42,
                    Name = "AAA-111",
                    Cargo = new() { ["steel"] = 50 },
                },
                new()
                {
                    MarketId = 43,
                    Name = "BBB-222",
                    Cargo = new() { ["steel"] = 400 },
                },
            ],
        };
        using var http = new HttpClient(handler);
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        var view = new Views.ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 800,
        };
        try
        {
            window.Show();
            CarrierMultiSelect selector = view.FindControl<CarrierMultiSelect>("PlanningCarrierSelector")!;
            SetCarrierChecks(selector, selectedMarketId);
            Assert.Equal(before, Assert.Single(main.Colonization.Projects).CarrierCoverageText);
            handler.ActiveProjects =
            [
                project with
                {
                    RemainingRequired = 500,
                    Commodities = new() { ["steel"] = 500 },
                },
            ];
            await main.Colonization.RefreshAsync();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal(selectedMarketId, main.Colonization.SelectedPlanningCarrier.MarketId);
            Assert.Equal(
                selectedMarketId,
                Assert.IsType<ColonizationCarrierSelectionViewModel>(selector.DataContext).LegacyMarketId
            );
            Assert.Equal(500, Assert.Single(main.Colonization.Projects).Project.RemainingRequired);
            Assert.Equal(after, Assert.Single(main.Colonization.Projects).CarrierCoverageText);
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == after);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Restores Use Carrier with the selector attached before workspace loading and keeps it across refreshes.</summary>
    [AvaloniaFact]
    public async Task PlanningCarrierSelectionSurvivesStartupWithSelectorAttached()
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                LinkedCarriers =
                [
                    new()
                    {
                        MarketId = 43,
                        Name = "BBB-222",
                        Cargo = new() { ["steel"] = 25 },
                    },
                ],
            }
        );
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        var store = new ColonizationSettingsStore(main.AppDataPaths.UiSettingsPath);
        store.SavePlanningCarrier("Example Cmdr", 43);
        main.Colonization.IsEnabled = true;
        var view = new Views.ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1180,
            Height = 800,
        };
        try
        {
            window.Show();
            main.Colonization.SetCommanderProfile("F123", true, "test-key");
            await main.Colonization.SetCommanderAsync("Example Cmdr");
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            CarrierMultiSelect selector = view.FindControl<CarrierMultiSelect>("PlanningCarrierSelector")!;
            Assert.Equal(43, main.Colonization.SelectedPlanningCarrier.MarketId);
            Assert.Equal(43, Assert.IsType<ColonizationCarrierSelectionViewModel>(selector.DataContext).LegacyMarketId);
            Assert.Equal(43, store.LoadPlanningCarrier("Example Cmdr"));
            await main.Colonization.RefreshAsync();
            Assert.Equal(43, main.Colonization.SelectedPlanningCarrier.MarketId);
            Assert.Equal(43, store.LoadPlanningCarrier("Example Cmdr"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PlanningCarrierSelectorUpdatesLoadedColumnAndManifestDefault()
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                LinkedCarriers =
                [
                    new()
                    {
                        MarketId = 43,
                        Name = "BBB-222",
                        DisplayName = "Team Carrier",
                        Owner = "Teammate",
                        Cargo = new() { ["steel"] = 25 },
                    },
                ],
            }
        );
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        main.Colonization.SetCommanderProfile("F123", true, "test-key");
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        var view = new Views.ColonizationView { DataContext = main };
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
            CarrierMultiSelect selector = view.FindControl<CarrierMultiSelect>("PlanningCarrierSelector")!;
            Assert.Equal(
                "All carriers",
                Assert.IsType<ColonizationCarrierSelectionViewModel>(selector.DataContext).Summary
            );
            Assert.Single(Assert.IsType<ColonizationCarrierSelectionViewModel>(selector.DataContext).Items);
            SetCarrierChecks(selector, 43);
            Assert.Equal(43, main.Colonization.SelectedPlanningCarrier.MarketId);
            Assert.Equal("22.73%", main.Colonization.Projects[0].CarrierCoverageText);
            Button heading = view.FindControl<Button>("ProjectSortLoaded")!;
            Assert.Contains(heading.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "LOADED");
            Assert.Equal(2, Grid.GetColumn(heading));
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "22.73%");
            using ColonizationCarrierManifestViewModel editor = main.Colonization.CreateCarrierManifest();
            await editor.InitializeAsync();
            Assert.Equal(43, editor.SelectedCarrier!.MarketId);
            selector.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Building and Loading expose the same carrier actions, with checked-row guards and usable wrapping.</summary>
    [AvaloniaTheory]
    [InlineData(820, "Building")]
    [InlineData(1180, "Building")]
    [InlineData(820, "Loading")]
    [InlineData(1180, "Loading")]
    public async Task ProjectCarrierActionsFollowCarrierAndShowSelectionAndWrapWithinTheCard(int width, string status)
    {
        using var http = new HttpClient(
            new RavenHandler
            {
                ActiveProjects =
                [
                    .. ColonizationShoppingViewModelTests.Projects(),
                    new()
                    {
                        BuildId = "loading-project",
                        BuildName = "Carrier loading",
                        BuildType = ColonizationProject.FleetCarrierLoadingBuildType,
                        SystemName = "Sol",
                        MaximumRequired = 10_080,
                        RemainingRequired = 10_080,
                        Commodities = new() { ["steel"] = 10_080 },
                    },
                ],
                LinkedCarriers =
                [
                    new()
                    {
                        MarketId = 42,
                        Name = "N4W-T0Z",
                        DisplayName = "DIRE ECLIPSE",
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
            Width = width,
            Height = 900,
        };
        try
        {
            window.Show();
            main.Colonization.SelectedPlanningCarrierMarketId = 0;
            Button link = view.FindControl<Button>("LinkCarrierToSelectedProjectsButton")!;
            Button unlink = view.FindControl<Button>("UnlinkCarrierFromSelectedProjectsButton")!;
            Assert.False(link.IsVisible);
            Assert.False(unlink.IsVisible);
            main.Colonization.ProjectBuildFilter = Assert.Single(
                main.Colonization.ProjectBuildOptions,
                option => option.Label == status
            );
            Assert.True(link.IsVisible);
            Assert.True(unlink.IsVisible);
            Assert.True(link.IsEffectivelyEnabled);
            Assert.True(unlink.IsEffectivelyEnabled);
            CarrierMultiSelect carriers = view.FindControl<CarrierMultiSelect>("PlanningCarrierSelector")!;
            SetCarrierChecks(carriers, 42);
            Assert.True(link.IsEffectivelyEnabled);
            Assert.True(unlink.IsEffectivelyEnabled);
            link.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            WrapPanel panel = Assert.IsType<WrapPanel>(link.Parent);
            Assert.True(link.Bounds.Top >= carriers.Bounds.Top - 1);
            Assert.True(unlink.Bounds.Center.Y >= link.Bounds.Center.Y - 1);
            Assert.True(link.Bounds.Right <= panel.Bounds.Width + 1);
            Assert.True(unlink.Bounds.Right <= panel.Bounds.Width + 1);
            Assert.True(link.Bounds.Width >= link.DesiredSize.Width - link.Margin.Left - link.Margin.Right);
            Assert.True(unlink.Bounds.Width >= unlink.DesiredSize.Width - unlink.Margin.Left - unlink.Margin.Right);

            main.Colonization.UncheckProjectSelection();
            Assert.False(link.IsEffectivelyEnabled);
            Assert.False(unlink.IsEffectivelyEnabled);
            main.Colonization.VisibleProjects[0].IsShown = true;
            Assert.True(link.IsEffectivelyEnabled);
            main.Colonization.ProjectBuildFilter = main.Colonization.ProjectBuildOptions.Single(option =>
                option.Value == ColonizationProjectBuildFilter.Planning
            );
            Assert.False(link.IsVisible);
            Assert.False(unlink.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
