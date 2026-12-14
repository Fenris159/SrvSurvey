using System.Runtime.InteropServices;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Shared X11 window-property and Elite window-identification helpers for tracker and switcher implementations.</summary>
internal static class X11WindowQuery
{
    private const int PropertyReadLength = 16_384;

    public static nint TryOpenDisplay(string? displayName, out bool recoverTransientDisplay)
    {
        recoverTransientDisplay = false;
        if (!OperatingSystem.IsLinux())
        {
            return nint.Zero;
        }

        nint display = nint.Zero;
        nint displayNamePointer = nint.Zero;
        try
        {
            X11OverlayPlatformService.EnsureErrorHandlerInstalled();
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                displayNamePointer = Marshal.StringToHGlobalAnsi(displayName);
            }

            display = X11Native.XOpenDisplay(displayNamePointer);
            if (display == nint.Zero)
            {
                return nint.Zero;
            }

            recoverTransientDisplay = !string.IsNullOrWhiteSpace(displayName);
            if (recoverTransientDisplay)
            {
                X11TransientDisplayRecovery.Register(display);
            }

            X11OverlayPlatformService.RegisterErrorHandledDisplay(display);
            return display;
        }
        catch (Exception exception)
            when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            CloseDisplay(display, recoverTransientDisplay);
            recoverTransientDisplay = false;
            return nint.Zero;
        }
        finally
        {
            Marshal.FreeHGlobal(displayNamePointer);
        }
    }

    public static void CloseDisplay(nint display, bool recoverTransientDisplay)
    {
        if (display == nint.Zero)
        {
            return;
        }

        try
        {
            _ = X11Native.XCloseDisplay(display);
        }
        finally
        {
            X11OverlayPlatformService.UnregisterErrorHandledDisplay(display);
            if (recoverTransientDisplay)
            {
                X11TransientDisplayRecovery.Unregister(display);
            }
        }
    }

    public static nuint GetAtom(nint display, string name) => X11Native.XInternAtom(display, name, onlyIfExists: 0);

    public static bool IsEliteWindow(nint display, nuint window)
    {
        string? resourceName = null;
        string? resourceClass = null;
        if (X11Native.XGetClassHint(display, window, out X11Native.XClassHint classHint) != 0)
        {
            try
            {
                resourceName = ReadNativeString(classHint.ResourceName);
                resourceClass = ReadNativeString(classHint.ResourceClass);
            }
            finally
            {
                Free(classHint.ResourceName);
                Free(classHint.ResourceClass);
            }
        }

        string? title = null;
        if (X11Native.XFetchName(display, window, out nint nativeTitle) != 0)
        {
            try
            {
                title = ReadNativeString(nativeTitle);
            }
            finally
            {
                Free(nativeTitle);
            }
        }

        return EliteGameWindowIdentity.MatchesX11(resourceName, resourceClass, title);
    }

    public static nuint ReadSingleWindow(nint display, nuint atom, nuint rootWindow)
    {
        nuint[] values = ReadProperty(display, atom, rootWindow);
        return values.Length == 0 ? 0 : values[0];
    }

    public static nuint[] ReadProperty(nint display, nuint atom, nuint window)
    {
        if (
            atom == 0
            || X11Native.XGetWindowProperty(
                display,
                window,
                atom,
                nint.Zero,
                (nint)PropertyReadLength,
                delete: 0,
                requestedType: 0,
                out _,
                out int actualFormat,
                out nuint itemCount,
                out _,
                out nint propertyData
            ) != 0
            || propertyData == nint.Zero
        )
        {
            return [];
        }

        try
        {
            if (actualFormat != 32 || itemCount == 0 || itemCount > int.MaxValue)
            {
                return [];
            }

            nuint[] values = new nuint[(int)itemCount];
            for (int index = 0; index < values.Length; index++)
            {
                values[index] = unchecked((nuint)Marshal.ReadIntPtr(propertyData, index * nint.Size));
            }

            return values;
        }
        finally
        {
            Free(propertyData);
        }
    }

    public static nuint[] ReadRootChildren(nint display, nuint rootWindow)
    {
        if (
            X11Native.XQueryTree(display, rootWindow, out _, out _, out nint children, out uint childCount) == 0
            || children == nint.Zero
        )
        {
            return [];
        }

        try
        {
            nuint[] values = new nuint[childCount];
            for (int index = 0; index < values.Length; index++)
            {
                values[index] = unchecked((nuint)Marshal.ReadIntPtr(children, index * nint.Size));
            }

            return values;
        }
        finally
        {
            Free(children);
        }
    }

    private static string? ReadNativeString(nint value) => value == nint.Zero ? null : Marshal.PtrToStringUTF8(value);

    private static void Free(nint value)
    {
        if (value != nint.Zero)
        {
            _ = X11Native.XFree(value);
        }
    }
}
