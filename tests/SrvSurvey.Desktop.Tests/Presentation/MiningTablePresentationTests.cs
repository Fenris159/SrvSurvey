using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using SrvSurvey.Core.Mining;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Presentation;
using SrvSurvey.Desktop.Tests.Infrastructure;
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

    [AvaloniaFact]
    public void SortHeadingsShowTheDirectionOfTheirOwnColumnOnly()
    {
        var heading = new SortHeader { Text = "System", CommandParameter = "System" };
        TextBlock[] texts = ((StackPanel)heading.Content!).Children.OfType<TextBlock>().ToArray();

        Assert.Equal("System", texts[0].Text);
        Assert.Equal("System", AutomationProperties.GetName(heading));
        Assert.False(texts[1].IsVisible);

        heading.Indicators = new(column => column == "System" ? "↑" : "");
        Assert.Equal("↑", texts[1].Text);
        Assert.True(texts[1].IsVisible);

        heading.Indicators = new(column => column == "Ring" ? "↑" : "");
        Assert.False(texts[1].IsVisible);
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
