using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Network;
using Xunit;

namespace SrvSurvey.Core.Tests.Network;

public sealed class EddnTransportTests
{
    [Fact]
    public async Task UploadUsesGzipExactHttp11NoAuthenticationAndLiveSchema()
    {
        RecordedRequest? recorded = null;
        EddnTransport transport = createTransport(async request =>
        {
            recorded = await record(request);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        EddnUploadResult result = await transport.upload(
            message(),
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            header()
        );

        Assert.True(result.isSuccess);
        Assert.False(result.useTestSchemas);
        Assert.NotNull(recorded);
        Assert.Equal("https://live.example.test/upload/", recorded.uri.ToString());
        Assert.Equal(HttpVersion.Version11, recorded.version);
        Assert.Equal(HttpVersionPolicy.RequestVersionExact, recorded.versionPolicy);
        Assert.Equal(HttpMethod.Post, recorded.method);
        Assert.StartsWith("application/json", recorded.contentType);
        Assert.Equal("gzip", recorded.contentEncoding);
        Assert.Null(recorded.authorization);

        var payload = JObject.Parse(recorded.content);
        Assert.Equal("https://eddn.edcd.io/schemas/dockinggranted/1", payload.Value<string>("$schemaRef"));
        JObject payloadHeader = Assert.IsType<JObject>(payload["header"]);
        Assert.Equal("Test Cmdr", payloadHeader.Value<string>("uploaderID"));
        Assert.Equal("4.1.2.3", payloadHeader.Value<string>("gameversion"));
        Assert.Equal("r123/r0 ", payloadHeader.Value<string>("gamebuild"));
        Assert.Null(payloadHeader["gameVersion"]);
    }

    [Fact]
    public async Task ExistingTestSuffixIsRemovedForLiveSchemas()
    {
        RecordedRequest? recorded = null;
        EddnTransport transport = createTransport(async request =>
        {
            recorded = await record(request);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        EddnUploadResult result = await transport.upload(
            message(),
            "https://eddn.edcd.io/schemas/dockinggranted/1/test/test",
            header()
        );

        Assert.True(result.isSuccess);
        Assert.False(result.useTestSchemas);
        Assert.NotNull(recorded);
        Assert.Equal("https://live.example.test/upload/", recorded.uri.ToString());
        Assert.Equal(
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            JObject.Parse(recorded.content).Value<string>("$schemaRef")
        );
    }

    [Fact]
    public async Task OversizedUncompressedPayloadIsSkippedWithoutARequest()
    {
        int calls = 0;
        EddnTransport transport = createTransport(request =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        JObject oversized = message();
        oversized["detail"] = new string('x', EddnTransport.MaximumUncompressedPayloadBytes);

        EddnUploadResult result = await transport.upload(
            oversized,
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            header()
        );

        Assert.Equal(0, calls);
        Assert.False(result.isSuccess);
        Assert.Null(result.statusCode);
        Assert.Contains("uncompressed", result.skipReason);
    }

    [Fact]
    public async Task OversizedCompressedPayloadIsSkippedWithoutARequest()
    {
        int calls = 0;
        EddnTransport transport = createTransport(request =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        JObject oversized = message();
        oversized["detail"] = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(EddnTransport.MaximumPayloadBytes + 64_000)
        );

        EddnUploadResult result = await transport.upload(
            oversized,
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            header()
        );

        Assert.Equal(0, calls);
        Assert.False(result.isSuccess);
        Assert.Null(result.statusCode);
        Assert.Contains("compressed", result.skipReason);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, false)]
    [InlineData(HttpStatusCode.UpgradeRequired, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    public async Task RetryClassificationMatchesTheGatewayContract(HttpStatusCode statusCode, bool expectedRetryable)
    {
        EddnTransport transport = createTransport(_ => Task.FromResult(new HttpResponseMessage(statusCode)));

        EddnUploadResult result = await transport.upload(
            message(),
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            header()
        );

        Assert.Equal(expectedRetryable, result.isRetryable);
    }

    [Fact]
    public async Task FailureResponseDetailIsBounded()
    {
        EddnTransport transport = createTransport(_ =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(new string('x', 10_000)),
                }
            )
        );

        EddnUploadResult result = await transport.upload(
            message(),
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            header()
        );

        Assert.False(result.isSuccess);
        Assert.Equal(HttpStatusCode.BadRequest, result.statusCode);
        Assert.Equal(EddnTransport.MaximumResponseDetailBytes, result.responseDetail.Length);
    }

    [Theory]
    [InlineData("4.4.2.1 Beta 1", "r340000/r0 ")]
    [InlineData("4.4.2.1 Alpha", "r340000/r0 ")]
    [InlineData("4.4.2.1", "r340000 beta")]
    [InlineData("4.4.2.1", "r340000 alpha")]
    [InlineData("4.4.1.0", "r332668/r0 ")]
    public async Task BetaAndAlphaGameClientsAreSkippedWithoutSendingARequest(string gameVersion, string gameBuild)
    {
        int calls = 0;
        EddnTransport transport = createTransport(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        EddnUploadResult result = await transport.upload(
            message(),
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            new UploadPayloadHeader("Test Cmdr", gameVersion, gameBuild, "2.0.95.0")
        );

        Assert.Equal(0, calls);
        Assert.False(result.isSuccess);
        Assert.False(result.isRetryable);
        Assert.Contains("beta", result.skipReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LiveReusedBuildAndClientClassificationHelpersMatchEddnPolicy()
    {
        int calls = 0;
        EddnTransport transport = createTransport(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        EddnUploadResult result = await transport.upload(
            message(),
            "https://eddn.edcd.io/schemas/dockinggranted/1",
            new UploadPayloadHeader("Test Cmdr", "4.4.0.0", "r330116/r0 ", "2.0.95.0")
        );

        Assert.Equal(1, calls);
        Assert.True(result.isSuccess);
        Assert.False(EddnTransport.IsBetaOrAlphaGameClient(null, null));
        Assert.True(EddnTransport.IsLegacyGameClient("3.8.0.409"));
        Assert.True(EddnTransport.IsLegacyGameClient("CAPI-Legacy-3.8"));
        Assert.False(EddnTransport.IsLegacyGameClient("4.4.2.1"));
        Assert.False(EddnTransport.IsLegacyGameClient(" "));
        Assert.True(EddnTransport.IsTimelyStationSchema("https://eddn.edcd.io/schemas/commodity/3"));
        Assert.True(EddnTransport.IsTimelyStationSchema("https://eddn.edcd.io/schemas/outfitting/3"));
        Assert.False(EddnTransport.IsTimelyStationSchema("https://eddn.edcd.io/schemas/navroute/1"));
        Assert.False(EddnTransport.IsTimelyStationSchema(null));
    }

    internal static EddnTransport createTransport(Func<HttpRequestMessage, Task<HttpResponseMessage>> response)
    {
        return new EddnTransport(
            new HttpClient(new StubHandler(response)),
            new Uri("https://live.example.test/upload/")
        );
    }

    internal static UploadPayloadHeader header()
    {
        return new UploadPayloadHeader("Test Cmdr", "4.1.2.3", "r123/r0 ", "2.0.95.0");
    }

    internal static JObject message()
    {
        return JObject.Parse(
            """
            {"timestamp":"2026-07-28T12:00:00Z","event":"DockingGranted","MarketID":1,"StationName":"Test Port"}
            """
        );
    }

    private static async Task<RecordedRequest> record(HttpRequestMessage request)
    {
        byte[] compressed = await request.Content!.ReadAsByteArrayAsync();
        using var input = new MemoryStream(compressed);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return new RecordedRequest(
            request.Method,
            request.RequestUri!,
            request.Version,
            request.VersionPolicy,
            request.Content.Headers.ContentType?.ToString() ?? string.Empty,
            string.Join(',', request.Content.Headers.ContentEncoding),
            request.Headers.Authorization?.ToString(),
            await reader.ReadToEndAsync()
        );
    }

    private sealed record RecordedRequest(
        HttpMethod method,
        Uri uri,
        Version version,
        HttpVersionPolicy versionPolicy,
        string contentType,
        string contentEncoding,
        string? authorization,
        string content
    );

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            return response(request);
        }
    }
}
