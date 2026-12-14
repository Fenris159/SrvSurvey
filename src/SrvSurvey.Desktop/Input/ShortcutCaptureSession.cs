namespace SrvSurvey.Desktop.Input;

public static class ShortcutCaptureSession
{
    private static readonly Lock Sync = new();
    private static readonly List<CaptureTarget> controllerCaptures = [];
    private static int activeCaptures;
    private static long suppressUntilUtcTicks;

    public static bool IsActive =>
        Volatile.Read(ref activeCaptures) > 0 || DateTime.UtcNow.Ticks < Volatile.Read(ref suppressUntilUtcTicks);

    internal static event EventHandler? ActiveChanged;

    internal static void Begin(object owner, Action<ControllerInputChange> onControllerInput)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(onControllerInput);
        bool wasActive;
        lock (Sync)
        {
            wasActive = controllerCaptures.Count > 0;
            controllerCaptures.RemoveAll(target => ReferenceEquals(target.Owner, owner));
            controllerCaptures.Add(new CaptureTarget(owner, onControllerInput));
            Volatile.Write(ref activeCaptures, controllerCaptures.Count);
        }

        if (!wasActive)
        {
            ActiveChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    internal static void End(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        bool becameInactive;
        lock (Sync)
        {
            bool hadCaptures = controllerCaptures.Count > 0;
            controllerCaptures.RemoveAll(target => ReferenceEquals(target.Owner, owner));
            Volatile.Write(ref activeCaptures, controllerCaptures.Count);
            becameInactive = hadCaptures && controllerCaptures.Count == 0;
        }

        Volatile.Write(ref suppressUntilUtcTicks, DateTime.UtcNow.AddMilliseconds(250).Ticks);
        if (becameInactive)
        {
            ActiveChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    internal static bool TryCapture(ControllerInputChange change)
    {
        Action<ControllerInputChange>? capture;
        lock (Sync)
        {
            capture = controllerCaptures.Count == 0 ? null : controllerCaptures[^1].OnControllerInput;
        }

        if (capture is null)
        {
            return false;
        }

        capture(change);
        return true;
    }

    internal static void ResetForTesting()
    {
        bool hadCaptures;
        lock (Sync)
        {
            hadCaptures = controllerCaptures.Count > 0;
            controllerCaptures.Clear();
            Volatile.Write(ref activeCaptures, 0);
        }

        bool hadSuppression = Interlocked.Exchange(ref suppressUntilUtcTicks, 0) > 0;
        if (hadCaptures || hadSuppression)
        {
            ActiveChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    private sealed record CaptureTarget(object Owner, Action<ControllerInputChange> OnControllerInput);
}
