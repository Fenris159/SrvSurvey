using System.Text.Json.Nodes;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.Configuration;

public sealed class OverlayPanelVisibilitySettingsStore
{
    private const string VisibilityPropertyName = "OverlayPanelVisibility";
    private readonly UiSettingsDocumentStore documentStore;

    public OverlayPanelVisibilitySettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public IReadOnlyDictionary<string, bool> Load() =>
        documentStore.Read(root =>
        {
            JsonObject? stored = UiSettingsJson.GetSection(root, VisibilityPropertyName);
            return OverlayLayoutCatalog.Supported.ToDictionary(
                definition => definition.Name,
                definition => UiSettingsJson.GetBool(stored, definition.Name, fallback: true),
                StringComparer.Ordinal
            );
        });

    /// <summary>Distinguishes an explicit saved panel preference from the default availability.</summary>
    internal bool HasSavedVisibility(string plotterName) =>
        documentStore.Read(root =>
            UiSettingsJson.GetNullableBool(UiSettingsJson.GetSection(root, VisibilityPropertyName), plotterName)
                is not null
        );

    public void Save(IReadOnlyDictionary<string, bool> visibility)
    {
        ArgumentNullException.ThrowIfNull(visibility);
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, VisibilityPropertyName);
            foreach (string plotterName in OverlayLayoutCatalog.Supported.Select(definition => definition.Name))
            {
                settings[plotterName] = visibility.GetValueOrDefault(plotterName, true);
            }
        });
    }
}
