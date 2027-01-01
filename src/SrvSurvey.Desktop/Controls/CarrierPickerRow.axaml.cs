using Avalonia;
using Avalonia.Controls;

namespace SrvSurvey.Desktop.Controls;

public sealed partial class CarrierPickerRow : UserControl
{
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<CarrierPickerRow, string>(
        nameof(Label)
    );
    public static readonly StyledProperty<string?> RefreshLabelProperty = AvaloniaProperty.Register<
        CarrierPickerRow,
        string?
    >(nameof(RefreshLabel));
    public string? RefreshLabel
    {
        get => GetValue(RefreshLabelProperty);
        set => SetValue(RefreshLabelProperty, value);
    }

    public static readonly StyledProperty<long> MarketIdProperty = AvaloniaProperty.Register<CarrierPickerRow, long>(
        nameof(MarketId)
    );
    public static readonly AttachedProperty<long> DockedMarketIdProperty = AvaloniaProperty.RegisterAttached<
        CarrierPickerRow,
        Control,
        long
    >(nameof(DockedMarketId), inherits: true);

    public CarrierPickerRow() => InitializeComponent();

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public long MarketId
    {
        get => GetValue(MarketIdProperty);
        set => SetValue(MarketIdProperty, value);
    }

    public static long GetDockedMarketId(Control control) => control.GetValue(DockedMarketIdProperty);

    private long DockedMarketId => GetDockedMarketId(this);

    public static void SetDockedMarketId(Control control, long value) =>
        control.SetValue(DockedMarketIdProperty, value);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarketIdProperty || change.Property == DockedMarketIdProperty)
        {
            Docked.IsVisible = MarketId > 0 && MarketId == DockedMarketId;
        }
    }
}
