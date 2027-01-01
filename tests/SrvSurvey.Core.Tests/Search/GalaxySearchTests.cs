using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class GalaxySearchTests
{
    [Fact]
    public async Task RanksFirstSystemsByPositionAcrossBoxelBoundariesAndOmitsUncertainStarts()
    {
        var search = new GalaxySearch(() =>
            new Runtime(
                (address, _) =>
                    address switch
                    {
                        5367098788688 =>
                            """{"Complete":true,"System":{"Name":"Centre","SystemAddress":"5367098788688","Position":{"X":-4,"Y":-3,"Z":0}}}""",
                        5368172530512 =>
                            """{"Complete":true,"System":{"Name":"East","SystemAddress":"40552544619344","Position":{"X":6,"Y":0,"Z":0}}}""",
                        5367098919760 =>
                            """{"Complete":false,"System":{"Name":"Uncertain","SystemAddress":"40551471008592","Position":{"X":4,"Y":5,"Z":0}}}""",
                        _ => """{"Complete":true}""",
                    }
            )
        );
        GalaxySearchResult? result = await search.FindAsync(
            "Here",
            new GalacticCoordinate(4, 0, 0),
            'a',
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.True(result.Incomplete);
        Assert.Equal(["East", "Centre"], result.Systems.Select(item => item.Name));
        Assert.Equal([2L, 0L], result.Systems.Select(item => item.Sequence));
        Assert.Equal(2, result.Systems[0].Distance);
        Assert.Equal(Math.Sqrt(73), result.Systems[1].Distance);
    }

    [Fact]
    public async Task ResolvesAnExactNameAndSearchesOnlyTheRequestedMassCode()
    {
        var search = new GalaxySearch(() =>
            new Runtime(
                (address, name) =>
                    (address, name) switch
                    {
                        (0, "Sol") =>
                            """{"System":{"Name":"Sol","SystemAddress":"10477373803","Position":{"X":0,"Y":0,"Z":0}}}""",
                        (10477373803, _) =>
                            """{"Complete":true,"System":{"Name":"Sol","SystemAddress":"10477373803","Position":{"X":0,"Y":0,"Z":0}}}""",
                        (83852530386, _) =>
                            """{"Complete":true,"System":{"Name":"Rana","SystemAddress":"83852530386","Position":{"X":3,"Y":4,"Z":0}}}""",
                        _ => """{"Complete":true}""",
                    }
            )
        );
        GalaxySearchResult? result = await search.FindAsync("Sol", null, 'c', CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result.Incomplete);
        Assert.Equal(new GalaxySearchHit("Rana", 83852530386, 5), Assert.Single(result.Systems));
        Assert.Null(await search.FindAsync("Unknown", null, 'c', CancellationToken.None));
    }

    [Fact]
    public async Task PublishesOnlyTheNearestTenInOrderEvenWhenALaterBoxelContainsACloserSystem()
    {
        var points = new Dictionary<long, (int X, int Y, int Z)>
        {
            [5367098788688] = (0, 0, 0),
            [5368172530512] = (14, 0, 0),
            [5367098919760] = (0, 6, 0),
            [5367098788696] = (0, 0, 7),
            [5367098657616] = (0, -8, 0),
            [5367098788680] = (0, 0, -9),
            [5366025046864] = (-10, 0, 0),
            [5368172661584] = (8, 6, 0),
            [5368172530520] = (12, 0, 5),
            [5367098919768] = (0, 6, 8),
            [5368172661592] = (6, 6, 6),
            [5366024915784] = (-6, -6, -6),
        };
        var search = new GalaxySearch(() =>
            new Runtime(
                (address, _) =>
                    points.TryGetValue(address, out (int X, int Y, int Z) point)
                        ? $$"""{"Complete":true,"System":{"Name":"Start","SystemAddress":"{{address}}","Position":{"X":{{point.X}},"Y":{{point.Y}},"Z":{{point.Z}} } } }"""
                        : """{"Complete":true}"""
            )
        );
        var progress = new RecordingProgress<IReadOnlyList<GalaxySearchHit>>();
        GalaxySearchResult? result = await search.FindAsync(
            "Home",
            new GalacticCoordinate(0, 0, 0),
            'a',
            CancellationToken.None,
            progress: progress
        );

        Assert.NotNull(result);
        IReadOnlyList<GalaxySearchHit> firstPage = Assert.Single(progress.Reports);
        Assert.Equal(
            [
                5367098788688L,
                5367098919760,
                5367098788696,
                5367098657616,
                5367098788680,
                5366025046864,
                5367098919768,
                5368172661584,
                5366024915784,
                5368172661592,
            ],
            firstPage.Select(hit => hit.SystemAddress)
        );
        Assert.Equal(firstPage, result.Systems.Take(10));
        Assert.Equal([13d, 14d], result.Systems.Skip(10).Select(hit => hit.Distance));
    }

    private sealed class Runtime(Func<long, string, string> query) : IGalaxySearchRuntime
    {
        public string Search(long boxelAddress, string originName) => query(boxelAddress, originName);

        public void Dispose() { }
    }
}
