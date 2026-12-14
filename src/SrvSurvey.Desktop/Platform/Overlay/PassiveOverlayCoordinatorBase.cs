using System.ComponentModel;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Shares suppression, hosted window lifetime, property subscription, and disposal across passive overlay coordinators.</summary>
public abstract class PassiveOverlayCoordinatorBase : ISuppressibleOverlayCoordinator
{
    private readonly List<(HostedOverlayWindow Window, bool ForwardVisibility)> hostedWindows = [];
    private readonly List<(INotifyPropertyChanged Source, PropertyChangedEventHandler Handler)> propertySubscriptions =
    [];
    private readonly List<Action> cleanupActions = [];
    private bool isSuppressed;
    private bool disposed;

    private protected PassiveOverlayCoordinatorBase() { }

    public bool IsSuppressed => isSuppressed;

    protected bool IsDisposed => disposed;

    public void SetSuppressed(bool suppressed)
    {
        if (disposed || isSuppressed == suppressed)
        {
            return;
        }

        isSuppressed = suppressed;
        OnSuppressionChanged();
        SynchronizeIntent();
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposed || !disposing)
        {
            return;
        }

        disposed = true;
        foreach ((INotifyPropertyChanged source, PropertyChangedEventHandler handler) in propertySubscriptions)
        {
            source.PropertyChanged -= handler;
        }

        propertySubscriptions.Clear();

        for (int index = hostedWindows.Count - 1; index >= 0; index--)
        {
            (HostedOverlayWindow window, bool forwardVisibility) = hostedWindows[index];
            if (forwardVisibility)
            {
                window.VisibilityChanged -= OnHostedVisibilityChanged;
            }
        }

        OnDisposing();

        foreach ((HostedOverlayWindow window, _) in hostedWindows)
        {
            window.Dispose();
        }

        hostedWindows.Clear();

        foreach (Action cleanup in cleanupActions)
        {
            cleanup();
        }

        cleanupActions.Clear();
    }

    private protected HostedOverlayWindow HostWindow(
        OverlayPresentationSession presentationSession,
        PassiveOverlayWindowDefinition definition,
        bool forwardVisibility = false
    )
    {
        HostedOverlayWindow window = presentationSession.HostPassiveWindow(definition);
        if (forwardVisibility)
        {
            window.VisibilityChanged += OnHostedVisibilityChanged;
        }

        hostedWindows.Add((window, forwardVisibility));
        return window;
    }

    private protected void ObserveProperties(INotifyPropertyChanged source, Func<string?, bool> matches)
    {
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (matches(args.PropertyName))
            {
                SynchronizeIntent();
            }
        };
        source.PropertyChanged += handler;
        propertySubscriptions.Add((source, handler));
    }

    private protected void ObserveProperty(INotifyPropertyChanged source, string propertyName) =>
        ObserveProperties(source, name => name == propertyName);

    private protected void RegisterCleanup(Action cleanup) => cleanupActions.Add(cleanup);

    private protected void SynchronizeIntent()
    {
        if (disposed)
        {
            return;
        }

        SynchronizeIntentCore();
    }

    protected abstract void SynchronizeIntentCore();

    protected virtual void OnSuppressionChanged() { }

    protected virtual void OnHostedVisibilityChanged(object? sender, EventArgs eventArgs) { }

    protected virtual void OnDisposing() { }
}
