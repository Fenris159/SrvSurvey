using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.Configuration;

public sealed class LocalizationSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;
    private readonly string legacySettingsPath;

    public LocalizationSettingsStore(string uiSettingsPath, string dataDirectory)
    {
        documentStore = new UiSettingsDocumentStore(uiSettingsPath);
        legacySettingsPath = Path.Combine(Path.GetFullPath(dataDirectory), "settings.json");
    }

    public string Load()
    {
        string? selected = documentStore.Read(root =>
            UiSettingsJson.GetString(UiSettingsJson.GetSection(root, "Localization"), "Language")
        );
        if (selected is not null)
        {
            return LocalizationCatalog.NormalizeLanguage(selected);
        }

        if (!File.Exists(legacySettingsPath))
        {
            return "en";
        }

        try
        {
            var legacy = JsonNode.Parse(File.ReadAllText(legacySettingsPath)) as JsonObject;
            return LocalizationCatalog.NormalizeLanguage(legacy?["lang"]?.GetValue<string>());
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return "en";
        }
    }

    public void Save(string language)
    {
        string normalized = LocalizationCatalog.NormalizeLanguage(language);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "Localization");
            settings["Language"] = normalized;
        });
    }

    /// <summary>Loads the assigned commander's language, inheriting shared settings before its first migration.</summary>
    public static string ResolveCurrent(AppDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (
            paths.SettingsFrontierId is not null
            && !File.Exists(paths.UiSettingsPath)
            && !File.Exists(Path.Combine(paths.OverlaySettingsDirectory, "settings.json"))
        )
        {
            // A new commander inherits shared settings only after legacy migration runs during composition.
            return new LocalizationSettingsStore(paths.SharedUiSettingsPath, paths.DataDirectory).Load();
        }
        return new LocalizationSettingsStore(paths.UiSettingsPath, paths.OverlaySettingsDirectory).Load();
    }
}
