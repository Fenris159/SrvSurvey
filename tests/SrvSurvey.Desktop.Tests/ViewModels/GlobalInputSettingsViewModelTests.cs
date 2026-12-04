using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class GlobalInputSettingsViewModelTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-input-view-model-tests",
        Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void EightSharedTrackersKeepSixMiningLabelsAndLiveBindings()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.Windows);
        InputBindingViewModel[] trackers = viewModel
            .Bindings.Where(binding =>
                binding.Definition.Action is >= GlobalInputAction.Track1 and <= GlobalInputAction.Track8
            )
            .ToArray();
        Assert.Equal(8, trackers.Length);
        Assert.Equal(6, viewModel.MiningBindings.Count);
        for (int index = 0; index < trackers.Length; index++)
        {
            string expectedLabel = index < 6 ? $"Tracker/Mining Rig ({index + 1})" : $"Tracker ({index + 1})";
            Assert.Equal(expectedLabel, trackers[index].DisplayName);
            Assert.Equal($"ALT CTRL F{index + 1}", trackers[index].Chord);
            if (index < 6)
            {
                Assert.Same(trackers[index], viewModel.MiningBindings[index]);
                Assert.Equal($"Mining rig {index + 1}", viewModel.MiningBindings[index].MiningDisplayName);
            }
        }

        viewModel.MiningBindings[0].Chord = "CTRL X";
        Assert.Equal("CTRL X", trackers[0].Chord);
        trackers[0].Chord = "CTRL Y";
        Assert.Equal("CTRL Y", viewModel.MiningBindings[0].Chord);
    }

    [Fact]
    public void SavesKeyboardToggleAndNormalizedBinding()
    {
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        var store = new GlobalInputSettingsStore(path);
        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.Windows),
            new StubControllerDeviceProvider()
        );
        int changed = 0;
        viewModel.SettingsChanged += (_, _) => changed++;

        viewModel.KeyboardEnabled = true;
        viewModel.Bindings[0].Chord = "ctrl alt x";

        GlobalInputSettings loaded = store.Load();
        Assert.True(loaded.KeyboardEnabled);
        Assert.Equal("ALT CTRL X", loaded.Bindings[GlobalInputAction.ToggleAllVisibility]);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void InvalidBindingDoesNotReplaceActiveSetting()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.Windows);
        InputBindingViewModel binding = viewModel.Bindings[0];
        string original = viewModel.CurrentSettings.Bindings[GlobalInputAction.ToggleAllVisibility];
        int changed = 0;
        viewModel.SettingsChanged += (_, _) => changed++;

        binding.Chord = "CTRL A B";

        Assert.True(binding.HasValidationError);
        Assert.Equal(original, viewModel.CurrentSettings.Bindings[GlobalInputAction.ToggleAllVisibility]);
        Assert.Equal(0, changed);
    }

    /// <summary>Allows native Wayland users to enable compositor shortcut discovery.</summary>
    [Fact]
    public void NativeWaylandCanEnablePortalShortcuts()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.LinuxWayland);

        viewModel.KeyboardEnabled = true;

        Assert.True(viewModel.IsKeyboardAvailable);
        Assert.True(viewModel.KeyboardEnabled);
    }

    [Fact]
    public void XWaylandCanEnableKeyboardHook()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.LinuxXWayland);

        viewModel.KeyboardEnabled = true;

        Assert.True(viewModel.IsKeyboardAvailable);
        Assert.True(viewModel.KeyboardEnabled);
    }

    [Fact]
    public void RestoreDefaultsUpdatesEditedBindings()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.Windows);
        viewModel.Bindings[0].Chord = "ALT X";

        viewModel.ResetBindingsCommand.Execute(parameter: null);

        Assert.Equal(
            GlobalInputActionCatalog.Get(GlobalInputAction.ToggleAllVisibility).DefaultChord,
            viewModel.Bindings[0].Chord
        );
    }

    [Fact]
    public void SelectsAndEnablesDiscoveredController()
    {
        string path = Path.Combine(temporaryDirectory, "controller.json");
        var store = new GlobalInputSettingsStore(path);
        var provider = new StubControllerDeviceProvider(
            new ControllerDeviceInfo("path:controller-1", "Test HOTAS", "FlightStick - USB 1234:5678", 7)
        );
        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.Windows),
            provider
        );

        Assert.Equal(2, viewModel.ControllerDevices.Count);
        Assert.Equal(SdlControllerDeviceProvider.AllControllersId, viewModel.SelectedController?.Id);
        viewModel.SelectedController = viewModel.ControllerDevices[1];
        viewModel.ControllerEnabled = true;

        GlobalInputSettings loaded = store.Load();
        Assert.True(loaded.ControllerEnabled);
        Assert.True(viewModel.CanEnableControllerInput);
        Assert.Equal("path:controller-1", loaded.ControllerDeviceId);
        Assert.Equal("Found 1 connected controller.", viewModel.ControllerDiscoveryStatus);
    }

    [Fact]
    public void DefaultsToAllConnectedControllersAndPersistsWildcardWhenEnabled()
    {
        string path = Path.Combine(temporaryDirectory, "all-controllers.json");
        var store = new GlobalInputSettingsStore(path);
        var provider = new StubControllerDeviceProvider(
            new ControllerDeviceInfo("usb:231d:0200:0001:VKB Stick", "VKB Stick", "FlightStick - USB 231d:0200", 1),
            new ControllerDeviceInfo(
                "usb:3344:40cc:0001:Virpil Throttle",
                "Virpil Throttle",
                "FlightStick - USB 3344:40cc",
                2
            )
        );
        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            provider
        );

        Assert.Equal(SdlControllerDeviceProvider.AllControllersId, viewModel.SelectedController?.Id);
        Assert.True(viewModel.CanEnableControllerInput);
        Assert.Equal("Found 2 connected controllers.", viewModel.ControllerDiscoveryStatus);

        viewModel.ControllerEnabled = true;

        GlobalInputSettings loaded = store.Load();
        Assert.True(loaded.ControllerEnabled);
        Assert.Equal(SdlControllerDeviceProvider.AllControllersId, loaded.ControllerDeviceId);
    }

    [Fact]
    public void PreservesDisconnectedConfiguredControllerForReconnect()
    {
        string path = Path.Combine(temporaryDirectory, "reconnect.json");
        var store = new GlobalInputSettingsStore(path);
        store.Save(
            GlobalInputSettings.Default with
            {
                ControllerEnabled = true,
                ControllerDeviceId = "path:missing-controller",
            }
        );

        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxX11),
            new StubControllerDeviceProvider()
        );

        Assert.Equal(2, viewModel.ControllerDevices.Count);
        ControllerDeviceOptionViewModel device = viewModel.ControllerDevices[1];
        Assert.False(device.IsConnected);
        Assert.Equal(device, viewModel.SelectedController);
        Assert.True(viewModel.ControllerEnabled);
    }

    [Fact]
    public void MatchesLegacyLinuxPathToConnectedControllerAndPersistsStableIdWhenConfirmed()
    {
        string path = Path.Combine(temporaryDirectory, "legacy-linux-path.json");
        var store = new GlobalInputSettingsStore(path);
        store.Save(
            GlobalInputSettings.Default with
            {
                ControllerEnabled = true,
                ControllerDeviceId = "path:/dev/input/event24",
            }
        );
        var connectedDevice = new ControllerDeviceInfo(
            "usb:4711:0831:0001:WayVR X Button",
            "WayVR X Button",
            "Gamepad - USB 4711:0831",
            1,
            LegacyPathId: "path:/dev/input/event24"
        );

        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            new StubControllerDeviceProvider(connectedDevice)
        );

        Assert.Equal(2, viewModel.ControllerDevices.Count);
        ControllerDeviceOptionViewModel option = viewModel.ControllerDevices[1];
        Assert.True(option.IsConnected);
        Assert.Equal(connectedDevice.Id, option.Id);
        Assert.Equal(option, viewModel.SelectedController);

        // Matching a legacy volatile path immediately persists the upgraded stable USB ID without requiring ComboBox re-selection.
        Assert.Equal(connectedDevice.Id, viewModel.CurrentSettings.ControllerDeviceId);
        Assert.Equal(connectedDevice.Id, store.Load().ControllerDeviceId);
    }

    [Fact]
    public void RefreshingAfterReconnectMigratesSavedLegacyLinuxPathAndNotifiesRuntime()
    {
        string path = Path.Combine(temporaryDirectory, "legacy-linux-reconnect.json");
        var store = new GlobalInputSettingsStore(path);
        store.Save(
            GlobalInputSettings.Default with
            {
                ControllerEnabled = true,
                ControllerDeviceId = "path:/dev/input/event24",
            }
        );
        var provider = new MutableControllerDeviceProvider();
        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            provider
        );

        Assert.Equal("path:/dev/input/event24", store.Load().ControllerDeviceId);

        var connectedDevice = new ControllerDeviceInfo(
            "usb:4711:0831:0001:WayVR X Button",
            "WayVR X Button",
            "Gamepad - USB 4711:0831",
            1,
            LegacyPathId: "path:/dev/input/event24"
        );
        GlobalInputSettings? notified = null;
        viewModel.SettingsChanged += (_, args) => notified = args.Settings;
        provider.Devices = [connectedDevice];

        viewModel.RefreshControllersCommand.Execute(null);

        Assert.Equal(connectedDevice.Id, store.Load().ControllerDeviceId);
        Assert.Equal(connectedDevice.Id, notified?.ControllerDeviceId);
        Assert.True(viewModel.SelectedController?.IsConnected);
    }

    [Fact]
    public void KeepsFallbackIdentityAcrossDisconnectRefreshAndReconnectForDuplicateControllers()
    {
        string path = Path.Combine(temporaryDirectory, "duplicate-no-discriminator.json");
        var store = new GlobalInputSettingsStore(path);
        store.Save(
            GlobalInputSettings.Default with
            {
                ControllerEnabled = true,
                ControllerDeviceId = "path:/dev/input/event8",
            }
        );
        var hardware = new SdlControllerDeviceProvider.ControllerHardwareIdentity(0x045E, 0x028E, 0x0110);
        ControllerDeviceInfo[] bothDevices = SdlControllerDeviceProvider.BuildDevices([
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
        ControllerDeviceInfo[] onlyDeviceB = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(
                2,
                "Virtual Pad",
                "/dev/input/event8",
                SDL3.SDL.JoystickType.Gamepad,
                hardware
            ),
        ]);
        string expectedAId = bothDevices[0].Id;
        string expectedBId = bothDevices[1].Id;
        var provider = new MutableControllerDeviceProvider { Devices = bothDevices };

        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            provider
        );

        // Legacy event8 migrates to B's distinct fallback ID and stays selectable independently from A.
        Assert.Equal(3, viewModel.ControllerDevices.Count);
        Assert.Equal(expectedBId, viewModel.SelectedController?.Id);
        Assert.Equal(expectedBId, store.Load().ControllerDeviceId);

        viewModel.SelectedController = viewModel.ControllerDevices[1];
        Assert.Equal(expectedAId, viewModel.SelectedController?.Id);
        Assert.Equal(expectedAId, store.Load().ControllerDeviceId);

        viewModel.SelectedController = viewModel.ControllerDevices[2];
        Assert.Equal(expectedBId, viewModel.SelectedController?.Id);
        Assert.Equal(expectedBId, store.Load().ControllerDeviceId);

        // Disconnecting A and refreshing must preserve B's fallback ID instead of downgrading to a temporarily unique shared USB ID.
        provider.Devices = onlyDeviceB;
        viewModel.RefreshControllersCommand.Execute(null);
        Assert.True(viewModel.SelectedController?.IsConnected);
        Assert.Equal(expectedBId, viewModel.SelectedController?.Id);
        Assert.Equal(expectedBId, store.Load().ControllerDeviceId);

        // Reconnecting A and refreshing must keep B connected and selected.
        provider.Devices = bothDevices;
        viewModel.RefreshControllersCommand.Execute(null);
        Assert.True(viewModel.SelectedController?.IsConnected);
        Assert.Equal(expectedBId, viewModel.SelectedController?.Id);
        Assert.Equal(expectedBId, store.Load().ControllerDeviceId);
        Assert.Same(
            bothDevices[1],
            SdlControllerDeviceProvider.MatchDevice(bothDevices, store.Load().ControllerDeviceId)
        );
    }

    [Fact]
    public void KeepsPathlessFallbackIdentityAcrossDisconnectRefreshAndReconnect()
    {
        string path = Path.Combine(temporaryDirectory, "duplicate-pathless.json");
        var store = new GlobalInputSettingsStore(path);
        var hardware = new SdlControllerDeviceProvider.ControllerHardwareIdentity(0x045E, 0x028E, 0x0110);
        ControllerDeviceInfo[] bothDevices = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(1, "Virtual Pad", null, SDL3.SDL.JoystickType.Gamepad, hardware),
            SdlControllerDeviceProvider.CreateDevice(2, "Virtual Pad", null, SDL3.SDL.JoystickType.Gamepad, hardware),
        ]);
        ControllerDeviceInfo[] onlyDeviceB = SdlControllerDeviceProvider.BuildDevices([
            SdlControllerDeviceProvider.CreateDevice(2, "Virtual Pad", null, SDL3.SDL.JoystickType.Gamepad, hardware),
        ]);
        var provider = new MutableControllerDeviceProvider { Devices = bothDevices };

        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            provider
        );
        viewModel.SelectedController = viewModel.ControllerDevices[2];
        string expectedBId = bothDevices[1].Id;
        Assert.Equal(expectedBId, store.Load().ControllerDeviceId);

        provider.Devices = onlyDeviceB;
        viewModel.RefreshControllersCommand.Execute(null);
        Assert.True(viewModel.SelectedController?.IsConnected);
        Assert.Equal(expectedBId, viewModel.SelectedController?.Id);
        Assert.Equal(expectedBId, store.Load().ControllerDeviceId);

        provider.Devices = bothDevices;
        viewModel.RefreshControllersCommand.Execute(null);
        Assert.True(viewModel.SelectedController?.IsConnected);
        Assert.Equal(expectedBId, viewModel.SelectedController?.Id);
        Assert.Equal(expectedBId, store.Load().ControllerDeviceId);

        // A previously saved `:instance=2` fallback ID also matches and migrates cleanly to `#instance=2` even when only B is connected.
        string legacyInstancePath = Path.Combine(temporaryDirectory, "legacy-instance-pathless.json");
        var legacyStore = new GlobalInputSettingsStore(legacyInstancePath);
        legacyStore.Save(
            GlobalInputSettings.Default with
            {
                ControllerEnabled = true,
                ControllerDeviceId = expectedBId.Replace("#instance=", ":instance=", StringComparison.Ordinal),
            }
        );
        var legacyProvider = new MutableControllerDeviceProvider { Devices = onlyDeviceB };
        var legacyViewModel = new GlobalInputSettingsViewModel(
            legacyStore,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            legacyProvider
        );
        Assert.True(legacyViewModel.SelectedController?.IsConnected);
        Assert.Equal(expectedBId, legacyViewModel.SelectedController?.Id);
        Assert.Equal(expectedBId, legacyStore.Load().ControllerDeviceId);

        legacyProvider.Devices = bothDevices;
        legacyViewModel.RefreshControllersCommand.Execute(null);
        Assert.True(legacyViewModel.SelectedController?.IsConnected);
        Assert.Equal(expectedBId, legacyViewModel.SelectedController?.Id);
    }

    [Fact]
    public void ControllerCannotBeEnabledWithoutSelectionOrOnUnsupportedHost()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.Windows);
        viewModel.SelectedController = null;
        viewModel.ControllerEnabled = true;

        Assert.False(viewModel.ControllerEnabled);
        Assert.False(viewModel.CanEnableControllerInput);

        GlobalInputSettingsViewModel unsupported = Create(OverlayHostKind.Other);
        unsupported.ControllerEnabled = true;
        Assert.False(unsupported.ControllerEnabled);
        Assert.False(unsupported.CanEnableControllerInput);
        Assert.Empty(unsupported.ControllerDevices);
    }

    [Fact]
    public void TracksPerBindingDeviceLabelsPersistenceReconnectRefreshAndReset()
    {
        string path = Path.Combine(temporaryDirectory, "per-binding-devices.json");
        var store = new GlobalInputSettingsStore(path);
        var stick = new ControllerDeviceInfo(
            "usb:231d:0200:0001:VKB Gladiator",
            "VKB Gladiator",
            "FlightStick - USB 231d:0200",
            1
        );
        var provider = new MutableControllerDeviceProvider { Devices = [stick] };
        var viewModel = new GlobalInputSettingsViewModel(
            store,
            OverlayPlatformCapabilities.ForHost(OverlayHostKind.LinuxXWayland),
            provider
        );

        InputBindingViewModel vrToggle = viewModel.Bindings.Single(binding =>
            binding.Definition.Action == GlobalInputAction.ToggleVrOverlayInteraction
        );
        Assert.Empty(vrToggle.DeviceLabel);
        Assert.False(vrToggle.HasDeviceLabel);

        // Bind SDL button scoped to VKB Gladiator.
        vrToggle.Chord = "B4";
        Assert.Equal("Device: Any connected controller", vrToggle.DeviceLabel);
        vrToggle.DeviceId = stick.Id;
        Assert.Equal("Device: VKB Gladiator", vrToggle.DeviceLabel);
        Assert.True(vrToggle.HasDeviceLabel);
        Assert.Equal(stick.Id, store.Load().BindingDevices[GlobalInputAction.ToggleVrOverlayInteraction]);

        // Disconnect stick -> label shows disconnected USB name; reconnect -> live name returns.
        provider.Devices = [];
        viewModel.RefreshControllersCommand.Execute(null);
        Assert.Equal("Device: VKB Gladiator (disconnected)", vrToggle.DeviceLabel);

        vrToggle.DeviceId = "path:/dev/input/event99";
        Assert.Equal("Device: Disconnected controller", vrToggle.DeviceLabel);

        vrToggle.DeviceId = stick.Id;
        provider.Devices = [stick];
        viewModel.RefreshControllersCommand.Execute(null);
        Assert.Equal("Device: VKB Gladiator", vrToggle.DeviceLabel);

        // Switching to a VR controller chord clears SDL DeviceId and shows OpenXR VR label.
        vrToggle.Chord = "VrLX";
        Assert.Null(vrToggle.DeviceId);
        Assert.Equal("Device: OpenXR VR controllers", vrToggle.DeviceLabel);
        Assert.DoesNotContain(GlobalInputAction.ToggleVrOverlayInteraction, store.Load().BindingDevices.Keys);

        // Switching back to SDL + ResetBindings clears BindingDevices completely.
        vrToggle.Chord = "B4";
        vrToggle.DeviceId = stick.Id;
        viewModel.ResetBindingsCommand.Execute(null);
        Assert.Null(vrToggle.DeviceId);
        Assert.Empty(vrToggle.DeviceLabel);
        Assert.Empty(store.Load().BindingDevices);
    }

    [Fact]
    public void UnhandledActionReportsContextInsteadOfAnUnportedFeature()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.Windows);

        viewModel.ReportAction(GlobalInputAction.CopyNextBoxel, handled: false);

        Assert.Contains("not available in the current game context", viewModel.LastActionStatus);
        Assert.DoesNotContain("not ported", viewModel.LastActionStatus);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private GlobalInputSettingsViewModel Create(OverlayHostKind host)
    {
        return new GlobalInputSettingsViewModel(
            new GlobalInputSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json")),
            OverlayPlatformCapabilities.ForHost(host),
            new StubControllerDeviceProvider()
        );
    }

    private sealed class StubControllerDeviceProvider(params ControllerDeviceInfo[] devices) : IControllerDeviceProvider
    {
        public ControllerDeviceDiscoveryResult Discover()
        {
            return new ControllerDeviceDiscoveryResult(devices, ErrorMessage: null);
        }
    }

    private sealed class MutableControllerDeviceProvider : IControllerDeviceProvider
    {
        public ControllerDeviceInfo[] Devices { get; set; } = [];

        public ControllerDeviceDiscoveryResult Discover()
        {
            return new ControllerDeviceDiscoveryResult(Devices, ErrorMessage: null);
        }
    }
}
