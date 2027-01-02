using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SrvSurvey.Core.Mining;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Controls;

/// <summary>The coloured three-letter tag for a mined commodity, with its full name on hover.</summary>
public sealed class CommodityBadge : Border
{
    public static readonly StyledProperty<string?> CommodityProperty = AvaloniaProperty.Register<
        CommodityBadge,
        string?
    >(nameof(Commodity));

    private readonly TextBlock code = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        FontFamily = FontFamily.Parse("monospace"),
        FontSize = 12,
        TextWrapping = TextWrapping.NoWrap,
    };

    public CommodityBadge()
    {
        Width = 40;
        Height = 20;
        VerticalAlignment = VerticalAlignment.Center;
        LocalizationBehavior.SetEnabled(code, false);
        Child = code;
    }

    public string? Commodity
    {
        get => GetValue(CommodityProperty);
        set => SetValue(CommodityProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != CommodityProperty)
        {
            return;
        }

        string name = MiningCommodityName.Canonical(Commodity ?? string.Empty);
        code.Text = name.Length == 0 ? string.Empty : MiningCommodityCode.Abbreviate(name);
        string color = SurfaceMaterialBadgePalette.ColorHexFor(code.Text);
        Background = new SolidColorBrush(Color.Parse(color));
        code.Foreground = new SolidColorBrush(Color.Parse(SurfaceMaterialBadgePalette.ForegroundFor(color)));
        ToolTip.SetTip(this, name);
    }
}
