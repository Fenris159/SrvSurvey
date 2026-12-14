using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class VoxStellarSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public VoxStellarSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public VoxStellarPreferences Load() =>
        documentStore.Read(root => new VoxStellarPreferences(
            JournalUploadEnabled: UiSettingsJson.GetBool(
                UiSettingsJson.GetSection(root, "VoxStellar"),
                "JournalUploadEnabled",
                fallback: false
            )
        ));

    public void Save(VoxStellarPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "VoxStellar");
            settings["JournalUploadEnabled"] = preferences.JournalUploadEnabled;
        });
    }
}

public sealed record VoxStellarPreferences(bool JournalUploadEnabled)
{
    public static VoxStellarPreferences Default { get; } = new(false);
}
