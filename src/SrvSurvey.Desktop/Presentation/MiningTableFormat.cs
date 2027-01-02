using System.Globalization;
using Avalonia.Data.Converters;
using SrvSurvey.Core.Mining;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Presentation;

public sealed record MiningCommodityMark(string Commodity, string Detail);

/// <summary>Formats the values and widths that mining tables share.</summary>
public static class MiningTableFormat
{
    /// <summary>Fills the viewport until the table would be too narrow to read, then lets it scroll.</summary>
    public static FuncValueConverter<double, string, double> Width { get; } =
        new(
            (viewport, minimum) =>
                Math.Max(
                    viewport,
                    double.TryParse(minimum, NumberStyles.Float, CultureInfo.InvariantCulture, out double limit)
                        ? limit
                        : 0
                )
        );

    /// <summary>A core-only find has no measured percentage.</summary>
    public static FuncValueConverter<double, string> Percentage { get; } =
        new(value => value > 0 ? value.ToString("0.0", CultureInfo.CurrentCulture) + "%" : "—");

    /// <summary>Imported reports can span more than a day, so hours do not wrap at 24.</summary>
    public static FuncValueConverter<TimeSpan, string> ActiveTime { get; } =
        new(value => $"{(int)value.TotalHours:00}:{value.Minutes:00}");

    /// <summary>Journal and market times are stored in UTC.</summary>
    public static FuncValueConverter<DateTimeOffset?, string, string> LocalTime { get; } =
        new((value, format) => value?.ToLocalTime().ToString(format ?? "g", CultureInfo.CurrentCulture) ?? "");

    public static FuncValueConverter<string?, string> RingIcon { get; } =
        new(type => MeritSystemRowViewModel.RingTypeKind(RingMiningCatalog.Find(type ?? "")?.RingType ?? ""));

    public static FuncValueConverter<string?, string> ReserveIcon { get; } =
        new(reserve => MeritSystemRowViewModel.ReserveKind(reserve?.Trim() ?? ""));

    /// <summary>Hotspot counts for a ring, or mineral content for a prospected asteroid.</summary>
    public static FuncValueConverter<object?, IReadOnlyList<MiningCommodityMark>> CommodityMarks { get; } =
        new(value =>
            value switch
            {
                MiningRing ring =>
                [
                    .. ring.RankedHotspots.Select(hotspot => new MiningCommodityMark(hotspot.Key, $"×{hotspot.Value}")),
                ],
                MiningProspect prospect =>
                [
                    .. prospect.Materials.Select(material => new MiningCommodityMark(
                        material.Name,
                        material.Percentage.ToString("0.0", CultureInfo.CurrentCulture) + "%"
                    )),
                ],
                _ => [],
            }
        );
}
