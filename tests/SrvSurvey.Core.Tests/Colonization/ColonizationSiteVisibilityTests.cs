using System.Net;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Core.Tests.Colonization;

public sealed class ColonizationSiteVisibilityTests
{
    private readonly ColonizationBuildCatalog catalog = ColonizationBuildCatalog.LoadEmbedded();

    [Fact]
    public void ArchitectMatchIsCaseInsensitiveAndRequiresBothNames()
    {
        Assert.True(ColonizationSiteVisibility.CommanderIsArchitect("Test Cmdr", "test cmdr"));
        Assert.True(ColonizationSiteVisibility.CommanderIsArchitect(" Test Cmdr ", "Test Cmdr"));
        Assert.False(ColonizationSiteVisibility.CommanderIsArchitect(null, "Test Cmdr"));
        Assert.False(ColonizationSiteVisibility.CommanderIsArchitect("Test Cmdr", null));
        Assert.False(ColonizationSiteVisibility.CommanderIsArchitect("Other Cmdr", "Test Cmdr"));
        Assert.False(ColonizationSiteVisibility.CommanderIsArchitect(string.Empty, "Test Cmdr"));
        Assert.True(ColonizationSiteVisibility.CanLoadSystem(null, "Test Cmdr"));
        Assert.True(ColonizationSiteVisibility.CanLoadSystem(" ", "Test Cmdr"));
        Assert.True(ColonizationSiteVisibility.CanLoadSystem("Test Cmdr", "test cmdr"));
        Assert.False(ColonizationSiteVisibility.CanLoadSystem("Other Cmdr", "Test Cmdr"));
        Assert.False(ColonizationSiteVisibility.CanLoadSystem("Other Cmdr", null));
    }

    [Fact]
    public void NonArchitectsSeeOnlyOrbitalPlannedSites()
    {
        var complete = new ColonizationSystemSite
        {
            Id = "complete",
            Status = ColonizationSystemSiteStatus.Complete,
            BuildType = "hestia",
        };
        var orbitalPlan = new ColonizationSystemSite
        {
            Id = "orbital",
            Status = ColonizationSystemSiteStatus.Plan,
            BuildType = "vesta",
        };
        var surfacePlan = new ColonizationSystemSite
        {
            Id = "surface",
            Status = ColonizationSystemSiteStatus.Plan,
            BuildType = "hestia",
        };

        Assert.True(ColonizationSiteVisibility.CanViewerSeeSite(complete, false, catalog));
        Assert.True(ColonizationSiteVisibility.CanViewerSeeSite(orbitalPlan, false, catalog));
        Assert.False(ColonizationSiteVisibility.CanViewerSeeSite(surfacePlan, false, catalog));
        Assert.True(ColonizationSiteVisibility.CanViewerSeeSite(surfacePlan, true, catalog));
    }

    [Fact]
    public void NonArchitectsSeeOnlyCatalogResolvableOrbitalPlans()
    {
        var vestaPrimary = new ColonizationSystemSite
        {
            Id = "vesta-primary",
            Status = ColonizationSystemSiteStatus.Plan,
            BuildType = "Vesta (primary)",
        };
        var journalGuess = new ColonizationSystemSite
        {
            Id = "outpost-guess",
            Status = ColonizationSystemSiteStatus.Plan,
            BuildType = "outpost?",
        };
        var inProgressSurface = new ColonizationSystemSite
        {
            Id = "surface-build",
            Status = ColonizationSystemSiteStatus.Build,
            BuildType = "hestia",
        };

        Assert.True(ColonizationSiteVisibility.CanViewerSeeSite(vestaPrimary, false, catalog));
        Assert.False(ColonizationSiteVisibility.CanViewerSeeSite(journalGuess, false, catalog));
        Assert.True(ColonizationSiteVisibility.CanViewerSeeSite(journalGuess, true, catalog));
        Assert.True(ColonizationSiteVisibility.CanViewerSeeSite(inProgressSurface, false, catalog));
    }

