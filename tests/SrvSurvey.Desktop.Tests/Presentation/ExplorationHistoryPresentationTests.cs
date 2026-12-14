using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SrvSurvey.Core.Exploration.History;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed partial class ExplorationHistoryPresentationTests
{
    private static readonly string[] NotableLabels = ["ELW", "WW", "AW", "TFC", "GGG", "NSP", "NS", "BH"];
    private static readonly string[] NotableDescriptions =
    [
        "Earth-like world",
        "Water world",
        "Ammonia world",
        "Terraformable world",
        "Green gas giant",
        "Notable stellar phenomena",
        "Neutron star",
        "Black hole",
    ];

    [AvaloniaFact]
    public async Task RecoveryControlsRemainReachableInShortThemedWindows()
    {
        using var fixture = new Fixture("monochrome-dark");
        await fixture.PrepareAsync();
        await fixture.RequireRecoveryAsync();
        ExplorationHistoryViewModel model = fixture.Main.ExplorationHistory;
        var view = new ExplorationHistoryView { DataContext = model };
        var window = new Window
        {
            Width = 760,
            Height = 600,
            Content = view,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Assert.True(model.RecoveryConfirmationRequired);
            CheckBox restored = Assert.Single(
                view.GetVisualDescendants().OfType<CheckBox>(),
                box =>
                    box.Content is TextBlock text
                    && text.Text == "I restored every journal involved in this interrupted import."
            );
            Button resume = Assert.Single(
                view.GetVisualDescendants().OfType<Button>(),
                button => ReferenceEquals(button.Command, model.ConfirmRecoveryCommand)
            );
            Assert.False(resume.IsEffectivelyEnabled);
            restored.BringIntoView();
            Click(window, restored);
            Assert.True(model.RecoverySourcesConfirmed);
            Assert.True(resume.IsEffectivelyEnabled);
            resume.BringIntoView();
            HeadlessLayout.Flush(window);
            ScrollViewer viewport = view.FindControl<ScrollViewer>("HistoryControlsViewport")!;
            Point origin = resume.TranslatePoint(default, viewport)!.Value;
            Assert.InRange(origin.Y + resume.Bounds.Height / 2, 0, viewport.Bounds.Height);
            Assert.True(origin.X + resume.Bounds.Width <= viewport.Bounds.Width - 16);
            Click(window, resume);
            await model.PendingSynchronization;
            HeadlessLayout.Flush(window);
            Assert.False(model.RecoveryConfirmationRequired);
            Assert.False(model.RecoverySourcesConfirmed);
            Assert.Equal(50, model.Rows.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnOpenInspectorSurvivesARefreshThatMovesItsRowOffTheRenderedPage()
    {
        using var fixture = new Fixture("monochrome-dark");
        await fixture.PrepareAsync();
        ExplorationHistoryViewModel model = fixture.Main.ExplorationHistory;
        var view = new ExplorationHistoryView { DataContext = model };
        var window = new Window
        {
            Width = 1120,
            Height = 900,
            Content = view,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            ListBox list = view.FindControl<ListBox>("ExplorationHistoryRows")!;
            ExplorationHistoryRowViewModel selected = Assert.Single(
                model.Rows,
                row => row.SystemName == "Survey system 26"
            );
            list.ScrollIntoView(selected);
            HeadlessLayout.Flush(window);
            ListBoxItem item = Assert.Single(
                list.GetVisualDescendants().OfType<ListBoxItem>(),
                container => ReferenceEquals(container.DataContext, selected)
            );
            Click(window, item);
            await model.PendingDetails;
            HeadlessLayout.Flush(window);
            Assert.Equal("Survey system 26", model.DetailTitle);
            await fixture.AddNextSurveyAsync();
            await model.RefreshAsync();
            await model.PendingDetails;
            HeadlessLayout.Flush(window);
            Assert.DoesNotContain(model.Rows, row => row.SystemName == "Survey system 26");
            Assert.True(model.HasSelection);
            Assert.Equal("Survey system 26", model.SelectedRow?.SystemName);
            Assert.Equal("Survey system 26 A", Assert.Single(model.Bodies).Name);
            Assert.True(
                view.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Single(text => text.Text == model.DetailTitle)
                    .IsEffectivelyVisible
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MinimumMainWindowWithExpandedSidebarKeepsNamesAndDiscoveriesInsideTheirColumns()
    {
        using var fixture = new Fixture("monochrome-dark", withNotables: true);
        await fixture.PrepareAsync();
        fixture.Main.IsSidebarCollapsed = false;
        fixture.Main.SelectedNavigation = fixture.Main.NavigationItems.Single(item => item.Key == "exploration");
        fixture.Main.SelectedExplorationTabIndex = 1;
        var window = new MainWindow(fixture.Main);
        try
        {
            window.Show();
            window.Width = 860;
            window.Height = 600;
            HeadlessLayout.Flush(window);
            ExplorationHistoryView view = window.GetVisualDescendants().OfType<ExplorationHistoryView>().Single();
            Assert.True(view.IsEffectivelyVisible);
            Assert.Equal(248, fixture.Main.SidebarWidth);
            Assert.True(view.FindControl<Grid>("HistoryLayout")!.Bounds.Height > 340);
            Assert.True(view.FindControl<ScrollViewer>("HistoryControlsViewport")!.Viewport.Height > 0);
            ListBox list = view.FindControl<ListBox>("ExplorationHistoryRows")!;
            ItemsControl tags = list.GetVisualDescendants()
                .OfType<ItemsControl>()
                .First(control => control.Name == "HistoryNotableTags");
            Assert.Equal(8, tags.ItemCount);
            StackPanel tagColumn = Assert.IsType<StackPanel>(tags.Parent);
            Grid row = Assert.IsType<Grid>(tagColumn.Parent);
            Button name = row.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Classes.Contains("system-link"));
            TextBlock estimate = row.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(text => text.Classes.Contains("history-estimate"));
            Point nameRight = name.TranslatePoint(new Point(name.Bounds.Width, 0), row)!.Value;
            Assert.True(name.Bounds.Width > 0 && nameRight.X <= tagColumn.Bounds.X - 10);
            Point tagsRight = tags.TranslatePoint(new Point(tags.Bounds.Width, 0), row)!.Value;
            Assert.True(tags.Bounds.Width > 0 && tagsRight.X <= estimate.TranslatePoint(default, row)!.Value.X - 10);
            foreach (
                Border tag in tags.GetVisualDescendants()
                    .OfType<Border>()
                    .Where(border => border.Classes.Contains("discovery-tag"))
            )
            {
                Point point = tag.TranslatePoint(default, tags)!.Value;
                Assert.True(point.X >= 0 && point.X + tag.Bounds.Width <= tags.Bounds.Width);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1120, 900, "monochrome-dark")]
    [InlineData(1600, 900, "monochrome-dark")]
    [InlineData(760, 900, "blue-light")]
    [InlineData(760, 600, "monochrome-dark")]
    [InlineData(640, 600, "blue-light")]
    public async Task HistoryUsesTheWorkspaceWidthAndKeepsRowsClearOfTheScrollbars(int width, int height, string theme)
    {
        using var fixture = new Fixture(theme);
        await fixture.PrepareAsync();
        ILogSink? previous = Logger.Sink;
        var log = new BindingLogSink();
        Logger.Sink = log;
        var view = new ExplorationView { DataContext = fixture.Main };
        var window = new Window
        {
            Width = width,
            Height = height,
            Content = view,
        };
        try
        {
            window.Show();
            fixture.Main.SelectedExplorationTabIndex = 1;
            HeadlessLayout.Flush(window);
            ListBox list = view.GetVisualDescendants()
                .OfType<ListBox>()
                .Single(item => item.Name == "ExplorationHistoryRows");
            Assert.Equal(50, list.ItemCount);
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Notable");
            ItemsControl discoveries = list.GetVisualDescendants()
                .OfType<ItemsControl>()
                .First(control => control.Name == "HistoryNotableTags");
            ExplorationNotableTagViewModel neutron = Assert.IsType<ExplorationNotableTagViewModel>(
                Assert.Single(discoveries.Items)
            );
            Assert.Equal("NS", neutron.Label);
            Assert.Equal("Neutron star", neutron.Description);
            Border tag = Assert.Single(
                discoveries.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("discovery-tag")
            );
            Assert.Equal("Neutron star", ToolTip.GetTip(tag));
            Point tagAt = tag.TranslatePoint(default, discoveries)!.Value;
            Assert.True(tagAt.X >= 0 && tagAt.X + tag.Bounds.Width <= discoveries.Bounds.Width);
            Assert.Equal(
                Assert.IsType<ISolidColorBrush>(view.FindResource("RavenTagFillBrush"), exactMatch: false).Color,
                ((ISolidColorBrush)tag.Background!).Color
            );
            Assert.Equal(
                Assert
                    .IsType<ISolidColorBrush>(view.FindResource("RavenAccentForegroundBrush"), exactMatch: false)
                    .Color,
                Assert
                    .IsType<ISolidColorBrush>(
                        Assert.Single(tag.GetVisualDescendants().OfType<TextBlock>()).Foreground,
                        exactMatch: false
                    )
                    .Color
            );
            Assert.InRange(list.Bounds.Width, width - 100, width);
            ScrollViewer scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.False(scroll.AllowAutoHide);
            ScrollContentPresenter viewport = scroll
                .GetVisualDescendants()
                .OfType<ScrollContentPresenter>()
                .Single(p => p.GetVisualAncestors().OfType<ScrollViewer>().First() == scroll);
            Assert.True(viewport.Bounds.Height > 100);
            if (height == 600)
            {
                ScrollViewer controls = view.GetVisualDescendants()
                    .OfType<ScrollViewer>()
                    .Single(control => control.Name == "HistoryControlsViewport");
                Assert.True(controls.Extent.Height > controls.Viewport.Height);
                controls.ScrollToEnd();
                HeadlessLayout.Flush(window);
                ScrollContentPresenter controlsViewport = controls
                    .GetVisualDescendants()
                    .OfType<ScrollContentPresenter>()
                    .Single(p => p.GetVisualAncestors().OfType<ScrollViewer>().First() == controls);
                Button clear = view.GetVisualDescendants()
                    .OfType<Button>()
                    .Single(button => Equals(button.Content, "Clear"));
                Point clearAt = clear.TranslatePoint(default, controlsViewport)!.Value;
                Assert.True(clearAt.X >= 0 && clearAt.X + clear.Bounds.Width <= controlsViewport.Bounds.Width);
                Assert.True(clearAt.Y >= 0 && clearAt.Y + clear.Bounds.Height <= controlsViewport.Bounds.Height);
                Button next = view.GetVisualDescendants()
                    .OfType<Button>()
                    .Single(button => Equals(button.Content, "Next"));
                Point nextAt = next.TranslatePoint(default, window)!.Value;
                Assert.True(nextAt.Y >= 0 && nextAt.Y + next.Bounds.Height <= window.Bounds.Height);
            }

            foreach (
                TextBlock status in list.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Where(block => block.Text is "Sold" or "Unsold" or "Lost")
            )
            {
                Point at = status.TranslatePoint(default, viewport)!.Value;
                Assert.True(
                    at.X + status.Bounds.Width <= viewport.Bounds.Width - 8,
                    "A status overlaps the vertical scrollbar."
                );
                string resource = status.Text switch
                {
                    "Sold" => "RavenSuccessBrush",
                    "Lost" => "RavenDangerBrush",
                    _ => "RavenWarningBrush",
                };
                Assert.Equal(
                    ((ISolidColorBrush)Application.Current!.Resources[resource]!).Color,
                    ((ISolidColorBrush)status.Foreground!).Color
                );
            }
            Point titleBefore = view.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(block => block.Text == "Exploration history" && block.Classes.Contains("page-title"))
                .TranslatePoint(default, window)!
                .Value;
            scroll.ScrollToEnd();
            HeadlessLayout.Flush(window);
            Assert.True(scroll.Offset.Y > 0);
            Point titleAfter = view.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(block => block.Text == "Exploration history" && block.Classes.Contains("page-title"))
                .TranslatePoint(default, window)!
                .Value;
            Assert.Equal(titleBefore, titleAfter);
            fixture.Main.ExplorationHistory.SelectedRow = fixture.Main.ExplorationHistory.Rows[0];
            await fixture.Main.ExplorationHistory.PendingDetails;
            HeadlessLayout.Flush(window);
            Assert.Equal("NS", Assert.Single(fixture.Main.ExplorationHistory.Bodies).BodyClass);
            Assert.Empty(log.Messages);
        }
        finally
        {
            window.Close();
            Logger.Sink = previous;
        }
    }

    [AvaloniaTheory]
    [InlineData(760, "blue-light", true)]
    [InlineData(1600, "monochrome-dark", false)]
    public async Task NotableDiscoveriesWrapWithinTheirColumnAndExplainEveryAbbreviation(
        int width,
        string theme,
        bool wraps
    )
    {
        using var fixture = new Fixture(theme, withNotables: true);
        await fixture.PrepareAsync();
        var view = new ExplorationView { DataContext = fixture.Main };
        var window = new Window
        {
            Width = width,
            Height = 900,
            Content = view,
        };
        try
        {
            window.Show();
            fixture.Main.SelectedExplorationTabIndex = 1;
            HeadlessLayout.Flush(window);
            ItemsControl discoveries = view.GetVisualDescendants()
                .OfType<ItemsControl>()
                .First(control => control.Name == "HistoryNotableTags");
            Assert.Equal(
                NotableLabels,
                discoveries.Items.OfType<ExplorationNotableTagViewModel>().Select(tag => tag.Label)
            );
            Border[] tags = discoveries
                .GetVisualDescendants()
                .OfType<Border>()
                .Where(border => border.Classes.Contains("discovery-tag"))
                .ToArray();
            Assert.Equal(8, tags.Length);
            Assert.Equal(NotableDescriptions, tags.Select(tag => ToolTip.GetTip(tag)));
            var lines = new HashSet<double>();
            foreach (Border tag in tags)
            {
                Point point = tag.TranslatePoint(default, discoveries)!.Value;
                Assert.True(point.X >= 0 && point.X + tag.Bounds.Width <= discoveries.Bounds.Width);
                Assert.True(point.Y >= 0 && point.Y + tag.Bounds.Height <= discoveries.Bounds.Height);
                lines.Add(point.Y);
            }
            Assert.Equal(wraps, lines.Count > 1);
            Grid row = discoveries.GetVisualAncestors().OfType<Grid>().First();
            TextBlock estimate = row.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(block => block.Classes.Contains("history-estimate"));
            Button system = row.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Classes.Contains("system-link"));
            Point notableAt = discoveries.TranslatePoint(default, row)!.Value;
            Point systemAt = system.TranslatePoint(default, row)!.Value;
            Point estimateAt = estimate.TranslatePoint(default, row)!.Value;
            Assert.True(systemAt.X + system.Bounds.Width <= notableAt.X);
            Assert.True(notableAt.X + discoveries.Bounds.Width <= estimateAt.X);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TabSelectionTrackingCopyFiltersAndPagingWorkThroughTheVisibleControls()
    {
        using var fixture = new Fixture("blue-light");
        await fixture.PrepareAsync();
        var view = new ExplorationView { DataContext = fixture.Main };
        var window = new Window
        {
            Width = 1120,
            Height = 900,
            Content = view,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            CheckBox tracking = view.FindControl<CheckBox>("AutoTrackExplorationValue")!;
            tracking.BringIntoView();
            HeadlessLayout.Flush(window);
            Click(window, tracking);
            await fixture.Main.ExplorationHistory.PendingPreferenceSave;
            Assert.True(fixture.Main.ExplorationHistory.AutoResetEstimatedValue);
            Assert.Equal("577,650 CR", fixture.Main.EstimatedExplorationValue);
            TabControl tabs = view.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 1;
            HeadlessLayout.Flush(window);
            Assert.True(fixture.Main.IsExplorationHistorySelected);
            ExplorationHistoryViewModel model = fixture.Main.ExplorationHistory;
            Button copy = view.GetVisualDescendants()
                .OfType<Button>()
                .First(button => button.Classes.Contains("system-link"));
            Click(window, copy);
            Assert.Equal("Survey system 75", await window.Clipboard!.TryGetTextAsync());
            ComboBox status = view.GetVisualDescendants()
                .OfType<ExplorationHistoryView>()
                .Single()
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Single();
            status.SelectedItem = ExplorationHistoryViewModel.StatusOptions[2];
            await model.PendingQuery;
            Assert.Equal(25, model.Rows.Count);
            Assert.All(model.Rows, row => Assert.Equal("Sold", row.Status));
            Button clear = view.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, "Clear"));
            Click(window, clear);
            await model.PendingQuery;
            Button next = view.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Next"));
            Click(window, next);
            await model.PendingQuery;
            Assert.Equal("51–76 of 76 entries", model.PageDescription);
            Assert.Equal(26, model.Rows.Count);
            Dispatcher.UIThread.RunJobs();
            HeadlessLayout.Flush(window);
            Assert.False(
                next.IsEffectivelyEnabled,
                $"Next command can execute: {model.NextCommand.CanExecute(null)}; query busy: {model.IsQueryBusy}; {model.PageDescription}"
            );
            Button previousPage = view.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, "Previous"));
            Click(window, previousPage);
            await model.PendingQuery;
            Assert.Equal("1–50 of 76 entries", model.PageDescription);
            TextBox search = view.GetVisualDescendants()
                .OfType<TextBox>()
                .Single(box => box.Name == "HistorySystemSearch");
            search.Text = "system 75";
            await model.PendingQuery;
            Assert.Equal("Survey system 75", Assert.Single(model.Rows).SystemName);
            ListBox list = view.GetVisualDescendants()
                .OfType<ListBox>()
                .Single(item => item.Name == "ExplorationHistoryRows");
            list.SelectedIndex = 0;
            await model.PendingDetails;
            Assert.Contains("StellarMass", model.RawJson);
            Button back = view.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, "Back to history"));
            Click(window, back);
            Assert.False(model.HasSelection);
            model.FromDate = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await model.PendingQuery;
            Assert.Empty(model.Rows);
            model.ThroughDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await model.PendingQuery;
            Assert.Equal("The start date must be on or before the end date.", model.StatusMessage);
            Click(window, clear);
            await model.PendingQuery;
            Assert.Null(model.FromDate);
            Assert.Null(model.ThroughDate);
            Assert.Equal(50, model.Rows.Count);
            Assert.Equal("History cataloged from 1 journal file for Survey commander.", model.StatusMessage);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EmptyAndDetachedHistoryRemainSafeDuringCommanderChanges()
    {
        using var fixture = new Fixture("monochrome-dark", false);
        await fixture.PrepareAsync();
        var view = new ExplorationHistoryView { DataContext = fixture.Main.ExplorationHistory };
        var window = new Window
        {
            Width = 760,
            Height = 820,
            Content = view,
        };
        window.Show();
        HeadlessLayout.Flush(window);
        Assert.Empty(fixture.Main.ExplorationHistory.Rows);
        fixture.Main.ExplorationHistory.SetCommander(null, null, true, false);
        Assert.False(fixture.Main.ExplorationHistory.RefreshCommand.CanExecute(null));
        window.Close();
        fixture.Main.ExplorationHistory.SetCommander("F100", "Survey commander", true, true);
        await fixture.Main.ExplorationHistory.PendingSynchronization;
        Assert.Empty(fixture.Main.ExplorationHistory.Rows);
    }

    private static void Click(Window window, Control control)
    {
        HeadlessLayout.Flush(window);
        Point point = control
            .TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!
            .Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class BindingLogSink : ILogSink
    {
        public List<string> Messages { get; } = [];

        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning && area == "Binding";

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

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
                Messages.Add(messageTemplate + " " + string.Join(" | ", propertyValues));
            }
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string directory = Path.Combine(
            Path.GetTempPath(),
            "SrvSurvey-history-presentation-" + Guid.NewGuid()
        );
        private readonly RavenThemeService themes;
        private readonly string originalTheme;

        public Fixture(string theme, bool withData = true, bool withNotables = false)
        {
            Directory.CreateDirectory(directory);
            var lines = new List<string>
            {
                """{"timestamp":"2026-10-01T12:00:00Z","event":"Fileheader","Odyssey":true,"gameversion":"4.0.0"}""",
                """{"timestamp":"2026-10-01T12:00:01Z","event":"Commander","FID":"F100","Name":"Survey commander"}""",
            };
            if (withData)
            {
                for (int i = 1; i <= 75; i++)
                {
                    string timestamp = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc)
                        .AddMinutes(i)
                        .ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                    lines.Add(
                        $$"""{"timestamp":"{{timestamp}}","event":"Location","StarSystem":"Survey system {{i}}","SystemAddress":{{i}},"StarPos":[100,200,-300]}"""
                    );
                    lines.Add(
                        $$"""{"timestamp":"{{timestamp}}","event":"Scan","SystemAddress":{{i}},"BodyID":0,"BodyName":"Survey system {{i}} A","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}"""
                    );
                    if (withNotables && i == 75)
                    {
                        lines.Add(
                            $$"""{"timestamp":"{{timestamp}}","event":"Scan","SystemAddress":75,"BodyID":1,"BodyName":"Survey system 75 1","PlanetClass":"Earthlike body","MassEM":1}"""
                        );
                        lines.Add(
                            $$"""{"timestamp":"{{timestamp}}","event":"Scan","SystemAddress":75,"BodyID":2,"BodyName":"Survey system 75 2","PlanetClass":"Water world","TerraformState":"Terraformable","MassEM":1}"""
                        );
                        lines.Add(
                            $$"""{"timestamp":"{{timestamp}}","event":"Scan","SystemAddress":75,"BodyID":3,"BodyName":"Survey system 75 3","PlanetClass":"Ammonia world","MassEM":1}"""
                        );
                        lines.Add(
                            $$"""{"timestamp":"{{timestamp}}","event":"Scan","SystemAddress":75,"BodyID":4,"BodyName":"Survey system 75 B","StarType":"H","StellarMass":1.4}"""
                        );
                        lines.Add(
                            $$"""{"timestamp":"{{timestamp}}","event":"CodexEntry","Name":"$Codex_Ent_Green_Sudarsky_Class_II_Name;","SystemAddress":75,"System":"Survey system 75"}"""
                        );
                        lines.Add(
                            $$"""{"timestamp":"{{timestamp}}","event":"FSSSignalDiscovered","SystemAddress":75,"SignalName":"$Fixed_Event_Life_Cloud;"}"""
                        );
                    }
                    if (i == 25)
                    {
                        string names = JsonSerializer.Serialize(
                            Enumerable.Range(1, 25).Select(n => "Survey system " + n)
                        );
                        lines.Add(
                            $$"""{"timestamp":"{{timestamp}}","event":"SellExplorationData","Systems":{{names}},"TotalEarnings":500000}"""
                        );
                    }
                    if (i == 50)
                    {
                        lines.Add($$"""{"timestamp":"{{timestamp}}","event":"Died"}""");
                        lines.Add($$"""{"timestamp":"{{timestamp}}","event":"Resurrect","Option":"rebuy","Cost":0}""");
                    }
                }
            }
            File.WriteAllLines(Path.Combine(directory, "Journal.2026-10-01T120000.01.log"), lines);
            Main = MainWindowViewModelTestBuilder.Create(
                directory,
                builder =>
                    builder.WithAppDataPaths(
                        new(
                            Path.Combine(directory, "config"),
                            Path.Combine(directory, "data"),
                            Path.Combine(directory, "cache"),
                            []
                        )
                    )
            );
            Application app = Assert.IsType<Application>(Application.Current, exactMatch: false);
            themes = new RavenThemeService(app, new ThemePreferenceStore(Path.Combine(directory, "theme.json")));
            Color color = Assert.IsType<ISolidColorBrush>(app.Resources["RavenWindowBrush"], exactMatch: false).Color;
            originalTheme = RavenThemeCatalog.All.Single(palette => Color.Parse(palette.WindowColor) == color).Key;
            themes.Select(theme == "blue-dark" ? "monochrome-dark" : "blue-dark");
            themes.Select(theme);
        }

        public MainWindowViewModel Main { get; }

        private static readonly string[] NextSurveyLines =
        [
            """{"timestamp":"2026-10-01T15:00:00Z","event":"Location","StarSystem":"Survey system 76","SystemAddress":76,"StarPos":[100,200,-300]}""",
            """{"timestamp":"2026-10-01T15:00:00Z","event":"Scan","SystemAddress":76,"BodyID":0,"BodyName":"Survey system 76 A","StarType":"N","StellarMass":1.4}""",
        ];

        public Task AddNextSurveyAsync() =>
            File.AppendAllLinesAsync(Path.Combine(directory, "Journal.2026-10-01T120000.01.log"), NextSurveyLines);

        public async Task RequireRecoveryAsync()
        {
            var catalog = new SrvSurvey.Core.Exploration.History.ExplorationHistoryCatalog(
                Path.Combine(directory, "data"),
                "F100",
                true
            );
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {
                    DataSource = catalog.FilePath,
                    Pooling = false,
                }.ToString()
            );
            await connection.OpenAsync();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO metadata(key,value) VALUES('reconciliation_pending','1');";
            await command.ExecuteNonQueryAsync();
            await Main.ExplorationHistory.RefreshAsync();
        }

        public async Task PrepareAsync()
        {
            await Main.RefreshAsync();
            await Main.ExplorationHistory.PendingSynchronization;
        }

        public void Dispose()
        {
            Main.Dispose();
            themes.Select(originalTheme);
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaTheory]
    [InlineData("blue-dark", 1120, "en-US", "+500,000 CR")]
    [InlineData("blue-light", 760, "en-US", "+500,000 CR")]
    [InlineData("blue-light", 760, "de-DE", "+500.000 CR")]
    [InlineData("monochrome-dark", 900, "en-US", "+500,000 CR")]
    public async Task PaidReceiptUsesTheLedgerColumnsAndExposesItsDetailsInEachTheme(
        string theme,
        int width,
        string culture,
        string expectedPayout
    )
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        using var fixture = new Fixture(theme);
        await fixture.PrepareAsync();
        ExplorationHistoryViewModel model = fixture.Main.ExplorationHistory;
        model.SelectedStatus = ExplorationHistoryViewModel.StatusOptions.Single(option =>
            option.Status == ExplorationDataStatus.Paid
        );
        await model.PendingQuery;
        var view = new ExplorationHistoryView { DataContext = model };
        var window = new Window
        {
            Width = width,
            Height = 850,
            Content = view,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Border receipt = Assert.Single(
                view.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("history-row")
            );
            Assert.Contains("paid", receipt.Classes);
            Assert.Contains(
                view.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == "Date" && block.IsEffectivelyVisible
            );
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Date from (UTC)");
            Assert.Contains(
                receipt.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == "Sale date" && block.IsEffectivelyVisible
            );
            TextBlock title = receipt
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(block => block.Text == "Exploration data sold");
            TextBlock value = receipt
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(block => block.Text == expectedPayout);
            TextBlock status = receipt.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "Paid");
            Assert.Equal(2, Grid.GetColumnSpan(Assert.IsType<StackPanel>(title.Parent)));
            Assert.Equal(3, Grid.GetColumn(Assert.IsType<StackPanel>(value.Parent)));
            Assert.Equal(4, Grid.GetColumn(Assert.IsType<StackPanel>(status.Parent!.Parent)));
            Assert.True(title.IsEffectivelyVisible);
            Assert.True(value.IsEffectivelyVisible);
            Assert.True(status.IsEffectivelyVisible);
            Point valueAt = value.TranslatePoint(default, receipt)!.Value;
            Point statusAt = status.TranslatePoint(default, receipt)!.Value;
            Assert.True(valueAt.X + value.Bounds.Width <= statusAt.X);
            Assert.True(statusAt.X + status.Bounds.Width <= receipt.Bounds.Width);
            Assert.All(
                receipt.GetVisualDescendants().OfType<Button>(),
                button => Assert.False(button.IsEffectivelyVisible)
            );
            ListBox list = view.FindControl<ListBox>("ExplorationHistoryRows")!;
            Click(window, title);
            await model.PendingDetails;
            Assert.Same(Assert.Single(model.Rows), list.SelectedItem);
            Assert.True(model.HasPaymentSelection);
            Assert.Contains("500000", model.RawJson);
            HeadlessLayout.Flush(window);
            TextBlock payout = Assert.Single(
                view.GetVisualDescendants().OfType<TextBlock>(),
                block =>
                    block.DataContext is ExplorationHistoryFact { Label: "Actual payout" }
                    && block.Text == expectedPayout
            );
            Assert.True(payout.IsEffectivelyVisible);
            TextBlock systems = Assert.Single(
                view.GetVisualDescendants().OfType<TextBlock>(),
                block =>
                    block.DataContext is ExplorationHistoryFact { Label: "Sold systems" }
                    && block.Text != "Sold systems"
            );
            Assert.True(systems.IsEffectivelyVisible);
            Assert.Equal(
                "Survey system 1, Survey system 2, Survey system 3, Survey system 4, Survey system 5, Survey system 6, Survey system 7, Survey system 8, Survey system 9, Survey system 10, Survey system 11, Survey system 12, Survey system 13, Survey system 14, Survey system 15, Survey system 16, Survey system 17, Survey system 18, Survey system 19, Survey system 20, Survey system 21, Survey system 22, Survey system 23, Survey system 24, Survey system 25",
                systems.Text
            );
            Assert.Equal(
                "Survey system 1, Survey system 2, Survey system 3",
                string.Join(", ", model.SelectedRow!.Data.Payment!.Systems.Take(3))
            );
        }
        finally
        {
            window.Close();
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [AvaloniaFact]
    public async Task SurveyResetButtonsStayTogetherBelowTheMetricsAndConfirmOnlyTheirOwnScope()
    {
        using var fixture = new Fixture("blue-dark");
        await fixture.PrepareAsync();
        var view = new ExplorationView { DataContext = fixture.Main };
        var window = new Window
        {
            Width = 760,
            Height = 900,
            Content = view,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Button everything = view.FindControl<Button>("ResetAllSurveyTotals")!;
            Button odometer = view.FindControl<Button>("ResetSurveyOdometer")!;
            Button value = view.FindControl<Button>("ResetSurveyValue")!;
            Assert.Equal("Reset Everything Above", everything.Content);
            Assert.Equal("Reset Odometer", odometer.Content);
            Assert.Equal("Reset Exp Value", value.Content);
            Assert.Same(everything.Parent, odometer.Parent);
            Assert.Same(everything.Parent, value.Parent);
            WrapPanel actions = view.FindControl<WrapPanel>("SurveyResetActions")!;
            double actionsTop = actions.TranslatePoint(default, view)!.Value.Y;
            foreach (
                string label in new[]
                {
                    "ESTIMATED EXPLORATION VALUE",
                    "Hyperspace jumps",
                    "Distance travelled",
                    "Bodies",
                }
            )
            {
                TextBlock metric = Assert.Single(
                    view.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Text == label
                );
                Border card = metric
                    .GetVisualAncestors()
                    .OfType<Border>()
                    .First(border => border.Classes.Contains("card"));
                double cardBottom = card.TranslatePoint(default, view)!.Value.Y + card.Bounds.Height;
                Assert.True(cardBottom <= actionsTop, $"{label} must remain above the reset actions.");
            }
            Click(window, odometer);
            Assert.Equal("Confirm Reset Odometer", odometer.Content);
            Assert.Equal("Reset Everything Above", everything.Content);
            Click(window, value);
            Assert.Equal("Confirm Reset Exp Value", value.Content);
            Assert.Equal("Reset Odometer", odometer.Content);
            Assert.True(fixture.Main.IsResetExplorationPending);
        }
        finally
        {
            window.Close();
        }
    }
}
