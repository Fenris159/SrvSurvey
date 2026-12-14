using System.Text.Json.Nodes;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Desktop.Configuration;

/// <summary>Persists the cockpit views allowed to display the Firegroups overlay.</summary>
public sealed class FiregroupsOverlaySettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    /// <summary>Uses the existing UI settings document for the current application profile.</summary>
    public FiregroupsOverlaySettingsStore(string path) => documentStore = new(path);

    /// <summary>Loads view preferences, defaulting missing or invalid values to main-cockpit visibility only.</summary>
    public FiregroupsOverlayPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "FiregroupsOverlay");
            FiregroupsOverlayPreferences defaults = FiregroupsOverlayPreferences.Default;
            return new FiregroupsOverlayPreferences(
                UiSettingsJson.GetBool(settings, "ShowInLeftView", defaults.ShowInLeftView),
                UiSettingsJson.GetBool(settings, "ShowInMainView", defaults.ShowInMainView),
                UiSettingsJson.GetBool(settings, "ShowInRightView", defaults.ShowInRightView)
            );
        });

    /// <summary>Saves cockpit-view choices without replacing other overlay or application preferences.</summary>
    public void Save(FiregroupsOverlayPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "FiregroupsOverlay");
            settings["ShowInLeftView"] = preferences.ShowInLeftView;
            settings["ShowInMainView"] = preferences.ShowInMainView;
            settings["ShowInRightView"] = preferences.ShowInRightView;
        });
    }
}

/// <summary>Independent visibility choices for the left panel, main cockpit and right panel.</summary>
public sealed record FiregroupsOverlayPreferences(bool ShowInLeftView, bool ShowInMainView, bool ShowInRightView)
{
    /// <summary>Shows Firegroups only in the main cockpit unless the user enables a side panel.</summary>
    public static FiregroupsOverlayPreferences Default { get; } = new(false, true, false);

    /// <summary>Maps Elite's panel focus to the selected views and hides the overlay in other interfaces.</summary>
    public bool Allows(GuiFocus focus) =>
        focus switch
        {
            GuiFocus.ExternalPanel => ShowInLeftView,
            GuiFocus.NoFocus => ShowInMainView,
            GuiFocus.InternalPanel => ShowInRightView,
            _ => false,
        };
}
