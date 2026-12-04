using SrvSurvey.Desktop.Input;

namespace SrvSurvey.Desktop.Tests.Input;

public sealed class GlobalInputSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-input-settings-tests-{Guid.NewGuid():N}"
    );

    /// <summary>Verifies catalog preserves legacy actions and adds overlay edit shortcut.</summary>
    [Fact]
    public void CatalogPreservesLegacyActionsAndAddsOverlayEditShortcut()
    {
        Assert.Equal(78, GlobalInputActionCatalog.All.Count);
        Assert.Equal(77, (int)GlobalInputAction.ToggleSquadronCarrierRouteVisibility);
        Assert.Equal(
            "PlotSquadronCarrierRoute",
            GlobalInputActionCatalog.Get(GlobalInputAction.ToggleSquadronCarrierRouteVisibility).OverlayPlotterName
        );
        Assert.Equal(
            GlobalInputActionCatalog.All.Count,
            GlobalInputActionCatalog
                .All.Select(definition => definition.LegacyName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count()
        );
        Assert.Equal("ALT F2", GlobalInputActionCatalog.Get(GlobalInputAction.ToggleAllVisibility).DefaultChord);
        Assert.Equal("ALT CTRL I", GlobalInputActionCatalog.Get(GlobalInputAction.ToggleImageEmbed).DefaultChord);
        Assert.Equal(
            "ALT SHIFT O",
            GlobalInputActionCatalog.Get(GlobalInputAction.ToggleOverlayInteraction).DefaultChord
        );
        Assert.Empty(GlobalInputActionCatalog.Get(GlobalInputAction.ToggleVrOverlayInteraction).DefaultChord);
        Assert.Equal(
            "ALT CTRL SHIFT X",
            GlobalInputActionCatalog.Get(GlobalInputAction.ToggleCollapseCoveredColonyGroups).DefaultChord
        );
        Assert.Single(GlobalInputActionCatalog.All, definition => definition.DefaultChord == "ALT CTRL SHIFT X");
        Assert.Equal(new("adjustVR", "ALT V"), GetLegacyBinding(GlobalInputAction.AdjustVr));
        Assert.Equal(new("resetVR", string.Empty), GetLegacyBinding(GlobalInputAction.ResetVr));
        GlobalInputActionDefinition[] panelToggles = GlobalInputActionCatalog
            .All.Where(definition => definition.OverlayPlotterName is not null)
            .ToArray();
        Assert.Equal(42, panelToggles.Length);
        Assert.All(
            panelToggles,
            definition =>
            {
                Assert.Empty(definition.DefaultChord);
                Assert.StartsWith("Toggle ", definition.DisplayName);
                Assert.EndsWith(" visibility", definition.DisplayName);
                Assert.Contains("rendered inactive", definition.Description);
                Assert.Contains("until toggled on", definition.Description);
            }
        );
    }

    [Theory]
    [InlineData("ALT 1", "ALT CTRL F1", "ALT CTRL F1")]
    [InlineData("CTRL X", "ALT CTRL F1", "CTRL X")]
    [InlineData("", "ALT CTRL F1", "")]
    [InlineData("CTRL X", "CTRL Y", "CTRL Y")]
    [InlineData("CTRL X", "", "")]
    public void SharedTrackersMigrateCustomizedRigBindingsAndResetCleanly(
        string rigChord,
        string trackerChord,
        string expectedChord
    )
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui.json");
        var root = new System.Text.Json.Nodes.JsonObject
        {
            ["Input"] = new System.Text.Json.Nodes.JsonObject
            {
                ["Bindings"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["miningRig1"] = rigChord,
                    ["track1"] = trackerChord,
                },
            },
        };
        File.WriteAllText(path, root.ToJsonString());
        var store = new GlobalInputSettingsStore(path);
        GlobalInputSettings loaded = store.Load();
        Assert.Equal(expectedChord, loaded.Bindings[GlobalInputAction.Track1]);
        store.Save(loaded);
        Assert.Equal(expectedChord, store.Load().Bindings[GlobalInputAction.Track1]);
        Assert.DoesNotContain("miningRig1", File.ReadAllText(path));
        store.Save(GlobalInputSettings.Default);
        Assert.Equal("ALT CTRL F1", store.Load().Bindings[GlobalInputAction.Track1]);
    }

    [Fact]
    public void SaveAndLoadRoundTripPreservesThemeAndBindings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui.json");
        File.WriteAllText(
            path,
            """
            {
              "Version": 1,
              "Theme": "green-dark"
            }
            """
        );
        var store = new GlobalInputSettingsStore(path);
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.CopyNextBoxel] = "ALT X";

        store.Save(
            new GlobalInputSettings(
                KeyboardEnabled: true,
                ControllerEnabled: true,
                ControllerDeviceId: "controller-1",
                bindings
            )
        );
        GlobalInputSettings loaded = store.Load();

        Assert.True(loaded.KeyboardEnabled);
        Assert.True(loaded.ControllerEnabled);
        Assert.Equal("controller-1", loaded.ControllerDeviceId);
        Assert.Equal("ALT X", loaded.Bindings[GlobalInputAction.CopyNextBoxel]);
        Assert.Contains("\"Theme\": \"green-dark\"", File.ReadAllText(path));
    }

    [Fact]
    public void LoadMergesMissingActionsAndIgnoresUnknownEntries()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui.json");
        File.WriteAllText(
            path,
            """
            {
              "Version": 1,
              "Input": {
                "KeyboardEnabled": true,
                "Bindings": {
                  "copyNextBoxel": "SHIFT C",
                  "futureAction": "ALT Z"
                }
              }
            }
            """
        );

        GlobalInputSettings loaded = new GlobalInputSettingsStore(path).Load();

        Assert.Equal("SHIFT C", loaded.Bindings[GlobalInputAction.CopyNextBoxel]);
        Assert.Equal("ALT F2", loaded.Bindings[GlobalInputAction.ToggleAllVisibility]);
        Assert.Equal(GlobalInputActionCatalog.All.Count, loaded.Bindings.Count);
    }

    [Fact]
    public void SavePreservesUnknownFutureInputSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui.json");
        File.WriteAllText(
            path,
            """
            {
              "Version": 1,
              "Input": {
                "FutureOption": 42,
                "Bindings": {
                  "futureAction": "ALT Z"
                }
              }
            }
            """
        );

        new GlobalInputSettingsStore(path).Save(GlobalInputSettings.Default);
        string json = File.ReadAllText(path);

        Assert.Contains("\"FutureOption\": 42", json);
        Assert.Contains("\"futureAction\": \"ALT Z\"", json);
    }

    [Fact]
    public void SaveAndLoadRoundTripPersistsSdlBindingDevicesAndStripsNonSdlEntries()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "binding-devices.json");
        var store = new GlobalInputSettingsStore(path);
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.ToggleAllVisibility] = "B4";
        bindings[GlobalInputAction.ToggleVrOverlayInteraction] = "VrLX";
        bindings[GlobalInputAction.CopyNextBoxel] = "ALT X";
        var bindingDevices = new Dictionary<GlobalInputAction, string>
        {
            [GlobalInputAction.ToggleAllVisibility] = "usb:231d:0200:0001:VKB Stick",
            [GlobalInputAction.ToggleVrOverlayInteraction] = "should-be-stripped-for-vr",
            [GlobalInputAction.CopyNextBoxel] = "should-be-stripped-for-keyboard",
        };

        store.Save(
            GlobalInputSettings.Default with
            {
                ControllerEnabled = true,
                ControllerDeviceId = SdlControllerDeviceProvider.AllControllersId,
                Bindings = bindings,
                BindingDevices = bindingDevices,
            }
        );

        GlobalInputSettings loaded = store.Load();
        Assert.Equal(SdlControllerDeviceProvider.AllControllersId, loaded.ControllerDeviceId);
        Assert.Equal("B4", loaded.Bindings[GlobalInputAction.ToggleAllVisibility]);
        Assert.Equal("VrLX", loaded.Bindings[GlobalInputAction.ToggleVrOverlayInteraction]);
        KeyValuePair<GlobalInputAction, string> persistedDevice = Assert.Single(loaded.BindingDevices);
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, persistedDevice.Key);
        Assert.Equal("usb:231d:0200:0001:VKB Stick", persistedDevice.Value);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private static KeyValuePair<string, string> GetLegacyBinding(GlobalInputAction action)
    {
        GlobalInputActionDefinition definition = GlobalInputActionCatalog.Get(action);
        return new KeyValuePair<string, string>(definition.LegacyName, definition.DefaultChord);
    }
}
