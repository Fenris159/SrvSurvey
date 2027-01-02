using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SrvSurvey.Desktop.Controls;

/// <summary>Rules off the columns of its parent grid, so a table row needs no border around each cell.</summary>
public sealed class TableRules : Control
{
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<TableRules, IBrush?>(
        nameof(Stroke)
    );

    static TableRules()
    {
        AffectsRender<TableRules>(StrokeProperty);
    }

    public TableRules()
    {
        IsHitTestVisible = false;
        Grid.SetColumnSpan(this, int.MaxValue);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Stroke is not { } stroke || Parent is not Grid grid)
        {
            return;
        }

        double right = 0;
        foreach (ColumnDefinition column in grid.ColumnDefinitions.SkipLast(1))
        {
            right += column.ActualWidth;
            context.FillRectangle(stroke, new Rect(Math.Round(right) - 1, 0, 1, Bounds.Height));
        }

        context.FillRectangle(stroke, new Rect(0, Bounds.Height - 1, Bounds.Width, 1));
    }
}
