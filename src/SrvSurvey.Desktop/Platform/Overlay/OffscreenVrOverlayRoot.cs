using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Controls.Embedding.Offscreen;
using Avalonia.Input;
using Avalonia.Platform.Surfaces;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Owns VR panel layout and hit-testing without creating or mapping an OS window.</summary>
internal sealed class OffscreenVrOverlayRoot : EmbeddableControlRoot
{
    private const double MaximumHeight = 4096;
    private readonly OffscreenImplementation implementation;
    private double fixedWidth;
    private bool synchronizingLayout;

    public OffscreenVrOverlayRoot(Control content, double width)
        : this(new OffscreenImplementation(), content, width) { }

    public OffscreenVrOverlayRoot(double width)
        : this(new OffscreenImplementation(), null, width) { }

    private OffscreenVrOverlayRoot(OffscreenImplementation implementation, Control? content, double width)
        : base(implementation)
    {
        this.implementation = implementation;
        fixedWidth = width;
        EnforceClientSize = false;
        Width = width;
        Content = content;
        Prepare();
        SynchronizeLayout();
        if (content is not null)
        {
            StartRendering();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double height =
            double.IsFinite(availableSize.Height) && availableSize.Height > 0
                ? Math.Min(availableSize.Height, MaximumHeight)
                : MaximumHeight;
        Size measured = base.MeasureOverride(new Size(fixedWidth, height));
        return new Size(fixedWidth, Math.Max(1, measured.Height));
    }

    public void Attach(Control content, double width)
    {
        fixedWidth = width;
        Width = width;
        Content = content;
        IsVisible = true;
        SynchronizeLayout();
        // Bitmap rendering alone does not populate Avalonia's nested-control hit-test scene.
        StartRendering();
    }

    public void Deactivate()
    {
        StopRendering();
        IsVisible = false;
        Content = null;
    }

    public void SynchronizeLayout()
    {
        if (synchronizingLayout)
        {
            return;
        }

        synchronizingLayout = true;
        try
        {
            Height = double.NaN;
            InvalidateMeasure();
            Measure(new Size(fixedWidth, MaximumHeight));
            var targetSize = new Size(fixedWidth, Math.Max(1, DesiredSize.Height));
            // Resizing the implementation also expands the compositing renderer's hit-test bounds.
            if (implementation.ClientSize != targetSize)
            {
                implementation.ClientSize = targetSize;
            }
            Height = targetSize.Height;
            Arrange(new Rect(targetSize));
            UpdateLayout();
        }
        finally
        {
            synchronizingLayout = false;
        }
    }

    // Keep Avalonia's unstable embedding dependency isolated here and revalidate on upgrades.
    // The WayVR research note records the tested package and upgrade requirements.
    private sealed class OffscreenImplementation : OffscreenTopLevelImplBase
    {
        public override IPlatformRenderSurface[] Surfaces => [];

        // These roots receive only synthesized VR pointer events. Avalonia's embedding base
        // retains a legacy mouse getter which its current layout and input path never reads.
        public override IMouseDevice MouseDevice => null!;
    }
}
