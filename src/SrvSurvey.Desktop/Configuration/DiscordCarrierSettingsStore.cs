using System.Text.Json;
using SrvSurvey.Core.Discord;

namespace SrvSurvey.Desktop.Configuration;

/// <summary>Stores the local opt-in and webhook, excluded from the profile-sync settings allowlist.</summary>
public sealed class DiscordCarrierSettingsStore(string path)
{
    private readonly UiSettingsDocumentStore document = new(path);

    internal string DiagnosticScope => DiscordCarrierDiagnostics.Fingerprint(Path.GetFullPath(path));

    public DiscordCarrierPreferences Load() =>
        document.Read(root =>
        {
            try
            {
                DiscordCarrierPreferences preferences =
                    root["DiscordCarrierAnnouncements"]?.Deserialize<DiscordCarrierPreferences>() ?? new();
                return preferences with { WebhookUrl = preferences.WebhookUrl ?? string.Empty };
            }
            catch (JsonException)
            {
                return new();
            }
        });

    public void Save(DiscordCarrierPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        document.Update(root => root["DiscordCarrierAnnouncements"] = JsonSerializer.SerializeToNode(preferences));
    }
}
