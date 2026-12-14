namespace SrvSurvey.Desktop.Input;

/// <summary>Routes native OpenXR VR-controller button chords into shortcut capture and global action dispatch.</summary>
public sealed class VrControllerInputService
{
    private readonly Lock trackerLock = new();
    private readonly ControllerChordTracker tracker = new();
    private readonly GlobalInputBindingRouter router;
    private readonly Func<bool> suppressShortcuts;

    public VrControllerInputService(GlobalInputSettings settings, Func<bool>? suppressShortcuts = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        router = new GlobalInputBindingRouter(settings);
        this.suppressShortcuts = suppressShortcuts ?? (() => false);
    }

    public event EventHandler<GlobalInputActionTriggeredEventArgs>? ActionTriggered;

    internal event EventHandler? BindingsChanged;

    /// <summary>True when at least one VR controller binding exists or a shortcut box is actively capturing.</summary>
    public bool NeedsVrShortcutPolling => router.HasVrControllerBindings || ShortcutCaptureSession.IsActive;

    public void Update(GlobalInputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool hadBindings = router.HasVrControllerBindings;
        router.Update(settings);
        if (hadBindings != router.HasVrControllerBindings)
        {
            BindingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ProcessButtonEvent(VrControllerButtonEvent buttonEvent)
    {
        ArgumentNullException.ThrowIfNull(buttonEvent);
        if (buttonEvent.IsReset)
        {
            Cancel();
            return;
        }

        if (!Enum.IsDefined(buttonEvent.Button))
        {
            return;
        }

        string token = VrControllerTokens.ToToken(buttonEvent.Button);
        var change = new ControllerInputChange(token, buttonEvent.IsPressed, VrControllerTokens.DeviceId);
        if (ShortcutCaptureSession.TryCapture(change))
        {
            Reset();
            return;
        }

        string? chord;
        lock (trackerLock)
        {
            chord = tracker.UpdateToken(token, buttonEvent.IsPressed);
        }

        if (
            chord is null
            || suppressShortcuts()
            || !InputChord.IsVrControllerChord(chord)
            || !router.TryResolve(chord, out GlobalInputAction action)
        )
        {
            return;
        }

        ActionTriggered?.Invoke(this, new GlobalInputActionTriggeredEventArgs(action, chord));
    }

    public void Cancel()
    {
        Reset();
        ShortcutCaptureSession.TryCapture(
            new ControllerInputChange(string.Empty, IsPressed: false, VrControllerTokens.DeviceId, IsReset: true)
        );
    }

    public void Reset()
    {
        lock (trackerLock)
        {
            tracker.Clear();
        }
    }
}
