using Avalonia;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.Tests.Input;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class GlobalControllerInputServiceTests
{
    [Fact]
    public async Task DispatchesConfiguredChordOnFirstRelease()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.Windows,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );
        GlobalInputActionTriggeredEventArgs? triggered = null;
        service.ActionTriggered += (_, eventArgs) => triggered = eventArgs;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);
        backend.Emit("B2", isPressed: false);

        Assert.NotNull(triggered);
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, triggered.Action);
        Assert.Equal("B1 B2", triggered.Chord);
    }

    [Fact]
    public async Task IgnoresChordOutsideApplicationAndGameContext()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxX11,
            new StubGameWindowTracker(),
            isApplicationActive: () => false,
            backend
        );
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);

        Assert.Equal(0, triggerCount);
    }

    [Fact]
    public async Task RoutesChordWhileEliteIsForeground()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.Windows,
            new StubGameWindowTracker(isForeground: true),
            isApplicationActive: () => false,
            backend
        );
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);

        Assert.Equal(1, triggerCount);
    }

    [Theory]
    [InlineData(OverlayHostKind.LinuxWayland)]
    [InlineData(OverlayHostKind.LinuxXWayland)]
    public async Task RoutesChordOnWaylandOrIsolatedXWaylandWhenGameWindowIsUntrackableAndEliteIsRunning(
        OverlayHostKind host
    )
    {
        var backend = new StubControllerInputBackend();
        bool gameRunning = true;
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            host,
            new StubGameWindowTracker(),
            isApplicationActive: () => false,
            backend,
            isGameRunning: () => gameRunning
        );
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);
        backend.Emit("B2", isPressed: false);
        Assert.Equal(1, triggerCount);

        gameRunning = false;
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);
        backend.Emit("B2", isPressed: false);
        Assert.Equal(1, triggerCount);
    }

    [Theory]
    [InlineData(OverlayHostKind.LinuxWayland)]
    [InlineData(OverlayHostKind.LinuxXWayland)]
    public async Task SuppressesWaylandAndXWaylandFallbackDuringTextEntry(OverlayHostKind host)
    {
        var backend = new StubControllerInputBackend();
        bool suppress = true;
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            host,
            new StubGameWindowTracker(),
            isApplicationActive: () => false,
            backend,
            isGameRunning: () => true,
            suppressShortcuts: () => suppress
        );
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);
        backend.Emit("B2", isPressed: false);
        Assert.Equal(0, triggerCount);

        suppress = false;
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);
        backend.Emit("B2", isPressed: false);
        Assert.Equal(1, triggerCount);
    }

    [Fact]
    public async Task IgnoresChordOnXWaylandWhenTrackableGameWindowIsUnfocused()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxXWayland,
            new StubGameWindowTracker(isAvailable: true, isForeground: false),
            isApplicationActive: () => false,
            backend,
            isGameRunning: () => true
        );
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);

        Assert.Equal(0, triggerCount);
    }

    [Theory]
    [InlineData(OverlayHostKind.Windows)]
    [InlineData(OverlayHostKind.LinuxX11)]
    public async Task IgnoresUntrackableFallbackOnWindowsAndX11(OverlayHostKind host)
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            host,
            new StubGameWindowTracker(),
            isApplicationActive: () => false,
            backend,
            isGameRunning: () => true
        );
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.Emit("B2", isPressed: true);
        backend.Emit("B1", isPressed: false);

        Assert.Equal(0, triggerCount);
    }

    [Fact]
    public async Task SendsInputToActiveShortcutCaptureInsteadOfActionRouter()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxX11,
            new StubGameWindowTracker(isForeground: true),
            isApplicationActive: () => false,
            backend
        );
        object owner = new object();
        List<ControllerInputChange> captured = [];
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;
        ShortcutCaptureSession.Begin(owner, captured.Add);
        try
        {
            service.Start();
            backend.Emit("B1", isPressed: true);
            backend.Emit("B2", isPressed: true);
            backend.Emit("B1", isPressed: false);

            Assert.Equal(3, captured.Count);
            Assert.Equal(0, triggerCount);
        }
        finally
        {
            ShortcutCaptureSession.End(owner);
        }
    }

    [Fact]
    public async Task CaptureClearsAChordStartedBeforeCaptureBegan()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxX11,
            new StubGameWindowTracker(isForeground: true),
            isApplicationActive: () => false,
            backend
        );
        object owner = new object();
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;
        service.Start();
        backend.Emit("B1", isPressed: true);

        ShortcutCaptureSession.Begin(owner, _ => { });
        try
        {
            backend.Emit("B1", isPressed: false);
        }
        finally
        {
            ShortcutCaptureSession.End(owner);
        }

        backend.Emit("B2", isPressed: true);
        backend.Emit("B2", isPressed: false);

        Assert.Equal(0, triggerCount);
    }

    [Fact]
    public async Task DisconnectClearsPartiallyPressedChord()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.Windows,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );
        int triggerCount = 0;
        service.ActionTriggered += (_, _) => triggerCount++;

        service.Start();
        backend.Emit("B1", isPressed: true);
        backend.ReportDisconnected();
        backend.Emit("B1", isPressed: false);

        Assert.Equal(0, triggerCount);
        Assert.Equal("Controller disconnected for testing.", service.Status);
    }

    [Fact]
    public async Task ChangingSelectedDeviceRestartsBackend()
    {
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.Windows,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );

        service.Start();
        service.Update(EnabledSettings() with { ControllerDeviceId = "controller-2" });
        await backend.WaitForStartCountAsync(2);

        Assert.Equal(["controller-1", "controller-2"], backend.StartedDeviceIds);
    }

    [Fact]
    public async Task DoesNotStartWithoutSupportedPlatformOrSelection()
    {
        var backend = new StubControllerInputBackend();
        await using var unsupported = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.Other,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );
        await using var unselected = new GlobalControllerInputService(
            EnabledSettings() with
            {
                ControllerDeviceId = null,
            },
            OverlayHostKind.Windows,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );

        unsupported.Start();
        unselected.Start();

        Assert.Empty(backend.StartedDeviceIds);
        Assert.Equal("Controller input is unavailable on this platform.", unsupported.Status);
        Assert.Equal("Select a controller before enabling controller input.", unselected.Status);
    }

    [Fact]
    public async Task RestartWaitsForThePreviousBackendToStop()
    {
        var backend = new BlockingStopControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxX11,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );

        service.Start();
        service.Update(EnabledSettings() with { ControllerDeviceId = "controller-2" });

        await backend.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(["controller-1"], backend.StartedDeviceIds);

        backend.AllowStop();
        await backend.SecondRunStarted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(["controller-1", "controller-2"], backend.StartedDeviceIds);
    }

    [Fact]
    public async Task DisposalWaitsForTheBackendToStop()
    {
        var backend = new BlockingStopControllerInputBackend();
        var tracker = new CountingGameWindowTracker();
        var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxX11,
            tracker,
            isApplicationActive: () => true,
            backend
        );

        service.Start();
        Task firstDisposal = DisposeAsTask(service);
        Task secondDisposal = DisposeAsTask(service);

        await backend.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Same(firstDisposal, secondDisposal);
        Assert.False(firstDisposal.IsCompleted);
        Assert.Equal(0, tracker.DisposeCount);

        backend.AllowStop();
        await Task.WhenAll(firstDisposal, secondDisposal).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, tracker.DisposeCount);
    }

    private static Task DisposeAsTask(GlobalControllerInputService service) => service.DisposeAsync().AsTask();

    [Fact]
    public async Task DisposalPreventsAQueuedRestart()
    {
        var backend = new BlockingStopControllerInputBackend();
        var service = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxX11,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );

        service.Start();
        service.Update(EnabledSettings() with { ControllerDeviceId = "controller-2" });
        await backend.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(2));

        Task disposal = service.DisposeAsync().AsTask();
        backend.AllowStop();
        await disposal.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(["controller-1"], backend.StartedDeviceIds);
    }

    [Fact]
    public async Task TracksIndependentChordsAndPerDeviceDisconnectsAcrossMultipleControllers()
    {
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.ToggleAllVisibility] = "B4";
        bindings[GlobalInputAction.ToggleVrOverlayInteraction] = "B4";
        bindings[GlobalInputAction.CopyNextBoxel] = "B1 B2";
        var bindingDevices = new Dictionary<GlobalInputAction, string>
        {
            [GlobalInputAction.ToggleAllVisibility] = "usb:stick",
            [GlobalInputAction.ToggleVrOverlayInteraction] = "usb:throttle",
            [GlobalInputAction.CopyNextBoxel] = "usb:stick",
        };
        GlobalInputSettings settings = GlobalInputSettings.Default with
        {
            ControllerEnabled = true,
            ControllerDeviceId = SdlControllerDeviceProvider.AllControllersId,
            Bindings = bindings,
            BindingDevices = bindingDevices,
        };
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            settings,
            OverlayHostKind.LinuxXWayland,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );
        List<GlobalInputActionTriggeredEventArgs> triggered = [];
        service.ActionTriggered += (_, args) => triggered.Add(args);

        service.Start();
        Assert.Equal([SdlControllerDeviceProvider.AllControllersId], backend.StartedDeviceIds);

        // Same button B4 pressed on stick vs throttle triggers their distinct actions.
        backend.Emit("B4", isPressed: true, "usb:stick");
        backend.Emit("B4", isPressed: false, "usb:stick");
        backend.Emit("B4", isPressed: true, "usb:throttle");
        backend.Emit("B4", isPressed: false, "usb:throttle");

        Assert.Equal(2, triggered.Count);
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, triggered[0].Action);
        Assert.Equal(GlobalInputAction.ToggleVrOverlayInteraction, triggered[1].Action);

        // Simultaneous partial chord on stick does not get disturbed when throttle disconnects.
        backend.Emit("B1", isPressed: true, "usb:stick");
        backend.Emit("B2", isPressed: true, "usb:throttle");
        backend.ReportDisconnected("usb:throttle", isConnected: true);
        backend.Emit("B2", isPressed: true, "usb:stick");
        backend.Emit("B2", isPressed: false, "usb:stick");
        backend.Emit("B1", isPressed: false, "usb:stick");

        Assert.Equal(3, triggered.Count);
        Assert.Equal(GlobalInputAction.CopyNextBoxel, triggered[2].Action);
    }

    [Fact]
    public async Task HotPluggingAnIdenticalControllerPreservesHeldChordAndSavedBaseBindingWithoutLeakingToDuplicate()
    {
        var hardware = new SdlControllerDeviceProvider.ControllerHardwareIdentity(0x045E, 0x028E, 0x0110);
        ControllerDeviceInfo singlePad = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                1,
                "Virtual Pad",
                "/dev/input/event5",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ])[0];
        ControllerDeviceInfo[] dualPads = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                1,
                "Virtual Pad",
                "/dev/input/event5",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "Virtual Pad",
                "/dev/input/event8",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ]);
        Assert.NotEqual(singlePad.Id, dualPads[0].Id);
        Assert.Null(dualPads[0].PreservedUniqueId);
        Assert.Null(dualPads[1].PreservedUniqueId);

        var host = new FakeSdlControllerMonitorHost { Discovered = [singlePad], GamepadInstances = { 1, 2 } };
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.ToggleAllVisibility] = "B4";
        var bindingDevices = new Dictionary<GlobalInputAction, string>
        {
            [GlobalInputAction.ToggleAllVisibility] = singlePad.Id,
        };
        GlobalInputSettings settings = GlobalInputSettings.Default with
        {
            ControllerEnabled = true,
            ControllerDeviceId = SdlControllerDeviceProvider.AllControllersId,
            Bindings = bindings,
            BindingDevices = bindingDevices,
        };
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            settings,
            OverlayHostKind.LinuxXWayland,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );
        List<GlobalInputActionTriggeredEventArgs> triggered = [];
        service.ActionTriggered += (_, args) => triggered.Add(args);
        service.Start();

        var eventBuffer = new SDL3.SDL.Event[8];
        using var session = new SdlMultiControllerSession(
            SdlControllerDeviceProvider.AllControllersId,
            host,
            backend.EmitChange,
            backend.EmitStatus
        );

        // Press B4 on A while A is the only Virtual Pad (Id = base USB ID).
        session.Step(eventBuffer, nowTicks: 0);
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.North, down: true));
        session.Step(eventBuffer, nowTicks: 50);

        // Identical controller B hot-plugs -> BuildDevices narrows both A and B to #path=... fallback IDs.
        host.Discovered = dualPads;
        host.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(2, SDL3.SDL.EventType.GamepadAdded));
        session.Step(eventBuffer, nowTicks: 100);
        session.Step(eventBuffer, nowTicks: 120);

        // Releasing B4 on A completes the held chord and still matches A's saved base binding.
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.North, down: false));
        session.Step(eventBuffer, nowTicks: 140);
        GlobalInputActionTriggeredEventArgs fired = Assert.Single(triggered);
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, fired.Action);

        // Pressing and releasing B4 on identical controller B must NOT trigger A's scoped action.
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: true));
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: false));
        session.Step(eventBuffer, nowTicks: 160);
        Assert.Single(triggered);

        // Controller A continues to match its preserved unique ID on subsequent presses.
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.North, down: true));
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.North, down: false));
        session.Step(eventBuffer, nowTicks: 180);
        Assert.Equal(2, triggered.Count);

        // Even if controller A is unplugged while identical controller B stays connected, B must NOT inherit A's base ID.
        ControllerDeviceInfo remainingB = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "Virtual Pad",
                "/dev/input/event8",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ])[0];
        host.DisconnectedInstances.Add(1);
        host.Discovered = [remainingB];
        session.Step(eventBuffer, nowTicks: 700);
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: true));
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: false));
        session.Step(eventBuffer, nowTicks: 720);
        Assert.Equal(2, triggered.Count);
    }

    [Fact]
    public void SingleDeviceModePreservesAlreadyOpenControllerAcrossDuplicateHotplug()
    {
        var hardware = new SdlControllerDeviceProvider.ControllerHardwareIdentity(0x045E, 0x028E, 0x0110);
        ControllerDeviceInfo singlePad = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                1,
                "Virtual Pad",
                "/dev/input/event5",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ])[0];
        ControllerDeviceInfo[] dualPads = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                1,
                "Virtual Pad",
                "/dev/input/event5",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "Virtual Pad",
                "/dev/input/event8",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ]);

        var host = new FakeSdlControllerMonitorHost { Discovered = [singlePad], GamepadInstances = { 1, 2 } };
        List<ControllerInputChange> changes = [];
        List<ControllerBackendStatus> statuses = [];
        var eventBuffer = new SDL3.SDL.Event[8];

        using var session = new SdlMultiControllerSession(singlePad.Id, host, changes.Add, statuses.Add);
        session.Step(eventBuffer, nowTicks: 0);
        Assert.Equal([1u], host.OpenedInstances);
        Assert.Empty(host.ClosedInstances);

        // Hot-plug identical controller B: BuildDevices changes A's Id to #path=... and MatchDevice(singlePad.Id) returns null.
        host.Discovered = dualPads;
        host.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(2, SDL3.SDL.EventType.GamepadAdded));
        session.Step(eventBuffer, nowTicks: 50);
        session.Step(eventBuffer, nowTicks: 100);

        Assert.Equal([1u], host.OpenedInstances);
        Assert.Empty(host.ClosedInstances);
        Assert.DoesNotContain(statuses, status => status.DisconnectedInstanceId is not null || !status.IsConnected);

        // Original selected controller A remains active and still matches the saved base ID.
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.North, down: true));
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: true));
        session.Step(eventBuffer, nowTicks: 120);

        ControllerInputChange emitted = Assert.Single(changes);
        Assert.Equal("B4", emitted.Token);
        Assert.Equal(1u, emitted.Device?.InstanceId);
        Assert.True(emitted.Device?.MatchesId(singlePad.Id));

        // When selected controller A later unplugs, BuildDevices widens remaining sibling B back to the base ID.
        // Single-device mode must fail closed and NOT open B or attribute B's buttons to A's selection.
        changes.Clear();
        ControllerDeviceInfo remainingB = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "Virtual Pad",
                "/dev/input/event8",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ])[0];
        Assert.Equal(singlePad.Id, remainingB.Id);
        host.DisconnectedInstances.Add(1);
        host.Discovered = [remainingB];
        session.Step(eventBuffer, nowTicks: 700);
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: true));
        host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: false));
        session.Step(eventBuffer, nowTicks: 720);

        Assert.Equal([1u], host.OpenedInstances);
        Assert.Equal([1u], host.ClosedInstances);
        Assert.Empty(changes);
        Assert.False(statuses[^1].IsConnected);
        Assert.Equal("Waiting for the selected controller...", statuses[^1].Message);

        // Starting a single-device session while both identical pads are already connected also fails closed if A unplugs.
        var ambiguousHost = new FakeSdlControllerMonitorHost { Discovered = dualPads, GamepadInstances = { 1, 2 } };
        using var ambiguousSession = new SdlMultiControllerSession(singlePad.Id, ambiguousHost, _ => { }, _ => { });
        ambiguousSession.Step(eventBuffer, nowTicks: 0);
        Assert.Empty(ambiguousHost.OpenedInstances);
        ambiguousHost.Discovered = [remainingB];
        ambiguousSession.Step(eventBuffer, nowTicks: 600);
        Assert.Empty(ambiguousHost.OpenedInstances);

        // Coalesced [GamepadAdded(B), GamepadRemoved(A)] between scans (going directly from [A] to [B]) also fails closed.
        var coalescedHost = new FakeSdlControllerMonitorHost { Discovered = [singlePad], GamepadInstances = { 1, 2 } };
        List<ControllerInputChange> coalescedChanges = [];
        using var coalescedSession = new SdlMultiControllerSession(
            singlePad.Id,
            coalescedHost,
            coalescedChanges.Add,
            _ => { }
        );
        coalescedSession.Step(eventBuffer, nowTicks: 0);
        Assert.Equal([1u], coalescedHost.OpenedInstances);

        coalescedHost.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(2, SDL3.SDL.EventType.GamepadAdded));
        coalescedHost.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(1, SDL3.SDL.EventType.GamepadRemoved));
        coalescedHost.DisconnectedInstances.Add(1);
        coalescedHost.Discovered = [remainingB];
        coalescedSession.Step(eventBuffer, nowTicks: 50);
        coalescedHost.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: true));
        coalescedSession.Step(eventBuffer, nowTicks: 600);

        Assert.Equal([1u], coalescedHost.OpenedInstances);
        Assert.Equal([1u], coalescedHost.ClosedInstances);
        Assert.Empty(coalescedChanges);

        // Coalesced raw-joystick [JoystickAdded(B), JoystickRemoved(A)] also fails closed.
        var joyCoalescedHost = new FakeSdlControllerMonitorHost { Discovered = [singlePad] };
        using var joyCoalescedSession = new SdlMultiControllerSession(
            singlePad.Id,
            joyCoalescedHost,
            _ => { },
            _ => { }
        );
        joyCoalescedSession.Step(eventBuffer, nowTicks: 0);
        joyCoalescedHost.QueuedEvents.Enqueue(MakeJoystickDeviceEvent(2, SDL3.SDL.EventType.JoystickAdded));
        joyCoalescedHost.QueuedEvents.Enqueue(MakeJoystickDeviceEvent(1, SDL3.SDL.EventType.JoystickRemoved));
        joyCoalescedHost.DisconnectedInstances.Add(1);
        joyCoalescedHost.Discovered = [remainingB];
        joyCoalescedSession.Step(eventBuffer, nowTicks: 50);
        Assert.Equal([1u], joyCoalescedHost.OpenedInstances);

        // Coalesced [GamepadAdded(B), GamepadRemoved(A)] in all-controllers mode narrows B to its fallback ID even if B's first open fails and retries.
        var allCoalescedHost = new FakeSdlControllerMonitorHost
        {
            Discovered = [singlePad],
            GamepadInstances = { 1, 2 },
            FailOpenInstances = { 2 },
        };
        List<ControllerInputChange> allCoalescedChanges = [];
        using var allCoalescedSession = new SdlMultiControllerSession(
            SdlControllerDeviceProvider.AllControllersId,
            allCoalescedHost,
            allCoalescedChanges.Add,
            _ => { }
        );
        allCoalescedSession.Step(eventBuffer, nowTicks: 0);
        allCoalescedHost.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(2, SDL3.SDL.EventType.GamepadAdded));
        allCoalescedHost.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(1, SDL3.SDL.EventType.GamepadRemoved));
        allCoalescedHost.DisconnectedInstances.Add(1);
        allCoalescedHost.Discovered = [remainingB];
        allCoalescedSession.Step(eventBuffer, nowTicks: 50);
        Assert.Equal([1u, 2u], allCoalescedHost.AttemptedOpenInstances);
        Assert.Equal([1u], allCoalescedHost.OpenedInstances);

        allCoalescedHost.FailOpenInstances.Remove(2);
        allCoalescedSession.Step(eventBuffer, nowTicks: 600);
        Assert.Equal([1u, 2u, 2u], allCoalescedHost.AttemptedOpenInstances);
        Assert.Equal([1u, 2u], allCoalescedHost.OpenedInstances);
        allCoalescedHost.QueuedEvents.Enqueue(MakeGamepadButtonEvent(2, SDL3.SDL.GamepadButton.North, down: true));
        allCoalescedSession.Step(eventBuffer, nowTicks: 650);

        ControllerInputChange siblingChange = Assert.Single(allCoalescedChanges);
        Assert.Equal(remainingB.FallbackId, siblingChange.DeviceId);
        Assert.False(siblingChange.Device?.MatchesId(singlePad.Id));

        // Disconnecting a pad with a held button and a queued [GamepadButtonUp, GamepadRemoved] batch cancels input
        // via GamepadRemoved alone (even while IsConnected still reports true) instead of firing a release.
        var disconnectReleaseHost = new FakeSdlControllerMonitorHost
        {
            Discovered = [singlePad],
            GamepadInstances = { 1 },
        };
        List<ControllerInputChange> disconnectReleaseChanges = [];
        List<ControllerBackendStatus> disconnectReleaseStatuses = [];
        using var disconnectReleaseSession = new SdlMultiControllerSession(
            singlePad.Id,
            disconnectReleaseHost,
            disconnectReleaseChanges.Add,
            disconnectReleaseStatuses.Add
        );
        disconnectReleaseSession.Step(eventBuffer, nowTicks: 0);
        disconnectReleaseHost.QueuedEvents.Enqueue(MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.North, down: true));
        disconnectReleaseSession.Step(eventBuffer, nowTicks: 50);
        Assert.Single(disconnectReleaseChanges);
        disconnectReleaseChanges.Clear();

        disconnectReleaseHost.QueuedEvents.Enqueue(
            MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.North, down: false)
        );
        disconnectReleaseHost.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(1, SDL3.SDL.EventType.GamepadRemoved));
        disconnectReleaseHost.Discovered = [];
        disconnectReleaseSession.Step(eventBuffer, nowTicks: 100);

        Assert.Empty(disconnectReleaseChanges);
        Assert.Contains(disconnectReleaseStatuses, status => status.DisconnectedInstanceId == 1u);

        // Conversely, removing A BEFORE a fresh instance connects ([GamepadRemoved(A), GamepadAdded(3)]) allows A to reconnect.
        ControllerDeviceInfo reconnectedA = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                3,
                "Virtual Pad",
                "/dev/input/event9",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ])[0];
        var reconnectHost = new FakeSdlControllerMonitorHost { Discovered = [singlePad], GamepadInstances = { 1, 3 } };
        using var reconnectSession = new SdlMultiControllerSession(singlePad.Id, reconnectHost, _ => { }, _ => { });
        reconnectSession.Step(eventBuffer, nowTicks: 0);
        reconnectHost.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(1, SDL3.SDL.EventType.GamepadRemoved));
        reconnectHost.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(3, SDL3.SDL.EventType.GamepadAdded));
        reconnectHost.DisconnectedInstances.Add(1);
        reconnectHost.Discovered = [reconnectedA];
        reconnectSession.Step(eventBuffer, nowTicks: 50);
        Assert.Equal([1u, 3u], reconnectHost.OpenedInstances);
    }

    [Fact]
    public async Task DisconnectingSdlControllerForwardsMatchingResetToShortcutCapture()
    {
        ShortcutCaptureSession.ResetForTesting();
        var pad = new ControllerDeviceInfo("usb:045e:028e:0110:Xbox Pad", "Xbox Pad", "Gamepad", 7);
        var backend = new StubControllerInputBackend();
        await using var service = new GlobalControllerInputService(
            EnabledSettings() with
            {
                ControllerDeviceId = SdlControllerDeviceProvider.AllControllersId,
            },
            OverlayHostKind.LinuxXWayland,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            backend
        );
        object owner = new();
        List<ControllerInputChange> captured = [];
        ShortcutCaptureSession.Begin(owner, captured.Add);
        try
        {
            service.Start();
            backend.Emit("B4", isPressed: true, pad.Id, pad);
            backend.ReportDisconnected(pad.Id, isConnected: true, disconnectedInstanceId: pad.InstanceId);

            Assert.Equal(2, captured.Count);
            Assert.True(captured[1].IsReset);
            Assert.Equal("#sdl:7", captured[1].TrackerKey);

            // Whole-backend disconnect forwards an SDL wildcard reset so non-VR captures unlock.
            captured.Clear();
            backend.ReportDisconnected(disconnectedDeviceId: null, isConnected: false);
            ControllerInputChange wildcardReset = Assert.Single(captured);
            Assert.True(wildcardReset.IsReset);
            Assert.Equal(SdlControllerDeviceProvider.AllControllersId, wildcardReset.TrackerKey);
        }
        finally
        {
            ShortcutCaptureSession.End(owner);
            ShortcutCaptureSession.ResetForTesting();
        }

        // Backend fault mid-capture also forwards an SDL wildcard reset so ShortcutCaptureBox cannot stay locked.
        var faultingBackend = new FaultingControllerInputBackend();
        await using var faultingService = new GlobalControllerInputService(
            EnabledSettings() with
            {
                ControllerDeviceId = SdlControllerDeviceProvider.AllControllersId,
            },
            OverlayHostKind.LinuxXWayland,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            faultingBackend
        );
        var faultResetReceived = new TaskCompletionSource<ControllerInputChange>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var statusStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        faultingService.StatusChanged += (_, _) =>
        {
            if (faultingService.Status.Contains("simulated backend fault", StringComparison.Ordinal))
            {
                statusStopped.TrySetResult();
            }
        };
        ShortcutCaptureSession.Begin(
            owner,
            change =>
            {
                if (change.IsReset)
                {
                    faultResetReceived.TrySetResult(change);
                }
            }
        );
        try
        {
            faultingService.Start();
            faultingBackend.Fail(new InvalidOperationException("simulated backend fault"));
            ControllerInputChange faultReset = await faultResetReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await statusStopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(faultReset.IsReset);
            Assert.Equal(SdlControllerDeviceProvider.AllControllersId, faultReset.TrackerKey);
        }
        finally
        {
            ShortcutCaptureSession.End(owner);
            ShortcutCaptureSession.ResetForTesting();
        }

        // Fault/restart interleaving: restarting while a prior run faults must not let the finishing observer clear
        // the replacement run's held chord or overwrite its active status.
        var restartBackend = new FaultingControllerInputBackend();
        await using var restartService = new GlobalControllerInputService(
            EnabledSettings(),
            OverlayHostKind.LinuxXWayland,
            new StubGameWindowTracker(),
            isApplicationActive: () => true,
            restartBackend
        );
        List<GlobalInputActionTriggeredEventArgs> restartTriggered = [];
        restartService.ActionTriggered += (_, args) => restartTriggered.Add(args);

        using var captureResetGate = new ManualResetEventSlim(initialState: false);
        var captureResetEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementStarting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var orderingLock = new Lock();
        List<string> ordering = [];
        List<ControllerInputChange> replacementCaptured = [];
        bool watchReplacementStarting = false;
        restartService.StatusChanged += (_, _) =>
        {
            if (
                Volatile.Read(ref watchReplacementStarting)
                && string.Equals(restartService.Status, "Starting controller input...", StringComparison.Ordinal)
            )
            {
                replacementStarting.TrySetResult();
            }
        };
        restartBackend.OnRunStarted = runNumber =>
        {
            if (runNumber == 2)
            {
                lock (orderingLock)
                {
                    ordering.Add("run2-started");
                }
            }
        };
        ShortcutCaptureSession.Begin(
            owner,
            change =>
            {
                if (change.IsReset)
                {
                    captureResetEntered.TrySetResult();
                    captureResetGate.Wait(TimeSpan.FromSeconds(2));
                    lock (orderingLock)
                    {
                        ordering.Add("cleanup-finished");
                    }

                    return;
                }

                replacementCaptured.Add(change);
            }
        );
        try
        {
            restartService.Start();
            await restartBackend.WaitForRunCountAsync(1);
            restartBackend.Fail(new InvalidOperationException("fault before restart"));
            await captureResetEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

            // Attempt to start a replacement run on another thread while Run 1's cleanup is still inside TryCapture:
            // wait until Start() has actually entered before asserting lifecycleLock keeps Run 2 blocked until cleanup finishes.
            Volatile.Write(ref watchReplacementStarting, true);
            var startReplacement = Task.Run(() => restartService.Start());
            await replacementStarting.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.WhenAny(startReplacement, Task.Delay(50));
            Assert.False(startReplacement.IsCompleted);
            Assert.False(restartBackend.HasRunCount(2));

            captureResetGate.Set();
            await startReplacement.WaitAsync(TimeSpan.FromSeconds(2));
            await restartBackend.WaitForRunCountAsync(2);
            lock (orderingLock)
            {
                Assert.Equal(["cleanup-finished", "run2-started"], ordering);
            }

            // Capture on Run 2 receives presses cleanly without any late reset from Run 1.
            restartBackend.Emit("B4", isPressed: true);
            Assert.Single(replacementCaptured);
        }
        finally
        {
            captureResetGate.Set();
            ShortcutCaptureSession.End(owner);
            ShortcutCaptureSession.ResetForTesting();
        }

        // Held chord on Run 2 resolves cleanly and Run 2's status is not clobbered by Run 1's fault message.
        restartBackend.Emit("B1", isPressed: true);
        restartBackend.Emit("B2", isPressed: true);
        restartBackend.Emit("B2", isPressed: false);
        GlobalInputActionTriggeredEventArgs restartedAction = Assert.Single(restartTriggered);
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, restartedAction.Action);
        Assert.Equal("Controller connected for testing.", restartService.Status);
    }

    [Fact]
    public void SdlMultiControllerSessionMonitorsMultipleDevicesWithHotplugSilentSyncAndAttribution()
    {
        var pad = new ControllerDeviceInfo("usb:045e:028e:0110:Xbox Pad", "Xbox Pad", "Gamepad", 1);
        var stick = new ControllerDeviceInfo("usb:231d:0200:0001:VKB Stick", "VKB Stick", "FlightStick", 2);
        var host = new FakeSdlControllerMonitorHost
        {
            Discovered = [pad, stick],
            GamepadInstances = { 1 },
            InitialGamepadButtons = { [1] = [SDL3.SDL.GamepadButton.North] }, // Held at attach -> suppressed!
            JoystickTokens = { [2] = ["B1"] }, // Latched switch at attach -> suppressed!
        };
        List<ControllerInputChange> changes = [];
        List<ControllerBackendStatus> statuses = [];
        var eventBuffer = new SDL3.SDL.Event[8];

        using (
            var session = new SdlMultiControllerSession(
                SdlControllerDeviceProvider.AllControllersId,
                host,
                changes.Add,
                statuses.Add
            )
        )
        {
            session.Step(eventBuffer, nowTicks: 0);
            Assert.Empty(changes); // Initial held button & latched toggle must not fire phantom presses!
            Assert.Contains(statuses, status => status.IsConnected && status.Message.Contains("2 controllers"));

            // Gamepad button down/up + trigger axis + raw joystick button press/release emit attributed changes.
            host.QueuedEvents.Enqueue(MakeGamepadButtonEvent(1, SDL3.SDL.GamepadButton.South, down: true));
            host.QueuedEvents.Enqueue(MakeGamepadAxisEvent(1, SDL3.SDL.GamepadAxis.RightTrigger, 32_000));
            host.JoystickTokens[2] = ["B1", "B4"];
            session.Step(eventBuffer, nowTicks: 100);

            Assert.Contains(changes, change => change.Token == "B1" && change.IsPressed && change.DeviceId == pad.Id);
            Assert.Contains(changes, change => change.Token == "RT" && change.IsPressed && change.DeviceId == pad.Id);
            Assert.Contains(changes, change => change.Token == "B4" && change.IsPressed && change.DeviceId == stick.Id);

            // Release B4 on stick; disconnect pad via GamepadRemoved + topology rescan.
            changes.Clear();
            host.JoystickTokens[2] = ["B1"];
            host.QueuedEvents.Enqueue(MakeGamepadDeviceEvent(1, SDL3.SDL.EventType.GamepadRemoved));
            host.DisconnectedInstances.Add(1);
            host.Discovered = [stick];
            session.Step(eventBuffer, nowTicks: 120);
            session.Step(eventBuffer, nowTicks: 140);

            Assert.Contains(
                changes,
                change => change.Token == "B4" && !change.IsPressed && change.DeviceId == stick.Id
            );
            Assert.Contains(statuses, status => status.DisconnectedDeviceId == pad.Id && status.IsConnected);
            Assert.Contains(statuses, status => status.Message == "Controller input is active: VKB Stick.");

            // Disconnect remaining stick -> waiting message for all controllers.
            host.Discovered = [];
            session.Step(eventBuffer, nowTicks: 1000);
            Assert.Contains(statuses, status => !status.IsConnected && status.DisconnectedDeviceId == stick.Id);
            Assert.Contains(
                statuses,
                status => !status.IsConnected && status.Message == "Waiting for a controller to connect..."
            );
        }

        // Single-device mode keeps open failures visible while retrying and switches to waiting once the device disappears.
        var singleHost = new FakeSdlControllerMonitorHost { Discovered = [stick], FailOpenInstances = { 2 } };
        List<ControllerBackendStatus> singleStatuses = [];
        using (var singleSession = new SdlMultiControllerSession(stick.Id, singleHost, _ => { }, singleStatuses.Add))
        {
            singleSession.Step(eventBuffer, nowTicks: 0);
            ControllerBackendStatus failure = Assert.Single(singleStatuses);
            Assert.Contains("Could not open VKB Stick", failure.Message);
            Assert.False(failure.IsConnected);

            singleHost.Discovered = [];
            singleSession.Step(eventBuffer, nowTicks: 600);
            Assert.Equal("Waiting for the selected controller...", singleStatuses[^1].Message);
        }

        // All-controller mode also reports open failures when no controller opened, and stays active when another opens.
        var allFailHost = new FakeSdlControllerMonitorHost { Discovered = [stick], FailOpenInstances = { 2 } };
        List<ControllerBackendStatus> allFailStatuses = [];
        using (
            var allFailSession = new SdlMultiControllerSession(
                SdlControllerDeviceProvider.AllControllersId,
                allFailHost,
                _ => { },
                allFailStatuses.Add
            )
        )
        {
            allFailSession.Step(eventBuffer, nowTicks: 0);
            ControllerBackendStatus failure = Assert.Single(allFailStatuses);
            Assert.Contains("Could not open VKB Stick", failure.Message);
            Assert.False(failure.IsConnected);

            allFailHost.Discovered = [pad, stick];
            allFailSession.Step(eventBuffer, nowTicks: 600);
            Assert.True(allFailStatuses[^1].IsConnected);
            Assert.Equal("Controller input is active: Xbox Pad.", allFailStatuses[^1].Message);
        }

        // Same-step controller replacement publishes a disconnect for instance 10 followed by a new active status.
        var swapPad1 = new ControllerDeviceInfo("usb:045e:028e:0110:Xbox Pad", "Xbox Pad", "Gamepad", 10);
        var swapPad2 = new ControllerDeviceInfo("usb:045e:028e:0110:Xbox Pad", "Xbox Pad", "Gamepad", 11);
        var swapHost = new FakeSdlControllerMonitorHost { Discovered = [swapPad1], GamepadInstances = { 10, 11 } };
        List<ControllerBackendStatus> swapStatuses = [];
        using (
            var swapSession = new SdlMultiControllerSession(
                SdlControllerDeviceProvider.AllControllersId,
                swapHost,
                _ => { },
                swapStatuses.Add
            )
        )
        {
            swapSession.Step(eventBuffer, nowTicks: 0);
            Assert.Equal("Controller input is active: Xbox Pad.", swapStatuses[^1].Message);

            int beforeSwapCount = swapStatuses.Count;
            swapHost.DisconnectedInstances.Add(10);
            swapHost.Discovered = [swapPad2];
            swapSession.Step(eventBuffer, nowTicks: 600);
            var swapDelta = swapStatuses.Skip(beforeSwapCount).ToList();
            Assert.Equal(2, swapDelta.Count);
            Assert.Equal(10u, swapDelta[0].DisconnectedInstanceId);
            Assert.True(swapDelta[1].IsConnected);
            Assert.Equal("Controller input is active: Xbox Pad.", swapDelta[1].Message);
        }

        // PeepEvents error surfaces as InvalidOperationException.
        var errorHost = new FakeSdlControllerMonitorHost { FailPeepEvents = true };
        using var errorSession = new SdlMultiControllerSession(
            SdlControllerDeviceProvider.AllControllersId,
            errorHost,
            _ => { },
            _ => { }
        );
        Assert.Throws<InvalidOperationException>(() => errorSession.Step(eventBuffer, nowTicks: 0));
    }

    private static SDL3.SDL.Event MakeGamepadButtonEvent(uint which, SDL3.SDL.GamepadButton button, bool down)
    {
        var ev = new SDL3.SDL.Event
        {
            Type = (uint)(down ? SDL3.SDL.EventType.GamepadButtonDown : SDL3.SDL.EventType.GamepadButtonUp),
        };
        ev.GButton.Which = which;
        ev.GButton.Button = (byte)button;
        ev.GButton.Down = down;
        return ev;
    }

    private static SDL3.SDL.Event MakeGamepadAxisEvent(uint which, SDL3.SDL.GamepadAxis axis, short value)
    {
        var ev = new SDL3.SDL.Event { Type = (uint)SDL3.SDL.EventType.GamepadAxisMotion };
        ev.GAxis.Which = which;
        ev.GAxis.Axis = (byte)axis;
        ev.GAxis.Value = value;
        return ev;
    }

    private static SDL3.SDL.Event MakeGamepadDeviceEvent(uint which, SDL3.SDL.EventType type)
    {
        var ev = new SDL3.SDL.Event { Type = (uint)type };
        ev.GDevice.Which = which;
        return ev;
    }

    private static SDL3.SDL.Event MakeJoystickDeviceEvent(uint which, SDL3.SDL.EventType type)
    {
        var ev = new SDL3.SDL.Event { Type = (uint)type };
        ev.JDevice.Which = which;
        return ev;
    }

    private sealed class FakeSdlControllerMonitorHost : ISdlControllerMonitorHost
    {
        public ControllerDeviceInfo[] Discovered { get; set; } = [];
        public HashSet<uint> GamepadInstances { get; } = [];
        public HashSet<uint> DisconnectedInstances { get; } = [];
        public HashSet<uint> FailOpenInstances { get; } = [];
        public List<uint> AttemptedOpenInstances { get; } = [];
        public List<uint> OpenedInstances { get; } = [];
        public List<uint> ClosedInstances { get; } = [];
        public Dictionary<uint, SDL3.SDL.GamepadButton[]> InitialGamepadButtons { get; } = [];
        public Dictionary<uint, HashSet<string>> JoystickTokens { get; } = [];
        public Queue<SDL3.SDL.Event> QueuedEvents { get; } = new();
        public bool FailPeepEvents { get; set; }

        public ControllerDeviceInfo[] DiscoverDevices() => Discovered;

        public SdlOpenController Open(ControllerDeviceInfo device)
        {
            AttemptedOpenInstances.Add(device.InstanceId);
            if (FailOpenInstances.Contains(device.InstanceId))
            {
                return new SdlOpenController(device, IntPtr.Zero, IntPtr.Zero);
            }

            OpenedInstances.Add(device.InstanceId);
            nint joystick = new((int)device.InstanceId);
            nint gamepad = GamepadInstances.Contains(device.InstanceId)
                ? new((int)device.InstanceId + 100)
                : IntPtr.Zero;
            return new SdlOpenController(device, joystick, gamepad);
        }

        public bool IsConnected(SdlOpenController controller) =>
            !DisconnectedInstances.Contains(controller.Device.InstanceId);

        public void Close(SdlOpenController controller)
        {
            if (controller.IsOpen)
            {
                ClosedInstances.Add(controller.Device.InstanceId);
            }
        }

        public void SynchronizeGamepadInitialState(SdlOpenController controller, SdlGamepadInputState state)
        {
            state.BeginBatch(suppressEvents: true);
            try
            {
                if (
                    InitialGamepadButtons.TryGetValue(
                        controller.Device.InstanceId,
                        out SDL3.SDL.GamepadButton[]? buttons
                    )
                )
                {
                    foreach (SDL3.SDL.GamepadButton button in buttons)
                    {
                        state.UpdateButton(button, isPressed: true);
                    }
                }
            }
            finally
            {
                state.EndBatch();
            }
        }

        public HashSet<string> ReadJoystickTokens(SdlOpenController controller) =>
            JoystickTokens.TryGetValue(controller.Device.InstanceId, out HashSet<string>? tokens) ? [.. tokens] : [];

        public int PeepEvents(SDL3.SDL.Event[] events)
        {
            if (FailPeepEvents)
            {
                return -1;
            }

            int count = 0;
            while (count < events.Length && QueuedEvents.TryDequeue(out SDL3.SDL.Event next))
            {
                events[count++] = next;
            }

            return count;
        }

        public string GetError() => "simulated SDL error";
    }

    private static GlobalInputSettings EnabledSettings()
    {
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.ToggleAllVisibility] = "B1 B2";
        return GlobalInputSettings.Default with
        {
            ControllerEnabled = true,
            ControllerDeviceId = "controller-1",
            Bindings = bindings,
        };
    }

    private sealed class StubControllerInputBackend : IControllerInputBackend
    {
        private Action<ControllerInputChange>? onInputChanged;
        private Action<ControllerBackendStatus>? onStatusChanged;
        private TaskCompletionSource startChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> StartedDeviceIds { get; } = [];

        public Task RunAsync(
            string deviceId,
            Action<ControllerInputChange> onInputChanged,
            Action<ControllerBackendStatus> onStatusChanged,
            CancellationToken cancellationToken
        )
        {
            lock (StartedDeviceIds)
            {
                StartedDeviceIds.Add(deviceId);
                startChanged.TrySetResult();
                startChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            this.onInputChanged = onInputChanged;
            this.onStatusChanged = onStatusChanged;
            onStatusChanged(new ControllerBackendStatus(IsConnected: true, "Controller connected for testing."));
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public async Task WaitForStartCountAsync(int count)
        {
            while (true)
            {
                Task changed;
                lock (StartedDeviceIds)
                {
                    if (StartedDeviceIds.Count >= count)
                    {
                        return;
                    }

                    changed = startChanged.Task;
                }

                await changed.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }

        public void EmitChange(ControllerInputChange change) => onInputChanged?.Invoke(change);

        public void EmitStatus(ControllerBackendStatus status) => onStatusChanged?.Invoke(status);

        public void Emit(string token, bool isPressed, string? deviceId = null, ControllerDeviceInfo? device = null)
        {
            onInputChanged?.Invoke(new ControllerInputChange(token, isPressed, deviceId, device?.Name, device));
        }

        public void ReportDisconnected(
            string? disconnectedDeviceId = null,
            bool isConnected = false,
            uint? disconnectedInstanceId = null
        )
        {
            onStatusChanged?.Invoke(
                new ControllerBackendStatus(
                    IsConnected: isConnected,
                    "Controller disconnected for testing.",
                    disconnectedDeviceId,
                    disconnectedInstanceId
                )
            );
        }
    }

    private sealed class BlockingStopControllerInputBackend : IControllerInputBackend
    {
        private readonly Lock startedDeviceIdsLock = new();
        private readonly List<string> startedDeviceIds = [];
        private readonly TaskCompletionSource cancellationObserved = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource allowStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource secondRunStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private int runCount;

        public IReadOnlyList<string> StartedDeviceIds
        {
            get
            {
                lock (startedDeviceIdsLock)
                {
                    return [.. startedDeviceIds];
                }
            }
        }

        public Task CancellationObserved => cancellationObserved.Task;

        public Task SecondRunStarted => secondRunStarted.Task;

        public async Task RunAsync(
            string deviceId,
            Action<ControllerInputChange> onInputChanged,
            Action<ControllerBackendStatus> onStatusChanged,
            CancellationToken cancellationToken
        )
        {
            lock (startedDeviceIdsLock)
            {
                startedDeviceIds.Add(deviceId);
            }
            int currentRun = Interlocked.Increment(ref runCount);
            if (currentRun > 1)
            {
                secondRunStarted.TrySetResult();
            }

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (currentRun == 1)
                {
                    cancellationObserved.TrySetResult();
                    await allowStop.Task;
                }
            }
        }

        public void AllowStop()
        {
            allowStop.TrySetResult();
        }
    }

    private sealed class StubGameWindowTracker(bool isForeground = false, bool isAvailable = false) : IGameWindowTracker
    {
        public GameWindowSnapshot GetSnapshot()
        {
            return isForeground || isAvailable
                ? new GameWindowSnapshot(
                    NativeHandle: (nint)1,
                    ProcessId: 1,
                    ClientBounds: new PixelRect(0, 0, 1, 1),
                    IsVisible: true,
                    IsForeground: isForeground
                )
                : GameWindowSnapshot.Unavailable;
        }

        public void Dispose() { }
    }

    private sealed class CountingGameWindowTracker : IGameWindowTracker
    {
        private int disposeCount;

        public int DisposeCount => Volatile.Read(ref disposeCount);

        public GameWindowSnapshot GetSnapshot()
        {
            return GameWindowSnapshot.Unavailable;
        }

        public void Dispose()
        {
            Interlocked.Increment(ref disposeCount);
        }
    }

    private sealed class FaultingControllerInputBackend : IControllerInputBackend
    {
        private readonly Lock sync = new();
        private TaskCompletionSource currentRunCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource runCountChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<ControllerInputChange>? onInputChanged;
        private int runCount;

        public Action<int>? OnRunStarted { get; set; }

        public Task RunAsync(
            string deviceId,
            Action<ControllerInputChange> onInputChanged,
            Action<ControllerBackendStatus> onStatusChanged,
            CancellationToken cancellationToken
        )
        {
            TaskCompletionSource completion;
            int currentRun;
            lock (sync)
            {
                runCount++;
                currentRun = runCount;
                this.onInputChanged = onInputChanged;
                completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                currentRunCompletion = completion;
                runCountChanged.TrySetResult();
                runCountChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            OnRunStarted?.Invoke(currentRun);
            onStatusChanged(new ControllerBackendStatus(IsConnected: true, "Controller connected for testing."));
            cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            return completion.Task;
        }

        public bool HasRunCount(int expected)
        {
            lock (sync)
            {
                return runCount >= expected;
            }
        }

        public async Task WaitForRunCountAsync(int expected)
        {
            while (true)
            {
                Task changed;
                lock (sync)
                {
                    if (runCount >= expected)
                    {
                        return;
                    }

                    changed = runCountChanged.Task;
                }

                await changed.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }

        public void Emit(string token, bool isPressed) =>
            onInputChanged?.Invoke(new ControllerInputChange(token, isPressed));

        public void Fail(Exception exception)
        {
            TaskCompletionSource completion;
            lock (sync)
            {
                completion = currentRunCompletion;
            }

            completion.TrySetException(exception);
        }
    }
}
