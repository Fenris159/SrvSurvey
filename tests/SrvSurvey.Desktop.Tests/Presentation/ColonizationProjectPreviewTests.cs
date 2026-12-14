using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed partial class ColonizationProjectPreviewTests
{
    private static readonly string[] CombinedBuildNames = ["First build", "Second build"];

    /// <summary>The combined report's dropdown filters its actual native bindings, retains selection during refresh, and fits the minimum window size.</summary>
    [AvaloniaTheory]
    [InlineData(1180)]
    [InlineData(700)]
    public void FiltersCombinedReportFromSystemDropdown(int width)
    {
        using var model = new ColonizationProjectPreviewViewModel(
            new ColonizationProjectPreviewViewModelTests.Reader(
                (id, _) =>
                    Task.FromResult<ColonizationProjectPreviewData?>(
                        ColonizationProjectSystemFilterTests.SystemData(
                            id,
                            id == CombinedBuildNames[0] ? "Col 359 Sector NR-T c4-1" : "Example system",
                            id == CombinedBuildNames[0] ? 300 : 100
                        )
                    )
            ),
            () => CombinedBuildNames
        );
        var window = new ColonizationProjectPreviewWindow(model) { Width = width };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ComboBox filter = window.FindControl<ComboBox>("SystemFilter")!;
            Assert.True(filter.IsVisible);
            Assert.Same(model.SystemOptions[0], filter.SelectedItem);
            Assert.Equal(3, filter.Items.Count);
            filter.SelectedItem = model.SystemOptions[1];
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal("300", model.RemainingText);
            Assert.Single(model.Details);
            Assert.Equal(25, window.FindControl<ProgressBar>("DeliveredProgress")!.Value);
            Button refresh = window.FindControl<Button>("RefreshButton")!;
            Assert.True(filter.Bounds.Right <= refresh.Bounds.Left);
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Same(model.SelectedSystem, filter.SelectedItem);
            Assert.Equal("Col 359 Sector NR-T c4-1", model.SelectedSystem!.SystemName);
            filter.SelectedItem = model.SystemOptions[0];
            Assert.Equal("400", model.RemainingText);
            Assert.Equal(2, model.Details.Count);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The combined report uses the same native layout, export toolbar, and refresh lifecycle.</summary>
    [AvaloniaFact]
    public void RendersCombinedReportWithBuildMembershipAndDeduplicatedCarriers()
    {
        using var model = new ColonizationProjectPreviewViewModel(
            new ColonizationProjectPreviewViewModelTests.Reader(
                (id, _) =>
                {
                    ColonizationProjectPreviewData data = ColonizationProjectPreviewViewModelTests.Data();
                    return Task.FromResult<ColonizationProjectPreviewData?>(
                        data with
                        {
                            Project = data.Project with { BuildId = id, BuildName = id },
                        }
                    );
                }
            ),
            () => CombinedBuildNames
        );
        var window = new ColonizationProjectPreviewWindow(model);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal("Combined Build Report - Raven build preview", window.Title);
            Assert.Equal(50, window.FindControl<ProgressBar>("DeliveredProgress")!.Value);
            Assert.True(window.FindControl<Button>("ExportCsvButton")!.IsEnabled);
            Assert.Single(model.CarrierHeaders);
            Assert.Equal("400", model.RemainingText);
            Assert.Equal(2, model.Details.Count);
            ScrollViewer body = Assert.Single(
                window.GetVisualDescendants().OfType<ScrollViewer>(),
                scroll => scroll.Parent is Grid
            );
            body.ScrollToEnd();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
        }
        finally
        {
            window.Close();
        }
        Assert.False(model.CanExport);
    }

    /// <summary>Verifies compiled native bindings, refresh interaction, narrow-window scrolling, and readable preview rendering.</summary>
    [AvaloniaTheory]
    [InlineData(1180)]
    [InlineData(700)]
    public async Task RendersIndependentPreviewAndRefreshesFromToolbar(int width)
    {
        int reads = 0;
        using var model = new ColonizationProjectPreviewViewModel(
            new ColonizationProjectPreviewViewModelTests.Reader(
                (_, _) =>
                {
                    reads++;
                    return Task.FromResult<ColonizationProjectPreviewData?>(
                        ColonizationProjectPreviewViewModelTests.Data()
                    );
                }
            ),
            "build"
        );
        var window = new ColonizationProjectPreviewWindow(model) { Width = width, Height = 850 };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal("Example build - Raven build preview", window.Title);
            Assert.False(window.FindControl<ComboBox>("SystemFilter")!.IsVisible);
            Assert.True(window.FindControl<Button>("ExportCsvButton")!.IsEnabled);
            Assert.Equal(50, window.FindControl<ProgressBar>("DeliveredProgress")!.Value);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Steel");
            Button refresh = window.FindControl<Button>("RefreshButton")!;
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, reads);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ScrollViewer body = Assert.Single(
                window.GetVisualDescendants().OfType<ScrollViewer>(),
                scroll => scroll.Parent is Grid
            );
            body.ScrollToEnd();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            await model.ExportAsync(window.SaveCsvAsync);
            Assert.Equal(string.Empty, model.ExportStatus);
        }
        finally
        {
            window.Close();
        }
        Assert.False(model.CanExport);
    }

    /// <summary>Clicking a project opens one popout per identity, restores minimized previews, and never changes Show or primary selection.</summary>
    [AvaloniaFact]
    public async Task OpensMultipleProjectsAndCleansUpOnConsentOrOwnerClose()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SrvSurvey-build-preview-" + Guid.NewGuid().ToString("N"));
        using var http = new HttpClient(new Handler());
        using var model = new ColonizationViewModel(
            new ColonizationSettingsStore(Path.Combine(directory, "ui.json")),
            new RavenColonialClient(http)
        );
        var owner = new Window();
        using var coordinator = new ColonizationProjectPreviewWindowCoordinator(model, owner);
        try
        {
            owner.Show();
            ColonizationProject project = ColonizationProjectPreviewViewModelTests.Data().Project;
            model.OpenCombinedReport();
            model.OpenProjectPreview(project);
            Assert.Empty(coordinator.Windows);
            model.IsEnabled = true;
            await model.SetCommanderAsync("Example Cmdr");
            Assert.Single(model.Projects).IsShown = false;
            model.OpenCombinedReport();
            ColonizationProjectPreviewWindow report = Assert.Single(coordinator.Windows);
            report.WindowState = WindowState.Minimized;
            model.OpenCombinedReport();
            Assert.Equal(WindowState.Normal, report.WindowState);
            Assert.Same(report, Assert.Single(coordinator.Windows));
            Assert.Equal("200", ((ColonizationProjectPreviewViewModel)report.DataContext!).RemainingText);
            report.Close();
            model.OpenProjectPreview(project);
            ColonizationProjectPreviewWindow first = Assert.Single(coordinator.Windows);
            first.WindowState = WindowState.Minimized;
            model.OpenProjectPreview(project);
            Assert.Equal(WindowState.Normal, first.WindowState);
            Assert.Same(first, Assert.Single(coordinator.Windows));
            model.OpenProjectPreview(project with { BuildId = "second" });
            Assert.Equal(2, coordinator.Windows.Count);
            coordinator.ShowOrActivate(project with { BuildId = "" });
            Assert.Equal(2, coordinator.Windows.Count);
            first.Close();
            Assert.Single(coordinator.Windows);
            await model.SetCommanderAsync(null);
            Assert.Empty(coordinator.Windows);
            model.OpenProjectPreview(project);
            Assert.Single(coordinator.Windows);
            model.IsEnabled = false;
            Assert.Empty(coordinator.Windows);
            model.IsEnabled = true;
            model.OpenProjectPreview(project);
            Assert.Single(coordinator.Windows);
            owner.Close();
            Assert.Empty(coordinator.Windows);
            coordinator.Dispose();
            coordinator.ShowOrActivate(project);
            coordinator.ShowCombinedReport();
            Assert.Empty(coordinator.Windows);
            Assert.False(model.HasUnsavedProjectVisibility);
        }
        finally
        {
            owner.Close();
            coordinator.Dispose();
            model.Dispose();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>The parameterless preview can be loaded by Avalonia without performing network reads.</summary>
    [AvaloniaFact]
    public void DesignerPreviewHasNoNetworkAccessOrExport()
    {
        var window = new ColonizationProjectPreviewWindow();
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.False(window.FindControl<Button>("ExportCsvButton")!.IsEnabled);
            Assert.Equal(
                "Raven Colonial access is off.",
                ((ColonizationProjectPreviewViewModel)window.DataContext!).Status
            );
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Tests the actual project-name hyperlink without changing its visibility checkbox or primary state.</summary>
    [AvaloniaFact]
    public async Task ProjectNameHyperlinkPreservesProjectSelection()
    {
        using var http = new HttpClient(new Handler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.IsEnabled = true;
        await main.Colonization.SetCommanderAsync("Example Cmdr");
        ColonizationProjectRowViewModel row = Assert.Single(main.Colonization.Projects);
        row.IsShown = false;
        int opened = 0;
        int reportsOpened = 0;
        main.Colonization.SetCombinedReportOpener(() => reportsOpened++);
        main.Colonization.SetProjectPreviewOpener(project =>
        {
            Assert.Same(row.Project, project);
            opened++;
        });
        var view = new Views.ColonizationView { DataContext = main };
        var window = new Window
        {
            Content = view,
            Width = 1400,
            Height = 1000,
        };
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Button reportButton = view.FindControl<Button>("CombinedBuildReportButton")!;
            Assert.True(reportButton.IsEnabled);
            reportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, reportsOpened);
            Assert.Equal("Combined Build Report", reportButton.Content);
            Button link = Assert.Single(
                view.GetVisualDescendants().OfType<Button>(),
                button => button.Content is TextBlock { Text: "Example build" }
            );
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, opened);
            Assert.False(row.IsShown);
            Assert.False(row.IsFocused);
            Assert.True(main.Colonization.HasUnsavedProjectVisibility);
            link.DataContext = null;
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, opened);
            view.DataContext = null;
            reportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, reportsOpened);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Supplies bounded public responses without any live API writes.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        /// <summary>Serializes the same live-data shapes returned by Raven's project endpoints.</summary>
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            ColonizationProjectPreviewData data = ColonizationProjectPreviewViewModelTests.Data();
            string path = request.RequestUri!.AbsolutePath;
            string json = path switch
            {
                var value when value.EndsWith("/active", StringComparison.Ordinal) => JsonSerializer.Serialize(
                    new[] { data.Project }
                ),
                var value when value.EndsWith("/primary", StringComparison.Ordinal) => "null",
                var value
                    when value.EndsWith("/hiddenIDs", StringComparison.Ordinal)
                        || value.EndsWith("/fc/all", StringComparison.Ordinal) => "[]",
                var value when value.EndsWith("/fc/", StringComparison.Ordinal) => JsonSerializer.Serialize(
                    data.CarrierCargo
                ),
                var value when value.EndsWith("/stats", StringComparison.Ordinal) => JsonSerializer.Serialize(
                    data.Statistics
                ),
                _ => JsonSerializer.Serialize(data.Project),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    /// <summary>The manifest spans the complete header, wraps naturally and repeats in loading-specific project details.</summary>
    [AvaloniaTheory]
    [InlineData(1180)]
    [InlineData(700)]
    public void LoadingPreviewWrapsBuildingListAcrossTheHeaderAndDetails(int width)
    {
        const string expected =
            "5x Alala-layout Military Hub, 1x Alastor-layout Military Installation, 2x Apollo-layout Orbis Starport, 2x Ares-layout Military Hub, 3x Artemis-layout Orbis Starport, 1x Asteroid-layout Asteroid Base, 4x Vacuna-layout Military Installation";
        string preparation =
            "{\"alala\":5,\"alastor?\":1,\"apollo\":2,\"artemis\":3,\"ares\":2,\"asteroid\":1,\"vacuna\":4}";
        using var model = new ColonizationProjectPreviewViewModel(
            new ColonizationProjectPreviewViewModelTests.Reader(
                (_, _) =>
                    Task.FromResult<ColonizationProjectPreviewData?>(
                        ColonizationProjectPreviewViewModelTests.LoadingPreviewData(preparation)
                    )
            ),
            "loading"
        );
        var window = new ColonizationProjectPreviewWindow(model) { Width = width, Height = 850 };
        ApplyLoadingPreviewTheme(window);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal(expected, model.Subtitle);
            TextBlock subtitle = window.FindControl<TextBlock>("PreviewSubtitle")!;
            Assert.Equal(expected, subtitle.Text);
            ScrollViewer subtitleScroll = window.FindControl<ScrollViewer>("PreviewSubtitleScroller")!;
            Grid header = Assert.IsType<Grid>(Assert.IsType<Border>(subtitleScroll.Parent).Parent);
            Assert.Equal(header.Bounds.Width, subtitleScroll.Bounds.Width, 1);
            Assert.Equal(subtitleScroll.Viewport.Width, subtitle.Bounds.Width + subtitle.Margin.Right, 1);
            Assert.Equal(TextWrapping.Wrap, subtitle.TextWrapping);
            Assert.True(subtitle.TextLayout.TextLines.Count >= 2);
            Assert.True(window.FindControl<Button>("RefreshButton")!.IsEffectivelyVisible);
            Assert.True(window.FindControl<Button>("ExportCsvButton")!.IsEffectivelyVisible);
            ItemsControl details = Assert.Single(
                window.GetVisualDescendants().OfType<ItemsControl>(),
                control => ReferenceEquals(control.ItemsSource, model.Details)
            );
            details.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Contains(details.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Buildings:");
            TextBlock buildings = Assert.Single(
                details.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == expected
            );
            Assert.True(buildings.TextLayout.TextLines.Count >= 2);
            Grid buildingField = Assert.IsType<Grid>(buildings.Parent);
            Assert.Equal(buildingField.Bounds.Width, buildings.Bounds.Width, 1);
            Assert.DoesNotContain(
                details.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text is "System" or "System address" or "Body" or "Faction"
            );
            preparation = "{\"alastor?\":1}";
            window.FindControl<Button>("RefreshButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            details.BringIntoView();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.Equal("1x Alastor-layout Military Installation", subtitle.Text);
            Assert.Equal(
                "1x Alastor-layout Military Installation",
                Assert.Single(model.Details, field => field.Label == "Buildings:").Value
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ALongLoadingManifestKeepsThePreviewUsableAtMinimumWindowSize()
    {
        string preparation = JsonSerializer.Serialize(
            ColonizationBuildCatalog
                .LoadEmbedded()
                .Builds.SelectMany(build => build.Layouts)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(layout => layout, _ => 1)
        );
        using var model = new ColonizationProjectPreviewViewModel(
            new ColonizationProjectPreviewViewModelTests.Reader(
                (_, _) =>
                    Task.FromResult<ColonizationProjectPreviewData?>(
                        ColonizationProjectPreviewViewModelTests.LoadingPreviewData(preparation)
                    )
            ),
            "loading"
        );
        var window = new ColonizationProjectPreviewWindow(model) { Width = 700, Height = 500 };
        ApplyLoadingPreviewTheme(window);
        try
        {
            window.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            ScrollViewer body = window
                .GetVisualDescendants()
                .OfType<ScrollViewer>()
                .First(scroll =>
                    scroll.GetVisualDescendants().Contains(window.FindControl<ItemsControl>("CommodityRows")!)
                );
            Assert.True(body.Viewport.Height >= 100, $"Manifest left {body.Viewport.Height} pixels for the report.");
            TextBlock subtitle = window.FindControl<TextBlock>("PreviewSubtitle")!;
            Assert.Contains("1x Alastor-layout Military Installation", subtitle.Text);
            Assert.Contains("1x Vacuna-layout Military Installation", subtitle.Text);
            ScrollViewer manifest = Assert.Single(subtitle.GetVisualAncestors().OfType<ScrollViewer>());
            Assert.True(manifest.Extent.Height > manifest.Viewport.Height);
            manifest.ScrollToEnd();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(window);
            Assert.True(manifest.Offset.Y > 0);
            Assert.Equal(manifest.Extent.Height, manifest.Offset.Y + manifest.Viewport.Height, 1);
            foreach (string buttonName in new[] { "RefreshButton", "ExportCsvButton" })
            {
                Button button = window.FindControl<Button>(buttonName)!;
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
        }
    }

    /// <summary>Uses the user's existing monochrome Raven palette without changing application-wide test resources.</summary>
    private static void ApplyLoadingPreviewTheme(Window window)
    {
        RavenThemeDefinition theme = RavenThemeCatalog.Get("monochrome-dark");
        window.RequestedThemeVariant = ThemeVariant.Dark;
        foreach (
            KeyValuePair<string, string> entry in new Dictionary<string, string>
            {
                ["RavenWindowBrush"] = theme.WindowColor,
                ["RavenSidebarBrush"] = theme.SidebarColor,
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
}
