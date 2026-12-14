using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Tests;

public sealed partial class JournalDirectoryMonitorTests
{
    [DirectoryAliasFact]
    public async Task AChangedConfiguredAliasIsReportedWithoutReplayingThePhysicalJournal()
    {
        string real = Path.Combine(temporaryDirectory, "physical");
        string alias = Path.Combine(temporaryDirectory, "preferred-profile");
        Directory.CreateDirectory(real);
        string journal = Path.Combine(real, "Journal.2026-11-03T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            "{\"timestamp\":\"2026-11-03T12:00:00Z\",\"event\":\"Commander\",\"FID\":\"F123\",\"Name\":\"Test\"}\n"
        );
        var monitor = new JournalDirectoryMonitor([alias, real], "F123");
        Assert.Equal(real, (await monitor.PollAsync()).ConfiguredJournalDirectory);
        Assert.False((await monitor.PollAsync()).HasChanges);
        Directory.CreateSymbolicLink(alias, real);
        JournalMonitorUpdate changed = await monitor.PollAsync();
        Assert.Equal(journal, changed.JournalPath);
        Assert.Equal(alias, changed.ConfiguredJournalDirectory);
        Assert.Empty(changed.JournalEvents);
        Assert.True(changed.HasChanges);
        Assert.False((await monitor.PollAsync()).HasChanges);
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class DirectoryAliasFactAttribute : FactAttribute
    {
        public DirectoryAliasFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            string probe = Path.Combine(Path.GetTempPath(), $"SrvSurvey-alias-capability-{Guid.NewGuid():N}");
            Directory.CreateDirectory(probe);
            try
            {
                string target = Path.Combine(probe, "target");
                Directory.CreateDirectory(target);
                Directory.CreateSymbolicLink(Path.Combine(probe, "alias"), target);
            }
            catch (UnauthorizedAccessException)
            {
                Skip = "Directory aliases require Windows developer mode or symbolic-link privilege.";
            }
            finally
            {
                Directory.Delete(probe, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedCommanderFollowsVerifiedPartsWithoutResettingOrReplayingItsSession(bool rotate)
    {
        Directory.CreateDirectory(temporaryDirectory);
        string first = Path.Combine(temporaryDirectory, "Journal.2026-11-03T050000.01.log");
        string next = Path.Combine(temporaryDirectory, "Journal.2026-11-03T050000.02.log");
        await File.WriteAllTextAsync(
            first,
            """
            {"timestamp":"2026-11-03T05:00:00Z","event":"Fileheader","part":1,"Odyssey":true}
            {"timestamp":"2026-11-03T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            {"timestamp":"2026-11-03T05:00:02Z","event":"Location","StarSystem":"Sol","Body":"Earth","BodyType":"Planet"}
            """ + "\n"
        );
        var monitor = new JournalDirectoryMonitor(temporaryDirectory, "F123");
        var state = new JournalSessionState();
        if (rotate)
        {
            foreach (JournalEventEnvelope entry in (await monitor.PollAsync()).JournalEvents)
            {
                state.Apply(entry);
            }
            await File.AppendAllTextAsync(first, "{\"timestamp\":\"2026-11-03T05:00:59Z\",\"event\":\"Screenshot\"}\n");
        }
        await File.WriteAllTextAsync(
            next,
            """
            {"timestamp":"2026-11-03T05:01:00Z","event":"Fileheader","part":2,"Odyssey":true}
            {"timestamp":"2026-11-03T05:01:01Z","event":"FuelScoop","Total":10}
            """ + "\n"
        );
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 11, 3, 5, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(next, new DateTime(2026, 11, 3, 5, 1, 0, DateTimeKind.Utc));
        JournalMonitorUpdate update = await monitor.PollAsync();
        Assert.Equal(next, update.JournalPath);
        Assert.False(update.IsAwaitingCommanderIdentity);
        foreach (JournalEventEnvelope entry in update.JournalEvents)
        {
            state.Apply(entry);
        }
        Assert.Equal("F123", state.FrontierId);
        Assert.Equal("Sol", state.SystemName);
        Assert.Equal("Earth", state.BodyName);
        Assert.False(state.IsAtMainMenu);
        Assert.Equal(
            rotate ? ["Screenshot", "FuelScoop"] : ["Fileheader", "Commander", "Location", "FuelScoop"],
            update.JournalEvents.Select(entry => entry.EventName)
        );
        Assert.False((await monitor.PollAsync()).HasChanges);
    }

    [Theory]
    [InlineData("03", 3)]
    [InlineData("02", 3)]
    public async Task MissingOrMismatchedContinuationPartsNeverBorrowCommanderIdentity(string suffix, int headerPart)
    {
        Directory.CreateDirectory(temporaryDirectory);
        string first = Path.Combine(temporaryDirectory, "Journal.2026-11-03T050000.01.log");
        await File.WriteAllTextAsync(
            first,
            """
            {"timestamp":"2026-11-03T05:00:00Z","event":"Fileheader","part":1}
            {"timestamp":"2026-11-03T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            """ + "\n"
        );
        string next = Path.Combine(temporaryDirectory, $"Journal.2026-11-03T050000.{suffix}.log");
        await File.WriteAllTextAsync(
            next,
            $$"""
            {"timestamp":"2026-11-03T05:01:00Z","event":"Fileheader","part":{{headerPart}}}
            """ + "\n"
        );
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 11, 3, 5, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(next, new DateTime(2026, 11, 3, 5, 1, 0, DateTimeKind.Utc));
        JournalMonitorUpdate update = await new JournalDirectoryMonitor(temporaryDirectory, "F123").PollAsync();
        Assert.Equal(first, update.JournalPath);
        Assert.True(update.IsAwaitingCommanderIdentity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AFailedLaterPartDeliversItsConsumedPrefixOnceAndResumesAfterRepair(
        bool bootstrap,
        bool disappears
    )
    {
        Directory.CreateDirectory(temporaryDirectory);
        string first = Path.Combine(temporaryDirectory, "Journal.2026-11-04T050000.01.log");
        string next = Path.Combine(temporaryDirectory, "Journal.2026-11-04T050000.02.log");
        await File.WriteAllTextAsync(
            first,
            """
            {"timestamp":"2026-11-04T05:00:00Z","event":"Fileheader","part":1}
            {"timestamp":"2026-11-04T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            """ + "\n"
        );
        bool fail = true;
        int nextReads = 0;
        FileStream Open(string path)
        {
            if (path == next && ++nextReads > 1 && fail)
            {
                if (disappears)
                {
                    File.Delete(next);
                    throw new FileNotFoundException("Temporarily missing journal part", next);
                }
                throw new IOException("Temporarily locked journal part");
            }
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        var monitor = new JournalDirectoryMonitor([temporaryDirectory], "F123", _ => default, Open);
        if (!bootstrap)
        {
            await monitor.PollAsync();
        }
        await File.AppendAllTextAsync(
            first,
            """
            {"timestamp":"2026-11-04T05:00:58Z","event":"Screenshot"}
            {"timestamp":"2026-11-04T05:00:59Z","event":"SendText","Message":".mining survey"}
            """ + "\n"
        );
        string continuation =
            """
                {"timestamp":"2026-11-04T05:01:00Z","event":"Fileheader","part":2}
                {"timestamp":"2026-11-04T05:01:01Z","event":"FuelScoop","Total":10}
                {"timestamp":"2026-11-04T05:01:02Z","event":"SendText","Message":".mining survey"}
                """ + "\n";
        await File.WriteAllTextAsync(next, continuation);
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 11, 4, 5, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(next, new DateTime(2026, 11, 4, 5, 1, 0, DateTimeKind.Utc));
        JournalMonitorUpdate prefix = await monitor.PollAsync();
        Assert.Equal(bootstrap, prefix.IsBootstrapRead);
        Assert.Contains(
            disappears ? "Temporarily missing" : "Temporarily locked",
            Assert.Single(prefix.Errors),
            StringComparison.Ordinal
        );
        Assert.Equal(
            bootstrap ? ["Fileheader", "Commander", "Screenshot", "SendText"] : ["Screenshot", "SendText"],
            prefix.JournalEvents.Select(entry => entry.EventName)
        );
        if (disappears)
        {
            JournalMonitorUpdate stillMissing = await monitor.PollAsync();
            Assert.Empty(stillMissing.JournalEvents);
            Assert.Equal(bootstrap, stillMissing.IsBootstrapRead);
            Assert.Single(stillMissing.Errors);
            Assert.Equal(next, monitor.CurrentJournalPath);
            await File.WriteAllTextAsync(next, continuation);
            File.SetLastWriteTimeUtc(next, new DateTime(2026, 11, 4, 5, 1, 0, DateTimeKind.Utc));
        }
        fail = false;
        JournalMonitorUpdate repaired = await monitor.PollAsync();
        Assert.Equal(["FuelScoop", "SendText"], repaired.JournalEvents.Select(entry => entry.EventName));
        Assert.Equal(bootstrap, repaired.IsBootstrapRead);
        Assert.Empty(repaired.Errors);
        Assert.Empty((await monitor.PollAsync()).JournalEvents);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReadFailureBeforeAnyBootstrapEventsKeepsTheRecoveredHistoryAsBootstrap(bool identityRead)
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "Journal.2026-11-04T050000.01.log");
        await File.WriteAllTextAsync(
            path,
            """
            {"timestamp":"2026-11-04T05:00:00Z","event":"Fileheader","part":1}
            {"timestamp":"2026-11-04T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            {"timestamp":"2026-11-04T05:00:02Z","event":"SendText","Message":".mining survey"}
            """ + "\n"
        );
        int reads = 0;
        var monitor = new JournalDirectoryMonitor(
            [temporaryDirectory],
            "F123",
            _ => default,
            file =>
            {
                if (++reads == (identityRead ? 1 : 2))
                {
                    throw new IOException("Initial read unavailable");
                }
                return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
        );
        JournalMonitorUpdate failed = await monitor.PollAsync();
        Assert.Empty(failed.JournalEvents);
        Assert.Single(failed.Errors);
        JournalMonitorUpdate recovered = await monitor.PollAsync();
        Assert.True(recovered.IsBootstrapRead);
        Assert.Equal(["Fileheader", "Commander", "SendText"], recovered.JournalEvents.Select(entry => entry.EventName));
        Assert.False((await monitor.PollAsync()).IsBootstrapRead);
    }
}
