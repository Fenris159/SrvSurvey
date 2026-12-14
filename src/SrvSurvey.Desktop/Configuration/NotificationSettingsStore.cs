using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class NotificationSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public NotificationSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    /// <summary>Loads notification preferences with backward-compatible defaults and a bounded visible-message limit.</summary>
    public NotificationPreferences Load() =>
        documentStore.Read(root =>
        {
            NotificationPreferences defaults = NotificationPreferences.Default;
            JsonObject? settings = UiSettingsJson.GetSection(root, "Notifications");
            return new NotificationPreferences(
                UiSettingsJson.GetBool(settings, "Enabled", defaults.Enabled),
                UiSettingsJson.GetBool(settings, "MaterialCountAfterPickup", defaults.MaterialCountAfterPickup),
                UiSettingsJson.GetBool(settings, "CargoMissionRemaining", defaults.CargoMissionRemaining),
                UiSettingsJson.GetBool(settings, "CurrentBoxelSearchStatus", defaults.CurrentBoxelSearchStatus),
                UiSettingsJson.GetBool(settings, "ShowNextBoxelToSearch", defaults.ShowNextBoxelToSearch),
                UiSettingsJson.GetBool(settings, "ShowScreenshot", defaults.ShowScreenshot)
            )
            {
                VisibleMessageLimit = UiSettingsJson.GetInt(
                    settings,
                    "VisibleMessageLimit",
                    defaults.VisibleMessageLimit,
                    NotificationPreferences.MinimumVisibleMessageLimit,
                    NotificationPreferences.MaximumVisibleMessageLimit
                ),
            };
        });

    /// <summary>Persists notification preferences without replacing unrelated or unknown settings.</summary>
    public void Save(NotificationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "Notifications");
            settings["Enabled"] = preferences.Enabled;
            settings["MaterialCountAfterPickup"] = preferences.MaterialCountAfterPickup;
            settings["CargoMissionRemaining"] = preferences.CargoMissionRemaining;
            settings["CurrentBoxelSearchStatus"] = preferences.CurrentBoxelSearchStatus;
            settings["ShowNextBoxelToSearch"] = preferences.ShowNextBoxelToSearch;
            settings["ShowScreenshot"] = preferences.ShowScreenshot;
            settings["VisibleMessageLimit"] = Math.Clamp(
                preferences.VisibleMessageLimit,
                NotificationPreferences.MinimumVisibleMessageLimit,
                NotificationPreferences.MaximumVisibleMessageLimit
            );
        });
    }
}

public sealed record NotificationPreferences(
    bool Enabled,
    bool MaterialCountAfterPickup,
    bool CargoMissionRemaining,
    bool CurrentBoxelSearchStatus,
    bool ShowNextBoxelToSearch,
    bool ShowScreenshot
)
{
    /// <summary>The smallest permitted number of visible notification messages.</summary>
    public const int MinimumVisibleMessageLimit = 1;

    /// <summary>The largest permitted number of visible notification messages.</summary>
    public const int MaximumVisibleMessageLimit = 20;

    /// <summary>The maximum number of newest messages displayed at once; existing profiles default to three.</summary>
    public int VisibleMessageLimit { get; init; } = 3;

    public static NotificationPreferences Default { get; } =
        new(
            Enabled: true,
            MaterialCountAfterPickup: true,
            CargoMissionRemaining: true,
            CurrentBoxelSearchStatus: true,
            ShowNextBoxelToSearch: true,
            ShowScreenshot: true
        );
}
