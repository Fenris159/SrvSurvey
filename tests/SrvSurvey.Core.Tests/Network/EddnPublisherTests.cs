using System.IO.Compression;
using System.Net;
using System.Text.Json;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Network;

namespace SrvSurvey.Core.Tests.Network;

[Trait("Category", "JournalUploadScenario")]
public sealed class EddnPublisherTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("{\"event\":\"LoadGame\",\"Commander\":\"Test Cmdr\"}", null)]
    [InlineData("{\"event\":\"LoadGame\",\"Commander\":\"Test Cmdr\",\"Odyssey\":false,\"Horizons\":false}", false)]
    public async Task ExpansionFlagsComeFromLatestLoadGameRatherThanFileheader(
        string? loadGame,
        bool? expectedExpansion
    )
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        var subsequentEvents = new List<JournalEventEnvelope>
        {
            Event(
                """{"event":"Fileheader","gameversion":"4.1.2.3","build":"r123/r0 ","Odyssey":true,"Horizons":true}"""
            ),
        };
        if (loadGame is not null)
        {
            subsequentEvents.Add(Event(loadGame));
        }

        await BootstrapAsync(publisher, subsequentEvents.ToArray());
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents = [CodexEvent("2026-07-25T12:01:00Z")],
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        using var json = JsonDocument.Parse(Assert.Single(requests).Content);
        JsonElement message = json.RootElement.GetProperty("message");
        foreach (string? name in new[] { "odyssey", "horizons" })
        {
            Assert.Equal(expectedExpansion.HasValue, message.TryGetProperty(name, out JsonElement value));
            if (expectedExpansion.HasValue)
            {
                Assert.Equal(expectedExpansion.Value, value.GetBoolean());
            }
        }
    }

    [Fact]
    public async Task EnablingSharingDuringMulticrewKeepsCrewEventsPrivate()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory();
        try
        {
            using var publisher = new EddnCommanderPublisher(
                "2.1.3",
                root.FullName,
                Path.Combine(root.FullName, "legacy.json"),
                automaticProcessing: false
            );
            await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    CommanderName = "Test Cmdr",
                    FrontierId = "F123",
                    Enabled = false,
                    JournalEvents = [Event("""{"timestamp":"2026-07-25T12:00:00Z","event":"JoinACrew"}""")],
                }
            );
            EddnPublicationResult result = await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    CommanderName = "Test Cmdr",
                    FrontierId = "F123",
                    Enabled = true,
                    AllowPublishing = true,
                    GameVersion = "4.1.2.3",
                    GameBuild = "r123/r0 ",
                    JournalEvents =
                    [
                        Event(
                            """{"timestamp":"2026-07-25T12:01:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}"""
                        ),
                    ],
                }
            );
            Assert.Empty(result.Published);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task BootstrapBuildsContextAndLiveSchemasPublishThroughLiveGateway()
    {
        var requests = new List<RecordedRequest>();
        EddnPublisher publisher = CreatePublisher(requests);

        EddnPublicationResult bootstrap = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:00:00Z","event":"Fileheader","gameversion":"4.1.2.3","build":"r123/r0 "}
                        """
                    ),
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","Horizons":true,"Odyssey":true}
                        """
                    ),
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:00:02Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}
                        """
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = false,
            }
        );
        EddnPublicationResult live = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:01:00Z","event":"FSSBodySignals","SystemAddress":123,"BodyName":"Test A 1","BodyID":4,"Signals":[{"Type":"$SAA_SignalType_Biological;","Type_Localised":"Biological","Count":2}]}
                        """
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Empty(bootstrap.Published);
        Assert.Empty(bootstrap.Warnings);
        EddnPublishedEvent published = Assert.Single(live.Published);
        Assert.Equal("FSSBodySignals", published.EventName);
        Assert.Equal("https://eddn.edcd.io/schemas/fssbodysignals/1", published.SchemaReference);
        Assert.False(published.UsesTestSchemas);
        RecordedRequest request = Assert.Single(requests);
        Assert.Equal("https://live.example.test/upload/", request.Uri.ToString());
        Assert.Equal(HttpVersion.Version11, request.Version);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.StartsWith("application/json", request.ContentType);
        Assert.Equal("gzip", request.ContentEncoding);
        Assert.Null(request.Authorization);
        using var json = JsonDocument.Parse(request.Content);
        JsonElement root = json.RootElement;
        Assert.Equal(published.SchemaReference, root.GetProperty("$schemaRef").GetString());
        JsonElement header = root.GetProperty("header");
        Assert.Equal("Test Cmdr", header.GetProperty("uploaderID").GetString());
        Assert.Equal("4.1.2.3", header.GetProperty("gameversion").GetString());
        Assert.Equal("r123/r0 ", header.GetProperty("gamebuild").GetString());
        Assert.Equal("SrvSurvey-XP", header.GetProperty("softwareName").GetString());
        Assert.Equal("2.0.95", header.GetProperty("softwareVersion").GetString());
        JsonElement message = root.GetProperty("message");
        Assert.Equal("Test A", message.GetProperty("StarSystem").GetString());
        Assert.Equal(
            [1.5, -2, 3],
            message.GetProperty("StarPos").EnumerateArray().Select(value => value.GetDouble()).ToArray()
        );
        Assert.True(message.GetProperty("horizons").GetBoolean());
        Assert.True(message.GetProperty("odyssey").GetBoolean());
        Assert.False(message.GetProperty("Signals")[0].TryGetProperty("Type_Localised", out _));
    }

    [Fact]
    public async Task JournalMessageStripsCommanderSpecificFieldsRecursively()
    {
        var requests = new List<RecordedRequest>();
        EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(publisher);

        EddnPublicationResult result = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:02:00Z","event":"FSDJump","StarSystem":"Test B","SystemAddress":456,"StarPos":[4,5,6],"Wanted":true,"FuelLevel":8.5,"FuelUsed":1.2,"JumpDist":20,"Factions":[{"Name":"Faction","MyReputation":90,"HomeSystem":"Elsewhere","Government_Localised":"Democracy"}]}
                        """
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Single(result.Published);
        using var json = JsonDocument.Parse(Assert.Single(requests).Content);
        JsonElement root = json.RootElement;
        Assert.Equal("https://eddn.edcd.io/schemas/journal/1", root.GetProperty("$schemaRef").GetString());
        JsonElement message = root.GetProperty("message");
        Assert.False(message.TryGetProperty("Wanted", out _));
        Assert.False(message.TryGetProperty("FuelLevel", out _));
        Assert.False(message.TryGetProperty("FuelUsed", out _));
        Assert.False(message.TryGetProperty("JumpDist", out _));
        JsonElement faction = message.GetProperty("Factions")[0];
        Assert.False(faction.TryGetProperty("MyReputation", out _));
        Assert.False(faction.TryGetProperty("HomeSystem", out _));
        Assert.False(faction.TryGetProperty("Government_Localised", out _));
    }

    [Fact]
    public async Task JumpFlushesSignalBatchAgainstSourceSystem()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(publisher);

        EddnPublicationResult result = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:01:00Z","event":"FSSSignalDiscovered","SystemAddress":123,"SignalName":"High Grade Emissions","SignalType":"USS","USSType":"$USS_Type_VeryValuableSalvage;","ThreatLevel":0}
                        """
                    ),
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:02:00Z","event":"FSDJump","StarSystem":"Test B","SystemAddress":456,"StarPos":[4,5,6]}
                        """
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Equal(2, result.Published.Count);
        Assert.Equal(2, requests.Count);
        using var signalPayload = JsonDocument.Parse(requests[0].Content);
        JsonElement signalMessage = signalPayload.RootElement.GetProperty("message");
        Assert.Equal("FSSSignalDiscovered", signalMessage.GetProperty("event").GetString());
        Assert.Equal(123, signalMessage.GetProperty("SystemAddress").GetInt64());
        Assert.Equal("Test A", signalMessage.GetProperty("StarSystem").GetString());
        Assert.Single(signalMessage.GetProperty("signals").EnumerateArray());
        using var jumpPayload = JsonDocument.Parse(requests[1].Content);
        Assert.Equal("Test B", jumpPayload.RootElement.GetProperty("message").GetProperty("StarSystem").GetString());
    }

    [Fact]
    public async Task CodexBodyIdentityOnlyUsesContextWhenStatusAndJournalAgree()
    {
        var requests = new List<RecordedRequest>();
        EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(
            publisher,
            Event(
                """
                {"timestamp":"2026-07-25T12:00:03Z","event":"ApproachBody","BodyName":"Test A 1","BodyID":4}
                """
            )
        );

        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents = [CodexEvent("2026-07-25T12:03:00Z")],
                Status = new EliteStatus { BodyName = "Test A 1" },
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents = [CodexEvent("2026-07-25T12:04:00Z")],
                Status = new EliteStatus { BodyName = "Test A 2" },
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents = [CodexEvent("2026-07-25T12:05:00Z")],
                Status = new EliteStatus(),
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Equal(3, requests.Count);
        using var matching = JsonDocument.Parse(requests[0].Content);
        JsonElement matchingMessage = matching.RootElement.GetProperty("message");
        Assert.Equal("Test A 1", matchingMessage.GetProperty("BodyName").GetString());
        Assert.Equal(4, matchingMessage.GetProperty("BodyID").GetInt32());
        Assert.False(matchingMessage.TryGetProperty("IsNewEntry", out _));
        Assert.False(matchingMessage.TryGetProperty("NewTraitsDiscovered", out _));

        using var mismatched = JsonDocument.Parse(requests[1].Content);
        JsonElement mismatchedMessage = mismatched.RootElement.GetProperty("message");
        Assert.False(mismatchedMessage.TryGetProperty("BodyName", out _));
        Assert.Equal(4, mismatchedMessage.GetProperty("BodyID").GetInt32());

        using var absent = JsonDocument.Parse(requests[2].Content);
        JsonElement absentMessage = absent.RootElement.GetProperty("message");
        Assert.False(absentMessage.TryGetProperty("BodyName", out _));
        Assert.Equal(4, absentMessage.GetProperty("BodyID").GetInt32());
    }

    [Fact]
    public async Task MismatchedSystemIsSkippedWithoutNetworkRequest()
    {
        var requests = new List<RecordedRequest>();
        EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(publisher);

        EddnPublicationResult result = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:06:00Z","event":"FSSBodySignals","SystemAddress":999,"BodyName":"Elsewhere 1","BodyID":2,"Signals":[]}
                        """
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );

        Assert.Empty(requests);
        Assert.Empty(result.Published);
        Assert.Contains("did not match", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task MissingSchemaFieldIsSkippedWithoutNetworkRequest()
    {
        var requests = new List<RecordedRequest>();
        EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(publisher);

        EddnPublicationResult result = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:06:30Z","event":"DockingDenied","MarketID":1,"StationName":"Port"}
                        """
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );

        Assert.Empty(requests);
        Assert.Empty(result.Published);
        Assert.Contains("Reason", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task FailedMessageIsBoundedAndDoesNotBlockNextMessage()
    {
        int calls = 0;
        var requests = new List<RecordedRequest>();
        var handler = new StubHandler(async request =>
        {
            requests.Add(await RecordAsync(request));
            calls++;
            return calls == 1
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(new string('x', 10_000)),
                }
                : new HttpResponseMessage(HttpStatusCode.OK);
        });
        EddnPublisher publisher = CreatePublisher(requests, handler, recordInHandler: false);
        await BootstrapAsync(publisher);

        EddnPublicationResult result = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:07:00Z","event":"DockingGranted","MarketID":1,"StationName":"Port","LandingPad":2}
                        """
                    ),
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:07:01Z","event":"DockingDenied","MarketID":1,"StationName":"Port","Reason":"NoSpace"}
                        """
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Equal(2, calls);
        Assert.Equal(2, requests.Count);
        Assert.Equal(2, result.Published.Count);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task MatchingMarketCompanionFileIsQueuedWithoutBlockingJournalApply()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SrvSurvey-EddnCompanion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "Market.json"),
                """
                {"timestamp":"2026-07-25T12:01:01Z","event":"Market","MarketID":42,"StationName":"Test Port","StationType":"Orbis","StarSystem":"Test A","Items":[]}
                """
            );
            var requests = new List<RecordedRequest>();
            using EddnPublisher publisher = CreatePublisher(requests);
            await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    JournalEvents =
                    [
                        Event(
                            """{"timestamp":"2026-07-25T12:00:00Z","event":"Fileheader","gameversion":"4.1.2.3","build":"r123/r0","Odyssey":true}"""
                        ),
                        Event(
                            """{"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","Horizons":true,"Odyssey":true}"""
                        ),
                        Event(
                            """{"timestamp":"2026-07-25T12:00:02Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}"""
                        ),
                    ],
                    Status = null,
                    Enabled = true,
                    CommanderName = "Test Cmdr",
                    FrontierId = "F123",
                    GameVersion = "4.1.2.3",
                    GameBuild = "r123/r0 ",
                    AllowPublishing = false,
                    JournalDirectory = directory,
                }
            );

            EddnPublicationResult result = await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    JournalEvents = [Event("""{"timestamp":"2026-07-25T12:01:00Z","event":"Market","MarketID":42}""")],
                    Status = null,
                    Enabled = true,
                    CommanderName = "Test Cmdr",
                    FrontierId = "F123",
                    GameVersion = "4.1.2.3",
                    GameBuild = "r123/r0 ",
                    AllowPublishing = true,
                    JournalDirectory = directory,
                }
            );

            Assert.Empty(result.Published);
            await publisher.WaitForCompanionReadsAsync();
            Assert.Equal(1, publisher.PendingCount);
            await publisher.ProcessPendingAsync();

            using var payload = JsonDocument.Parse(Assert.Single(requests).Content);
            Assert.Equal(
                "https://eddn.edcd.io/schemas/commodity/3",
                payload.RootElement.GetProperty("$schemaRef").GetString()
            );
            JsonElement message = payload.RootElement.GetProperty("message");
            Assert.Equal("Test A", message.GetProperty("systemName").GetString());
            Assert.Equal(42, message.GetProperty("marketId").GetInt64());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MulticrewAndSharedCompanionInputsAreSuppressedIndependently()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(publisher);

        EddnPublicationResult crew = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event("""{"timestamp":"2026-07-25T12:01:00Z","event":"JoinACrew"}"""),
                    Event(
                        """{"timestamp":"2026-07-25T12:01:01Z","event":"DockingGranted","MarketID":1,"StationName":"Port","LandingPad":2}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        EddnPublicationResult shared = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event("""{"timestamp":"2026-07-25T12:01:59Z","event":"QuitACrew"}"""),
                    Event("""{"timestamp":"2026-07-25T12:02:00Z","event":"Market","MarketID":1}"""),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
                JournalDirectory = Path.GetTempPath(),
                AllowSharedData = false,
            }
        );

        Assert.Empty(crew.Published);
        Assert.Empty(shared.Published);
        Assert.Contains(
            shared.Warnings,
            warning => warning.Contains("shared companion files are suppressed", StringComparison.Ordinal)
        );
        Assert.Equal(0, publisher.PendingCount);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task OptOutDiscardsQueuedMessagesBeforeNetworkDelivery()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(publisher);
        EddnPublicationResult queued = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:01:00Z","event":"DockingGranted","MarketID":1,"StationName":"Port","LandingPad":2}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );

        Assert.Single(queued.Published);
        Assert.Equal(1, publisher.PendingCount);
        publisher.SetEnabled(false);
        await publisher.ProcessPendingAsync();

        Assert.Equal(0, publisher.PendingCount);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task OperationalSuspensionPreservesQueueAndBlocksNewMessages()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        await BootstrapAsync(publisher);
        EddnPublicationResult queued = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:01:00Z","event":"DockingGranted","MarketID":1,"StationName":"First Port","LandingPad":2}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        Assert.Single(queued.Published);

        publisher.SetSuspended(true);
        EddnPublicationResult blocked = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:02:00Z","event":"DockingGranted","MarketID":2,"StationName":"Second Port","LandingPad":3}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Empty(blocked.Published);
        Assert.Contains(
            blocked.Warnings,
            warning => warning.Contains("multiple Elite windows", StringComparison.Ordinal)
        );
        Assert.Equal(1, publisher.PendingCount);
        Assert.Empty(requests);

        publisher.SetSuspended(false);
        await publisher.ProcessPendingAsync();

        Assert.Equal(0, publisher.PendingCount);
        Assert.Single(requests);
    }

    [Fact]
    public async Task QueuedMessagesRetainTheirCapturedCommanderAcrossSessionSwitch()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:00:00Z","event":"LoadGame","Commander":"First Cmdr","FID":"F1","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-07-25T12:00:01Z","event":"DockingGranted","MarketID":1,"StationName":"First Port","LandingPad":2}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "First Cmdr",
                FrontierId = "F1",
                GameVersion = "4.1",
                GameBuild = "r1",
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-07-25T120000.01.log"),
            }
        );
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:01:00Z","event":"LoadGame","Commander":"Second Cmdr","FID":"F2","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-07-25T12:01:01Z","event":"DockingGranted","MarketID":2,"StationName":"Second Port","LandingPad":3}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Second Cmdr",
                FrontierId = "F2",
                GameVersion = "4.1",
                GameBuild = "r2",
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-07-25T120100.01.log"),
            }
        );

        await publisher.ProcessPendingAsync();

        Assert.Equal(2, requests.Count);
        Assert.Equal(
            ["First Cmdr", "Second Cmdr"],
            requests
                .Select(request => JsonDocument.Parse(request.Content))
                .Select(payload => payload.RootElement.GetProperty("header").GetProperty("uploaderID").GetString())
                .OfType<string>()
                .ToArray()
        );
    }

    [Fact]
    public async Task ContinuedJournalPartPreservesCommanderIdentityAndContext()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        string firstPath = Path.Combine(Path.GetTempPath(), "Journal.2026-07-25T120000.01.log");
        string secondPath = Path.Combine(Path.GetTempPath(), "Journal.2026-07-25T120000.02.log");
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:00:00Z","event":"Fileheader","part":1,"gameversion":"4.1.2.3","build":"r123/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-07-25T12:00:02Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[1,2,3]}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = false,
                JournalPath = firstPath,
            }
        );
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:10:00Z","event":"Fileheader","part":2,"gameversion":"4.1","build":"r2","Odyssey":true}"""
                    ),
                    Event("""{"timestamp":"2026-07-25T12:10:01Z","event":"Continued","Part":1}"""),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = false,
                JournalPath = secondPath,
            }
        );

        EddnPublicationResult result = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:11:00Z","event":"FSSBodySignals","SystemAddress":123,"BodyName":"Test A 1","BodyID":4,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2}]}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = true,
                JournalPath = secondPath,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Single(result.Published);
        using var payload = JsonDocument.Parse(Assert.Single(requests).Content);
        JsonElement header = payload.RootElement.GetProperty("header");
        Assert.Equal("Test Cmdr", header.GetProperty("uploaderID").GetString());
        Assert.Equal("r123/r0 ", header.GetProperty("gamebuild").GetString());
        Assert.Equal("Test A", payload.RootElement.GetProperty("message").GetProperty("StarSystem").GetString());
        Assert.True(payload.RootElement.GetProperty("message").GetProperty("odyssey").GetBoolean());
    }

    [Fact]
    public async Task JournalSwitchFromOldReplayToNewJournalUpdatesGameVersionAndOmitsBodyFromDocked()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        string oldJournal = Path.Combine(Path.GetTempPath(), "Journal.2024-10-08T120000.01.log");
        string newJournal = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T180000.01.log");

        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2024-10-08T12:00:00Z","event":"Fileheader","part":1,"gameversion":"4.0.0.1809","build":"r305000/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2024-10-08T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2024-10-08T12:00:02Z","event":"Location","StarSystem":"Old System","SystemAddress":100,"StarPos":[1,2,3]}"""
                    ),
                    Event(
                        """{"timestamp":"2024-10-08T12:00:03Z","event":"ApproachBody","StarSystem":"Old System","SystemAddress":100,"Body":"Old System 1","BodyID":4}"""
                    ),
                    Event(
                        """{"timestamp":"2024-10-08T12:00:04Z","event":"Docked","StarSystem":"Old System","SystemAddress":100,"StationName":"Old Port","MarketID":128000100}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.0.0.1809",
                GameBuild = "r305000/r0 ",
                JournalPath = oldJournal,
            }
        );

        // Pre-header poll on the new 2026 journal still passes stale 2024 metadata; the new Fileheader must win.
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents = [],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.0.0.1809",
                GameBuild = "r305000/r0 ",
                JournalPath = newJournal,
            }
        );
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:02Z","event":"Location","StarSystem":"New System","SystemAddress":200,"StarPos":[4,5,6]}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:03Z","event":"ApproachBody","StarSystem":"New System","SystemAddress":200,"Body":"New System 1","BodyID":7}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:04Z","event":"Docked","StarSystem":"New System","SystemAddress":200,"StationName":"New Port","MarketID":128000200}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.0.0.1809",
                GameBuild = "r305000/r0 ",
                JournalPath = newJournal,
            }
        );
        await publisher.ProcessPendingAsync();

        JsonDocument[] dockedPayloads = requests
            .Select(request => JsonDocument.Parse(request.Content))
            .Where(doc => doc.RootElement.GetProperty("message").GetProperty("event").GetString() == "Docked")
            .ToArray();
        try
        {
            Assert.Equal(2, dockedPayloads.Length);

            JsonElement oldHeader = dockedPayloads[0].RootElement.GetProperty("header");
            JsonElement oldMessage = dockedPayloads[0].RootElement.GetProperty("message");
            Assert.Equal("4.0.0.1809", oldHeader.GetProperty("gameversion").GetString());
            Assert.Equal("r305000/r0 ", oldHeader.GetProperty("gamebuild").GetString());
            Assert.False(oldMessage.TryGetProperty("Body", out _));
            Assert.False(oldMessage.TryGetProperty("BodyType", out _));

            JsonElement newHeader = dockedPayloads[1].RootElement.GetProperty("header");
            JsonElement newMessage = dockedPayloads[1].RootElement.GetProperty("message");
            Assert.Equal("4.4.2.1", newHeader.GetProperty("gameversion").GetString());
            Assert.Equal("r339999/r0 ", newHeader.GetProperty("gamebuild").GetString());
            Assert.True(newMessage.GetProperty("horizons").GetBoolean());
            Assert.True(newMessage.GetProperty("odyssey").GetBoolean());
            Assert.False(newMessage.TryGetProperty("Body", out _));
            Assert.False(newMessage.TryGetProperty("BodyType", out _));
        }
        finally
        {
            foreach (JsonDocument document in dockedPayloads)
            {
                document.Dispose();
            }
        }
    }

    [Fact]
    public async Task InPlaceFileheaderFlushesPriorSignalsUnderOldVersionAndOmitsUnknownExpansionFlags()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        string journalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T180500.01.log");

        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2024-10-08T12:00:00Z","event":"Fileheader","part":1,"gameversion":"4.0.0.1809","build":"r305000/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2024-10-08T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2024-10-08T12:00:02Z","event":"Location","StarSystem":"Old System","SystemAddress":100,"StarPos":[1,2,3]}"""
                    ),
                    Event(
                        """{"timestamp":"2024-10-08T12:00:03Z","event":"FSSSignalDiscovered","SystemAddress":100,"SignalName":"Old Signal"}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:02Z","event":"Location","StarSystem":"New System","SystemAddress":200,"StarPos":[4,5,6]}"""
                    ),
                    Event("""{"timestamp":"2026-11-17T18:05:00Z","event":"Fileheader","part":1,"Odyssey":true}"""),
                    Event(
                        """{"timestamp":"2026-11-17T18:05:01Z","event":"DockingGranted","MarketID":128000300,"StationName":"Blank Header Port","LandingPad":1}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.0.0.1809",
                GameBuild = "r305000/r0 ",
                JournalPath = journalPath,
            }
        );
        await publisher.ProcessPendingAsync();

        JsonDocument[] payloads = requests.Select(request => JsonDocument.Parse(request.Content)).ToArray();
        try
        {
            JsonElement signalPayload = Assert
                .Single(
                    payloads,
                    doc =>
                        doc.RootElement.GetProperty("message").GetProperty("event").GetString() == "FSSSignalDiscovered"
                )
                .RootElement;
            Assert.Equal("4.0.0.1809", signalPayload.GetProperty("header").GetProperty("gameversion").GetString());
            Assert.True(signalPayload.GetProperty("message").GetProperty("horizons").GetBoolean());
            Assert.True(signalPayload.GetProperty("message").GetProperty("odyssey").GetBoolean());

            JsonElement newLocation = Assert
                .Single(
                    payloads,
                    doc =>
                        doc.RootElement.GetProperty("message").GetProperty("event").GetString() == "Location"
                        && doc.RootElement.GetProperty("message").GetProperty("StarSystem").GetString() == "New System"
                )
                .RootElement;
            Assert.Equal("4.4.2.1", newLocation.GetProperty("header").GetProperty("gameversion").GetString());
            Assert.Equal("r339999/r0 ", newLocation.GetProperty("header").GetProperty("gamebuild").GetString());
            Assert.False(newLocation.GetProperty("message").TryGetProperty("horizons", out _));
            Assert.False(newLocation.GetProperty("message").TryGetProperty("odyssey", out _));

            JsonElement blankHeaderDocking = Assert
                .Single(
                    payloads,
                    doc => doc.RootElement.GetProperty("message").GetProperty("event").GetString() == "DockingGranted"
                )
                .RootElement;
            Assert.Equal(string.Empty, blankHeaderDocking.GetProperty("header").GetProperty("gameversion").GetString());
            Assert.Equal(string.Empty, blankHeaderDocking.GetProperty("header").GetProperty("gamebuild").GetString());
        }
        finally
        {
            foreach (JsonDocument document in payloads)
            {
                document.Dispose();
            }
        }
    }

    [Fact]
    public async Task MidSessionContinuationStartupPopulatesVersionFromPart2HeaderAndOmitsUnknownFlags()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        string part2Path = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T181000.02.log");

        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:10:00Z","event":"Fileheader","part":2,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:10:02Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[1,2,3]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = null,
                GameBuild = null,
                JournalPath = part2Path,
            }
        );
        await publisher.ProcessPendingAsync();

        using var payload = JsonDocument.Parse(Assert.Single(requests).Content);
        JsonElement header = payload.RootElement.GetProperty("header");
        JsonElement message = payload.RootElement.GetProperty("message");
        Assert.Equal("4.4.2.1", header.GetProperty("gameversion").GetString());
        Assert.Equal("r339999/r0 ", header.GetProperty("gamebuild").GetString());
        Assert.False(message.TryGetProperty("horizons", out _));
        Assert.False(message.TryGetProperty("odyssey", out _));
    }

    [Fact]
    public async Task LegacyJournalOmitsOdysseyAndBetaJournalSuppressesUploads()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);

        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:20:00Z","event":"Fileheader","part":1,"gameversion":"3.8.0.409","build":"r289563/r0 ","Odyssey":false}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:20:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":false}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:20:02Z","event":"Location","StarSystem":"Legacy System","SystemAddress":300,"StarPos":[1,2,3]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T182000.01.log"),
            }
        );
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:30:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","build":"r332668/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:30:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:30:02Z","event":"Location","StarSystem":"Beta System","SystemAddress":400,"StarPos":[4,5,6]}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:30:03Z","event":"FSSSignalDiscovered","SystemAddress":400,"SignalName":"Beta Signal"}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T183000.01.log"),
            }
        );
        await publisher.ProcessPendingAsync();

        using var payload = JsonDocument.Parse(Assert.Single(requests).Content);
        JsonElement message = payload.RootElement.GetProperty("message");
        Assert.Equal("Legacy System", message.GetProperty("StarSystem").GetString());
        Assert.True(message.GetProperty("horizons").GetBoolean());
        Assert.False(message.TryGetProperty("odyssey", out _));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task UnrelatedJournalFileRequiresFreshCommanderIdentity(int part)
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:00:00Z","event":"Fileheader","part":1,"gameversion":"4.1","build":"r1"}"""
                    ),
                    Event(
                        """{"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","Odyssey":true}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r1",
                AllowPublishing = false,
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-07-25T120000.01.log"),
            }
        );
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        $$"""{"timestamp":"2026-07-25T12:10:00Z","event":"Fileheader","part":{{part}},"gameversion":"4.1","build":"r2"}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                AllowPublishing = false,
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-07-25T121000.01.log"),
            }
        );

        EddnPublicationResult result = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-07-25T12:11:00Z","event":"DockingGranted","MarketID":1,"StationName":"Port","LandingPad":2}"""
                    ),
                ],
                Status = null,
                Enabled = true,
                AllowPublishing = true,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Empty(result.Published);
        Assert.Equal(0, publisher.PendingCount);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task CompanionReadFromReplacedSessionCannotEnterOutbox()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SrvSurvey-EddnGeneration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var requests = new List<RecordedRequest>();
            using EddnPublisher publisher = CreatePublisher(requests);
            await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    JournalEvents =
                    [
                        Event(
                            """{"timestamp":"2026-07-25T12:00:00Z","event":"Fileheader","gameversion":"4.1","build":"r1"}"""
                        ),
                        Event(
                            """{"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"First Cmdr","Odyssey":true}"""
                        ),
                        Event(
                            """{"timestamp":"2026-07-25T12:00:02Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[1,2,3]}"""
                        ),
                    ],
                    Status = null,
                    Enabled = true,
                    CommanderName = "First Cmdr",
                    FrontierId = "F123",
                    GameVersion = "4.1.2.3",
                    GameBuild = "r1",
                    AllowPublishing = false,
                    JournalDirectory = directory,
                }
            );
            await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    JournalEvents = [Event("""{"timestamp":"2026-07-25T12:01:00Z","event":"Market","MarketID":42}""")],
                    Status = null,
                    Enabled = true,
                    CommanderName = "First Cmdr",
                    FrontierId = "F123",
                    GameVersion = "4.1.2.3",
                    GameBuild = "r1",
                    AllowPublishing = true,
                    JournalDirectory = directory,
                }
            );

            await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    JournalEvents =
                    [
                        Event(
                            """{"timestamp":"2026-07-25T12:02:00Z","event":"Fileheader","gameversion":"4.1","build":"r2"}"""
                        ),
                    ],
                    Status = null,
                    Enabled = true,
                    CommanderName = "Second Cmdr",
                    FrontierId = "F234",
                    GameVersion = "4.1.2.3",
                    GameBuild = "r2",
                    AllowPublishing = false,
                    JournalDirectory = directory,
                }
            );
            await File.WriteAllTextAsync(
                Path.Combine(directory, "Market.json"),
                """
                {"timestamp":"2026-07-25T12:01:01Z","event":"Market","MarketID":42,"StationName":"Old Port","StationType":"Orbis","StarSystem":"Test A","Items":[]}
                """
            );

            await publisher.WaitForCompanionReadsAsync();

            Assert.Equal(0, publisher.PendingCount);
            Assert.Empty(requests);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CommanderSwitchRetiresPreviousCompanionSessionWithoutDroppingDurableMessages()
    {
        string root = Path.Combine(Path.GetTempPath(), "SrvSurvey-EddnCommanderSwitch-" + Guid.NewGuid().ToString("N"));
        string journals = Path.Combine(root, "journals");
        Directory.CreateDirectory(journals);
        try
        {
            var requests = new List<RecordedRequest>();
            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var client = new HttpClient(
                new StubHandler(async request =>
                {
                    requests.Add(await RecordAsync(request));
                    return new HttpResponseMessage(HttpStatusCode.OK);
                })
            );
            using var publisher = new EddnCommanderPublisher(
                "2.0.95",
                Path.Combine(root, "accounts"),
                Path.Combine(root, "legacy.json"),
                client,
                automaticProcessing: false
            )
            {
                CompanionReader = async (_, _, cancellationToken) =>
                {
                    readStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        readCanceled.TrySetResult();
                        throw;
                    }

                    throw new InvalidOperationException("Unreachable.");
                },
            };

            // Commander A queues a durable FSDJump and starts a companion read whose file does not yet exist.
            await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    JournalEvents =
                    [
                        Event(
                            """{"timestamp":"2026-11-17T12:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                        ),
                        Event(
                            """{"timestamp":"2026-11-17T12:00:01Z","event":"LoadGame","Commander":"Cmdr A","FID":"F100","Horizons":true,"Odyssey":true}"""
                        ),
                        Event(
                            """{"timestamp":"2026-11-17T12:00:02Z","event":"Location","StarSystem":"System A","SystemAddress":100,"StarPos":[1,2,3]}"""
                        ),
                        Event("""{"timestamp":"2026-11-17T12:00:03Z","event":"Market","MarketID":128000123}"""),
                    ],
                    Enabled = true,
                    AllowPublishing = true,
                    CommanderName = "Cmdr A",
                    FrontierId = "F100",
                    JournalDirectory = journals,
                    JournalPath = Path.Combine(journals, "Journal.2026-11-17T120000.01.log"),
                }
            );
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Switching to Commander B retires Commander A's active capture session and cancels its pending Market read.
            await publisher.ApplyAsync(
                new EddnApplyRequest
                {
                    JournalEvents =
                    [
                        Event(
                            """{"timestamp":"2026-11-17T12:01:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                        ),
                        Event(
                            """{"timestamp":"2026-11-17T12:01:01Z","event":"LoadGame","Commander":"Cmdr B","FID":"F200","Horizons":true,"Odyssey":true}"""
                        ),
                    ],
                    Enabled = true,
                    AllowPublishing = true,
                    CommanderName = "Cmdr B",
                    FrontierId = "F200",
                    JournalDirectory = journals,
                    JournalPath = Path.Combine(journals, "Journal.2026-11-17T120100.01.log"),
                }
            );
            await readCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Writing a Market.json inside the 30-second window after the switch must not be captured under Commander A's retired session.
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Market.json"),
                """{"timestamp":"2026-11-17T12:00:10Z","event":"Market","MarketID":128000123,"StationName":"Port B","StationType":"Orbis","StarSystem":"System B","Items":[]}"""
            );

            // Clearing identity also retires the active session safely without touching durable items.
            await publisher.ApplyAsync(new EddnApplyRequest { JournalEvents = [], Enabled = true });
            await publisher.FlushAsync();

            RecordedRequest sent = Assert.Single(requests);
            Assert.Contains("\"uploaderID\":\"Cmdr A\"", sent.Content, StringComparison.Ordinal);
            Assert.Contains("\"System A\"", sent.Content, StringComparison.Ordinal);
            Assert.DoesNotContain("Port B", sent.Content, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LateBetaDetectionDiscardsEarlierUnverifiedSessionUploadsWithoutRemovingPriorLiveSessionUploads()
    {
        var requests = new List<RecordedRequest>();
        using EddnPublisher publisher = CreatePublisher(requests);

        // First: a live session queues a durable Location that stays pending in the outbox.
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T17:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T17:00:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T17:00:02Z","event":"Location","StarSystem":"Prior Live System","SystemAddress":101,"StarPos":[1,2,3]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T170000.01.log"),
            }
        );

        // Second: a new session starts with a build-less 4.4.1.0 Fileheader and accepts a Location before LoadGame arrives.
        string betaJournal = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T180000.01.log");
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T18:00:01Z","event":"Location","StarSystem":"Unverified Beta System","SystemAddress":202,"StarPos":[4,5,6]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = betaJournal,
            }
        );
        Assert.Equal(2, publisher.PendingCount);

        // LoadGame later confirms the known-beta build r332668/r0; the beta Location must be removed from the outbox
        // while the earlier live session's durable upload remains intact.
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T18:00:02Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","build":"r332668/r0 ","Horizons":true,"Odyssey":true}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = betaJournal,
            }
        );
        await publisher.ProcessPendingAsync();

        RecordedRequest uploaded = Assert.Single(requests);
        Assert.Contains("\"Prior Live System\"", uploaded.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Unverified Beta System", uploaded.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LateBetaDetectionInSameBatchDiscardsUnverifiedSessionUploads()
    {
        List<RecordedRequest> requests = [];
        using EddnPublisher publisher = CreatePublisher(requests);

        string betaJournal = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T190000.01.log");
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T19:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T19:00:01Z","event":"Location","StarSystem":"Same Batch Beta System","SystemAddress":303,"StarPos":[7,8,9]}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T19:00:02Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","build":"r332668/r0 ","Horizons":true,"Odyssey":true}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = betaJournal,
            }
        );
        await publisher.ProcessPendingAsync();

        Assert.Equal(0, publisher.PendingCount);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task LateBetaDetectionCancelsInFlightUnverifiedUploadAndStillDeliversLaterLiveUploads()
    {
        List<RecordedRequest> completedRequests = [];
        var betaUploadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var betaUploadCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new CancellableStubHandler(
            async (request, cancellationToken) =>
            {
                RecordedRequest recorded = await RecordAsync(request);
                if (recorded.Content.Contains("In-Flight Beta System", StringComparison.Ordinal))
                {
                    betaUploadStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        betaUploadCanceled.TrySetResult();
                        throw;
                    }
                }

                completedRequests.Add(recorded);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        );
        using EddnPublisher publisher = CreatePublisher(completedRequests, handler, recordInHandler: false);

        string betaJournal = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T200000.01.log");
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T20:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T20:00:01Z","event":"Location","StarSystem":"In-Flight Beta System","SystemAddress":404,"StarPos":[1,2,3]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = betaJournal,
            }
        );

        // Start processing so the unverified beta message is actively selected and mid-upload.
        Task processTask = publisher.ProcessPendingAsync();
        await betaUploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Beta confirmation arrives while the upload is in flight; the outbox must cancel and discard it.
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T20:00:02Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","build":"r332668/r0 ","Horizons":true,"Odyssey":true}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = betaJournal,
            }
        );
        await betaUploadCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await processTask.WaitAsync(TimeSpan.FromSeconds(5));

        // A subsequent live session's message must still deliver normally after the cancelled discard.
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """{"timestamp":"2026-11-17T20:10:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T20:10:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":true}"""
                    ),
                    Event(
                        """{"timestamp":"2026-11-17T20:10:02Z","event":"Location","StarSystem":"Subsequent Live System","SystemAddress":405,"StarPos":[4,5,6]}"""
                    ),
                ],
                Enabled = true,
                AllowPublishing = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                JournalPath = Path.Combine(Path.GetTempPath(), "Journal.2026-11-17T201000.01.log"),
            }
        );
        await publisher.ProcessPendingAsync();

        RecordedRequest uploaded = Assert.Single(completedRequests);
        Assert.Contains("\"Subsequent Live System\"", uploaded.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("In-Flight Beta System", uploaded.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LateBetaDetectionTombstonesDiscardedUploadsAcrossRestart()
    {
        string root = Path.Combine(Path.GetTempPath(), "SrvSurvey-EddnBetaTombstone-" + Guid.NewGuid().ToString("N"));
        string outboxPath = Path.Combine(root, "eddn-outbox.json");
        string storeFolder = outboxPath + ".d";
        string discardedPath = outboxPath + ".discarded";
        Directory.CreateDirectory(root);
        try
        {
            List<RecordedRequest> requests = [];
            string betaJournal = Path.Combine(root, "Journal.2026-11-17T210000.01.log");
            string? blockedPath = null;
            Action<string> deleteWithSimulatedLock = path =>
            {
                if (blockedPath is not null && string.Equals(path, blockedPath, StringComparison.Ordinal))
                {
                    throw new IOException("Simulated locked pending payload file.");
                }

                File.Delete(path);
            };
            string betaFile1;
            string betaFile2;
            using (
                var publisher = new EddnPublisher(
                    "2.0.95",
                    new EddnOutboxStorage(outboxPath, DeletePendingFile: deleteWithSimulatedLock),
                    new HttpClient(
                        new StubHandler(async request =>
                        {
                            requests.Add(await RecordAsync(request));
                            return new HttpResponseMessage(HttpStatusCode.OK);
                        })
                    ),
                    new Uri("https://live.example.test/upload/"),
                    automaticProcessing: false
                )
            )
            {
                await publisher.ApplyAsync(
                    new EddnApplyRequest
                    {
                        JournalEvents =
                        [
                            Event(
                                """{"timestamp":"2026-11-17T20:50:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}"""
                            ),
                            Event(
                                """{"timestamp":"2026-11-17T20:50:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Horizons":true,"Odyssey":true}"""
                            ),
                            Event(
                                """{"timestamp":"2026-11-17T20:50:02Z","event":"Location","StarSystem":"Kept Live System","SystemAddress":501,"StarPos":[1,2,3]}"""
                            ),
                        ],
                        Enabled = true,
                        AllowPublishing = true,
                        CommanderName = "Test Cmdr",
                        FrontierId = "F123",
                        JournalPath = Path.Combine(root, "Journal.2026-11-17T205000.01.log"),
                    }
                );

                await publisher.ApplyAsync(
                    new EddnApplyRequest
                    {
                        JournalEvents =
                        [
                            Event(
                                """{"timestamp":"2026-11-17T21:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.1.0","Odyssey":true}"""
                            ),
                            Event(
                                """{"timestamp":"2026-11-17T21:00:01Z","event":"Location","StarSystem":"Tombstoned Beta 1","SystemAddress":502,"StarPos":[4,5,6]}"""
                            ),
                            Event(
                                """{"timestamp":"2026-11-17T21:00:02Z","event":"FSDJump","StarSystem":"Tombstoned Beta 2","SystemAddress":503,"StarPos":[7,8,9]}"""
                            ),
                        ],
                        Enabled = true,
                        AllowPublishing = true,
                        CommanderName = "Test Cmdr",
                        FrontierId = "F123",
                        JournalPath = betaJournal,
                    }
                );

                string[] pendingFiles = Directory.GetFiles(storeFolder, "*.json");
                Assert.Equal(3, pendingFiles.Length);
                betaFile1 = pendingFiles.Single(path =>
                    File.ReadAllText(path).Contains("Tombstoned Beta 1", StringComparison.Ordinal)
                );
                betaFile2 = pendingFiles.Single(path =>
                    File.ReadAllText(path).Contains("Tombstoned Beta 2", StringComparison.Ordinal)
                );

                // Mark betaFile2 read-only to verify ClearReadOnlyAttribute, and fail deletion of betaFile1
                // deterministically regardless of OS or user privileges so a tombstone must survive restart.
                File.SetAttributes(betaFile2, FileAttributes.ReadOnly);
                blockedPath = betaFile1;

                await publisher.ApplyAsync(
                    new EddnApplyRequest
                    {
                        JournalEvents =
                        [
                            Event(
                                """{"timestamp":"2026-11-17T21:00:03Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123","build":"r332668/r0 ","Horizons":true,"Odyssey":true}"""
                            ),
                        ],
                        Enabled = true,
                        AllowPublishing = true,
                        CommanderName = "Test Cmdr",
                        FrontierId = "F123",
                        JournalPath = betaJournal,
                    }
                );

                Assert.Equal(1, publisher.PendingCount);
                Assert.True(File.Exists(betaFile1));
                Assert.False(File.Exists(betaFile2));
                Assert.True(File.Exists(discardedPath));
            }

            // Restart while betaFile1 deletion still fails: tombstoned file must NOT reload into pending.
            using (
                var restartedWhileBlocked = new EddnPublisher(
                    "2.0.95",
                    new EddnOutboxStorage(outboxPath, DeletePendingFile: deleteWithSimulatedLock),
                    new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)))),
                    new Uri("https://live.example.test/upload/"),
                    automaticProcessing: false
                )
            )
            {
                restartedWhileBlocked.SetEnabled(true);
                Assert.Equal(1, restartedWhileBlocked.PendingCount);
                Assert.True(File.Exists(betaFile1));
                Assert.True(File.Exists(discardedPath));
            }

            // Once unlocked, restarting purges the surviving beta payload file and removes the tombstone file.
            using (
                var restarted = new EddnPublisher(
                    "2.0.95",
                    new HttpClient(
                        new StubHandler(async request =>
                        {
                            requests.Add(await RecordAsync(request));
                            return new HttpResponseMessage(HttpStatusCode.OK);
                        })
                    ),
                    new Uri("https://live.example.test/upload/"),
                    outboxPath,
                    automaticProcessing: false
                )
            )
            {
                restarted.SetEnabled(true);
                Assert.False(File.Exists(betaFile1));
                Assert.False(File.Exists(betaFile2));
                Assert.False(File.Exists(discardedPath));
                await restarted.ProcessPendingAsync();
            }

            RecordedRequest uploaded = Assert.Single(requests);
            Assert.Contains("\"Kept Live System\"", uploaded.Content, StringComparison.Ordinal);
            Assert.DoesNotContain("Tombstoned Beta", uploaded.Content, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void DisposeCompletesWhenPublisherWasCreatedOnUiSynchronizationContext()
    {
        using var completed = new ManualResetEventSlim();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new NonPumpingSynchronizationContext());
            try
            {
                using EddnPublisher publisher = CreatePublisher([]);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                completed.Set();
            }
        })
        {
            IsBackground = true,
            Name = "EDDN UI-context disposal test",
        };

        thread.Start();

        Assert.True(
            completed.Wait(TimeSpan.FromSeconds(5)),
            "EDDN disposal deadlocked while waiting for its UI-context-bound writer."
        );
        Assert.Null(failure);
        Assert.True(thread.Join(TimeSpan.FromSeconds(1)));
    }

    private static async Task BootstrapAsync(EddnPublisher publisher, params JournalEventEnvelope[] additionalEvents)
    {
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents =
                [
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:00:00Z","event":"Fileheader","gameversion":"4.1.2.3","build":"r123/r0 "}
                        """
                    ),
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","Horizons":true,"Odyssey":true}
                        """
                    ),
                    Event(
                        """
                        {"timestamp":"2026-07-25T12:00:02Z","event":"Location","StarSystem":"Test A","SystemAddress":123,"StarPos":[1.5,-2,3]}
                        """
                    ),
                    .. additionalEvents,
                ],
                Status = null,
                Enabled = true,
                CommanderName = "Test Cmdr",
                FrontierId = "F123",
                GameVersion = "4.1.2.3",
                GameBuild = "r123/r0 ",
                AllowPublishing = false,
            }
        );
    }

    private static JournalEventEnvelope CodexEvent(string timestamp)
    {
        return Event(
            $$"""
            {"timestamp":"{{timestamp}}","event":"CodexEntry","System":"Test A","SystemAddress":123,"EntryID":10,"Name":"$Codex_Ent_Bacterial_01_Name;","Region":"$Codex_RegionName_18;","Category":"$Codex_Category_Biology;","BodyID":4,"IsNewEntry":true,"NewTraitsDiscovered":true}
            """
        );
    }

    private static JournalEventEnvelope Event(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? result, out string? error), error);
        return result!;
    }

    private static EddnPublisher CreatePublisher(
        List<RecordedRequest> requests,
        HttpMessageHandler? handler = null,
        bool recordInHandler = true
    )
    {
        handler ??= new StubHandler(async request =>
        {
            if (recordInHandler)
            {
                requests.Add(await RecordAsync(request));
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        return new EddnPublisher(
            "2.0.95",
            new HttpClient(handler),
            new Uri("https://live.example.test/upload/"),
            Path.Combine(Path.GetTempPath(), "SrvSurvey-EddnPublisherTests-" + Guid.NewGuid().ToString("N") + ".json"),
            automaticProcessing: false
        );
    }

    private static async Task<RecordedRequest> RecordAsync(HttpRequestMessage request)
    {
        HttpContent requestContent = request.Content!;
        byte[] bytes = await requestContent.ReadAsByteArrayAsync();
        string content;
        if (requestContent.Headers.ContentEncoding.Contains("gzip"))
        {
            using var input = new MemoryStream(bytes);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);
            content = await reader.ReadToEndAsync();
        }
        else
        {
            content = System.Text.Encoding.UTF8.GetString(bytes);
        }

        return new RecordedRequest(
            request.Method,
            request.RequestUri!,
            request.Version,
            requestContent.Headers.ContentType?.ToString() ?? string.Empty,
            string.Join(',', requestContent.Headers.ContentEncoding),
            request.Headers.Authorization?.ToString(),
            content
        );
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri Uri,
        Version Version,
        string ContentType,
        string ContentEncoding,
        string? Authorization,
        string Content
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

    private sealed class CancellableStubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            return response(request, cancellationToken);
        }
    }

    private sealed class NonPumpingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }
}
