using System.Reflection;
using System.Text.Json;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Exobiology;

public sealed class NebulaCatalog
{
    private const string EmbeddedResourceName = "SrvSurvey.Core.Resources.nebulae.json";

    private readonly GalacticCoordinate[] coordinates;

    public NebulaCatalog(IEnumerable<GalacticCoordinate> coordinates)
    {
        ArgumentNullException.ThrowIfNull(coordinates);
        this.coordinates = coordinates.ToArray();
    }

    public int Count => coordinates.Length;

    public double FindDistanceToClosest(GalacticCoordinate position)
    {
        if (coordinates.Length == 0)
        {
            return double.MaxValue;
        }

        double minimumSquaredDistance = double.MaxValue;
        foreach (GalacticCoordinate coordinate in coordinates)
        {
            double x = position.X - coordinate.X;
            double y = position.Y - coordinate.Y;
            double z = position.Z - coordinate.Z;
            double squaredDistance = (x * x) + (y * y) + (z * z);
            if (squaredDistance < minimumSquaredDistance)
            {
                minimumSquaredDistance = squaredDistance;
            }
        }

        return Math.Sqrt(minimumSquaredDistance);
    }

    private static readonly Lazy<NebulaCatalog> EmbeddedCatalog = new(LoadEmbeddedUncached);

    public static NebulaCatalog LoadEmbedded() => EmbeddedCatalog.Value;

    private static NebulaCatalog LoadEmbeddedUncached()
    {
        Assembly assembly = typeof(NebulaCatalog).Assembly;
        using Stream stream =
            assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"The embedded nebula catalog {EmbeddedResourceName} is missing.");
        return Load(stream);
    }

    public static NebulaCatalog Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The nebula catalog is not a JSON array.");
            }

            GalacticCoordinate[] coordinates = document.RootElement.EnumerateArray().Select(ParseCoordinate).ToArray();
            return new NebulaCatalog(coordinates);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The nebula catalog is not valid JSON.", ex);
        }
    }

    private static GalacticCoordinate ParseCoordinate(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 3)
        {
            throw new InvalidDataException("The nebula catalog contains an invalid coordinate.");
        }

        JsonElement[] values = element.EnumerateArray().ToArray();
        if (
            values.Any(value =>
                value.ValueKind != JsonValueKind.Number
                || !value.TryGetDouble(out double number)
                || !double.IsFinite(number)
            )
        )
        {
            throw new InvalidDataException("The nebula catalog contains a non-numeric coordinate.");
        }

        return new GalacticCoordinate(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());
    }
}
