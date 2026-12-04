using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SrvSurvey.Core.Network;

internal sealed class EddnTransport
{
    internal const int MaximumPayloadBytes = 1024 * 1024;
    internal const int MaximumUncompressedPayloadBytes = 10 * 1024 * 1024;
    internal const int MaximumResponseDetailBytes = 2048;
    internal const bool TestSchemasEnabled = false;
    internal static readonly TimeSpan TimelyStationMaxAge = TimeSpan.FromMinutes(55);

    private static readonly Uri defaultEndpoint = new("https://eddn.edcd.io:4430/upload/");
    private static readonly JsonSerializerSettings WireSerializerSettings = new()
    {
        Formatting = Formatting.None,
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
    };

    // Frontier's known unlabeled beta builds (from EliteDangerousCore / eddn-validator GEN-014B).
    // 4.4.0.0 r330116/r0 is intentionally excluded because Frontier reused it for a live release.
    private static readonly HashSet<(string Version, string Build)> KnownBetaBuilds =
    [
        BetaBuild(4, 4, 1, 0, "r332668/r0"),
        BetaBuild(4, 4, 0, 0, "r329880/r0"),
        BetaBuild(4, 3, 3, 0, "r327080/r0"),
        BetaBuild(4, 3, 1, 0, "r324270/r0"),
        BetaBuild(4, 3, 0, 0, "r321601/r0"),
        BetaBuild(4, 2, 1, 0, "r319022/r0"),
        BetaBuild(4, 1, 3, 0, "r316037/r0"),
        BetaBuild(4, 0, 0, 1903, "r308286/r0"),
    ];

    private static (string Version, string Build) BetaBuild(
        int major,
        int minor,
        int build,
        int revision,
        string gameBuild
    ) => ($"{major}.{minor}.{build}.{revision}", gameBuild);

    private static readonly HashSet<string> TimelyStationSchemas = new(StringComparer.Ordinal)
    {
        "https://eddn.edcd.io/schemas/commodity/3",
        "https://eddn.edcd.io/schemas/outfitting/2",
        "https://eddn.edcd.io/schemas/outfitting/3",
        "https://eddn.edcd.io/schemas/shipyard/2",
        "https://eddn.edcd.io/schemas/fcmaterials_journal/1",
    };

    private readonly HttpClient client;
    private readonly Uri endpoint;

    internal EddnTransport(HttpClient? client = null, Uri? endpoint = null, string? userAgent = null)
    {
        this.client = client ?? createClient(userAgent ?? "SrvSurvey");
        this.endpoint = endpoint ?? defaultEndpoint;
        validateEndpoint(this.endpoint);
    }

    /// <summary>Captures the upload header, payload, queue timing, and normalized schema for durable publication.</summary>
    internal static EddnQueuedMessage prepare(
        JObject message,
        string schemaRef,
        UploadPayloadHeader header,
        DateTimeOffset? capturedAt = null
    )
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaRef);
        ArgumentNullException.ThrowIfNull(header);

        schemaRef = NormalizeSchemaReference(schemaRef);

        DateTimeOffset created = capturedAt ?? DateTimeOffset.UtcNow;
        return new EddnQueuedMessage
        {
            id = Guid.NewGuid(),
            created = created,
            nextAttempt = created,
            useTestSchemas = TestSchemasEnabled,
            schemaRef = schemaRef,
            header = header.clone(),
            message = new JObject(message),
        };
    }

    internal static string NormalizeSchemaReference(string schemaRef)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaRef);
        while (schemaRef.EndsWith("/test", StringComparison.Ordinal))
        {
            schemaRef = schemaRef[..^"/test".Length];
        }

        return TestSchemasEnabled ? schemaRef + "/test" : schemaRef;
    }

    internal static bool IsBetaOrAlphaGameClient(string? gameVersion, string? gameBuild)
    {
        string version = gameVersion?.Trim() ?? string.Empty;
        string build = gameBuild?.Trim() ?? string.Empty;
        if (
            version.Contains("beta", StringComparison.OrdinalIgnoreCase)
            || version.Contains("alpha", StringComparison.OrdinalIgnoreCase)
            || build.Contains("beta", StringComparison.OrdinalIgnoreCase)
            || build.Contains("alpha", StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }

        return version.Length > 0 && build.Length > 0 && KnownBetaBuilds.Contains((version, build));
    }

    internal static bool IsLegacyGameClient(string? gameVersion)
    {
        if (string.IsNullOrWhiteSpace(gameVersion))
        {
            return false;
        }

        string trimmed = gameVersion.TrimStart();
        return trimmed.StartsWith("3.", StringComparison.Ordinal)
            || trimmed.StartsWith("CAPI-Legacy-", StringComparison.Ordinal);
    }

    internal static bool IsTimelyStationSchema(string? schemaRef) =>
        !string.IsNullOrWhiteSpace(schemaRef) && TimelyStationSchemas.Contains(schemaRef.Trim());

    internal async Task<EddnUploadResult> upload(
        JObject message,
        string schemaRef,
        UploadPayloadHeader header,
        CancellationToken cancellationToken = default
    )
    {
        return await upload(prepare(message, schemaRef, header), cancellationToken).ConfigureAwait(false);
    }

    internal async Task<EddnUploadResult> upload(
        EddnQueuedMessage queued,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(queued);
        queued.normalizeSchemaMode();

        if (IsBetaOrAlphaGameClient(queued.header.gameversion, queued.header.gamebuild))
        {
            return EddnUploadResult.skipped(
                queued.useTestSchemas,
                queued.schemaRef,
                "beta or alpha game client data is not uploaded to live EDDN"
            );
        }

        string payload = JsonConvert.SerializeObject(queued.toPayload(), WireSerializerSettings);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);
        if (payloadBytes.Length > MaximumUncompressedPayloadBytes)
        {
            return EddnUploadResult.skipped(
                queued.useTestSchemas,
                queued.schemaRef,
                $"the encoded message exceeded {MaximumUncompressedPayloadBytes:N0} uncompressed bytes"
            );
        }

        byte[] compressed = compress(payloadBytes);
        if (compressed.Length > MaximumPayloadBytes)
        {
            return EddnUploadResult.skipped(
                queued.useTestSchemas,
                queued.schemaRef,
                $"the compressed message exceeded {MaximumPayloadBytes:N0} bytes"
            );
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(compressed),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Content.Headers.ContentEncoding.Add("gzip");

        using HttpResponseMessage response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        string detail = response.IsSuccessStatusCode
            ? string.Empty
            : await readBoundedResponse(response.Content, cancellationToken).ConfigureAwait(false);

        return new EddnUploadResult(
            queued.useTestSchemas,
            queued.schemaRef,
            response.StatusCode,
            response.ReasonPhrase ?? string.Empty,
            detail,
            null
        );
    }

    private static byte[] compress(byte[] payload)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(payload);
        }

        return output.ToArray();
    }

    private static HttpClient createClient(string userAgent)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return client;
    }

    private static async Task<string> readBoundedResponse(HttpContent content, CancellationToken cancellationToken)
    {
        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        byte[] buffer = new byte[MaximumResponseDetailBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream
                .ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    private static void validateEndpoint(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The EDDN endpoint must be an absolute HTTPS URI.", nameof(endpoint));
        }
    }
}

