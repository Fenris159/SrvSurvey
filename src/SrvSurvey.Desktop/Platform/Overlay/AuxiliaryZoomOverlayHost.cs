using Avalonia.Controls;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Manages an interactive auxiliary zoom-control window anchored to a hosted passive overlay window.</summary>
internal sealed class AuxiliaryZoomOverlayHost : IDisposable
{
    private readonly OverlayPresentationSession presentationSession;
    private readonly HostedOverlayWindow hostWindow;
    private readonly IOverlayPlatformService zoomPlatform;
    private readonly string plotterName;
    private readonly Func<Window> createWindow;
    private readonly Action<Window, Window> positionWindow;
    private readonly bool showOwnedByHost;
    private Window? zoomWindow;
    private bool unavailable;
    private bool disposed;

    public AuxiliaryZoomOverlayHost(
        OverlayPresentationSession presentationSession,
        HostedOverlayWindow hostWindow,
        string plotterName,
        Func<Window> createWindow,
        Action<Window, Window> positionWindow,
        bool showOwnedByHost
    )
    {
        this.presentationSession = presentationSession ?? throw new ArgumentNullException(nameof(presentationSession));
        this.hostWindow = hostWindow ?? throw new ArgumentNullException(nameof(hostWindow));
        ArgumentException.ThrowIfNullOrWhiteSpace(plotterName);
        this.plotterName = plotterName;
        this.createWindow = createWindow ?? throw new ArgumentNullException(nameof(createWindow));
        this.positionWindow = positionWindow ?? throw new ArgumentNullException(nameof(positionWindow));
        this.showOwnedByHost = showOwnedByHost;
        zoomPlatform = presentationSession.CreatePlatformService();
    }

    public void Synchronize()
    {
        if (
            disposed
            || presentationSession.UsesOffscreenVrPresentation
            || !hostWindow.IsVisible
            || hostWindow.CurrentWindow is not { } mapWindow
            || unavailable
        )
        {
            Close();
            return;
        }

        if (zoomWindow is not null)
        {
            positionWindow(zoomWindow, mapWindow);
            return;
        }

        Window overlay = createWindow();
        OverlayThemeResources.Apply(overlay);
        overlay.Opened += OnWindowOpened;
        overlay.Closed += OnWindowClosed;
        zoomWindow = overlay;
        // Registration synchronously raises window changes and can reenter Synchronize.
        presentationSession.ConfigureAuxiliaryWindow(overlay, plotterName);
        if (!ReferenceEquals(zoomWindow, overlay))
        {
            return;
        }
        if (showOwnedByHost)
        {
            overlay.Show(mapWindow);
        }
        else
        {
            overlay.Show();
        }
    }

    public void Close()
    {
        Window? closing = zoomWindow;
        if (closing is null)
        {
            return;
        }

        zoomWindow = null;
        closing.Opened -= OnWindowOpened;
        closing.Closed -= OnWindowClosed;
        closing.Close();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Close();
        zoomPlatform.Dispose();
    }

    private void OnWindowOpened(object? sender, EventArgs eventArgs)
    {
        if (
            sender is not Window opened
            || !ReferenceEquals(zoomWindow, opened)
            || hostWindow.CurrentWindow is not { } mapWindow
        )
        {
            return;
        }

        positionWindow(opened, mapWindow);
        OverlayPreparationResult preparation = zoomPlatform.PreparePassiveWindow(opened);
        if (!preparation.IsClickThrough)
        {
            unavailable = true;
            Close();
            return;
        }

        OverlayInteractionResult interaction = zoomPlatform.SetInteractive(opened, interactive: true);
        if (!interaction.IsPrepared || !interaction.IsInteractive)
        {
            unavailable = true;
            Close();
        }
    }

    private void OnWindowClosed(object? sender, EventArgs eventArgs)
    {
        if (sender is Window closed && ReferenceEquals(zoomWindow, closed))
        {
            zoomWindow = null;
        }
    }
}
