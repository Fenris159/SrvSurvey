using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class StationInfoViewModelTests
{
    /// <summary>Current and historical legal contacts remain visible when the provider reports them.</summary>
    [Theory]
    [InlineData("Record Cleaner", "Record Cleaner")]
    [InlineData("UnderworldContact", "Record Cleaner")]
    [InlineData("underworldcontact", "Record Cleaner")]
    [InlineData("Interstellar Factors", "Interstellar Factors")]
    [InlineData("Interstellar Factors Contact", "Interstellar Factors")]
    public async Task ReportedLegalContactAppearsInStationServices(string service, string expected)
    {
        SystemSummary summary = Summary();
        SystemStationSummary station = summary.Stations.Single(item => item.Name == "Raven Port");
        using var viewModel = new StationInfoViewModel(
            new FakeSummaryClient(summary with { Stations = [station with { Services = [service] }] })
        );
        await viewModel.UpdateCurrentSystemAsync("Test", 42);
        viewModel.UpdateStatus(Status("Raven Port", GuiFocus.ExternalPanel));
        Assert.Equal([expected], viewModel.RelevantServices);
    }

    [Fact]
    public async Task SelectedStationUsesLegacyPanelGateAndPresentsDetails()
    {
        using var viewModel = new StationInfoViewModel(new FakeSummaryClient(Summary()));
        await viewModel.UpdateCurrentSystemAsync("Test", 42);
        viewModel.UpdateStatus(Status("Raven Port", GuiFocus.ExternalPanel));

        Assert.True(viewModel.ShouldShow);
        Assert.Equal("Raven Port", viewModel.StationName);
        Assert.False(viewModel.IsQuestTagged);
        viewModel.UpdateQuestTags(["raven port"]);
        Assert.True(viewModel.IsQuestTagged);
        Assert.Equal("Planetary Port", viewModel.StationType);
        Assert.Equal("Largest pad: Large", viewModel.LargestPadText);
        Assert.Equal("Cooperative · Democracy", viewModel.FactionText);
        Assert.Equal(new StationInfoLineViewModel("High Tech", "75%"), viewModel.EconomyLines[0]);
        Assert.Equal(
            ["Shipyard", "Market", "Universal Cartographics", "Vista Genomics", "Material Trader"],
            viewModel.RelevantServices
        );
        Assert.Same(viewModel.EconomyLines, viewModel.EconomyLines);
        Assert.Same(viewModel.RelevantServices, viewModel.RelevantServices);
        Assert.Equal(["Narcotics"], viewModel.ProhibitedCommodities);
    }

    [Fact]
    public async Task DuplicateStationRecordsRetainReportedServicesWithoutInventingVistaGenomics()
    {
        SystemSummary summary = Summary();
        SystemStationSummary station = summary.Stations.Single(item => item.Name == "Raven Port");
        summary = summary with { Stations = [station with { Services = [] }, station] };
        using var viewModel = new StationInfoViewModel(new FakeSummaryClient(summary));
        await viewModel.UpdateCurrentSystemAsync("Test", 42);
        viewModel.UpdateStatus(Status("Raven Port", GuiFocus.ExternalPanel));

        Assert.Contains("Vista Genomics", viewModel.RelevantServices);

        SystemStationSummary withoutVista = station with { Services = ["Market"] };
        using var other = new StationInfoViewModel(new FakeSummaryClient(summary with { Stations = [withoutVista] }));
        await other.UpdateCurrentSystemAsync("Test", 42);
        other.UpdateStatus(Status("Raven Port", GuiFocus.ExternalPanel));
        Assert.Equal(["Market"], other.RelevantServices);
    }

    [Fact]
    public async Task ToggleHidesAutomaticOverlayAndForcesItOutsidePanel()
    {
        using var viewModel = new StationInfoViewModel(new FakeSummaryClient(Summary()));
        await viewModel.UpdateCurrentSystemAsync("Test", 42);
        viewModel.UpdateStatus(Status("Raven Port", GuiFocus.ExternalPanel));

        Assert.True(viewModel.ToggleForcedVisibility());
        Assert.False(viewModel.ShouldShow);
        Assert.True(viewModel.ToggleForcedVisibility());
        Assert.True(viewModel.ShouldShow);

        viewModel.UpdateStatus(Status("Raven Port", GuiFocus.NoFocus));
        Assert.False(viewModel.ShouldShow);
        Assert.True(viewModel.ToggleForcedVisibility());
        Assert.True(viewModel.IsForced);
        Assert.True(viewModel.ShouldShow);
        viewModel.UpdateMusicTrack("GalaxyMap");
        Assert.True(viewModel.ShouldShow);
        Assert.True(viewModel.ToggleForcedVisibility());
        Assert.False(viewModel.ShouldShow);

        Assert.True(viewModel.ToggleForcedVisibility());
        Assert.True(viewModel.IsForced);
        await viewModel.UpdateCurrentSystemAsync("Next", 43);
        Assert.False(viewModel.IsForced);
        Assert.False(viewModel.ShouldShow);
    }

    [Fact]
    public async Task ConstructionSitesAndForeignDestinationsAreExcluded()
    {
        using var viewModel = new StationInfoViewModel(new FakeSummaryClient(Summary()));
        await viewModel.UpdateCurrentSystemAsync("Test", 42);

        viewModel.UpdateStatus(Status("Planetary Construction Site: Hope", GuiFocus.ExternalPanel));
        Assert.False(viewModel.ShouldShow);

        viewModel.UpdateStatus(Status("Raven Port", GuiFocus.ExternalPanel, systemAddress: 99));
        Assert.False(viewModel.ShouldShow);
    }

    [Fact]
    public async Task DisabledAutomaticSettingAlsoDisablesForcedOverlay()
    {
        using var viewModel = new StationInfoViewModel(new FakeSummaryClient(Summary()));
        await viewModel.UpdateCurrentSystemAsync("Test", 42);
        viewModel.UpdateStatus(Status("Raven Port", GuiFocus.NoFocus));
        viewModel.AutoShow = false;

        Assert.False(viewModel.ToggleForcedVisibility());
        Assert.False(viewModel.IsForced);
        Assert.False(viewModel.ShouldShow);
    }

    [Fact]
    public async Task LookupWarningsAndFailuresUseAggregatedStatusAndLogDetails()
    {
        var logs = new List<string>();
        var client = new FakeSummaryClient(Summary())
        {
            Warnings =
            [
                "EDSM bodies data is temporarily rate-limited (HTTP 429).",
                "EDSM traffic data is temporarily rate-limited (HTTP 429).",
            ],
        };
        using var viewModel = new StationInfoViewModel(client, log: logs.Add);

        await viewModel.UpdateCurrentSystemAsync("Test", 42);

        Assert.Equal("EDSM temporarily rate-limited.", viewModel.StatusMessage);
        Assert.Equal(2, logs.Count);

        client.ThrowException = new HttpRequestException("502 Bad Gateway");
        await viewModel.UpdateCurrentSystemAsync("Next", 43);

        Assert.Equal("Station data unavailable.", viewModel.StatusMessage);
        Assert.Equal(3, logs.Count);
    }

    private static EliteStatus Status(string name, GuiFocus focus, long systemAddress = 42)
    {
        return new EliteStatus
        {
            GuiFocus = focus,
            Destination = new StatusDestination { System = systemAddress, Name = name },
        };
    }

    private static SystemSummary Summary()
    {
        return new SystemSummary(
            "Test",
            42,
            null,
            null,
            true,
            0,
            0,
            null,
            null,
            null,
            null,
            new SystemPoiSummary(0, 0, 0, 0, 0, 0, 0),
            []
        )
        {
            Stations =
            [
                new SystemStationSummary(
                    1,
                    "Raven Port",
                    "Planetary Port",
                    "High Tech",
                    new Dictionary<string, double> { ["Industrial"] = 25, ["High Tech"] = 75 },
                    "Cooperative",
                    "Democracy",
                    ["Market", "Material Trader", "Shipyard", "Dock", "Universal Cartographics", "Vista Genomics"],
                    new StationLandingPadSummary(2, 1, 1),
                    ["Narcotics"],
                    DateTimeOffset.Parse(
                        "2026-07-25T00:00:00Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    )
                ),
            ],
        };
    }

    private sealed class FakeSummaryClient(SystemSummary summary) : ISystemSummaryClient
    {
        public IReadOnlyList<string> Warnings { get; set; } = [];

        public Exception? ThrowException { get; set; }

        public Task<SystemSummaryLoadResult> GetAsync(
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        )
        {
            if (ThrowException is not null)
            {
                return Task.FromException<SystemSummaryLoadResult>(ThrowException);
            }

            return Task.FromResult(new SystemSummaryLoadResult(summary, Warnings));
        }
    }
}
