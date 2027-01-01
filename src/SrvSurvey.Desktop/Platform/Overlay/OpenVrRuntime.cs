using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OVRSharp.Math;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Localization;
using Valve.VR;

namespace SrvSurvey.Desktop.Platform.Overlay;

public interface IVrOverlayRuntime : IDisposable
{
    bool IsInitialized { get; }

    string DisplayName => "SteamVR/OpenVR";

    /// <summary>Maximum number of panels accepted in one frame.</summary>
    int MaximumOverlays => int.MaxValue;

    VrRuntimeResult CompleteFrame() => VrRuntimeResult.Success("Overlay frame completed.");

    VrRuntimeProbe Probe();

    VrRuntimeResult Initialize();

    VrRuntimeResult PublishOverlay(
        string plotterName,
        VrOverlayFrame frame,
        VrOverlayCalibration calibration,
        float alpha
    );

    VrRuntimeResult SetInteractionEnabled(bool enabled);

    IReadOnlyList<VrOverlayPointerEvent> PollPointerEvents();

    void SetVrShortcutsEnabled(bool enabled) { }

    IReadOnlyList<VrControllerButtonEvent> PollControllerButtons() => [];

    /// <summary>Names the one panel that has to be drawn above the other panels.</summary>
    void SetFrontPanel(string? plotterName) { }

    void RemoveOverlay(string plotterName);

    VrRuntimeResult ResetOrientation();

    bool TryGetHeadPose(out VrOverlayHeadPose? pose)
    {
        pose = null;
        return false;
    }

    /// <summary>Ties a point on a panel to the hand that clicked it. False when the runtime cannot follow hands.</summary>
    bool TryStartCarry(VrOverlayPointerEvent click) => false;

    /// <summary>
    /// How far the carried point has moved, in metres, since <see cref="TryStartCarry"/>.
    /// <paramref name="reach"/> comes back limited to what was possible.
    /// </summary>
    bool TryGetCarryMovement(ref float reach, out Vector3 movement)
    {
        movement = default;
        return false;
    }

    void Shutdown();
}

public sealed class OpenVrRuntime : IVrOverlayRuntime
{
    // Above every panel, but low enough that SteamVR still draws its laser dot on top.
    internal const uint ControlsOverlaySortOrder = 5u;
    internal const VROverlayFlags InteractionScrollFlag = VROverlayFlags.SendVRSmoothScrollEvents;
    internal const VROverlayFlags InteractionLaserFlag = VROverlayFlags.MakeOverlaysInteractiveIfVisible;
    private static readonly VROverlayFlags[] InteractionFlags = [InteractionScrollFlag, InteractionLaserFlag];

