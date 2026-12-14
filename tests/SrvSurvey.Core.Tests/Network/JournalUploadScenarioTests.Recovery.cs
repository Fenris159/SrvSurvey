using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Newtonsoft.Json.Linq;
using SrvSurvey.Core.EdAstro;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Network;

namespace SrvSurvey.Core.Tests.Network;

public sealed partial class JournalUploadScenarioTests
{
    /// <summary>Freed dictionary slots cannot move a held report ahead of released work after a real durable restart.</summary>
    [Theory]
    [InlineData("EDSM")]
    [InlineData("Inara")]
    [InlineData("EDAstro")]
    public async Task RecoveredReleasedReportsAreDeliveredBeforeLaterHeldReports(string provider)
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.recovery.log");
        await File.WriteAllTextAsync(
            journal,
            """
            {"timestamp":"2026-10-12T12:00:00Z","event":"Fileheader","Odyssey":true,"gameversion":"4.1.0.100"}
            {"timestamp":"2026-10-12T12:00:00Z","event":"LoadGame","Commander":"Explorer","FID":"F123","Odyssey":true}
            """ + "\n"
        );
        JournalMonitorUpdate bootstrap = await new JournalDirectoryMonitor(directory, "F123").PollAsync();
        string privacyPath = Path.Combine(directory, "stealth.json");
        uploadPrivacy = new(privacyPath, true);
        uploadPrivacy.Observe(bootstrap.JournalEvents, false);
        uploadPrivacy.Observe([StealthEvent("Docked", 3, "\"StationName\":\"Safe port\"")], true);
        SeedPartiallyCompletedRecovery(provider, journal);
        uploadPrivacy = new(privacyPath, true);
        uploadPrivacy.Observe(bootstrap.JournalEvents, false);

