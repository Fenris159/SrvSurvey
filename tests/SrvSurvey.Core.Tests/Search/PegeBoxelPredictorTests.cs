using System.Runtime.CompilerServices;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class PegeBoxelPredictorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly BoxelAddress Boxel = BoxelAddress.Parse("Dryio Flyuae AA-A h0");
    private const string LateFailure = "The engine failed after the prediction was cancelled.";

    [Fact]
    public async Task SystemsOutsideTheRequestedNamedSectorKeepTheirProceduralNames()
    {
        const long address = 684107179361;
        long next = address + (1L << BoxelAddress.GetSystemNumberShift('b'));
        long last = address + (2L << BoxelAddress.GetSystemNumberShift('b'));
        Assert.True(BoxelAddress.TryFromSystemAddress(address, null, out BoxelAddress? procedural));
        var requested = BoxelAddress.Parse("Col 173 Sector JX-K b24-0");
        Assert.NotEqual(requested.Prefix, procedural!.Prefix);

        IReadOnlyList<BoxelAddress> targets = await PredictAsync(
            requested,
            $$$"""{"Complete":true,"Systems":{"{{{address}}}":null,"{{{next}}}":"{{{requested.Prefix}}}1","{{{last}}}":"Herschel 36"}}"""
        );

        Assert.Equal([procedural.Prefix + "0", requested.Prefix + "1", "Herschel 36"], targets.Select(t => t.Name));
        Assert.Equal([procedural.Prefix + "0", null, "Herschel 36"], targets.Select(target => target.PublicName));
        Assert.Equal([address, next, last], targets.Select(target => target.SystemAddress));
    }

    [Fact]
    public async Task SystemsInAProceduralSectorNeedNoSeparateName()
    {
        BoxelAddress requested = BoxelAddress.Parse("Dryio Flyuae AA-A h0").WithSystemNumber(2);

        BoxelAddress target = Assert.Single(
            await PredictAsync(requested, $$$"""{"Complete":true,"Systems":{"{{{requested.SystemAddress}}}":null}}""")
        );

        Assert.Equal(requested, target);
    }

    [Fact]
    public async Task CancellingDoesNotWaitForARunningPrediction()
    {
        using var runtime = new BlockingPegeRuntime();
        using var predictor = new PegeBoxelPredictor(runtime);
        using var cancellation = new CancellationTokenSource();
        Task<BoxelPrediction?> prediction = predictor.PredictAsync(Boxel, cancellation.Token);
        await runtime.Started.WaitAsync(Timeout);

        await cancellation.CancelAsync().WaitAsync(Timeout);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => prediction.WaitAsync(Timeout));
        runtime.Finish();
        Assert.NotNull(await predictor.PredictAsync(Boxel, CancellationToken.None).WaitAsync(Timeout));
    }

    [Fact]
    public async Task AFailureAfterCancellingIsNotReportedAsUnhandled()
    {
        int unhandled = 0;
        void CountUnhandledFailure(object? sender, UnobservedTaskExceptionEventArgs arguments)
        {
            if (arguments.Exception.InnerExceptions.Any(exception => exception.Message == LateFailure))
            {
                Interlocked.Increment(ref unhandled);
                arguments.SetObserved();
            }
        }

        TaskScheduler.UnobservedTaskException += CountUnhandledFailure;
        try
        {
            WeakReference failure = await CancelAPredictionThatFailsLaterAsync();
            for (int attempt = 0; failure.IsAlive && attempt < 500; attempt++)
            {
#pragma warning disable S1215 // Unhandled failures are reported only when the garbage collector finds their task.
                GC.Collect();
#pragma warning restore S1215
                GC.WaitForPendingFinalizers();
                await Task.Delay(10);
            }

            Assert.False(failure.IsAlive);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= CountUnhandledFailure;
        }

        Assert.Equal(0, unhandled);
    }

    /// <summary>Runs in its own method so that nothing keeps the failed task alive afterwards.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> CancelAPredictionThatFailsLaterAsync()
    {
        using var runtime = new BlockingPegeRuntime(fails: true);
        using var predictor = new PegeBoxelPredictor(runtime);
        using var cancellation = new CancellationTokenSource();
        Task<BoxelPrediction?> prediction = predictor.PredictAsync(Boxel, cancellation.Token);
        await runtime.Started.WaitAsync(Timeout);
        await cancellation.CancelAsync().WaitAsync(Timeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => prediction.WaitAsync(Timeout));

        runtime.Finish();
        return await runtime.Failure.WaitAsync(Timeout);
    }

    [Fact]
    public async Task DisposingLeavesARunningPredictionToCloseTheEngine()
    {
        using var runtime = new BlockingPegeRuntime();
        var predictor = new PegeBoxelPredictor(runtime);
        Task<BoxelPrediction?> prediction = predictor.PredictAsync(Boxel, CancellationToken.None);
        await runtime.Started.WaitAsync(Timeout);

        await Task.Run(predictor.Dispose).WaitAsync(Timeout);

        Assert.False(runtime.IsDisposed);
        runtime.Finish();
        Assert.NotNull(await prediction.WaitAsync(Timeout));
        Assert.True(runtime.IsDisposed);
        Assert.Null(await predictor.PredictAsync(Boxel, CancellationToken.None));
    }

    private static async Task<IReadOnlyList<BoxelAddress>> PredictAsync(BoxelAddress boxel, string json)
    {
        using var predictor = new PegeBoxelPredictor(new StubPegeRuntime(json));
        BoxelPrediction? prediction = await predictor.PredictAsync(boxel, CancellationToken.None);
        return Assert.IsType<BoxelPrediction>(prediction).Targets;
    }

    private sealed class StubPegeRuntime(string prediction) : IPegeRuntime
    {
        public string Predict(long systemAddress, string generatedName) => prediction;

        public void Dispose() { }
    }

    private sealed class BlockingPegeRuntime(bool fails = false) : IPegeRuntime
    {
        private readonly TaskCompletionSource<WeakReference> failure = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim finished = new();

        public Task Started => started.Task;

        public Task<WeakReference> Failure => failure.Task;

        public bool IsDisposed { get; private set; }

        public void Finish() => finished.Set();

        public string Predict(long systemAddress, string generatedName)
        {
            started.TrySetResult();
            finished.Wait(3 * Timeout);
            if (!fails)
            {
                return """{"Complete":true,"Systems":{}}""";
            }

            var exception = new InvalidOperationException(LateFailure);

            // Stays alive until the finalizer that reports unhandled failures has run.
            failure.TrySetResult(new WeakReference(exception, trackResurrection: true));
            throw exception;
        }

        public void Dispose() => IsDisposed = true;
    }
}
