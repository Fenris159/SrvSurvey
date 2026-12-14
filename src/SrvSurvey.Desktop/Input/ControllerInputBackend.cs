using Avalonia.Threading;
using SDL3;

namespace SrvSurvey.Desktop.Input;

public interface IControllerInputBackend
{
    Task RunAsync(
        string deviceId,
        Action<ControllerInputChange> onInputChanged,
        Action<ControllerBackendStatus> onStatusChanged,
        CancellationToken cancellationToken
    );
}

public sealed record ControllerInputChange(
    string Token,
    bool IsPressed,
    string? DeviceId = null,
    string? DeviceName = null,
    ControllerDeviceInfo? Device = null,
    bool IsReset = false
)
{
    internal string TrackerKey =>
        Device is { InstanceId: > 0 } info ? $"#sdl:{info.InstanceId}" : (DeviceId ?? string.Empty);
}

public sealed record ControllerBackendStatus(
    bool IsConnected,
    string Message,
    string? DisconnectedDeviceId = null,
    uint? DisconnectedInstanceId = null
)
{
    internal string? DisconnectedTrackerKey =>
        DisconnectedInstanceId is > 0 ? $"#sdl:{DisconnectedInstanceId}" : DisconnectedDeviceId;
}

public sealed class SdlControllerInputBackend : IControllerInputBackend
{
    private const int TriggerThreshold = 30_000;
    private const int EventBufferSize = 32;
    private const int PollDelayMilliseconds = 12;
    private const int IdlePollDelayMilliseconds = 250;
    private const SDL.InitFlags InputSubsystems = SDL.InitFlags.Joystick | SDL.InitFlags.Gamepad;
    private static readonly SemaphoreSlim SdlLifecycleGate = new(1, 1);
    private static readonly string[] ButtonTokens = CreateButtonTokens();

    private static readonly SDL.GamepadButton[] StandardButtons =
    [
        SDL.GamepadButton.South,
        SDL.GamepadButton.East,
        SDL.GamepadButton.West,
        SDL.GamepadButton.North,
        SDL.GamepadButton.LeftShoulder,
        SDL.GamepadButton.RightShoulder,
        SDL.GamepadButton.Back,
        SDL.GamepadButton.Start,
        SDL.GamepadButton.LeftStick,
        SDL.GamepadButton.RightStick,
        SDL.GamepadButton.Misc1,
        SDL.GamepadButton.RightPaddle1,
        SDL.GamepadButton.LeftPaddle1,
        SDL.GamepadButton.RightPaddle2,
        SDL.GamepadButton.LeftPaddle2,
        SDL.GamepadButton.Touchpad,
        SDL.GamepadButton.Misc2,
        SDL.GamepadButton.Misc3,
        SDL.GamepadButton.Misc4,
        SDL.GamepadButton.Misc5,
        SDL.GamepadButton.Misc6,
    ];

