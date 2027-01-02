using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Mining;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class MiningLayoutPresentationTests
{
    [AvaloniaFact]
    public void SessionSettingsOfferAutomationAndShortcutsWithoutEddnReception()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        model.MiningWorkspace.SelectedTab = 7;
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            string[] labels = view.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(block => block.Text ?? "")
                .ToArray();
            Assert.DoesNotContain(
                labels,
                label =>
                    label.Contains("EDDN", StringComparison.OrdinalIgnoreCase)
                    && (
                        label.Contains("receiv", StringComparison.OrdinalIgnoreCase)
                        || label.Contains("reception", StringComparison.OrdinalIgnoreCase)
                    )
            );
            Assert.DoesNotContain("Community data", labels);
            Assert.Contains("Session behavior", labels);
            Assert.Contains("Session shortcuts", labels);
            Assert.Contains("Save mining settings", labels);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1180, true)]
    [InlineData(660, false)]
    public void SessionTablesUseAvailableWidthAndSupportingToolsReflow(int width, bool paired)
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(model);
        Assert.True(model.MiningWorkspace.Restore(MiningStore.Export(SampleData())), model.MiningWorkspace.Status);
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, width);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            ScrollViewer scroller = view.FindControl<ScrollViewer>("MaterialsHorizontalScroller")!;
            Grid table = Assert.IsType<Grid>(scroller.Content);
            Assert.Equal(Math.Max(640, scroller.Viewport.Width), table.Bounds.Width, 1);
            Grid header = view.FindControl<Grid>("MaterialsHeader")!;
            Assert.InRange(header.ColumnDefinitions[0].ActualWidth, 140, 400);
            Assert.InRange(header.ColumnDefinitions[2].ActualWidth, 90, 250);
            Assert.Equal(paired, scroller.Extent.Width <= scroller.Viewport.Width);
            AssertPairedOrStacked(
                view.FindControl<Border>("SessionCargo")!,
                view.FindControl<Border>("SessionAdjustments")!,
                paired
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SessionReadoutsFollowPauseResumeAndEndControls()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(model);
        Assert.True(model.MiningWorkspace.Restore(MiningStore.Export(SampleData())), model.MiningWorkspace.Status);
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Assert.Equal("Paused", view.FindControl<TextBlock>("SessionStateLabel")!.Text);
            Assert.Equal("01:00:00", view.FindControl<TextBlock>("SessionElapsed")!.Text);
            Assert.Equal("30 t", view.FindControl<TextBlock>("SessionRefinedTons")!.Text);
            Assert.Equal("1", view.FindControl<TextBlock>("SessionAsteroids")!.Text);
            Assert.Contains("matching rocks", view.FindControl<TextBlock>("ProspectingStatisticsGuide")!.Text);
            string[] labels = view.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(block => block.Text ?? "")
                .ToArray();
            Assert.Contains("Prospected asteroids", labels);
            Assert.Contains("Core finds", labels);
            Assert.Contains("Tons / active hour", labels);
            model.MiningWorkspace.AddAsteroidCommand.Execute(null);
            HeadlessLayout.Flush(window);
            Assert.Equal("2", view.FindControl<TextBlock>("SessionAsteroids")!.Text);
            model.MiningWorkspace.PauseCommand.Execute(null);
            HeadlessLayout.Flush(window);
            Assert.Equal("Active", view.FindControl<TextBlock>("SessionStateLabel")!.Text);
            model.MiningWorkspace.Settings.AutoSwitchTabs = false;
            model.MiningWorkspace.StopCommand.Execute(null);
            HeadlessLayout.Flush(window);
            Assert.Equal("No active session", view.FindControl<TextBlock>("SessionStateLabel")!.Text);
            Assert.Equal("00:00:00", view.FindControl<TextBlock>("SessionElapsed")!.Text);
            Assert.Equal("0 t", view.FindControl<TextBlock>("SessionRefinedTons")!.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CargoAndEngineeringTablesShowCapitalizedNamesAndKeepRawIdentifiers()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(model);
        Assert.True(model.MiningWorkspace.Restore(MiningStore.Export(SampleData())), model.MiningWorkspace.Status);
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            ListBox cargo = view.FindControl<ListBox>("CargoRows")!;
            Assert.Collection(
                cargo
                    .GetVisualDescendants()
                    .OfType<Grid>()
                    .Where(grid => grid.Classes.Contains("table-row"))
                    .Select(grid => Assert.IsType<TextBlock>(grid.Children[0]).Text)
                    .Order(),
                name => Assert.Equal("Limpets", name),
                name => Assert.Equal("Platinum", name)
            );
            Assert.Collection(
                model.MiningWorkspace.Cargo.Select(item => item.Name).Order(),
                name => Assert.Equal("drones", name),
                name => Assert.Equal("platinum", name)
            );
            ListBox materials = view.FindControl<ListBox>("EngineeringMaterialRows")!;
            Assert.Contains(materials.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Iron");
            Assert.Equal("iron", Assert.Single(model.MiningWorkspace.EngineeringMaterials).Name);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CargoSortUsesVisibleNamesAndRetainsNumericQuantitySorting()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(
            model,
            [
                new CargoItem("platinum", "Platinum", 2, 0),
                new CargoItem("drones", "Limpets", 12, 0),
                new CargoItem("gold", "Gold", 20, 0),
            ]
        );
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Grid header = view.FindControl<Grid>("CargoHeader")!;
            Button name = header.Children.OfType<Button>().Single(button => Equals(button.CommandParameter, "Name"));
            Button count = header.Children.OfType<Button>().Single(button => Equals(button.CommandParameter, "Count"));
            foreach (
                (Button button, string[] expected) in new[]
                {
                    (name, new[] { "Gold", "Limpets", "Platinum" }),
                    (name, new[] { "Platinum", "Limpets", "Gold" }),
                    (count, new[] { "Platinum", "Limpets", "Gold" }),
                    (count, new[] { "Gold", "Limpets", "Platinum" }),
                }
            )
            {
                button.Command!.Execute(button.CommandParameter);
                HeadlessLayout.Flush(window);
                Assert.Equal(
                    expected,
                    view.FindControl<ListBox>("CargoRows")!
                        .GetVisualDescendants()
                        .OfType<Grid>()
                        .Where(grid => grid.Classes.Contains("table-row"))
                        .Select(grid => Assert.IsType<TextBlock>(grid.Children[0]).Text)
                );
            }
            Assert.Equal(
                (string[])["drones", "gold", "platinum"],
                model.MiningWorkspace.Cargo.Select(item => item.Name).Order()
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("Gold", "Silver")]
    [InlineData("Oro", "Plata")]
    public void CargoSortsByTranslatedNamesAndPreservesJournalItems(string goldLabel, string silverLabel)
    {
        string previousLanguage = LocalizationCatalog.CurrentLanguage;
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        var gold = new CargoItem("gold", goldLabel, 20, 0);
        var silver = new CargoItem("silver", silverLabel, 10, 0);
        LoadCommander(model, [gold, silver]);
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            LocalizationCatalog.Initialize("fr");
            window.Show();
            HeadlessLayout.Flush(window);
            Button name = view.FindControl<Grid>("CargoHeader")!
                .Children.OfType<Button>()
                .Single(button => Equals(button.CommandParameter, "Name"));
            name.Command!.Execute(name.CommandParameter);
            HeadlessLayout.Flush(window);
            Assert.Equal("fr", LocalizationCatalog.CurrentLanguage);
            Assert.Equal("Or", LocalizationCatalog.Translate("Gold"));
            Assert.Equal(
                (string[])["Argent", "Or"],
                view.FindControl<ListBox>("CargoRows")!
                    .GetVisualDescendants()
                    .OfType<Grid>()
                    .Where(grid => grid.Classes.Contains("table-row"))
                    .Select(grid => Assert.IsType<TextBlock>(grid.Children[0]).Text)
            );
            Assert.Equal((CargoItem[])[silver, gold], model.MiningWorkspace.Cargo);
        }
        finally
        {
            window.Close();
            LocalizationCatalog.Initialize(previousLanguage);
        }
    }

    [AvaloniaFact]
    public void MaterialTablesSortByTheTranslatedNamesTheyShow()
    {
        string previousLanguage = LocalizationCatalog.CurrentLanguage;
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(model);
        MiningCommanderData data = SampleData();
        MiningSession session = data.Current! with
        {
            Prospects =
            [
                new MiningProspect(
                    data.Current.Started,
                    [new MiningMaterial("Gold", 42), new MiningMaterial("Silver", 11)],
                    "",
                    "High"
                ),
            ],
            Collections =
            [
                new MiningCollectionEntry(data.Current.Started, "sulphur", 3, true),
                new MiningCollectionEntry(data.Current.Started, "tin", 3, true),
                new MiningCollectionEntry(data.Current.Started, "iron", 3, true),
            ],
        };
        data.Current = session;
        Assert.True(model.MiningWorkspace.Restore(MiningStore.Export(data)), model.MiningWorkspace.Status);
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            LocalizationCatalog.Initialize("fr");
            window.Show();
            model.MiningWorkspace.MaterialsSortCommand.Execute("Name");
            model.MiningWorkspace.EngineeringSortCommand.Execute("Name");
            HeadlessLayout.Flush(window);

            Assert.Equal(["Argent", "Or"], FirstColumn(view, "MaterialsRows"));
            Assert.Equal(["Silver", "Gold"], model.MiningWorkspace.Materials.Select(material => material.Name));
            Assert.Equal(
                ["tin", "iron", "sulphur"],
                model.MiningWorkspace.EngineeringMaterials.Select(material => material.Name)
            );
        }
        finally
        {
            window.Close();
            LocalizationCatalog.Initialize(previousLanguage);
        }
    }

    private static string[] FirstColumn(MiningView view, string rows) =>
        view.FindControl<ListBox>(rows)!
            .GetVisualDescendants()
            .OfType<Grid>()
            .Where(grid => grid.Classes.Contains("table-row"))
            .Select(grid =>
                grid.Children[0]
                    .GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Single(text => text.Classes.Contains("row-name"))
                    .Text
                ?? string.Empty
            )
            .ToArray();

    [AvaloniaFact]
    public void ReportsKeepTheSelectedSessionsNotesAndScreenshotsTogether()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(model);
        Assert.True(model.MiningWorkspace.Restore(MiningStore.Export(SampleData())), model.MiningWorkspace.Status);
        model.MiningWorkspace.SelectedTab = 1;
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            TextBox notes = view.FindControl<TextBox>("ReportNotesEditor")!;
            Assert.False(notes.IsEffectivelyEnabled);
            Assert.False(notes.IsEffectivelyVisible);
            ListBox history = view.FindControl<ListBox>("HistoryRows")!;
            history.SelectedIndex = 0;
            HeadlessLayout.Flush(window);
            Assert.True(notes.IsEffectivelyEnabled);
            Assert.True(notes.IsEffectivelyVisible);
            Assert.Equal("Platinum run near the High RES.", notes.Text);
            Assert.Equal(1, view.FindControl<ItemsControl>("ReportScreenshotRows")!.ItemCount);
            AssertPairedOrStacked(
                view.FindControl<StackPanel>("ReportNotes")!,
                view.FindControl<StackPanel>("ReportAttachments")!,
                true
            );
            notes.Text = "Return with more limpets.";
            Button save = Assert.Single(
                view.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Save notes")
            );
            save.Command!.Execute(save.CommandParameter);
            Assert.Equal("Return with more limpets.", Assert.Single(model.MiningWorkspace.History).Notes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ReportsSortByTheShownRingAndKeepImportedTimesAndTonsExact()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(model);
        MiningCommanderData data = SampleData();
        DateTimeOffset start = data.History[0].Started;
        data.History.Clear();
        data.History.AddRange([
            new MiningSession
            {
                Started = start,
                Ended = start.AddHours(25),
                System = "Alpha",
                Ring = "Alpha 9 A Ring",
                Imported = new MiningImportedReport(12.5, 0, 0, 0, []),
            },
            new MiningSession
            {
                Started = start.AddDays(-2),
                Ended = start.AddDays(-2).AddHours(1),
                System = "Beta",
                Ring = "Beta 1 A Ring",
            },
        ]);
        Assert.True(model.MiningWorkspace.Restore(MiningStore.Export(data)), model.MiningWorkspace.Status);
        model.MiningWorkspace.SelectedTab = 1;
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            SortHeader ring = view.FindControl<Grid>("HistoryHeader")!
                .Children.OfType<SortHeader>()
                .Single(heading => heading.Text == "Ring");
            ring.Command?.Execute(ring.CommandParameter);
            HeadlessLayout.Flush(window);

            string?[] shown = view.FindControl<ListBox>("HistoryRows")!
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(text => text.Text)
                .ToArray();
            Assert.Equal(
                ["1 A Ring", "9 A Ring"],
                shown.Where(text => text?.EndsWith(" Ring", StringComparison.Ordinal) == true)
            );
            Assert.Contains("25:00", shown);
            Assert.Contains(12.5.ToString("0.0", CultureInfo.CurrentCulture) + " t", shown);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void LongReportLibrariesKeepTheirHeadersAlignedAndDetailsReachable()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        LoadCommander(model);
        MiningCommanderData data = SampleData();
        MiningSession session = data.History[0];
        data.History.Clear();
        data.History.AddRange(
            Enumerable
                .Range(1, 20)
                .Select(index =>
                    session with
                    {
                        Id = Guid.Parse($"00000000-0000-0000-0000-{index:D12}"),
                        Started = session.Started.AddDays(-index),
                        Ended = session.Ended!.Value.AddDays(-index),
                        Notes = index == 20 ? "Last session notes." : "Earlier session notes.",
                    }
                )
                .ToList()
        );
        Assert.True(model.MiningWorkspace.Restore(MiningStore.Export(data)), model.MiningWorkspace.Status);
        model.MiningWorkspace.SelectedTab = 1;
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            ListBox history = view.FindControl<ListBox>("HistoryRows")!;
            Assert.Equal(20, history.ItemCount);
            Assert.InRange(history.Bounds.Height, 200, 280);
            Grid header = view.FindControl<Grid>("HistoryHeader")!;
            Grid row = history.GetVisualDescendants().OfType<Grid>().First(grid => grid.Classes.Contains("table-row"));
            Assert.Equal(header.Bounds.Width, row.Bounds.Width, 1);
            history.SelectedIndex = 0;
            HeadlessLayout.Flush(window);
            Assert.Equal("Earlier session notes.", view.FindControl<TextBox>("ReportNotesEditor")!.Text);
            history.SelectedIndex = 19;
            history.ScrollIntoView(history.SelectedItem!);
            HeadlessLayout.Flush(window);
            Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000020"), model.MiningWorkspace.SelectedSession!.Id);
            Assert.Equal("Last session notes.", view.FindControl<TextBox>("ReportNotesEditor")!.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1180, true)]
    [InlineData(660, false)]
    public void SettingsReflowWithoutLosingThresholdOrAudioEditors(int width, bool paired)
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        model.MiningWorkspace.SelectedTab = 7;
        model.MiningWorkspace.Settings.Thresholds["platinum"] = 30;
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, width);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            AssertPairedOrStacked(
                view.FindControl<Border>("MiningAutomationSettings")!,
                view.FindControl<Border>("MiningSessionShortcuts")!,
                paired
            );
            view.FindControl<TabControl>("MiningSettingsTabs")!.SelectedIndex = 1;
            HeadlessLayout.Flush(window);
            AssertPairedOrStacked(
                view.FindControl<Border>("AnnouncementThresholds")!,
                view.FindControl<Border>("AnnouncementEvents")!,
                paired
            );
            Assert.Equal(1, view.FindControl<ListBox>("ThresholdRows")!.ItemCount);
            Assert.Equal(3, view.FindControl<ComboBox>("ChimeSelector")!.ItemCount);
            NumericUpDown slots = view.FindControl<NumericUpDown>("PersistentProspectSlotsInput")!;
            slots.Value = 5;
            Assert.Equal(5, model.MiningWorkspace.Settings.PersistentProspectSlots);
            CheckBox hide = view.FindControl<CheckBox>("HideBelowThresholdInput")!;
            hide.IsChecked = true;
            Assert.True(model.MiningWorkspace.HideProspectsBelowThreshold);
            Assert.InRange(view.FindControl<ComboBox>("LocalVoiceSelector")!.Bounds.Width, 250, width);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ResDescriptionWrapsWithoutWideningTheReferencePageAcrossAllThemes()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        model.MiningWorkspace.SelectedTab = 6;
        var view = new MiningView { DataContext = model };
        Window window = CreateWindow(view, 1180);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Expander res = view.FindControl<Expander>("ResourceExtractionSites")!;
            ScrollViewer page = Assert.Single(res.GetVisualAncestors().OfType<ScrollViewer>());
            res.IsExpanded = true;
            res.BringIntoView();
            for (int index = 0; index < RavenThemeCatalog.All.Count; index++)
            {
                RavenThemeDefinition theme = RavenThemeCatalog.All[index];
                int width = index % 2 == 0 ? 1180 : 660;
                int lines = index % 2 == 0 ? 2 : 5;
                ApplyThemeResources(window, theme.Key);
                window.Width = width;
                HeadlessLayout.Flush(window);
                TextBlock description = view.FindControl<TextBlock>("ResourceExtractionDescription")!;
                Assert.Equal(lines, description.TextLayout.TextLines.Count);
                Assert.InRange(page.Extent.Width, 0, page.Viewport.Width + 1);
                Assert.EndsWith("do not themselves prove an overlap.", description.Text);
                TextBlock yield = view.FindControl<TextBlock>("ResYieldGuidance")!;
                TextBlock location = view.FindControl<TextBlock>("ResLocationGuidance")!;
                Assert.Contains("within 20 km", yield.Text);
                Assert.Contains("Confirm your distance in game.", location.Text);
                AssertPairedOrStacked((Control)yield.Parent!, (Control)location.Parent!, width > 1000);
                Assert.Equal(
                    Color.Parse(theme.MutedTextColor),
                    Assert.IsType<ISolidColorBrush>(yield.Foreground, exactMatch: false).Color
                );
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static Window CreateWindow(MiningView view, int width, string themeKey = "monochrome-dark")
    {
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 1100,
        };
        ApplyThemeResources(window, themeKey);
        return window;
    }

    private static void ApplyThemeResources(Window window, string themeKey)
    {
        RavenThemeDefinition theme = RavenThemeCatalog.Get(themeKey);
        window.RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        foreach (
            KeyValuePair<string, string> entry in new Dictionary<string, string>
            {
                ["RavenWindowBrush"] = theme.WindowColor,
                ["RavenSurfaceBrush"] = theme.SurfaceColor,
                ["RavenRaisedSurfaceBrush"] = theme.RaisedSurfaceColor,
                ["RavenTextBrush"] = theme.TextColor,
                ["RavenMutedTextBrush"] = theme.MutedTextColor,
                ["RavenAccentBrush"] = theme.AccentColor,
                ["RavenBorderBrush"] = theme.BorderColor,
                ["RavenControlAccentBrush"] = theme.ControlAccentColor,
                ["RavenSecondaryFillBrush"] = theme.SecondaryFillColor,
                ["RavenAccentForegroundBrush"] = theme.AccentForegroundColor,
            }
        )
        {
            window.Resources[entry.Key] = new SolidColorBrush(Color.Parse(entry.Value));
        }
    }

    private static void AssertPairedOrStacked(Control first, Control second, bool paired)
    {
        Point position = second.TranslatePoint(default, first)!.Value;
        if (paired)
        {
            Assert.Equal(0, position.Y, 1);
            Assert.InRange(position.X, first.Bounds.Width + 20, first.Bounds.Width + 28);
        }
        else
        {
            Assert.Equal(0, position.X, 1);
            Assert.True(position.Y >= first.Bounds.Height + 20);
        }
    }

    private static void LoadCommander(MainWindowViewModel model, IReadOnlyList<CargoItem>? inventory = null)
    {
        var journal = new JournalSessionState();
        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"event":"LoadGame","FID":"MiningLayout","Commander":"Layout","Ship":"python"}""",
                out JournalEventEnvelope? load,
                out _
            )
        );
        journal.Apply(load!);
        var ship = new EliteStatus { Flags = StatusFlags.InMainShip };
        model.MiningWorkspace.Apply(
            new JournalMonitorUpdate(null, [load!], ship, null, null, null, [], true),
            journal,
            new CargoSnapshot(
                new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero),
                "Cargo",
                "Ship",
                42,
                inventory ?? [new CargoItem("platinum", "Platinum", 30, 0), new CargoItem("drones", "Limpets", 12, 0)]
            ),
            ship
        );
    }

    private static MiningCommanderData SampleData()
    {
        var start = new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
        var completed = new MiningSession
        {
            Started = start,
            Ended = start.AddHours(1),
            System = "Delkar",
            Ring = "Delkar 7 A Ring",
            Ship = "Python",
            Notes = "Platinum run near the High RES.",
            Screenshots = ["mining-run.png"],
            Prospects =
            [
                new MiningProspect(
                    start.AddMinutes(5),
                    [new MiningMaterial("Platinum", 42), new MiningMaterial("Osmium", 11)],
                    "",
                    "High"
                ),
            ],
            Collections =
            [
                new MiningCollectionEntry(start.AddMinutes(30), "platinum", 30, false),
                new MiningCollectionEntry(start.AddMinutes(30), "iron", 3, true),
            ],
        };
        return new MiningCommanderData
        {
            Current = completed with { Ended = null, PausedAt = start.AddHours(1) },
            History = [completed],
        };
    }
}
