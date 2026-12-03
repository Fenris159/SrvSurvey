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

        viewModel.SelectedController = Assert.Single(viewModel.ControllerDevices);
        viewModel.ControllerEnabled = true;

        GlobalInputSettings loaded = store.Load();
        Assert.True(loaded.ControllerEnabled);
        Assert.True(viewModel.CanEnableControllerInput);
        Assert.Equal("path:controller-1", loaded.ControllerDeviceId);
        Assert.Equal("Found 1 connected controller.", viewModel.ControllerDiscoveryStatus);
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

        ControllerDeviceOptionViewModel device = Assert.Single(viewModel.ControllerDevices);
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

        ControllerDeviceOptionViewModel option = Assert.Single(viewModel.ControllerDevices);
        Assert.True(option.IsConnected);
        Assert.Equal(connectedDevice.Id, option.Id);
        Assert.Equal(option, viewModel.SelectedController);

        // Confirming the matched device upgrades persisted settings from the volatile event path to the stable USB ID.
        viewModel.SelectedController = option;
        Assert.Equal(connectedDevice.Id, store.Load().ControllerDeviceId);
    }

    [Fact]
    public void ControllerCannotBeEnabledWithoutSelection()
    {
        GlobalInputSettingsViewModel viewModel = Create(OverlayHostKind.Windows);

        viewModel.ControllerEnabled = true;

        Assert.False(viewModel.ControllerEnabled);
        Assert.False(viewModel.CanEnableControllerInput);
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
}
