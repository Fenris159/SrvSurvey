using System.Text.Json.Nodes;

namespace SrvSurvey.Desktop.Configuration;

public sealed class BiologyRewardSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public BiologyRewardSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    public BiologyRewardThresholds Load() =>
        documentStore.Read(root =>
        {
            JsonObject? settings = UiSettingsJson.GetSection(root, "BiologyRewards");
            return BiologyRewardThresholds.Normalize(
                UiSettingsJson.GetDouble(settings, "BucketOneMillions", 3),
                UiSettingsJson.GetDouble(settings, "BucketTwoMillions", 7),
                UiSettingsJson.GetDouble(settings, "BucketThreeMillions", 12)
            );
        });

    public void Save(BiologyRewardThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        var normalized = BiologyRewardThresholds.Normalize(
            thresholds.BucketOneMillions,
            thresholds.BucketTwoMillions,
            thresholds.BucketThreeMillions
        );
        documentStore.Update(root =>
        {
            JsonObject settings = UiSettingsJson.GetOrCreateVersionedSection(root, "BiologyRewards");
            settings["BucketOneMillions"] = normalized.BucketOneMillions;
            settings["BucketTwoMillions"] = normalized.BucketTwoMillions;
            settings["BucketThreeMillions"] = normalized.BucketThreeMillions;
        });
    }
}

public sealed record BiologyRewardThresholds(
    double BucketOneMillions,
    double BucketTwoMillions,
    double BucketThreeMillions
)
{
    public static BiologyRewardThresholds Default { get; } = new(3, 7, 12);

    public static BiologyRewardThresholds Normalize(
        double bucketOneMillions,
        double bucketTwoMillions,
        double bucketThreeMillions
    )
    {
        double one = NormalizeValue(bucketOneMillions, 3);
        double two = Math.Max(one, NormalizeValue(bucketTwoMillions, 7));
        double three = Math.Max(two, NormalizeValue(bucketThreeMillions, 12));
        return new BiologyRewardThresholds(one, two, three);
    }

    private static double NormalizeValue(double value, double fallback)
    {
        return double.IsFinite(value) ? Math.Clamp(value, 0, 20) : fallback;
    }
}
