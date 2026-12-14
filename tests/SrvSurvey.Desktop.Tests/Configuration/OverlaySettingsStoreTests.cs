using System.Text.Json.Nodes;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.Tests.Configuration;

public sealed class CarrierNextJumpSettingsStoreTests
{
    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"CarrierNextJump\":true}", true)]
    [InlineData("{\"CarrierNextJump\":{\"ShowInformation\":\"false\"}}", true)]
    [InlineData("{\"CarrierNextJump\":{\"ShowInformation\":false}}", false)]
    public void MissingAndInvalidSettingsDefaultOnAndExplicitValuesPersist(string json, bool expected)
    {
        string directory = Path.Combine(Path.GetTempPath(), "carrier-jump-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui.json");
        try
        {
            File.WriteAllText(path, json);
            var store = new CarrierNextJumpSettingsStore(path);
            Assert.Equal(expected, store.Load());
            store.Save(false);
            Assert.False(new CarrierNextJumpSettingsStore(path).Load());
            store.Save(true);
            Assert.True(store.Load());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}

public sealed class CombatSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-combat-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void DefaultsMatchDisabledLegacyTestFeatures()
    {
        var store = new CombatSettingsStore(SettingsPath);

        Assert.Equal(CombatPreferences.Default, store.Load());
        Assert.False(store.Load().AutoShowFootCombat);
        Assert.False(store.Load().AutoShowMassacreMissions);
        Assert.False(store.Load().SuppressForActiveBuildProjects);
    }

    [Fact]
    public void SavesCombatSettingsWithoutLosingOtherSections()
    {
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(SettingsPath, """{"Theme":{"Key":"raven-dark"},"Future":42}""");
        var store = new CombatSettingsStore(SettingsPath);

        store.Save(
            new CombatPreferences(
                AutoShowFootCombat: true,
                AutoShowMassacreMissions: true,
                SuppressForActiveBuildProjects: true
            )
        );

        Assert.Equal(new CombatPreferences(true, true, true), store.Load());
        JsonObject root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        Assert.Equal("raven-dark", root["Theme"]!["Key"]!.GetValue<string>());
        Assert.Equal(42, root["Future"]!.GetValue<int>());
    }

    private string SettingsPath => Path.Combine(temporaryDirectory, "ui-settings.json");

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

/// <summary>Checks default cockpit visibility and durable, isolated UI preferences.</summary>
public sealed class FiregroupsOverlaySettingsStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());

    /// <summary>Older settings and invalid entries keep the main cockpit as the only enabled view.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"FiregroupsOverlay\":[]}")]
    [InlineData("{\"FiregroupsOverlay\":{\"ShowInLeftView\":\"yes\",\"ShowInMainView\":null,\"ShowInRightView\":1}}")]
    public void MissingOrInvalidViewValuesUseDefaults(string json)
    {
        FiregroupsOverlaySettingsStore store = CreateStore();
        Assert.Equal(FiregroupsOverlayPreferences.Default, store.Load());
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "ui-settings.json"), json);
        Assert.Equal(new FiregroupsOverlayPreferences(false, true, false), store.Load());
    }

    /// <summary>Valid partial preferences retain their value while unspecified views use their defaults.</summary>
    [Fact]
    public void PartialPreferencesPreserveExplicitChoices()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "ui-settings.json"),
            """{"FiregroupsOverlay":{"ShowInLeftView":true,"ShowInMainView":false}}"""
        );
        Assert.Equal(new FiregroupsOverlayPreferences(true, false, false), CreateStore().Load());
    }

    /// <summary>Saving first and subsequent choices preserves unrelated settings and unknown section fields.</summary>
    [Fact]
    public void PreferencesRoundTripWithoutReplacingOtherSettings()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui-settings.json");
        File.WriteAllText(path, """{"Theme":"Blue-dark"}""");
        FiregroupsOverlaySettingsStore store = CreateStore();
        store.Save(new(true, false, true));
        Assert.Equal(new FiregroupsOverlayPreferences(true, false, true), CreateStore().Load());
        new UiSettingsDocumentStore(path).Update(root => root["FiregroupsOverlay"]!["FutureSetting"] = "retained");
        store.Save(FiregroupsOverlayPreferences.Default);
        Assert.Equal(FiregroupsOverlayPreferences.Default, CreateStore().Load());
        JsonNode root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("Blue-dark", root["Theme"]!.GetValue<string>());
        Assert.Equal("retained", root["FiregroupsOverlay"]!["FutureSetting"]!.GetValue<string>());
        Assert.Throws<ArgumentNullException>(() => store.Save(null!));
    }

    /// <summary>Creates an independent document for each test.</summary>
    private FiregroupsOverlaySettingsStore CreateStore() => new(Path.Combine(directory, "ui-settings.json"));

    /// <summary>Removes only the temporary preferences created by these tests.</summary>
    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }
}