    public async Task RunAsync(
        string deviceId,
        Action<ControllerInputChange> onInputChanged,
        Action<ControllerBackendStatus> onStatusChanged,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentNullException.ThrowIfNull(onInputChanged);
        ArgumentNullException.ThrowIfNull(onStatusChanged);

        bool initialized = false;
        try
        {
            initialized = await InitializeSdlAsync(cancellationToken).ConfigureAwait(false);
            if (!initialized)
            {
                onStatusChanged(
                    new ControllerBackendStatus(
                        IsConnected: false,
                        $"SDL controller input could not start: {GetError()}"
                    )
                );
                return;
            }

            SDL.SetGamepadEventsEnabled(enabled: true);
            await MonitorControllersAsync(deviceId, onInputChanged, onStatusChanged, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping controller monitoring is an expected cancellation path.
        }
        catch (Exception exception)
            when (exception
                    is DllNotFoundException
                        or EntryPointNotFoundException
                        or BadImageFormatException
                        or TypeInitializationException
            )
        {
            onStatusChanged(
                new ControllerBackendStatus(
                    IsConnected: false,
                    $"SDL controller input could not start: {exception.Message}"
                )
            );
        }
        finally
        {
            if (initialized)
            {
                await QuitSdlAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> InitializeSdlAsync(CancellationToken cancellationToken)
    {
        await SdlLifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Dispatcher.UIThread.InvokeAsync(() => SDL.InitSubSystem(InputSubsystems));
        }
        finally
        {
            SdlLifecycleGate.Release();
        }
    }

    private static async Task QuitSdlAsync()
    {
        await SdlLifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => SDL.QuitSubSystem(InputSubsystems));
        }
        finally
        {
            SdlLifecycleGate.Release();
        }
    }

    private static async Task MonitorControllersAsync(
        string deviceId,
        Action<ControllerInputChange> onInputChanged,
        Action<ControllerBackendStatus> onStatusChanged,
        CancellationToken cancellationToken
    )
    {
        using var session = new SdlMultiControllerSession(
            deviceId,
            NativeSdlControllerMonitorHost.Instance,
            onInputChanged,
            onStatusChanged
        );
        var events = new SDL.Event[EventBufferSize];
        while (!cancellationToken.IsCancellationRequested)
        {
            SDL.UpdateGamepads();
            SDL.UpdateJoysticks();
            session.Step(events, Environment.TickCount64);
            int delayMilliseconds = session.HasActiveControllers ? PollDelayMilliseconds : IdlePollDelayMilliseconds;
            await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static void SynchronizeGamepadState(IntPtr gamepad, SdlGamepadInputState state, bool emitChanges = true)
    {
        state.BeginBatch(suppressEvents: !emitChanges);
        try
        {
            foreach (SDL.GamepadButton button in StandardButtons)
            {
                state.UpdateButton(button, SDL.GetGamepadButton(gamepad, button));
            }

            state.UpdateButton(SDL.GamepadButton.DPadUp, SDL.GetGamepadButton(gamepad, SDL.GamepadButton.DPadUp));
            state.UpdateButton(SDL.GamepadButton.DPadRight, SDL.GetGamepadButton(gamepad, SDL.GamepadButton.DPadRight));
            state.UpdateButton(SDL.GamepadButton.DPadDown, SDL.GetGamepadButton(gamepad, SDL.GamepadButton.DPadDown));
            state.UpdateButton(SDL.GamepadButton.DPadLeft, SDL.GetGamepadButton(gamepad, SDL.GamepadButton.DPadLeft));
            state.UpdateAxis(SDL.GamepadAxis.LeftTrigger, SDL.GetGamepadAxis(gamepad, SDL.GamepadAxis.LeftTrigger));
            state.UpdateAxis(SDL.GamepadAxis.RightTrigger, SDL.GetGamepadAxis(gamepad, SDL.GamepadAxis.RightTrigger));
        }
        finally
        {
            state.EndBatch();
        }
    }

    internal static HashSet<string> ReadJoystick(SdlOpenController controller)
    {
        var pressed = new HashSet<string>(StringComparer.Ordinal);
        ReadJoystick(controller, pressed);
        return pressed;
    }

    internal static void ReadJoystick(SdlOpenController controller, HashSet<string> destination)
    {
        destination.Clear();
        int buttonCount = Math.Min(SDL.GetNumJoystickButtons(controller.Joystick), ButtonTokens.Length);
        for (int index = 0; index < buttonCount; index++)
        {
            if (SDL.GetJoystickButton(controller.Joystick, index))
            {
                destination.Add(ButtonTokens[index]);
            }
        }

        if (SDL.GetNumJoystickHats(controller.Joystick) > 0)
        {
            AddHat(destination, SDL.GetJoystickHat(controller.Joystick, 0));
        }

        if (
            SDL.GetJoystickTypeForID(controller.Device.InstanceId) == SDL.JoystickType.Gamepad
            && SDL.GetNumJoystickAxes(controller.Joystick) > 2
        )
        {
            short triggerAxis = SDL.GetJoystickAxis(controller.Joystick, 2);
            if (triggerAxis <= -TriggerThreshold)
            {
                destination.Add("LT");
            }
            else if (triggerAxis >= TriggerThreshold)
            {
                destination.Add("RT");
            }
        }
    }

    private static string[] CreateButtonTokens()
    {
        string[] tokens = new string[128];
        for (int index = 0; index < tokens.Length; index++)
        {
            tokens[index] = $"B{index + 1}";
        }

        return tokens;
    }

    private static void AddHat(HashSet<string> pressed, SDL.JoystickHat direction)
    {
        string? token = direction switch
        {
            SDL.JoystickHat.Up => "PovU",
            SDL.JoystickHat.RightUp => "PovUR",
            SDL.JoystickHat.Right => "PovR",
            SDL.JoystickHat.RightDown => "PovDR",
            SDL.JoystickHat.Down => "PovD",
            SDL.JoystickHat.LeftDown => "PovDL",
            SDL.JoystickHat.Left => "PovL",
            SDL.JoystickHat.LeftUp => "PovUL",
            _ => null,
        };
        if (token is not null)
        {
            pressed.Add(token);
        }
    }

    internal static string GetError()
    {
        string error = SDL.GetError();
        return string.IsNullOrWhiteSpace(error) ? "No native error was reported." : error;
    }
}

internal readonly record struct SdlOpenController(ControllerDeviceInfo Device, IntPtr Joystick, IntPtr Gamepad)
{
    public bool IsGamepad => Gamepad != IntPtr.Zero;

    public bool IsOpen => Joystick != IntPtr.Zero;
}

internal interface ISdlControllerMonitorHost
{
    ControllerDeviceInfo[] DiscoverDevices();

    SdlOpenController Open(ControllerDeviceInfo device);

    bool IsConnected(SdlOpenController controller);

    void Close(SdlOpenController controller);

    void SynchronizeGamepadInitialState(SdlOpenController controller, SdlGamepadInputState state);

    HashSet<string> ReadJoystickTokens(SdlOpenController controller);

    void ReadJoystickTokens(SdlOpenController controller, HashSet<string> destination)
    {
        destination.Clear();
        foreach (string token in ReadJoystickTokens(controller))
        {
            destination.Add(token);
        }
    }

    int PeepEvents(SDL.Event[] events);

    string GetError();
}

internal sealed class NativeSdlControllerMonitorHost : ISdlControllerMonitorHost
{
    public static NativeSdlControllerMonitorHost Instance { get; } = new();

    public ControllerDeviceInfo[] DiscoverDevices()
    {
        uint[] instanceIds = SDL.GetJoysticks(out _) ?? [];
        return SdlControllerDeviceProvider.BuildDevices(instanceIds.Select(SdlControllerDeviceProvider.CreateDevice));
    }

    public SdlOpenController Open(ControllerDeviceInfo device)
    {
        if (SDL.IsGamepad(device.InstanceId))
        {
            nint gamepad = SDL.OpenGamepad(device.InstanceId);
            return new SdlOpenController(
                device,
                gamepad == IntPtr.Zero ? IntPtr.Zero : SDL.GetGamepadJoystick(gamepad),
                gamepad
            );
        }

        return new SdlOpenController(device, SDL.OpenJoystick(device.InstanceId), Gamepad: IntPtr.Zero);
    }

    public bool IsConnected(SdlOpenController controller) => SDL.JoystickConnected(controller.Joystick);

    public void Close(SdlOpenController controller)
    {
        if (controller.Gamepad != IntPtr.Zero)
        {
            SDL.CloseGamepad(controller.Gamepad);
        }
        else if (controller.Joystick != IntPtr.Zero)
        {
            SDL.CloseJoystick(controller.Joystick);
        }
    }

    public void SynchronizeGamepadInitialState(SdlOpenController controller, SdlGamepadInputState state) =>
        SdlControllerInputBackend.SynchronizeGamepadState(controller.Gamepad, state, emitChanges: false);

    public HashSet<string> ReadJoystickTokens(SdlOpenController controller) =>
        SdlControllerInputBackend.ReadJoystick(controller);

    public void ReadJoystickTokens(SdlOpenController controller, HashSet<string> destination) =>
        SdlControllerInputBackend.ReadJoystick(controller, destination);

    public int PeepEvents(SDL.Event[] events) =>
        SDL.PeepEvents(
            events,
            events.Length,
            SDL.EventAction.GetEvent,
            (uint)SDL.EventType.JoystickAxisMotion,
            (uint)SDL.EventType.GamepadSteamHandleUpdated
        );

    public string GetError() => SdlControllerInputBackend.GetError();
}

internal sealed class SdlMultiControllerSession : IDisposable
{
    private const int RescanIntervalMilliseconds = 500;
    private readonly string deviceId;
    private readonly bool monitorAll;
    private readonly ISdlControllerMonitorHost host;
    private readonly Action<ControllerInputChange> onInputChanged;
    private readonly Action<ControllerBackendStatus> onStatusChanged;
    private readonly Dictionary<uint, MonitoredController> active = [];
    private readonly HashSet<uint> excludedDuplicateInstances = [];
    private readonly Dictionary<uint, HashSet<string>> coexistingBaseIdsByInstance = [];
    private readonly List<SDL.Event> drainedEvents = [];
    private readonly List<uint> disconnectedInstances = [];
    private string? lastReportedStatus;
    private bool lastConnectedState;
    private long nextRescanTicks;

    public SdlMultiControllerSession(
        string deviceId,
        ISdlControllerMonitorHost host,
        Action<ControllerInputChange> onInputChanged,
        Action<ControllerBackendStatus> onStatusChanged
    )
    {
        this.deviceId = deviceId;
        monitorAll = SdlControllerDeviceProvider.IsAllControllersSelection(deviceId);
        this.host = host;
        this.onInputChanged = onInputChanged;
        this.onStatusChanged = onStatusChanged;
    }

    public bool HasActiveControllers => active.Count > 0;

    public void Step(SDL.Event[] events, long nowTicks)
    {
        DrainSdlEvents(events);
        bool eventTopologyChanged = ProcessTopologyEvents(drainedEvents, out HashSet<uint>? removedActiveInstances);
        bool disconnected = RemoveDisconnectedControllers(removedActiveInstances);
        DispatchGamepadInputEvents(drainedEvents);
        if (eventTopologyChanged || disconnected || nowTicks >= nextRescanTicks)
        {
            string? openFailureMessage = SyncConnectedControllers();
            nextRescanTicks = nowTicks + RescanIntervalMilliseconds;
            ReportMonitoringStatus(openFailureMessage);
        }

        PollRawJoysticks();
    }

    public void Dispose()
    {
        foreach (MonitoredController entry in active.Values)
        {
            entry.GamepadState?.Clear();
            host.Close(entry.Controller);
        }

        active.Clear();
    }

    private bool RemoveDisconnectedControllers(HashSet<uint>? removedActiveInstances = null)
    {
        disconnectedInstances.Clear();
        foreach (KeyValuePair<uint, MonitoredController> pair in active)
        {
            if (
                !host.IsConnected(pair.Value.Controller)
                || (removedActiveInstances is not null && removedActiveInstances.Contains(pair.Key))
            )
            {
                disconnectedInstances.Add(pair.Key);
            }
        }

        if (disconnectedInstances.Count == 0)
        {
            return false;
        }

        foreach (uint instanceId in disconnectedInstances)
        {
            RemoveAndReportDisconnected(instanceId);
        }

        return true;
    }

    private string? SyncConnectedControllers()
    {
        ControllerDeviceInfo[] allDiscovered = host.DiscoverDevices();
        var discoveredInstances = allDiscovered.Select(device => device.InstanceId).ToHashSet();
        foreach (
            uint staleInstance in coexistingBaseIdsByInstance
                .Keys.Where(id => !discoveredInstances.Contains(id))
                .ToArray()
        )
        {
            coexistingBaseIdsByInstance.Remove(staleInstance);
        }

        ControllerDeviceInfo[] discovered = SelectTargets(allDiscovered);
        Dictionary<uint, ControllerDeviceInfo> desiredByInstance = discovered.ToDictionary(device => device.InstanceId);

        foreach (uint instanceId in active.Keys.Where(id => !desiredByInstance.ContainsKey(id)).ToArray())
        {
            RemoveAndReportDisconnected(instanceId);
        }

        string? openFailureMessage = null;
        foreach (ControllerDeviceInfo target in discovered)
        {
            if (active.TryGetValue(target.InstanceId, out MonitoredController? existing))
            {
                existing.UpdateDeviceInfo(target);
                continue;
            }

            ControllerDeviceInfo targetToOpen = target;
            if (
                coexistingBaseIdsByInstance.TryGetValue(target.InstanceId, out HashSet<string>? siblingIds)
                && siblingIds.Contains(target.Id)
                && !string.IsNullOrWhiteSpace(target.FallbackId)
            )
            {
                targetToOpen = target with { Id = target.FallbackId };
            }

            SdlOpenController opened = host.Open(targetToOpen);
            if (!opened.IsOpen)
            {
                host.Close(opened);
                openFailureMessage ??= $"Could not open {targetToOpen.Name}: {host.GetError()}";
                continue;
            }

            coexistingBaseIdsByInstance.Remove(targetToOpen.InstanceId);
            active[targetToOpen.InstanceId] = CreateMonitoredController(opened);
        }

        return openFailureMessage;
    }

    private void RemoveAndReportDisconnected(uint instanceId)
    {
        if (!active.Remove(instanceId, out MonitoredController? removed))
        {
            return;
        }

        string removedId = removed.Device.Id;
        string removedName = removed.Device.Name;
        removed.GamepadState?.Clear();
        host.Close(removed.Controller);
        ControllerBackendStatus status = new(
            IsConnected: active.Count > 0,
            $"{removedName} disconnected; waiting for it to return...",
            DisconnectedDeviceId: removedId,
            DisconnectedInstanceId: instanceId
        );
        lastConnectedState = status.IsConnected;
        lastReportedStatus = status.Message;
        onStatusChanged(status);
    }

    private ControllerDeviceInfo[] SelectTargets(ControllerDeviceInfo[] discovered)
    {
        if (monitorAll)
        {
            return discovered;
        }

        excludedDuplicateInstances.IntersectWith(discovered.Select(device => device.InstanceId));

        ControllerDeviceInfo? matched = SdlControllerDeviceProvider.MatchDevice(discovered, deviceId);
        if (matched is not null)
        {
            return excludedDuplicateInstances.Contains(matched.InstanceId) ? [] : [matched];
        }

        // Preserve an already-open selected controller if a duplicate hotplug narrowed its ID to a fallback ID,
        // and exclude identical siblings so unplugging the selected controller never transfers ownership to them.
        ControllerDeviceInfo? preserved = discovered.FirstOrDefault(candidate =>
            active.TryGetValue(candidate.InstanceId, out MonitoredController? existing)
            && existing.MatchesConfiguredDevice(deviceId)
        );
        string duplicatePrefix = $"{deviceId}#";
        foreach (ControllerDeviceInfo candidate in discovered)
        {
            if (
                (preserved is null || candidate.InstanceId != preserved.InstanceId)
                && candidate.Id.StartsWith(duplicatePrefix, StringComparison.Ordinal)
            )
            {
                excludedDuplicateInstances.Add(candidate.InstanceId);
            }
        }

        return preserved is null ? [] : [preserved];
    }

    private MonitoredController CreateMonitoredController(SdlOpenController opened)
    {
        if (opened.IsGamepad)
        {
            var entry = new MonitoredController(opened, gamepadState: null, initialJoystickTokens: null);
            var state = new SdlGamepadInputState(change =>
                onInputChanged(
                    change with
                    {
                        DeviceId = entry.Device.Id,
                        DeviceName = entry.Device.Name,
                        Device = entry.Device,
                    }
                )
            );
            host.SynchronizeGamepadInitialState(opened, state);
            entry.AttachGamepadState(state);
            return entry;
        }

        var initialTokens = new HashSet<string>(StringComparer.Ordinal);
        host.ReadJoystickTokens(opened, initialTokens);
        return new MonitoredController(opened, gamepadState: null, initialTokens);
    }

    private void ReportMonitoringStatus(string? openFailureMessage)
    {
        bool connected = active.Count > 0;
        string message = !connected && openFailureMessage is not null ? openFailureMessage : FormatMonitoringStatus();
        if (connected == lastConnectedState && string.Equals(message, lastReportedStatus, StringComparison.Ordinal))
        {
            return;
        }

        lastConnectedState = connected;
        lastReportedStatus = message;
        onStatusChanged(new ControllerBackendStatus(connected, message));
    }

    private string FormatMonitoringStatus()
    {
        if (active.Count == 0)
        {
            return monitorAll ? "Waiting for a controller to connect..." : "Waiting for the selected controller...";
        }

        string[] names = active
            .Values.Select(entry => entry.Device.Name)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return names.Length == 1
            ? $"Controller input is active: {names[0]}."
            : $"Controller input is active ({names.Length} controllers): {string.Join(", ", names)}.";
    }

    private void DrainSdlEvents(SDL.Event[] events)
    {
        drainedEvents.Clear();
        int count;
        do
        {
            count = host.PeepEvents(events);
            if (count < 0)
            {
                throw new InvalidOperationException($"Could not read SDL gamepad events: {host.GetError()}");
            }

            for (int index = 0; index < count; index++)
            {
                drainedEvents.Add(events[index]);
            }
        } while (count == events.Length);
    }

    private bool ProcessTopologyEvents(List<SDL.Event> drainedEvents, out HashSet<uint>? removedActiveInstances)
    {
        bool topologyChanged = false;
        removedActiveInstances = null;
        foreach (SDL.Event inputEvent in drainedEvents)
        {
            switch ((SDL.EventType)inputEvent.Type)
            {
                case SDL.EventType.GamepadAdded:
                    RecordCoexistingDeviceAdded(inputEvent.GDevice.Which, removedActiveInstances);
                    topologyChanged = true;
                    break;

                case SDL.EventType.JoystickAdded:
                    RecordCoexistingDeviceAdded(inputEvent.JDevice.Which, removedActiveInstances);
                    topologyChanged = true;
                    break;

                case SDL.EventType.GamepadRemoved:
                    RecordDeviceRemoved(inputEvent.GDevice.Which, clearGamepadState: true, ref removedActiveInstances);
                    topologyChanged = true;
                    break;

                case SDL.EventType.JoystickRemoved:
                    RecordDeviceRemoved(inputEvent.JDevice.Which, clearGamepadState: false, ref removedActiveInstances);
                    topologyChanged = true;
                    break;
            }
        }

        return topologyChanged;
    }

    private void DispatchGamepadInputEvents(List<SDL.Event> drainedEvents)
    {
        if (drainedEvents.Count == 0 || active.Count == 0)
        {
            return;
        }

        foreach (MonitoredController entry in active.Values)
        {
            entry.GamepadState?.BeginBatch();
        }

        try
        {
            foreach (SDL.Event inputEvent in drainedEvents)
            {
                DispatchGamepadInputEvent(in inputEvent);
            }
        }
        finally
        {
            foreach (MonitoredController entry in active.Values)
            {
                entry.GamepadState?.EndBatch();
            }
        }
    }

    private void DispatchGamepadInputEvent(in SDL.Event inputEvent)
    {
        switch ((SDL.EventType)inputEvent.Type)
        {
            case SDL.EventType.GamepadButtonDown or SDL.EventType.GamepadButtonUp:
                if (active.TryGetValue(inputEvent.GButton.Which, out MonitoredController? buttonEntry))
                {
                    buttonEntry.GamepadState?.UpdateButton(
                        (SDL.GamepadButton)inputEvent.GButton.Button,
                        inputEvent.GButton.Down
                    );
                }

                break;

            case SDL.EventType.GamepadAxisMotion:
                if (active.TryGetValue(inputEvent.GAxis.Which, out MonitoredController? axisEntry))
                {
                    axisEntry.GamepadState?.UpdateAxis((SDL.GamepadAxis)inputEvent.GAxis.Axis, inputEvent.GAxis.Value);
                }

                break;
        }
    }

    private void RecordDeviceRemoved(
        uint removedInstanceId,
        bool clearGamepadState,
        ref HashSet<uint>? removedActiveInstances
    )
    {
        if (!active.TryGetValue(removedInstanceId, out MonitoredController? removed))
        {
            return;
        }

        removedActiveInstances ??= [];
        removedActiveInstances.Add(removedInstanceId);
        if (clearGamepadState)
        {
            removed.GamepadState?.Clear();
        }
    }

    private void RecordCoexistingDeviceAdded(uint addedInstanceId, HashSet<uint>? removedActiveInstances)
    {
        if (addedInstanceId == 0 || active.ContainsKey(addedInstanceId))
        {
            return;
        }

        var remainingActive = active
            .Where(pair => removedActiveInstances is null || !removedActiveInstances.Contains(pair.Key))
            .Select(pair => pair.Value)
            .ToList();
        if (remainingActive.Count == 0)
        {
            return;
        }

        if (!monitorAll)
        {
            // A controller attached while the selected controller was still present cannot be the selected controller.
            excludedDuplicateInstances.Add(addedInstanceId);
            return;
        }

        if (!coexistingBaseIdsByInstance.TryGetValue(addedInstanceId, out HashSet<string>? siblingIds))
        {
            siblingIds = new HashSet<string>(StringComparer.Ordinal);
            coexistingBaseIdsByInstance[addedInstanceId] = siblingIds;
        }

        foreach (MonitoredController entry in remainingActive)
        {
            siblingIds.Add(entry.InitialId);
            if (!string.IsNullOrWhiteSpace(entry.Device.PreservedUniqueId))
            {
                siblingIds.Add(entry.Device.PreservedUniqueId);
            }
        }
    }

    private void PollRawJoysticks()
    {
        foreach (MonitoredController entry in active.Values)
        {
            if (entry.GamepadState is not null || !host.IsConnected(entry.Controller))
            {
                continue;
            }

            HashSet<string> current = entry.CurrentJoystickTokens;
            HashSet<string> previous = entry.PreviousJoystickTokens;
            host.ReadJoystickTokens(entry.Controller, current);
            ControllerDeviceInfo device = entry.Device;
            foreach (string token in previous)
            {
                if (current.Contains(token))
                {
                    continue;
                }

                onInputChanged(new ControllerInputChange(token, IsPressed: false, device.Id, device.Name, device));
            }

            foreach (string token in current)
            {
                if (previous.Contains(token))
                {
                    continue;
                }

                onInputChanged(new ControllerInputChange(token, IsPressed: true, device.Id, device.Name, device));
            }

            entry.SwapJoystickTokens();
        }
    }

    private sealed class MonitoredController(
        SdlOpenController controller,
        SdlGamepadInputState? gamepadState,
        HashSet<string>? initialJoystickTokens
    )
    {
        private readonly ControllerDeviceInfo initialDevice = controller.Device;

        public SdlOpenController Controller { get; } = controller;

        public string InitialId => initialDevice.Id;

        public ControllerDeviceInfo Device { get; private set; } = controller.Device;

        public SdlGamepadInputState? GamepadState { get; private set; } = gamepadState;

        public HashSet<string> PreviousJoystickTokens { get; private set; } =
            initialJoystickTokens ?? new HashSet<string>(StringComparer.Ordinal);

        public HashSet<string> CurrentJoystickTokens { get; private set; } = new(StringComparer.Ordinal);

        public void SwapJoystickTokens()
        {
            (PreviousJoystickTokens, CurrentJoystickTokens) = (CurrentJoystickTokens, PreviousJoystickTokens);
        }

        public bool MatchesConfiguredDevice(string configuredId) =>
            Device.MatchesId(configuredId) || initialDevice.MatchesId(configuredId);

        public void AttachGamepadState(SdlGamepadInputState state) => GamepadState = state;

        public void UpdateDeviceInfo(ControllerDeviceInfo updated)
        {
            bool narrowedFromInitialId =
                !string.Equals(updated.Id, initialDevice.Id, StringComparison.Ordinal)
                && updated.Id.StartsWith($"{initialDevice.Id}#", StringComparison.Ordinal);
            if (narrowedFromInitialId)
            {
                Device = updated with { PreservedUniqueId = initialDevice.Id };
                return;
            }

            // If this controller opened as a duplicate fallback ID, do not let it inherit the shared base ID if its sibling unplugs.
            bool widenedFromDuplicateId =
                !string.Equals(updated.Id, initialDevice.Id, StringComparison.Ordinal)
                && initialDevice.Id.StartsWith($"{updated.Id}#", StringComparison.Ordinal);
            Device = widenedFromDuplicateId ? updated with { Id = initialDevice.Id } : updated;
        }
    }
}

internal sealed class SdlGamepadInputState(Action<ControllerInputChange> onInputChanged)
{
    private const int TriggerThreshold = 30_000;
    private readonly HashSet<string> pressed = new(StringComparer.Ordinal);
    private bool dPadUp;
    private bool dPadRight;
    private bool dPadDown;
    private bool dPadLeft;
    private string? hatToken;
    private int batchDepth;
    private int suppressDepth;
    private bool hatChanged;

    public void BeginBatch(bool suppressEvents = false)
    {
        batchDepth++;
        if (suppressEvents)
        {
            suppressDepth++;
        }
    }

    public void EndBatch()
    {
        if (batchDepth <= 0)
        {
            throw new InvalidOperationException("No SDL gamepad input batch is active.");
        }

        batchDepth--;
        if (batchDepth == 0)
        {
            if (hatChanged)
            {
                hatChanged = false;
                UpdateHat();
            }

            suppressDepth = 0;
        }
    }

    public void UpdateButton(SDL.GamepadButton button, bool isPressed)
    {
        switch (button)
        {
            case SDL.GamepadButton.DPadUp:
                dPadUp = isPressed;
                ScheduleHatUpdate();
                return;
            case SDL.GamepadButton.DPadRight:
                dPadRight = isPressed;
                ScheduleHatUpdate();
                return;
            case SDL.GamepadButton.DPadDown:
                dPadDown = isPressed;
                ScheduleHatUpdate();
                return;
            case SDL.GamepadButton.DPadLeft:
                dPadLeft = isPressed;
                ScheduleHatUpdate();
                return;
        }

        string? token = button switch
        {
            SDL.GamepadButton.South => "B1",
            SDL.GamepadButton.East => "B2",
            SDL.GamepadButton.West => "B3",
            SDL.GamepadButton.North => "B4",
            SDL.GamepadButton.LeftShoulder => "B5",
            SDL.GamepadButton.RightShoulder => "B6",
            SDL.GamepadButton.Back => "B7",
            SDL.GamepadButton.Start => "B8",
            SDL.GamepadButton.LeftStick => "B9",
            SDL.GamepadButton.RightStick => "B10",
            SDL.GamepadButton.Misc1 => "B11",
            SDL.GamepadButton.RightPaddle1 => "B12",
            SDL.GamepadButton.LeftPaddle1 => "B13",
            SDL.GamepadButton.RightPaddle2 => "B14",
            SDL.GamepadButton.LeftPaddle2 => "B15",
            SDL.GamepadButton.Touchpad => "B16",
            SDL.GamepadButton.Misc2 => "B17",
            SDL.GamepadButton.Misc3 => "B18",
            SDL.GamepadButton.Misc4 => "B19",
            SDL.GamepadButton.Misc5 => "B20",
            SDL.GamepadButton.Misc6 => "B21",
            _ => null,
        };
        UpdateToken(token, isPressed);
    }

    public void UpdateAxis(SDL.GamepadAxis axis, short value)
    {
        string? token = axis switch
        {
            SDL.GamepadAxis.LeftTrigger => "LT",
            SDL.GamepadAxis.RightTrigger => "RT",
            _ => null,
        };
        UpdateToken(token, value >= TriggerThreshold);
    }

    public void Clear()
    {
        pressed.Clear();
        dPadUp = false;
        dPadRight = false;
        dPadDown = false;
        dPadLeft = false;
        hatToken = null;
        hatChanged = false;
    }

    private void ScheduleHatUpdate()
    {
        if (batchDepth > 0)
        {
            hatChanged = true;
            return;
        }

        UpdateHat();
    }

    private void UpdateHat()
    {
        string? next = (dPadUp, dPadRight, dPadDown, dPadLeft) switch
        {
            (true, false, false, false) => "PovU",
            (true, true, false, false) => "PovUR",
            (false, true, false, false) => "PovR",
            (false, true, true, false) => "PovDR",
            (false, false, true, false) => "PovD",
            (false, false, true, true) => "PovDL",
            (false, false, false, true) => "PovL",
            (true, false, false, true) => "PovUL",
            _ => null,
        };
        if (string.Equals(hatToken, next, StringComparison.Ordinal))
        {
            return;
        }

        UpdateToken(hatToken, isPressed: false);
        hatToken = next;
        UpdateToken(hatToken, isPressed: true);
    }

    private void UpdateToken(string? token, bool isPressed)
    {
        if (token is null || (isPressed ? !pressed.Add(token) : !pressed.Remove(token)))
        {
            return;
        }

        if (suppressDepth == 0)
        {
            onInputChanged(new ControllerInputChange(token, isPressed));
        }
    }
}
