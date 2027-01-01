using Avalonia.Headless.XUnit;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class GalaxySearchViewModelTests
{
    [Fact]
    public async Task CurrentLocationUsesJournalCoordinatesAndFollowsJumpsOnlyWhenSelected()
    {
        var galaxy = new GalaxySearchViewModel(
            new GalaxySearch(() =>
                new Runtime(address =>
                    address switch
                    {
                        0 => "{}",
                        83852530386 =>
                            """{"Complete":true,"System":{"Name":"Rana","SystemAddress":"83852530386","Position":{"X":3,"Y":4,"Z":0}}}""",
                        _ => """{"Complete":true}""",
                    }
                )
            )
        );
        galaxy.UpdateLocation("Home", new GalacticCoordinate(0, 0, 0), true);
        galaxy.Origin = "Missing";
        galaxy.UpdateLocation("Here", new GalacticCoordinate(3, 3, 0), false);
        Assert.Equal("Missing", galaxy.Origin);
        await galaxy.SearchAsync();
        Assert.Contains("unique system", galaxy.Status);
        Assert.Empty(galaxy.Systems);

        galaxy.UseCurrentCommand.Execute(null);
        Assert.Equal("Here", galaxy.Origin);
        await galaxy.SearchAsync();
        Assert.Equal(new GalaxySearchHit("Rana", 83852530386, 1), Assert.Single(galaxy.Systems));
        Assert.Empty(galaxy.Status);
        galaxy.UpdateLocation("Next", new GalacticCoordinate(10, 5, 0), false);
        Assert.Empty(galaxy.Systems);
        Assert.Equal("Next", galaxy.Origin);
    }

    [Fact]
    public async Task ChangingMassCodeCancelsTheOldSearchAndDiscardsLateResults()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var galaxy = new GalaxySearchViewModel(
            new GalaxySearch(() =>
                new Runtime(
                    address =>
                    {
                        started.TrySetResult();
                        release.Wait();
                        return address == 83852530386
                            ? """{"Complete":true,"System":{"Name":"Rana","SystemAddress":"83852530386","Position":{"X":3,"Y":4,"Z":0}}}"""
                            : """{"Complete":true}""";
                    },
                    finished
                )
            )
        );
        galaxy.UpdateLocation("Home", new GalacticCoordinate(0, 0, 0), true);
        Task search = galaxy.SearchAsync();
        await started.Task;
        galaxy.MassCode = "a";
        release.Set();
        await Task.WhenAll(search, finished.Task);

        Assert.Empty(galaxy.Systems);
        Assert.Empty(galaxy.Status);
        Assert.False(galaxy.IsSearching);
        Assert.Contains("50 ly", galaxy.RangeHint);
    }

    [Theory]
    [InlineData(null, "updated PEGE library")]
    [InlineData("""{"Complete":true}""", "No populated boxels")]
    [InlineData("""{"Complete":false}""", "skipped")]
    public async Task ExplainsWhyNoStartingSystemsAreAvailable(string? response, string message)
    {
        var galaxy = new GalaxySearchViewModel(
            new GalaxySearch(() => new Runtime(_ => response ?? throw new NotSupportedException()))
        );
        galaxy.UpdateLocation("Home", new GalacticCoordinate(0, 0, 0), true);
        await galaxy.SearchAsync();
        Assert.Empty(galaxy.Systems);
        Assert.Contains(message, galaxy.Status);
        Assert.False(galaxy.IsSearching);
    }

    [AvaloniaFact]
    public async Task ContinuesOnTheSelectedPageAndStopsAtFiftyPagesOfTen()
    {
        var clock = new SearchClock();
        var galaxy = new GalaxySearchViewModel(
            new GalaxySearch(
                () =>
                    new Runtime(address =>
                    {
                        if (address == 5364951305040)
                        {
                            clock.Seconds = 30;
                        }
                        return CellCenter(address);
                    }),
                clock
            )
        )
        {
            MassCode = "a",
        };
        galaxy.UpdateLocation("Home", new GalacticCoordinate(0, 0, 0), true);

        await galaxy.SearchAsync();
        Assert.Equal("Continue searching", galaxy.SearchButtonText);
        Assert.Equal([1, 2], galaxy.PageNumbers);
        Assert.Equal(10, galaxy.Systems.Count);
        Assert.False(galaxy.CanGoBack);
        Assert.True(galaxy.CanGoForward);
        galaxy.NextPageCommand.Execute(null);
        Assert.False(galaxy.CanGoForward);
        Assert.Equal(9, galaxy.Systems.Count);
        IReadOnlyList<GalaxySearchHit> pausedPage = galaxy.Systems;

        await galaxy.SearchAsync();
        Assert.Equal("Page 2 of 50 · 500 systems", galaxy.PageSummary);
        Assert.Equal(10, galaxy.Systems.Count);
        Assert.Equal(pausedPage, galaxy.Systems.Take(9));
        galaxy.PreviousPageCommand.Execute(null);
        Assert.Equal(0, galaxy.PageIndex);
        Assert.Equal(0, galaxy.Systems[0].Distance);
        galaxy.PageIndex = 49;
        Assert.Equal(10, galaxy.Systems.Count);
        Assert.Equal(50, galaxy.Systems[^1].Distance);
        Assert.False(galaxy.CanGoForward);
        Assert.True(galaxy.CanGoBack);
        Assert.False(galaxy.CanCancel);
        Assert.Equal("Search", galaxy.SearchButtonText);
    }

    [AvaloniaFact]
    public async Task CancellingKeepsConfirmedPagesUntilTheSearchRangeChanges()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var galaxy = new GalaxySearchViewModel(
            new GalaxySearch(() =>
                new Runtime(
                    address =>
                    {
                        if (address == 5363877563216)
                        {
                            started.SetResult();
                            release.Wait();
                        }
                        return CellCenter(address);
                    },
                    finished
                )
            )
        )
        {
            MassCode = "a",
        };
        galaxy.UpdateLocation("Home", new GalacticCoordinate(0, 0, 0), true);
        Task search = galaxy.SearchAsync();
        await Task.WhenAny(search, started.Task);
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(galaxy.IsSearching);
            galaxy.NextPageCommand.Execute(null);
            Assert.Equal(1, galaxy.PageIndex);
            galaxy.CancelCommand.Execute(null);
        }
        finally
        {
            release.Set();
            if (started.Task.IsCompleted)
            {
                await finished.Task;
            }
        }
        await search;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, galaxy.PageIndex);
        Assert.Equal(10, galaxy.Systems.Count);
        Assert.False(galaxy.CanCancel);
        Assert.Equal("Search cancelled.", galaxy.Status);

        galaxy.Expanded = true;
        Assert.Contains("120 ly", galaxy.RangeHint);
        Assert.Empty(galaxy.Systems);
        Assert.Empty(galaxy.PageNumbers);
        Assert.Equal(0, galaxy.PageIndex);
    }

    // One system at the centre of every 10 ly cell around Sol.
    private static string CellCenter(long address)
    {
        long x = ((address >> 30) - 4998) * 10;
        long y = (((address >> 17) & 8191) - 4098) * 10;
        long z = (((address >> 3) & 16383) - 2410) * 10;
        return $$"""{"Complete":true,"System":{"Name":"Start","SystemAddress":"{{address}}","Position":{"X":{{x}},"Y":{{y}},"Z":{{z}} } } }""";
    }

    private sealed class SearchClock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => Seconds;
    }

    private sealed class Runtime(Func<long, string> query, TaskCompletionSource? finished = null) : IGalaxySearchRuntime
    {
        public string Search(long boxelAddress, string originName) => query(boxelAddress);

        public void Dispose() => finished?.TrySetResult();
    }
}
