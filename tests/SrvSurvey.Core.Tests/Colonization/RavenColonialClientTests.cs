using System.Net;
using System.Text;
using System.Text.Json;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Core.Tests.Colonization;

[Trait("Category", "JournalUploadScenario")]
public sealed partial class RavenColonialClientTests
{
    [Fact]
    public async Task ReadsDemolishedSitesWithoutRejectingTheSystem()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ =>
                Json(
                    """[{"id":"old","name":"Old Port","status":"demolish"},{"id":"new","name":"New Port","status":"plan"}]"""
                )
            )
        );
        IReadOnlyList<ColonizationSystemSite> sites = await client.GetSystemSitesAsync("Test System");
        Assert.Equal(2, sites.Count);
        Assert.Equal(ColonizationSystemSiteStatus.Demolish, sites[0].Status);
        Assert.Equal(ColonizationSystemSiteStatus.Plan, sites[1].Status);
    }

    [Fact]
    public async Task LoadsCommanderWorkspaceFromFourLegacyEndpoints()
    {
        var requested = new List<string>();
        var handler = new StubHandler(request =>
        {
            lock (requested)
            {
                requested.Add(request.RequestUri!.AbsolutePath);
            }

            return request.RequestUri.AbsolutePath switch
            {
                "/root/api/cmdr/Test%20Cmdr/active" => Json("[{\"buildId\":\"build-1\",\"buildName\":\"Port\"}]"),
                "/root/api/cmdr/Test%20Cmdr/hiddenIDs" => Json("[\"build-2\"]"),
                "/root/api/cmdr/Test%20Cmdr/primary" => Json("\"build-1\""),
                "/root/api/cmdr/Test%20Cmdr/fc/all" => Json(
                    "[{\"marketId\":42,\"name\":\"ABC-123\",\"displayName\":\"Supply\",\"cargo\":{\"steel\":75}}]"
                ),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });
        RavenColonialClient client = Create(handler);

        ColonizationCommanderProjects result = await client.GetCommanderProjectsAsync("Test Cmdr");

        Assert.Single(result.Projects);
        Assert.Equal("build-1", result.Projects[0].BuildId);
        Assert.Equal(["build-2"], result.HiddenProjectIds);
        Assert.Equal("build-1", result.PrimaryProjectId);
        ColonizationFleetCarrier carrier = Assert.Single(result.FleetCarriers);
        Assert.Equal(42, carrier.MarketId);
        Assert.Equal(75, carrier.Cargo["steel"]);
        Assert.Equal(4, requested.Count);
    }

    [Fact]
    public async Task ResolvesCommanderForRavenApiKey()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/root/api/cmdr/", request.RequestUri!.AbsolutePath);
                Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
                return Json("{\"displayName\":\"Test Cmdr\"}");
            })
        );

        string? commander = await client.GetCommanderByApiKeyAsync("secret-key");

        Assert.Equal("Test Cmdr", commander);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task TreatsRejectedRavenApiKeyAsInvalid(HttpStatusCode statusCode)
    {
        RavenColonialClient client = Create(new StubHandler(_ => new HttpResponseMessage(statusCode)));

        Assert.Null(await client.GetCommanderByApiKeyAsync("invalid-key"));
    }

    [Fact]
    public async Task SavesDistinctHiddenIdsWithExpectedJsonShape()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/root/api/cmdr/Test%20Cmdr/hiddenIDs", request.RequestUri!.AbsolutePath);
            body = await request.Content!.ReadAsStringAsync();
            return Json("[\"build-1\"]");
        });
        RavenColonialClient client = Create(handler);

        IReadOnlyList<string> result = await client.SaveHiddenProjectIdsAsync("Test Cmdr", ["build-1", "BUILD-1", ""]);

        Assert.Equal(["build-1"], result);
        Assert.Equal("[\"build-1\"]", body);
    }

    [Fact]
    public async Task CreatesProjectWithLegacyDepotPropertyNames()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/root/api/project/", request.RequestUri!.AbsolutePath);
            body = await request.Content!.ReadAsStringAsync();
            return Json("{\"buildId\":\"created\",\"buildType\":\"no_truss\",\"buildName\":\"Port\"}");
        });
        RavenColonialClient client = Create(handler);
        var depot = new ColonizationConstructionDepotSnapshot(
            DateTimeOffset.UtcNow,
            42,
            0.25,
            IsComplete: false,
            IsFailed: false,
            [new ColonizationResourceRequirement("steel", "Steel", 100, 25, 5_057)]
        );

        ColonizationProject? result = await client.CreateProjectAsync(
            new ColonizationProjectCreate
            {
                BuildType = "no_truss",
                BuildName = "Port",
                MarketId = 42,
                SystemAddress = 99,
                SystemName = "Test",
                MaximumRequired = 100,
                Commodities = new Dictionary<string, int> { ["steel"] = 75 },
                ConstructionDepot = ColonizationConstructionDepotPayload.FromSnapshot(depot),
            }
        );

        Assert.Equal("created", result?.BuildId);
        using var document = JsonDocument.Parse(body!);
        JsonElement root = document.RootElement;
        Assert.Equal("no_truss", root.GetProperty("buildType").GetString());
        JsonElement depotJson = root.GetProperty("colonisationConstructionDepot");
        Assert.Equal(42, depotJson.GetProperty("MarketID").GetInt64());
        Assert.Equal("ColonisationConstructionDepot", depotJson.GetProperty("event").GetString());
        Assert.Equal(depot.Timestamp, depotJson.GetProperty("timestamp").GetDateTimeOffset());
        JsonElement resource = depotJson.GetProperty("ResourcesRequired")[0];
        Assert.Equal("$steel_name;", resource.GetProperty("Name").GetString());
        Assert.Equal(25, resource.GetProperty("ProvidedAmount").GetInt32());
    }

    [Fact]
    public void DepotPayloadSerializesJournalTimestampAndEvent()
    {
        var timestamp = DateTimeOffset.Parse(
            "2026-07-25T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        var depot = new ColonizationConstructionDepotSnapshot(
            timestamp,
            456,
            0.25,
            IsComplete: false,
            IsFailed: false,
            [new ColonizationResourceRequirement("steel", "Steel", 100, 25, 5_000)]
        );

        var payload = ColonizationConstructionDepotPayload.FromSnapshot(depot);
        string json = JsonSerializer.Serialize(payload);
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        Assert.Equal("ColonisationConstructionDepot", root.GetProperty("event").GetString());
        Assert.Equal(timestamp, root.GetProperty("timestamp").GetDateTimeOffset());
        Assert.Equal(456, root.GetProperty("MarketID").GetInt64());
    }

    [Fact]
    public async Task CreatingProjectRestoresOriginalPrimaryWithOrderOnlyUpdate()
    {
        int requestNumber = 0;
        string? orderBody = null;
        var handler = new StubHandler(async request =>
        {
            requestNumber++;
            switch (requestNumber)
            {
                case 1:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal("/root/api/v2/system/99/sites", request.RequestUri!.AbsolutePath);
                    return Json("""[{"id":"primary","name":"Nexus Port"},{"id":"secondary","name":"Outpost"}]""");
                case 2:
                    Assert.Equal(HttpMethod.Put, request.Method);
                    Assert.Equal("/root/api/project/", request.RequestUri!.AbsolutePath);
                    return Json(
                        """{"buildId":"created","buildType":"no_truss","buildName":"New Port","marketId":42,"systemAddress":99,"systemName":"Test"}"""
                    );
                case 3:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return Json(
                        """[{"id":"created-site","buildId":"created","marketId":42,"name":"New Port"},{"id":"primary","name":"Nexus Port"},{"id":"secondary","name":"Outpost"},{"id":"concurrent","name":"Concurrent Site"}]"""
                    );
                case 4:
                    Assert.Equal(HttpMethod.Put, request.Method);
                    Assert.Equal("/root/api/v2/system/99/sites", request.RequestUri!.AbsolutePath);
                    Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
                    orderBody = await request.Content!.ReadAsStringAsync();
                    return Json("""{"id64":99,"name":"Test","sites":[],"bodies":[]}""");
                case 5:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return Json(
                        """[{"id":"primary","name":"Nexus Port"},{"id":"created-site","buildId":"created","marketId":42,"name":"New Port"},{"id":"secondary","name":"Outpost"},{"id":"concurrent","name":"Concurrent Site"}]"""
                    );
                default:
                    throw new InvalidOperationException(
                        $"Unexpected request {requestNumber}: {request.Method} {request.RequestUri}"
                    );
            }
        });
        var publisher = new ColonizationProjectPublisher(Create(handler));

        ColonizationProjectPublishResult result = await publisher.CreateAsync(CreateProjectRequest(), "secret-key");

        Assert.Equal("created", result.Project?.BuildId);
        Assert.Equal(ColonizationPrimarySiteOrderStatus.Restored, result.PrimarySiteOrderStatus);
        Assert.Null(result.Warning);
        Assert.Equal(5, requestNumber);
        using var document = JsonDocument.Parse(orderBody!);
        JsonElement root = document.RootElement;
        Assert.Empty(root.GetProperty("update").EnumerateArray());
        Assert.Empty(root.GetProperty("delete").EnumerateArray());
        Assert.Equal(
            ["primary", "created-site", "secondary", "concurrent"],
            root.GetProperty("orderIDs").EnumerateArray().Select(value => value.GetString())
        );
    }

    [Fact]
    public async Task ExistingPrimaryWithoutApiKeyStopsBeforeProjectCreation()
    {
        int requestCount = 0;
        var publisher = new ColonizationProjectPublisher(
            Create(
                new StubHandler(request =>
                {
                    requestCount++;
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return Json("""[{"id":"primary","name":"Nexus Port"}]""");
                })
            )
        );

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            publisher.CreateAsync(CreateProjectRequest(), apiKey: null)
        );

        Assert.Contains("API key", exception.Message);
        Assert.Equal(1, requestCount);
    }

    [Fact]
    public async Task ReadsPlannedSitesAndArchitect()
    {
        var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/sites", StringComparison.Ordinal)
                ? Json(
                    "[{\"id\":\"site-1\",\"name\":\"Port\",\"bodyNum\":3,\"buildType\":\"no_truss\",\"status\":\"plan\"}]"
                )
                : Json("\"Architect\"")
        );
        RavenColonialClient client = Create(handler);

        IReadOnlyList<ColonizationSystemSite> sites = await client.GetSystemSitesAsync("Test System");
        string? architect = await client.GetSystemArchitectAsync("Test System");

        ColonizationSystemSite site = Assert.Single(sites);
        Assert.Equal(ColonizationSystemSiteStatus.Plan, site.Status);
        Assert.Equal("Architect", architect);
    }

    [Fact]
    public async Task PatchesOneEscapedSystemSiteFieldWithApiKey()
    {
        string? body = null;
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                Assert.Equal(HttpMethod.Patch, request.Method);
                Assert.Equal("/root/api/v2/system/123456789/sites/%264310842115", request.RequestUri!.AbsolutePath);
                Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
                body = await request.Content!.ReadAsStringAsync();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            })
        );

        await client.PatchSystemSiteAsync(
            "123456789",
            "&4310842115",
            new ColonizationSystemSitePatch { MarketId = 4_310_842_115 },
            "secret-key"
        );

        Assert.Equal("{\"marketId\":4310842115}", body);
    }

    [Fact]
    public async Task RejectsEmptySystemSitePatchBeforeSending()
    {
        bool sent = false;
        RavenColonialClient client = Create(
            new StubHandler(_ =>
            {
                sent = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            })
        );

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.PatchSystemSiteAsync("123456789", "site-1", new ColonizationSystemSitePatch(), "secret-key")
        );
        Assert.False(sent);
    }

    [Fact]
    public async Task LoadsAndImportsFullSystemRecords()
    {
        var requests = new List<(HttpMethod Method, string Path)>();
        var handler = new StubHandler(request =>
        {
            requests.Add((request.Method, request.RequestUri!.AbsolutePath));
            return Json(
                """
                {
                  "v":2,
                  "id64":123,
                  "name":"Test System",
                  "architect":"Architect",
                  "open":true,
                  "rev":4,
                  "sites":[],
                  "bodies":[{"name":"Test System A 1","num":1,"distLS":42,"parents":[0],"type":"hmc","features":["landable"],"future":true}],
                  "futureSystem":"retain"
                }
                """
            );
        });
        RavenColonialClient client = Create(handler);

        ColonizationSystemRecord loaded = await client.GetSystemAsync("123");
        ColonizationSystemRecord imported = await client.ImportSystemBodiesAsync("123");

        Assert.Equal(123, loaded.SystemAddress);
        Assert.Equal("Architect", loaded.Architect);
        Assert.True(loaded.IsOpen);
        ColonizationSystemBody body = Assert.Single(imported.Bodies!);
        Assert.Equal(1, body.Number);
        Assert.Contains("landable", body.Features);
        Assert.True(body.ExtensionData["future"].GetBoolean());
        Assert.True(loaded.ExtensionData.ContainsKey("futureSystem"));
        Assert.Equal(
            [(HttpMethod.Get, "/root/api/v2/system/123"), (HttpMethod.Post, "/root/api/v2/system/123/import/bodies")],
            requests
        );
    }

    [Fact]
    public async Task UpdatesSystemSitesWithApiKeyAndLegacyPayloadShape()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/root/api/v2/system/Test%20System/sites", request.RequestUri!.AbsolutePath);
            Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
            body = await request.Content!.ReadAsStringAsync();
            return Json("""{"id64":123,"name":"Test System","sites":[],"bodies":[]}""");
        });
        RavenColonialClient client = Create(handler);

        ColonizationSystemRecord result = await client.UpdateSystemSitesAsync(
            "Test System",
            new ColonizationSystemSiteUpdate
            {
                UpdatedSites =
                [
                    new ColonizationSystemSite
                    {
                        Id = "site-1",
                        Name = "Port",
                        BodyNumber = 2,
                        BuildType = "no_truss",
                        Status = ColonizationSystemSiteStatus.Complete,
                    },
                ],
                DeletedSiteIds = ["site-2"],
            },
            "secret-key"
        );

        Assert.Equal(123, result.SystemAddress);
        using var document = JsonDocument.Parse(body!);
        JsonElement root = document.RootElement;
        Assert.Equal("site-1", root.GetProperty("update")[0].GetProperty("id").GetString());
        Assert.Equal("complete", root.GetProperty("update")[0].GetProperty("status").GetString());
        Assert.False(root.GetProperty("update")[0].TryGetProperty("bodyName", out _));
        Assert.Equal("site-2", root.GetProperty("delete")[0].GetString());
        Assert.False(root.TryGetProperty("architect", out _));
        Assert.False(root.TryGetProperty("open", out _));
    }

    [Fact]
    public async Task UpdatesSystemArchitectWithExactLegacyPayloadShape()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/root/api/v2/system/Test%20System/sites", request.RequestUri!.AbsolutePath);
            Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
            body = await request.Content!.ReadAsStringAsync();
            return Json("""{"id64":123,"name":"Test System","architect":"Test Cmdr","sites":[],"bodies":[]}""");
        });
        RavenColonialClient client = Create(handler);

        ColonizationSystemRecord result = await client.UpdateSystemSitesAsync(
            "Test System",
            new ColonizationSystemSiteUpdate { Architect = "Test Cmdr" },
            "secret-key"
        );

        Assert.Equal("Test Cmdr", result.Architect);
        using var document = JsonDocument.Parse(body!);
        JsonElement root = document.RootElement;
        Assert.Equal("Test Cmdr", root.GetProperty("architect").GetString());
        Assert.Empty(root.GetProperty("update").EnumerateArray());
        Assert.Empty(root.GetProperty("delete").EnumerateArray());
        Assert.False(root.TryGetProperty("open", out _));
        Assert.False(root.TryGetProperty("reserveLevel", out _));
    }

    [Fact]
    public async Task ReportsStatusAndBoundedServiceDetail()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent(new string('x', 10_000)),
        });
        RavenColonialClient client = Create(handler);

        RavenColonialServiceException exception = await Assert.ThrowsAsync<RavenColonialServiceException>(() =>
            client.GetProjectAsync("build-1")
        );

        Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode);
        Assert.Equal("load a colonisation project", exception.Operation);
        Assert.Contains("...", exception.Message);
        Assert.True(exception.Message.Length < 700);
    }

    [Fact]
    public async Task RejectsOversizedSuccessfulResponse()
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json(new string('x', 8 * 1024 * 1024 + 1))));

        InvalidDataException exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetProjectAsync("build-1")
        );

        Assert.Contains("8,388,608", exception.Message);
    }

    [Fact]
    public async Task MissingProjectReturnsNull()
    {
        RavenColonialClient client = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        Assert.Null(await client.GetProjectAsync("missing"));
    }

    [Fact]
    public async Task LoadsProjectByLegacyConstructionSiteEndpoint()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/root/api/system/123/456", request.RequestUri!.AbsolutePath);
                return Json("{\"buildId\":\"build-1\",\"buildName\":\"Port\",\"marketId\":456}");
            })
        );

        ColonizationProject? project = await client.GetProjectAsync(123, 456);

        Assert.Equal("build-1", project?.BuildId);
    }

    [Fact]
    public async Task RestoresLegacyProjectMutationContracts()
    {
        var requests = new List<(HttpMethod Method, string Path, string? Body)>();
        var handler = new StubHandler(async request =>
        {
            requests.Add(
                (
                    request.Method,
                    request.RequestUri!.AbsolutePath,
                    request.Content is null ? null : await request.Content.ReadAsStringAsync()
                )
            );
            return request.RequestUri.AbsolutePath.EndsWith("/build-1", StringComparison.Ordinal)
                ? Json("{\"buildId\":\"build-1\",\"buildName\":\"Port\",\"sumNeed\":75}")
                : new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        RavenColonialClient client = Create(handler);
        var depot = new ColonizationConstructionDepotSnapshot(
            DateTimeOffset.Parse("2026-07-25T12:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            456,
            0.25,
            IsComplete: false,
            IsFailed: false,
            [new ColonizationResourceRequirement("steel", "Steel", 100, 25, 5_000)]
        );

        ColonizationProject updated = await client.UpdateProjectAsync(
            new ColonizationProjectUpdate
            {
                BuildId = "build-1",
                MaximumRequired = 100,
                Commodities = new Dictionary<string, int> { ["steel"] = 75 },
                ConstructionDepot = ColonizationConstructionDepotPayload.FromSnapshot(depot),
            }
        );
        await client.ContributeToProjectAsync("build-1", "Test Cmdr", new Dictionary<string, int> { ["steel"] = 25 });
        await client.MarkProjectCompleteAsync("build-1");
        await client.SetPrimaryProjectAsync("Test Cmdr", "build-1");
        await client.SetPrimaryProjectAsync("Test Cmdr", null);

        Assert.Equal(75, updated.RemainingRequired);
        Assert.Equal(
            [
                (HttpMethod.Patch, "/root/api/project/build-1"),
                (HttpMethod.Post, "/root/api/project/build-1/contribute/Test%20Cmdr"),
                (HttpMethod.Post, "/root/api/project/build-1/complete"),
                (HttpMethod.Put, "/root/api/cmdr/Test%20Cmdr/primary/build-1"),
                (HttpMethod.Delete, "/root/api/cmdr/Test%20Cmdr/primary/"),
            ],
            requests.Select(request => (request.Method, request.Path))
        );
        using var updateJson = JsonDocument.Parse(requests[0].Body!);
        JsonElement updateRoot = updateJson.RootElement;
        Assert.Equal("build-1", updateRoot.GetProperty("buildId").GetString());
        Assert.Equal(75, updateRoot.GetProperty("commodities").GetProperty("steel").GetInt32());
        Assert.False(updateRoot.TryGetProperty("buildType", out _));
        JsonElement depotJson = updateRoot.GetProperty("colonisationConstructionDepot");
        Assert.Equal("ColonisationConstructionDepot", depotJson.GetProperty("event").GetString());
        Assert.Equal(depot.Timestamp, depotJson.GetProperty("timestamp").GetDateTimeOffset());
        using var contributionJson = JsonDocument.Parse(requests[1].Body!);
        Assert.Equal(25, contributionJson.RootElement.GetProperty("steel").GetInt32());
    }

    /// <summary>Raven can require the commander's name and key for changes, and its website always sends both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangesCarryTheCommanderNameAndKeyWhenAKeyIsSaved(bool hasKey)
    {
        var signatures = new List<string>();
        using var http = new HttpClient(
            new StubHandler(request =>
            {
                signatures.Add($"{Header(request, "rcc-key")}|{Header(request, "rcc-cmdr0")}");
                return Json(
                    request.RequestUri!.AbsolutePath switch
                    {
                        "/root/api/cmdr/Test%20Cmdr/hiddenIDs" => "[]",
                        "/root/api/v2/system/99/bodies" => """[{"num":0,"name":"Sol","type":"Star"}]""",
                        _ => """{"buildId":"build-1","id64":99,"name":"Sol"}""",
                    }
                );
            })
        );
        var client = new RavenColonialClient(
            http,
            new Uri("https://example.test/root/"),
            identity: () => hasKey ? new RavenCommanderIdentity("Têst Cmdr", "secret-key") : null
        );

        await client.UpdateProjectAsync(new ColonizationProjectUpdate { BuildId = "build-1" });
        await client.MarkProjectCompleteAsync("build-1");
        await client.LinkCommanderAsync("build-1", "Test Cmdr");
        await client.LinkProjectCarrierAsync("build-1", 42);
        await client.UnlinkProjectCarrierAsync("build-1", 42);
        await client.ContributeToProjectAsync("build-1", "Test Cmdr", new Dictionary<string, int> { ["steel"] = 1 });
        await client.CreateProjectAsync(CreateProjectRequest());
        await client.ImportSystemBodiesAsync("Sol");
        await client.UpdateSystemBodiesAsync(
            99,
            [
                new()
                {
                    Number = 0,
                    Name = "Sol",
                    Type = "Star",
                },
            ]
        );
        await client.SaveHiddenProjectIdsAsync("Test Cmdr", ["build-1"]);
        await client.SetPrimaryProjectAsync("Test Cmdr", "build-1");

        string expected = hasKey ? "secret-key|" + Convert.ToBase64String("Têst Cmdr"u8) : "|";
        Assert.Equal(Enumerable.Repeat(expected, 11), signatures);
    }

    /// <summary>Reads stay unsigned, and a request with its own key is not given another commander's name.</summary>
    [Fact]
    public async Task ReadsAndRequestsWithTheirOwnKeyAreUnchanged()
    {
        var signatures = new List<string>();
        using var http = new HttpClient(
            new StubHandler(request =>
            {
                signatures.Add($"{Header(request, "rcc-key")}|{Header(request, "rcc-cmdr0")}");
                return request.RequestUri!.AbsolutePath == "/root/api/cmdr/"
                    ? Json("""{"displayName":"Other Cmdr"}""")
                    : Json("{}");
            })
        );
        var client = new RavenColonialClient(
            http,
            new Uri("https://example.test/root/"),
            identity: () => new RavenCommanderIdentity("Test Cmdr", "saved-key")
        );

        await client.GetFleetCarrierAsync(42);
        await client.GetCommanderByApiKeyAsync("candidate-key");
        await client.AdjustFleetCarrierCargoAsync(42, new Dictionary<string, int> { ["steel"] = 1 }, "cargo-key");

        Assert.Equal(["|", "candidate-key|", "cargo-key|"], signatures);
    }

    private static string Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? Assert.Single(values) : string.Empty;

    [Fact]
    public async Task UpdateProjectClampsNegativeCommodityNeedBeforePatch()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            body = await request.Content!.ReadAsStringAsync();
            return Json("{\"buildId\":\"build-1\",\"sumNeed\":0,\"commodities\":{\"steel\":0,\"titanium\":0}}");
        });
        RavenColonialClient client = Create(handler);

        await client.UpdateProjectAsync(
            new ColonizationProjectUpdate
            {
                BuildId = "build-1",
                Commodities = new Dictionary<string, int> { ["steel"] = -1, ["$Titanium_name;"] = -4 },
            }
        );

        using var document = JsonDocument.Parse(body!);
        JsonElement commodities = document.RootElement.GetProperty("commodities");
        Assert.Equal(0, commodities.GetProperty("steel").GetInt32());
        Assert.Equal(0, commodities.GetProperty("titanium").GetInt32());
    }

    [Fact]
    public async Task ContributeToProjectMergesCommodityKeysThatNormalizeTogether()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        RavenColonialClient client = Create(handler);

        await client.ContributeToProjectAsync(
            "build-1",
            "Test Cmdr",
            new Dictionary<string, int> { ["$Steel_name;"] = 10, ["steel"] = 5 }
        );

        using var document = JsonDocument.Parse(body!);
        Assert.Equal(15, document.RootElement.GetProperty("steel").GetInt32());
        Assert.False(document.RootElement.TryGetProperty("$Steel_name;", out _));
    }

    [Fact]
    public async Task ContributeToProjectRejectsEmptyNormalizedKeysWithoutPartialSubmit()
    {
        bool sent = false;
        RavenColonialClient client = Create(
            new StubHandler(_ =>
            {
                sent = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            })
        );

        ArgumentOutOfRangeException exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.ContributeToProjectAsync(
                "build-1",
                "Test Cmdr",
                new Dictionary<string, int> { ["steel"] = 5, ["$_name;"] = 3 }
            )
        );

        Assert.Equal("contributions", exception.ParamName);
        Assert.False(sent);
    }

    [Fact]
    public async Task ContributeToProjectRejectsEmptyContributionMap()
    {
        bool sent = false;
        RavenColonialClient client = Create(
            new StubHandler(_ =>
            {
                sent = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            })
        );

        ArgumentOutOfRangeException exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.ContributeToProjectAsync("build-1", "Test Cmdr", new Dictionary<string, int>())
        );

        Assert.Equal("contributions", exception.ParamName);
        Assert.False(sent);
    }

    [Fact]
    public async Task LinksAndUnlinksCommanderWithLegacyEndpoints()
    {
        var requests = new List<(HttpMethod Method, string Path)>();
        var handler = new StubHandler(request =>
        {
            requests.Add((request.Method, request.RequestUri!.AbsolutePath));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        RavenColonialClient client = Create(handler);

        await client.LinkCommanderAsync("build-1", "Test Cmdr");
        await client.UnlinkCommanderAsync("build-1", "Test Cmdr");

        Assert.Equal(
            [
                (HttpMethod.Put, "/root/api/project/build-1/link/Test%20Cmdr"),
                (HttpMethod.Delete, "/root/api/project/build-1/link/Test%20Cmdr"),
            ],
            requests
        );
    }

    [Fact]
    public async Task LoadsFleetCarrierByLegacyMarketEndpoint()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/root/api/fc/3700123456", request.RequestUri!.AbsolutePath);
                return Json("{\"marketId\":3700123456,\"name\":\"ABC-123\",\"cargo\":{\"steel\":75}}");
            })
        );

        ColonizationFleetCarrier? carrier = await client.GetFleetCarrierAsync(3700123456);

        Assert.Equal("ABC-123", carrier?.Name);
        Assert.Equal(75, carrier?.Cargo["steel"]);
    }

    [Fact]
    public async Task PublishesFleetCarrierWithoutReplacingExistingCargo()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/root/api/fc/3700123456", request.RequestUri!.AbsolutePath);
            Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
            body = await request.Content!.ReadAsStringAsync();
            return Json(
                "{\"marketId\":3700123456,\"name\":\"ABC-123\","
                    + "\"displayName\":\"Supply carrier\","
                    + "\"cargo\":{\"steel\":75}}"
            );
        });
        RavenColonialClient client = Create(handler);

        ColonizationFleetCarrier result = await client.PublishFleetCarrierAsync(
            new ColonizationFleetCarrierRegistration
            {
                MarketId = 3700123456,
                Name = "ABC-123",
                DisplayName = "Supply carrier",
            },
            "secret-key"
        );

        Assert.Equal(75, result.Cargo["steel"]);
        using var json = JsonDocument.Parse(body!);
        Assert.Equal(3700123456, json.RootElement.GetProperty("marketId").GetInt64());
        Assert.Equal("ABC-123", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("Supply carrier", json.RootElement.GetProperty("displayName").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("cargo").ValueKind);
    }

    /// <summary>
    /// Verifies absolute and relative cargo requests retain their HTTP method, payload, and account key.
    /// </summary>
    [Theory]
    [InlineData("POST", false)]
    [InlineData("PATCH", true)]
    public async Task WritesFleetCarrierCargoWithApiKey(string method, bool adjust)
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(method, request.Method.Method);
            Assert.Equal("/root/api/fc/3700123456/cargo", request.RequestUri!.AbsolutePath);
            Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
            body = await request.Content!.ReadAsStringAsync();
            return Json("{\"steel\":80}");
        });
        RavenColonialClient client = Create(handler);

        IReadOnlyDictionary<string, int> result = adjust
            ? await client.AdjustFleetCarrierCargoAsync(
                3700123456,
                new Dictionary<string, int> { ["steel"] = -5 },
                "secret-key"
            )
            : await client.ReplaceFleetCarrierCargoAsync(
                3700123456,
                new Dictionary<string, int> { ["steel"] = 75 },
                "secret-key"
            );

        Assert.Equal(80, result["steel"]);
        Assert.Equal(adjust ? -5 : 75, JsonDocument.Parse(body!).RootElement.GetProperty("steel").GetInt32());
    }

    /// <summary>
    /// Ensures cleanup payloads preserve exact alias spellings alongside their canonical replacement amount.
    /// </summary>
    [Fact]
    public async Task CarrierManifestCleanupSendsExactSourceAliasesAlongsideTheCanonicalAmount()
    {
        var carrier = new ColonizationFleetCarrier
        {
            MarketId = 42,
            Cargo = new() { ["liquid oxygen"] = 80, ["LIQUIDOXYGEN"] = 60 },
        };
        Dictionary<string, int> replacement = ColonizationCarrierInventory
            .FromRaven(carrier)
            .CreateRavenReplacement(new Dictionary<string, int> { ["liquidoxygen"] = 75 });
        RavenColonialClient client = Create(
            new StubHandler(async request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/root/api/fc/42/cargo", request.RequestUri!.AbsolutePath);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(0, body.RootElement.GetProperty("liquid oxygen").GetInt32());
                Assert.Equal(0, body.RootElement.GetProperty("LIQUIDOXYGEN").GetInt32());
                Assert.Equal(75, body.RootElement.GetProperty("liquidoxygen").GetInt32());
                return Json("""{"liquidoxygen":75}""");
            })
        );
        Assert.Equal(75, Assert.Single(await client.ReplaceFleetCarrierCargoAsync(42, replacement, "key")).Value);
    }

    /// <summary>
    /// Prevents case-distinct response keys from being rejected or collapsed before inventory normalization.
    /// </summary>
    [Fact]
    public async Task CargoResponsesPreserveExactAliasesForLaterSourceAwareWrites()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ => Json("""{"liquidoxygen":75,"LIQUIDOXYGEN":60,"steel":10}"""))
        );

        IReadOnlyDictionary<string, int> response = await client.AdjustFleetCarrierCargoAsync(
            42,
            new Dictionary<string, int> { ["steel"] = 1 },
            "key"
        );

        Assert.Equal(3, response.Count);
        Assert.Equal(75, response["liquidoxygen"]);
        Assert.Equal(60, response["LIQUIDOXYGEN"]);
        Assert.Equal(75, ColonizationCarrierInventory.NormalizeStock(response)["liquidoxygen"]);
    }

    [Fact]
    public async Task RejectsNegativeReplacementCargoBeforeSending()
    {
        bool sent = false;
        RavenColonialClient client = Create(
            new StubHandler(_ =>
            {
                sent = true;
                return Json("{}");
            })
        );

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.ReplaceFleetCarrierCargoAsync(42, new Dictionary<string, int> { ["steel"] = -1 }, "secret-key")
        );
        Assert.False(sent);
    }

    [Fact]
    public async Task RejectsInvalidFleetCarrierCargoResponse()
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json("{\"steel\":-1}")));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.AdjustFleetCarrierCargoAsync(42, new Dictionary<string, int> { ["steel"] = 1 }, "secret-key")
        );
    }

    [Fact]
    public async Task PublishesCurrentShipWithLegacyPayloadAndApiKey()
    {
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/root/api/cmdr/currentShip", request.RequestUri!.AbsolutePath);
            Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        RavenColonialClient client = Create(handler);

        await client.PublishCurrentShipAsync(
            new ColonizationCurrentShip
            {
                CommanderName = "Test Cmdr",
                Name = "Raven One",
                Type = "python",
                MaximumCargo = 192,
                Cargo = new Dictionary<string, int> { ["steel"] = 27 },
            },
            "secret-key"
        );

        using var document = JsonDocument.Parse(body!);
        JsonElement root = document.RootElement;
        Assert.Equal("Test Cmdr", root.GetProperty("cmdr").GetString());
        Assert.Equal("Raven One", root.GetProperty("name").GetString());
        Assert.Equal("python", root.GetProperty("type").GetString());
        Assert.Equal(192, root.GetProperty("maxCargo").GetInt32());
        Assert.Equal(27, root.GetProperty("cargo").GetProperty("steel").GetInt32());
    }

    private static RavenColonialClient Create(HttpMessageHandler handler)
    {
        return new RavenColonialClient(new HttpClient(handler), new Uri("https://example.test/root/"));
    }

    private static ColonizationProjectCreate CreateProjectRequest()
    {
        return new ColonizationProjectCreate
        {
            BuildType = "no_truss",
            BuildName = "New Port",
            MarketId = 42,
            SystemAddress = 99,
            SystemName = "Test",
            StarPosition = [1, 2, 3],
            MaximumRequired = 100,
            Commodities = new Dictionary<string, int> { ["steel"] = 100 },
        };
    }

    private static HttpResponseMessage Json(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> send;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> send)
            : this(request => Task.FromResult(send(request))) { }

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
        {
            this.send = send;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            return send(request);
        }
    }

    [Fact]
    public async Task ArchitectCatalogUsesPublicCommanderMapAndCanonicalArchitectIdentities()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/root/api/Cmdr/Cmdr%20A%2FB/map/architect", request.RequestUri!.AbsolutePath);
                Assert.False(request.Headers.Contains("rcc-key"));
                return Json(
                    """
                    {"systems":[
                        {"name":"Nickname","cat":[1,2,0],"infos":"{\"architect\":\"cmdr a/b\",\"name\":\"Synuefai A\",\"id64\":42}"},
                        {"name":"synuefai a","cat":[0]},
                        {"name":"Helped","cat":[4],"infos":"{ id64: 99}"},
                        {"name":"Other architect","cat":[0],"infos":"{\"architect\":\"Someone Else\"}"},
                        {"name":"Synuefai B","cat":[0],"infos":"{broken"},
                        {"name":"Synuefai C","cat":[0],"infos":"<b>display only</b>"},
                        {"name":"Synuefai D","cat":[0],"infos":"{\"id64\":-1}"},
                        {"name":"Synuefai E","cat":[0],"infos":"{\"id64\":\"bad\"}"},
                        {"name":"Not architect","cat":["0",null]},
                        {"name":"No category"},
                        {"name":"Bad category","cat":{}},
                        {"name":" ","cat":[0]},
                        null
                    ]}
                    """
                );
            })
        );
        IReadOnlyList<ColonizationArchitectSystem> systems = await client.GetArchitectSystemsAsync(" Cmdr A/B ");
        Assert.Equal(
            ["Synuefai A", "Synuefai B", "Synuefai C", "Synuefai D", "Synuefai E"],
            systems.Select(system => system.Name)
        );
        Assert.Equal(42, systems[0].SystemAddress);
        Assert.All(systems.Skip(1), system => Assert.Equal(0, system.SystemAddress));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"systems\":{}}")]
    public async Task ArchitectCatalogRejectsInvalidMapWithoutReturningAnEmptySuccess(string json)
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json(json)));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetArchitectSystemsAsync("Test Cmdr"));
    }

    [Fact]
    public async Task ArchitectCatalogSupportsEmptyResultsAndPropagatesFailures()
    {
        RavenColonialClient empty = Create(new StubHandler(_ => Json("{\"systems\":[]}")));
        Assert.Empty(await empty.GetArchitectSystemsAsync("Test Cmdr"));
        await Assert.ThrowsAsync<ArgumentException>(() => empty.GetArchitectSystemsAsync(" "));
        RavenColonialClient failed = Create(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
        );
        await Assert.ThrowsAsync<RavenColonialServiceException>(() => failed.GetArchitectSystemsAsync("Test Cmdr"));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            empty.GetArchitectSystemsAsync("Test Cmdr", cancellation.Token)
        );
    }

    /// <summary>Verifies that the preview uses exactly the public GET endpoints and sends no write credentials.</summary>
    [Fact]
    public async Task LoadsReadOnlyPreviewWithCargoAndHourlyStatistics()
    {
        var paths = new List<string>();
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.False(request.Headers.Contains("rcc-key"));
                lock (paths)
                {
                    paths.Add(request.RequestUri!.AbsolutePath);
                }
                return request.RequestUri.AbsolutePath switch
                {
                    "/root/api/project/build%20id" => Json("""{"buildId":"build id","commodities":{"steel":5}}"""),
                    "/root/api/project/build%20id/fc/" => Json("""{"1":{"steel":3}}"""),
                    "/root/api/project/build%20id/stats" => Json(
                        """{"totalCargo":20,"totalDeliveries":2,"cmdrs":{"Test":20},"stats":[{"time":"2026-10-09T01:00:00Z","cmdrs":{"Test":20}}]}"""
                    ),
                    _ => throw new InvalidOperationException("Unexpected request"),
                };
            })
        );
        ColonizationProjectPreviewData data = Assert.IsType<ColonizationProjectPreviewData>(
            await client.ReadProjectPreviewAsync(" build id ", CancellationToken.None)
        );
        Assert.Equal(3, paths.Count);
        Assert.Equal(3, data.CarrierCargo!["1"]["steel"]);
        Assert.Equal(20, data.Statistics!.TotalCargo);
        Assert.Equal(20, Assert.Single(data.Statistics.Stats).Total);
    }

    /// <summary>Stops reading optional sections when Raven confirms the build is missing.</summary>
    [Fact]
    public async Task DoesNotFetchSectionsForMissingBuild()
    {
        int requests = 0;
        RavenColonialClient client = Create(
            new StubHandler(_ =>
            {
                requests++;
                return new(HttpStatusCode.NotFound);
            })
        );
        Assert.Null(await client.ReadProjectPreviewAsync("missing", CancellationToken.None));
        Assert.Equal(1, requests);
    }

    /// <summary>Displays unavailable optional sections without losing valid project data, even for malformed responses.</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "error")]
    [InlineData(HttpStatusCode.OK, "invalid-json")]
    [InlineData(HttpStatusCode.OK, "null")]
    public async Task KeepsProjectWhenPreviewSectionsFail(HttpStatusCode status, string body)
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
                request.RequestUri!.AbsolutePath.EndsWith("/build", StringComparison.Ordinal)
                    ? Json("""{"buildId":"build"}""")
                    : new(status) { Content = new StringContent(body) }
            )
        );
        ColonizationProjectPreviewData data = Assert.IsType<ColonizationProjectPreviewData>(
            await client.ReadProjectPreviewAsync("build", CancellationToken.None)
        );
        Assert.Equal("build", data.Project.BuildId);
        Assert.Null(data.CarrierCargo);
        Assert.Null(data.Statistics);
    }

    /// <summary>Preserves cancellation rather than treating a closed window as an unavailable service.</summary>
    [Fact]
    public async Task CancelsReadOnlyPreview()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        RavenColonialClient client = Create(new StubHandler(_ => Json("{}")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.ReadProjectPreviewAsync("build", cancellation.Token)
        );
    }

    /// <summary>Enforces the request deadline while reading a response body after headers arrive.</summary>
    [Fact]
    public async Task TimesOutStalledResponseBody()
    {
        var clock = new RequestDeadlineClock();
        var body = new FailingBodyStream(stall: true);
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(body),
        });
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(100) };
        var client = new RavenColonialClient(http, new Uri("https://example.test/"), clock);
        Task request = client.GetSystemSitesAsync("42");
        Assert.Equal(TimeSpan.FromMilliseconds(100), clock.DueTime);
        Assert.True(body.LastReadToken.CanBeCanceled);
        clock.Expire();
        Assert.True(body.LastReadToken.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    /// <summary>Routes truncated response-body I/O through the recoverable HTTP failure boundary.</summary>
    [Fact]
    public async Task NormalizesResponseBodyIoFailure()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingBodyStream(stall: false)),
            })
        );
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetSystemSitesAsync("42")
        );
        Assert.IsType<IOException>(error.InnerException, exactMatch: false);
    }

    /// <summary>Allows an unassigned system architect without weakening required-object validation.</summary>
    [Fact]
    public async Task AcceptsNullArchitectButRejectsNullSystem()
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json("null")));
        Assert.Null(await client.GetSystemArchitectAsync("42"));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetSystemAsync("42"));
    }

    /// <summary>Loads a commander who has no primary project selected.</summary>
    [Fact]
    public async Task AcceptsNullPrimaryProject()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
                Json(request.RequestUri!.AbsolutePath.EndsWith("/primary", StringComparison.Ordinal) ? "null" : "[]")
            )
        );
        Assert.Null((await client.GetCommanderProjectsAsync("Cmdr")).PrimaryProjectId);
    }

    /// <summary>Preserves statusless legacy repair eligibility and accepts old missing/string market identifiers.</summary>
    [Theory]
    [InlineData("null", "\"\"", null)]
    [InlineData("\"\"", "\"0\"", 0L)]
    [InlineData("null", "\"4300000123\"", 4300000123L)]
    [InlineData("null", "\"invalid\"", null)]
    public async Task NormalizesLegacyRepairFields(string status, string marketId, long? expectedMarketId)
    {
        RavenColonialClient client = Create(
            new StubHandler(_ =>
                Json($"[{{\"id\":\"site\",\"name\":\"Port\",\"status\":{status},\"marketId\":{marketId}}}]")
            )
        );
        ColonizationSystemSite site = Assert.Single(await client.GetSystemSitesAsync("42"));
        Assert.False(site.HasExplicitStatus);
        Assert.Equal(expectedMarketId, site.MarketId);
        Assert.NotNull(ColonizationBuildSiteRepair.CreatePlan([site], "Port", 4300000456));
    }

    /// <summary>Checks the response to the final allowed order correction before reporting a warning.</summary>
    [Fact]
    public async Task VerifiesFinalPrimaryOrderCorrection()
    {
        int reads = 0;
        int updates = 0;
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    reads++;
                    return Json(
                        reads switch
                        {
                            1 => "[{\"id\":\"primary\",\"name\":\"Port\"}]",
                            4 =>
                                "[{\"id\":\"primary\",\"name\":\"Port\"},{\"id\":\"created\",\"buildId\":\"build\",\"name\":\"Build\"}]",
                            _ =>
                                "[{\"id\":\"created\",\"buildId\":\"build\",\"name\":\"Build\"},{\"id\":\"primary\",\"name\":\"Port\"}]",
                        }
                    );
                }
                if (request.RequestUri!.AbsolutePath.EndsWith("/sites", StringComparison.Ordinal))
                {
                    updates++;
                    return Json("{}");
                }
                return Json("{\"buildId\":\"build\",\"buildName\":\"Build\"}");
            })
        );
        ColonizationProjectPublishResult result = await new ColonizationProjectPublisher(client).CreateAsync(
            CreateProjectRequest(),
            "key"
        );
        Assert.Equal(ColonizationPrimarySiteOrderStatus.Restored, result.PrimarySiteOrderStatus);
        Assert.Equal(2, updates);
        Assert.Null(result.Warning);
    }

    /// <summary>Accepts an acknowledged contribution without reading an unused stalled success body.</summary>
    [Fact]
    public async Task AcknowledgedContributionDoesNotWaitForResponseBody()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingBodyStream(stall: true)),
            })
        );
        Exception? error = await Record.ExceptionAsync(() =>
            client
                .ContributeToProjectAsync("build", "Cmdr", new Dictionary<string, int> { ["steel"] = 5 })
                .WaitAsync(TimeSpan.FromSeconds(2))
        );
        Assert.Null(error);
    }

    /// <summary>Honors caller cancellation after receiving headers instead of substituting the request timeout.</summary>
    [Fact]
    public async Task BodyReadHonorsCallerCancellation()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingBodyStream(stall: true)),
            })
        );
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetSystemSitesAsync("42", cancellation.Token)
        );
    }

    /// <summary>Rejects unsupported explicit statuses and nonnumeric market tokens instead of expanding repair eligibility.</summary>
    [Theory]
    [InlineData("\"unknown\"", "1")]
    [InlineData("42", "1")]
    [InlineData("\"complete\"", "true")]
    public async Task RejectsUnsupportedLegacyTokens(string status, string market)
    {
        RavenColonialClient client = Create(
            new StubHandler(_ =>
                Json($"[{{\"id\":\"site\",\"name\":\"Port\",\"status\":{status},\"marketId\":{market}}}]")
            )
        );
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetSystemSitesAsync("42"));
    }

    /// <summary>Round-trips normalized explicit statuses and market identifiers through the publication JSON contract.</summary>
    [Theory]
    [InlineData(ColonizationSystemSiteStatus.Complete, 4300000123L)]
    [InlineData(ColonizationSystemSiteStatus.Build, null)]
    public void WritesNormalizedLegacyFields(ColonizationSystemSiteStatus status, long? market)
    {
        var site = new ColonizationSystemSite
        {
            Id = "site",
            Name = "Port",
            Status = status,
            MarketId = market,
        };
        string json = System.Text.Json.JsonSerializer.Serialize(site);
        ColonizationSystemSite restored = System.Text.Json.JsonSerializer.Deserialize<ColonizationSystemSite>(json)!;
        Assert.True(restored.HasExplicitStatus);
        Assert.Equal(status, restored.Status);
        Assert.Equal(market, restored.MarketId);
    }

    /// <summary>Provides a response body which either waits for cancellation or fails on its first read.</summary>
    private sealed class FailingBodyStream(bool stall) : MemoryStream
    {
        public CancellationToken LastReadToken { get; private set; }

        /// <summary>Simulates a stalled or truncated body at the actual asynchronous read boundary.</summary>
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            LastReadToken = cancellationToken;
            if (stall)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            throw new IOException("Response ended prematurely.");
        }
    }

    private sealed class RequestDeadlineClock : TimeProvider
    {
        private TimerCallback? callback;
        private object? callbackState;
        public TimeSpan? DueTime { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            this.callback = callback;
            callbackState = state;
            DueTime = dueTime;
            return new RequestTimer();
        }

        public void Expire() => callback!(callbackState);

        private sealed class RequestTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) =>
                throw new NotSupportedException("This clock creates one deadline per request.");

            public void Dispose()
            {
                // This manual clock allocates no operating-system timer.
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task PlanningSystemsUseAuthenticatedCommanderSnapshotEndpoint()
    {
        RavenColonialClient client = Create(
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/root/api/v2/system/snapshots/", request.RequestUri!.AbsolutePath);
                Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues("rcc-key")));
                Assert.Equal(
                    Convert.ToBase64String(Encoding.UTF8.GetBytes("Test Cmdr")),
                    Assert.Single(request.Headers.GetValues("rcc-cmdr0"))
                );
                return Json(
                    """[{"id64":47,"name":"Remote Colony","sites":[{"id":"p","name":"Planned Port","buildType":"asteroid","status":"plan"}]},null,{"id64":0,"name":"Invalid"},{"id64":48,"name":" "},{"id64":49,"name":"Broken","sites":null}]"""
                );
            })
        );
        ColonizationSystemRecord system = Assert.Single(
            await client.GetCommanderPlanningSystemsAsync(" Test Cmdr ", " secret-key ")
        );
        Assert.Equal("Remote Colony", system.Name);
        Assert.Equal(ColonizationSystemSiteStatus.Plan, Assert.Single(system.Sites).Status);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task PlanningSystemsRejectMalformedSnapshots(string json)
    {
        RavenColonialClient client = Create(new StubHandler(_ => Json(json)));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetCommanderPlanningSystemsAsync("Test Cmdr", "test-key")
        );
    }

    [Fact]
    public async Task PlanningSystemsAllowAnEmptyListAndPropagateAuthenticationFailures()
    {
        RavenColonialClient empty = Create(new StubHandler(_ => Json("[]")));
        Assert.Empty(await empty.GetCommanderPlanningSystemsAsync("Test Cmdr", "test-key"));
        RavenColonialClient denied = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        await Assert.ThrowsAsync<RavenColonialServiceException>(() =>
            denied.GetCommanderPlanningSystemsAsync("Test Cmdr", "test-key")
        );
        await Assert.ThrowsAsync<ArgumentException>(() => empty.GetCommanderPlanningSystemsAsync("", "test-key"));
        await Assert.ThrowsAsync<ArgumentException>(() => empty.GetCommanderPlanningSystemsAsync("Test Cmdr", ""));
    }

    /// <summary>The public project response preserves preparation layout keys and both numeric and string building counts.</summary>
    [Fact]
    public async Task ReadsLoadingPreparedBuildingCountsFromProjectResponse()
    {
        RavenColonialClient client = Create(
            new StubHandler(_ =>
                Json("""{"buildId":"loading","buildType":"fc_loading","prepBuilds":{"alastor?":1,"apollo":"2"}}""")
            )
        );
        ColonizationProject? project = await client.GetProjectAsync("loading");
        Assert.NotNull(project);
        Assert.NotNull(project.PreparedBuilds);
        Assert.Equal(2, project.PreparedBuilds.Count);
        Assert.Equal(1, project.PreparedBuilds["alastor?"]);
        Assert.Equal(2, project.PreparedBuilds["apollo"]);
    }
}
