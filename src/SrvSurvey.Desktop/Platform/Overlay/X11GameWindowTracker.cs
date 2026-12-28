using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace SrvSurvey.Desktop.Platform.Overlay;

internal sealed class X11GameWindowTracker : IGameWindowTracker
{
    private static readonly TimeSpan NegativeDiscoveryBackoff = TimeSpan.FromSeconds(1);
    private static readonly Lock ActiveDesktopTrackerGate = new();
    private static X11GameWindowTracker? activeDesktopTracker;

    /// <summary>Samples desktop window ownership and geometry for matching verified game processes to monitors.</summary>
    internal static IReadOnlyList<GameWindowSnapshot> ReadDesktopWindows()
    {
        X11GameWindowTracker? shared;
        lock (ActiveDesktopTrackerGate)
        {
            shared = activeDesktopTracker;
        }

        if (shared is not null && shared.TryReadDesktopWindowSnapshots(out List<GameWindowSnapshot>? snapshots))
        {
            return snapshots!;
        }

        using IGameWindowTracker? tracker = TryCreate();
        return tracker is X11GameWindowTracker native && native.TryReadDesktopWindowSnapshots(out snapshots)
            ? snapshots!
            : [];
    }

    /// <summary>Reads mapped desktop clients without treating nested-display coordinates as desktop coordinates.</summary>
    private bool TryReadDesktopWindowSnapshots(out List<GameWindowSnapshot>? result)
    {
        lock (gate)
        {
            if (display == nint.Zero || HasFailedTransientDisplay())
            {
                result = null;
                return false;
            }

            nuint[] windows = ReadWindowList(clientListAtom);
            if (windows.Length == 0)
            {
                windows = X11WindowQuery.ReadRootChildren(display, rootWindow);
            }
            nuint active = X11WindowQuery.ReadSingleWindow(display, activeWindowAtom, rootWindow);
            List<GameWindowSnapshot> snapshots = [];
            foreach (nuint window in windows)
            {
                if (
                    ReadProcessId(window) is int pid
                    && TryGetBounds(window, out PixelRect bounds, out bool visible)
                    && visible
                    && !X11WindowQuery.ReadProperty(display, windowStateAtom, window).Contains(hiddenStateAtom)
                )
                {
                    snapshots.Add(
                        new GameWindowSnapshot(unchecked((nint)window), pid, bounds, visible, window == active)
                    );
                }
            }
            result = snapshots;
            return true;
        }
    }

    private readonly Lock gate = new();
    private nint display;
    private readonly nuint rootWindow;
    private readonly nuint activeWindowAtom;
    private readonly nuint clientListAtom;
    private readonly nuint clientListStackingAtom;
    private readonly nuint processIdAtom;
    private readonly nuint windowStateAtom;
    private readonly nuint hiddenStateAtom;
    private readonly bool recoverTransientDisplay;
    private nuint gameWindow;
    private nuint inspectedActiveWindow;
    private bool inspectedActiveWindowIsElite;
    private long lastNegativeDiscoveryTimestamp;
    private bool hasNegativeDiscovery;

    /// <summary>Initializes X11 atoms and recovery behavior for one display connection.</summary>
    private X11GameWindowTracker(nint display, bool recoverTransientDisplay)
    {
        this.display = display;
        this.recoverTransientDisplay = recoverTransientDisplay;
        rootWindow = X11Native.XDefaultRootWindow(display);
        activeWindowAtom = X11WindowQuery.GetAtom(display, "_NET_ACTIVE_WINDOW");
        clientListAtom = X11WindowQuery.GetAtom(display, "_NET_CLIENT_LIST");
        clientListStackingAtom = X11WindowQuery.GetAtom(display, "_NET_CLIENT_LIST_STACKING");
        processIdAtom = X11WindowQuery.GetAtom(display, "_NET_WM_PID");
        windowStateAtom = X11WindowQuery.GetAtom(display, "_NET_WM_STATE");
        hiddenStateAtom = X11WindowQuery.GetAtom(display, "_NET_WM_STATE_HIDDEN");
        if (!recoverTransientDisplay)
        {
            RegisterActiveDesktopTracker(this);
        }
    }

