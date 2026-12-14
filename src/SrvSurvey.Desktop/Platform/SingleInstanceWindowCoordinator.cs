using Avalonia.Controls;

namespace SrvSurvey.Desktop.Platform;

/// <summary>Manages the single-instance show, activate, restore, and close lifetime for an owned tool window.</summary>
internal sealed class SingleInstanceWindowCoordinator<TWindow>(
    Window owner,
    Action<TWindow>? onWindowCreated = null,
    Action<TWindow>? onWindowClosed = null
) : IDisposable
    where TWindow : Window
{
    private readonly Window owner = owner ?? throw new ArgumentNullException(nameof(owner));
    private TWindow? window;
    private bool isOpening;
    private bool disposed;

    public TWindow? CurrentWindow => window;

    public bool IsVisible => window is not null;

    public bool TryActivateExisting(bool restoreIfMinimized = false)
    {
        if (disposed || window is null)
        {
            return false;
        }

        if (restoreIfMinimized && window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
        return true;
    }

    public bool ShowOrActivate(Func<TWindow> createWindow, Func<bool>? canOpen = null, bool restoreIfMinimized = false)
    {
        if (disposed || (canOpen is not null && !canOpen()))
        {
            return false;
        }

        if (TryActivateExisting(restoreIfMinimized))
        {
            return true;
        }

        Open(createWindow());
        return true;
    }

    public async Task<bool> ShowOrActivateAsync(
        Func<TWindow> createWindow,
        Func<bool>? canOpen = null,
        Func<Task<bool>>? prepareAsync = null,
        bool guardConcurrentOpen = false
    )
    {
        if (disposed || (canOpen is not null && !canOpen()))
        {
            return false;
        }

        if (TryActivateExisting())
        {
            return true;
        }

        if (guardConcurrentOpen && isOpening)
        {
            return true;
        }

        isOpening = true;
        try
        {
            if (prepareAsync is not null && !await prepareAsync())
            {
                return false;
            }

            if (disposed)
            {
                return false;
            }

            Open(createWindow());
            return true;
        }
        finally
        {
            isOpening = false;
        }
    }

    public void Open(TWindow instance)
    {
        onWindowCreated?.Invoke(instance);
        instance.Closed += OnWindowClosed;
        window = instance;
        instance.Show(owner);
    }

    public void Close()
    {
        TWindow? closing = window;
        if (closing is null)
        {
            return;
        }

        window = null;
        closing.Closed -= OnWindowClosed;
        onWindowClosed?.Invoke(closing);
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
    }

    private void OnWindowClosed(object? sender, EventArgs eventArgs)
    {
        if (sender is TWindow closed)
        {
            closed.Closed -= OnWindowClosed;
            if (ReferenceEquals(window, closed))
            {
                window = null;
            }

            onWindowClosed?.Invoke(closed);
        }
    }
}
