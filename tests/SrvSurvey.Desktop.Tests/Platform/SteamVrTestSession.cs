using System.Reflection;
using System.Runtime.InteropServices;
using SrvSurvey.Desktop.Platform.Overlay;
using Valve.VR;

namespace SrvSurvey.Desktop.Tests.Platform;

internal sealed class SteamVrTestSession : IDisposable
{
    private readonly nint table = Marshal.AllocHGlobal(Marshal.SizeOf<IVROverlay>());
    private readonly OpenVrRuntime.LinuxPollNextOverlayEvent poll;
    public Queue<VREvent_t> Events { get; } = new();
    public bool Tracking { get; set; } = true;
    public float HandX { get; set; }
    public uint DashboardDevice { get; init; } = OpenVR.k_unTrackedDeviceIndexInvalid;
    public HmdVector2_t Coordinates { get; private set; }
    public uint SortOrder { get; private set; }
    public bool Connected { get; private set; }
    public bool InterfaceAvailable { get; init; } = true;

    public SteamVrTestSession()
    {
        poll = Poll;
        Marshal.StructureToPtr(default(IVROverlay), table, false);
        Marshal.WriteIntPtr(
            table,
            (int)Marshal.OffsetOf<IVROverlay>("PollNextOverlayEvent"),
            Marshal.GetFunctionPointerForDelegate(poll)
        );
    }

    public VrOverlayRuntimeRouter CreateRouter(bool failOverlayLookup = false)
    {
        CVROverlay overlay = Bind<CVROverlay, IVROverlay>(
            (
                "CreateOverlay",
                (nint _, nint _, ref ulong handle) =>
                {
                    handle = 7;
                    return EVROverlayError.None;
                }
            ),
            ("SetOverlayInputMethod", (ulong _, VROverlayInputMethod _) => EVROverlayError.None),
            ("SetOverlayFlag", (ulong _, VROverlayFlags _, bool _) => EVROverlayError.None),
            ("SetOverlayMouseScale", (ulong _, ref HmdVector2_t _) => EVROverlayError.None),
            (
                "SetOverlaySortOrder",
                (ulong _, uint value) =>
                {
                    SortOrder = value;
                    return EVROverlayError.None;
                }
            ),
            ("SetOverlayAlpha", (ulong _, float _) => EVROverlayError.None),
            ("SetOverlayWidthInMeters", (ulong _, float _) => EVROverlayError.None),
            (
                "SetOverlayTransformAbsolute",
                (ulong _, ETrackingUniverseOrigin _, ref HmdMatrix34_t _) => EVROverlayError.None
            ),
            ("SetOverlayRaw", (ulong _, nint _, uint _, uint _, uint _) => EVROverlayError.None),
            ("ShowOverlay", (ulong _) => EVROverlayError.None),
            ("HideOverlay", (ulong _) => EVROverlayError.None),
            ("DestroyOverlay", (ulong _) => EVROverlayError.None),
            ("GetPrimaryDashboardDevice", () => DashboardDevice),
            (
                "GetTransformForOverlayCoordinates",
                (ulong _, ETrackingUniverseOrigin _, HmdVector2_t coordinates, ref HmdMatrix34_t point) =>
                {
                    Coordinates = coordinates;
                    point.m11 = -1;
                    return EVROverlayError.None;
                }
            ),
            ("PollNextOverlayEvent", (ulong _, ref VREvent_t result, uint _) => Events.TryDequeue(out result))
        );
        CVRSystem system = Bind<CVRSystem, IVRSystem>(
            (
                "GetTrackedDeviceClass",
                (uint index) => index == 4 ? ETrackedDeviceClass.Controller : ETrackedDeviceClass.Invalid
            ),
            (
                "GetDeviceToAbsoluteTrackingPose",
                (ETrackingUniverseOrigin _, float _, TrackedDevicePose_t[] poses, uint _) =>
                {
                    poses[4].bPoseIsValid = Tracking;
                    poses[4].mDeviceToAbsoluteTracking = new HmdMatrix34_t
                    {
                        m0 = 1,
                        m5 = 1,
                        m10 = 1,
                        m3 = HandX,
                    };
                }
            )
        );
        return new VrOverlayRuntimeRouter(
            () => VrPlatformProfileCatalog.SteamVrProfileId,
            (VrOverlayTransportKind _) =>
                new OpenVrRuntime(new LinuxVrRuntimeInspector(isLinux: () => false))
                {
                    Connect = () =>
                    {
                        Connected = true;
                        return (system, EVRInitError.None);
                    },
                    GetOverlay = () =>
                        failOverlayLookup ? throw new InvalidOperationException("Overlay unavailable") : overlay,
                    LoadInterface = (string version, ref EVRInitError _) =>
                        InterfaceAvailable && version == "FnTable:" + OpenVR.IVROverlay_Version ? table : 0,
                    Disconnect = () => Connected = false,
                }
        );
    }

    private bool Poll(ulong handle, ref VREvent_t_Packed result, uint size)
    {
        if (handle != 7 || size != 60 || !Events.TryDequeue(out VREvent_t item))
        {
            return false;
        }
        result = new VREvent_t_Packed(item);
        return true;
    }

    private static T Bind<T, TTable>(params (string Name, Delegate Callback)[] functions)
        where TTable : struct
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object bindings = default(TTable);
        foreach ((string name, Delegate callback) in functions)
        {
            FieldInfo slot = typeof(TTable).GetField(name, flags)!;
            slot.SetValue(bindings, callback.Method.CreateDelegate(slot.FieldType, callback.Target));
        }
        nint address = Marshal.AllocHGlobal(Marshal.SizeOf<TTable>());
        try
        {
            Marshal.StructureToPtr(bindings, address, false);
            return (T)Activator.CreateInstance(typeof(T), flags, null, [address], null)!;
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            GC.KeepAlive(bindings);
        }
    }

    public void Dispose() => Marshal.FreeHGlobal(table);
}
