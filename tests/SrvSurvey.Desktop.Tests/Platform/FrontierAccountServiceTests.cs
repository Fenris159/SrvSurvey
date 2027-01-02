using System.Net;
using System.Text;
using System.Text.Json;
using SrvSurvey.Core.Frontier;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.Platform.Inara;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed partial class FrontierAccountServiceTests
{
    private const string WebsiteCommandersJson = """
        {
          "commander":{"id":123,"name":"Fenris","credits":42,"debt":3,"currentShipId":1,"rank":{"combat":1}},
          "lastSystem":{"id":1,"name":"Sol"},
          "ship":{"id":1,"name":"cobramkiii"},
          "ships":{"1":{"id":1,"name":"cobramkiii"},"2":{"id":2,"name":"sidewinder"}},
          "capabilities":{"Horizons":true}
        }
        """;

    /// <summary>Verifies an upstream profile outage can use the website endpoint without changing authorization.</summary>
    [Theory]
    [InlineData(500, false)]
    [InlineData(503, false)]
    [InlineData(418, false)]
    [InlineData(503, true)]
    public async Task ProfileServerFailureUsesCachedPartialWebsiteDataUntilProfileRecovers(
        int statusCode,
        bool oversizedBody
    )
    {
        string root = Directory.CreateTempSubdirectory("SrvSurvey-profile-fallback-").FullName;
        try
        {
            DateTimeOffset now = DateTimeOffset.UnixEpoch;
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            bool profileRecovered = false;
            string serverErrorBody = oversizedBody ? new string('x', 4097) : "{\"message\":\"unavailable\"}";
            var requests = new List<string>();
            using FrontierAccountService service = CreateService(
                store,
                request =>
                {
                    now = now.AddSeconds(1);
                    requests.Add(request.RequestUri!.Host + request.RequestUri.AbsolutePath);
                    return request.RequestUri.AbsolutePath switch
                    {
                        "/profile" => profileRecovered
                            ? Json(
                                HttpStatusCode.OK,
                                "{\"commander\":{\"id\":123,\"name\":\"Fenris\",\"credits\":84,\"rank\":{}},\"ships\":[]}"
                            )
                            : Json((HttpStatusCode)statusCode, serverErrorBody),
                        "/2.0/website/user/commanders" => Json(HttpStatusCode.OK, WebsiteCommandersJson),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    };
                },
                root,
                () => now
            );

            FrontierAccountSnapshot partial = await service.RefreshAsync();

            Assert.Equal("companion.orerve.net/profile", requests[0]);
            Assert.Equal("api.orerve.net/2.0/website/user/commanders", requests[1]);
            Assert.Equal("Fenris", partial.CommanderName);
            Assert.Equal(42, partial.Credits);
            Assert.Equal(2, partial.Ships.Count);
            Assert.Equal(["Horizons"], partial.Capabilities);
            const string warning =
                "Frontier's full profile is unavailable. Showing partial data from Frontier's website; some account and station details are missing.";
            Assert.Equal(warning, partial.ProfileWarning);
            FrontierAccountState cached = await service.GetStateAsync();
            Assert.True(cached.IsLinked);
            Assert.Equal(warning, cached.Snapshot!.ProfileWarning);
            await Assert.ThrowsAsync<FrontierRefreshCooldownException>(() => service.RefreshAsync());
            // Two profile requests, five optional sections, and seven daily Powerplay journals.
            Assert.Equal(14, requests.Count);

            now = now.AddMinutes(1);
            profileRecovered = true;
            FrontierAccountSnapshot full = await service.RefreshAsync();

            Assert.Equal(84, full.Credits);
            Assert.Equal(string.Empty, full.ProfileWarning);
            Assert.Equal(1, requests.Count(path => path == "api.orerve.net/2.0/website/user/commanders"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Verifies fallback uses the rotated token after primary CAPI authentication needed a refresh.</summary>
    [Fact]
    public async Task WebsiteFallbackUsesTheRefreshedAuthorization()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
        int profileRequests = 0;
        string? websiteToken = null;
        using FrontierAccountService service = CreateService(
            store,
            request =>
            {
                now = now.AddSeconds(1);
                switch (request.RequestUri!.AbsolutePath)
                {
                    case "/token":
                        return Json(
                            HttpStatusCode.OK,
                            "{\"access_token\":\"rotated-access\",\"refresh_token\":\"rotated-refresh\",\"token_type\":\"Bearer\",\"expires_in\":14400}"
                        );
                    case "/profile":
                        return Json(
                            ++profileRequests == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.InternalServerError,
                            "{}"
                        );
                    case "/2.0/website/user/commanders":
                        websiteToken = request.Headers.Authorization!.Parameter;
                        return Json(HttpStatusCode.OK, WebsiteCommandersJson);
                    default:
                        return Json(HttpStatusCode.NoContent, string.Empty);
                }
            },
            now: () => now
        );

        FrontierAccountSnapshot snapshot = await service.RefreshAsync();

        Assert.Equal(42, snapshot.Credits);
        Assert.Equal("rotated-access", websiteToken);
        Assert.Equal("rotated-refresh", store.Document.Accounts["F123"].RefreshToken);
    }

    /// <summary>Verifies a website response cannot attach another commander's profile to the selected authorization.</summary>
    [Fact]
    public async Task WebsiteFallbackRejectsAnotherCommander()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                Accounts = new Dictionary<string, FrontierAccountCredential>
                {
                    ["F123"] = ScopedCredential("first", now),
                    ["F456"] = ScopedCredential("second", now),
                },
            },
        };
        using FrontierAccountService service = CreateService(
            store,
            request =>
            {
                now = now.AddSeconds(1);
                return request.RequestUri!.AbsolutePath == "/profile"
                    ? Json(HttpStatusCode.InternalServerError, "{}")
                    : Json(
                        HttpStatusCode.OK,
                        "{\"commander\":{\"id\":456,\"name\":\"Second\",\"rank\":{}},\"ships\":[]}"
                    );
            },
            now: () => now
        );

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RefreshAsync()
        );

        Assert.Contains("active journal belongs to Fenris", error.Message, StringComparison.Ordinal);
        Assert.False(store.Document.Accounts.ContainsKey("F123"));
        Assert.Equal("second", store.Document.Accounts["F456"].AccessToken);
    }

    /// <summary>Verifies permission failures and rate limits cannot trigger an additional website request.</summary>
    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    public async Task ProfileClientErrorsDoNotUseWebsiteFallback(int statusCode)
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
        var requests = new List<string>();
        using FrontierAccountService service = CreateService(
            store,
            request =>
            {
                requests.Add(request.RequestUri!.AbsolutePath);
                return Json((HttpStatusCode)statusCode, "{}");
            },
            now: () => now
        );

        Exception? error = await Record.ExceptionAsync(() => service.RefreshAsync());

        if (statusCode == 429)
        {
            Assert.Contains(
                "rate limiting",
                Assert.IsType<InvalidOperationException>(error).Message,
                StringComparison.Ordinal
            );
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<HttpRequestException>(error).StatusCode);
        }

        Assert.Equal(["/profile"], requests);
    }

    /// <summary>Verifies a Frontier outage reports the endpoint and safe reference without losing authorization.</summary>
    [Theory]
    [InlineData(
        500,
        "{\"status\":500,\"message\":\"Internal Server Error\",\"tag\":\"7bhchpr32cjxs\"}",
        "7bhchpr32cjxs"
    )]
    [InlineData(503, "<html>Service unavailable: private-response</html>", "")]
    [InlineData(418, "{}", "")]
    [InlineData(502, "{\"tag\":\"unsafe reference\\nprivate-response\"}", "")]
    public async Task ProfileOutagePreservesAuthorizationAndReportsSafeDiagnostic(
        int statusCode,
        string body,
        string expectedReference
    )
    {
        var now = DateTimeOffset.Parse(
            "2026-12-12T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                Accounts = new Dictionary<string, FrontierAccountCredential>
                {
                    ["F123"] = ScopedCredential("private-access", now),
                },
            },
        };
        int requests = 0;
        using FrontierAccountService service = CreateService(
            store,
            _ =>
            {
                requests++;
                return Json((HttpStatusCode)statusCode, body);
            },
            now: () => now
        );

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => service.RefreshAsync());

        Assert.Equal((HttpStatusCode)statusCode, error.StatusCode);
        Assert.Contains("/profile", error.Message, StringComparison.Ordinal);
        Assert.Contains($"HTTP {statusCode}", error.Message, StringComparison.Ordinal);
        Assert.Contains("authorization has been kept", error.Message, StringComparison.Ordinal);
        Assert.Contains("Refresh", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private-", error.Message, StringComparison.Ordinal);
        if (expectedReference.Length > 0)
        {
            Assert.Contains("Reference: " + expectedReference, error.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("Reference:", error.Message, StringComparison.Ordinal);
        }

        FrontierAccountState state = await service.GetStateAsync();
        Assert.True(state.IsLinked);
        Assert.Null(state.Snapshot);
        Assert.Equal("private-access", store.Document.Accounts["F123"].AccessToken);
        Assert.Equal(now, state.LastCapiAttemptAt);
        await Assert.ThrowsAsync<FrontierRefreshCooldownException>(() => service.RefreshAsync());
        Assert.Equal(2, requests);
    }

    /// <summary>Verifies that the OAuth audience supports Frontier, Steam, and Epic accounts.</summary>
    [Fact]
    public async Task AuthorizationRequestAllowsFrontierSteamAndEpicAccounts()
    {
        Uri? authorizationUri = null;
        using var cancellation = new CancellationTokenSource();
        using FrontierAccountService service = CreateService(
            new MemoryCredentialStore(),
            _ => Json(HttpStatusCode.NoContent, string.Empty),
            openBrowser: (uri, _) =>
            {
                authorizationUri = uri;
                cancellation.Cancel();
                return Task.CompletedTask;
            }
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ConnectAsync(cancellation.Token));

        Assert.NotNull(authorizationUri);
        Assert.Contains("audience=frontier%2Csteam%2Cepic", authorizationUri.Query);
    }

    [Fact]
    public async Task ConnectingReplacesAnAuthorizationFileThatCanNoLongerBeRead()
    {
        string root = Directory.CreateTempSubdirectory("SrvSurvey-frontier-unreadable-").FullName;
        try
        {
            var store = new FileCredentialStore(Path.Combine(root, "frontier-auth.dat"));
            await store.SaveAsync(LinkedCredential(DateTimeOffset.UtcNow));
            store.DecryptError = new InvalidDataException("unreadable");
            using FrontierAccountService service = CreateService(
                store,
                _ => Json(HttpStatusCode.NoContent, string.Empty),
                openBrowser: (_, _) => throw new OperationCanceledException()
            );
            await Assert.ThrowsAsync<InvalidDataException>(() => service.GetStateAsync());

            await Assert.ThrowsAsync<OperationCanceledException>(() => service.ConnectAsync());

            Assert.False((await service.GetStateAsync()).IsLinked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConnectingKeepsTheAuthorizationFileWhileItsKeyIsUnavailable()
    {
        string root = Directory.CreateTempSubdirectory("SrvSurvey-frontier-locked-").FullName;
        try
        {
            var store = new FileCredentialStore(Path.Combine(root, "frontier-auth.dat"));
            await store.SaveAsync(LinkedCredential(DateTimeOffset.UtcNow));
            store.DecryptError = new InvalidOperationException("locked");
            using FrontierAccountService service = CreateService(
                store,
                _ => Json(HttpStatusCode.NoContent, string.Empty),
                openBrowser: (_, _) => throw new OperationCanceledException()
            );

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConnectAsync());

            store.DecryptError = null;
            Assert.True((await service.GetStateAsync()).IsLinked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The Linux keyring reports one missing commander the same way, while the others can still be read.</summary>
    [Fact]
    public async Task ConnectingNeverReplacesAStoreThatKeepsCommandersSeparately()
    {
        FrontierCredentialDocument saved = LinkedCredential(DateTimeOffset.UtcNow);
        var store = new MemoryCredentialStore { Document = saved, LoadError = new InvalidDataException("missing") };
        using FrontierAccountService service = CreateService(
            store,
            _ => Json(HttpStatusCode.NoContent, string.Empty),
            openBrowser: (_, _) => throw new OperationCanceledException()
        );

        await Assert.ThrowsAsync<InvalidDataException>(() => service.ConnectAsync());

        Assert.Same(saved, store.Document);
    }

    [Fact]
    public async Task AMalformedTokenResponseEndsTheWaitForAuthorization()
    {
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                PendingAuthorizations = new Dictionary<string, FrontierPendingAuthorization>
                {
                    ["state-a"] = new("state-a", "verifier-a", DateTimeOffset.UtcNow, "F123", "Fenris"),
                },
            },
        };
        using FrontierAccountService service = CreateService(store, _ => Json(HttpStatusCode.OK, "<html>"));

        await Assert.ThrowsAnyAsync<JsonException>(() =>
            service.HandleCallbackAsync(new FrontierOAuthCallback("code-a", "state-a", string.Empty, string.Empty))
        );

        Assert.Empty(store.Document.PendingAuthorizations);
        Assert.Contains("connect again", store.Document.AuthorizationResults["state-a"].Error);
    }

    /// <summary>A second commander can link while the fake keyring retains older secret entries.</summary>
    [Fact]
    public async Task SecondCommanderCanConnectWhenKeyringLookupReturnsTheOlderSecret()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-stale-keyring-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string tool = Path.Combine(root, "secret-tool");
            await File.WriteAllTextAsync(tool, StaleKeyringSecretToolScript(Path.Combine(root, "secrets")));
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var now = DateTimeOffset.Parse(
                "2026-09-26T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new LinuxSecretServiceFrontierCredentialStore(Path.Combine(root, "lock"), [tool]);
            await store.SaveAsync(
                new FrontierCredentialDocument
                {
                    Accounts = new Dictionary<string, FrontierAccountCredential>
                    {
                        ["F123"] = ScopedCredential("first-commander", now),
                    },
                }
            );
            using FrontierAccountService service = CreateService(
                store,
                request =>
                    request.RequestUri!.AbsolutePath switch
                    {
                        "/token" => Json(
                            HttpStatusCode.OK,
                            "{\"access_token\":\"second-access\",\"refresh_token\":\"second-refresh\",\"token_type\":\"Bearer\",\"expires_in\":14400}"
                        ),
                        "/profile" => Json(
                            HttpStatusCode.OK,
                            "{\"commander\":{\"id\":456,\"name\":\"Second\",\"rank\":{}},\"ships\":[]}"
                        ),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    },
                root,
                () => now = now.AddSeconds(1)
            );
            service.SetActiveCommander("F456", "Second");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            Task<FrontierAccountSnapshot> connect = service.ConnectAsync(timeout.Token);

            FrontierPendingAuthorization pending = await WaitForCommanderPendingAsync(store, connect, "F456");
            await service.HandleCallbackAsync(
                new FrontierOAuthCallback(pending.State, pending.State, string.Empty, string.Empty)
            );
            FrontierAccountSnapshot snapshot = await connect.WaitAsync(TimeSpan.FromSeconds(8));

            Assert.Equal("Second", snapshot.CommanderName);
            FrontierCredentialDocument? saved = await store.LoadAsync();
            Assert.NotNull(saved);
            Assert.True(saved.Accounts["F123"].IsLinked);
            Assert.True(saved.Accounts["F456"].IsLinked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CallbacksForDifferentCommandersPreserveBothLinkedAccounts()
    {
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                PendingAuthorizations = new Dictionary<string, FrontierPendingAuthorization>
                {
                    ["state-a"] = new("state-a", "verifier-a", DateTimeOffset.UtcNow, "F123", "Fenris"),
                    ["state-b"] = new("state-b", "verifier-b", DateTimeOffset.UtcNow, "F456", "Second"),
                },
            },
        };
        using FrontierAccountService service = CreateService(
            store,
            _ =>
                Json(
                    HttpStatusCode.OK,
                    "{\"access_token\":\"access\",\"refresh_token\":\"refresh\",\"token_type\":\"Bearer\",\"expires_in\":14400}"
                )
        );

        await service.HandleCallbackAsync(new FrontierOAuthCallback("code-b", "state-b", string.Empty, string.Empty));
        Assert.True(store.Document.PendingAuthorizations.ContainsKey("state-a"));
        await service.HandleCallbackAsync(new FrontierOAuthCallback("code-a", "state-a", string.Empty, string.Empty));

        Assert.Empty(store.Document.PendingAuthorizations);
        Assert.True(store.Document.Accounts["F123"].IsLinked);
        Assert.True(store.Document.Accounts["F456"].IsLinked);
        Assert.True(store.Document.AuthorizationResults["state-a"].Succeeded);
        Assert.True(store.Document.AuthorizationResults["state-b"].Succeeded);
    }

    /// <summary>Verifies that concurrent commander connections retain independent pending OAuth states.</summary>
    [Fact]
    public async Task ConcurrentCommanderConnectionsKeepTheirAuthorizationStatesSeparate()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-concurrent-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var store = new MemoryCredentialStore { Document = new FrontierCredentialDocument() };
            static HttpResponseMessage Response(HttpRequestMessage request) =>
                request.RequestUri!.AbsolutePath switch
                {
                    "/token" => Json(
                        HttpStatusCode.OK,
                        "{\"access_token\":\"access\",\"refresh_token\":\"refresh\",\"token_type\":\"Bearer\",\"expires_in\":14400}"
                    ),
                    "/profile" => Json(
                        HttpStatusCode.OK,
                        "{\"commander\":{\"id\":456,\"name\":\"Second\",\"rank\":{}},\"ships\":[]}"
                    ),
                    _ => Json(HttpStatusCode.NoContent, string.Empty),
                };
            using FrontierAccountService first = CreateService(store, Response, Path.Combine(root, "first"));
            using FrontierAccountService second = CreateService(store, Response, Path.Combine(root, "second"));
            second.SetActiveCommander("F456", "Second");

            Task<FrontierAccountSnapshot> firstConnection = first.ConnectAsync();
            Task<FrontierAccountSnapshot> secondConnection = second.ConnectAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (store.Document.PendingAuthorizations.Count < 2)
            {
                await Task.Delay(10, timeout.Token);
            }

            FrontierPendingAuthorization secondPending = Assert.Single(
                store.Document.PendingAuthorizations.Values,
                pending => pending.FrontierId == "F456"
            );
            await first.CancelConnectionAsync();
            Assert.Single(store.Document.PendingAuthorizations);
            Assert.True(store.Document.PendingAuthorizations.ContainsKey(secondPending.State));

            await second.HandleCallbackAsync(
                new FrontierOAuthCallback("second-code", secondPending.State, string.Empty, string.Empty)
            );
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                firstConnection.WaitAsync(TimeSpan.FromSeconds(5))
            );
            FrontierAccountSnapshot snapshot = await secondConnection.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.Equal("Second", snapshot.CommanderName);
            Assert.True(store.Document.Accounts["F456"].IsLinked);
            Assert.False(store.Document.Accounts.ContainsKey("F123"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CallbackUsesPkceAndStoresTokensWithoutClientSecret()
    {
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                PendingAuthorization = new FrontierPendingAuthorization(
                    "expected-state",
                    "verifier-value",
                    DateTimeOffset.UnixEpoch,
                    "F123",
                    "Fenris"
                ),
                PendingAuthorizations = new Dictionary<string, FrontierPendingAuthorization>
                {
                    ["other-state"] = new("other-state", "other-verifier", DateTimeOffset.UtcNow, "F456", "Second"),
                },
            },
        };
        string? tokenBody = null;
        using FrontierAccountService service = CreateService(
            store,
            request =>
            {
                tokenBody = request.Content!.ReadAsStringAsync().Result;
                return Json(
                    HttpStatusCode.OK,
                    "{\"access_token\":\"access\",\"refresh_token\":\"refresh\",\"token_type\":\"Bearer\",\"expires_in\":14400}"
                );
            }
        );

        await service.HandleCallbackAsync(
            new FrontierOAuthCallback("authorization-code", "expected-state", string.Empty, string.Empty)
        );

        Assert.Contains("code_verifier=verifier-value", tokenBody);
        Assert.Contains("client_id=" + FrontierAccountService.ClientId, tokenBody);
        Assert.DoesNotContain("client_secret", tokenBody);
        FrontierAccountCredential account = store.Document.Accounts["F123"];
        Assert.Equal("access", account.AccessToken);
        Assert.Equal("refresh", account.RefreshToken);
        Assert.Null(store.Document.PendingAuthorization);
        Assert.True(store.Document.AuthorizationResult!.Succeeded);
        Assert.True(store.Document.PendingAuthorizations.ContainsKey("other-state"));
    }

    [Fact]
    public async Task CallbackRejectsMismatchedStateBeforeNetworkRequest()
    {
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                PendingAuthorization = new FrontierPendingAuthorization(
                    "expected",
                    "verifier",
                    DateTimeOffset.UnixEpoch,
                    "F123",
                    "Fenris"
                ),
            },
        };
        int requestCount = 0;
        using FrontierAccountService service = CreateService(
            store,
            request =>
            {
                requestCount++;
                return Json(HttpStatusCode.OK, "{}");
            }
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.HandleCallbackAsync(new FrontierOAuthCallback("code", "wrong", string.Empty, string.Empty))
        );

        Assert.Equal(0, requestCount);
        Assert.NotNull(store.Document.PendingAuthorization);
    }

    /// <summary>Verifies CAPI section ordering, the bounded journal search, and refresh cooldown enforcement.</summary>
    [Fact]
    public async Task RefreshFetchesProfileAndCarrierThenEnforcesCooldown()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-service-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            var requests = new List<string>();
            var requestedAt = new Dictionary<string, DateTimeOffset>();
            using FrontierAccountService service = CreateService(
                store,
                request =>
                {
                    requests.Add(request.RequestUri!.AbsolutePath);
                    requestedAt[request.RequestUri.AbsolutePath] = now;
                    now = now.AddSeconds(1);
                    return request.RequestUri.AbsolutePath == "/profile"
                        ? Json(
                            HttpStatusCode.OK,
                            "{\"commander\":{\"name\":\"Fenris\",\"credits\":42,\"rank\":{}},\"ships\":[]}"
                        )
                        : Json(HttpStatusCode.NoContent, string.Empty);
                },
                root,
                () => now
            );

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            Assert.Equal("Fenris", snapshot.CommanderName);
            Assert.Equal(
                ["/profile", "/fleetcarrier", "/squadron", "/market", "/shipyard", "/communitygoals"],
                requests.Where(path => !path.StartsWith("/journal/", StringComparison.Ordinal))
            );
            FrontierAccountCredential credential = store.Document.Accounts["F123"];
            Assert.NotNull(credential.LastCapiRefreshAt);
            Assert.NotNull(credential.LastCapiAttemptAt);
            FrontierRefreshCooldownException cooldown = await Assert.ThrowsAsync<FrontierRefreshCooldownException>(() =>
                service.RefreshAsync()
            );
            Assert.True(cooldown.Remaining > TimeSpan.FromSeconds(40));
            Assert.Equal(13, requests.Count);
            Assert.Equal(requestedAt["/profile"], snapshot.FetchedAt);
            Assert.Equal(requestedAt["/fleetcarrier"], snapshot.CarrierFetchedAt);
            Assert.Equal(requestedAt["/squadron"], snapshot.SquadronCarrierFetchedAt);
            Assert.Equal(requestedAt["/market"], snapshot.MarketFetchedAt);
            Assert.Equal(requestedAt["/shipyard"], snapshot.ShipyardFetchedAt);
            Assert.Equal(requestedAt["/communitygoals"], snapshot.CommunityGoalsFetchedAt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefreshEnrichesCommunityGoalsWithGenericInaraReadData()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-inara-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-31T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            var inara = new StubInaraCommunityGoalClient(
                new(
                    [
                        new InaraCommunityGoalSnapshot(
                            "Deliver medicines",
                            "Expanded global briefing",
                            "Deliver Basic Medicines",
                            "Credits",
                            "Sol",
                            "Galileo",
                            now.AddDays(2),
                            false,
                            2,
                            5,
                            1_234,
                            5_000,
                            now.AddMinutes(-1),
                            "https://inara.cz/elite/communitygoals/6/"
                        ),
                    ],
                    now,
                    false,
                    string.Empty
                )
            );
            using FrontierAccountService service = CreateService(
                store,
                request =>
                    request.RequestUri!.AbsolutePath switch
                    {
                        "/profile" => Json(
                            HttpStatusCode.OK,
                            "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}"
                        ),
                        "/communitygoals" => Json(
                            HttpStatusCode.OK,
                            "{\"goals\":[{\"id\":6,\"title\":\"Deliver medicines\",\"systemName\":\"Sol\",\"marketName\":\"Galileo\",\"expiry\":\"2026-08-02T12:00:00Z\",\"currentTotal\":0}]}"
                        ),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    },
                root,
                () => now,
                inara
            );

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            FrontierCommunityGoalSnapshot goal = Assert.Single(snapshot.CommunityGoals!);
            Assert.Equal("Expanded global briefing", goal.Description);
            Assert.Equal("Tier 2 / 5", goal.TierReached);
            Assert.Equal(1_234, goal.Contributors);
            Assert.Equal(now, snapshot.InaraCommunityGoalsFetchedAt);
            Assert.Equal(1, inara.RequestCount);
            FrontierAccountSnapshot? cached = await new FrontierProfileCacheStore(
                Path.Combine(root, "cache.json")
            ).LoadAsync();
            Assert.Equal("Tier 2 / 5", Assert.Single(cached!.CommunityGoals!).TierReached);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Verifies that a confirmed absence of carrier data is cached without repeated optional requests.</summary>
    [Fact]
    public async Task CarrierAbsenceIsCachedForFifteenMinutes()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-carrier-cadence-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            var requests = new List<string>();
            using FrontierAccountService service = CreateService(
                store,
                request =>
                {
                    requests.Add(request.RequestUri!.AbsolutePath);
                    return request.RequestUri.AbsolutePath == "/profile"
                        ? Json(HttpStatusCode.OK, "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}")
                        : Json(HttpStatusCode.NoContent, string.Empty);
                },
                root,
                () => now
            );

            FrontierAccountSnapshot first = await service.RefreshAsync();
            Assert.Null(first.Carrier);
            Assert.Equal(now, first.CarrierFetchedAt);

            now = now.AddMinutes(2);
            requests.Clear();
            FrontierAccountSnapshot second = await service.RefreshAsync();

            Assert.Null(second.Carrier);
            Assert.Equal(first.CarrierFetchedAt, second.CarrierFetchedAt);
            Assert.DoesNotContain("/fleetcarrier", requests);
            Assert.DoesNotContain("/squadron", requests);
            Assert.Equal(
                ["/profile", "/market", "/shipyard", "/communitygoals"],
                requests.Where(path => !path.StartsWith("/journal/", StringComparison.Ordinal))
            );
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ForcedCarrierRefreshBypassesFifteenMinuteCarrierCadence()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-carrier-force-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-09-12T15:50:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            string currentJump = "None";
            var requests = new List<string>();
            using FrontierAccountService service = CreateService(
                store,
                request =>
                {
                    requests.Add(request.RequestUri!.AbsolutePath);
                    return request.RequestUri.AbsolutePath switch
                    {
                        "/profile" => Json(
                            HttpStatusCode.OK,
                            "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}"
                        ),
                        "/fleetcarrier" => Json(
                            HttpStatusCode.OK,
                            "{\"name\":{\"callsign\":\"N4W-T0Z\"},\"itinerary\":{\"currentJump\":\""
                                + currentJump
                                + "\"}}"
                        ),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    };
                },
                root,
                () => now
            );

            FrontierAccountSnapshot first = await service.RefreshAsync();
            Assert.Empty(first.Carrier!.CurrentJump);

            now = now.AddMinutes(2);
            currentJump = "Honoto";
            requests.Clear();
            FrontierAccountSnapshot second = await service.RefreshAsync(forceCarrierRefresh: true);

            Assert.Equal("Honoto", second.Carrier!.CurrentJump);
            Assert.Contains("/fleetcarrier", requests);
            Assert.Contains("/squadron", requests);
            Assert.Equal(now, second.CarrierFetchedAt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CarrierEnvelopeMetadataIsCachedWithoutInventingCarrier()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-carrier-envelope-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            using FrontierAccountService service = CreateService(
                store,
                request =>
                    request.RequestUri!.AbsolutePath switch
                    {
                        "/profile" => Json(
                            HttpStatusCode.OK,
                            "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}"
                        ),
                        "/fleetcarrier" => Json(
                            HttpStatusCode.OK,
                            "{\"reputation\":[{\"majorFaction\":\"federation\",\"score\":91}],\"accountMetadata\":{\"available\":true}}"
                        ),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    },
                root,
                () => now
            );

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            Assert.Null(snapshot.Carrier);
            Assert.Equal(91, Assert.Single(snapshot.CommanderReputation!).Score);
            Assert.Contains(
                snapshot.CarrierEndpointData!,
                point => point.Path == "fleetcarrier.accountMetadata.available" && point.Value == "Yes"
            );

            FrontierAccountSnapshot? cached = await new FrontierProfileCacheStore(
                Path.Combine(root, "cache.json")
            ).LoadAsync();
            Assert.Null(cached!.Carrier);
            Assert.Equal(91, Assert.Single(cached.CommanderReputation!).Score);
            Assert.Contains(
                cached.CarrierEndpointData!,
                point => point.Path == "fleetcarrier.accountMetadata.available"
            );
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SquadronEndpointReputationMergesIntoCommanderReputation()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-squadron-rep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            using FrontierAccountService service = CreateService(
                store,
                request =>
                    request.RequestUri!.AbsolutePath switch
                    {
                        "/profile" => Json(
                            HttpStatusCode.OK,
                            "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}"
                        ),
                        "/squadron" => Json(
                            HttpStatusCode.OK,
                            "{\"name\":\"Raven Wing\",\"reputation\":[{\"majorFaction\":\"empire\",\"score\":44}]}"
                        ),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    },
                root,
                () => now
            );

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            Assert.Equal(44, Assert.Single(snapshot.CommanderReputation!).Score);
            Assert.Equal("Empire", Assert.Single(snapshot.CommanderReputation!).Faction);
            Assert.Equal(now, snapshot.CommanderReputationFetchedAt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SquadronEndpointWithoutReputationPreservesCommanderReputationTimestamp()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-squadron-rep-keep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            const string profile = "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}";
            var cache = new FrontierProfileCacheStore(Path.Combine(root, "cache.json"));
            await cache.SaveAsync(
                FrontierCapiSnapshotParser.Parse(
                    profile,
                    "{\"name\":{\"callsign\":\"RAV-001\"},\"reputation\":[{\"majorFaction\":\"federation\",\"score\":91}]}",
                    now.AddMinutes(-16)
                )
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            using FrontierAccountService service = CreateService(
                store,
                request =>
                    request.RequestUri!.AbsolutePath switch
                    {
                        "/profile" => Json(HttpStatusCode.OK, profile),
                        "/squadron" => Json(HttpStatusCode.OK, "{\"name\":\"Raven Wing\"}"),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    },
                root,
                () => now
            );

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            Assert.Equal(91, Assert.Single(snapshot.CommanderReputation!).Score);
            Assert.Equal(now.AddMinutes(-16), snapshot.CommanderReputationFetchedAt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NoCarrierResponseRetainsIndependentCommanderReputation()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-carrier-removed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            const string profile = "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}";
            var cache = new FrontierProfileCacheStore(Path.Combine(root, "cache.json"));
            await cache.SaveAsync(
                FrontierCapiSnapshotParser.Parse(
                    profile,
                    "{\"name\":{\"callsign\":\"RAV-001\"},\"reputation\":[{\"majorFaction\":\"federation\",\"score\":91}]}",
                    now.AddMinutes(-16)
                )
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            using var service = new FrontierAccountService(
                new HttpClient(
                    new StubHandler(request =>
                        request.RequestUri!.AbsolutePath == "/profile"
                            ? Json(HttpStatusCode.OK, profile)
                            : Json(HttpStatusCode.NoContent, string.Empty)
                    )
                ),
                store,
                cache,
                new FrontierAccountServiceOptions(
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );
            service.SetActiveCommander("F123", "Fenris");

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            Assert.Null(snapshot.Carrier);
            Assert.Equal(91, Assert.Single(snapshot.CommanderReputation!).Score);
            Assert.Equal(now.AddMinutes(-16), snapshot.CommanderReputationFetchedAt);
            Assert.Empty(snapshot.CarrierEndpointData!);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MalformedCarrierDoesNotDiscardValidProfile()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-carrier-invalid-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            using FrontierAccountService service = CreateService(
                store,
                request =>
                    request.RequestUri!.AbsolutePath switch
                    {
                        "/profile" => Json(
                            HttpStatusCode.OK,
                            "{\"commander\":{\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}"
                        ),
                        "/fleetcarrier" => Json(HttpStatusCode.OK, "{not-json"),
                        _ => Json(HttpStatusCode.NoContent, string.Empty),
                    },
                root,
                () => now
            );

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            Assert.Equal("Fenris", snapshot.CommanderName);
            Assert.Null(snapshot.Carrier);
            Assert.Contains("could not be read", snapshot.CarrierError);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FailedRefreshAttemptIsAlsoThrottled()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-failed-refresh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-29T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            var requests = new List<string>();
            using FrontierAccountService service = CreateService(
                store,
                request =>
                {
                    requests.Add(request.RequestUri!.AbsolutePath);
                    return Json(HttpStatusCode.InternalServerError, "{\"message\":\"try later\"}");
                },
                root,
                () => now
            );

            await Assert.ThrowsAsync<HttpRequestException>(() => service.RefreshAsync());
            Assert.Equal(now, store.Document.LastCapiAttemptAt);

            await Assert.ThrowsAsync<FrontierRefreshCooldownException>(() => service.RefreshAsync());
            Assert.Equal(["/profile", "/2.0/website/user/commanders"], requests);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SwitchingCommanderUsesIndependentCredentialsAndCaches()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-multi-account-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-30T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore
            {
                Document = new FrontierCredentialDocument
                {
                    Accounts = new Dictionary<string, FrontierAccountCredential>
                    {
                        ["F123"] = ScopedCredential("access-a", now),
                        ["F456"] = ScopedCredential("access-b", now),
                    },
                },
            };
            var requestedTokens = new List<string>();
            using var service = new FrontierAccountService(
                new HttpClient(
                    new StubHandler(request =>
                    {
                        string token = request.Headers.Authorization?.Parameter ?? string.Empty;
                        requestedTokens.Add(token);
                        now = now.AddSeconds(1);
                        if (request.RequestUri!.AbsolutePath != "/profile")
                        {
                            return Json(HttpStatusCode.NoContent, string.Empty);
                        }

                        return token == "access-a"
                            ? Json(
                                HttpStatusCode.OK,
                                "{\"commander\":{\"id\":739749,\"name\":\"Fenris\",\"credits\":100,\"rank\":{}},\"ships\":[]}"
                            )
                            : Json(
                                HttpStatusCode.OK,
                                "{\"commander\":{\"id\":831234,\"name\":\"Second\",\"credits\":200,\"rank\":{}},\"ships\":[]}"
                            );
                    })
                ),
                store,
                frontierId => new FrontierProfileCacheStore(Path.Combine(root, frontierId + ".json")),
                new FrontierAccountServiceOptions(
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );

            service.SetActiveCommander("F123", "Fenris");
            FrontierAccountSnapshot first = await service.RefreshAsync();
            service.SetActiveCommander("F456", "Second");
            FrontierAccountSnapshot second = await service.RefreshAsync();

            Assert.Equal("Fenris", first.CommanderName);
            Assert.Equal(100, first.Credits);
            Assert.Equal("Second", second.CommanderName);
            Assert.Equal(200, second.Credits);
            Assert.Contains("access-a", requestedTokens);
            Assert.Contains("access-b", requestedTokens);

            service.SetActiveCommander("F123", "Fenris");
            FrontierAccountState firstState = await service.GetStateAsync();
            service.SetActiveCommander("F456", "Second");
            FrontierAccountState secondState = await service.GetStateAsync();
            Assert.Equal("Fenris", firstState.Snapshot!.CommanderName);
            Assert.Equal("Second", secondState.Snapshot!.CommanderName);
            Assert.True(File.Exists(Path.Combine(root, "F123.json")));
            Assert.True(File.Exists(Path.Combine(root, "F456.json")));

            IReadOnlyList<FrontierLinkedCommander> linkedCommanders = await service.GetLinkedCommandersAsync();
            Assert.Collection(
                linkedCommanders,
                commander =>
                {
                    Assert.Equal("F123", commander.FrontierId);
                    Assert.Equal("Fenris", commander.CommanderName);
                },
                commander =>
                {
                    Assert.Equal("F456", commander.FrontierId);
                    Assert.Equal("Second", commander.CommanderName);
                }
            );
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task JournalFidAndCapiCommanderIdAreIndependentIdentifiers()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-id-domains-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-30T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore
            {
                Document = new FrontierCredentialDocument
                {
                    Accounts = new Dictionary<string, FrontierAccountCredential>
                    {
                        ["F472567"] = ScopedCredential("access", now),
                    },
                },
            };
            using var service = new FrontierAccountService(
                new HttpClient(
                    new StubHandler(request =>
                        request.RequestUri!.AbsolutePath == "/profile"
                            ? Json(
                                HttpStatusCode.OK,
                                "{\"commander\":{\"id\":739749,\"name\":\"Fenris Nihilus\",\"rank\":{}},\"ships\":[]}"
                            )
                            : Json(HttpStatusCode.NoContent, string.Empty)
                    )
                ),
                store,
                frontierId => new FrontierProfileCacheStore(Path.Combine(root, frontierId + ".json")),
                new FrontierAccountServiceOptions(
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );
            service.SetActiveCommander("F472567", "Fenris Nihilus");

            FrontierAccountSnapshot snapshot = await service.RefreshAsync();

            Assert.Equal(739749, snapshot.CommanderId);
            Assert.True(store.Document.Accounts.ContainsKey("F472567"));
            Assert.False(store.Document.Accounts.ContainsKey("F739749"));
            Assert.True(File.Exists(Path.Combine(root, "F472567.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MiskeyedCapiIdAliasIsRemovedWithoutMergingAnotherCommander()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-capi-alias-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-30T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore
            {
                Document = new FrontierCredentialDocument
                {
                    Accounts = new Dictionary<string, FrontierAccountCredential>
                    {
                        ["F472567"] = ScopedCredential("correct", now),
                        ["F739749"] = ScopedCredential("alias", now),
                        ["F831234"] = ScopedCredential("second", now),
                    },
                },
            };
            var activeCache = new FrontierProfileCacheStore(Path.Combine(root, "F472567.json"));
            var aliasCache = new FrontierProfileCacheStore(Path.Combine(root, "F739749.json"));
            var secondCache = new FrontierProfileCacheStore(Path.Combine(root, "F831234.json"));
            await activeCache.SaveAsync(
                FrontierCapiSnapshotParser.Parse(
                    "{\"commander\":{\"id\":739749,\"name\":\"Fenris Nihilus\",\"rank\":{}},\"ships\":[]}",
                    null,
                    now.AddMinutes(-5)
                )
            );
            await aliasCache.SaveAsync(
                FrontierCapiSnapshotParser.Parse(
                    "{\"commander\":{\"id\":739749,\"name\":\"Fenris Nihilus\",\"credits\":42,\"rank\":{}},\"ships\":[]}",
                    null,
                    now
                )
            );
            await secondCache.SaveAsync(
                FrontierCapiSnapshotParser.Parse(
                    "{\"commander\":{\"id\":831234,\"name\":\"Second\",\"rank\":{}},\"ships\":[]}",
                    null,
                    now
                )
            );
            using var service = new FrontierAccountService(
                new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "{}"))),
                store,
                frontierId => new FrontierProfileCacheStore(Path.Combine(root, frontierId + ".json")),
                new FrontierAccountServiceOptions(
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );
            service.SetActiveCommander("F472567", "Fenris Nihilus");

            IReadOnlyList<FrontierLinkedCommander> linked = await service.GetLinkedCommandersAsync();

            Assert.Collection(
                linked,
                commander =>
                {
                    Assert.Equal("F472567", commander.FrontierId);
                    Assert.Equal("Fenris Nihilus", commander.CommanderName);
                },
                commander =>
                {
                    Assert.Equal("F831234", commander.FrontierId);
                    Assert.Equal("Second", commander.CommanderName);
                }
            );
            Assert.Equal("correct", store.Document.Accounts["F472567"].AccessToken);
            Assert.False(store.Document.Accounts.ContainsKey("F739749"));
            Assert.True(store.Document.Accounts.ContainsKey("F831234"));
            Assert.False(File.Exists(Path.Combine(root, "F739749.json")));
            Assert.Equal(42, (await activeCache.LoadAsync())!.Credits);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task BlankCommanderNameDoesNotMatchOrMigrateMiskeyedAlias()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-blank-name-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-30T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(
                "{\"commander\":{\"id\":739749,\"name\":\"Fenris Nihilus\",\"rank\":{}},\"ships\":[]}",
                null,
                now
            );
            FrontierCommanderIdentity identity = FrontierCommanderIdentity.Create("F472567", null)!;
            Assert.False(identity.Matches(snapshot));

            var store = new MemoryCredentialStore
            {
                Document = new FrontierCredentialDocument
                {
                    Accounts = new Dictionary<string, FrontierAccountCredential>
                    {
                        ["F739749"] = ScopedCredential("alias", now),
                    },
                },
            };
            await new FrontierProfileCacheStore(Path.Combine(root, "F739749.json")).SaveAsync(snapshot);
            using var service = new FrontierAccountService(
                new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "{}"))),
                store,
                frontierId => new FrontierProfileCacheStore(Path.Combine(root, frontierId + ".json")),
                new FrontierAccountServiceOptions(
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );
            service.SetActiveCommander("F472567", null);

            IReadOnlyList<FrontierLinkedCommander> linked = await service.GetLinkedCommandersAsync();

            FrontierLinkedCommander commander = Assert.Single(linked);
            Assert.Equal("F739749", commander.FrontierId);
            Assert.True(store.Document.Accounts.ContainsKey("F739749"));
            Assert.False(store.Document.Accounts.ContainsKey("F472567"));
            Assert.True(File.Exists(Path.Combine(root, "F739749.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task BlankCommanderNameDoesNotDeleteScopedCache()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-blank-name-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-30T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore
            {
                Document = new FrontierCredentialDocument
                {
                    Accounts = new Dictionary<string, FrontierAccountCredential>
                    {
                        ["F472567"] = ScopedCredential("correct", now),
                    },
                },
            };
            string cachePath = Path.Combine(root, "F472567.json");
            await new FrontierProfileCacheStore(cachePath).SaveAsync(
                FrontierCapiSnapshotParser.Parse(
                    "{\"commander\":{\"id\":739749,\"name\":\"Fenris Nihilus\",\"rank\":{}},\"ships\":[]}",
                    null,
                    now
                )
            );
            using var service = new FrontierAccountService(
                new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "{}"))),
                store,
                frontierId => new FrontierProfileCacheStore(Path.Combine(root, frontierId + ".json")),
                new FrontierAccountServiceOptions(
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );
            service.SetActiveCommander("F472567", null);

            FrontierAccountState state = await service.GetStateAsync();

            Assert.True(state.IsLinked);
            Assert.Null(state.Snapshot);
            Assert.True(File.Exists(cachePath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MiskeyedCapiIdCredentialMovesToJournalFidWhenItIsTheOnlyCopy()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-capi-alias-move-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-30T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var store = new MemoryCredentialStore
            {
                Document = new FrontierCredentialDocument
                {
                    Accounts = new Dictionary<string, FrontierAccountCredential>
                    {
                        ["F739749"] = ScopedCredential("alias", now),
                    },
                },
            };
            await new FrontierProfileCacheStore(Path.Combine(root, "F739749.json")).SaveAsync(
                FrontierCapiSnapshotParser.Parse(
                    "{\"commander\":{\"id\":739749,\"name\":\"Fenris Nihilus\",\"rank\":{}},\"ships\":[]}",
                    null,
                    now
                )
            );
            using var service = new FrontierAccountService(
                new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "{}"))),
                store,
                frontierId => new FrontierProfileCacheStore(Path.Combine(root, frontierId + ".json")),
                new FrontierAccountServiceOptions(
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );
            service.SetActiveCommander("F472567", "Fenris Nihilus");

            FrontierAccountState state = await service.GetStateAsync();

            Assert.True(state.IsLinked);
            Assert.Equal("Fenris Nihilus", state.Snapshot!.CommanderName);
            Assert.Equal("alias", store.Document.Accounts["F472567"].AccessToken);
            Assert.False(store.Document.Accounts.ContainsKey("F739749"));
            Assert.True(File.Exists(Path.Combine(root, "F472567.json")));
            Assert.False(File.Exists(Path.Combine(root, "F739749.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MismatchedOAuthIsRejectedWithoutReplacingAnotherCommander()
    {
        var now = DateTimeOffset.Parse(
            "2026-07-30T12:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                Accounts = new Dictionary<string, FrontierAccountCredential>
                {
                    ["F123"] = ScopedCredential("existing-a", now),
                },
                PendingAuthorization = new FrontierPendingAuthorization("state-b", "verifier-b", now, "F456", "Second"),
            },
        };
        using FrontierAccountService service = CreateService(
            store,
            request =>
                request.RequestUri!.AbsolutePath == "/token"
                    ? Json(
                        HttpStatusCode.OK,
                        "{\"access_token\":\"wrong-account\",\"refresh_token\":\"wrong-refresh\",\"token_type\":\"Bearer\",\"expires_in\":14400}"
                    )
                    : Json(
                        HttpStatusCode.OK,
                        "{\"commander\":{\"id\":123,\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}"
                    ),
            now: () => now
        );

        await service.HandleCallbackAsync(new FrontierOAuthCallback("code-b", "state-b", string.Empty, string.Empty));
        service.SetActiveCommander("F456", "Second");

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RefreshAsync()
        );

        Assert.Contains("active journal", error.Message);
        Assert.True(store.Document.Accounts.ContainsKey("F123"));
        Assert.False(store.Document.Accounts.ContainsKey("F456"));
        Assert.Equal("existing-a", store.Document.Accounts["F123"].AccessToken);
    }

    [Fact]
    public async Task UnlinkRemovesOnlyTheActiveCommander()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var store = new MemoryCredentialStore
        {
            Document = new FrontierCredentialDocument
            {
                Accounts = new Dictionary<string, FrontierAccountCredential>
                {
                    ["F123"] = ScopedCredential("access-a", now),
                    ["F456"] = ScopedCredential("access-b", now),
                },
            },
        };
        using FrontierAccountService service = CreateService(store, _ => Json(HttpStatusCode.OK, "{}"));
        service.SetActiveCommander("F456", "Second");

        await service.UnlinkAsync();

        Assert.True(store.Document.Accounts.ContainsKey("F123"));
        Assert.False(store.Document.Accounts.ContainsKey("F456"));
    }

    [Fact]
    public async Task LegacySingleAccountAuthorizationMigratesToVerifiedFid()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-legacy-migration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse(
                "2026-07-30T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            );
            var legacyCache = new FrontierProfileCacheStore(Path.Combine(root, "frontier-profile-cache.json"));
            FrontierAccountSnapshot snapshot = FrontierCapiSnapshotParser.Parse(
                "{\"commander\":{\"id\":739749,\"name\":\"Fenris\",\"rank\":{}},\"ships\":[]}",
                null,
                now
            );
            await legacyCache.SaveAsync(snapshot);
            var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
            using var service = new FrontierAccountService(
                new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "{}"))),
                store,
                frontierId => new FrontierProfileCacheStore(
                    Path.Combine(root, "frontier-profile-cache", frontierId + ".json")
                ),
                new FrontierAccountServiceOptions(
                    LegacyCache: legacyCache,
                    UtcNow: () => now,
                    OpenBrowser: (_, _) => Task.CompletedTask,
                    RegisterProtocol: _ => Task.CompletedTask,
                    DelayAsync: (_, _) => Task.CompletedTask
                )
            );
            service.SetActiveCommander("F123", "Fenris");

            FrontierAccountState state = await service.GetStateAsync();

            Assert.True(state.IsLinked);
            Assert.Equal("Fenris", state.Snapshot!.CommanderName);
            Assert.False(store.Document.IsLinked);
            Assert.True(store.Document.Accounts.ContainsKey("F123"));
            Assert.False(File.Exists(Path.Combine(root, "frontier-profile-cache.json")));
            Assert.True(File.Exists(Path.Combine(root, "frontier-profile-cache", "F123.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefreshLeaseSerializesIndependentServiceInstances()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-refresh-lease-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string cachePath = Path.Combine(root, "cache.json");
            var firstStore = new FrontierProfileCacheStore(cachePath);
            var secondStore = new FrontierProfileCacheStore(cachePath);
            await using (await firstStore.AcquireRefreshLeaseAsync())
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    secondStore.AcquireRefreshLeaseAsync(timeout.Token)
                );
            }

            await using IAsyncDisposable secondLease = await secondStore.AcquireRefreshLeaseAsync();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UnlinkClearsCredentialsAndCachedProfile()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-unlink-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var store = new MemoryCredentialStore { Document = LinkedCredential(DateTimeOffset.UtcNow) };
            string cachePath = Path.Combine(root, "frontier-profile-cache.json");
            await File.WriteAllTextAsync(cachePath, "{}");
            using var service = new FrontierAccountService(
                new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "{}"))),
                store,
                new FrontierProfileCacheStore(cachePath)
            );
            service.SetActiveCommander("F123", "Fenris");

            await service.UnlinkAsync();

            Assert.Null(store.Document);
            Assert.False(File.Exists(cachePath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WindowsCredentialStoreEncryptsTokensAtRest()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-credential-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            IFrontierCredentialStore store = FrontierCredentialStore.CreateCurrent(root);
            FrontierAccountCredential account = ScopedCredential("plain-access-token", DateTimeOffset.UtcNow) with
            {
                RefreshToken = "plain-refresh-token",
            };
            var document = new FrontierCredentialDocument
            {
                Accounts = new Dictionary<string, FrontierAccountCredential> { ["F123"] = account },
            };

            await store.SaveAsync(document);

            byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(root, "frontier-auth.dat"));
            string persistedText = Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain(account.AccessToken, persistedText);
            Assert.DoesNotContain(account.RefreshToken, persistedText);
            Assert.Equal(account.AccessToken, (await store.LoadAsync())!.Accounts["F123"].AccessToken);

            await store.ClearAsync();
            Assert.Null(await store.LoadAsync());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<FrontierPendingAuthorization> WaitForCommanderPendingAsync(
        LinuxSecretServiceFrontierCredentialStore store,
        Task connect,
        string frontierId
    )
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (connect.IsCompleted)
            {
                await connect;
                throw new InvalidOperationException(
                    "Frontier connect finished before its pending authorization was visible."
                );
            }

            FrontierCredentialDocument? document = await store.LoadAsync();
            FrontierPendingAuthorization? pending = document?.PendingAuthorizations.Values.FirstOrDefault(candidate =>
                string.Equals(candidate.FrontierId, frontierId, StringComparison.OrdinalIgnoreCase)
            );
            if (pending is not null)
            {
                return pending;
            }

            await Task.Delay(20);
        }

        if (connect.IsCompleted)
        {
            await connect;
        }

        throw new InvalidOperationException($"No pending Frontier authorization for {frontierId} became visible.");
    }

    /// <summary>Emulates stale Secret Service lookup ordering with atomic snapshots during concurrent account updates.</summary>
    private static string StaleKeyringSecretToolScript(string storagePath)
    {
        string root = storagePath
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal);
        return """
            #!/usr/bin/env python3
            import json, sys, time, pathlib
            root = pathlib.Path('__ROOT__')
            root.mkdir(parents=True, exist_ok=True)
            index = root / "items.json"
            cmd = sys.argv[1]
            args = sys.argv[2:]
            attrs = {}
            i = 0
            while i < len(args):
                arg = args[i]
                if arg.startswith("--"):
                    i += 1
                    continue
                if i + 1 >= len(args):
                    break
                attrs[arg] = args[i + 1]
                i += 2

            def load():
                if not index.exists():
                    return []
                return json.loads(index.read_text() or "[]")

            def save(items):
                # Simulate a slow write without exposing a partial keyring snapshot.
                pending = index.with_suffix(".tmp")
                pending.write_text(json.dumps(items))
                time.sleep(0.1)
                pending.replace(index)

            def matches(item):
                have = item["attrs"]
                return all(have.get(key) == value for key, value in attrs.items())

            items = load()
            if cmd == "store":
                items.append({"attrs": attrs, "secret": sys.stdin.read(), "modified": time.time()})
                save(items)
                sys.exit(0)
            found = [item for item in items if matches(item)]
            found.sort(key=lambda item: item["modified"])
            if cmd == "lookup":
                if not found:
                    sys.exit(1)
                sys.stdout.write(found[0]["secret"])
                sys.exit(0)
            if cmd == "search":
                for number, item in enumerate(found, 1):
                    modified = time.strftime("%Y-%m-%d %H:%M:%S", time.gmtime(item["modified"]))
                    sys.stdout.write(
                        f"[/{number}]\nlabel = test\nsecret = {item['secret']}\ncreated = {modified}\nmodified = {modified}\nschema = org.freedesktop.Secret.Generic\n"
                    )
                sys.exit(0)
            if cmd == "clear":
                if not found:
                    sys.exit(1)
                save([item for item in items if not matches(item)])
                sys.exit(0)
            sys.exit(2)
            """.Replace("__ROOT__", root, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CapiRequestsEnforceMinimumRequestSpacingDelay()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        var store = new MemoryCredentialStore { Document = LinkedCredential(now) };
        var delays = new List<TimeSpan>();
        using FrontierAccountService service = CreateService(
            store,
            request =>
                request.RequestUri!.AbsolutePath == "/profile"
                    ? Json(
                        HttpStatusCode.OK,
                        "{\"commander\":{\"id\":123,\"name\":\"Fenris\",\"credits\":42,\"rank\":{}},\"ships\":[]}"
                    )
                    : Json(HttpStatusCode.NoContent, string.Empty),
            now: () => now,
            delayAsync: (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            }
        );

        _ = await service.RefreshAsync();

        Assert.NotEmpty(delays);
        Assert.All(delays, delay => Assert.Equal(TimeSpan.FromMilliseconds(650), delay));
    }

    private static FrontierAccountService CreateService(
        IFrontierCredentialStore store,
        Func<HttpRequestMessage, HttpResponseMessage> response,
        string? root = null,
        Func<DateTimeOffset>? now = null,
        IInaraCommunityGoalClient? inaraCommunityGoals = null,
        Func<Uri, CancellationToken, Task>? openBrowser = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null
    )
    {
        string cachePath = root is null
            ? Path.Combine(Path.GetTempPath(), $"SrvSurvey-frontier-cache-{Guid.NewGuid():N}.json")
            : Path.Combine(root, "cache.json");
        if (root is not null)
        {
            Directory.CreateDirectory(root);
        }

        var service = new FrontierAccountService(
            new HttpClient(new StubHandler(response)),
            store,
            new FrontierProfileCacheStore(cachePath),
            new FrontierAccountServiceOptions(
                UtcNow: now,
                OpenBrowser: openBrowser ?? ((_, _) => Task.CompletedTask),
                RegisterProtocol: _ => Task.CompletedTask,
                InaraCommunityGoals: inaraCommunityGoals,
                DelayAsync: delayAsync ?? ((_, _) => Task.CompletedTask)
            )
        );
        service.SetActiveCommander("F123", "Fenris");
        return service;
    }

    private static FrontierCredentialDocument LinkedCredential(DateTimeOffset now)
    {
        return new FrontierCredentialDocument
        {
            AccessToken = "access",
            RefreshToken = "refresh",
            TokenType = "Bearer",
            ExpiresAt = now.AddHours(1),
            AuthorizedAt = now,
        };
    }

    private static FrontierAccountCredential ScopedCredential(string accessToken, DateTimeOffset now) =>
        new()
        {
            AccessToken = accessToken,
            RefreshToken = accessToken + "-refresh",
            TokenType = "Bearer",
            ExpiresAt = now.AddHours(1),
            AuthorizedAt = now,
        };

    private static HttpResponseMessage Json(HttpStatusCode status, string content)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json"),
        };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            return Task.FromResult(response(request));
        }
    }

    private sealed class StubInaraCommunityGoalClient(InaraCommunityGoalsResult result) : IInaraCommunityGoalClient
    {
        public int RequestCount { get; private set; }

        public Task<InaraCommunityGoalsResult> GetRecentAsync(CancellationToken cancellationToken = default)
        {
            RequestCount++;
            return Task.FromResult(result);
        }
    }

    private sealed class FileCredentialStore(string path) : EncryptedFileFrontierCredentialStore(path)
    {
        /// <summary>Fails every load until the next save replaces the file.</summary>
        public Exception? DecryptError { get; set; }

        protected override Task<byte[]> EncryptAsync(byte[] plaintext, CancellationToken cancellationToken)
        {
            DecryptError = null;
            return Task.FromResult(plaintext);
        }

        protected override Task<byte[]> DecryptAsync(byte[] encrypted, CancellationToken cancellationToken) =>
            DecryptError is null ? Task.FromResult(encrypted) : Task.FromException<byte[]>(DecryptError);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1001:Types that own disposable fields should be disposable",
        Justification = "The test double and its gate live for the duration of each test."
    )]
    private sealed class MemoryCredentialStore : IFrontierCredentialStore
    {
        private readonly SemaphoreSlim gate = new(1, 1);

        public FrontierCredentialDocument? Document { get; set; }

        public Exception? LoadError { get; init; }

        public Task<FrontierCredentialDocument?> LoadAsync(CancellationToken cancellationToken = default)
        {
            return LoadError is null
                ? Task.FromResult(Document)
                : Task.FromException<FrontierCredentialDocument?>(LoadError);
        }

        public Task SaveAsync(FrontierCredentialDocument document, CancellationToken cancellationToken = default)
        {
            Document = document;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Document = null;
            return Task.CompletedTask;
        }

        public async Task<IAsyncDisposable> AcquireLeaseAsync(CancellationToken cancellationToken = default)
        {
            await gate.WaitAsync(cancellationToken);
            return new MemoryLease(gate);
        }

        private sealed class MemoryLease(SemaphoreSlim gate) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                gate.Release();
                return ValueTask.CompletedTask;
            }
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task ProfileAuthorizationRetryUsesTheSuccessfulRequestsStartTime(HttpStatusCode challenge)
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-retry-{Guid.NewGuid():N}");
        DateTimeOffset at = DateTimeOffset.UnixEpoch;
        var store = new MemoryCredentialStore { Document = LinkedCredential(at) };
        var attempts = new List<DateTimeOffset>();
        try
        {
            using FrontierAccountService service = CreateService(
                store,
                request =>
                {
                    string path = request.RequestUri!.AbsolutePath;
                    DateTimeOffset started = at;
                    at = at.AddSeconds(1);
                    if (path == "/profile")
                    {
                        attempts.Add(started);
                        return attempts.Count == 1
                            ? Json(challenge, "")
                            : Json(HttpStatusCode.OK, """{"commander":{"name":"Fenris"}}""");
                    }
                    return path == "/token"
                        ? Json(
                            HttpStatusCode.OK,
                            """{"access_token":"retry-access","refresh_token":"retry-refresh","token_type":"Bearer","expires_in":14400}"""
                        )
                        : Json(HttpStatusCode.NoContent, "");
                },
                root,
                () => at
            );
            FrontierAccountSnapshot snapshot = await service.RefreshAsync();
            Assert.Equal(2, attempts.Count);
            Assert.True(attempts[1] > attempts[0]);
            Assert.Equal(attempts[1], snapshot.FetchedAt);
            Assert.Equal("retry-access", store.Document.Accounts["F123"].AccessToken);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
