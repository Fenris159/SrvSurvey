using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed partial class ColonizationSettingsStore
{
    // Null follows Raven's saved live-project choice; an empty ID explicitly clears focus.
    internal string? LoadLocalProjectFocus(string commander) =>
        documentStore.Read(root =>
            UiSettingsJson.GetString(
                UiSettingsJson.GetSection(UiSettingsJson.GetSection(root, ColonizationSectionKey), "ProjectFocus"),
                commander.ToUpperInvariant()
            )
        );

    internal void SaveLocalProjectFocus(string commander, string? projectId)
    {
        documentStore.Update(root =>
        {
            JsonObject section = UiSettingsJson.GetOrCreateVersionedSection(root, ColonizationSectionKey);
            JsonObject choices = UiSettingsJson.GetOrCreateSection(section, "ProjectFocus");
            if (projectId is null)
            {
                choices.Remove(commander.ToUpperInvariant());
            }
            else
            {
                choices[commander.ToUpperInvariant()] = projectId;
            }
        });
    }
}