internal sealed record EddnUploadResult(
    bool useTestSchemas,
    string schemaRef,
    HttpStatusCode? statusCode,
    string reasonPhrase,
    string responseDetail,
    string? skipReason
)
{
    internal bool isSuccess => statusCode is >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices;

    internal bool isRetryable =>
        skipReason == null
        && !isSuccess
        && statusCode
            is not (
                HttpStatusCode.BadRequest
                or HttpStatusCode.RequestEntityTooLarge
                or HttpStatusCode.UpgradeRequired
            );

    internal static EddnUploadResult skipped(bool useTestSchemas, string schemaRef, string reason)
    {
        return new EddnUploadResult(useTestSchemas, schemaRef, null, string.Empty, string.Empty, reason);
    }
}

internal sealed class EddnQueuedMessage
{
    public Guid id;

    /// <summary>Marks source-derived identifiers eligible for durable replay suppression.</summary>
    public bool replayProtected;

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Guid? contentIdentity;
    public DateTimeOffset created;
    public DateTimeOffset nextAttempt;
    public int attempts;
    public bool useTestSchemas;

    [JsonProperty("environment", NullValueHandling = NullValueHandling.Ignore)]
    public string? legacyEnvironment;
    public string schemaRef = string.Empty;
    public UploadPayloadHeader header = new();
    public JObject message = [];

    internal void normalizeSchemaMode()
    {
        if (!string.IsNullOrWhiteSpace(schemaRef))
        {
            schemaRef = EddnTransport.NormalizeSchemaReference(schemaRef);
        }

        useTestSchemas = EddnTransport.TestSchemasEnabled;
        legacyEnvironment = null;
    }

    internal JObject toPayload()
    {
        return new JObject
        {
            ["$schemaRef"] = schemaRef,
            ["header"] = JObject.FromObject(header),
            ["message"] = new JObject(message),
        };
    }
}

internal sealed class UploadPayloadHeader
{
    public string uploaderID = string.Empty;
    public string softwareName = "SrvSurvey-XP";
    public string softwareVersion = string.Empty;
    public string gameversion = string.Empty;
    public string gamebuild = string.Empty;

    public UploadPayloadHeader() { }

    internal UploadPayloadHeader(string uploaderID, string? gameVersion, string? gameBuild, string softwareVersion)
    {
        this.uploaderID = uploaderID;
        this.gameversion = gameVersion ?? string.Empty;
        this.gamebuild = gameBuild ?? string.Empty;
        this.softwareVersion = softwareVersion;
    }

    internal UploadPayloadHeader clone()
    {
        return new UploadPayloadHeader(uploaderID, gameversion, gamebuild, softwareVersion)
        {
            softwareName = softwareName,
        };
    }
}
