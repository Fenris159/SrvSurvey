using SDL3;
using SrvSurvey.Desktop.Input;

namespace SrvSurvey.Desktop.Tests.Input;

public sealed class ControllerDeviceProviderTests
{
    [Fact]
    public void BundledSdlRuntimeCanEnumerateWithoutHardware()
    {
        ControllerDeviceDiscoveryResult result = new SdlControllerDeviceProvider().Discover();

        Assert.True(result.IsAvailable, result.ErrorMessage);
    }

    [Theory]
    [InlineData(@"\\?\hid#vid_1234&pid_5678#7&123456&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}")]
    [InlineData("XInput#0")]
    [InlineData("/dev/input/by-id/usb-VKB_Gladiator-event-joystick")]
    public void PrefersStablePlatformPathForIdentity(string stablePath)
    {
        Assert.Equal(
            $"path:{stablePath}",
            SdlControllerDeviceProvider.CreateStableId(stablePath, 0x1234, 0x5678, 1, "HOTAS")
        );
    }

    [Theory]
    [InlineData("/dev/input/event24")]
    [InlineData("/dev/input/js1")]
    public void UsesHardwareIdentityInsteadOfVolatileLinuxInputPath(string volatilePath)
    {
        Assert.Equal(
            "usb:4711:0831:0001:WayVR X Button",
            SdlControllerDeviceProvider.CreateStableId(volatilePath, 0x4711, 0x0831, 1, "WayVR X Button")
        );
    }

    [Fact]
    public void FallsBackToHardwareIdentityWithoutPath()
    {
        Assert.Equal(
            "usb:1234:5678:0001:HOTAS",
            SdlControllerDeviceProvider.CreateStableId(path: null, 0x1234, 0x5678, 1, "HOTAS")
        );
    }

    [Fact]
    public void MatchesBothStableIdAndLegacyVolatileLinuxPath()
    {
        ControllerDeviceInfo wayvrButton = SdlControllerDeviceProvider.CreateDevice(
            1,
            "WayVR X Button",
            "/dev/input/event24",
            0x4711,
            0x0831,
            1,
            SDL.JoystickType.Gamepad
        );

        Assert.Equal("usb:4711:0831:0001:WayVR X Button", wayvrButton.Id);
        Assert.Equal("path:/dev/input/event24", wayvrButton.LegacyPathId);
        Assert.Same(wayvrButton, SdlControllerDeviceProvider.MatchDevice([wayvrButton], wayvrButton.Id));
        Assert.Same(wayvrButton, SdlControllerDeviceProvider.MatchDevice([wayvrButton], "path:/dev/input/event24"));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice([wayvrButton], "path:/dev/input/event27"));
    }

    [Fact]
    public void DisambiguatesDuplicateIdenticalLinuxControllersDeterministically()
    {
        ControllerDeviceInfo[] devices = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "T.16000M",
                "/dev/input/event8",
                0x044F,
                0xB10A,
                0x0500,
                SDL.JoystickType.FlightStick
            ),
            SdlControllerDeviceProvider.CreateDevice(
                1,
                "T.16000M",
                "/dev/input/event5",
                0x044F,
                0xB10A,
                0x0500,
                SDL.JoystickType.FlightStick
            ),
        ]);

        Assert.Equal(2, devices.Length);
        Assert.Equal("T.16000M (1)", devices[0].Name);
        Assert.Equal("usb:044f:b10a:0500:T.16000M", devices[0].Id);
        Assert.Equal("T.16000M (2)", devices[1].Name);
        Assert.Equal("usb:044f:b10a:0500:T.16000M#2", devices[1].Id);
        Assert.Same(devices[1], SdlControllerDeviceProvider.MatchDevice(devices, "usb:044f:b10a:0500:T.16000M#2"));
        Assert.Same(devices[1], SdlControllerDeviceProvider.MatchDevice(devices, "path:/dev/input/event8"));
    }
}
