using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Guardian;

public sealed class GuardianSiteTemplateCatalogExporter
{
    private readonly Func<string, Task>? beforeActivation;

    public GuardianSiteTemplateCatalogExporter() { }

    internal GuardianSiteTemplateCatalogExporter(Func<string, Task> beforeActivation)
    {
        this.beforeActivation = beforeActivation ?? throw new ArgumentNullException(nameof(beforeActivation));
    }

    public async Task<GuardianSiteTemplateExportResult> ExportAsync(
        GuardianSiteTemplateCatalog catalog,
        string path,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(catalog);
        byte[] payload = Serialize(catalog);
        VerifiedFileExportResult exported = await VerifiedFileExporter
            .ExportAsync(
                path,
                payload,
                bytes => ValidateCatalog(bytes, catalog),
                "Guardian template",
                beforeActivation,
                cancellationToken
            )
            .ConfigureAwait(false);
        return new GuardianSiteTemplateExportResult(
            exported.Path,
            exported.BackupPath,
            catalog.Count,
            exported.Size,
            exported.Sha256
        );
    }

    private static byte[] Serialize(GuardianSiteTemplateCatalog catalog)
    {
        var root = new JsonObject();
        foreach (
            GuardianSiteTemplate template in catalog.Templates.OrderBy(
                template => template.SiteType,
                StringComparer.OrdinalIgnoreCase
            )
        )
        {
            var row = new JsonObject
            {
                ["name"] = template.Name,
                ["backgroundImage"] = template.BackgroundImage,
                ["imageOffset"] = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{template.ImageOffset.X}, {template.ImageOffset.Y}"
                ),
                ["scaleFactor"] = template.ScaleFactor,
                ["poi"] = WritePoints(template.PointsOfInterest),
                ["obeliskGroupNameLocations"] = WriteGroups(template.ObeliskGroupNameLocations),
                ["destructablePanels"] = WritePoints(template.DestructiblePanels),
            };
            root[template.SiteType] = row;
        }

        return JsonSerializer.SerializeToUtf8Bytes(root, StorageJsonOptions.Indented);
    }

    private static JsonArray WritePoints(IEnumerable<GuardianPointOfInterest> points)
    {
        var array = new JsonArray();
        foreach (GuardianPointOfInterest point in points.OrderBy(point => point.Name, StringComparer.OrdinalIgnoreCase))
        {
            array.Add(
                new JsonObject
                {
                    ["name"] = point.Name,
                    ["type"] = WriteType(point.Type),
                    ["angle"] = point.Angle,
                    ["dist"] = point.Distance,
                    ["rot"] = point.Rotation,
                }
            );
        }

        return array;
    }

    private static JsonObject WriteGroups(IReadOnlyDictionary<string, GuardianMapPoint> groups)
    {
        var result = new JsonObject();
        foreach (
            KeyValuePair<string, GuardianMapPoint> group in groups.OrderBy(
                pair => pair.Key,
                StringComparer.OrdinalIgnoreCase
            )
        )
        {
            result[group.Key] = new JsonObject
            {
                ["IsEmpty"] = group.Value.X == 0 && group.Value.Y == 0,
                ["X"] = group.Value.X,
                ["Y"] = group.Value.Y,
            };
        }

        return result;
    }

    private static string WriteType(GuardianPoiType type)
    {
        return type switch
        {
            GuardianPoiType.BrokenObelisk => "brokeObelisk",
            GuardianPoiType.DestructiblePanel => "destructablePanel",
            _ => type.ToString().ToLowerInvariant(),
        };
    }

    private static void ValidateCatalog(byte[] bytes, GuardianSiteTemplateCatalog expected)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var loaded = GuardianSiteTemplateCatalog.Load(stream);
        if (loaded.Count != expected.Count)
        {
            throw new InvalidDataException("The Guardian template export did not retain every catalog entry.");
        }

        foreach (GuardianSiteTemplate template in expected.Templates)
        {
            GuardianSiteTemplate roundTrip =
                loaded.Find(template.SiteType)
                ?? throw new InvalidDataException($"The Guardian template export lost '{template.SiteType}'.");
            if (
                roundTrip.PointsOfInterest.Count != template.PointsOfInterest.Count
                || roundTrip.DestructiblePanels.Count != template.DestructiblePanels.Count
                || roundTrip.ObeliskGroupNameLocations.Count != template.ObeliskGroupNameLocations.Count
            )
            {
                throw new InvalidDataException(
                    $"The Guardian template export changed the geometry for '{template.SiteType}'."
                );
            }
        }
    }
}

public sealed record GuardianSiteTemplateExportResult(
    string Path,
    string? BackupPath,
    int TemplateCount,
    long Size,
    string Sha256
);
