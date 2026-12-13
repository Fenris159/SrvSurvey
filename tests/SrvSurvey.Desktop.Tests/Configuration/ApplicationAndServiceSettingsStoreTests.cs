using System.Text.Json.Nodes;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.Tests.Configuration;

public sealed class JournalSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-journal-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsHaveNoOverride()
    {
        Assert.Equal(new JournalPreferences(null), CreateStore().Load());
    }

    [Fact]
    public void DirectoryRoundTripsWithoutRemovingUnknownSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new JournalSettingsStore(path);

        store.Save(new JournalPreferences("  D:\\Elite Journals  "));

        Assert.Equal(new JournalPreferences("D:\\Elite Journals"), store.Load());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));
    }

    [Fact]
    public void LegacySingleFolderMigratesWhenMultipleFoldersAreSaved()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Journal\":{\"Directory\":\"/steam\"},\"Future\":{\"Keep\":42}}");
        var store = new JournalSettingsStore(path);

        Assert.Equal(["/steam"], store.Load().Directories);
        store.Save(new JournalPreferences("/steam", ["/epic", "/steam"]));

        Assert.Equal(["/steam", "/epic"], store.Load().Directories);
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private JournalSettingsStore CreateStore()
    {
        return new JournalSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class LocalizationSettingsStoreTests : IDisposable
{
    /// <summary>New profiles inherit the previous language without later shared-file edits replacing their own selection.</summary>
    [Fact]
    public void NewCommanderInheritsSharedLanguageUntilItsOwnSettingsExist()
    {
        var shared = new AppDataPaths(
            Path.Combine(temporaryDirectory, "config"),
            Path.Combine(temporaryDirectory, "data"),
            temporaryDirectory,
            []
        );
        var sharedStore = new LocalizationSettingsStore(shared.SharedUiSettingsPath, shared.DataDirectory);
        sharedStore.Save("de");
        AppDataPaths commander = shared with { SettingsFrontierId = "F123" };
        Assert.Equal("de", LocalizationSettingsStore.ResolveCurrent(commander));
        CommanderSettingsProfile.Prepare(commander);
        new LocalizationSettingsStore(commander.UiSettingsPath, commander.OverlaySettingsDirectory).Save("fr");
        sharedStore.Save("en");
        Assert.Equal("fr", LocalizationSettingsStore.ResolveCurrent(commander));
        Assert.Equal("en", LocalizationSettingsStore.ResolveCurrent(shared));
    }

    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-localization-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void LegacyLanguageLoadsUntilCrossPlatformPreferenceIsSaved()
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "profile");
        string settingsPath = Path.Combine(temporaryDirectory, "ui-settings.json");
        Directory.CreateDirectory(dataDirectory);
        const string legacySettings = "{\"lang\":\"fr\",\"futureLegacyValue\":42}";
        string legacyPath = Path.Combine(dataDirectory, "settings.json");
        File.WriteAllText(legacyPath, legacySettings);
        var store = new LocalizationSettingsStore(settingsPath, dataDirectory);

        Assert.Equal("fr", store.Load());

        store.Save("de");

        Assert.Equal("de", store.Load());
        Assert.Equal(legacySettings, File.ReadAllText(legacyPath));
        var root = JsonNode.Parse(File.ReadAllText(settingsPath)) as JsonObject;
        Assert.Equal("de", root?["Localization"]?["Language"]?.GetValue<string>());
    }

    [Fact]
    public void InvalidOrCorruptLegacyLanguageFallsBackToEnglish()
    {
        string dataDirectory = Path.Combine(temporaryDirectory, "profile");
        string settingsPath = Path.Combine(temporaryDirectory, "ui-settings.json");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, "settings.json"), "{\"lang\":\"Klingon\"}");

        Assert.Equal("en", new LocalizationSettingsStore(settingsPath, dataDirectory).Load());

        File.WriteAllText(Path.Combine(dataDirectory, "settings.json"), "{not json");
        Assert.Equal("en", new LocalizationSettingsStore(settingsPath, dataDirectory).Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class QuestSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-quest-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void PreferenceRoundTripsWithoutRemovingOtherSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui.json");
        File.WriteAllText(path, "{\"Theme\":\"green-dark\",\"Future\":{\"Value\":42}}");
        var store = new QuestSettingsStore(path);

        Assert.False(store.LoadEnabled());

        store.SaveEnabled(true);

        Assert.True(store.LoadEnabled());
        string saved = File.ReadAllText(path);
        Assert.Contains("green-dark", saved);
        Assert.Contains("42", saved);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class RavenServiceSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-raven-service-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingOrInvalidOverrideUsesProductionDefault()
    {
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        var store = new RavenServiceSettingsStore(path);
        Assert.Null(store.LoadServiceUri());

        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(path, "{\"RavenService\":{\"ServiceUri\":\"file:///tmp/server\"}}");

        Assert.Null(store.LoadServiceUri());
    }

    [Theory]
    [InlineData("https://example.test", "https://example.test/")]
    [InlineData("http://localhost:7007/api", "http://localhost:7007/api/")]
    [InlineData(" https://example.test/dev?ignored=true#fragment ", "https://example.test/dev/")]
    public void ValidHttpOverrideIsNormalized(string value, string expected)
    {
        Assert.Equal(new Uri(expected), RavenServiceSettingsStore.NormalizeServiceUri(value));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }
}

