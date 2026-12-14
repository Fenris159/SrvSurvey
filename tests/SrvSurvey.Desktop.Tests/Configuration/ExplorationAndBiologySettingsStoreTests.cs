using System.Text.Json.Nodes;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.Tests.Configuration;

public sealed class BiologyPredictionsSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-BiologyPredictionsSettings-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void MissingDocumentUsesLegacyCompatibleDefaults()
    {
        BiologyPredictionsPreferences preferences = CreateStore().Load();

        Assert.Equal(BiologyPredictionsPreferences.Default, preferences);
    }

    [Fact]
    public void PreferencesRoundTripWithoutRemovingOtherUiSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Theme\":\"Blue-dark\"}");
        var store = new BiologyPredictionsSettingsStore(path);
        var expected = new BiologyPredictionsPreferences(true, 3);

        store.Save(expected);

        Assert.Equal(expected, store.Load());
        Assert.Contains("Blue-dark", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(5, 3)]
    public void RowSizeIsClamped(int storedValue, int expected)
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"BiologyPredictions\":{\"RowSize\":" + storedValue + "}}");

        BiologyPredictionsPreferences preferences = new BiologyPredictionsSettingsStore(path).Load();

        Assert.Equal(expected, preferences.RowSize);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private BiologyPredictionsSettingsStore CreateStore()
    {
        return new BiologyPredictionsSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class BiologyRewardSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-biology-reward-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void MissingSettingsUseLegacyThresholds()
    {
        Assert.Equal(BiologyRewardThresholds.Default, CreateStore().Load());
    }

    [Fact]
    public void ThresholdsRoundTripWithoutRemovingUnknownSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":{\"Keep\":42}}");
        var store = new BiologyRewardSettingsStore(path);
        var expected = new BiologyRewardThresholds(2.5, 6.5, 11.5);

        store.Save(expected);

        Assert.Equal(expected, store.Load());
        Assert.Contains("\"Keep\": 42", File.ReadAllText(path));
    }

    [Fact]
    public void InvalidOrUnorderedValuesAreNormalizedSafely()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(
            path,
            "{\"BiologyRewards\":{"
                + "\"BucketOneMillions\":8,"
                + "\"BucketTwoMillions\":2,"
                + "\"BucketThreeMillions\":99}}"
        );

        Assert.Equal(new BiologyRewardThresholds(8, 8, 20), new BiologyRewardSettingsStore(path).Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private BiologyRewardSettingsStore CreateStore()
    {
        return new BiologyRewardSettingsStore(Path.Combine(temporaryDirectory, "ui-settings.json"));
    }
}

public sealed class CodexImageSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-CodexImageSettings-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public async Task LoadSavePreserveUnknownSettingsAndUsePortableDefault()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        string defaultCache = Path.Combine(temporaryDirectory, "default-cache");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "Version": 1,
              "FutureRoot": true,
              "CodexImages": {
                "FutureSetting": 42
              }
            }
            """
        );
        var store = new CodexImageSettingsStore(path, defaultCache);

        Assert.Equal(new CodexImagePreferences(Path.GetFullPath(defaultCache), null, false), store.Load());

        var preferences = new CodexImagePreferences(
            Path.Combine(temporaryDirectory, "cache"),
            Path.Combine(temporaryDirectory, "flora"),
            true
        );
        store.Save(preferences);

        Assert.Equal(preferences, store.Load());
        JsonObject saved = Assert.IsType<JsonObject>(JsonNode.Parse(await File.ReadAllTextAsync(path)));
        Assert.True(saved["FutureRoot"]?.GetValue<bool>());
        Assert.Equal(42, saved["CodexImages"]?["FutureSetting"]?.GetValue<int>());
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class DockToDockSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-DockToDockSettings-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void MissingSettingIsOffAndSavePreservesUnknownValues()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui-settings.json");
        File.WriteAllText(path, "{\"Future\":true,\"Travel\":{\"FutureTravel\":42}}");
        var store = new DockToDockSettingsStore(path);

        Assert.False(store.LoadEnabled());
        store.SaveEnabled(true);

        Assert.True(store.LoadEnabled());
        string saved = File.ReadAllText(path);
        Assert.Contains("\"Future\": true", saved);
        Assert.Contains("\"FutureTravel\": 42", saved);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}

public sealed class FirstFootfallInferenceSettingsStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-first-footfall-settings-{Guid.NewGuid():N}"
    );

    [Fact]
    public void LoadUsesLegacyCompatibleDefaults()
    {
        FirstFootfallInferencePreferences preferences = new FirstFootfallInferenceSettingsStore(
            Path.Combine(directory, "ui-settings.json")
        ).Load();

        Assert.Equal(FirstFootfallInferencePreferences.Default, preferences);
    }

    [Fact]
    public void SaveNormalizesValuesAndPreservesUnknownProperties()
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ui-settings.json");
        File.WriteAllText(
            path,
            """
            {
              "FutureRoot": true,
              "FirstFootfallInference": {
                "FutureSetting": "keep",
                "Color": { "FutureColor": 7 }
              }
            }
            """
        );
        var store = new FirstFootfallInferenceSettingsStore(path);

        store.Save(new FirstFootfallInferencePreferences(false, -1, 500, 64, 500, double.NaN, 0, 100));

        FirstFootfallInferencePreferences preferences = store.Load();
        Assert.False(preferences.Enabled);
        Assert.Equal(0, preferences.Red);
        Assert.Equal(255, preferences.Green);
        Assert.Equal(64, preferences.Blue);
        Assert.Equal(255, preferences.Tolerance);
        Assert.Equal(0.002, preferences.Threshold);
        Assert.Equal(1, preferences.DurationSeconds);
        Assert.Equal(60, preferences.SamplesPerSecond);
        JsonObject root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(root["FutureRoot"]!.GetValue<bool>());
        Assert.Equal("keep", root["FirstFootfallInference"]!["FutureSetting"]!.GetValue<string>());
        Assert.Equal(7, root["FirstFootfallInference"]!["Color"]!["FutureColor"]!.GetValue<int>());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }
}

public sealed class SystemNicknameSettingsStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-nickname-settings-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public void PreferenceRoundTripsWithoutRemovingOtherSettings()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "ui.json");
        File.WriteAllText(path, "{\"Theme\":\"green-dark\"}");
        var store = new SystemNicknameSettingsStore(path);

        store.SaveEnabled(true);

        Assert.True(store.LoadEnabled());
        Assert.Contains("green-dark", File.ReadAllText(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}