    /// <summary>Opens an X11 tracker, marking named transient displays for recovery.</summary>
    public static IGameWindowTracker? TryCreate(string? displayName = null)
    {
        nint display = X11WindowQuery.TryOpenDisplay(displayName, out bool recoverTransientDisplay);
        return display == nint.Zero ? null : new X11GameWindowTracker(display, recoverTransientDisplay);
    }

    /// <summary>Returns the current game window or unavailable when its X11 display fails.</summary>
    public GameWindowSnapshot GetSnapshot()
    {
        lock (gate)
        {
            if (display == nint.Zero || HasFailedTransientDisplay())
            {
                return GameWindowSnapshot.Unavailable;
            }

            nuint activeWindow = X11WindowQuery.ReadSingleWindow(display, activeWindowAtom, rootWindow);
            if (!TryResolveGameWindow(activeWindow))
            {
                return GameWindowSnapshot.Unavailable;
            }

            if (
                HasFailedTransientDisplay()
                || gameWindow == 0
                || !TryGetBounds(gameWindow, out PixelRect clientBounds, out bool isVisible)
            )
            {
                gameWindow = 0;
                return GameWindowSnapshot.Unavailable;
            }

            GameWindowSnapshot snapshot = new(
                unchecked((nint)gameWindow),
                ReadProcessId(gameWindow),
                clientBounds,
                isVisible,
                activeWindow == gameWindow
            )
            {
                DisplayBounds =
                    X11Native.XGetWindowAttributes(display, rootWindow, out X11Native.XWindowAttributes rootAttributes)
                    != 0
                        ? new PixelRect(0, 0, rootAttributes.Width, rootAttributes.Height)
                        : null,
            };
            return HasFailedTransientDisplay() ? GameWindowSnapshot.Unavailable : snapshot;
        }
    }

    private bool TryResolveGameWindow(nuint activeWindow)
    {
        if (activeWindow != 0 && activeWindow != gameWindow && activeWindow != inspectedActiveWindow)
        {
            inspectedActiveWindow = activeWindow;
            inspectedActiveWindowIsElite = X11WindowQuery.IsEliteWindow(display, activeWindow);
        }

        if (
            activeWindow != 0
            && (activeWindow == gameWindow || (activeWindow == inspectedActiveWindow && inspectedActiveWindowIsElite))
        )
        {
            gameWindow = activeWindow;
            hasNegativeDiscovery = false;
        }

        if (gameWindow != 0 && !TryGetBounds(gameWindow, out _, out _))
        {
            gameWindow = 0;
            hasNegativeDiscovery = false;
        }

        if (gameWindow != 0)
        {
            return true;
        }

        if (hasNegativeDiscovery && Stopwatch.GetElapsedTime(lastNegativeDiscoveryTimestamp) < NegativeDiscoveryBackoff)
        {
            return false;
        }

        gameWindow = FindGameWindow(activeWindow);
        if (gameWindow == 0)
        {
            hasNegativeDiscovery = true;
            lastNegativeDiscoveryTimestamp = Stopwatch.GetTimestamp();
            return false;
        }

        hasNegativeDiscovery = false;
        return true;
    }

    /// <summary>Reports whether a recoverable nested X11 display has failed.</summary>
    private bool HasFailedTransientDisplay() =>
        recoverTransientDisplay && X11TransientDisplayRecovery.HasFailed(display);

    /// <summary>Closes the X11 display and unregisters its error handling.</summary>
    public void Dispose()
    {
        if (!recoverTransientDisplay)
        {
            UnregisterActiveDesktopTracker(this);
        }

        lock (gate)
        {
            nint currentDisplay = display;
            display = nint.Zero;
            X11WindowQuery.CloseDisplay(currentDisplay, recoverTransientDisplay);
        }
    }

    private static void RegisterActiveDesktopTracker(X11GameWindowTracker tracker)
    {
        lock (ActiveDesktopTrackerGate)
        {
            activeDesktopTracker ??= tracker;
        }
    }

    private static void UnregisterActiveDesktopTracker(X11GameWindowTracker tracker)
    {
        lock (ActiveDesktopTrackerGate)
        {
            if (ReferenceEquals(activeDesktopTracker, tracker))
            {
                activeDesktopTracker = null;
            }
        }
    }

