using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class RavenBodyRecoveryPresentationTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovalWarningShowsLoadedSystemAndAllBodiesAndRequiresExplicitYes(bool accept)
    {
        var owner = new Window { Width = 900, Height = 750 };
        owner.Show();
        var dialog = new RavenBodyRemovalDialog(
            new(
                "Synuefai CX-V c18-6",
                1732784263842,
                ["Synuefai CX-V c18-6 1 (BodyID 1)", "Synuefai CX-V c18-6 2 (BodyID 2)"]
            )
        );
        try
        {
            Task<bool> response = dialog.ShowDialog<bool>(owner);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(dialog);
            Assert.Equal("Synuefai CX-V c18-6 (1732784263842)", dialog.FindControl<TextBlock>("SystemText")!.Text);
            Assert.Equal(2, dialog.FindControl<ItemsControl>("RemovedBodies")!.ItemCount);
            Button choice = dialog
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, accept ? "Yes" : "No"));
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(accept, await response);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SiteRemovalConfirmationDialogShowsSystemAndAllSelectedSites(bool accept)
    {
        var owner = new Window { Width = 900, Height = 750 };
        owner.Show();
        var dialog = new RavenSiteRemovalDialog(
            new(
                "Synuefai CX-V c18-6",
                1732784263842,
                [
                    "test2 — Soter — Comms Installation (Body Unknown, Plan)",
                    "Stafford Town — Plutus — Commercial Outpost (Body 37, Complete)",
                ]
            )
        );
        try
        {
            Task<bool> response = dialog.ShowDialog<bool>(owner);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(dialog);
            Assert.Equal("Synuefai CX-V c18-6 (1732784263842)", dialog.FindControl<TextBlock>("SystemText")!.Text);
            Assert.Equal(2, dialog.FindControl<ItemsControl>("RemovedSites")!.ItemCount);
            Button choice = dialog
                .GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, accept ? "Yes" : "No"));
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(accept, await response);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task SystemSitesCheckboxColumnTogglesSelectionAndEnablesRemoveSelected()
    {
        using var http = new HttpClient(new TwoSiteSystemHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        var view = new ColonizationView { DataContext = main };
        var owner = new Window
        {
            Content = view,
            Width = 1320,
            Height = 1200,
        };
        try
        {
            owner.Show();
            main.Colonization.SystemEditor.UpdateContext(new(true, "Test Cmdr", "Example", 42, "test-key"));
            await main.Colonization.SystemEditor.LoadAsync();
            Assert.Equal(2, main.Colonization.SystemEditor.Sites.Count);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
            ScrollViewer pageScroll = Assert.Single(
                view.FindControl<StackPanel>("SystemEditorPage")!.GetVisualAncestors().OfType<ScrollViewer>()
            );
            pageScroll.Offset = new Vector(0, double.MaxValue);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);

            CheckBox selectAll = view.FindControl<CheckBox>("SelectAllSystemSites")!;
            ListBox sites = view.FindControl<ListBox>("SystemSites")!;
            Button removeButton = view.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, "Remove selected"));

            CheckBox[] rowBoxes = sites
                .GetVisualDescendants()
                .OfType<CheckBox>()
                .Where(box => box.DataContext is ColonizationSystemSiteRowViewModel)
                .ToArray();
            Assert.Equal(2, rowBoxes.Length);
            Assert.False(removeButton.IsEffectivelyEnabled);
            Assert.Equal(false, selectAll.IsChecked);

            rowBoxes[0].IsChecked = true;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
            Assert.True(removeButton.IsEffectivelyEnabled);
            Assert.Null(selectAll.IsChecked);
            Assert.False(main.Colonization.SystemEditor.HasLocalChanges);

            selectAll.IsChecked = true;
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
            Assert.All(rowBoxes, box => Assert.Equal(true, box.IsChecked));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task SystemSitesVerticalScrollbarSitsOutsideStatusColumnAndPreservesHeaderAlignment()
    {
        using var http = new HttpClient(new ManySitesSystemHandler(16));
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        var view = new ColonizationView { DataContext = main };
        var owner = new Window
        {
            Content = view,
            Width = 1320,
            Height = 1200,
        };
        try
        {
            owner.Show();
            main.Colonization.SystemEditor.UpdateContext(new(true, "Test Cmdr", "Example", 42, "test-key"));
            await main.Colonization.SystemEditor.LoadAsync();
            Assert.Equal(16, main.Colonization.SystemEditor.Sites.Count);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
            ScrollViewer pageScroll = Assert.Single(
                view.FindControl<StackPanel>("SystemEditorPage")!.GetVisualAncestors().OfType<ScrollViewer>()
            );
            pageScroll.Offset = new Vector(0, double.MaxValue);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);

            Grid header = view.FindControl<Grid>("SystemSitesHeaders")!;
            ListBox sites = view.FindControl<ListBox>("SystemSites")!;
            Grid row = sites
                .GetVisualDescendants()
                .OfType<Grid>()
                .First(grid =>
                    grid.DataContext is ColonizationSystemSiteRowViewModel && grid.ColumnDefinitions.Count == 6
                );
            ScrollViewer listScroll = Assert.IsType<ScrollViewer>(sites.Scroll);
            Avalonia.Controls.Primitives.ScrollBar verticalBar = listScroll
                .GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .Single(bar =>
                    bar.Name == "PART_VerticalScrollBar" && ReferenceEquals(bar.TemplatedParent, listScroll)
                );
            ComboBox statusCombo = row.Children.OfType<ComboBox>().Last();

            Assert.False(listScroll.AllowAutoHide);
            Assert.True(verticalBar.IsVisible);
            Assert.Equal(header.Bounds.Width, row.Bounds.Width, 1);
            for (int i = 0; i < 6; i++)
            {
                Assert.Equal(header.ColumnDefinitions[i].ActualWidth, row.ColumnDefinitions[i].ActualWidth, 1);
            }

            double statusRight = statusCombo.TranslatePoint(new Point(statusCombo.Bounds.Width, 0), sites)!.Value.X;
            double scrollBarLeft = verticalBar.TranslatePoint(default, sites)!.Value.X;
            Assert.True(
                statusRight + 4 <= scrollBarLeft,
                $"Expected status right edge ({statusRight}) to stay left of vertical scrollbar ({scrollBarLeft})."
            );
            Assert.False(view.FindControl<Border>("EditorOpenSystemDisclosure")!.IsVisible);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task SecuredNonArchitectSystemDisplaysOpenSecurityDisclosureBanner()
    {
        using var http = new HttpClient(new SecuredNexusSystemHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        var view = new ColonizationView { DataContext = main };
        var owner = new Window
        {
            Content = view,
            Width = 1320,
            Height = 900,
        };
        try
        {
            owner.Show();
            main.Colonization.SystemEditor.UpdateContext(new(true, "Test Cmdr", "Example", 42, "test-key"));
            await main.Colonization.SystemEditor.LoadAsync();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);

            Border disclosure = view.FindControl<Border>("EditorOpenSystemDisclosure")!;
            Assert.True(disclosure.IsVisible);
            Assert.Contains(
                disclosure.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text?.Contains("change security to Open", StringComparison.OrdinalIgnoreCase) == true
            );
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task RediscoverButtonAppearsAfterGuideAndRequiresALoadedSystem()
    {
        using var http = new HttpClient(new LoadedSystemHandler());
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithExternalNetworkClient(http)
        );
        main.Colonization.SelectedWorkspaceTabIndex = 2;
        var view = new ColonizationView { DataContext = main };
        var owner = new Window
        {
            Content = view,
            Width = 1320,
            Height = 900,
        };
        try
        {
            owner.Show();
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
            Button rediscover = view.FindControl<Button>("RediscoverAbsentBodies")!;
            Button guide = view.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => Equals(button.Content, "Guide"));
            Assert.Equal("Rediscover Absent Bodies", rediscover.Content);
            Assert.Contains("danger", rediscover.Classes);
            Assert.False(rediscover.IsEffectivelyEnabled);
            Assert.True(
                rediscover.TranslatePoint(default, owner)!.Value.X > guide.TranslatePoint(default, owner)!.Value.X
            );
            main.Colonization.SystemEditor.UpdateContext(new(true, "Test Cmdr", "Example", 42, "test-key"));
            await main.Colonization.SystemEditor.LoadAsync();
            Assert.True(rediscover.IsEffectivelyEnabled);
            SrvSurvey.Desktop.Tests.Infrastructure.HeadlessLayout.Flush(owner);
        }
        finally
        {
            owner.Close();
        }
    }

    private sealed class LoadedSystemHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"id64":42,"name":"Example","architect":"Test Cmdr","bodies":[{"num":0,"name":"Example","type":"st"}],"sites":[]}""",
                        System.Text.Encoding.UTF8,
                        "application/json"
                    ),
                }
            );
    }

    private sealed class TwoSiteSystemHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"id64":42,"name":"Example","architect":"Test Cmdr","bodies":[{"num":0,"name":"Example","type":"st"}],"sites":[{"id":"s1","name":"Alpha","bodyNum":0,"buildType":"soter","status":"plan"},{"id":"s2","name":"Beta","bodyNum":0,"buildType":"vesta","status":"complete"}]}""",
                        System.Text.Encoding.UTF8,
                        "application/json"
                    ),
                }
            );
    }

    private sealed class ManySitesSystemHandler(int count) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string sites = string.Join(
                ",",
                Enumerable
                    .Range(1, count)
                    .Select(i =>
                        $$"""{"id":"s{{i}}","name":"Site {{i}}","bodyNum":0,"buildType":"soter","status":"complete"}"""
                    )
            );
            return Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""{"id64":42,"name":"Example","architect":"Test Cmdr","bodies":[{"num":0,"name":"Example","type":"st"}],"sites":[{{sites}}]}""",
                        System.Text.Encoding.UTF8,
                        "application/json"
                    ),
                }
            );
        }
    }

    private sealed class SecuredNexusSystemHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            string json;
            if (path.EndsWith("/api/Chain/nx-1", StringComparison.OrdinalIgnoreCase))
            {
                json =
                    """{"id":"nx-1","name":"Squadron Nexus","owner":"Other Cmdr","cmdrs":["Test Cmdr"],"systems":[{"id64":42,"name":"Example"}]}""";
            }
            else if (path.EndsWith("/api/Cmdr/nexus", StringComparison.OrdinalIgnoreCase))
            {
                json = """[{"id":"nx-1","name":"Squadron Nexus"}]""";
            }
            else
            {
                json =
                    """{"id64":42,"name":"Example","architect":"Other Cmdr","open":false,"bodies":[{"num":0,"name":"Example","type":"st"}],"sites":[{"id":"s1","name":"Alpha","bodyNum":0,"buildType":"soter","status":"plan"}]}""";
            }
            return Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
                }
            );
        }
    }
}