    private readonly LinuxVrRuntimeInspector linuxInspector;
    private readonly Func<bool> isCustomRuntime;
    private readonly Dictionary<string, ulong> handles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double X, double Y)> pointerPositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> pointerHeights = new(StringComparer.Ordinal);
    private CVRSystem? system;
    private CVROverlay? overlay;
    private float headsetYawOffset;
    private Matrix4x4 headsetOrientationOffset = Matrix4x4.Identity;
    private bool interactionEnabled;
    private uint nextFrameSortOrder;
    private string? frontPanel;
    private uint carryDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
    private Matrix4x4 carryStartHand = Matrix4x4.Identity;
    private Vector3 carryPoint;
    private LinuxPollNextOverlayEvent? linuxPollNextOverlayEvent;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal delegate bool LinuxPollNextOverlayEvent(ulong handle, ref VREvent_t_Packed result, uint size);

    public OpenVrRuntime(LinuxVrRuntimeInspector? linuxInspector = null, Func<bool>? isCustomRuntime = null)
    {
        this.linuxInspector = linuxInspector ?? LinuxVrRuntimeInspector.Default;
        this.isCustomRuntime = isCustomRuntime ?? (() => false);
    }

    internal delegate nint GetInterface(string version, ref EVRInitError error);

    internal Func<(CVRSystem? System, EVRInitError Error)> Connect { get; init; } =
        () =>
        {
            EVRInitError error = EVRInitError.None;
            CVRSystem vrSystem = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Overlay);
            return (vrSystem, error);
        };

    internal Func<CVROverlay?> GetOverlay { get; init; } = () => OpenVR.Overlay;
    internal GetInterface LoadInterface { get; init; } = OpenVR.GetGenericInterface;
    internal Action Disconnect { get; init; } = OpenVR.Shutdown;

    public bool IsInitialized => system is not null && overlay is not null;

    public bool TryGetHeadPose(out VrOverlayHeadPose? pose)
    {
        pose = null;
        if (system is null)
        {
            return false;
        }
        var poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
        system.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0, poses);
        if (!poses[0].bPoseIsValid)
        {
            return false;
        }
        pose = VrOverlayTransform.FromOpenVrHeadPose(
            poses[0].mDeviceToAbsoluteTracking,
            headsetYawOffset,
            headsetOrientationOffset
        );
        return true;
    }

    public bool TryStartCarry(VrOverlayPointerEvent click)
    {
        if (system is null || overlay is null || !handles.TryGetValue(click.PlotterName, out ulong handle))
        {
            return false;
        }

        uint device = click.Device;
        if (!IsController(system, device))
        {
            device = overlay.GetPrimaryDashboardDevice();
        }
        if (!IsController(system, device) || !TryGetDevicePose(system, device, out Matrix4x4 hand))
        {
            return false;
        }

        var coordinates = new HmdVector2_t
        {
            v0 = (float)click.X,
            v1 = pointerHeights.GetValueOrDefault(click.PlotterName) - (float)click.Y,
        };
        HmdMatrix34_t point = default;
        if (
            overlay.GetTransformForOverlayCoordinates(
                handle,
                ETrackingUniverseOrigin.TrackingUniverseStanding,
                coordinates,
                ref point
            ) != EVROverlayError.None
        )
        {
            return false;
        }

        carryDevice = device;
        carryStartHand = hand;
        carryPoint = new Vector3(point.m3, point.m7, point.m11);
        return true;
    }

    public bool TryGetCarryMovement(ref float reach, out Vector3 movement)
    {
        movement = default;
        if (system is null || !TryGetDevicePose(system, carryDevice, out Matrix4x4 hand))
        {
            return false;
        }

        movement = Vector3.Transform(
            VrOverlayTransform.GetHandCarryMovement(carryStartHand, hand, carryPoint, ref reach),
            Matrix4x4.Transpose(headsetOrientationOffset)
        );
        return true;
    }

    private static bool IsController(CVRSystem source, uint device) =>
        device < OpenVR.k_unMaxTrackedDeviceCount
        && source.GetTrackedDeviceClass(device) == ETrackedDeviceClass.Controller;

    private static bool TryGetDevicePose(CVRSystem source, uint device, out Matrix4x4 result)
    {
        var poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
        source.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0, poses);
        if (device >= poses.Length || !poses[device].bPoseIsValid)
        {
            result = Matrix4x4.Identity;
            return false;
        }

        result = ToRowVectorMatrix(poses[device].mDeviceToAbsoluteTracking);
        return true;
    }

    /// <summary>OpenVR multiplies matrix by vector, System.Numerics vector by matrix.</summary>
    internal static Matrix4x4 ToRowVectorMatrix(HmdMatrix34_t m) =>
        new(m.m0, m.m4, m.m8, 0, m.m1, m.m5, m.m9, 0, m.m2, m.m6, m.m10, 0, m.m3, m.m7, m.m11, 1);

    public VrRuntimeProbe Probe()
    {
        VrRuntimeProbe? safetyBlock = linuxInspector.CheckOpenVrSafety(isCustomRuntime());
        if (safetyBlock is not null)
        {
            Shutdown();
            return safetyBlock;
        }

        try
        {
            OpenVrNativeLibraryResolver.Register();
            if (!OpenVR.IsRuntimeInstalled())
            {
                return VrRuntimeProbe.RuntimeUnavailable("SteamVR/OpenVR is not installed or registered.");
            }

            return OpenVR.IsHmdPresent()
                ? VrRuntimeProbe.Ready()
                : VrRuntimeProbe.HeadsetUnavailable("SteamVR is available, but no ready headset was detected.");
        }
        catch (Exception exception)
            when (exception
                    is DllNotFoundException
                        or BadImageFormatException
                        or EntryPointNotFoundException
                        or TypeInitializationException
                        or InvalidOperationException
            )
        {
            return VrRuntimeProbe.RuntimeUnavailable("OpenVR could not be probed: " + exception.Message);
        }
    }

    public VrRuntimeResult Initialize()
    {
        if (IsInitialized)
        {
            return VrRuntimeResult.Success("OpenVR is active.");
        }

        VrRuntimeProbe? safetyBlock = linuxInspector.CheckOpenVrSafety(isCustomRuntime());
        if (safetyBlock is not null)
        {
            Shutdown();
            return VrRuntimeResult.Failure(safetyBlock.Message);
        }

        try
        {
            OpenVrNativeLibraryResolver.Register();
            (system, EVRInitError error) = Connect();
            overlay = system is null ? null : GetOverlay();
            if (error != EVRInitError.None || system is null || overlay is null)
            {
                Shutdown();
                return VrRuntimeResult.Failure($"OpenVR initialization failed: {error}.");
            }

            if (OperatingSystem.IsLinux())
            {
                nint table = LoadInterface(
                    OpenVR.IVROverlay_Version.Replace("IVROverlay_", "FnTable:IVROverlay_", StringComparison.Ordinal),
                    ref error
                );
                if (error != EVRInitError.None || table == 0)
                {
                    Shutdown();
                    return VrRuntimeResult.Failure($"OpenVR initialization failed: {error}.");
                }

                linuxPollNextOverlayEvent = Marshal.GetDelegateForFunctionPointer<LinuxPollNextOverlayEvent>(
                    Marshal.ReadIntPtr(
                        table,
                        (int)Marshal.OffsetOf<IVROverlay>(nameof(CVROverlay.PollNextOverlayEvent))
                    )
                );
            }

            headsetYawOffset = 0;
            headsetOrientationOffset = Matrix4x4.Identity;
            return VrRuntimeResult.Success("OpenVR is active.");
        }
        catch (Exception exception)
            when (exception
                    is DllNotFoundException
                        or BadImageFormatException
                        or EntryPointNotFoundException
                        or TypeInitializationException
                        or InvalidOperationException
            )
        {
            Shutdown();
            return VrRuntimeResult.Failure("OpenVR could not be initialized: " + exception.Message);
        }
    }

    public VrRuntimeResult PublishOverlay(
        string plotterName,
        VrOverlayFrame frame,
        VrOverlayCalibration calibration,
        float alpha
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plotterName);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(calibration);
        if (!IsInitialized || overlay is null)
        {
            return VrRuntimeResult.Failure("OpenVR is not active.");
        }

        if (frame.Width <= 0 || frame.Height <= 0 || frame.RgbaBytes.Length != checked(frame.Width * frame.Height * 4))
        {
            return VrRuntimeResult.Failure("The VR overlay frame is invalid.");
        }

        try
        {
            ulong handle = GetOrCreateHandle(plotterName);
            var mouseScale = new HmdVector2_t
            {
                v0 = (float)(frame.PointerWidth > 0 ? frame.PointerWidth : frame.Width),
                v1 = (float)(frame.PointerHeight > 0 ? frame.PointerHeight : frame.Height),
            };
            Check(overlay.SetOverlayMouseScale(handle, ref mouseScale));
            pointerHeights[plotterName] = mouseScale.v1;
            Check(
                overlay.SetOverlaySortOrder(
                    handle,
                    frontPanel is null && plotterName != VrOverlayCalibrationSession.ControlsPlotterName
                        ? ++nextFrameSortOrder
                        : ResolveOverlaySortOrder(plotterName, nextFrameSortOrder++, frontPanel)
                )
            );
            Check(overlay.SetOverlayAlpha(handle, Math.Clamp(alpha, 0, 1)));
            Check(overlay.SetOverlayWidthInMeters(handle, calibration.Scale / 10));
            var matrix = VrOverlayTransform
                .Create(calibration, headsetYawOffset, headsetOrientationOffset)
                .ToHmdMatrix34_t();
            Check(
                overlay.SetOverlayTransformAbsolute(
                    handle,
                    ETrackingUniverseOrigin.TrackingUniverseStanding,
                    ref matrix
                )
            );
            var pinned = GCHandle.Alloc(frame.RgbaBytes, GCHandleType.Pinned);
            try
            {
                Check(
                    overlay.SetOverlayRaw(handle, pinned.AddrOfPinnedObject(), (uint)frame.Width, (uint)frame.Height, 4)
                );
            }
            finally
            {
                pinned.Free();
            }

            Check(overlay.ShowOverlay(handle));
            return VrRuntimeResult.Success($"Published {plotterName} to OpenVR.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or OverflowException)
        {
            return VrRuntimeResult.Failure($"OpenVR rejected {plotterName}: {exception.Message}");
        }
    }

    public void RemoveOverlay(string plotterName)
    {
        if (overlay is null || !handles.Remove(plotterName, out ulong handle))
        {
            return;
        }

        _ = overlay.HideOverlay(handle);
        _ = overlay.DestroyOverlay(handle);
        pointerPositions.Remove(plotterName);
        pointerHeights.Remove(plotterName);
    }

    public VrRuntimeResult SetInteractionEnabled(bool enabled)
    {
        if (!IsInitialized || overlay is null)
        {
            return VrRuntimeResult.Failure("OpenVR is not active.");
        }

        VROverlayInputMethod previousMethod = ToInputMethod(interactionEnabled);
        VROverlayInputMethod nextMethod = ToInputMethod(enabled);
        (bool succeeded, string? error, bool rollbackFailed) = UpdateOverlayInputMethods(
            handles.Values.ToArray(),
            previousMethod,
            nextMethod,
            overlay.SetOverlayInputMethod,
            overlay.SetOverlayFlag
        );
        if (!succeeded)
        {
            if (rollbackFailed)
            {
                Shutdown();
            }

            return VrRuntimeResult.Failure(
                "OpenVR could not change overlay interaction: "
                    + error
                    + LocalizationCatalog.TranslateLabel(
                        rollbackFailed ? " The rollback failed, so the OpenVR runtime was shut down." : string.Empty
                    )
            );
        }

        interactionEnabled = enabled;
        return VrRuntimeResult.Success(
            enabled ? "VR overlay controller interaction is enabled." : "VR overlays are click-through again."
        );
    }

    internal static (bool Succeeded, string? Error, bool RollbackFailed) UpdateOverlayInputMethods(
        IReadOnlyList<ulong> overlayHandles,
        VROverlayInputMethod previousMethod,
        VROverlayInputMethod nextMethod,
        Func<ulong, VROverlayInputMethod, EVROverlayError> setInputMethod,
        Func<ulong, VROverlayFlags, bool, EVROverlayError>? setOverlayFlag = null
    )
    {
        ArgumentNullException.ThrowIfNull(overlayHandles);
        ArgumentNullException.ThrowIfNull(setInputMethod);

        var updatedHandles = new List<ulong>(overlayHandles.Count);
        var transition = new OverlayInteractionTransition(previousMethod, nextMethod, setInputMethod, setOverlayFlag);
        bool rollbackFailed = false;
        try
        {
            foreach (ulong handle in overlayHandles)
            {
                ApplyOverlayInteraction(handle, transition, ref rollbackFailed);
                updatedHandles.Add(handle);
            }

            return (true, null, false);
        }
        catch (InvalidOperationException exception)
        {
            for (int index = updatedHandles.Count - 1; index >= 0; index--)
            {
                rollbackFailed |= !TryRollbackOverlayInteraction(updatedHandles[index], transition);
            }

            return (false, exception.Message, rollbackFailed);
        }
    }

    private readonly record struct OverlayInteractionTransition(
        VROverlayInputMethod PreviousMethod,
        VROverlayInputMethod NextMethod,
        Func<ulong, VROverlayInputMethod, EVROverlayError> SetInputMethod,
        Func<ulong, VROverlayFlags, bool, EVROverlayError>? SetOverlayFlag
    )
    {
        public bool PreviousFlagsEnabled => PreviousMethod != VROverlayInputMethod.None;
        public bool NextFlagsEnabled => NextMethod != VROverlayInputMethod.None;
    }

    private static void ApplyOverlayInteraction(
        ulong handle,
        OverlayInteractionTransition transition,
        ref bool rollbackFailed
    )
    {
        if (transition.NextFlagsEnabled)
        {
            Check(transition.SetInputMethod(handle, transition.NextMethod));
            if (transition.SetOverlayFlag is null)
            {
                return;
            }

            try
            {
                ApplyInteractionFlags(handle, transition, true, ref rollbackFailed);
            }
            catch (InvalidOperationException)
            {
                rollbackFailed |= !TryInvoke(() => transition.SetInputMethod(handle, transition.PreviousMethod));
                throw;
            }

            return;
        }

        if (transition.SetOverlayFlag is not null)
        {
            ApplyInteractionFlags(handle, transition, false, ref rollbackFailed);
        }

        try
        {
            Check(transition.SetInputMethod(handle, transition.NextMethod));
        }
        catch (InvalidOperationException)
        {
            rollbackFailed |= !TryRestoreInteractionFlags(handle, transition, InteractionFlags);
            throw;
        }
    }

    private static void ApplyInteractionFlags(
        ulong handle,
        OverlayInteractionTransition transition,
        bool enabled,
        ref bool rollbackFailed
    )
    {
        int applied = 0;
        try
        {
            foreach (VROverlayFlags flag in InteractionFlags)
            {
                Check(transition.SetOverlayFlag!(handle, flag, enabled));
                applied++;
            }
        }
        catch (InvalidOperationException)
        {
            rollbackFailed |= !TryRestoreInteractionFlags(handle, transition, InteractionFlags.AsSpan(0, applied));
            throw;
        }
    }

    private static bool TryRollbackOverlayInteraction(ulong handle, OverlayInteractionTransition transition)
    {
        bool methodRestored = TryInvoke(() => transition.SetInputMethod(handle, transition.PreviousMethod));
        bool flagsRestored = TryRestoreInteractionFlags(handle, transition, InteractionFlags);
        return methodRestored && flagsRestored;
    }

    private static bool TryRestoreInteractionFlags(
        ulong handle,
        OverlayInteractionTransition transition,
        ReadOnlySpan<VROverlayFlags> flags
    )
    {
        if (transition.SetOverlayFlag is null)
        {
            return true;
        }
        bool ok = true;
        foreach (VROverlayFlags flag in flags)
        {
            ok &= TryInvoke(() => transition.SetOverlayFlag(handle, flag, transition.PreviousFlagsEnabled));
        }
        return ok;
    }

    private static bool TryInvoke(Func<EVROverlayError> call)
    {
        try
        {
            return call() == EVROverlayError.None;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public IReadOnlyList<VrOverlayPointerEvent> PollPointerEvents()
    {
        if (!interactionEnabled || overlay is null)
        {
            return [];
        }

        var events = new List<VrOverlayPointerEvent>();
        foreach ((string plotterName, ulong handle) in handles)
        {
            VREvent_t source = default;
            while (PollNextOverlayEvent(overlay, handle, ref source))
            {
                source = ToTopLeftOrigin(source, pointerHeights.GetValueOrDefault(plotterName));
                (double X, double Y) position = pointerPositions.GetValueOrDefault(plotterName);
                if (
                    TryCreatePointerEvent(plotterName, source, ref position, out VrOverlayPointerEvent? item)
                    && item is not null
                )
                {
                    pointerPositions[plotterName] = position;
                    events.Add(item);
                }

                source = default;
            }
        }

        return events;
    }

    public VrRuntimeResult ResetOrientation()
    {
        if (system is null)
        {
            return VrRuntimeResult.Failure("OpenVR is not active.");
        }

        var poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
        system.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0, poses);
        if (!poses[0].bPoseIsValid)
        {
            return VrRuntimeResult.Failure("The headset pose is not currently valid.");
        }

        headsetYawOffset = VrOverlayTransform.ExtractYaw(poses[0].mDeviceToAbsoluteTracking);
        headsetOrientationOffset = Matrix4x4.CreateFromAxisAngle(Vector3.UnitY, headsetYawOffset);
        return VrRuntimeResult.Success("Captured the current headset yaw as the overlay origin.");
    }

    public void Shutdown()
    {
        if (overlay is not null)
        {
            foreach (ulong handle in handles.Values)
            {
                _ = overlay.HideOverlay(handle);
                _ = overlay.DestroyOverlay(handle);
            }
        }

        handles.Clear();
        pointerPositions.Clear();
        pointerHeights.Clear();
        linuxPollNextOverlayEvent = null;
        if (system is not null)
        {
            Disconnect();
        }

        overlay = null;
        system = null;
        headsetYawOffset = 0;
        headsetOrientationOffset = Matrix4x4.Identity;
        interactionEnabled = false;
        nextFrameSortOrder = 0;
    }

    public void SetFrontPanel(string? plotterName) => frontPanel = plotterName;

    public VrRuntimeResult CompleteFrame()
    {
        nextFrameSortOrder = 0;
        return VrRuntimeResult.Success("Overlay frame completed.");
    }

    internal static uint ResolveOverlaySortOrder(string plotterName, uint publishIndex, string? frontPanel = null)
    {
        if (string.Equals(plotterName, VrOverlayCalibrationSession.ControlsPlotterName, StringComparison.Ordinal))
        {
            return ControlsOverlaySortOrder;
        }

        return string.Equals(plotterName, frontPanel, StringComparison.Ordinal)
            ? ControlsOverlaySortOrder - 1u
            : Math.Min(publishIndex + 1u, ControlsOverlaySortOrder - 2u);
    }

    public void Dispose()
    {
        Shutdown();
    }

    private ulong GetOrCreateHandle(string plotterName)
    {
        if (handles.TryGetValue(plotterName, out ulong handle))
        {
            return handle;
        }

        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plotterName)))[..16];
        EVROverlayError error = overlay!.CreateOverlay(
            $"com.ravencolonial.srvsurvey.{hash}",
            $"SrvSurvey {plotterName}",
            ref handle
        );
        Check(error);
        try
        {
            Check(overlay.SetOverlayInputMethod(handle, ToInputMethod(interactionEnabled)));
            Check(overlay.SetOverlayFlag(handle, InteractionScrollFlag, interactionEnabled));
            if (interactionEnabled)
            {
                Check(overlay.SetOverlayFlag(handle, InteractionLaserFlag, true));
            }
            handles[plotterName] = handle;
            return handle;
        }
        catch
        {
            _ = overlay.DestroyOverlay(handle);
            throw;
        }
    }

    private bool PollNextOverlayEvent(CVROverlay source, ulong handle, ref VREvent_t result) =>
        linuxPollNextOverlayEvent is null
            ? source.PollNextOverlayEvent(handle, ref result, (uint)Marshal.SizeOf<VREvent_t>())
            : PollLinuxEvent(linuxPollNextOverlayEvent, handle, ref result);

    // OVRSharp's own Linux path calls a delegate declared for the unpacked event. On modern .NET that
    // reads the packed one four bytes off, and mouse.x always arrives as 0.
    internal static bool PollLinuxEvent(LinuxPollNextOverlayEvent poll, ulong handle, ref VREvent_t result)
    {
        VREvent_t_Packed packed = default;
        if (!poll(handle, ref packed, (uint)Marshal.SizeOf<VREvent_t_Packed>()))
        {
            return false;
        }

        packed.Unpack(ref result);
        return true;
    }

    /// <summary>SteamVR measures mouse positions from the bottom left of an overlay, Avalonia from the top left.</summary>
    internal static VREvent_t ToTopLeftOrigin(VREvent_t source, float height)
    {
        if ((EVREventType)source.eventType == EVREventType.VREvent_MouseMove)
        {
            source.data.mouse.y = height - source.data.mouse.y;
        }

        return source;
    }

    internal static bool TryCreatePointerEvent(
        string plotterName,
        VREvent_t source,
        ref (double X, double Y) position,
        out VrOverlayPointerEvent? result
    )
    {
        VrOverlayPointerEventKind? kind = (EVREventType)source.eventType switch
        {
            EVREventType.VREvent_MouseMove => VrOverlayPointerEventKind.Move,
            EVREventType.VREvent_MouseButtonDown => ToButtonKind(source.data.mouse.button, pressed: true),
            EVREventType.VREvent_MouseButtonUp => ToButtonKind(source.data.mouse.button, pressed: false),
            EVREventType.VREvent_ScrollDiscrete or EVREventType.VREvent_ScrollSmooth => VrOverlayPointerEventKind.Wheel,
            EVREventType.VREvent_FocusLeave
            or EVREventType.VREvent_OverlayHidden
            or EVREventType.VREvent_DashboardActivated => VrOverlayPointerEventKind.Reset,
            _ => null,
        };
        if (kind is null)
        {
            result = null;
            return false;
        }

        if (kind == VrOverlayPointerEventKind.Move)
        {
            position = (source.data.mouse.x, source.data.mouse.y);
        }

        result = new VrOverlayPointerEvent(
            source.eventType == (uint)EVREventType.VREvent_DashboardActivated ? string.Empty : plotterName,
            kind.Value,
            position.X,
            position.Y,
            kind == VrOverlayPointerEventKind.Wheel ? FiniteOrZero(source.data.scroll.xdelta) : 0,
            kind == VrOverlayPointerEventKind.Wheel ? FiniteOrZero(source.data.scroll.ydelta) : 0,
            Math.Max(0, FiniteOrZero(source.eventAgeSeconds)) * 1000,
            source.trackedDeviceIndex
        );
        return true;
    }

    // SteamVR sometimes sends NaN as a smooth scroll amount.
    private static float FiniteOrZero(float value) => float.IsFinite(value) ? value : 0;

    private static VROverlayInputMethod ToInputMethod(bool enabled)
    {
        return enabled ? VROverlayInputMethod.Mouse : VROverlayInputMethod.None;
    }

    private static VrOverlayPointerEventKind? ToButtonKind(uint button, bool pressed)
    {
        return (EVRMouseButton)button switch
        {
            EVRMouseButton.Left => pressed
                ? VrOverlayPointerEventKind.LeftButtonDown
                : VrOverlayPointerEventKind.LeftButtonUp,
            EVRMouseButton.Right => pressed
                ? VrOverlayPointerEventKind.RightButtonDown
                : VrOverlayPointerEventKind.RightButtonUp,
            EVRMouseButton.Middle => pressed
                ? VrOverlayPointerEventKind.MiddleButtonDown
                : VrOverlayPointerEventKind.MiddleButtonUp,
            _ => null,
        };
    }

    private static void Check(EVROverlayError error)
    {
        if (error != EVROverlayError.None)
        {
            throw new InvalidOperationException(error.ToString());
        }
    }
}