public sealed class ReleaseUpdateSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-release-update-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingOptsIntoDevelopmentReleases()
    {
        Assert.True(CreateStore().LoadUseDevelopmentReleases());
    }

    [Fact]
    public void ChannelRoundTripsWithoutRemovingUnknownSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new ReleaseUpdateSettingsStore(path);

        store.SaveUseDevelopmentReleases(false);

        Assert.False(store.LoadUseDevelopmentReleases());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));

        store.SaveUseDevelopmentReleases(true);

        Assert.True(store.LoadUseDevelopmentReleases());
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private ReleaseUpdateSettingsStore CreateStore()
    {
        return new ReleaseUpdateSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class VoxStellarSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-VoxStellarSettings-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void MissingDocumentKeepsJournalSharingOptedOut()
    {
        VoxStellarPreferences preferences = CreateStore().Load();

        Assert.Equal(VoxStellarPreferences.Default, preferences);
        Assert.False(preferences.JournalUploadEnabled);
    }

    [Fact]
    public void PreferenceRoundTripsWithoutRemovingOtherSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Theme\":\"blue-dark\"}");
        var store = new VoxStellarSettingsStore(path);

        store.Save(new VoxStellarPreferences(true));

        Assert.True(store.Load().JournalUploadEnabled);
        Assert.Contains("blue-dark", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private VoxStellarSettingsStore CreateStore() => new(Path.Combine(temporaryDirectory, "ui-settings.json"));
}

public sealed class WaylandCaptureSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-wayland-capture-settings-store-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsDefaultToDisabled()
    {
        Assert.Equal(new WaylandCapturePreferences(false), CreateStore().Load());
    }

    [Fact]
    public void PreferencesRoundTripWithoutRemovingUnknownSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new WaylandCaptureSettingsStore(path);

        var enabled = new WaylandCapturePreferences(
            Enabled: true,
            FssTuningEnabled: true,
            FirstFootfallEnabled: false,
            SurfaceMiningRigEnabled: true
        );
        store.Save(enabled);

        Assert.Equal(enabled, store.Load());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path), StringComparison.Ordinal);
        store.Save(new WaylandCapturePreferences(false));
        Assert.Equal(new WaylandCapturePreferences(false), store.Load());
    }

    [Fact]
    public void NonBooleanEnabledValueDefaultsToDisabled()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"WaylandCapture\":{\"Enabled\":\"yes\"}}");

        Assert.Equal(new WaylandCapturePreferences(false), new WaylandCaptureSettingsStore(path).Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private WaylandCaptureSettingsStore CreateStore()
    {
        return new WaylandCaptureSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}