public sealed class GalaxyMapSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-galaxy-map-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsUseLegacyEnabledDefaults()
    {
        Assert.Equal(new GalaxyMapPreferences(true, true), CreateStore().Load());
    }

    [Fact]
    public void SavedPreferencesPreserveUnknownSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new GalaxyMapSettingsStore(path);

        store.Save(new GalaxyMapPreferences(false, false));

        Assert.Equal(new GalaxyMapPreferences(false, false), store.Load());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private GalaxyMapSettingsStore CreateStore()
    {
        return new GalaxyMapSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class GuardianGestureSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-guardian-gesture-settings-{Guid.NewGuid():N}"
    );

    [Fact]
    public void DefaultsMatchLegacyGesture()
    {
        var store = new GuardianGestureSettingsStore(Path.Combine(temporaryDirectory, "ui.json"));

        Assert.Equal(GuardianGesturePreferences.Default, store.Load());
    }

    [Fact]
    public void RoundTripsValidGestureAndNormalizesUnsafeValues()
    {
        var store = new GuardianGestureSettingsStore(Path.Combine(temporaryDirectory, "ui.json"));
        store.Save(new GuardianGesturePreferences(StatusFlags.LightsOn, 2_500));
        Assert.Equal(new GuardianGesturePreferences(StatusFlags.LightsOn, 2_500), store.Load());

        store.Save(new GuardianGesturePreferences(StatusFlags.LightsOn | StatusFlags.ShieldsUp, -1));

        Assert.Equal(GuardianGesturePreferences.Default, store.Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class GuardianOverlaySettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-guardian-overlay-settings-{Guid.NewGuid():N}"
    );

    [Fact]
    public void DefaultsMatchLegacyGuardianOverlayBehavior()
    {
        var store = new GuardianOverlaySettingsStore(SettingsPath);

        Assert.Equal(GuardianOverlayPreferences.Default, store.Load());
        Assert.True(store.Load().EnableGuardianSites);
        Assert.True(store.Load().AutoShowGuardianSummary);
        Assert.True(store.Load().AutoShowRamTah);
        Assert.False(store.Load().SuppressForActiveBuildProjects);
        Assert.True(store.Load().AutoZoomNearObelisks);
        Assert.False(store.Load().AutoZoomInSrvTurret);
        Assert.False(store.Load().ShowComponentMaterials);
        Assert.Equal(0, store.Load().OverlaySizeIndex);
        Assert.False(store.Load().DisableRuinsMeasurementGrid);
        Assert.False(store.Load().DisableAerialAlignmentGrid);
        Assert.True(store.Load().ShowMapNotes);
        Assert.True(store.Load().ShowMapLegend);
    }

    [Fact]
    public void SavesPreferencesWithoutLosingOtherUiSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(SettingsPath, """{"Theme":{"Key":"raven-dark"},"Future":42}""");
        var store = new GuardianOverlaySettingsStore(SettingsPath);

        var expected = new GuardianOverlayPreferences(
            EnableGuardianSites: false,
            AutoShowGuardianSummary: false,
            AutoShowRamTah: true,
            SuppressForActiveBuildProjects: true,
            AutoZoomNearObelisks: false,
            AutoZoomInSrvTurret: true,
            ShowComponentMaterials: true,
            OverlaySizeIndex: 4,
            DisableRuinsMeasurementGrid: true,
            DisableAerialAlignmentGrid: true,
            ShowMapNotes: false,
            ShowMapLegend: false
        );
        store.Save(expected);

        Assert.Equal(expected, store.Load());
        JsonObject root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        Assert.Equal("raven-dark", root["Theme"]!["Key"]!.GetValue<string>());
        Assert.Equal(42, root["Future"]!.GetValue<int>());
    }

    private string SettingsPath => Path.Combine(temporaryDirectory, "ui-settings.json");

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class HumanSiteSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(),
        $"SrvSurvey-human-site-settings-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsUseLegacyDefaults()
    {
        HumanSitePreferences settings = new HumanSiteSettingsStore(SettingsPath()).Load();

        Assert.Equal(HumanSitePreferences.Default, settings);
        Assert.True(settings.AutoShow);
        Assert.Equal(500, settings.Width);
        Assert.Equal(600, settings.Height);
        Assert.Equal(1.5, settings.SrvZoom);
        Assert.Equal(6, settings.ToolZoom);
        Assert.False(settings.TrackMaterialCollection);
    }

    [Fact]
    public void RoundTripsPreferencesWithoutReplacingOtherUiSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(SettingsPath(), """{"Theme":{"Mode":"Dark"}}""");
        var store = new HumanSiteSettingsStore(SettingsPath());
        HumanSitePreferences expected = HumanSitePreferences.Default with
        {
            AutoShow = false,
            Width = 720,
            Height = 800,
            ShipZoom = 1.2,
            ShowMedkits = false,
            TrackMaterialCollection = true,
            SuppressForActiveBuildProjects = false,
        };

        store.Save(expected);
        HumanSitePreferences actual = store.Load();

        Assert.Equal(expected, actual);
        JsonObject root = JsonNode.Parse(File.ReadAllText(SettingsPath()))!.AsObject();
        Assert.Equal("Dark", root["Theme"]!["Mode"]!.GetValue<string>());
    }

    [Fact]
    public void InvalidSizesAndZoomsAreClampedOrDefaulted()
    {
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(
            SettingsPath(),
            """
            {"HumanSite":{"Width":1,"Height":9000,"ShipZoom":-2,"SrvZoom":"bad"}}
            """
        );

        HumanSitePreferences settings = new HumanSiteSettingsStore(SettingsPath()).Load();

        Assert.Equal(320, settings.Width);
        Assert.Equal(1400, settings.Height);
        Assert.Equal(0.2, settings.ShipZoom);
        Assert.Equal(HumanSitePreferences.Default.SrvZoom, settings.SrvZoom);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private string SettingsPath()
    {
        return System.IO.Path.Combine(temporaryDirectory, "ui-settings.json");
    }
}

