using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class FirstFootfallInferenceSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public FirstFootfallInferenceSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public FirstFootfallInferencePreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "FirstFootfallInference");
            JsonObject? color = UiSettingsJson.GetSection(settings, "Color");
            FirstFootfallInferencePreferences defaults = FirstFootfallInferencePreferences.Default;
            double threshold = UiSettingsJson.GetDouble(settings, "Threshold", defaults.Threshold);
            return new FirstFootfallInferencePreferences(
                UiSettingsJson.GetBool(settings, "Enabled", defaults.Enabled),
                UiSettingsJson.GetInt(color, "Red", defaults.Red, 0, 255),
                UiSettingsJson.GetInt(color, "Green", defaults.Green, 0, 255),
                UiSettingsJson.GetInt(color, "Blue", defaults.Blue, 0, 255),
                UiSettingsJson.GetInt(settings, "Tolerance", defaults.Tolerance, 0, 255),
                threshold > 0 ? Math.Clamp(threshold, double.Epsilon, 1) : defaults.Threshold,
                UiSettingsJson.GetInt(settings, "DurationSeconds", defaults.DurationSeconds, 1, 60),
                UiSettingsJson.GetInt(settings, "SamplesPerSecond", defaults.SamplesPerSecond, 1, 60)
            );
        });

    public void Save(FirstFootfallInferencePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        FirstFootfallInferencePreferences normalized = Normalize(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "FirstFootfallInference");
            JsonObject color = UiSettingsJson.GetOrCreateSection(settings, "Color");
            settings["Enabled"] = normalized.Enabled;
            color["Red"] = normalized.Red;
            color["Green"] = normalized.Green;
            color["Blue"] = normalized.Blue;
            settings["Tolerance"] = normalized.Tolerance;
            settings["Threshold"] = normalized.Threshold;
            settings["DurationSeconds"] = normalized.DurationSeconds;
            settings["SamplesPerSecond"] = normalized.SamplesPerSecond;
        });
    }

    private static FirstFootfallInferencePreferences Normalize(FirstFootfallInferencePreferences preferences)
    {
        FirstFootfallInferencePreferences defaults = FirstFootfallInferencePreferences.Default;
        return preferences with
        {
            Red = Math.Clamp(preferences.Red, 0, 255),
            Green = Math.Clamp(preferences.Green, 0, 255),
            Blue = Math.Clamp(preferences.Blue, 0, 255),
            Tolerance = Math.Clamp(preferences.Tolerance, 0, 255),
            Threshold =
                double.IsFinite(preferences.Threshold) && preferences.Threshold > 0
                    ? Math.Clamp(preferences.Threshold, double.Epsilon, 1)
                    : defaults.Threshold,
            DurationSeconds = Math.Clamp(preferences.DurationSeconds, 1, 60),
            SamplesPerSecond = Math.Clamp(preferences.SamplesPerSecond, 1, 60),
        };
    }
}

public sealed record FirstFootfallInferencePreferences(
    bool Enabled,
    int Red,
    int Green,
    int Blue,
    int Tolerance,
    double Threshold,
    int DurationSeconds,
    int SamplesPerSecond
)
{
    public static FirstFootfallInferencePreferences Default { get; } =
        new(
            Enabled: true,
            Red: 102,
            Green: 255,
            Blue: 255,
            Tolerance: 25,
            Threshold: 0.002,
            DurationSeconds: 15,
            SamplesPerSecond: 20
        );
}
