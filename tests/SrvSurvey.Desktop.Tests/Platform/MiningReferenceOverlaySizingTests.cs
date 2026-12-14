using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Platform;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class MiningReferenceOverlaySizingTests
{
    private const string PlotterName = "PlotMiningReference";
    private const string NarrowCommodity = "Gold";

    private static readonly string[] ExpandedCommodities =
    [
        NarrowCommodity,
        "Methanol Monohydrate Crystals",
        "Low Temperature Diamonds",
        "Periclase Dunite",
        "Quartz Pyroxenite",
        "Copper",
    ];

    /// <summary>Mining Ref exposes automatic sizing, anchor following, viewport capping, and no manual resize thumb in the editor.</summary>
    [AvaloniaFact]
    public void PresentationImplementsAutoSizePolicyViewportAwareAndHidesEditorResizeThumb()
    {
        var preview = new OverlayPositionPreviewWindow(OverlayLayoutCatalog.GetRequired(PlotterName));
        try
        {
            MiningReferenceOverlayPresentation presentation = Assert.IsType<MiningReferenceOverlayPresentation>(
                preview.RuntimePresentation
            );
            IOverlayPanelSizePolicy sizePolicy = Assert.IsAssignableFrom<IOverlayPanelSizePolicy>(presentation);
            IOverlayPanelViewportAware viewportAware = Assert.IsAssignableFrom<IOverlayPanelViewportAware>(
                presentation
            );

            Assert.True(sizePolicy.AutoWidth);
            Assert.True(sizePolicy.AutoHeight);
            Assert.True(sizePolicy.FollowPlacementAnchors);
            Assert.False(preview.FindControl<Thumb>("PanelResizeThumb")!.IsVisible);

            OverlayThemeResources.Apply(preview);
            preview.ApplyRuntimePresentationTheme();
            preview.Show();
            HeadlessLayout.Flush(preview);
            double naturalWidth = presentation.Bounds.Width;

            preview.ConfigureSize(new(180, 90));
            HeadlessLayout.Flush(preview);
            Assert.Equal(naturalWidth, presentation.Bounds.Width, precision: 1);

            viewportAware.SetAvailableHeight(240);
            Border panel = Assert.IsType<Border>(presentation.FindControl<Border>("ReferencePanel"));
            Assert.Equal(240, panel.MaxHeight);
        }
        finally
        {
            preview.Close();
        }
    }

    /// <summary>Live Mining Ref expands horizontally and vertically past stale size overrides, scrolls at the viewport cap, and contracts when rows are removed.</summary>
    [AvaloniaFact]
    public void LivePanelAutoExpandsContractsAndScrollsDespiteSavedSizeOverride()
    {
        using var directory = new TemporaryDirectory();
        using MineMapViewModel viewModel = CreateViewModel(directory.Path, NarrowCommodity);
        var layout = new LegacyOverlayLayout(
            new Dictionary<string, LegacyOverlayPlacement>
            {
                [PlotterName] = new(
                    LegacyHorizontalAnchor.Right,
                    8,
                    LegacyVerticalAnchor.Top,
                    380,
                    null,
                    SizeOverride: new(180, 90)
                ),
            },
            null,
            null
        );
        var window = new MiningReferenceOverlayWindow(viewModel);
        try
        {
            OverlayThemeResources.Apply(window, layout, PlotterName, new OverlayWindowRegistry());
            window.Show();
            HeadlessLayout.Flush(window);

            MiningReferenceOverlayPresentation presentation = Assert.Single(
                window.GetVisualDescendants().OfType<MiningReferenceOverlayPresentation>()
            );
            Size initial = presentation.Bounds.Size;
            Assert.True(initial.Width > 180, $"Expected natural width to ignore stale 180px override, got {initial}.");
            AssertAllVisibleTextInsidePanel(presentation);

            SetSelectedCommodities(viewModel, ExpandedCommodities);
            HeadlessLayout.Flush(window);

            Size expanded = presentation.Bounds.Size;
            Assert.True(expanded.Width > initial.Width + 50, $"Expected width expansion: {initial} -> {expanded}.");
            Assert.True(expanded.Height > initial.Height + 50, $"Expected height expansion: {initial} -> {expanded}.");
            Assert.True(
                expanded.Width > 180 && expanded.Height > 90,
                $"Expected expanded bounds {expanded} to exceed stale override 180x90."
            );
            AssertAllVisibleTextInsidePanel(presentation);

            SelectAllCommodities(viewModel);
            ((IOverlayPanelViewportAware)presentation).SetAvailableHeight(220);
            HeadlessLayout.Flush(window);

            Assert.InRange(presentation.Bounds.Height, 1, 220.5);
            ScrollViewer scroller = Assert.Single(presentation.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.True(scroller.Viewport.Height > 0);
            Assert.True(
                scroller.Extent.Height > scroller.Viewport.Height,
                $"Expected vertical overflow for scrolling, got extent {scroller.Extent} vs viewport {scroller.Viewport}."
            );

            ((IOverlayPanelViewportAware)presentation).SetAvailableHeight(600);
            SetSelectedCommodities(viewModel, NarrowCommodity);
            HeadlessLayout.Flush(window);

            Size contracted = presentation.Bounds.Size;
            Assert.True(
                contracted.Height < expanded.Height - 50,
                $"Expected height contraction: {expanded} -> {contracted}."
            );
            Assert.InRange(Math.Abs(contracted.Height - initial.Height), 0, 1);
            Assert.True(
                contracted.Width < expanded.Width - 50,
                $"Expected width contraction: {expanded} -> {contracted}."
            );
            Assert.InRange(Math.Abs(contracted.Width - initial.Width), 0, 1);
            AssertAllVisibleTextInsidePanel(presentation);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Hosted Mining Ref preserves its saved placement anchors as commodities are added and removed.</summary>
    [AvaloniaTheory]
    [InlineData(LegacyHorizontalAnchor.Right, LegacyVerticalAnchor.Top)]
    [InlineData(LegacyHorizontalAnchor.Left, LegacyVerticalAnchor.Top)]
    [InlineData(LegacyHorizontalAnchor.Right, LegacyVerticalAnchor.Bottom)]
    [InlineData(LegacyHorizontalAnchor.Center, LegacyVerticalAnchor.Middle)]
    public void HostedMiningReferenceFollowsSavedAnchorsAcrossRowChanges(
        LegacyHorizontalAnchor horizontal,
        LegacyVerticalAnchor vertical
    )
    {
        using var directory = new TemporaryDirectory();
        using MineMapViewModel viewModel = CreateViewModel(directory.Path, NarrowCommodity);
        var placement = new LegacyOverlayPlacement(
            horizontal,
            horizontal == LegacyHorizontalAnchor.Center ? 0 : 24,
            vertical,
            vertical == LegacyVerticalAnchor.Middle ? 0 : 40,
            1,
            SizeOverride: new(180, 90)
        );
        var layout = new LegacyOverlayLayout(
            new Dictionary<string, LegacyOverlayPlacement> { [PlotterName] = placement },
            null,
            null
        );
        using var host = new HostedOverlayTestHarness(new OverlayWindowRegistry(), overlayLayout: layout);
        host.GameWindow = host.GameWindow with { ClientBounds = new PixelRect(0, 0, 1280, 720) };
        using var coordinator = new MineMapOverlayCoordinator(viewModel, host.Session);

        MiningReferenceOverlayWindow window = Assert.Single(
            host.PreparedWindows.OfType<MiningReferenceOverlayWindow>()
        );
        Settle(window, host);
        PixelSize initial = OverlayWindowMetrics.GetPixelSize(new(window, PlotterName));
        PixelPoint initialPosition = window.Position;
        Assert.Equal(layout.GetPosition(PlotterName, host.GameWindow.ClientBounds, initial), initialPosition);

        SetSelectedCommodities(viewModel, ExpandedCommodities);
        Settle(window, host);
        PixelSize expanded = OverlayWindowMetrics.GetPixelSize(new(window, PlotterName));
        Assert.True(expanded.Width > initial.Width + 50, $"Expected hosted width growth: {initial} -> {expanded}.");
        Assert.True(expanded.Height > initial.Height + 50, $"Expected hosted height growth: {initial} -> {expanded}.");
        Assert.Equal(layout.GetPosition(PlotterName, host.GameWindow.ClientBounds, expanded), window.Position);
        if (horizontal == LegacyHorizontalAnchor.Right)
        {
            Assert.Equal(initialPosition.X + initial.Width, window.Position.X + expanded.Width);
        }

        SetSelectedCommodities(viewModel, NarrowCommodity);
        Settle(window, host);
        PixelSize contracted = OverlayWindowMetrics.GetPixelSize(new(window, PlotterName));
        Assert.InRange(Math.Abs(contracted.Width - initial.Width), 0, 1);
        Assert.InRange(Math.Abs(contracted.Height - initial.Height), 0, 1);
        Assert.Equal(layout.GetPosition(PlotterName, host.GameWindow.ClientBounds, contracted), window.Position);
        Assert.Equal(placement, layout.Placements[PlotterName]);
    }

    /// <summary>Hosted Mining Ref caps its height to a compact game viewport and enables vertical scrolling.</summary>
    [AvaloniaFact]
    public void HostedMiningReferenceCapsHeightToGameViewportAndScrolls()
    {
        using var directory = new TemporaryDirectory();
        using MineMapViewModel viewModel = CreateViewModel(directory.Path);
        SelectAllCommodities(viewModel);
        using var host = new HostedOverlayTestHarness(new OverlayWindowRegistry());
        host.GameWindow = host.GameWindow with { ClientBounds = new PixelRect(0, 0, 1280, 320) };
        using var coordinator = new MineMapOverlayCoordinator(viewModel, host.Session);

        MiningReferenceOverlayWindow window = Assert.Single(
            host.PreparedWindows.OfType<MiningReferenceOverlayWindow>()
        );
        Settle(window, host);
        PixelSize size = OverlayWindowMetrics.GetPixelSize(new(window, PlotterName));
        Assert.InRange(size.Height, 1, 320);

        ScrollViewer scroller = Assert.Single(window.GetVisualDescendants().OfType<ScrollViewer>());
        Assert.True(scroller.Viewport.Height > 0);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        scroller.Offset = new Vector(0, scroller.Extent.Height);
        Settle(window, host);
        Assert.True(scroller.Offset.Y > 0);
    }

    private static MineMapViewModel CreateViewModel(string directory, params string[] selectedCommodities)
    {
        var store = new MineMapSettingsStore(Path.Combine(directory, "ui-settings.json"));
        var viewModel = new MineMapViewModel(directory, store, _ => { });
        SetSelectedCommodities(viewModel, selectedCommodities);
        return viewModel;
    }

    private static void SetSelectedCommodities(MineMapViewModel viewModel, params string[] selectedCommodities)
    {
        HashSet<string> selected = selectedCommodities.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (SurfaceMiningCommodityRowViewModel row in viewModel.HotspotRows)
        {
            row.IsInOverlay = selected.Contains(row.Name);
        }
    }

    private static void SelectAllCommodities(MineMapViewModel viewModel)
    {
        foreach (SurfaceMiningCommodityRowViewModel row in viewModel.HotspotRows)
        {
            row.IsInOverlay = true;
        }
    }

    private static void Settle(Window window, HostedOverlayTestHarness host)
    {
        HeadlessLayout.Flush(window);
        host.Tick();
        HeadlessLayout.Flush(window);
    }

    private static void AssertAllVisibleTextInsidePanel(Control presentation)
    {
        TextBlock[] texts = presentation
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text))
            .ToArray();
        Assert.NotEmpty(texts);
        foreach (TextBlock text in texts)
        {
            Point topLeft = Assert.IsType<Point>(text.TranslatePoint(default, presentation));
            Point bottomRight = Assert.IsType<Point>(
                text.TranslatePoint(new Point(text.Bounds.Width, text.Bounds.Height), presentation)
            );
            Assert.True(
                text.TextLayout.WidthIncludingTrailingWhitespace <= text.Bounds.Width + 1,
                $"Text '{text.Text}' layout width {text.TextLayout.WidthIncludingTrailingWhitespace} exceeds bounds {text.Bounds.Width}."
            );
            Assert.True(
                topLeft.X >= -1 && bottomRight.X <= presentation.Bounds.Width + 1,
                $"Text '{text.Text}' horizontally clipped: [{topLeft.X}, {bottomRight.X}] vs {presentation.Bounds.Width}."
            );
            Assert.True(
                topLeft.Y >= -1 && bottomRight.Y <= presentation.Bounds.Height + 1,
                $"Text '{text.Text}' vertically clipped: [{topLeft.Y}, {bottomRight.Y}] vs {presentation.Bounds.Height}."
            );
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "SrvSurvey-MiningRef-Sizing-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
