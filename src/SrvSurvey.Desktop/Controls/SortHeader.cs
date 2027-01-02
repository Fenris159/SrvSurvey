using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Controls;

/// <summary>A table heading that sorts by its command parameter and shows the current direction.</summary>
public sealed class SortHeader : Button
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<SortHeader, string?>(
        nameof(Text)
    );

    public static readonly StyledProperty<WorkspaceSortIndicators?> IndicatorsProperty = AvaloniaProperty.Register<
        SortHeader,
        WorkspaceSortIndicators?
    >(nameof(Indicators));

    private readonly TextBlock label = new() { Classes = { "table-heading" } };
    private readonly TextBlock arrow = new()
    {
        Classes = { "table-heading" },
        IsVisible = false,
        Margin = new(4, 0, 0, 0),
        [DockPanel.DockProperty] = Dock.Right,
    };

    public SortHeader()
    {
        Classes.Add("link");
        // The label gives way in a narrow column, so the arrow stays readable.
        Content = new DockPanel { Children = { arrow, label } };
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public WorkspaceSortIndicators? Indicators
    {
        get => GetValue(IndicatorsProperty);
        set => SetValue(IndicatorsProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            label.Text = Text;
            AutomationProperties.SetName(this, Text);
        }
        else if (change.Property == IndicatorsProperty || change.Property == CommandParameterProperty)
        {
            arrow.Text = CommandParameter is string column ? Indicators?[column] : null;
            arrow.IsVisible = !string.IsNullOrEmpty(arrow.Text);
        }
    }
}
