using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Mining;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Presentation;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class MiningTablePresentationTests
{
    [Theory]
    [InlineData(900, "600", 900)]
    [InlineData(400, "600", 600)]
    [InlineData(400, "wide", 400)]
    public void TablesFillTheirSpaceUntilTheyReachTheirReadableWidth(double viewport, string minimum, double expected)
    {
        Assert.Equal(expected, Convert(MiningTableFormat.Width, viewport, minimum));
    }

    [Fact]
    public void ValuesAreFormattedForReading()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            DateTimeOffset time = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

            Assert.Equal("42.5%", Convert(MiningTableFormat.Percentage, 42.5));
            Assert.Equal("—", Convert(MiningTableFormat.Percentage, 0d));
            Assert.Equal(
                time.ToLocalTime().ToString("g", CultureInfo.InvariantCulture),
                Convert(MiningTableFormat.LocalTime, time)
            );
            Assert.Equal(
                time.ToLocalTime().ToString("T", CultureInfo.InvariantCulture),
                Convert(MiningTableFormat.LocalTime, time, "T")
            );
            Assert.Equal("", Convert(MiningTableFormat.LocalTime, null));
            Assert.Equal("01:25", Convert(MiningTableFormat.ActiveTime, new TimeSpan(1, 25, 40)));
            Assert.Equal("26:05", Convert(MiningTableFormat.ActiveTime, new TimeSpan(26, 5, 0)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("Metal Rich", "RingMetalRich")]
    [InlineData("Icy", "RingIcy")]
    [InlineData("Unknown", "")]
    [InlineData(null, "")]
    public void RingTypesHaveTheirOwnIcon(string? ringType, string expected)
    {
        Assert.Equal(expected, Convert(MiningTableFormat.RingIcon, ringType));
    }

    [Theory]
    [InlineData("Pristine ", "ReservePristine")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ReserveLevelsHaveTheirOwnIcon(string? reserve, string expected)
    {
        Assert.Equal(expected, Convert(MiningTableFormat.ReserveIcon, reserve));
    }

    [Fact]
    public void CommodityMarksListHotspotsByCountAndProspectsByContent()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var ring = new MiningRing
            {
                Hotspots = new() { ["Painite"] = 1, ["Platinum"] = 3 },
            };
            var prospect = new MiningProspect(
                DateTimeOffset.UnixEpoch,
                [new MiningMaterial("Osmium", 11), new MiningMaterial("Gold", 7.25)],
                "",
                "High"
            );

            Assert.Equal(
                [new MiningCommodityMark("Platinum", "×3"), new MiningCommodityMark("Painite", "×1")],
                Marks(ring)
            );
            Assert.Equal(
                [new MiningCommodityMark("Osmium", "11.0%"), new MiningCommodityMark("Gold", "7.3%")],
                Marks(prospect)
            );
            Assert.Empty(Marks(null));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void HotspotsSortByTheLeadingMineralAndThenItsCount()
    {
        MiningRing[] rings =
        [
            Ring(("Platinum", 10)),
            Ring(("Platinum", 1)),
            Ring(("Alexandrite", 1), ("Platinum", 3)),
            Ring(("Painite", 2)),
        ];
        var sorter = new WorkspaceTableSorter(nameof(MiningRing.HotspotSortKey));

        Assert.Equal([rings[3], rings[1], rings[2], rings[0]], sorter.Apply(rings));
        sorter.Toggle(nameof(MiningRing.HotspotSortKey));
        Assert.Equal([rings[0], rings[2], rings[1], rings[3]], sorter.Apply(rings));

        static MiningRing Ring(params (string Mineral, int Count)[] hotspots) =>
            new() { Hotspots = hotspots.ToDictionary(spot => spot.Mineral, spot => spot.Count) };
    }

    [AvaloniaFact]
    public void SortHeadingsShowTheDirectionOfTheirOwnColumnOnly()
    {
        var heading = new SortHeader { Text = "System", CommandParameter = "System" };
        (TextBlock label, TextBlock arrow) = HeadingTexts(heading);

        Assert.Equal("System", label.Text);
        Assert.Equal("System", AutomationProperties.GetName(heading));
        Assert.False(arrow.IsVisible);

        heading.Indicators = new(column => column == "System" ? "↑" : "");
        Assert.Equal("↑", arrow.Text);
        Assert.True(arrow.IsVisible);

        heading.Indicators = new(column => column == "Ring" ? "↑" : "");
        Assert.False(arrow.IsVisible);
    }

    [AvaloniaFact]
    public void ALongHeadingLeavesRoomForItsSortArrow()
    {
        var heading = new SortHeader
        {
            Text = "A heading that is far too long for its column",
            CommandParameter = "System",
            Indicators = new(_ => "↓"),
            Width = 80,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var window = new Window
        {
            Content = heading,
            Width = 300,
            Height = 60,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            (TextBlock label, TextBlock arrow) = HeadingTexts(heading);

            Assert.True(arrow.Bounds.Width > 0);
            Assert.InRange(arrow.Bounds.Right, 0, heading.Bounds.Width);
            Assert.InRange(label.Bounds.Right, 0, arrow.Bounds.Left);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EverySortHeadingNamesAColumnThatItsTableCanSort()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        var view = new MiningView { DataContext = model };
        MiningSearchView search = view.FindControl<MiningSearchView>("SearchPane")!;
        (Control Owner, string Header, Type Row)[] tables =
        [
            (view, "MaterialsHeader", typeof(MiningMaterialSummary)),
            (view, "CargoHeader", typeof(CargoItem)),
            (view, "EngineeringMaterialsHeader", typeof(MiningCollectionEntry)),
            (view, "ProspectsHeader", typeof(MiningProspect)),
            (view, "NoticesHeader", typeof(MiningNotice)),
            (view, "HistoryHeader", typeof(MiningSession)),
            (view, "LocalRingsHeader", typeof(MiningRing)),
            (search, "RingResultsHeader", typeof(MiningRing)),
            (search, "MarketResultsHeader", typeof(MiningMarketResult)),
            (search, "TraderResultsHeader", typeof(MiningMarketResult)),
            (search, "PlatinumResultsHeader", typeof(PlatinumSpotRowViewModel)),
        ];

        foreach ((Control owner, string header, Type row) in tables)
        {
            SortHeader[] headings = owner
                .FindControl<Grid>(header)!
                .GetLogicalDescendants()
                .OfType<SortHeader>()
                .ToArray();
            Assert.NotEmpty(headings);
            Assert.All(
                headings,
                heading =>
                {
                    string column = Assert.IsType<string>(heading.CommandParameter);
                    // The market table formats this column itself: demand or stock, whichever it shows.
                    bool isVolume = header == "MarketResultsHeader" && column == "Volume";
                    Assert.True(isVolume || row.GetProperty(column) is not null, $"{header}: {heading.Text}");
                }
            );
        }
    }

    [AvaloniaFact]
    public async Task MarketColumnsFollowTheResultsAndEverySearchPageCanBeTurned()
    {
        using var http = new HttpClient(new MiningMarketTableTests.MarketHandler());
        using MiningSearchViewModel model = MiningMarketTableTests.CreateModel(http);
        var view = new MiningSearchView { DataContext = model };
        var window = new Window
        {
            Content = view,
            Width = 940,
            Height = 1000,
        };
        try
        {
            model.Destination = 1;
            await model.SearchAllMarketsAsync();
            model.TradeMode = "Buy supplies";
            window.Show();
            HeadlessLayout.Flush(window);
            Assert.Equal(["Demand"], VolumeHeadings());
            Assert.Contains("30 t", ShownTexts());
            Assert.DoesNotContain("3 t", ShownTexts());

            await model.SearchAllMarketsAsync();
            HeadlessLayout.Flush(window);
            Assert.Equal(["Stock"], VolumeHeadings());
            Assert.Contains("3 t", ShownTexts());
            Assert.DoesNotContain("30 t", ShownTexts());

            model.PageNumber = 4;
            Assert.All(
                Enumerable.Range(0, 4),
                destination =>
                {
                    model.Destination = destination;
                    HeadlessLayout.Flush(window);
                    Assert.Contains(
                        view.GetVisualDescendants().OfType<NumericUpDown>(),
                        number => number.IsEffectivelyVisible && number.Value == 4
                    );
                }
            );
        }
        finally
        {
            window.Close();
        }

        IEnumerable<string?> VolumeHeadings() =>
            view.GetVisualDescendants()
                .OfType<SortHeader>()
                .Where(heading => heading.IsEffectivelyVisible && Equals(heading.CommandParameter, "Volume"))
                .Select(heading => heading.Text);

        IEnumerable<string?> ShownTexts() =>
            view.FindControl<ListBox>("MarketResults")!
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible)
                .Select(text => text.Text);
    }

    [AvaloniaFact]
    public void CommodityBadgesKeepTheFullNameOnHover()
    {
        var badge = new CommodityBadge { Commodity = "platinum" };
        TextBlock code = Assert.IsType<TextBlock>(badge.Child);

        Assert.Equal(MiningCommodityCode.Abbreviate("Platinum"), code.Text);
        Assert.Equal("Platinum", ToolTip.GetTip(badge));

        badge.Commodity = null;
        Assert.Equal("", code.Text);
    }

    [AvaloniaFact]
    public void TableRulesSeparateColumnsAndRowsWithoutTouchingTheCells()
    {
        var rules = new TableRules { Stroke = Brushes.White };
        var unstyled = new TableRules();
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("40,60"),
            Background = Brushes.Black,
            Children = { unstyled, rules },
        };
        var window = new Window
        {
            Content = grid,
            Width = 100,
            Height = 30,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            using WriteableBitmap frame = window.CaptureRenderedFrame()!;

            Assert.Equal(Colors.White, PixelAt(frame, 39, 10));
            Assert.Equal(Colors.White, PixelAt(frame, 70, 29));
            Assert.Equal(Colors.Black, PixelAt(frame, 20, 10));
            Assert.Equal(Colors.Black, PixelAt(frame, 99, 10));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheRingTypeListFollowsTheChosenMineralAndAlwaysShowsASelection()
    {
        using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(null, _ => { });
        model.MiningWorkspace.SelectedTab = 4;
        MiningSearchViewModel search = model.MiningWorkspace.Search;
        var view = new MiningView { DataContext = model };
        var window = new Window
        {
            Content = view,
            Width = 940,
            Height = 760,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            ComboBox types = view.FindControl<MiningSearchView>("SearchPane")!.FindControl<ComboBox>("RingTypeFilter")!;
            types.SelectedItem = "Metallic";

            search.RingMineralChips.Add("Palladium");
            HeadlessLayout.Flush(window);
            Assert.Equal(["All", "Metallic"], types.Items);
            Assert.Equal("Metallic", types.SelectedItem);

            search.RingMineralChips.Add("Void Opals");
            HeadlessLayout.Flush(window);
            Assert.Equal(["All", "Icy"], types.Items);
            Assert.Equal("All", types.SelectedItem);
            Assert.Equal("All", search.RingSearchType);

            search.RingMineralChips.Add("Any");
            HeadlessLayout.Flush(window);
            Assert.Equal(MiningSearchViewModel.RingTypes, types.Items.Cast<string>());
            Assert.Equal("All", types.SelectedItem);
        }
        finally
        {
            window.Close();
        }
    }

    private static (TextBlock Label, TextBlock Arrow) HeadingTexts(SortHeader heading)
    {
        var content = (DockPanel)heading.Content!;
        return ((TextBlock)content.Children[1], (TextBlock)content.Children[0]);
    }

    private static object? Convert(IValueConverter converter, object? value, object? parameter = null) =>
        converter.Convert(value, typeof(object), parameter, CultureInfo.InvariantCulture);

    private static IReadOnlyList<MiningCommodityMark> Marks(object? value) =>
        Assert.IsType<IReadOnlyList<MiningCommodityMark>>(
            Convert(MiningTableFormat.CommodityMarks, value),
            exactMatch: false
        );

    private static Color PixelAt(WriteableBitmap frame, int x, int y)
    {
        using ILockedFramebuffer buffer = frame.Lock();
        int pixel = global::System.Runtime.InteropServices.Marshal.ReadInt32(
            buffer.Address,
            (y * buffer.RowBytes) + (x * 4)
        );
        byte first = (byte)pixel;
        byte third = (byte)(pixel >> 16);
        bool bgra = buffer.Format == PixelFormat.Bgra8888;
        return Color.FromRgb(bgra ? third : first, (byte)(pixel >> 8), bgra ? first : third);
    }
}
