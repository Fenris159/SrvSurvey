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
            SDL.JoystickType.Gamepad,
            new SdlControllerDeviceProvider.ControllerHardwareIdentity(0x4711, 0x0831, 1)
        );

        Assert.Equal("usb:4711:0831:0001:WayVR X Button", wayvrButton.Id);
        Assert.Equal("path:/dev/input/event24", wayvrButton.LegacyPathId);
        Assert.Same(wayvrButton, SdlControllerDeviceProvider.MatchDevice([wayvrButton], wayvrButton.Id));
        Assert.Same(wayvrButton, SdlControllerDeviceProvider.MatchDevice([wayvrButton], "path:/dev/input/event24"));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice([wayvrButton], "path:/dev/input/event27"));
    }

    [Fact]
    public void KeepsPersistentDuplicateLinuxControllerIdsAcrossRemovalAndNodeRenumbering()
    {
        var stickAHardware = new SdlControllerDeviceProvider.ControllerHardwareIdentity(
            0x044F,
            0xB10A,
            0x0500,
            PersistentDiscriminator: "phys=usb-0000:00:14.0-1/input0"
        );
        var stickBHardware = new SdlControllerDeviceProvider.ControllerHardwareIdentity(
            0x044F,
            0xB10A,
            0x0500,
            PersistentDiscriminator: "phys=usb-0000:00:14.0-2/input0"
        );

        ControllerDeviceInfo[] initial = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "T.16000M",
                "/dev/input/event8",
                SDL.JoystickType.FlightStick,
                stickBHardware
            ),
            SdlControllerDeviceProvider.CreateDevice(
                1,
                "T.16000M",
                "/dev/input/event5",
                SDL.JoystickType.FlightStick,
                stickAHardware
            ),
        ]);

        Assert.Equal(2, initial.Length);
        Assert.Equal("T.16000M (1)", initial[0].Name);
        Assert.Equal("usb:044f:b10a:0500:T.16000M:phys=usb-0000:00:14.0-1/input0", initial[0].Id);
        Assert.Equal("T.16000M (2)", initial[1].Name);
        Assert.Equal("usb:044f:b10a:0500:T.16000M:phys=usb-0000:00:14.0-2/input0", initial[1].Id);

        // Disconnecting controller A must leave controller B with its exact persisted ID and must not match A's ID to B.
        ControllerDeviceInfo[] onlyB = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "T.16000M",
                "/dev/input/event8",
                SDL.JoystickType.FlightStick,
                stickBHardware
            ),
        ]);
        Assert.Single(onlyB);
        Assert.Equal(initial[1].Id, onlyB[0].Id);
        Assert.Same(onlyB[0], SdlControllerDeviceProvider.MatchDevice(onlyB, initial[1].Id));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice(onlyB, initial[0].Id));

        // Swapping Linux event node numbers after reboot must keep each physical controller bound to its own ID.
        ControllerDeviceInfo[] renumbered = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                10,
                "T.16000M",
                "/dev/input/event8",
                SDL.JoystickType.FlightStick,
                stickAHardware
            ),
            SdlControllerDeviceProvider.CreateDevice(
                11,
                "T.16000M",
                "/dev/input/event5",
                SDL.JoystickType.FlightStick,
                stickBHardware
            ),
        ]);
        Assert.Equal(10u, SdlControllerDeviceProvider.MatchDevice(renumbered, initial[0].Id)?.InstanceId);
        Assert.Equal(11u, SdlControllerDeviceProvider.MatchDevice(renumbered, initial[1].Id)?.InstanceId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("phys=py-evdev-uinput")]
    public void DistinguishesDuplicateLinuxControllersWithoutDistinctDiscriminatorsAndRejectsAmbiguousId(
        string? sharedDiscriminator
    )
    {
        var hardware = new SdlControllerDeviceProvider.ControllerHardwareIdentity(
            0x045E,
            0x028E,
            0x0110,
            sharedDiscriminator
        );
        ControllerDeviceInfo[] both = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "Virtual Pad",
                "/dev/input/event8",
                SDL.JoystickType.Gamepad,
                hardware
            ),
            SdlControllerDeviceProvider.CreateDevice(
                1,
                "Virtual Pad",
                "/dev/input/event5",
                SDL.JoystickType.Gamepad,
                hardware
            ),
        ]);

        string ambiguousSharedId = SdlControllerDeviceProvider.CreateStableId(
            "/dev/input/event5",
            hardware.Vendor,
            hardware.Product,
            hardware.Version,
            "Virtual Pad",
            sharedDiscriminator
        );
        string expectedAId = $"{ambiguousSharedId}#path=/dev/input/event5";
        string expectedBId = $"{ambiguousSharedId}#path=/dev/input/event8";

        Assert.Equal(2, both.Length);
        Assert.Equal("Virtual Pad (1)", both[0].Name);
        Assert.Equal(expectedAId, both[0].Id);
        Assert.Equal("Virtual Pad (2)", both[1].Name);
        Assert.Equal(expectedBId, both[1].Id);
        Assert.Same(both[0], SdlControllerDeviceProvider.MatchDevice(both, expectedAId));
        Assert.Same(both[1], SdlControllerDeviceProvider.MatchDevice(both, expectedBId));
        Assert.Same(both[1], SdlControllerDeviceProvider.MatchDevice(both, "path:/dev/input/event8"));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice(both, ambiguousSharedId));

        // After device A disconnects, B still reconnects under its saved fallback ID, while A's fallback ID must not open B.
        ControllerDeviceInfo[] onlyB = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "Virtual Pad",
                "/dev/input/event8",
                SDL.JoystickType.Gamepad,
                hardware
            ),
        ]);
        Assert.Same(onlyB[0], SdlControllerDeviceProvider.MatchDevice(onlyB, expectedBId));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice(onlyB, expectedAId));

        // Colliding pathless devices fall back to distinct instance IDs, stay matched after duplicate removal, and reject the ambiguous base ID.
        ControllerDeviceInfo[] pathless = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(1, "Virtual Pad", null, SDL.JoystickType.Gamepad, hardware),
            SdlControllerDeviceProvider.CreateDevice(2, "Virtual Pad", null, SDL.JoystickType.Gamepad, hardware),
        ]);
        Assert.NotEqual(pathless[0].Id, pathless[1].Id);
        Assert.Same(pathless[1], SdlControllerDeviceProvider.MatchDevice(pathless, pathless[1].Id));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice(pathless, ambiguousSharedId));

        ControllerDeviceInfo[] onlyPathlessB = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(2, "Virtual Pad", null, SDL.JoystickType.Gamepad, hardware),
        ]);
        Assert.Same(onlyPathlessB[0], SdlControllerDeviceProvider.MatchDevice(onlyPathlessB, pathless[1].Id));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice(onlyPathlessB, pathless[0].Id));

        // Previously saved `:instance=` fallback IDs stay matchable both with duplicates and after duplicate removal.
        string legacyInstanceBId = $"{ambiguousSharedId}:instance=2";
        string legacyInstanceAId = $"{ambiguousSharedId}:instance=1";
        Assert.Same(pathless[1], SdlControllerDeviceProvider.MatchDevice(pathless, legacyInstanceBId));
        Assert.Same(onlyPathlessB[0], SdlControllerDeviceProvider.MatchDevice(onlyPathlessB, legacyInstanceBId));
        Assert.Null(SdlControllerDeviceProvider.MatchDevice(onlyPathlessB, legacyInstanceAId));
    }

    [Fact]
    public void ReadsLinuxSysfsPersistentDiscriminatorWithUniqPriority()
    {
        string sysfsRoot = Path.Combine(Path.GetTempPath(), $"srvsurvey-sysfs-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(sysfsRoot, "event5", "device"));
            File.WriteAllText(Path.Combine(sysfsRoot, "event5", "device", "uniq"), "SER-001\n");
            File.WriteAllText(Path.Combine(sysfsRoot, "event5", "device", "phys"), "usb-0000:00:14.0-1/input0\n");

            Directory.CreateDirectory(Path.Combine(sysfsRoot, "event8", "device"));
            File.WriteAllText(Path.Combine(sysfsRoot, "event8", "device", "uniq"), "   \n");
            File.WriteAllText(Path.Combine(sysfsRoot, "event8", "device", "phys"), "usb-0000:00:14.0-2/input0\n");

            Directory.CreateDirectory(Path.Combine(sysfsRoot, "js1", "device"));

            Assert.Equal(
                "uniq=SER-001",
                SdlControllerDeviceProvider.TryReadLinuxPersistentDiscriminator("/dev/input/event5", sysfsRoot)
            );
            Assert.Equal(
                "phys=usb-0000:00:14.0-2/input0",
                SdlControllerDeviceProvider.TryReadLinuxPersistentDiscriminator("/dev/input/event8", sysfsRoot)
            );
            Assert.Null(SdlControllerDeviceProvider.TryReadLinuxPersistentDiscriminator("/dev/input/js1", sysfsRoot));
            Assert.Null(
                SdlControllerDeviceProvider.TryReadLinuxPersistentDiscriminator("/dev/input/by-id/usb-stick", sysfsRoot)
            );
            Assert.Null(
                SdlControllerDeviceProvider.TryReadLinuxPersistentDiscriminator("/dev/input/event5!", sysfsRoot)
            );
        }
        finally
        {
            if (Directory.Exists(sysfsRoot))
            {
                Directory.Delete(sysfsRoot, recursive: true);
            }
        }
    }
}