    private nuint FindGameWindow(nuint activeWindow)
    {
        nuint[] windows = ReadWindowList(clientListStackingAtom);
        if (windows.Length == 0)
        {
            windows = ReadWindowList(clientListAtom);
        }

        if (windows.Length == 0)
        {
            windows = X11WindowQuery.ReadRootChildren(display, rootWindow);
        }

        nuint firstWindow = 0;
        foreach (nuint window in windows)
        {
            if (!X11WindowQuery.IsEliteWindow(display, window))
            {
                continue;
            }

            if (window == activeWindow)
            {
                return window;
            }

            if (firstWindow == 0)
            {
                firstWindow = window;
            }
        }

        return firstWindow;
    }

    private bool TryGetBounds(nuint window, out PixelRect bounds, out bool isVisible)
    {
        bounds = default;
        isVisible = false;
        if (
            X11Native.XGetWindowAttributes(display, window, out X11Native.XWindowAttributes attributes) == 0
            || attributes.Width <= 0
            || attributes.Height <= 0
            || X11Native.XTranslateCoordinates(display, window, rootWindow, 0, 0, out int rootX, out int rootY, out _)
                == 0
        )
        {
            return false;
        }

        bounds = new PixelRect(rootX, rootY, attributes.Width, attributes.Height);
        isVisible = attributes.MapState == X11Native.IsViewable;
        return true;
    }

    private int? ReadProcessId(nuint window)
    {
        nuint[] values = X11WindowQuery.ReadProperty(display, processIdAtom, window);
        return values.Length == 0 || values[0] > int.MaxValue ? null : (int)values[0];
    }

    private nuint[] ReadWindowList(nuint atom) => X11WindowQuery.ReadProperty(display, atom, rootWindow);
}

internal static class X11TransientDisplayRecovery
{
    // Gamescope's nested X server ends with the game. Xlib exits the process on I/O failure
    // unless both its global error callback and the display's exit callback are handled.
    private static readonly Lock Gate = new();
    private static readonly HashSet<nint> RecoverableDisplays = [];
    private static readonly HashSet<nint> FailedDisplays = [];
    private static readonly XIoErrorHandler IoErrorHandler = HandleIoError;
    private static readonly XIoErrorExitHandler IoErrorExitHandler = static (display, _) =>
        X11Native.XUnlockDisplay(display);
    private static nint previousHandler;
    private static bool installed;

    /// <summary>Installs the process-wide I/O error handler and registers a transient display.</summary>
    public static void Register(nint display)
    {
        lock (Gate)
        {
            if (!installed)
            {
                nint handlerPointer = Marshal.GetFunctionPointerForDelegate(IoErrorHandler);
                previousHandler = X11Native.XSetIOErrorHandler(handlerPointer);
                installed = true;
            }

            RecoverableDisplays.Add(display);
            X11Native.XSetIOErrorExitHandler(
                display,
                Marshal.GetFunctionPointerForDelegate(IoErrorExitHandler),
                nint.Zero
            );
        }
    }

    /// <summary>Reports whether an X11 I/O error invalidated the display.</summary>
    public static bool HasFailed(nint display)
    {
        lock (Gate)
        {
            return FailedDisplays.Contains(display);
        }
    }

    /// <summary>Removes a display from transient I/O error tracking.</summary>
    public static void Unregister(nint display)
    {
        lock (Gate)
        {
            RecoverableDisplays.Remove(display);
            FailedDisplays.Remove(display);
        }
    }

    /// <summary>Records I/O failures on transient displays without letting Xlib exit the process.</summary>
    private static int HandleIoError(nint display)
    {
        lock (Gate)
        {
            if (RecoverableDisplays.Contains(display))
            {
                FailedDisplays.Add(display);
                return 0;
            }
        }

        try
        {
            return previousHandler == nint.Zero
                ? 0
                : Marshal.GetDelegateForFunctionPointer<XIoErrorHandler>(previousHandler)(display);
        }
        catch (Exception)
        {
            // Managed exceptions must never unwind through an Xlib callback.
            return 0;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XIoErrorHandler(nint display);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void XIoErrorExitHandler(nint display, nint userData);
}
