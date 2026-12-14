using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class DesktopBehaviorSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public DesktopBehaviorSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public DesktopBehaviorPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "DesktopBehavior");
            return new DesktopBehaviorPreferences(
                UiSettingsJson.GetBool(settings, "FocusGameOnStart", true),
                UiSettingsJson.GetBool(settings, "FocusGameOnMinimize", true),
                UiSettingsJson.GetBool(settings, "FocusGameAfterFsdJump", false),
                UiSettingsJson.GetBool(settings, "MinimizeToTray", false),
                UiSettingsJson.GetTrimmedString(settings, "PreferredMonitor"),
                ApplicationWindowScaleCatalog.Normalize(
                    UiSettingsJson.GetInt(
                        settings,
                        "ApplicationWindowScalePercent",
                        ApplicationWindowScaleCatalog.DefaultPercent
                    )
                ),
                GetApplicationWindowPosition(settings),
                UiSettingsJson.GetBool(settings, "ReduceMotion", false),
                GetApplicationWindowGeometry(settings)
            );
        });

    public void Save(DesktopBehaviorPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "DesktopBehavior");
            settings["FocusGameOnStart"] = preferences.FocusGameOnStart;
            settings["FocusGameOnMinimize"] = preferences.FocusGameOnMinimize;
            settings["FocusGameAfterFsdJump"] = preferences.FocusGameAfterFsdJump;
            settings["MinimizeToTray"] = preferences.MinimizeToTray;
            if (string.IsNullOrWhiteSpace(preferences.PreferredMonitorId))
            {
                settings.Remove("PreferredMonitor");
            }
            else
            {
                settings["PreferredMonitor"] = preferences.PreferredMonitorId;
            }

            settings["ApplicationWindowScalePercent"] = ApplicationWindowScaleCatalog.Normalize(
                preferences.ApplicationWindowScalePercent
            );
            settings["ReduceMotion"] = preferences.ReduceMotion;
            if (preferences.LastApplicationWindowGeometry is { } geometry)
            {
                settings[nameof(ApplicationWindowGeometry)] = JsonSerializer.SerializeToNode(geometry);
            }
            else
            {
                settings.Remove(nameof(ApplicationWindowGeometry));
            }
            if (preferences.LastApplicationWindowPosition is not { } position)
            {
                settings.Remove("ApplicationWindowPosition");
            }
            else
            {
                settings["ApplicationWindowPosition"] = new JsonObject
                {
                    ["X"] = position.X,
                    ["Y"] = position.Y,
                    ["Monitor"] = position.MonitorId,
                };
            }
        });
    }

    private static ApplicationWindowGeometry? GetApplicationWindowGeometry(JsonObject? settings)
    {
        try
        {
            return settings?[nameof(ApplicationWindowGeometry)]?.Deserialize<ApplicationWindowGeometry>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ApplicationWindowPosition? GetApplicationWindowPosition(JsonObject? settings)
    {
        if (
            settings?["ApplicationWindowPosition"] is not JsonObject position
            || position["X"] is not JsonValue xValue
            || !xValue.TryGetValue<int>(out int x)
            || position["Y"] is not JsonValue yValue
            || !yValue.TryGetValue<int>(out int y)
        )
        {
            return null;
        }

        return new ApplicationWindowPosition(x, y, UiSettingsJson.GetTrimmedString(position, "Monitor"));
    }
}

public sealed record DesktopBehaviorPreferences(
    bool FocusGameOnStart,
    bool FocusGameOnMinimize,
    bool FocusGameAfterFsdJump,
    bool MinimizeToTray,
    string? PreferredMonitorId = null,
    int ApplicationWindowScalePercent = ApplicationWindowScaleCatalog.DefaultPercent,
    ApplicationWindowPosition? LastApplicationWindowPosition = null,
    bool ReduceMotion = false,
    ApplicationWindowGeometry? LastApplicationWindowGeometry = null
);

public sealed record ApplicationWindowPosition(int X, int Y, string? MonitorId);

public sealed record ApplicationWindowGeometry(
    double Width,
    double Height,
    bool Maximized,
    int ApplicationScalePercent,
    double ScreenScale,
    int ScreenWidth,
    int ScreenHeight
);
