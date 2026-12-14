using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class OverlayBehaviorSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public OverlayBehaviorSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    /// <summary>Loads this commander's overlay preferences, leaving window management enabled by default.</summary>
    public OverlayBehaviorPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "OverlayBehavior");
            return new OverlayBehaviorPreferences(
                UiSettingsJson.GetBool(settings, "KeepWhenGameLosesFocus", false),
                UiSettingsJson.GetBool(settings, "HideInDominatorSuit", false),
                UiSettingsJson.GetBool(settings, "HideInMaverickSuit", false),
                UiSettingsJson.GetBool(settings, "HideMultiGameCommanderOverlay", false),
                UiSettingsJson.GetTrimmedString(settings, "PreferredMonitor"),
                UiSettingsJson.GetBool(settings, "LockToMonitor", false),
                UiSettingsJson.GetBool(settings, "BypassWindowManagement", false)
            );
        });

    /// <summary>Persists overlay preferences while preserving other settings in the shared document.</summary>
    public void Save(OverlayBehaviorPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "OverlayBehavior");
            settings["KeepWhenGameLosesFocus"] = preferences.KeepWhenGameLosesFocus;
            settings["HideInDominatorSuit"] = preferences.HideInDominatorSuit;
            settings["HideInMaverickSuit"] = preferences.HideInMaverickSuit;
            settings["HideMultiGameCommanderOverlay"] = preferences.HideMultiGameCommanderOverlay;
            settings["LockToMonitor"] = preferences.LockToMonitor;
            settings["BypassWindowManagement"] = preferences.BypassWindowManagement;
            if (string.IsNullOrWhiteSpace(preferences.PreferredMonitorId))
            {
                settings.Remove("PreferredMonitor");
            }
            else
            {
                settings["PreferredMonitor"] = preferences.PreferredMonitorId.Trim();
            }
        });
    }
}

/// <summary>Per-commander overlay choices; window-management bypass is opt-in and applied at startup.</summary>
public sealed record OverlayBehaviorPreferences(
    bool KeepWhenGameLosesFocus,
    bool HideInDominatorSuit,
    bool HideInMaverickSuit,
    bool HideMultiGameCommanderOverlay = false,
    string? PreferredMonitorId = null,
    bool LockToMonitor = false,
    bool BypassWindowManagement = false
);
