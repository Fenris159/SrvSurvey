using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Network;
using Xunit;

namespace SrvSurvey.Core.Tests.Network;

public sealed class EddnCompanionFileReaderTests
{
    [Fact]
    public async Task ReadsTheMatchingCurrentCompanionFile()
    {
        using var folder = new TemporaryFolder();
        await File.WriteAllTextAsync(
            Path.Combine(folder.path, "Market.json"),
            """
            {"timestamp":"2026-07-28T12:00:01Z","event":"Market","MarketID":42,"Items":[]}
            """
        );
        var notification = JObject.Parse(
            """
            {"timestamp":"2026-07-28T12:00:00Z","event":"Market","MarketID":42}
            """
        );

        EddnCompanionReadResult result = await EddnCompanionFileReader.read(
            folder.path,
            notification,
            retrySchedule: []
        );

        Assert.True(result.isSuccess, result.error);
        Assert.Equal(42, result.content!.Value<long>("MarketID"));
        Assert.Equal(JTokenType.String, result.content["timestamp"]!.Type);
        Assert.Equal("2026-07-28T12:00:01Z", result.content.Value<string>("timestamp"));
    }

    [Fact]
    public async Task HandlesNoMarketSentinelInvalidMarketIdAndMissingMarketIdWithoutThrowing()
    {
        using var folder = new TemporaryFolder();
        await File.WriteAllTextAsync(
            Path.Combine(folder.path, "Market.json"),
            """
            {"timestamp":"2026-07-28T12:00:01Z","event":"Market","MarketID":42,"Items":[]}
            """
        );
        var sentinelNotification = JObject.Parse(
            """
            {"timestamp":"2026-07-28T12:00:00Z","event":"Market","MarketID":18446744073709551615}
            """
        );

        EddnCompanionReadResult mismatch = await EddnCompanionFileReader.read(
            folder.path,
            sentinelNotification,
            retrySchedule: []
        );
        Assert.False(mismatch.isSuccess);
        Assert.Contains("MarketID", mismatch.error);

        await File.WriteAllTextAsync(
            Path.Combine(folder.path, "Market.json"),
            """
            {"timestamp":"2026-07-28T12:00:01Z","event":"Market","MarketID":18446744073709551615,"Items":[]}
            """
        );
        EddnCompanionReadResult sentinelMatch = await EddnCompanionFileReader.read(
            folder.path,
            sentinelNotification,
            retrySchedule: []
        );
        Assert.True(sentinelMatch.isSuccess, sentinelMatch.error);

        var invalidNotification = JObject.Parse(
            """
            {"timestamp":"2026-07-28T12:00:00Z","event":"Market","MarketID":"bad"}
            """
        );
        EddnCompanionReadResult invalid = await EddnCompanionFileReader.read(
            folder.path,
            invalidNotification,
            retrySchedule: []
        );
        Assert.False(invalid.isSuccess);
        Assert.Contains("MarketID", invalid.error);

        await File.WriteAllTextAsync(
            Path.Combine(folder.path, "NavRoute.json"),
            """
            {"timestamp":"2026-07-28T12:00:01Z","event":"NavRoute","Route":[]}
            """
        );
        var navNotification = JObject.Parse("""{"timestamp":"2026-07-28T12:00:00Z","event":"NavRoute"}""");
        EddnCompanionReadResult navResult = await EddnCompanionFileReader.read(
            folder.path,
            navNotification,
            retrySchedule: []
        );
        Assert.True(navResult.isSuccess, navResult.error);
    }

    [Theory]
    [InlineData(
        "{\"timestamp\":\"2026-07-28T12:00:01Z\",\"event\":\"Market\",\"MarketID\":99,\"Items\":[]}",
        "MarketID"
    )]
    [InlineData("{\"timestamp\":\"2026-07-28T11:59:59Z\",\"event\":\"Market\",\"MarketID\":42,\"Items\":[]}", "older")]
    [InlineData(
        "{\"timestamp\":\"2026-07-28T12:00:01Z\",\"event\":\"Shipyard\",\"MarketID\":42,\"Items\":[]}",
        "different event"
    )]
    public async Task RejectsAStaleOrMismatchedFile(string file, string expectedError)
    {
        using var folder = new TemporaryFolder();
        await File.WriteAllTextAsync(Path.Combine(folder.path, "Market.json"), file);
        var notification = JObject.Parse(
            """
            {"timestamp":"2026-07-28T12:00:00Z","event":"Market","MarketID":42}
            """
        );

        EddnCompanionReadResult result = await EddnCompanionFileReader.read(
            folder.path,
            notification,
            retrySchedule: []
        );

        Assert.False(result.isSuccess);
        Assert.Contains(expectedError, result.error);
    }

    [Fact]
    public async Task RejectsInvalidTimestampsAndStationNotificationsWithoutMarketId()
    {
        using var folder = new TemporaryFolder();
        await File.WriteAllTextAsync(
            Path.Combine(folder.path, "Market.json"),
            """{"timestamp":"not-a-dateZ","event":"Market","MarketID":42,"Items":[]}"""
        );
        var validNotification = JObject.Parse(
            """{"timestamp":"2026-07-28T12:00:00Z","event":"Market","MarketID":42}"""
        );
        EddnCompanionReadResult invalidFileTimestamp = await EddnCompanionFileReader.read(
            folder.path,
            validNotification,
            retrySchedule: []
        );
        Assert.False(invalidFileTimestamp.isSuccess);
        Assert.Contains("timestamp", invalidFileTimestamp.error);

        await File.WriteAllTextAsync(
            Path.Combine(folder.path, "Market.json"),
            """{"timestamp":"2026-07-28T12:00:01Z","event":"Market","MarketID":42,"Items":[]}"""
        );
        var invalidEventTimestamp = JObject.Parse("""{"timestamp":"not-a-dateZ","event":"Market","MarketID":42}""");
        EddnCompanionReadResult missingEventTime = await EddnCompanionFileReader.read(
            folder.path,
            invalidEventTimestamp,
            retrySchedule: []
        );
        Assert.False(missingEventTime.isSuccess);
        Assert.Contains("timestamp", missingEventTime.error);

        var missingMarketId = JObject.Parse("""{"timestamp":"2026-07-28T12:00:00Z","event":"Market"}""");
        EddnCompanionReadResult missingMarket = await EddnCompanionFileReader.read(
            folder.path,
            missingMarketId,
            retrySchedule: []
        );
        Assert.False(missingMarket.isSuccess);
        Assert.Contains("MarketID", missingMarket.error);

        await File.WriteAllTextAsync(
            Path.Combine(folder.path, "NavRoute.json"),
            """{"timestamp":"2026-07-28T12:05:00Z","event":"NavRoute","Route":[]}"""
        );
        var olderNavNotification = JObject.Parse("""{"timestamp":"2026-07-28T12:00:00Z","event":"NavRoute"}""");
        EddnCompanionReadResult tooNew = await EddnCompanionFileReader.read(
            folder.path,
            olderNavNotification,
            retrySchedule: []
        );
        Assert.False(tooNew.isSuccess);
        Assert.Contains("newer", tooNew.error);
    }

    private sealed class TemporaryFolder : IDisposable
    {
        internal readonly string path = Path.Combine(
            Path.GetTempPath(),
            "SrvSurvey-EddnTests-" + Guid.NewGuid().ToString("N")
        );

        internal TemporaryFolder()
        {
            Directory.CreateDirectory(path);
        }

        public void Dispose()
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }
}
