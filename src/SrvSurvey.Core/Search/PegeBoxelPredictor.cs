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
    private volatile bool disposed;

    public PegeBoxelPredictor()
        : this(new NativePegeRuntime()) { }

    /// <summary>
    /// Predicts a boxel's systems. A dense boxel can keep the engine busy for many seconds, so
    /// cancelling returns at once and leaves the engine to finish on its own.
    /// </summary>
    public Task<BoxelPrediction?> PredictAsync(BoxelAddress boxel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(boxel);
        Task<BoxelPrediction?> prediction = Task.Run(
            () => PredictAndRelease(boxel, cancellationToken),
            cancellationToken
        );

        // Nobody waits for a cancelled prediction, so a failure it runs into later must not be reported as unhandled.
        _ = prediction.ContinueWith(
            static failed => _ = failed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
        return prediction.WaitAsync(cancellationToken);
    }

    private BoxelPrediction? PredictAndRelease(BoxelAddress boxel, CancellationToken cancellationToken)
    {
        try
        {
            return Predict(boxel, cancellationToken);
        }
        finally
        {
            ReleaseDisposedRuntime();
        }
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
        disposed = true;
        ReleaseDisposedRuntime();
    }

    /// <summary>Closes the engine, unless a prediction is still using it and will close it afterwards.</summary>
    private void ReleaseDisposedRuntime()
    {
        if (!disposed || !sync.TryEnter())
        {
            return;
        }

        try
        {
            runtime.Dispose();
        }
        finally
        {
            sync.Exit();
        }
    }

    private sealed record Population(bool Complete, Dictionary<long, string?>? Systems);
}
