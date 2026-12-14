using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SrvSurvey.Desktop.Platform.Overlay;

public interface IGameWindowSwitcher : IDisposable
{
    bool IsAvailable => true;

    int GetAvailableWindowCount();

    bool TryActivateCurrent();

    bool TryActivateNext();
}

public static class GameWindowSwitcher
{
    public static IGameWindowSwitcher CreateCurrent()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsGameWindowSwitcher();
        }

        if (OverlayPlatformCapabilities.DetectCurrent().UsesX11Compatibility)
        {
            return X11GameWindowSwitcher.TryCreate() ?? new UnavailableGameWindowSwitcher();
        }

        return new UnavailableGameWindowSwitcher();
    }
}

internal static class GameWindowCycle
{
    public static nint SelectCurrent(IReadOnlyList<nint> windows, nint activeWindow, nint previousWindow)
    {
        if (windows.Count == 0)
        {
            return nint.Zero;
        }

        if (IndexOf(windows, activeWindow) >= 0)
        {
            return activeWindow;
        }

        return IndexOf(windows, previousWindow) >= 0 ? previousWindow : windows[0];
    }

    public static nint SelectNext(IReadOnlyList<nint> windows, nint activeWindow, nint previousWindow)
    {
        if (windows.Count == 0)
        {
            return nint.Zero;
        }

        int currentIndex = IndexOf(windows, activeWindow);
        if (currentIndex < 0)
        {
            currentIndex = IndexOf(windows, previousWindow);
        }

        return windows[(currentIndex + 1) % windows.Count];
    }

    private static int IndexOf(IReadOnlyList<nint> windows, nint value)
    {
        if (value == nint.Zero)
        {
            return -1;
        }

        for (int index = 0; index < windows.Count; index++)
        {
            if (windows[index] == value)
            {
                return index;
            }
        }

        return -1;
    }
}

internal sealed class UnavailableGameWindowSwitcher : IGameWindowSwitcher
{
    public bool IsAvailable => false;

    public int GetAvailableWindowCount() => 0;

    public bool TryActivateCurrent() => false;

    public bool TryActivateNext() => false;

    public void Dispose() { }
}

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsGameWindowSwitcher : IGameWindowSwitcher
{
    private nint previousWindow;

    public int GetAvailableWindowCount()
    {
        try
        {
            return GetCandidateWindows().Length;
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or NotSupportedException or Win32Exception)
        {
            return 0;
        }
    }

    public bool TryActivateCurrent()
    {
        return TryActivate(activateNext: false);
    }

    public bool TryActivateNext()
    {
        return TryActivate(activateNext: true);
    }

    private bool TryActivate(bool activateNext)
    {
        try
        {
            nint[] handles = GetCandidateWindows();
            nint target = activateNext
                ? GameWindowCycle.SelectNext(handles, GetForegroundWindow(), previousWindow)
                : GameWindowCycle.SelectCurrent(handles, GetForegroundWindow(), previousWindow);
            if (target == nint.Zero)
            {
                return false;
            }

            if (IsIconic(target))
            {
                _ = ShowWindow(target, 9);
            }

            if (!SetForegroundWindow(target))
            {
                return false;
            }

            previousWindow = target;
            return true;
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or NotSupportedException or Win32Exception)
        {
            return false;
        }
    }

    private static nint[] GetCandidateWindows()
    {
        using var currentProcess = Process.GetCurrentProcess();
        int currentSession = currentProcess.SessionId;
        var windows = new List<(int ProcessId, nint Handle)>();
        foreach (Process process in Process.GetProcessesByName(EliteGameWindowIdentity.WindowsProcessName))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == currentSession && process.MainWindowHandle != nint.Zero)
                    {
                        windows.Add((process.Id, process.MainWindowHandle));
                    }
                }
                catch (Exception exception)
                    when (exception is InvalidOperationException or NotSupportedException or Win32Exception)
                {
                    // Elite can exit while its process details are read.
                }
            }
        }

        return windows.OrderBy(window => window.ProcessId).Select(window => window.Handle).ToArray();
    }

    public void Dispose() { }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);
}

internal sealed class X11GameWindowSwitcher : IGameWindowSwitcher
{
    private const int RevertToParent = 2;
    private readonly Lock gate = new();
    private nint display;
    private readonly nuint rootWindow;
    private readonly nuint activeWindowAtom;
    private readonly nuint clientListAtom;
    private readonly nuint clientListStackingAtom;
    private nuint previousWindow;

    private X11GameWindowSwitcher(nint display)
    {
        this.display = display;
        rootWindow = X11Native.XDefaultRootWindow(display);
        activeWindowAtom = X11WindowQuery.GetAtom(display, "_NET_ACTIVE_WINDOW");
        clientListAtom = X11WindowQuery.GetAtom(display, "_NET_CLIENT_LIST");
        clientListStackingAtom = X11WindowQuery.GetAtom(display, "_NET_CLIENT_LIST_STACKING");
    }

    public static IGameWindowSwitcher? TryCreate()
    {
        nint display = X11WindowQuery.TryOpenDisplay(displayName: null, out _);
        return display == nint.Zero ? null : new X11GameWindowSwitcher(display);
    }

    public bool TryActivateNext()
    {
        lock (gate)
        {
            return TryActivate(activateNext: true);
        }
    }

    public bool TryActivateCurrent()
    {
        lock (gate)
        {
            return TryActivate(activateNext: false);
        }
    }

    private bool TryActivate(bool activateNext)
    {
        if (display == nint.Zero)
        {
            return false;
        }

        nint[] candidates = GetCandidateWindows();
        nint active = unchecked((nint)X11WindowQuery.ReadSingleWindow(display, activeWindowAtom, rootWindow));
        nint target = activateNext
            ? GameWindowCycle.SelectNext(candidates, active, unchecked((nint)previousWindow))
            : GameWindowCycle.SelectCurrent(candidates, active, unchecked((nint)previousWindow));
        if (target == nint.Zero)
        {
            return false;
        }

        nuint targetWindow = unchecked((nuint)target);
        _ = X11Native.XMapRaised(display, targetWindow);
        _ = X11Native.XSetInputFocus(display, targetWindow, RevertToParent, 0);
        _ = X11Native.XFlush(display);
        previousWindow = targetWindow;
        return true;
    }

    public int GetAvailableWindowCount()
    {
        lock (gate)
        {
            return display == nint.Zero ? 0 : GetCandidateWindows().Length;
        }
    }

    private nint[] GetCandidateWindows()
    {
        nuint[] windows = X11WindowQuery.ReadProperty(display, clientListStackingAtom, rootWindow);
        if (windows.Length == 0)
        {
            windows = X11WindowQuery.ReadProperty(display, clientListAtom, rootWindow);
        }

        return windows
            .Where(window => X11WindowQuery.IsEliteWindow(display, window))
            .Where(IsViewable)
            .Select(window => unchecked((nint)window))
            .ToArray();
    }

    public void Dispose()
    {
        lock (gate)
        {
            nint currentDisplay = display;
            display = nint.Zero;
            X11WindowQuery.CloseDisplay(currentDisplay, recoverTransientDisplay: false);
        }
    }

    private bool IsViewable(nuint window)
    {
        return X11Native.XGetWindowAttributes(display, window, out X11Native.XWindowAttributes attributes) != 0
            && attributes.MapState == X11Native.IsViewable;
    }
}
