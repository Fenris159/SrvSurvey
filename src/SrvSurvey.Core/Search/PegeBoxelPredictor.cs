using System.Text.Json;

namespace SrvSurvey.Core.Search;

public sealed record BoxelPrediction(bool Complete, IReadOnlyList<BoxelAddress> Targets);

public interface IPegeRuntime : IDisposable
{
    string? Predict(long systemAddress, string generatedName);
}

public sealed class PegeBoxelPredictor(IPegeRuntime runtime) : IDisposable
{
    private readonly Lock sync = new();
    private bool disposed;

    public PegeBoxelPredictor()
        : this(new NativePegeRuntime()) { }

    public Task<BoxelPrediction?> PredictAsync(BoxelAddress boxel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(boxel);
        return Task.Run(() => Predict(boxel, cancellationToken), cancellationToken);
    }

    private BoxelPrediction? Predict(BoxelAddress boxel, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (disposed)
            {
                return null;
            }

            boxel.TryGetSystemAddress(out long address);
            string? json = runtime.Predict(address, boxel.GeneratedName);
            if (json is null)
            {
                return null;
            }
            Population population = Parse(json);
            int shift = BoxelAddress.GetSystemNumberShift(boxel.MassCode);
            string? proceduralPrefix = FindOtherPrefix(boxel, population.Systems!.Keys);
            var targets = new List<BoxelAddress>(population.Systems.Count);
            foreach ((long id, string? name) in population.Systems)
            {
                BoxelAddress target = boxel with { N2 = (int)(id >> shift), SystemAddress = id, PublicName = null };
                string? displayName = name ?? (proceduralPrefix is null ? null : proceduralPrefix + target.N2);
                targets.Add(
                    string.Equals(displayName, target.GeneratedName, StringComparison.Ordinal)
                        ? target
                        : target with
                        {
                            PublicName = displayName,
                        }
                );
            }
            return new BoxelPrediction(population.Complete, targets);
        }
    }

    /// <summary>
    /// Returns the procedural prefix of these systems when the boxel was requested by its named
    /// sector. Systems outside that sector keep their procedural names, which arrive as null.
    /// </summary>
    private static string? FindOtherPrefix(BoxelAddress boxel, IEnumerable<long> systemAddresses)
    {
        return
            BoxelAddress.TryFromSystemAddress(systemAddresses.FirstOrDefault(), null, out BoxelAddress? located)
            && !string.Equals(located!.Prefix, boxel.Prefix, StringComparison.Ordinal)
            ? located.Prefix
            : null;
    }

    private static Population Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Population>(json) is { Systems: not null } population
                ? population
                : throw new InvalidDataException("The boxel prediction did not contain any system data.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The boxel prediction could not be read.", exception);
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (!disposed)
            {
                disposed = true;
                runtime.Dispose();
            }
        }
    }

    private sealed record Population(bool Complete, Dictionary<long, string?>? Systems);
}
