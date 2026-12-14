using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class CodexImageSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;
    private readonly string defaultCacheDirectory;

    public CodexImageSettingsStore(string path, string defaultCacheDirectory)
    {
        documentStore = new UiSettingsDocumentStore(path);
        this.defaultCacheDirectory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(defaultCacheDirectory)
                ? throw new ArgumentException(
                    "A default Codex image cache directory is required.",
                    nameof(defaultCacheDirectory)
                )
                : defaultCacheDirectory
        );
    }

    public CodexImagePreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "CodexImages");
            return new CodexImagePreferences(
                UiSettingsJson.GetTrimmedString(settings, "CacheDirectory") ?? defaultCacheDirectory,
                UiSettingsJson.GetTrimmedString(settings, "LocalFloraDirectory"),
                UiSettingsJson.GetBool(settings, "PreDownload", fallback: false)
            );
        });

    public void Save(CodexImagePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "CodexImages");
            settings["CacheDirectory"] = preferences.CacheDirectory;
            settings["LocalFloraDirectory"] = preferences.LocalFloraDirectory;
            settings["PreDownload"] = preferences.PreDownload;
        });
    }
}

public sealed record CodexImagePreferences(string CacheDirectory, string? LocalFloraDirectory, bool PreDownload);
