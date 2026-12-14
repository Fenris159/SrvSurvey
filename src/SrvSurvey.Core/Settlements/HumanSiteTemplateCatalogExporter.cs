using System.Text.Json;
using System.Text.Json.Serialization;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Settlements;

public sealed class HumanSiteTemplateCatalogExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Func<string, Task>? beforeActivation;

    public HumanSiteTemplateCatalogExporter() { }

    internal HumanSiteTemplateCatalogExporter(Func<string, Task> beforeActivation)
    {
        this.beforeActivation = beforeActivation ?? throw new ArgumentNullException(nameof(beforeActivation));
    }

    public async Task<HumanSiteTemplateExportResult> ExportAsync(
        HumanSiteTemplateCatalog catalog,
        string path,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(catalog);
        byte[] payload = Serialize(catalog.Templates);
        VerifiedFileExportResult exported = await VerifiedFileExporter
            .ExportAsync(
                path,
                payload,
                bytes => ValidateCatalog(bytes, catalog.Count),
                "settlement template",
                beforeActivation,
                cancellationToken
            )
            .ConfigureAwait(false);
        return new HumanSiteTemplateExportResult(
            exported.Path,
            exported.BackupPath,
            catalog.Count,
            exported.Size,
            exported.Sha256
        );
    }

    private static byte[] Serialize(IReadOnlyList<HumanSiteTemplate> templates)
    {
        _ = new HumanSiteTemplateCatalog(templates);
        TemplateRow[] rows = templates
            .Select(template => new TemplateRow(
                template.Economy.ToString(),
                template.SubType,
                template.Name,
                template.LandingPads.Select(point => ToRow(point, size: point.Size.ToString())).ToArray(),
                template.SecureDoors.Select(point => ToRow(point)).ToArray(),
                template.NamedPoints.Select(point => ToRow(point, name: point.Name)).ToArray(),
                template.DataTerminals.Select(point => ToRow(point)).ToArray(),
                template.ConflictZonePoints.Select(point => ToRow(point)).ToArray(),
                template
                    .Buildings.Select(building => new BuildingRow(
                        building.Name,
                        building
                            .Paths.Select(path => new PathRow(
                                path.Points.Select(ToRow).ToArray(),
                                path.PointTypes.ToArray(),
                                path.FillMode
                            ))
                            .ToArray()
                    ))
                    .ToArray()
            ))
            .ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(rows, JsonOptions);
    }

    private static PoiRow ToRow(HumanSitePointOfInterest point, string? name = null, string? size = null)
    {
        return new PoiRow(ToRow(point.Offset), point.Rotation, point.SecurityLevel, point.Floor, name, size);
    }

    private static PointRow ToRow(HumanSiteMapPoint point)
    {
        return new PointRow(point.X, point.Y);
    }

    private static void ValidateCatalog(byte[] bytes, int expectedCount)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var loaded = HumanSiteTemplateCatalog.Load(stream);
        if (loaded.Count != expectedCount)
        {
            throw new InvalidDataException("The settlement template export did not retain every catalog entry.");
        }
    }

    private sealed record TemplateRow(
        [property: JsonPropertyName("economy")] string Economy,
        [property: JsonPropertyName("subType")] int SubType,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("landingPads")] PoiRow[] LandingPads,
        [property: JsonPropertyName("secureDoors")] PoiRow[] SecureDoors,
        [property: JsonPropertyName("namedPoi")] PoiRow[] NamedPoi,
        [property: JsonPropertyName("dataTerminals")] PoiRow[] DataTerminals,
        [property: JsonPropertyName("czPoints")] PoiRow[] ConflictZonePoints,
        [property: JsonPropertyName("buildings")] BuildingRow[] Buildings
    );

    private sealed record PoiRow(
        [property: JsonPropertyName("offset")] PointRow Offset,
        [property: JsonPropertyName("rot")] double Rotation,
        [property: JsonPropertyName("level")] int SecurityLevel,
        [property: JsonPropertyName("floor")] int Floor,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("size")] string? Size
    );

    private sealed record PointRow(
        [property: JsonPropertyName("X")] double X,
        [property: JsonPropertyName("Y")] double Y
    );

    private sealed record BuildingRow(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("paths")] PathRow[] Paths
    );

    private sealed record PathRow(
        [property: JsonPropertyName("PathPoints")] PointRow[] PathPoints,
        [property: JsonPropertyName("PathTypes")] byte[] PathTypes,
        [property: JsonPropertyName("FillMode")] int FillMode
    );
}

public sealed record HumanSiteTemplateExportResult(
    string Path,
    string? BackupPath,
    int TemplateCount,
    long Size,
    string Sha256
);
