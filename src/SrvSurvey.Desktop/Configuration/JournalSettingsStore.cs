using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class JournalSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public JournalSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public JournalPreferences Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "Journal");
            if (settings?["Directories"] is JsonArray directories)
            {
                string[] paths = NormalizePaths(
                    directories.Select(node =>
                        node is JsonValue value && value.TryGetValue<string>(out string? path) ? path : null
                    )
                );
                return new JournalPreferences(paths.FirstOrDefault(), paths.Length > 1 ? paths[1..] : null);
            }

            return new JournalPreferences(Normalize(UiSettingsJson.GetString(settings, "Directory")));
        });

    public void Save(JournalPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "Journal");
            string[] paths = NormalizePaths(preferences.Directories);
            settings["Directory"] = paths.FirstOrDefault();
            settings["Directories"] = new JsonArray(paths.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
        });
    }

    private static string? Normalize(string? path)
    {
        string? normalized = path?.Trim().Trim('"');
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static string[] NormalizePaths(IEnumerable<string?> paths)
    {
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        return paths.Select(Normalize).OfType<string>().Distinct(comparer).ToArray();
    }
}

public sealed record JournalPreferences(string? Directory, IReadOnlyList<string>? AdditionalDirectories = null)
{
    public IReadOnlyList<string> Directories =>
        Directory is null ? AdditionalDirectories ?? [] : [Directory, .. AdditionalDirectories ?? []];
}
