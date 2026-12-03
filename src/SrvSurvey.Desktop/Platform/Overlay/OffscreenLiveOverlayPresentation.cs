using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Reuses a live panel's content and model without mapping its desktop window.</summary>
internal sealed class OffscreenLiveOverlayPresentation(OverlayWindowRegistry registry) : IDisposable
{
    private OffscreenVrOverlayRoot? root;
    private Control? content;
    private ContentControl? presenter;

    public Window? Window { get; private set; }

    public void Open(
        PassiveOverlayWindowDefinition definition,
        OverlayPlatformCapabilities capabilities,
        LegacyOverlayLayout layout
    )
    {
        Window =
            definition.CreateWindow(capabilities)
            ?? throw new InvalidOperationException($"The {definition.PlotterName} window factory returned null.");
        OverlayThemeResources.Apply(Window, layout, definition.PlotterName, registry);
        definition.ConfigureWindow?.Invoke(Window);
        content =
            Window.Content as Control
            ?? throw new InvalidOperationException($"The {definition.PlotterName} panel has no renderable content.");
        Window.Content = null;
        presenter = new ContentControl
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        if (root is null)
        {
            root = new OffscreenVrOverlayRoot(600);
            root.Classes.Add(OverlayThemeResources.OverlayTypographyClass);
        }
        // Configure styles/resources before the first attachment captures typography baselines.
        // The callback also completes layout before synchronous publication on visibility changes.
        registry.SetPresentationVisual(
            Window,
            content,
            visible => SynchronizePresentation(visible, layout, definition.PlotterName)
        );
    }

    public bool Refresh(LegacyOverlayLayout layout, string plotterName) =>
        SynchronizePresentation(Window is not null && registry.ShouldPresent(Window), layout, plotterName);

    private bool SynchronizePresentation(bool visible, LegacyOverlayLayout layout, string plotterName)
    {
        if (Window is null || root is null || presenter is null)
        {
            return false;
        }
        RefreshResources();
        if (visible)
        {
            UpdatePresenter();
            if (root.Content is null)
            {
                root.Attach(presenter, 600);
            }
            // Scale against the actual render root and measure only after styles attach.
            OverlayThemeResources.ApplyOpacity(Window, layout, plotterName);
            UpdatePresenter();
            root.Attach(presenter, GetWidth());
        }
        else
        {
            root.Deactivate();
        }
        return visible;
    }

    public void Close()
    {
        if (Window is not { } closing)
        {
            return;
        }
        Window = null;
        registry.SetPresentationVisual(closing, null);
        root?.Deactivate();
        presenter?.Content = null;
        closing.Content = content;
        content = null;
        presenter = null;
        closing.Close();
    }

    public void Dispose()
    {
        Close();
        root?.Dispose();
    }

    private void UpdatePresenter()
    {
        if (Window is not { } window || presenter is null)
        {
            return;
        }
        presenter.DataContext = window.DataContext;
        presenter.MinWidth = window.MinWidth;
        presenter.MinHeight = window.MinHeight;
        presenter.MaxWidth = window.MaxWidth;
        presenter.MaxHeight = window.MaxHeight;
        presenter.Width = window.SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight
            ? double.NaN
            : window.Width;
        presenter.Height = window.SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight
            ? double.NaN
            : window.Height;
    }

    private double GetWidth()
    {
        if (Window!.SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight)
        {
            // Measure natural width after detaching from the source window. A finite ceiling
            // also supports focused controls whose adorners cannot measure at infinity.
            presenter!.Measure(new Size(4096, 4096));
            return Math.Clamp(presenter.DesiredSize.Width, 1, 4096);
        }
        double width = Window.Width;
        return double.IsFinite(width) && width > 0 ? width : 600;
    }

    private void RefreshResources()
    {
        root!.RequestedThemeVariant = Window!.RequestedThemeVariant;
        foreach (KeyValuePair<object, object?> resource in Window.Resources)
        {
            root.Resources[resource.Key] = resource.Value;
        }
    }
}
