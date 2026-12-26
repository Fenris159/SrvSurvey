using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class PegeBoxelPredictorTests
{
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
}
