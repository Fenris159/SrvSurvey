using System.Net;
using System.Text;
using System.Text.Json;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Core.Tests.Colonization;

public sealed partial class RavenColonialClientTests
{
    [Fact]
    public async Task NexusIndexAuthenticatesAndRetainsPublicAndPrivateMemberships()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal("/root/api/Cmdr/nexus", request.RequestUri!.AbsolutePath);
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.Equal(
                    Convert.ToBase64String(Encoding.UTF8.GetBytes("Cmdr Étoile")),
                    Assert.Single(request.Headers.GetValues("rcc-cmdr0"))
                );
                return Json(
                    """[null,{"id":"b","name":"Beta","owner":"Other","open":false,"destination":"Far Away"},{"id":"a","name":"Alpha","open":true},{"id":"a","name":"Duplicate"},{"id":"","name":"Invalid"},{"id":"c","name":" "}]"""
                );
            })
        );
        IReadOnlyList<ColonizationNexusSummary> entries = await client.GetCommanderNexusesAsync(
            " Cmdr Étoile ",
            " test-key "
        );
        Assert.Equal(["a", "b"], entries.Select(entry => entry.Id));
        Assert.True(entries[0].Open);
        Assert.False(entries[1].Open);
        Assert.Equal("Other", entries[1].Owner);
        Assert.Equal("Far Away", entries[1].Destination);
    }

    [Fact]
    public async Task NexusDetailsReadNestedProjectsAndAssignmentsWithOmittedZeroValues()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal("/root/api/Chain/test%20route", request.RequestUri!.AbsolutePath);
                Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.True(request.Headers.Contains("rcc-cmdr0"));
                return Json(
                    """
                    {"id":"test route","name":"Test route","owner":"Cmdr Test","open":true,"notes":"Route notes",
                     "cmdrs":[null,"","Cmdr Other"],"hubs":[12],
                     "fcs":[null,{"marketId":0},{"marketId":42,"name":"ABC-123","cargo":{"steel":50}},{"marketId":42}],
                     "systems":[null,{"id64":"12","name":"Test System","nickname":"Hub","total":"100","needs":{"steel":100},"fcs":[42],"buildTypes":{"outpost":1},
                     "builds":[null,{"buildId":""},{"buildId":"build","buildName":"Test Port","maxNeed":100,"sumNeed":100}]}]}
                    """
                );
            })
        );
        ColonizationNexus nexus = Assert.IsType<ColonizationNexus>(
            await client.GetNexusAsync(" test route ", "Cmdr Test", "test-key")
        );
        Assert.Equal("Cmdr Test", nexus.Owner);
        Assert.Equal("Route notes", nexus.Notes);
        Assert.True(nexus.Open);
        Assert.Equal("Cmdr Other", Assert.Single(nexus.Commanders));
        Assert.Equal(12, Assert.Single(nexus.Hubs));
        Assert.Equal(50, Assert.Single(nexus.FleetCarriers).Cargo["steel"]);
        ColonizationNexusSystem system = Assert.Single(nexus.Systems);
        Assert.Equal(12, system.SystemAddress);
        Assert.Equal("Hub", system.Nickname);
        Assert.Equal(100, system.Total);
        Assert.Null(system.Progress);
        Assert.Equal(100, system.Needs!["steel"]);
        Assert.Equal(42, Assert.Single(system.FleetCarrierIds));
        Assert.Equal(1, system.BuildTypes["outpost"]);
        Assert.Equal("build", Assert.Single(system.Builds).BuildId);
    }

    [Fact]
    public async Task NexusPreservesCarriersWithUnknownAndOmittedCargo()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ =>
                Json("""{"id":"n","name":"Nexus","fcs":[{"marketId":42,"cargo":null},{"marketId":43}]}""")
            )
        );
        ColonizationNexus nexus = Assert.IsType<ColonizationNexus>(await client.GetNexusAsync("n", "Test", "key"));
        Assert.Equal([42L, 43L], nexus.FleetCarriers.Select(carrier => carrier.MarketId));
        Assert.Null(nexus.FleetCarriers[0].Cargo);
        Assert.Empty(nexus.FleetCarriers[1].Cargo);
    }

    [Theory]
    [InlineData("{\"id\":\"n\",\"name\":\"Nexus\"}")]
    [InlineData("{\"id\":\"n\",\"name\":\"Nexus\",\"cmdrs\":null,\"fcs\":null,\"hubs\":null,\"systems\":null}")]
    public async Task NexusDetailsNormalizeOptionalCollections(string body)
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json(body)));
        ColonizationNexus nexus = Assert.IsType<ColonizationNexus>(await client.GetNexusAsync("n", "Test", "key"));
        Assert.Empty(nexus.Commanders);
        Assert.Empty(nexus.FleetCarriers);
        Assert.Empty(nexus.Systems);
        Assert.Empty(nexus.Hubs);
        Assert.Null(nexus.Notes);
    }

    [Fact]
    public async Task NexusNormalizesOptionalSystemCollections()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ =>
                Json(
                    """{"id":"n","name":"Nexus","systems":[{"id64":1,"name":"Test","builds":null,"fcs":null,"buildTypes":null}]}"""
                )
            )
        );
        ColonizationNexus nexus = Assert.IsType<ColonizationNexus>(await client.GetNexusAsync("n", "Test", "key"));
        ColonizationNexusSystem system = Assert.Single(nexus.Systems);
        Assert.Empty(system.Builds);
        Assert.Empty(system.FleetCarrierIds);
        Assert.Empty(system.BuildTypes);
        Assert.Null(system.Needs);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"id\":\"wrong\",\"name\":\"Other\"}")]
    [InlineData("{\"id\":\"n\",\"name\":\" \"}")]
    [InlineData("{\"id\":\"n\",\"name\":\"Nexus\",\"systems\":[{\"id64\":0,\"name\":\"Invalid\"}]}")]
    [InlineData("{\"id\":\"n\",\"name\":\"Nexus\",\"systems\":[{\"id64\":1,\"name\":\" \"}]}")]
    public async Task NexusRejectsMalformedOrMismatchedDetails(string body)
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json(body)));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetNexusAsync("n", "Test", "key"));
    }

    [Fact]
    public async Task NexusHandlesEmptyIndexMissingDetailsAndAuthenticationFailures()
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json("[]")));
        Assert.Empty(await client.GetCommanderNexusesAsync("Test", "key"));
        RavenColonialClient missing = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Assert.Null(await missing.GetNexusAsync("n", "Test", "key"));
        RavenColonialClient denied = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        await Assert.ThrowsAsync<RavenColonialServiceException>(() => denied.GetCommanderNexusesAsync("Test", "key"));
        await Assert.ThrowsAsync<RavenColonialServiceException>(() => denied.GetNexusAsync("n", "Test", "key"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetNexusAsync(" ", "Test", "key"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetCommanderNexusesAsync("", "key"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetCommanderNexusesAsync("Test", ""));
        RavenColonialClient malformed = Create(new StubHandler(_ => Json("{}")));
        await Assert.ThrowsAsync<InvalidDataException>(() => malformed.GetCommanderNexusesAsync("Test", "key"));
    }

    [Fact]
    public async Task CreatesNexusWithOnlyItsNameAndAuthenticatedCommander()
    {
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                Assert.Equal(HttpMethod.Put, request.Method);
                Assert.Equal("/root/api/Chain/create", request.RequestUri!.AbsolutePath);
                Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.True(request.Headers.Contains("rcc-cmdr0"));
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal("New route", body.RootElement.GetProperty("name").GetString());
                Assert.Single(body.RootElement.EnumerateObject());
                return Json("""{"id":"new","name":"New route","owner":"Test","cmdrs":["Test"]}""");
            })
        );
        ColonizationNexus created = await client.CreateNexusAsync(
            " New route ",
            "Test",
            "test-key",
            CancellationToken.None
        );
        Assert.Equal("new", created.Id);
        Assert.Equal("Test", created.Owner);
        Assert.Empty(created.Systems);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.CreateNexusAsync(" ", "Test", "key", CancellationToken.None)
        );
    }

    [Fact]
    public async Task ConfiguresListsInOrderPreservingOwnerAndSendingCorrectJsonTypes()
    {
        var requests = new List<(string Path, string Body)>();
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("key", Assert.Single(request.Headers.GetValues("rcc-key")));
                if (request.RequestUri!.AbsolutePath.Contains("/FC/", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict);
                }
                requests.Add((request.RequestUri.AbsolutePath, await request.Content!.ReadAsStringAsync()));
                return Json("""{"id":"test route","name":"New route","cmdrs":null,"fcs":null,"systems":null}""");
            })
        );
        var draft = new ColonizationNexusDraft(
            "New route",
            "Some notes",
            true,
            [" Beta ", "Alpha", "beta", " "],
            [" Other ", "Test", "other"],
            [42, 43, 42, 0, -1]
        );
        ColonizationNexus saved = await client.ConfigureNexusAsync(
            " test route ",
            draft,
            "Test",
            "key",
            CancellationToken.None
        );
        Assert.Equal(
            ["setPrivate", "setNotes", "setSystems", "setFCs", "setCmdrs"],
            requests.Select(request => request.Path.Split('/')[^1])
        );
        Assert.All(requests, request => Assert.StartsWith("/root/api/Chain/test%20route/", request.Path));
        Assert.Equal("true", requests[0].Body);
        Assert.Equal("\"Some notes\"", requests[1].Body);
        Assert.Equal(
            ["Beta", "Alpha"],
            Assert.IsType<string[]>(JsonSerializer.Deserialize<string[]>(requests[2].Body))
        );
        Assert.Equal(
            ["Test", "Other"],
            Assert.IsType<string[]>(JsonSerializer.Deserialize<string[]>(requests[4].Body))
        );
        Assert.Equal([42L, 43L], Assert.IsType<long[]>(JsonSerializer.Deserialize<long[]>(requests[3].Body)));
        Assert.Empty(saved.Commanders);
        Assert.Empty(saved.FleetCarriers);
        Assert.Empty(saved.Systems);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ConfigureNexusAsync(" ", draft, "Test", "key", CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            client.ConfigureNexusAsync("id", null!, "Test", "key", CancellationToken.None)
        );
    }

    [Fact]
    public async Task StopsConfigurationAtFailureWithoutRepeatingCreate()
    {
        int requests = 0;
        RavenColonialClient client = Create(
            new StubHandler(_ =>
            {
                requests++;
                return requests == 2
                    ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                    : Json("""{"id":"n","name":"Nexus"}""");
            })
        );
        await Assert.ThrowsAsync<RavenColonialServiceException>(() =>
            client.ConfigureNexusAsync(
                "n",
                new("Nexus", "", false, ["Sol"], [], []),
                "Test",
                "key",
                CancellationToken.None
            )
        );
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"id\":\" \",\"name\":\"Nexus\"}")]
    [InlineData("{\"id\":\"id\",\"name\":\" \"}")]
    public async Task RejectsUnusableCreationAcknowledgements(string json)
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json(json)));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.CreateNexusAsync("Nexus", "Test", "key", CancellationToken.None)
        );
    }

    [Fact]
    public async Task RejectsConfigurationAcknowledgementForAnotherNexusAndAuthenticationFailure()
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json("""{"id":"other","name":"Other"}""")));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.ConfigureNexusAsync(
                "n",
                new("Nexus", "", true, ["Sol"], [], []),
                "Test",
                "key",
                CancellationToken.None
            )
        );
        RavenColonialClient denied = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        await Assert.ThrowsAsync<RavenColonialServiceException>(() =>
            denied.CreateNexusAsync("Nexus", "Test", "key", CancellationToken.None)
        );
    }

    [Fact]
    public async Task FindsNamedCarriersWithMarketIdsAndSkipsInvalidOrDuplicateMatches()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/root/api/FC/query/Test%20Carrier", request.RequestUri!.AbsolutePath);
                Assert.Equal("key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.True(request.Headers.Contains("rcc-cmdr0"));
                return Json(
                    """[null,{"market_id":"42","name":"ABC-123","carrier_name":"Test Carrier"},{"market_id":42,"name":"Duplicate"},{"market_id":43,"name":"XYZ-456"},{"market_id":0,"name":"Invalid"},{"market_id":44,"name":" "}]"""
                );
            })
        );
        IReadOnlyList<ColonizationNexusCarrierMatch> matches = await client.FindNexusCarriersAsync(
            " Test Carrier ",
            "Fenris",
            "key",
            CancellationToken.None
        );
        Assert.Equal(2, matches.Count);
        Assert.Equal("Test Carrier (ABC-123)", matches[0].Label);
        Assert.Equal(42, matches[0].MarketId);
        Assert.Equal("XYZ-456", matches[1].Label);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.FindNexusCarriersAsync(" ", "Fenris", "key", CancellationToken.None)
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task EnsuresSearchedCarriersAreRegisteredBeforeLinkingThem(HttpStatusCode registrationStatus)
    {
        var paths = new List<string>();
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                paths.Add(path);
                return path.EndsWith("/spansh", StringComparison.Ordinal)
                    ? new HttpResponseMessage(registrationStatus)
                    : Json("""{"id":"n","name":"Nexus"}""");
            })
        );
        var draft = new ColonizationNexusDraft("Nexus", "", true, ["Sol"], [], [42]);
        if (registrationStatus == HttpStatusCode.BadRequest)
        {
            await Assert.ThrowsAsync<RavenColonialServiceException>(() =>
                client.ConfigureNexusAsync("n", draft, "Fenris", "key", CancellationToken.None)
            );
            Assert.DoesNotContain(paths, path => path.EndsWith("/setFCs", StringComparison.Ordinal));
        }
        else
        {
            await client.ConfigureNexusAsync("n", draft, "Fenris", "key", CancellationToken.None);
            Assert.EndsWith("/setFCs", paths[^2]);
            Assert.EndsWith("/setCmdrs", paths[^1]);
        }
        Assert.Contains("/root/api/FC/42/spansh", paths);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PrivacyToggleSendsOnlyTheRequestedBooleanAndPreservesOtherFields(bool isPrivate)
    {
        int requests = 0;
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                requests++;
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/root/api/Chain/my%20id/setPrivate", request.RequestUri!.AbsolutePath);
                Assert.Equal("key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.Equal(isPrivate ? "true" : "false", await request.Content!.ReadAsStringAsync());
                return Json("""{"id":"my id","name":"Nexus","notes":"Keep me"}""");
            })
        );
        ColonizationNexus saved = await client.SetNexusPrivacyAsync(
            " my id ",
            isPrivate,
            "Fenris",
            "key",
            CancellationToken.None
        );
        Assert.Equal("Keep me", saved.Notes);
        Assert.Equal(1, requests);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.SetNexusPrivacyAsync(" ", isPrivate, "Fenris", "key", CancellationToken.None)
        );
    }

    [Fact]
    public async Task SavesMembershipLastAndPreservesOwnerWithoutReaddingRemovedCaller()
    {
        var operations = new List<string>();
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                string operation = request.RequestUri!.AbsolutePath.Split('/')[^1];
                operations.Add(operation);
                if (operation == "setCmdrs")
                {
                    Assert.Equal("[\"Owner\",\"Guest\"]", await request.Content!.ReadAsStringAsync());
                }
                return Json("""{"id":"n","name":"Nexus"}""");
            })
        );
        var draft = new ColonizationNexusDraft("Nexus", "", true, ["Sol"], ["Guest"], []) { Owner = "Owner" };
        await client.ConfigureNexusAsync("n", draft, "Removed caller", "key", CancellationToken.None);
        Assert.Equal(["setPrivate", "setNotes", "setSystems", "setFCs", "setCmdrs"], operations);
    }

    [Fact]
    public async Task RenamesExistingNexusWithRawJsonStringAndValidatesAcknowledgement()
    {
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/root/api/Chain/my%20id/setName", request.RequestUri!.AbsolutePath);
                Assert.Equal("key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.Equal("\"Renamed\"", await request.Content!.ReadAsStringAsync());
                return Json("""{"id":"my id","name":"Renamed"}""");
            })
        );
        Assert.Equal(
            "Renamed",
            (await client.RenameNexusAsync(" my id ", " Renamed ", "Fenris", "key", CancellationToken.None)).Name
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.RenameNexusAsync(" ", "Name", "Fenris", "key", CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.RenameNexusAsync("id", " ", "Fenris", "key", CancellationToken.None)
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DeletesWithAuthenticationNoBodyAndAcceptsRavensSuccessStatuses(HttpStatusCode status)
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Delete, request.Method);
                Assert.Equal("/root/api/Chain/delete/my%20id", request.RequestUri!.AbsolutePath);
                Assert.Null(request.Content);
                Assert.Equal("key", Assert.Single(request.Headers.GetValues("rcc-key")));
                return new HttpResponseMessage(status);
            })
        );
        if (status is HttpStatusCode.OK or HttpStatusCode.NoContent)
        {
            await client.DeleteNexusAsync(" my id ", "Fenris", "key", CancellationToken.None);
        }
        else
        {
            await Assert.ThrowsAsync<RavenColonialServiceException>(() =>
                client.DeleteNexusAsync("my id", "Fenris", "key", CancellationToken.None)
            );
        }
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.DeleteNexusAsync(" ", "Fenris", "key", CancellationToken.None)
        );
    }

    [Fact]
    public async Task SystemListUpdateUsesAuthenticatedOrderedNamesAndNeverPostsAnEmptyList()
    {
        int requests = 0;
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                requests++;
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/root/api/Chain/my%20id/setSystems", request.RequestUri!.AbsolutePath);
                Assert.Equal("key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.Equal("[\"Beta\",\"Alpha\"]", await request.Content!.ReadAsStringAsync());
                return Json("""{"id":"my id","name":"Nexus","notes":"Preserved"}""");
            })
        );
        ColonizationNexus result = await client.SetNexusSystemsAsync(
            " my id ",
            [" Beta ", "Alpha", "beta", " "],
            "Test",
            "key",
            CancellationToken.None
        );
        Assert.Equal("Preserved", result.Notes);
        Assert.Equal(1, requests);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.SetNexusSystemsAsync("id", [], "Test", "key", CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.SetNexusSystemsAsync("id", [" "], "Test", "key", CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.SetNexusSystemsAsync(" ", ["Sol"], "Test", "key", CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            client.SetNexusSystemsAsync("id", null!, "Test", "key", CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ConfigureNexusAsync("id", new("Nexus", "", false, [], [], []), "Test", "key", CancellationToken.None)
        );
        Assert.Equal(1, requests);
    }
}