public enum VrOverlayPointerEventKind
{
    Move,
    LeftButtonDown,
    LeftButtonUp,
    RightButtonDown,
    RightButtonUp,
    MiddleButtonDown,
    MiddleButtonUp,
    Wheel,
    Reset,
}

public sealed record VrOverlayPointerEvent(
    string PlotterName,
    VrOverlayPointerEventKind Kind,
    double X,
    double Y,
    double WheelX = 0,
    double WheelY = 0,
    double AgeMs = 0,
    uint Device = OpenVR.k_unTrackedDeviceIndexInvalid
);

public sealed record VrRuntimeResult(bool Succeeded, string Message)
{
    public static VrRuntimeResult Success(string message)
    {
        return new VrRuntimeResult(true, message);
    }

    public static VrRuntimeResult Failure(string message)
    {
        return new VrRuntimeResult(false, message);
    }
}

public sealed record VrRuntimeProbe(bool RuntimeAvailable, bool HeadsetPresent, string Message)
{
    public static VrRuntimeProbe Ready()
    {
        return new VrRuntimeProbe(true, true, "SteamVR and a headset are available.");
    }

    public static VrRuntimeProbe RuntimeUnavailable(string message)
    {
        return new VrRuntimeProbe(false, false, message);
    }

    public static VrRuntimeProbe HeadsetUnavailable(string message)
    {
        return new VrRuntimeProbe(true, false, message);
    }
}
