using System.Reflection;
using System.Runtime.InteropServices;
using SrvSurvey.Desktop.Platform.Overlay;
using Valve.VR;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed class OpenVrRuntimeInteractionTests
{
    [Fact]
    public void InactiveRuntimeRejectsInteractionAndReturnsNoEvents()
    {
        using var runtime = new OpenVrRuntime();

        VrRuntimeResult result = runtime.SetInteractionEnabled(true);

        Assert.False(result.Succeeded);
        Assert.Contains("not active", result.Message);
        Assert.Empty(runtime.PollPointerEvents());
    }

    [Fact]
    public void InteractionUpdateRollsBackHandlesChangedBeforeFailure()
    {
        var calls = new List<(ulong Handle, VROverlayInputMethod Method)>();

        (bool succeeded, string? error, bool rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11, 22, 33],
            VROverlayInputMethod.None,
            VROverlayInputMethod.Mouse,
            (handle, method) =>
            {
                calls.Add((handle, method));
                return handle == 22 && method == VROverlayInputMethod.Mouse
                    ? EVROverlayError.InvalidHandle
                    : EVROverlayError.None;
            }
        );

        Assert.False(succeeded);
        Assert.Equal(EVROverlayError.InvalidHandle.ToString(), error);
        Assert.False(rollbackFailed);
        Assert.Equal(
            [(11UL, VROverlayInputMethod.Mouse), (22UL, VROverlayInputMethod.Mouse), (11UL, VROverlayInputMethod.None)],
            calls
        );
    }

    [Fact]
    public void InteractionUpdateReportsFailedRollback()
    {
        (bool succeeded, string? error, bool rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11, 22],
            VROverlayInputMethod.Mouse,
            VROverlayInputMethod.None,
            (handle, method) =>
            {
                if (handle == 22)
                {
                    return EVROverlayError.InvalidHandle;
                }

                return method == VROverlayInputMethod.Mouse ? EVROverlayError.PermissionDenied : EVROverlayError.None;
            }
        );

        Assert.False(succeeded);
        Assert.Equal(EVROverlayError.InvalidHandle.ToString(), error);
        Assert.True(rollbackFailed);
    }

    [Fact]
    public void InteractionUpdateSucceedsForEveryHandle()
    {
        var calls = new List<(ulong Handle, VROverlayInputMethod Method)>();

        (bool succeeded, string? error, bool rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11, 22],
            VROverlayInputMethod.None,
            VROverlayInputMethod.Mouse,
            (handle, method) =>
            {
                calls.Add((handle, method));
                return EVROverlayError.None;
            }
        );

        Assert.True(succeeded);
        Assert.Null(error);
        Assert.False(rollbackFailed);
        Assert.Equal([(11UL, VROverlayInputMethod.Mouse), (22UL, VROverlayInputMethod.Mouse)], calls);
    }

    [Fact]
    public void InteractionUpdateConfiguresScrollFlagAndRollsBackOnFlagFailure()
    {
        var methodCalls = new List<(ulong Handle, VROverlayInputMethod Method)>();
        var flagCalls = new List<(ulong Handle, VROverlayFlags Flag, bool Enabled)>();

        (bool succeeded, string? error, bool rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11, 22],
            VROverlayInputMethod.None,
            VROverlayInputMethod.Mouse,
            (handle, method) =>
            {
                methodCalls.Add((handle, method));
                return EVROverlayError.None;
            },
            (handle, flag, enabled) =>
            {
                flagCalls.Add((handle, flag, enabled));
                return EVROverlayError.None;
            }
        );

        Assert.True(succeeded);
        Assert.Null(error);
        Assert.False(rollbackFailed);
        Assert.Equal(
            [
                (11UL, OpenVrRuntime.InteractionScrollFlag, true),
                (11UL, VROverlayFlags.MakeOverlaysInteractiveIfVisible, true),
                (22UL, OpenVrRuntime.InteractionScrollFlag, true),
                (22UL, VROverlayFlags.MakeOverlaysInteractiveIfVisible, true),
            ],
            flagCalls
        );

        // If SetOverlayFlag fails on handle 22, both handle 22's input method and handle 11's method + scroll flag roll back.
        methodCalls.Clear();
        flagCalls.Clear();
        (succeeded, error, rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11, 22],
            VROverlayInputMethod.None,
            VROverlayInputMethod.Mouse,
            (handle, method) =>
            {
                methodCalls.Add((handle, method));
                return EVROverlayError.None;
            },
            (handle, flag, enabled) =>
            {
                flagCalls.Add((handle, flag, enabled));
                return handle == 22 && enabled ? EVROverlayError.InvalidHandle : EVROverlayError.None;
            }
        );

        Assert.False(succeeded);
        Assert.Equal(EVROverlayError.InvalidHandle.ToString(), error);
        Assert.False(rollbackFailed);
        Assert.Equal(
            [
                (11UL, VROverlayInputMethod.Mouse),
                (22UL, VROverlayInputMethod.Mouse),
                (22UL, VROverlayInputMethod.None),
                (11UL, VROverlayInputMethod.None),
            ],
            methodCalls
        );
        Assert.Equal(
            [
                (11UL, OpenVrRuntime.InteractionScrollFlag, true),
                (11UL, VROverlayFlags.MakeOverlaysInteractiveIfVisible, true),
                (22UL, OpenVrRuntime.InteractionScrollFlag, true),
                (11UL, OpenVrRuntime.InteractionScrollFlag, false),
                (11UL, VROverlayFlags.MakeOverlaysInteractiveIfVisible, false),
            ],
            flagCalls
        );

        // Disabling interaction clears scroll flag before setting input method to None, and rolls back scroll flag if method fails.
        methodCalls.Clear();
        flagCalls.Clear();
        (succeeded, error, rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11],
            VROverlayInputMethod.Mouse,
            VROverlayInputMethod.None,
            (handle, method) =>
            {
                methodCalls.Add((handle, method));
                return EVROverlayError.InvalidHandle;
            },
            (handle, flag, enabled) =>
            {
                flagCalls.Add((handle, flag, enabled));
                return EVROverlayError.None;
            }
        );
        Assert.False(succeeded);
        Assert.False(rollbackFailed);
        Assert.Equal(
            [
                (11UL, OpenVrRuntime.InteractionScrollFlag, false),
                (11UL, VROverlayFlags.MakeOverlaysInteractiveIfVisible, false),
                (11UL, OpenVrRuntime.InteractionScrollFlag, true),
                (11UL, VROverlayFlags.MakeOverlaysInteractiveIfVisible, true),
            ],
            flagCalls
        );
    }

    [Fact]
    public void LaserActivationFailureRestoresThePreviousInputAndScrollState()
    {
        VROverlayInputMethod method = VROverlayInputMethod.None;
        bool scrolling = false;
        (bool succeeded, string? error, bool rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11],
            VROverlayInputMethod.None,
            VROverlayInputMethod.Mouse,
            (_, value) =>
            {
                method = value;
                return EVROverlayError.None;
            },
            (_, flag, value) =>
            {
                if (flag == VROverlayFlags.MakeOverlaysInteractiveIfVisible && value)
                {
                    return EVROverlayError.InvalidParameter;
                }
                if (flag == OpenVrRuntime.InteractionScrollFlag)
                {
                    scrolling = value;
                }
                return EVROverlayError.None;
            }
        );

        Assert.False(succeeded);
        Assert.Equal(EVROverlayError.InvalidParameter.ToString(), error);
        Assert.False(rollbackFailed);
        Assert.Equal(VROverlayInputMethod.None, method);
        Assert.False(scrolling);
    }

    [Fact]
    public void DisablingInteractionReleasesTheNativeLaserMouseMode()
    {
        bool laserEnabled = true;
        VROverlayInputMethod method = VROverlayInputMethod.Mouse;
        (bool succeeded, _, bool rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11],
            VROverlayInputMethod.Mouse,
            VROverlayInputMethod.None,
            (_, value) =>
            {
                method = value;
                return EVROverlayError.None;
            },
            (_, flag, value) =>
            {
                if (flag == VROverlayFlags.MakeOverlaysInteractiveIfVisible)
                {
                    laserEnabled = value;
                }
                return EVROverlayError.None;
            }
        );

        Assert.True(succeeded);
        Assert.False(rollbackFailed);
        Assert.False(laserEnabled);
        Assert.Equal(VROverlayInputMethod.None, method);
    }

    [Fact]
    public void InteractionUpdateReportsRollbackException()
    {
        (bool succeeded, string? error, bool rollbackFailed) = OpenVrRuntime.UpdateOverlayInputMethods(
            [11, 22],
            VROverlayInputMethod.None,
            VROverlayInputMethod.Mouse,
            (handle, method) =>
            {
                if (handle == 22)
                {
                    return EVROverlayError.InvalidHandle;
                }

                return method == VROverlayInputMethod.None
                    ? throw new InvalidOperationException("Rollback failed.")
                    : EVROverlayError.None;
            }
        );

        Assert.False(succeeded);
        Assert.Equal(EVROverlayError.InvalidHandle.ToString(), error);
        Assert.True(rollbackFailed);
    }

    [Fact]
    public void MouseMoveUpdatesThePointerPosition()
    {
        VREvent_t source = CreateMouseEvent(EVREventType.VREvent_MouseMove, 12.5f, 34.25f, 0);
        (double X, double Y) position = (10, 11);

        bool converted = OpenVrRuntime.TryCreatePointerEvent(
            "PlotJumpInfo",
            source,
            ref position,
            out VrOverlayPointerEvent? result
        );

        Assert.True(converted);
        Assert.Equal(VrOverlayPointerEventKind.Move, result!.Kind);
        Assert.Equal((12.5, 34.25), position);
        Assert.Equal(12.5, result.X);
        Assert.Equal(34.25, result.Y);
    }

    [Theory]
    [InlineData(EVREventType.VREvent_FocusLeave, "PlotJumpInfo")]
    [InlineData(EVREventType.VREvent_OverlayHidden, "PlotJumpInfo")]
    [InlineData(EVREventType.VREvent_DashboardActivated, "")]
    public void InterruptedLaserInputCancelsHeldPanelInteraction(EVREventType eventType, string expectedPlotterName)
    {
        (double X, double Y) position = (12, 34);
        bool converted = OpenVrRuntime.TryCreatePointerEvent(
            "PlotJumpInfo",
            new VREvent_t { eventType = (uint)eventType },
            ref position,
            out VrOverlayPointerEvent? result
        );

        Assert.True(converted);
        Assert.Equal(VrOverlayPointerEventKind.Reset, result!.Kind);
        Assert.Equal(expectedPlotterName, result.PlotterName);
        Assert.Equal(0, result.WheelX);
        Assert.Equal(0, result.WheelY);
    }

    [Theory]
    [InlineData(EVREventType.VREvent_MouseButtonDown, EVRMouseButton.Left, VrOverlayPointerEventKind.LeftButtonDown)]
    [InlineData(EVREventType.VREvent_MouseButtonUp, EVRMouseButton.Left, VrOverlayPointerEventKind.LeftButtonUp)]
    [InlineData(EVREventType.VREvent_MouseButtonDown, EVRMouseButton.Right, VrOverlayPointerEventKind.RightButtonDown)]
    [InlineData(EVREventType.VREvent_MouseButtonUp, EVRMouseButton.Right, VrOverlayPointerEventKind.RightButtonUp)]
    [InlineData(
        EVREventType.VREvent_MouseButtonDown,
        EVRMouseButton.Middle,
        VrOverlayPointerEventKind.MiddleButtonDown
    )]
    [InlineData(EVREventType.VREvent_MouseButtonUp, EVRMouseButton.Middle, VrOverlayPointerEventKind.MiddleButtonUp)]
    public void MouseButtonsMapToAvaloniaFriendlyEvents(
        EVREventType eventType,
        EVRMouseButton button,
        VrOverlayPointerEventKind expected
    )
    {
        VREvent_t source = CreateMouseEvent(eventType, 2, 3, (uint)button);
        (double X, double Y) position = (10, 11);

        bool converted = OpenVrRuntime.TryCreatePointerEvent(
            "PlotJumpInfo",
            source,
            ref position,
            out VrOverlayPointerEvent? result
        );

        Assert.True(converted);
        Assert.Equal(expected, result!.Kind);
        Assert.Equal((10, 11), position);
        Assert.Equal(10, result.X);
        Assert.Equal(11, result.Y);
    }

    [Fact]
    public void ScrollKeepsTheLastPointerPositionAndPreservesBothAxes()
    {
        var source = new VREvent_t { eventType = (uint)EVREventType.VREvent_ScrollSmooth };
        source.data.scroll = new VREvent_Scroll_t { xdelta = -1.5f, ydelta = 2.25f };
        (double X, double Y) position = (40, 50);

        bool converted = OpenVrRuntime.TryCreatePointerEvent(
            "PlotJumpInfo",
            source,
            ref position,
            out VrOverlayPointerEvent? result
        );

        Assert.True(converted);
        Assert.Equal(VrOverlayPointerEventKind.Wheel, result!.Kind);
        Assert.Equal((40, 50), position);
        Assert.Equal(-1.5, result.WheelX);
        Assert.Equal(2.25, result.WheelY);
    }

    [Theory]
    [InlineData(float.NaN, 2.25f, 0, 2.25)]
    [InlineData(-1.5f, float.NaN, -1.5, 0)]
    [InlineData(float.PositiveInfinity, float.NegativeInfinity, 0, 0)]
    public void ScrollAmountsThatAreNotNumbersCountAsNoScroll(
        float xdelta,
        float ydelta,
        double expectedX,
        double expectedY
    )
    {
        var source = new VREvent_t { eventType = (uint)EVREventType.VREvent_ScrollSmooth };
        source.data.scroll = new VREvent_Scroll_t { xdelta = xdelta, ydelta = ydelta };
        (double X, double Y) position = (40, 50);

        Assert.True(
            OpenVrRuntime.TryCreatePointerEvent("PlotJumpInfo", source, ref position, out VrOverlayPointerEvent? result)
        );

        Assert.Equal(expectedX, result!.WheelX);
        Assert.Equal(expectedY, result.WheelY);
    }

    [Fact]
    public void UnrelatedOpenVrEventsAreIgnored()
    {
        var source = new VREvent_t { eventType = (uint)EVREventType.VREvent_OverlayShown };
        (double X, double Y) position = (4, 5);

        bool converted = OpenVrRuntime.TryCreatePointerEvent(
            "PlotJumpInfo",
            source,
            ref position,
            out VrOverlayPointerEvent? result
        );

        Assert.False(converted);
        Assert.Null(result);
        Assert.Equal((4, 5), position);
    }

    [Fact]
    public void UnknownOpenVrMouseButtonIsIgnored()
    {
        VREvent_t source = CreateMouseEvent(EVREventType.VREvent_MouseButtonDown, 2, 3, uint.MaxValue);
        (double X, double Y) position = (4, 5);

        bool converted = OpenVrRuntime.TryCreatePointerEvent(
            "PlotJumpInfo",
            source,
            ref position,
            out VrOverlayPointerEvent? result
        );

        Assert.False(converted);
        Assert.Null(result);
        Assert.Equal((4, 5), position);
    }

    [Fact]
    public void HeadsetUnavailableProbePreservesTheRuntimeAvailability()
    {
        var probe = VrRuntimeProbe.HeadsetUnavailable("Wake the headset.");

        Assert.True(probe.RuntimeAvailable);
        Assert.False(probe.HeadsetPresent);
        Assert.Equal("Wake the headset.", probe.Message);
    }

    [Fact]
    public void SortOrderKeepsCalibrationControlsStrictlyTopmostAndOrdersPreviewsByPublishIndex()
    {
        uint firstPreview = OpenVrRuntime.ResolveOverlaySortOrder("PlotBioStatus", 0);
        uint selectedPreview = OpenVrRuntime.ResolveOverlaySortOrder("PlotBioSystem", 1);
        uint controls = OpenVrRuntime.ResolveOverlaySortOrder(VrOverlayCalibrationSession.ControlsPlotterName, 0);
        uint saturatedPreview = OpenVrRuntime.ResolveOverlaySortOrder(
            "PlotJumpInfo",
            OpenVrRuntime.ControlsOverlaySortOrder + 50
        );

        Assert.True(firstPreview < selectedPreview);
        Assert.Equal(OpenVrRuntime.ControlsOverlaySortOrder, controls);
        Assert.True(selectedPreview < controls);
        Assert.True(saturatedPreview < controls);

        // The selected panel stays above its siblings, however many there are.
        uint front = OpenVrRuntime.ResolveOverlaySortOrder("PlotJumpInfo", 50, "PlotJumpInfo");
        Assert.True(saturatedPreview < front);
        Assert.True(front < controls);

        using var runtime = new OpenVrRuntime();
        Assert.True(runtime.CompleteFrame().Succeeded);
    }

    /// <summary>A stand-in for SteamVR, writing its Linux layout: type, device, age, then x, y and button from byte 12.</summary>
    [UnmanagedCallersOnly]
    private static byte WriteLinuxMouseEvent(ulong handle, nint buffer, uint size)
    {
        if (handle != 7 || size != 60)
        {
            return 0;
        }

        Marshal.WriteInt32(buffer, 0, (int)EVREventType.VREvent_MouseButtonDown);
        Marshal.WriteInt32(buffer, 4, 4);
        Marshal.WriteInt32(buffer, 12, BitConverter.SingleToInt32Bits(446));
        Marshal.WriteInt32(buffer, 16, BitConverter.SingleToInt32Bits(13));
        Marshal.WriteInt32(buffer, 20, (int)EVRMouseButton.Left);
        return 1;
    }

    [Fact]
    public void LinuxEventsKeepTheHorizontalPointerPosition()
    {
        nint steamVr = typeof(OpenVrRuntimeInteractionTests)
            .GetMethod(nameof(WriteLinuxMouseEvent), BindingFlags.NonPublic | BindingFlags.Static)!
            .MethodHandle.GetFunctionPointer();
        OpenVrRuntime.LinuxPollNextOverlayEvent poll =
            Marshal.GetDelegateForFunctionPointer<OpenVrRuntime.LinuxPollNextOverlayEvent>(steamVr);
        VREvent_t result = default;

        Assert.True(OpenVrRuntime.PollLinuxEvent(poll, 7, ref result));

        Assert.Equal((uint)EVREventType.VREvent_MouseButtonDown, result.eventType);
        Assert.Equal(4u, result.trackedDeviceIndex);
        Assert.Equal(446, result.data.mouse.x);
        Assert.Equal(13, result.data.mouse.y);
        Assert.Equal((uint)EVRMouseButton.Left, result.data.mouse.button);
    }

    [Fact]
    public void PointerHeightIsMeasuredFromTheTopOfThePanel()
    {
        VREvent_t move = CreateMouseEvent(EVREventType.VREvent_MouseMove, 12, 360, 0);
        Assert.Equal(34, OpenVrRuntime.ToTopLeftOrigin(move, 394).data.mouse.y);
        Assert.Equal(12, OpenVrRuntime.ToTopLeftOrigin(move, 394).data.mouse.x);

        var scroll = new VREvent_t { eventType = (uint)EVREventType.VREvent_ScrollSmooth };
        scroll.data.scroll.ydelta = 2;
        Assert.Equal(2, OpenVrRuntime.ToTopLeftOrigin(scroll, 394).data.scroll.ydelta);
    }

    [Fact]
    public void PublishedPanelRoutesTopLeftPointerInputAtItsLogicalSize()
    {
        using var steam = new SteamVrTestSession();
        using VrOverlayRuntimeRouter runtime = steam.CreateRouter();
        Assert.True(runtime.Initialize().Succeeded);
        Assert.True(runtime.SetInteractionEnabled(true).Succeeded);
        const string name = "PlotJumpInfo";
        var frame = new VrOverlayFrame(2, 2, new byte[16], 200, 100);
        var calibration = new VrOverlayCalibration(4, new(0, 0, 10), default);
        runtime.SetFrontPanel(name);
        Assert.True(runtime.PublishOverlay(name, frame, calibration, 1).Succeeded);
        Assert.Equal(4u, steam.SortOrder);
        steam.Events.Enqueue(CreateMouseEvent(EVREventType.VREvent_MouseMove, 35, 8, 0));
        steam.Events.Enqueue(CreateMouseEvent(EVREventType.VREvent_MouseButtonDown, 0, 0, (uint)EVRMouseButton.Left));

        VrOverlayPointerEvent click = Assert.Single(
            runtime.PollPointerEvents(),
            e => e.Kind == VrOverlayPointerEventKind.LeftButtonDown
        );
        Assert.Equal(name, click.PlotterName);
        Assert.Equal(35, click.X);
        Assert.Equal(92, click.Y);
        runtime.RemoveOverlay(name);
        Assert.Empty(runtime.PollPointerEvents());
    }

    [Fact]
    public void FailedOverlayLookupClosesTheNativeSession()
    {
        using var steam = new SteamVrTestSession();
        using VrOverlayRuntimeRouter runtime = steam.CreateRouter(failOverlayLookup: true);

        Assert.False(runtime.Initialize().Succeeded);
        Assert.False(steam.Connected);
    }

    [Fact]
    public void LinuxRejectsAnUnavailablePackedEventInterface()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var steam = new SteamVrTestSession { InterfaceAvailable = false };
        using VrOverlayRuntimeRouter runtime = steam.CreateRouter();
        Assert.False(runtime.Initialize().Succeeded);
        Assert.False(runtime.IsInitialized);
    }

    [Theory]
    [InlineData(4u, OpenVR.k_unTrackedDeviceIndexInvalid)]
    [InlineData(OpenVR.k_unTrackedDeviceIndexInvalid, 4u)]
    public void CarryUsesTheTrackedHandAndTheClickedSpot(uint device, uint dashboardDevice)
    {
        using var steam = new SteamVrTestSession { DashboardDevice = dashboardDevice };
        using VrOverlayRuntimeRouter runtime = steam.CreateRouter();
        const string name = "PlotJumpInfo";
        var click = new VrOverlayPointerEvent(name, VrOverlayPointerEventKind.LeftButtonUp, 35, 92, Device: device);
        Assert.False(runtime.TryStartCarry(click));
        Assert.True(runtime.Initialize().Succeeded);
        var frame = new VrOverlayFrame(2, 2, new byte[16], 200, 100);
        Assert.True(
            runtime.PublishOverlay(name, frame, new VrOverlayCalibration(4, new(0, 0, 10), default), 1).Succeeded
        );
        Assert.True(runtime.TryStartCarry(click));
        Assert.Equal(35, steam.Coordinates.v0);
        Assert.Equal(8, steam.Coordinates.v1);

        steam.HandX = 0.25f;
        float reach = 0.5f;
        Assert.True(runtime.TryGetCarryMovement(ref reach, out System.Numerics.Vector3 movement));
        Assert.Equal(new System.Numerics.Vector3(0.25f, 0, -0.5f), movement);
        steam.Tracking = false;
        Assert.False(runtime.TryGetCarryMovement(ref reach, out _));
        Assert.False(runtime.TryStartCarry(click));
    }

    private static VREvent_t CreateMouseEvent(EVREventType eventType, float x, float y, uint button)
    {
        var source = new VREvent_t { eventType = (uint)eventType };
        source.data.mouse = new VREvent_Mouse_t
        {
            x = x,
            y = y,
            button = button,
        };
        return source;
    }
}