        var recovery = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var http = new HttpClient(recovery))
        {
            await Run(provider, http, bootstrap, null);
        }
        Assert.Contains(recovery.Posts, body => body.Contains("Released before docking", StringComparison.Ordinal));
        Assert.DoesNotContain(recovery.Posts, body => body.Contains("Held after docking", StringComparison.Ordinal));
        Assert.DoesNotContain(recovery.Posts, body => body.Contains("Already acknowledged", StringComparison.Ordinal));

        clock.Now += TimeSpan.FromHours(1);
        uploadPrivacy.Observe([StealthEvent("Docked", 5, "\"StationName\":\"Next port\"")], true);
        var nextDocking = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using var resumedHttp = new HttpClient(nextDocking);
        await Run(provider, resumedHttp, bootstrap, null);
        Assert.Contains(nextDocking.Posts, body => body.Contains("Held after docking", StringComparison.Ordinal));
        Assert.DoesNotContain(
            nextDocking.Posts,
            body => body.Contains("Released before docking", StringComparison.Ordinal)
        );
    }

    /// <summary>Replays an acknowledgement and a later capture to reproduce dictionary-slot reuse in the append log.</summary>
    private void SeedPartiallyCompletedRecovery(string provider, string journal)
    {
        string identityProperty = provider == "EDAstro" ? "Identity" : "UploadIdentity";
        string owner = provider switch
        {
            "Inara" => "F123:EXPLORER",
            "EDSM" => "F123:EXPLORER EDSM",
            _ => "EXPLORER",
        };
        using var outbox = new JournalUploadOutbox<JObject>(
            Path.Combine(directory, "uploads"),
            provider.ToLowerInvariant(),
            item => item.Value<string>(identityProperty)!,
            _ => true,
            _ => { }
        );
        Assert.True(outbox.TryOpen(owner, out _));
        outbox.Enqueue([
            RecoveryReport(provider, journal, "A", 1, "Already acknowledged"),
            RecoveryReport(provider, journal, "B", 2, "Released before docking"),
        ]);
        outbox.Complete(["A"]);
        // The new report reuses the completed report's dictionary slot. Replaying
        // this durable history therefore recovers C before the older retained B.
        outbox.Enqueue([RecoveryReport(provider, journal, "C", 4, "Held after docking")]);
    }

    /// <summary>Creates each provider's private persisted report shape without bypassing durable recovery.</summary>
    private static JObject RecoveryReport(string provider, string journal, string identity, int second, string system)
    {
        string name = provider == "EDAstro" ? "ScanOrganic" : "FSDJump";
        JournalEventEnvelope entry = StealthEvent(
            name,
            second,
            $$"""
            "StarSystem":"{{system}}","SystemAddress":42,"StarPos":[0,0,0],"JumpDist":1
            """
        );
        if (provider == "Inara")
        {
            return new JObject
            {
                ["UploadIdentity"] = identity,
                ["Name"] = "addCommanderTravelFSDJump",
                ["Timestamp"] = entry.Payload.GetProperty("timestamp").GetString(),
                ["Data"] = new JObject { ["starsystemName"] = system },
            };
        }
        if (provider == "EDSM")
        {
            return new JObject
            {
                ["UploadIdentity"] = identity,
                ["EventName"] = name,
                ["RawJson"] = entry.RawJson,
                ["GameVersion"] = "4.1.0.100",
                ["GameBuild"] = "r300000",
            };
        }
        return new JObject
        {
            ["Identity"] = identity,
            ["Session"] = "Explorer\n" + journal,
            ["Odyssey"] = true,
            ["Json"] = entry.RawJson,
            ["QueuedAt"] = entry.Timestamp,
        };
    }

    [Theory]
    [InlineData("EDSM", true)]
    [InlineData("EDAstro", false)]
    [InlineData("VoxStellar", true)]
    public async Task IdenticalObservationsFollowEachProvidersContentAcknowledgement(
        string provider,
        bool confirmedContent
    )
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.2026-10-12T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            "{\"event\":\"LoadGame\",\"timestamp\":\"2026-10-12T12:00:00Z\",\"Commander\":\"Explorer\",\"FID\":\"F123\",\"Odyssey\":true}\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        string observation =
            provider == "EDAstro"
                ? "{\"event\":\"ScanOrganic\",\"timestamp\":\"2026-10-12T12:00:01Z\",\"ScanType\":\"Sample\",\"Genus\":\"$Genus_Name;\",\"Species\":\"$Species_Name;\",\"SystemAddress\":10477373803,\"Body\":4}\n"
                : "{\"event\":\"FSDJump\",\"timestamp\":\"2026-10-12T12:00:01Z\",\"StarSystem\":\"Sol\",\"SystemAddress\":10477373803,\"StarPos\":[0,0,0]}\n";
        await File.AppendAllTextAsync(journal, observation + observation);
        JournalMonitorUpdate live = await monitor.PollAsync();
        var first = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var client = new HttpClient(first))
        {
            await Run(provider, client, bootstrap, live);
        }
        Assert.Equal(1, ObservationCount(provider, Assert.Single(first.Posts)));

        clock.Now += TimeSpan.FromHours(1);
        var restartedMonitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate restarted = await restartedMonitor.PollAsync();
        await File.AppendAllTextAsync(journal, observation);
        JournalMonitorUpdate duplicate = await restartedMonitor.PollAsync();
        var second = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var client = new HttpClient(second))
        {
            await Run(provider, client, restarted, duplicate);
        }
        if (confirmedContent)
        {
            Assert.Empty(second.Posts);
        }
        else
        {
            Assert.Equal(1, ObservationCount(provider, Assert.Single(second.Posts)));
        }

        clock.Now += TimeSpan.FromHours(1);
        await File.AppendAllTextAsync(journal, observation.Replace("12:00:01", "12:00:02", StringComparison.Ordinal));
        JournalMonitorUpdate changed = await restartedMonitor.PollAsync();
        var third = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var client = new HttpClient(third))
        {
            await Run(provider, client, restarted, changed);
        }
        Assert.Equal(1, ObservationCount(provider, Assert.Single(third.Posts)));
    }

    [Fact]
    public async Task EdsmKeepsDistinctIdenticalPersonalTransactions()
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.2026-10-12T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            "{\"event\":\"LoadGame\",\"timestamp\":\"2026-10-12T12:00:00Z\",\"Commander\":\"Explorer\",\"FID\":\"F123\",\"Odyssey\":true}\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        const string trade =
            "{\"event\":\"MarketSell\",\"timestamp\":\"2026-10-12T12:00:01Z\",\"Type\":\"gold\",\"Count\":2,\"SellPrice\":1000}\n";
        await File.AppendAllTextAsync(journal, trade + trade);
        var handler = new ProviderHandler("EDSM", HttpStatusCode.OK);
        using var client = new HttpClient(handler);
        await Run("EDSM", client, bootstrap, await monitor.PollAsync());
        Assert.Equal(2, ObservationCount("EDSM", Assert.Single(handler.Posts)));
    }

    private static int ObservationCount(string provider, string body) =>
        provider switch
        {
            "EDSM" => JsonNode.Parse(body[(body.IndexOf("message=", StringComparison.Ordinal) + 8)..])!.AsArray().Count,
            "EDAstro" => JsonNode.Parse(body)!.AsArray().Count - 1,
            "VoxStellar" => JsonNode.Parse(body)!["data"]!["event"]!.GetValue<string>() == "FSDJump" ? 1 : 0,
            _ => throw new ArgumentOutOfRangeException(nameof(provider)),
        };

    [Fact]
    public async Task EdAstroAggregateAcceptanceDoesNotClaimIndividualSurveySuccess()
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.2026-10-12T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            """{"event":"LoadGame","timestamp":"2026-10-12T12:00:00Z","Commander":"Explorer","FID":"F123","Odyssey":true}"""
                + "\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        const string scan =
            """{"event":"ScanOrganic","timestamp":"2026-10-12T12:00:02Z","ScanType":"Sample","Genus":"$Genus_Name;","Species":"$Species_Name;","SystemAddress":10477373803,"Body":4}""";
        await File.AppendAllTextAsync(
            journal,
            """{"event":"Docked","timestamp":"2026-10-12T12:00:01Z","StarSystem":"Sol","StationName":"Galileo","MarketID":128666762}"""
                + "\n"
                + scan
                + "\n"
        );
        var first = new ProviderHandler("EDAstro", HttpStatusCode.OK)
        {
            EdAstroEvents = "[\"Docked\",\"ScanOrganic\"]",
        };
        using (var client = new HttpClient(first))
        {
            await Run("EDAstro", client, bootstrap, await monitor.PollAsync());
        }
        Assert.Equal(3, JsonNode.Parse(Assert.Single(first.Posts))!.AsArray().Count);

        clock.Now += TimeSpan.FromHours(1);
        var restarted = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate recovered = await restarted.PollAsync();
        await File.AppendAllTextAsync(journal, scan + "\n");
        var next = new ProviderHandler("EDAstro", HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var client = new HttpClient(next))
        {
            await Run("EDAstro", client, recovered, await restarted.PollAsync());
        }
        JsonArray submitted = JsonNode.Parse(Assert.Single(next.Posts))!.AsArray();
        Assert.Equal(2, submitted.Count);
        Assert.Equal("ScanOrganic", submitted[1]!["event"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(500)]
    [InlineData(501)]
    public async Task EdsmProcessingFailuresDoNotBecomeAcceptedContentReceipts(int eventStatus)
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.2026-10-12T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            """{"event":"LoadGame","timestamp":"2026-10-12T12:00:00Z","Commander":"Explorer","FID":"F123","Odyssey":true}"""
                + "\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        const string observation =
            """{"event":"FSDJump","timestamp":"2026-10-12T12:00:01Z","StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0]}""";
        await File.AppendAllTextAsync(journal, observation + "\n");
        var first = new ProviderHandler("EDSM", HttpStatusCode.OK) { EdsmEventStatus = eventStatus };
        using (var client = new HttpClient(first))
        {
            await Run("EDSM", client, bootstrap, await monitor.PollAsync());
        }
        Assert.Equal(1, ObservationCount("EDSM", Assert.Single(first.Posts)));

        clock.Now += TimeSpan.FromHours(1);
        var restarted = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate recovered = await restarted.PollAsync();
        await File.AppendAllTextAsync(journal, observation + "\n");
        var next = new ProviderHandler("EDSM", HttpStatusCode.OK);
        using (var client = new HttpClient(next))
        {
            await Run("EDSM", client, recovered, await restarted.PollAsync());
        }
        Assert.Equal(1, ObservationCount("EDSM", Assert.Single(next.Posts)));
    }

    /// <summary>Explicit removal clears retained authenticated uploads even after a temporary blank-key apply paused the sender.</summary>
    [Theory]
    [InlineData("Inara")]
    [InlineData("EDSM")]
    public async Task ExplicitCredentialRemovalRetiresReportsAfterTemporaryCredentialFailure(string provider)
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.2026-10-13T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            "{\"timestamp\":\"2026-10-13T12:00:00Z\",\"event\":\"LoadGame\",\"Commander\":\"Explorer\",\"FID\":\"F123\",\"Odyssey\":true}\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        await File.AppendAllTextAsync(
            journal,
            "{\"timestamp\":\"2026-10-13T12:00:01Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sol\",\"SystemAddress\":10477373803,\"StarPos\":[0,0,0],\"JumpDist\":12.5}\n"
        );
        var failed = new ProviderHandler(provider, HttpStatusCode.ServiceUnavailable);
        using (var http = new HttpClient(failed))
        {
            await Run(
                provider,
                http,
                bootstrap,
                await monitor.PollAsync(),
                missingCredentials: true,
                discardRetainedReports: true
            );
        }
        Assert.Contains(failed.Posts, body => body.Contains(ExpectedEvent(provider), StringComparison.Ordinal));
        clock.Now += TimeSpan.FromHours(1);
        var restored = new ProviderHandler(provider, HttpStatusCode.OK);
        using var restoredHttp = new HttpClient(restored);
        await Run(provider, restoredHttp, await new JournalDirectoryMonitor(directory, "F123").PollAsync(), null);
        Assert.DoesNotContain(restored.Posts, body => body.Contains(ExpectedEvent(provider), StringComparison.Ordinal));
    }

    /// <summary>An unexpected foreign identity cannot relabel the remainder of a monitored batch under the current account.</summary>
    [Theory]
    [InlineData("Inara")]
    [InlineData("EDSM")]
    public async Task ForeignCommanderBoundaryCannotRelabelFollowingEvents(string provider)
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.Identity.log");
        await File.WriteAllTextAsync(
            journal,
            "{\"timestamp\":\"2026-10-14T12:00:00Z\",\"event\":\"LoadGame\",\"Commander\":\"Explorer\",\"FID\":\"F123\",\"Odyssey\":true}\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        await File.AppendAllTextAsync(
            journal,
            """
            {"timestamp":"2026-10-14T12:00:01Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":1,"StarPos":[0,0,0],"JumpDist":1}
            {"timestamp":"2026-10-14T12:00:02Z","event":"LoadGame","Commander":"Other","FID":"F999","Odyssey":true}
            {"timestamp":"2026-10-14T12:00:03Z","event":"FSDJump","StarSystem":"Foreign System","SystemAddress":2,"StarPos":[1,0,0],"JumpDist":1}

            """
        );
        var handler = new ProviderHandler(provider, HttpStatusCode.OK);
        using var client = new HttpClient(handler);
        await Run(provider, client, bootstrap, await monitor.PollAsync());
        Assert.Contains(handler.Posts, body => body.Contains("Sol", StringComparison.Ordinal));
        Assert.All(handler.Posts, body => Assert.DoesNotContain("Foreign System", body, StringComparison.Ordinal));
    }

    /// <summary>Legacy reports preserve their original uploader and shared opt-out while new commanders use independent queues.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyEddnQueueDrainsWithoutRelabelingTheCommander(bool otherProfileOptedOut)
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.Legacy.log");
        await File.WriteAllTextAsync(
            journal,
            "{\"timestamp\":\"2026-10-14T12:00:00Z\",\"event\":\"LoadGame\",\"Commander\":\"Explorer\",\"FID\":\"F123\",\"Odyssey\":true}\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        await File.AppendAllTextAsync(
            journal,
            "{\"timestamp\":\"2026-10-14T12:00:01Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sol\",\"SystemAddress\":1,\"StarPos\":[0,0,0],\"JumpDist\":1}\n"
        );
        using (var failed = new HttpClient(new ProviderHandler("EDDN", HttpStatusCode.ServiceUnavailable)))
        {
            await Run("EDDN", failed, bootstrap, await monitor.PollAsync());
        }
        clock.Now += TimeSpan.FromHours(1);
        var handler = new ProviderHandler("EDDN", HttpStatusCode.OK);
        using var client = new HttpClient(handler);
        using var publisher = new EddnCommanderPublisher(
            "2.1.3.0",
            Path.Combine(directory, "accounts"),
            Path.Combine(directory, "uploads", "eddn.json"),
            client,
            utcNow: () => clock.Now,
            automaticProcessing: false
        );
        using var other = new EddnCommanderPublisher(
            "2.1.3.0",
            Path.Combine(directory, "other-profile"),
            Path.Combine(directory, "uploads", "eddn.json"),
            client,
            automaticProcessing: false
        );
        other.SetEnabled(!otherProfileOptedOut);
        await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents = [],
                FrontierId = "F999",
                CommanderName = "Other",
                Enabled = true,
            }
        );
        await publisher.FlushAsync();
        if (otherProfileOptedOut)
        {
            Assert.Empty(handler.Posts);
            return;
        }
        string body = Assert.Single(handler.Posts);
        Assert.Contains("Explorer", body, StringComparison.Ordinal);
        Assert.Contains("Sol", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Other", body, StringComparison.Ordinal);
    }

    /// <summary>Selected accounts recover without journal activity, preserve suspension, and leave other commanders' leases available.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedEddnAccountRecoversWithoutJournalActivity(bool suspended)
    {
        string accounts = Path.Combine(directory, "accounts");
        string legacy = Path.Combine(directory, "legacy.json");
        Assert.True(
            JournalEventEnvelope.TryParse(
                """{"timestamp":"2026-10-14T12:00:01Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":1,"StarPos":[0,0,0],"JumpDist":1}""",
                out JournalEventEnvelope? entry,
                out string? error
            ),
            error
        );
        using (var client = new HttpClient(new ProviderHandler("EDDN", HttpStatusCode.ServiceUnavailable)))
        using (var failed = new EddnCommanderPublisher("2.1.3.0", accounts, legacy, client, automaticProcessing: false))
        {
            foreach ((string fid, string name) in new[] { ("F123", "Explorer"), ("F999", "Other") })
            {
                await failed.ApplyAsync(
                    new EddnApplyRequest
                    {
                        JournalEvents = [entry!],
                        FrontierId = fid,
                        CommanderName = name,
                        JournalPath = Path.Combine(directory, "Journal." + fid + ".log"),
                        GameVersion = "4.1.0.100",
                        Enabled = true,
                        AllowPublishing = true,
                    }
                );
            }
            await failed.FlushAsync();
        }
        clock.Now += TimeSpan.FromHours(1);
        var handler = new ProviderHandler("EDDN", HttpStatusCode.OK);
        using var http = new HttpClient(handler);
        using var restored = new EddnCommanderPublisher(
            "2.1.3.0",
            accounts,
            legacy,
            http,
            utcNow: () => clock.Now,
            automaticProcessing: false
        );
        restored.SetEnabled(true);
        restored.SetSuspended(suspended);
        restored.RestorePendingAccount(null);
        restored.RestorePendingAccount("missing");
        restored.RestorePendingAccount("f123");
        restored.RestorePendingAccount("F123");
        await restored.FlushAsync();
        Assert.Equal(suspended ? 0 : 1, handler.Posts.Count);
        restored.SetSuspended(false);
        await restored.FlushAsync();
        Assert.Contains("Explorer", Assert.Single(handler.Posts), StringComparison.Ordinal);
        var otherHandler = new ProviderHandler("EDDN", HttpStatusCode.OK);
        using var otherHttp = new HttpClient(otherHandler);
        using var other = new EddnCommanderPublisher(
            "2.1.3.0",
            accounts,
            legacy,
            otherHttp,
            utcNow: () => clock.Now,
            automaticProcessing: false
        );
        other.SetEnabled(true);
        other.RestorePendingAccount("F999");
        await other.FlushAsync();
        Assert.Contains("Other", Assert.Single(otherHandler.Posts), StringComparison.Ordinal);
        await restored.FlushAsync();
        Assert.Single(handler.Posts);
        restored.Dispose();
        restored.RestorePendingAccount("F999");
    }

    /// <summary>A missing identity cannot create an account queue, and disposed routing cannot restart delivery.</summary>
    [Fact]
    public async Task EddnRoutingRequiresIdentityAndStopsAfterDisposal()
    {
        using var client = new HttpClient(new ProviderHandler("EDDN", HttpStatusCode.OK));
        using var publisher = new EddnCommanderPublisher(
            "2.1.3.0",
            Path.Combine(directory, "accounts"),
            Path.Combine(directory, "legacy.json"),
            client,
            automaticProcessing: false
        );
        EddnPublicationResult missing = await publisher.ApplyAsync(
            new EddnApplyRequest { JournalEvents = [], Enabled = true }
        );
        Assert.Empty(missing.Published);
        publisher.Dispose();
        publisher.SetEnabled(true);
        publisher.SetSuspended(false);
        EddnPublicationResult stopped = await publisher.ApplyAsync(
            new EddnApplyRequest
            {
                JournalEvents = [],
                FrontierId = "F123",
                Enabled = true,
            }
        );
        Assert.Empty(stopped.Published);
    }

    /// <summary>A failed durable append stays local, reports the failure, and cannot stop later journal capture.</summary>
    [Theory]
    [InlineData("EDAstro")]
    [InlineData("VoxStellar")]
    public async Task CaptureStorageFailureDoesNotStopJournalProcessing(string provider)
    {
        var handler = new ProviderHandler(provider, HttpStatusCode.OK);
        using var http = new HttpClient(handler);
        string storage = Path.Combine(directory, "uploads");
        string eventName = provider == "EDAstro" ? "Docked" : "FSDJump";
        Assert.True(
            JournalEventEnvelope.TryParse(
                "{\"timestamp\":\"2026-10-13T12:00:00Z\",\"event\":\""
                    + eventName
                    + "\",\"StarSystem\":\"Sol\",\"StationName\":\"Galileo\"}",
                out JournalEventEnvelope? parsed,
                out string? error
            ),
            error
        );
        JournalEventEnvelope entry = parsed! with { SourceRecordIdentity = "Journal.Review.log:100" };
        if (provider == "EDAstro")
        {
            var warnings = new List<string>();
            using var publisher = new EdAstroPublisher(
                "2.1.3.0",
                http,
                log: warnings.Add,
                utcNow: () => clock.Now,
                automaticProcessing: false,
                trafficBudget: new EdAstroTrafficBudget(),
                outboxDirectory: storage
            );
            publisher.SetEnabled(true);
            publisher.Apply(new([], "Explorer", "Journal.Review.log", true, false, true));
            string blocked = BlockUploadLog(storage, "edastro");
            publisher.Apply(new([entry], "Explorer", "Journal.Review.log", true, true, true));
            Assert.Contains(warnings, warning => warning.Contains("persist", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(handler.Posts);
            Directory.Delete(blocked);
            publisher.Apply(new([entry], "Explorer", "Journal.Review.log", true, true, true));
            await publisher.FlushAsync();
            clock.Now += TimeSpan.FromSeconds(10);
            await publisher.FlushAsync();
        }
        else
        {
            using var publisher = new VoxStellarPublisher(
                "2.1.3.0",
                "signing-key",
                new VoxStellarPublisherOptions
                {
                    Client = http,
                    BatchInterval = TimeSpan.Zero,
                    OutboxDirectory = storage,
                }
            );
            await publisher.ApplyAsync(
                new()
                {
                    JournalEvents = [],
                    CommanderName = "Explorer",
                    Enabled = true,
                    AllowPublishing = false,
                }
            );
            string blocked = BlockUploadLog(storage, "voxstellar");
            VoxStellarPublicationResult failed = await publisher.ApplyAsync(
                new()
                {
                    JournalEvents = [entry, entry],
                    CommanderName = "Explorer",
                    Enabled = true,
                    AllowPublishing = true,
                }
            );
            Assert.Empty(failed.QueuedEventNames);
            Assert.Contains(failed.Warnings, warning => warning.Contains("2 event(s)", StringComparison.Ordinal));
            Assert.Empty(handler.Posts);
            Directory.Delete(blocked);
            VoxStellarPublicationResult queued = await publisher.ApplyAsync(
                new()
                {
                    JournalEvents = [entry],
                    CommanderName = "Explorer",
                    Enabled = true,
                    AllowPublishing = true,
                }
            );
            Assert.Single(queued.QueuedEventNames);
        }
        Assert.Single(handler.Posts);
    }

    /// <summary>Blocks the actual leased log path without replacing the storage implementation with a mock.</summary>
    private static string BlockUploadLog(string storage, string provider)
    {
        string lease = Assert.Single(Directory.GetFiles(Path.Combine(storage, provider), "*.jsonl.lease"));
        string path = lease[..^".lease".Length];
        Directory.CreateDirectory(path);
        return path;
    }

    [Theory]
    [InlineData("EDDN")]
    [InlineData("Inara")]
    [InlineData("EDSM")]
    [InlineData("EDAstro")]
    public async Task StealthHoldsAcrossRestartAndOnlyReleasesTheDockedExpedition(string provider)
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.stealth.log");
        await File.WriteAllTextAsync(
            journal,
            """
            {"timestamp":"2026-10-12T12:00:00Z","event":"Fileheader","Odyssey":true,"gameversion":"4.1.0.100"}
            {"timestamp":"2026-10-12T12:00:00Z","event":"LoadGame","Commander":"Explorer","FID":"F123","Odyssey":true}
            """ + "\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        string captured = provider == "EDAstro" ? "ScanOrganic" : "FSDJump";
        await File.AppendAllTextAsync(
            journal,
            $$"""{"timestamp":"2026-10-12T12:00:01Z","event":"{{captured}}","StarSystem":"Secret first discovery","SystemAddress":42,"StarPos":[1,0,0],"JumpDist":12.5} """
                + "\n"
        );
        JournalMonitorUpdate live = await monitor.PollAsync();
        string policyPath = Path.Combine(directory, "stealth.json");
        uploadPrivacy = new(policyPath, true);
        uploadPrivacy.Observe(bootstrap.JournalEvents, false);
        var blocked = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var http = new HttpClient(blocked))
        {
            await Run(provider, http, bootstrap, live);
        }
        Assert.Empty(blocked.Posts);

        clock.Now += TimeSpan.FromHours(1);
        uploadPrivacy = new(policyPath, true);
        JournalMonitorUpdate reopened = await new JournalDirectoryMonitor(directory, "F123").PollAsync();
        uploadPrivacy.Observe(reopened.JournalEvents, false);
        var stillBlocked = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var http = new HttpClient(stillBlocked))
        {
            await Run(provider, http, reopened, null);
        }
        Assert.Empty(stillBlocked.Posts);
        uploadPrivacy.Observe([StealthEvent("Docked", 2, "\"StationName\":\"Safe port\"")], true);
        var released = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var http = new HttpClient(released))
        {
            await Run(provider, http, reopened, null);
        }
        Assert.Contains(released.Posts, body => body.Contains("Secret first discovery", StringComparison.Ordinal));

        clock.Now += TimeSpan.FromHours(1);
        await File.AppendAllTextAsync(
            journal,
            $$"""{"timestamp":"2026-10-12T12:00:03Z","event":"{{captured}}","StarSystem":"Secret next expedition","SystemAddress":43,"StarPos":[1,0,0],"JumpDist":1} """
                + "\n"
        );
        var next = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var http = new HttpClient(next))
        {
            await Run(provider, http, bootstrap, await monitor.PollAsync());
        }
        Assert.DoesNotContain(next.Posts, body => body.Contains("Secret next expedition", StringComparison.Ordinal));
        uploadPrivacy.SetEnabled(false);
        clock.Now += TimeSpan.FromHours(1);
        var resumed = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using (var http = new HttpClient(resumed))
        {
            await Run(provider, http, reopened, null);
        }
        Assert.Contains(resumed.Posts, body => body.Contains("Secret next expedition", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("EDDN")]
    [InlineData("Inara")]
    [InlineData("EDSM")]
    [InlineData("EDAstro")]
    public async Task EnablingStealthCancelsAnActiveRequestAndKeepsItsDurableReports(string provider)
    {
        Directory.CreateDirectory(directory);
        string journal = Path.Combine(directory, "Journal.cancel-stealth.log");
        await File.WriteAllTextAsync(
            journal,
            """{"timestamp":"2026-10-12T12:00:00Z","event":"LoadGame","Commander":"Explorer","FID":"F123","Odyssey":true}"""
                + "\n"
        );
        var monitor = new JournalDirectoryMonitor(directory, "F123");
        JournalMonitorUpdate bootstrap = await monitor.PollAsync();
        string name = provider == "EDAstro" ? "ScanOrganic" : "FSDJump";
        await File.AppendAllTextAsync(
            journal,
            $$"""{"timestamp":"2026-10-12T12:00:01Z","event":"{{name}}","StarSystem":"Unsent discovery","SystemAddress":42,"StarPos":[1,0,0],"JumpDist":5}"""
                + "\n"
        );
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        uploadPrivacy = new(Path.Combine(directory, "stealth.json"), false);
        var handler = new ProviderHandler(provider, HttpStatusCode.OK)
        {
            EdAstroEvents = "[\"ScanOrganic\"]",
            BeforePost = async token =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
        };
        using (var http = new HttpClient(handler))
        {
            Task pending = Run(provider, http, bootstrap, await monitor.PollAsync());
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            uploadPrivacy.SetEnabled(true);
            await pending.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Empty(handler.Posts);
        }
        clock.Now += TimeSpan.FromHours(1);
        uploadPrivacy.Observe(bootstrap.JournalEvents, false);
        uploadPrivacy.Observe([StealthEvent("Docked", 2, "\"StationName\":\"Port\"")], true);
        var released = new ProviderHandler(provider, HttpStatusCode.OK) { EdAstroEvents = "[\"ScanOrganic\"]" };
        using var recovery = new HttpClient(released);
        await Run(provider, recovery, bootstrap, null);
        Assert.Contains(released.Posts, body => body.Contains("Unsent discovery", StringComparison.Ordinal));
    }

    private static JournalEventEnvelope StealthEvent(string name, int second, string fields)
    {
        Assert.True(
            JournalEventEnvelope.TryParse(
                $$"""{"timestamp":"2026-10-12T12:00:{{second.ToString("00", CultureInfo.InvariantCulture)}}Z","event":"{{name}}",{{fields}}} """,
                out JournalEventEnvelope? entry,
                out _
            )
        );
        return entry!;
    }
}
