using Newtonsoft.Json.Linq;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Network;

namespace SrvSurvey.Core.Tests.Network;

public sealed class EddnSessionPublisherTests
{
    /// <summary>Revoked sidecar reads cannot publish after session end, even if sharing is reauthorized before they complete.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevokingCompanionAccessRejectsLateReadsWithoutDroppingJournalEvents(bool reauthorize)
    {
        var response = new TaskCompletionSource<EddnCompanionReadResult>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var sink = new RecordingSink();
        CancellationToken readToken = default;
        using EddnSessionPublisher session = CreateSession(
            sink,
            (_, _, token) =>
            {
                readToken = token;
                return response.Task;
            },
            journalDirectory: Path.GetTempPath()
        );
        session.SetEnabled(true);
        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-08-22T12:00:00Z","event":"Location","StarSystem":"Origin","SystemAddress":123,"StarPos":[1,2,3]}"""
                ),
                Event("""{"timestamp":"2026-08-22T12:00:01Z","event":"NavRoute"}""")
            ),
            CancellationToken.None
        );
        try
        {
            EddnApplyRequest end = Request(
                Event(
                    """{"timestamp":"2026-08-22T12:00:02Z","event":"FSDJump","StarSystem":"End","SystemAddress":124,"StarPos":[2,3,4]}"""
                )
            );
            session.Apply(
                new EddnApplyRequest
                {
                    JournalEvents = end.JournalEvents,
                    Enabled = true,
                    AllowPublishing = true,
                    AllowSharedData = false,
                    CommanderName = "Test Cmdr",
                    FrontierId = "F123",
                },
                CancellationToken.None
            );
            if (reauthorize)
            {
                session.Apply(Request(), CancellationToken.None);
            }
        }
        finally
        {
            // A reader that ignores cancellation must still fail the generation check before enqueueing.
            response.TrySetResult(
                new EddnCompanionReadResult(
                    JObject.Parse(
                        """{"timestamp":"2026-08-22T12:00:03Z","event":"NavRoute","Route":[{"StarSystem":"Foreign","SystemAddress":999,"StarPos":[9,9,9]}]}"""
                    ),
                    null
                )
            );
            await session.WaitForCompanionReadsAsync();
        }

        Assert.DoesNotContain(sink.Messages, item => item.Prepared.eventName == "NavRoute");
        Assert.True(readToken.IsCancellationRequested);
        Assert.Contains(sink.Messages, item => item.Prepared.eventName == "FSDJump");
    }

    [Fact]
    public async Task DisablingSessionCancelsAnActiveCompanionRead()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new RecordingSink();
        using EddnSessionPublisher session = CreateSession(
            sink,
            async (_, _, cancellationToken) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }

                return new EddnCompanionReadResult(null, "unreachable");
            },
            journalDirectory: Path.GetTempPath()
        );
        session.SetEnabled(true);
        session.SetEnabled(true);

        session.Apply(
            Request(Event("""{"timestamp":"2026-08-22T12:00:00Z","event":"Market","MarketID":42}""")),
            CancellationToken.None
        );
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        session.SetEnabled(false);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await session.WaitForCompanionReadsAsync();

        Assert.Empty(sink.Messages);
    }

    [Fact]
    public async Task InvalidInputAndMissingCompanionDataFailWithinTheSession()
    {
        var logs = new List<string>();
        var sink = new RecordingSink();
        using EddnSessionPublisher session = CreateSession(
            sink,
            (_, _, _) => Task.FromResult(new EddnCompanionReadResult(null, "file unavailable")),
            logs.Add
        );
        session.SetEnabled(true);
        session.SetSuspended(false);

        EddnPublicationResult invalid = session.Apply(
            Request(new JournalEventEnvelope("Broken", null, "{not-json", default)),
            CancellationToken.None
        );
        EddnPublicationResult missingDirectory = session.Apply(
            Request(Event("""{"timestamp":"2026-08-22T12:00:00Z","event":"Market","MarketID":42}""")),
            CancellationToken.None
        );
        EddnPublicationResult mismatch = session.Apply(
            Request(Event("""{"timestamp":"2026-08-22T12:00:01Z","event":"LoadGame","Commander":"Other Cmdr"}""")),
            CancellationToken.None
        );

        Assert.Contains("Broken", Assert.Single(invalid.Warnings));
        Assert.Contains("directory", Assert.Single(missingDirectory.Warnings));
        Assert.Contains("Other Cmdr", Assert.Single(mismatch.Warnings));
        Assert.Contains(logs, line => line.Contains("Other Cmdr", StringComparison.Ordinal));
        Assert.Empty(sink.Messages);
        await session.WaitForCompanionReadsAsync();

        using EddnSessionPublisher readFailure = CreateSession(
            sink,
            (_, _, _) => Task.FromResult(new EddnCompanionReadResult(null, "file unavailable")),
            logs.Add,
            Path.GetTempPath()
        );
        readFailure.SetEnabled(true);
        readFailure.Apply(
            Request(Event("""{"timestamp":"2026-08-22T12:01:00Z","event":"Market","MarketID":42}""")),
            CancellationToken.None
        );
        await readFailure.WaitForCompanionReadsAsync();
        Assert.Contains(logs, line => line.Contains("file unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public void DisposeFlushesSignalsWithTheirCapturedSessionHeader()
    {
        var sink = new RecordingSink();
        EddnSessionPublisher session = CreateSession(sink);
        session.SetEnabled(true);
        session.SetSuspended(true);
        session.SetSuspended(true);
        session.SetSuspended(false);
        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-08-22T12:00:00Z","event":"Location","StarSystem":"Origin","SystemAddress":123,"StarPos":[1,2,3]}"""
                ),
                Event(
                    """{"timestamp":"2026-08-22T12:00:01Z","event":"FSSSignalDiscovered","SystemAddress":123,"SignalName":"High Grade Emissions","SignalType":"USS","USSType":"$USS_Type_VeryValuableSalvage;","ThreatLevel":0}"""
                )
            ),
            CancellationToken.None
        );

        session.Dispose();
        session.Dispose();

        RecordedMessage queued = Assert.Single(
            sink.Messages,
            message => message.Prepared.eventName == "FSSSignalDiscovered"
        );
        Assert.Equal("FSSSignalDiscovered", queued.Prepared.eventName);
        Assert.Equal("Test Cmdr", queued.Header.uploaderID);
        Assert.Equal("Origin", queued.Prepared.message.Value<string>("StarSystem"));
    }

    [Fact]
    public async Task TimelyStationSignaturesExpireAfter55MinutesAndNavRouteDeduplicates()
    {
        var sink = new RecordingSink();
        var readerQueue = new Queue<JObject>([
            JObject.Parse(
                """{"timestamp":"2026-11-17T12:00:00Z","event":"Market","MarketID":128000123,"StationName":"Test Port","StationType":"Orbis","StarSystem":"Test A","Items":[]}"""
            ),
            JObject.Parse(
                """{"timestamp":"2026-11-17T12:30:00Z","event":"Market","MarketID":128000123,"StationName":"Test Port","StationType":"Orbis","StarSystem":"Test A","Items":[]}"""
            ),
            JObject.Parse(
                """{"timestamp":"2026-11-17T12:55:00Z","event":"Market","MarketID":128000123,"StationName":"Test Port","StationType":"Orbis","StarSystem":"Test A","Items":[]}"""
            ),
            JObject.Parse(
                """{"timestamp":"2026-11-17T13:00:00Z","event":"NavRoute","Route":[{"StarSystem":"Test A","SystemAddress":123,"StarPos":[1,2,3],"StarClass":"K"}]}"""
            ),
            JObject.Parse(
                """{"timestamp":"2026-11-17T14:00:00Z","event":"NavRoute","Route":[{"StarSystem":"Test A","SystemAddress":123,"StarPos":[1,2,3],"StarClass":"K"}]}"""
            ),
            JObject.Parse(
                """{"timestamp":"2026-11-17T14:05:00Z","event":"NavRoute","Route":[{"StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0],"StarClass":"G"}]}"""
            ),
        ]);
        using EddnSessionPublisher session = CreateSession(
            sink,
            (_, _, _) => Task.FromResult(new EddnCompanionReadResult(readerQueue.Dequeue(), null)),
            journalDirectory: Path.GetTempPath()
        );
        session.SetEnabled(true);

        for (int index = 0; index < 3; index++)
        {
            session.Apply(
                Request(Event("""{"timestamp":"2026-11-17T12:00:00Z","event":"Market","MarketID":128000123}""")),
                CancellationToken.None
            );
            await session.WaitForCompanionReadsAsync();
        }

        for (int index = 0; index < 3; index++)
        {
            session.Apply(
                Request(Event("""{"timestamp":"2026-11-17T13:00:00Z","event":"NavRoute"}""")),
                CancellationToken.None
            );
            await session.WaitForCompanionReadsAsync();
        }

        Assert.Equal(
            ["2026-11-17T12:00:00Z", "2026-11-17T12:55:00Z"],
            sink.Messages.Where(message => message.Prepared.eventName == "Market")
                .Select(message => message.Prepared.message.Value<string>("timestamp"))
        );
        Assert.Equal(
            ["Test A", "Sol"],
            sink.Messages.Where(message => message.Prepared.eventName == "NavRoute")
                .Select(message => ((JArray)message.Prepared.message["Route"]!)[0].Value<string>("StarSystem"))
        );
    }

    [Fact]
    public void FallbackGameMetadataSyncsUntilEventMetadataArrivesAndLoadGameUpdatesHeader()
    {
        var sink = new RecordingSink();
        using var session = new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", null, null, "2.0.95"),
            journalDirectory: null
        );
        session.SetEnabled(true);

        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T12:00:00Z","event":"DockingGranted","MarketID":128000123,"StationName":"Fallback Port","LandingPad":1}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.4.2.1",
                GameBuild = "r339999/r0 ",
            },
            CancellationToken.None
        );

        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T12:01:00Z","event":"LoadGame","Commander":"Test Cmdr","gameversion":"4.4.2.2","build":"r340000/r0 ","Horizons":true,"Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T12:01:01Z","event":"DockingGranted","MarketID":128000123,"StationName":"Updated Port","LandingPad":2}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.0.0.1809",
                GameBuild = "r305000/r0 ",
            },
            CancellationToken.None
        );

        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T12:02:00Z","event":"DockingGranted","MarketID":128000123,"StationName":"Sticky Port","LandingPad":3}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.0.0.1809",
                GameBuild = "r305000/r0 ",
            },
            CancellationToken.None
        );

        Assert.Equal(3, sink.Messages.Count);
        Assert.Equal("4.4.2.1", sink.Messages[0].Header.gameversion);
        Assert.Equal("r339999/r0 ", sink.Messages[0].Header.gamebuild);
        Assert.Equal("4.4.2.2", sink.Messages[1].Header.gameversion);
        Assert.Equal("r340000/r0 ", sink.Messages[1].Header.gamebuild);
        Assert.Equal("4.4.2.2", sink.Messages[2].Header.gameversion);
        Assert.Equal("r340000/r0 ", sink.Messages[2].Header.gamebuild);
    }

    [Fact]
    public async Task NonContinuationFileheaderCancelsPendingCompanionReadsAndPreservesFileheaderMetadataOverLoadGame()
    {
        var sink = new RecordingSink();
        var readerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReaderFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancelled = false;
        using var session = new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", "4.4.2.1", "r339999/r0 ", "2.0.95"),
            journalDirectory: Path.GetTempPath(),
            companionReader: async (_, _, cancellationToken) =>
            {
                readerStarted.TrySetResult();
                try
                {
                    await allowReaderFinish.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    throw;
                }

                return new EddnCompanionReadResult(
                    JObject.Parse(
                        """{"timestamp":"2026-11-17T12:00:05Z","event":"Market","MarketID":128000123,"StationName":"Port","StarSystem":"Test A","Items":[]}"""
                    ),
                    null
                );
            }
        );
        session.SetEnabled(true);

        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-11-17T12:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                ),
                Event("""{"timestamp":"2026-11-17T12:00:01Z","event":"Market","MarketID":128000123}""")
            ),
            CancellationToken.None
        );
        await readerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // A raw live part:2 header without a verified journal series must independently reset and cancel the in-flight read.
        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-11-17T12:05:00Z","event":"Fileheader","part":2,"gameversion":"4.4.2.2","build":"r340000/r0 ","Odyssey":true}"""
                ),
                Event(
                    """{"timestamp":"2026-11-17T12:05:01Z","event":"LoadGame","Commander":"Test Cmdr","gameversion":"4.0.0.1809","build":"r305000/r0 ","Horizons":true,"Odyssey":true}"""
                ),
                Event(
                    """{"timestamp":"2026-11-17T12:05:02Z","event":"Location","StarSystem":"Live Part 2","SystemAddress":555,"StarPos":[1,2,3]}"""
                )
            ),
            CancellationToken.None
        );
        allowReaderFinish.TrySetResult();
        await session.WaitForCompanionReadsAsync();

        Assert.True(cancelled);
        RecordedMessage live = Assert.Single(sink.Messages);
        Assert.Equal("Location", live.Prepared.eventName);
        Assert.Equal("4.4.2.2", live.Header.gameversion);
        Assert.Equal("r340000/r0 ", live.Header.gamebuild);

        // Separately, a beta Fileheader keeps its version/build and beta suppression even if LoadGame supplies a live build.
        sink.Messages.Clear();
        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-11-17T12:10:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","build":"r332668/r0 ","Odyssey":true}"""
                ),
                Event(
                    """{"timestamp":"2026-11-17T12:10:01Z","event":"LoadGame","Commander":"Test Cmdr","gameversion":"4.4.2.1","build":"r339999/r0 ","Horizons":true,"Odyssey":true}"""
                ),
                Event(
                    """{"timestamp":"2026-11-17T12:10:02Z","event":"Location","StarSystem":"Beta System","SystemAddress":777,"StarPos":[4,5,6]}"""
                )
            ),
            CancellationToken.None
        );
        Assert.Empty(sink.Messages);
    }

    [Fact]
    public void LoadGameConfirmingBetaSuppressesBufferedSignalsAndPartContinuationsRequireConsecutiveParts()
    {
        var sink = new RecordingSink();
        string part1Path = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T180000.01.log");
        string part2Path = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T180000.02.log");
        string part3Path = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T180000.03.log");
        using var session = new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", null, null, "2.0.95"),
            journalDirectory: null,
            hasJournalSeries: true
        );
        session.SetEnabled(true);

        // Fileheader with version 4.4.1.0 and no build followed by a signal and a LoadGame confirming beta build r332668/r0
        // must discard the buffered signal batch rather than flushing it with an empty build.
        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:01Z","event":"Location","StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0]}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:02Z","event":"FSSSignalDiscovered","SystemAddress":10477373803,"SignalName":"Beta Signal"}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:03Z","event":"LoadGame","Commander":"Test Cmdr","build":"r332668/r0 ","Horizons":true,"Odyssey":true}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part1Path,
            },
            CancellationToken.None
        );
        Assert.DoesNotContain(sink.Messages, message => message.Prepared.eventName == "FSSSignalDiscovered");

        // Switch to live part 1 with JoinACrew, then poll an empty part 2 before its Fileheader arrives.
        sink.Messages.Clear();
        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:10:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:10:01Z","event":"LoadGame","Commander":"Test Cmdr","Horizons":true,"Odyssey":true}"""
                    ),
                    Event("""{"timestamp":"2026-11-17T18:10:02Z","event":"JoinACrew","Captain":"Host"}"""),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part1Path,
            },
            CancellationToken.None
        );
        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents = [],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part2Path,
            },
            CancellationToken.None
        );
        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:11:00Z","event":"Fileheader","part":2,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:11:01Z","event":"Location","StarSystem":"Crew System","SystemAddress":500,"StarPos":[1,2,3]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part2Path,
            },
            CancellationToken.None
        );
        // Multicrew suppression must still hold after the consecutive part 2 continuation header.
        Assert.Empty(sink.Messages);

        // Verified header-suppressed .02 -> empty .03 -> unflagged .03 Fileheader must keep advancing lastJournalPart
        // so multicrew suppression and expansion flags stay intact, and a malformed part field must not abort the batch.
        using var threePartSession = new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", null, null, "2.0.95"),
            journalDirectory: null,
            hasJournalSeries: true
        );
        threePartSession.SetEnabled(true);
        threePartSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:15:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:15:01Z","event":"LoadGame","Commander":"Test Cmdr","Horizons":true,"Odyssey":true}"""
                    ),
                    Event("""{"timestamp":"2026-11-17T18:15:02Z","event":"JoinACrew","Captain":"Host"}"""),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part1Path,
            },
            CancellationToken.None
        );
        threePartSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:16:00Z","event":"Location","StarSystem":"Part 2 Crew","SystemAddress":501,"StarPos":[1,2,3]}"""
                    ) with
                    {
                        IsVerifiedJournalContinuation = true,
                        SourceRecordIdentity = Path.GetFileName(part2Path) + ":0",
                    },
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part2Path,
            },
            CancellationToken.None
        );
        // Switching to an empty .03 while flushing an unterminated verified .02 tail must keep lastJournalPart at 2
        // (derived from the flushed record's source rather than request.JournalPath) so .03's later header still continues.
        threePartSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:16:30Z","event":"Location","StarSystem":"Part 2 Flushed Tail","SystemAddress":501,"StarPos":[1,2,3]}"""
                    ) with
                    {
                        IsVerifiedJournalContinuation = true,
                        SourceJournalPath = part2Path,
                        SourceRecordIdentity = Path.GetFileName(part2Path) + ":128",
                    },
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part3Path,
            },
            CancellationToken.None
        );
        threePartSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:17:00Z","event":"Fileheader","part":3,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ) with
                    {
                        SourceJournalPath = part3Path,
                        SourceRecordIdentity = Path.GetFileName(part3Path) + ":0",
                    },
                    Event(
                        """{"timestamp":"2026-11-17T18:17:01Z","event":"Location","StarSystem":"Part 3 Crew","SystemAddress":502,"StarPos":[1,2,3]}"""
                    ) with
                    {
                        SourceJournalPath = part3Path,
                        SourceRecordIdentity = Path.GetFileName(part3Path) + ":128",
                    },
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part3Path,
            },
            CancellationToken.None
        );
        Assert.Empty(sink.Messages);

        // Skipping directly from part 1 to an unverified part 3 (no part 2) must reset instead of inheriting part 1.
        using var gapSession = new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", null, null, "2.0.95"),
            journalDirectory: null,
            hasJournalSeries: true
        );
        gapSession.SetEnabled(true);
        gapSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:20:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","build":"r332668/r0 ","Odyssey":true}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part1Path,
            },
            CancellationToken.None
        );
        gapSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:30:00Z","event":"Fileheader","part":"bad","gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:30:01Z","event":"Location","StarSystem":"Fresh System","SystemAddress":600,"StarPos":[2,3,4]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part2Path,
            },
            CancellationToken.None
        );
        RecordedMessage fresh = Assert.Single(sink.Messages);
        Assert.Equal("4.4.2.1", fresh.Header.gameversion);
        Assert.Equal("r339999/r0 ", fresh.Header.gamebuild);

        // Skipping directly from part 1 to an unverified part 3 (no part 2) also resets instead of inheriting part 1.
        sink.Messages.Clear();
        using var skippedPartSession = new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", null, null, "2.0.95"),
            journalDirectory: null,
            hasJournalSeries: true
        );
        skippedPartSession.SetEnabled(true);
        skippedPartSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:20:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","build":"r332668/r0 ","Odyssey":true}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part1Path,
            },
            CancellationToken.None
        );
        skippedPartSession.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:30:00Z","event":"Fileheader","part":3,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:30:01Z","event":"Location","StarSystem":"Fresh Part 3","SystemAddress":601,"StarPos":[2,3,4]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = part3Path,
            },
            CancellationToken.None
        );
        RecordedMessage skippedFresh = Assert.Single(sink.Messages);
        Assert.Equal("4.4.2.1", skippedFresh.Header.gameversion);
        Assert.Equal("r339999/r0 ", skippedFresh.Header.gamebuild);
    }

    [Fact]
    public async Task LoadGameConfirmingBetaCancelsPendingCompanionReads()
    {
        var sink = new RecordingSink();
        var readerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReaderFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancelled = false;
        using var session = new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", null, null, "2.0.95"),
            journalDirectory: Path.GetTempPath(),
            companionReader: async (_, _, cancellationToken) =>
            {
                readerStarted.TrySetResult();
                try
                {
                    await allowReaderFinish.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    throw;
                }

                return new EddnCompanionReadResult(
                    JObject.Parse(
                        """{"timestamp":"2026-11-17T18:00:05Z","event":"Market","MarketID":128000123,"StationName":"Port","StarSystem":"Sol","Items":[]}"""
                    ),
                    null
                );
            }
        );
        session.SetEnabled(true);

        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","Odyssey":true}"""
                ),
                Event("""{"timestamp":"2026-11-17T18:00:01Z","event":"Market","MarketID":128000123}""")
            ),
            CancellationToken.None
        );
        await readerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-11-17T18:00:02Z","event":"LoadGame","Commander":"Test Cmdr","build":"r332668/r0 ","Horizons":true,"Odyssey":true}"""
                )
            ),
            CancellationToken.None
        );
        allowReaderFinish.TrySetResult();
        await session.WaitForCompanionReadsAsync();

        Assert.True(cancelled);
        Assert.Empty(sink.Messages);
    }

    [Fact]
    public void RejectedJumpClearsTrackedSystemSoReturningUpdatesArrivalTimestamp()
    {
        var sink = new RecordingSink();
        using EddnSessionPublisher session = CreateSession(sink);
        session.SetEnabled(true);

        session.Apply(
            Request(
                Event(
                    """{"timestamp":"2026-11-17T18:00:00Z","event":"Location","StarSystem":"Alpha","SystemAddress":100,"StarPos":[1,2,3]}"""
                ),
                // Non-Sol [0,0,0] jump is rejected and must clear prior system/arrival state.
                Event(
                    """{"timestamp":"2026-11-17T18:05:00Z","event":"FSDJump","StarSystem":"Broken","SystemAddress":200,"StarPos":[0,0,0]}"""
                )
            ),
            CancellationToken.None
        );

        DateTimeOffset returnTime = new(2026, 11, 17, 18, 10, 0, TimeSpan.Zero);
        session.Apply(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:10:00Z","event":"FSDJump","StarSystem":"Alpha","SystemAddress":100,"StarPos":[1,2,3]}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:10:00Z","event":"CodexEntry","System":"Alpha","SystemAddress":100,"EntryID":10,"Name":"$Codex_Ent_Bacterial_01_Name;","Region":"$Codex_RegionName_18;","Category":"$Codex_Category_Biology;","SubCategory":"$Codex_SubCategory_Organic_Structures;"}"""
                    ),
                ],
                Status = new EliteStatus { Timestamp = returnTime, BodyName = "Stale Body" },
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1",
                GameBuild = "r1",
            },
            CancellationToken.None
        );

        RecordedMessage codex = Assert.Single(sink.Messages, m => m.Prepared.eventName == "CodexEntry");
        Assert.False(codex.Prepared.message.ContainsKey("BodyName"));
    }

    private static EddnSessionPublisher CreateSession(
        RecordingSink sink,
        Func<string, JObject, CancellationToken, Task<EddnCompanionReadResult>>? companionReader = null,
        Action<string>? log = null,
        string? journalDirectory = null
    )
    {
        return new EddnSessionPublisher(
            sink,
            new UploadPayloadHeader("Test Cmdr", "4.1", "r1", "2.0.95"),
            journalDirectory,
            log,
            companionReader
        );
    }

    private static EddnApplyRequest Request(params JournalEventEnvelope[] events)
    {
        return new EddnApplyRequest
        {
            JournalEvents = events,
            Enabled = true,
            AllowPublishing = true,
            CommanderName = "Test Cmdr",
            FrontierId = "F123",
            GameVersion = "4.1",
            GameBuild = "r1",
        };
    }

    private static JournalEventEnvelope Event(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? result, out string? error), error);
        return result!;
    }

    private sealed class RecordingSink : IEddnSessionSink
    {
        internal List<RecordedMessage> Messages { get; } = [];

        public bool TryBeginIngestion(out long generation)
        {
            generation = 1;
            return true;
        }

        public bool TryEnqueue(
            EddnPreparedMessage prepared,
            UploadPayloadHeader header,
            long expectedGeneration,
            string eventName,
            out Guid messageId,
            Action? rejected = null
        )
        {
            messageId = Guid.NewGuid();
            Messages.Add(new RecordedMessage(messageId, prepared, header.clone()));
            return true;
        }

        public void DiscardPendingMessages(IReadOnlyCollection<Guid> messageIds)
        {
            Messages.RemoveAll(message => messageIds.Contains(message.Id));
        }
    }

    private sealed record RecordedMessage(Guid Id, EddnPreparedMessage Prepared, UploadPayloadHeader Header);
}