public sealed class JumpInfoSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-JumpInfoSettings-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void MissingDocumentUsesLegacyCompatibleDefaults()
    {
        JumpInfoSettingsStore store = CreateStore();

        JumpInfoPreferences preferences = store.Load();

        Assert.True(preferences.AutoShow);
        Assert.False(preferences.Minimal);
        Assert.False(preferences.ShowWhenNextHopSelected);
        Assert.False(preferences.UseSpanshLastUpdated);
    }

    [Fact]
    public void PreferencesRoundTripWithoutRemovingOtherUiSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Theme\":\"Blue-dark\"}");
        var store = new JumpInfoSettingsStore(path);

        store.Save(new JumpInfoPreferences(false, true, true, true));
        JumpInfoPreferences reloaded = store.Load();

        Assert.Equal(new JumpInfoPreferences(false, true, true, true), reloaded);
        Assert.Contains("Blue-dark", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private JumpInfoSettingsStore CreateStore()
    {
        return new JumpInfoSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class NotificationSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-notification-settings-tests-{Guid.NewGuid():N}"
    );

    /// <summary>Round-trips notification preferences and a custom message limit without overwriting unrelated settings.</summary>
    [Fact]
    public void SaveRoundTripsAndPreservesUnknownSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":42,\"Notifications\":{\"FutureOption\":true}}");
        var store = new NotificationSettingsStore(path);
        var preferences = new NotificationPreferences(false, false, true, false, true, false)
        {
            VisibleMessageLimit = 7,
        };

        store.Save(preferences);

        Assert.Equal(preferences, store.Load());
        JsonObject root = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(path)));
        Assert.Equal(42, root["Future"]?.GetValue<int>());
        Assert.True(root["Notifications"]?["FutureOption"]?.GetValue<bool>());
    }

    /// <summary>Older and malformed settings use the default, while numeric limits stay within the supported range.</summary>
    [Theory]
    [InlineData("{}", 3)]
    [InlineData("{\"VisibleMessageLimit\":null}", 3)]
    [InlineData("{\"VisibleMessageLimit\":\"many\"}", 3)]
    [InlineData("{\"VisibleMessageLimit\":{}}", 3)]
    [InlineData("{\"VisibleMessageLimit\":1.5}", 3)]
    [InlineData("{\"VisibleMessageLimit\":-1}", 1)]
    [InlineData("{\"VisibleMessageLimit\":100}", 20)]
    [InlineData("{\"VisibleMessageLimit\":5}", 5)]
    public void VisibleMessageLimitLoadsSafely(string settings, int expected)
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Notifications\":" + settings + "}");
        Assert.Equal(expected, new NotificationSettingsStore(path).Load().VisibleMessageLimit);
    }

    /// <summary>Invalid directly supplied preferences cannot persist an unusable row limit.</summary>
    [Theory]
    [InlineData(-1, 1)]
    [InlineData(100, 20)]
    public void SaveBoundsVisibleMessageLimit(int value, int expected)
    {
        var store = new NotificationSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
        store.Save(NotificationPreferences.Default with { VisibleMessageLimit = value });
        Assert.Equal(expected, store.Load().VisibleMessageLimit);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class OverlayEditorControlsSettingsStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-overlay-editor-controls-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void SavesHeightAlongsideUnrelatedUiSettings()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui-settings.json");
        File.WriteAllText(path, "{\"FutureSetting\":true}");
        var store = new OverlayEditorControlsSettingsStore(path);

        Assert.Equal(0, store.LoadHeightPercent());
        store.SaveHeightPercent(-35.5);

        Assert.Equal(-35.5, new OverlayEditorControlsSettingsStore(path).LoadHeightPercent());
        JsonObject root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(root["FutureSetting"]!.GetValue<bool>());
    }

    [Fact]
    public void OutOfRangeSavedHeightIsClampedOnLoad()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui-settings.json");
        File.WriteAllText(path, "{\"OverlayEditorControls\":{\"HeightPercent\":500}}");

        Assert.Equal(100, new OverlayEditorControlsSettingsStore(path).LoadHeightPercent());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

public sealed class OverlayPanelVisibilitySettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-overlay-visibility-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsDefaultEveryCatalogPanelToVisible()
    {
        IReadOnlyDictionary<string, bool> settings = CreateStore().Load();

        Assert.Equal(OverlayLayoutCatalog.Supported.Count, settings.Count);
        Assert.All(settings.Values, Assert.True);
    }

    [Fact]
    public void SaveRoundTripPreservesPanelVisibilityAndUnrelatedSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui.json");
        File.WriteAllText(path, "{ \"Theme\": \"purple-dark\" }");
        var store = new OverlayPanelVisibilitySettingsStore(path);
        var settings = store.Load().ToDictionary();
        settings["PlotGuardians"] = false;

        store.Save(settings);
        IReadOnlyDictionary<string, bool> loaded = store.Load();

        Assert.False(loaded["PlotGuardians"]);
        Assert.True(loaded["PlotGuardianStatus"]);
        Assert.Contains("\"Theme\": \"purple-dark\"", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private OverlayPanelVisibilitySettingsStore CreateStore()
    {
        Directory.CreateDirectory(temporaryDirectory);
        return new OverlayPanelVisibilitySettingsStore(Path.Combine(temporaryDirectory, "ui.json"));
    }
}

public sealed class PulseOverlaySettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-pulse-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsKeepTheLegacyOverlayEnabled()
    {
        Assert.Equal(new PulseOverlayPreferences(true), CreateStore().Load());
    }

    [Fact]
    public void SavedPreferencePreservesUnknownSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new PulseOverlaySettingsStore(path);

        store.Save(new PulseOverlayPreferences(false));

        Assert.Equal(new PulseOverlayPreferences(false), store.Load());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private PulseOverlaySettingsStore CreateStore()
    {
        return new PulseOverlaySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class StationInfoSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-station-info-settings-{Guid.NewGuid():N}"
    );

    [Fact]
    public void DefaultsToLegacyAutomaticBehavior()
    {
        var store = new StationInfoSettingsStore(SettingsPath);

        Assert.True(store.Load().AutoShow);
    }

    [Fact]
    public void SavesWithoutRemovingOtherSections()
    {
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(SettingsPath, """{"Theme":{"Key":"raven-dark"}}""");
        var store = new StationInfoSettingsStore(SettingsPath);

        store.Save(new StationInfoPreferences(AutoShow: false));

        Assert.False(store.Load().AutoShow);
        JsonObject root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        Assert.Equal("raven-dark", root["Theme"]!["Key"]!.GetValue<string>());
    }

    private string SettingsPath => Path.Combine(temporaryDirectory, "ui-settings.json");

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class StreamOverlaySettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-stream-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsDefaultToDisabled()
    {
        StreamOverlaySettingsStore store = CreateStore();

        Assert.False(store.LoadEnabled());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SavedSettingRoundTripsWithoutRemovingOtherSections(bool enabled)
    {
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new StreamOverlaySettingsStore(path);

        store.SaveEnabled(enabled);

        Assert.Equal(enabled, store.LoadEnabled());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private StreamOverlaySettingsStore CreateStore()
    {
        return new StreamOverlaySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class VrOverlaySettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-vr-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsUseSafeDisabledDefaults()
    {
        VrOverlaySettingsStore store = CreateStore();

        Assert.Equal(new VrOverlayPreferences(false, "steamvr", "vrserver"), store.Load());
    }

    [Fact]
    public void SavedPreferencesRoundTripWithoutRemovingFutureSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new VrOverlaySettingsStore(path);

        store.Save(new VrOverlayPreferences(true, "meta-via-steamvr", "vrcompositor", true));

        Assert.Equal(new VrOverlayPreferences(true, "meta-via-steamvr", "vrcompositor", true), store.Load());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));
    }

    [Fact]
    public void ExistingCustomProcessMigratesToCustomProfile()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"VirtualReality\":{\"Enabled\":true,\"RuntimeProcessName\":\"my-compositor\"}}");

        var store = new VrOverlaySettingsStore(path);

        Assert.Equal(new VrOverlayPreferences(true, "custom-openvr", "my-compositor"), store.Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private VrOverlaySettingsStore CreateStore()
    {
        return new VrOverlaySettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}
