using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class OverlayEditorControlsSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public OverlayEditorControlsSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public double LoadHeightPercent() =>
        documentStore.Read(root =>
            UiSettingsJson.GetDouble(
                UiSettingsJson.GetSection(root, "OverlayEditorControls"),
                "HeightPercent",
                0,
                -100,
                100
            )
        );

    public void SaveHeightPercent(double percent)
    {
        if (!double.IsFinite(percent))
        {
            throw new ArgumentOutOfRangeException(nameof(percent));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(percent, -100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);

        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "OverlayEditorControls");
            settings["HeightPercent"] = percent;
        });
    }
}