    [Fact]
    public async Task NexusMembershipChecksMatchingSystemSkipsForbiddenAndWrapsNetworkFailures()
    {
        var client = new StubNexusClient
        {
            Summaries = [new() { Id = "denied" }, new() { Id = "unauthorized" }, new() { Id = "allowed" }],
            ForbiddenIds = ["denied"],
            UnauthorizedIds = ["unauthorized"],
            Nexuses =
            [
                new()
                {
                    Id = "allowed",
                    Owner = "Nexus Owner",
                    Commanders = [" TEST cmdr "],
                    Systems = [new() { SystemAddress = 99 }],
                },
            ],
        };

        Assert.True(await ColonizationSiteVisibility.IsCommanderNexusMemberAsync(client, 99, "Test Cmdr", "key"));
        Assert.True(await ColonizationSiteVisibility.IsCommanderNexusMemberAsync(client, 99, "nexus owner", "key"));
        Assert.False(await ColonizationSiteVisibility.IsCommanderNexusMemberAsync(client, 88, "Test Cmdr", "key"));
        Assert.False(await ColonizationSiteVisibility.IsCommanderNexusMemberAsync(client, 0, "Test Cmdr", "key"));
        Assert.False(await ColonizationSiteVisibility.IsCommanderNexusMemberAsync(client, 99, "Test Cmdr", null));

        client.ListFailure = new RavenColonialServiceException(HttpStatusCode.Unauthorized, "load nexuses", "denied");
        Assert.False(await ColonizationSiteVisibility.IsCommanderNexusMemberAsync(client, 99, "Test Cmdr", "key"));

        client.ListFailure = new HttpRequestException("offline");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ColonizationSiteVisibility.IsCommanderNexusMemberAsync(client, 99, "Test Cmdr", "key")
        );
    }

    private sealed class StubNexusClient : IRavenColonialClient, IRavenColonialNexusReader
    {
        public IReadOnlyList<ColonizationNexusSummary> Summaries { get; init; } = [];
        public HashSet<string> ForbiddenIds { get; init; } = [];
        public HashSet<string> UnauthorizedIds { get; init; } = [];
        public IReadOnlyList<ColonizationNexus> Nexuses { get; init; } = [];
        public Exception? ListFailure { get; set; }

        public Task<IReadOnlyList<ColonizationNexusSummary>> GetCommanderNexusesAsync(
            string commander,
            string apiKey,
            CancellationToken cancellationToken = default
        ) =>
            ListFailure is not null
                ? Task.FromException<IReadOnlyList<ColonizationNexusSummary>>(ListFailure)
                : Task.FromResult(Summaries);

        public Task<ColonizationNexus?> GetNexusAsync(
            string id,
            string commander,
            string apiKey,
            CancellationToken cancellationToken = default
        )
        {
            if (ForbiddenIds.Contains(id))
            {
                return Task.FromException<ColonizationNexus?>(
                    new RavenColonialServiceException(HttpStatusCode.Forbidden, "load nexus", "forbidden")
                );
            }

            if (UnauthorizedIds.Contains(id))
            {
                return Task.FromException<ColonizationNexus?>(
                    new RavenColonialServiceException(HttpStatusCode.Unauthorized, "load nexus", "unauthorized")
                );
            }

            return Task.FromResult(Nexuses.SingleOrDefault(nexus => nexus.Id == id));
        }

        public Task<ColonizationCommanderProjects> GetCommanderProjectsAsync(
            string commanderName,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<string?> GetCommanderByApiKeyAsync(string apiKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SaveHiddenProjectIdsAsync(
            string commanderName,
            IEnumerable<string> hiddenProjectIds,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationProject?> GetProjectAsync(
            string buildId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationProject?> GetProjectAsync(
            long systemAddress,
            long marketId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationProject> UpdateProjectAsync(
            ColonizationProjectUpdate update,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task MarkProjectCompleteAsync(
            string buildId,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task ContributeToProjectAsync(
            string buildId,
            string commanderName,
            IReadOnlyDictionary<string, int> contributions,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task SetPrimaryProjectAsync(
            string commanderName,
            string? buildId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task LinkCommanderAsync(
            string buildId,
            string commanderName,
            string? apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task UnlinkCommanderAsync(
            string buildId,
            string commanderName,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<ColonizationSystemSite>> GetSystemSitesAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<string?> GetSystemArchitectAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationSystemRecord> GetSystemAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationSystemRecord> ImportSystemBodiesAsync(
            string systemNameOrAddress,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationSystemRecord> UpdateSystemSitesAsync(
            string systemNameOrAddress,
            ColonizationSystemSiteUpdate update,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task PatchSystemSiteAsync(
            string systemNameOrAddress,
            string siteId,
            ColonizationSystemSitePatch patch,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationProject?> CreateProjectAsync(
            ColonizationProjectCreate project,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationFleetCarrier?> GetFleetCarrierAsync(
            long marketId,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<ColonizationFleetCarrier> PublishFleetCarrierAsync(
            ColonizationFleetCarrierRegistration carrier,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, int>> ReplaceFleetCarrierCargoAsync(
            long marketId,
            IReadOnlyDictionary<string, int> cargo,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, int>> AdjustFleetCarrierCargoAsync(
            long marketId,
            IReadOnlyDictionary<string, int> cargoChanges,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task PublishCurrentShipAsync(
            ColonizationCurrentShip ship,
            string apiKey,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }
}
