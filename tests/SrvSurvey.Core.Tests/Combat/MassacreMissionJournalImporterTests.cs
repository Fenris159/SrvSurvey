using System.Text;
using SrvSurvey.Core.Combat;

namespace SrvSurvey.Core.Tests.Combat;

public sealed class MassacreMissionJournalImporterTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-massacre-importer-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public async Task RecoversStackedMissionsAcrossSessionsContinuationsAndStopBoundaries()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string journal1 = Path.Combine(temporaryDirectory, "Journal.2026-12-03T180000.01.log");
        string journal1Part2 = Path.Combine(temporaryDirectory, "Journal.2026-12-03T180000.02.log");
        string journal2 = Path.Combine(temporaryDirectory, "Journal.2026-12-04T180000.01.log");
        string journal3 = Path.Combine(temporaryDirectory, "Journal.2026-12-05T180000.01.log");

        await File.WriteAllLinesAsync(
            journal1,
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-03T18:00:02Z","event":"LoadGame","FID":"F123","Commander":"CMDR Test","Ship":"federation_corvette"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":101}""",
                """{"timestamp":"2026-12-03T18:02:00Z","event":"MissionAccepted","Faction":"Giver B","Name":"MISSION_MASSACREWING","TargetFaction":"Crimson Pirates","KillCount":15,"MissionID":102}""",
                """{"timestamp":"2026-12-03T18:03:00Z","event":"MissionAccepted","Faction":"Giver C","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":103}""",
                """{"timestamp":"2026-12-03T18:10:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
                """{"timestamp":"2026-12-03T18:11:00Z","event":"MissionCompleted","MissionID":103}""",
            ]
        );
        await File.WriteAllLinesAsync(
            journal1Part2,
            [
                """{"timestamp":"2026-12-03T19:00:00Z","event":"Fileheader","part":2,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T19:05:00Z","event":"Bounty","VictimFaction":"crimson pirates"}""",
            ]
        );

        string[] journal2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"LoadGame","FID":"F123","Commander":"CMDR Test","Ship":"federation_corvette"}""",
            """{"timestamp":"2026-12-04T18:00:03Z","event":"Missions","Active":[{"MissionID":101,"Name":"Mission_Massacre_name"},{"MissionID":102,"Name":"Mission_MassacreWing_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        string journal2Content = string.Join('\n', journal2Lines) + '\n';
        await File.WriteAllTextAsync(journal2, journal2Content, new UTF8Encoding(false));
        long missionsOffset = ByteOffsetOfLine(journal2Lines, 3);
        long firstKillOffset = ByteOffsetOfLine(journal2Lines, 4);

        await File.WriteAllLinesAsync(
            journal3,
            [
                """{"timestamp":"2026-12-05T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-05T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-05T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );

        CombatSnapshot beforeMissions = await MassacreMissionJournalImporter.ReadAsync(
            [temporaryDirectory],
            "F123",
            isOdyssey: true,
            stopAt: new JournalRecordBoundary(Path.GetFileName(journal2), missionsOffset, Inclusive: false)
        );
        Assert.Equal([(101L, 8), (102L, 13)], beforeMissions.MassacreMissions.Select(m => (m.MissionId, m.Remaining)));

        CombatSnapshot throughFirstKill = await MassacreMissionJournalImporter.ReadAsync(
            [temporaryDirectory],
            "F123",
            isOdyssey: true,
            stopAt: new JournalRecordBoundary(Path.GetFileName(journal2), firstKillOffset, Inclusive: true)
        );
        Assert.Equal(
            [(101L, 7), (102L, 12)],
            throughFirstKill.MassacreMissions.Select(m => (m.MissionId, m.Remaining))
        );
    }

    [Fact]
    public async Task IsolatesCommanderGalaxyVehicleContextAndPrefersLongerCopyAcrossDirectories()
    {
        string primary = Path.Combine(temporaryDirectory, "primary");
        string secondary = Path.Combine(temporaryDirectory, "secondary");
        Directory.CreateDirectory(primary);
        Directory.CreateDirectory(secondary);

        string sharedName = "Journal.2026-12-04T180000.01.log";
        await File.WriteAllLinesAsync(
            Path.Combine(primary, sharedName),
            [
                """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            ]
        );
        await File.WriteAllLinesAsync(
            Path.Combine(secondary, sharedName),
            [
                """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-04T18:00:02Z","event":"LoadGame","FID":"F123","Ship":"federation_corvette"}""",
                """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre_Conflict_War","TargetFaction":"Enemy","KillCount":5,"MissionID":201}""",
                """{"timestamp":"2026-12-04T18:02:00Z","event":"LaunchFighter","ID":45,"PlayerControlled":true}""",
                """{"timestamp":"2026-12-04T18:03:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":5000}""",
                """{"timestamp":"2026-12-04T18:04:00Z","event":"DockFighter","ID":45}""",
                """{"timestamp":"2026-12-04T18:05:00Z","event":"Disembark","SRV":false}""",
                """{"timestamp":"2026-12-04T18:06:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":15000}""",
                """{"timestamp":"2026-12-04T18:07:00Z","event":"Embark","SRV":false,"Taxi":false}""",
                """{"timestamp":"2026-12-04T18:08:00Z","event":"ApproachSettlement","Name":"War Base","StationFaction":{"FactionState":"War"}}""",
                """{"timestamp":"2026-12-04T18:09:00Z","event":"FactionKillBond","VictimFaction":"Enemy","Reward":15000}""",
                "not valid json",
            ]
        );
        await File.WriteAllLinesAsync(
            Path.Combine(primary, "Journal.2026-12-04T170000.01.log"),
            [
                """{"timestamp":"2026-12-04T17:00:00Z","event":"Fileheader","part":1,"Odyssey":false,"gameversion":"3.8.0.409"}""",
                """{"timestamp":"2026-12-04T17:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-04T17:01:00Z","event":"MissionAccepted","Faction":"Legacy Giver","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":9,"MissionID":301}""",
            ]
        );
        await File.WriteAllLinesAsync(
            Path.Combine(primary, "Journal.2026-12-04T173000.01.log"),
            [
                """{"timestamp":"2026-12-04T17:30:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-04T17:30:01Z","event":"Commander","FID":"F999","Name":"Other CMDR"}""",
                """{"timestamp":"2026-12-04T17:31:00Z","event":"MissionAccepted","Faction":"Other Giver","Name":"Mission_Massacre","TargetFaction":"Enemy","KillCount":9,"MissionID":302}""",
            ]
        );

        CombatSnapshot result = await MassacreMissionJournalImporter.ReadAsync(
            [Path.Combine(temporaryDirectory, "missing"), primary, secondary],
            "F123",
            isOdyssey: true
        );

        MassacreMissionSnapshot mission = Assert.Single(result.MassacreMissions);
        Assert.Equal(201, mission.MissionId);
        Assert.Equal(4, mission.Remaining);

        Assert.Null(JournalRecordBoundary.TryParse("invalid-without-offset", inclusive: true));
        Assert.Empty((await MassacreMissionJournalImporter.ReadAsync([], "F123", isOdyssey: true)).MassacreMissions);
    }

    [Fact]
    public async Task UsesPhysicalStopPathOverLongerCrlfCopyAndFiltersSameNamedJournalsByCommander()
    {
        string liveDir = Path.Combine(temporaryDirectory, "live");
        string archiveDir = Path.Combine(temporaryDirectory, "archive");
        Directory.CreateDirectory(liveDir);
        Directory.CreateDirectory(archiveDir);

        const string day1Name = "Journal.2026-12-03T180000.01.log";
        const string day2Name = "Journal.2026-12-04T180000.01.log";

        await File.WriteAllLinesAsync(
            Path.Combine(liveDir, day1Name),
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Target"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":701}""",
            ]
        );
        await File.WriteAllLinesAsync(
            Path.Combine(archiveDir, day1Name),
            [
                """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F999","Name":"Other CMDR"}""",
                """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Other Giver","Name":"Mission_Massacre","TargetFaction":"Other Pirates","KillCount":99,"MissionID":999}""",
                """{"timestamp":"2026-12-03T18:02:00Z","event":"Music","MusicTrack":"Supercruise","Padding":"makes-archive-copy-strictly-longer-than-f123"}""",
            ]
        );

        string[] day2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Target"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":701,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        string liveDay2 = Path.Combine(liveDir, day2Name);
        string archiveDay2 = Path.Combine(archiveDir, day2Name);
        await File.WriteAllTextAsync(liveDay2, string.Join('\n', day2Lines) + '\n', new UTF8Encoding(false));
        await File.WriteAllTextAsync(archiveDay2, string.Join("\r\n", day2Lines) + "\r\n", new UTF8Encoding(false));

        long liveFirstKillOffset = ByteOffsetOfLine(day2Lines, 3);
        var boundary = JournalRecordBoundary.TryParse($"{day2Name}:{liveFirstKillOffset}", inclusive: true, liveDay2);
        CombatSnapshot recovered = await MassacreMissionJournalImporter.ReadAsync(
            [liveDir, archiveDir],
            "F123",
            isOdyssey: true,
            stopAt: boundary
        );

        MassacreMissionSnapshot mission = Assert.Single(recovered.MassacreMissions);
        Assert.Equal(701, mission.MissionId);
        Assert.Equal(9, mission.Remaining);
    }

    [Fact]
    public async Task KeepsContinuationWhenLongerCompatiblePredecessorWinsAndFailsClosedWhenStopPathIsMissing()
    {
        string liveDir = Path.Combine(temporaryDirectory, "live-multi");
        string archiveDir = Path.Combine(temporaryDirectory, "archive-multi");
        Directory.CreateDirectory(liveDir);
        Directory.CreateDirectory(archiveDir);

        const string part1Name = "Journal.2026-12-03T180000.01.log";
        const string part2Name = "Journal.2026-12-03T180000.02.log";
        const string day2Name = "Journal.2026-12-04T180000.01.log";
        string[] part1Lines =
        [
            """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Target"}""",
            """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":10,"MissionID":801}""",
        ];
        await File.WriteAllTextAsync(
            Path.Combine(liveDir, part1Name),
            string.Join('\n', part1Lines) + '\n',
            new UTF8Encoding(false)
        );
        await File.WriteAllTextAsync(
            Path.Combine(archiveDir, part1Name),
            string.Join("\r\n", part1Lines) + "\r\n",
            new UTF8Encoding(false)
        );
        await File.WriteAllLinesAsync(
            Path.Combine(liveDir, part2Name),
            [
                """{"timestamp":"2026-12-03T19:00:00Z","event":"Fileheader","part":2,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-03T19:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            ]
        );

        string[] day2Lines =
        [
            """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Target"}""",
            """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":801,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
            """{"timestamp":"2026-12-04T18:05:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
            """{"timestamp":"2026-12-04T18:06:00Z","event":"Bounty","VictimFaction":"Crimson Pirates"}""",
        ];
        string missingLiveDay2 = Path.Combine(liveDir, day2Name);
        await File.WriteAllLinesAsync(Path.Combine(archiveDir, day2Name), day2Lines);

        var stopAtMissingLive = JournalRecordBoundary.TryParse(
            $"{day2Name}:{ByteOffsetOfLine(day2Lines, 2)}",
            inclusive: false,
            missingLiveDay2
        );
        CombatSnapshot recovered = await MassacreMissionJournalImporter.ReadAsync(
            [liveDir, archiveDir],
            "F123",
            isOdyssey: true,
            stopAt: stopAtMissingLive
        );

        MassacreMissionSnapshot mission = Assert.Single(recovered.MassacreMissions);
        Assert.Equal(801, mission.MissionId);
        Assert.Equal(9, mission.Remaining);
    }

    [Fact]
    public async Task InterruptedFileReadWithoutLaterMissionsDoesNotPublishPartialMissions()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string journal1 = Path.Combine(temporaryDirectory, "Journal.2026-12-03T180000.01.log");
        string journal2 = Path.Combine(temporaryDirectory, "Journal.2026-12-04T180000.01.log");
        string[] journal1Lines =
        [
            """{"timestamp":"2026-12-03T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
            """{"timestamp":"2026-12-03T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
            """{"timestamp":"2026-12-03T18:01:00Z","event":"MissionAccepted","Faction":"Giver A","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":5,"MissionID":901}""",
            """{"timestamp":"2026-12-03T18:05:00Z","event":"MissionCompleted","MissionID":901}""",
        ];
        string journal1Content = string.Join('\n', journal1Lines) + '\n';
        await File.WriteAllTextAsync(journal1, journal1Content, new UTF8Encoding(false));
        int failAfterBytes = (int)ByteOffsetOfLine(journal1Lines, 3);

        CombatSnapshot interrupted = await MassacreMissionJournalImporter.ReadAsync(
            [temporaryDirectory],
            "F123",
            isOdyssey: true,
            stopAt: null,
            openStream: file => new FailingAfterPrefixStream(File.ReadAllBytes(file.FullName), failAfterBytes)
        );
        Assert.Empty(interrupted.MassacreMissions);

        await File.WriteAllLinesAsync(
            journal2,
            [
                """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[{"MissionID":901,"Name":"Mission_Massacre_name"}],"Complete":[],"Failed":[]}""",
                """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver B","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":4,"MissionID":902}""",
            ]
        );
        CombatSnapshot stillUnreconciled = await MassacreMissionJournalImporter.ReadAsync(
            [temporaryDirectory],
            "F123",
            isOdyssey: true,
            stopAt: null,
            openStream: file =>
                file.Name == Path.GetFileName(journal1)
                    ? new FailingAfterPrefixStream(File.ReadAllBytes(file.FullName), failAfterBytes)
                    : File.OpenRead(file.FullName)
        );
        Assert.Empty(stillUnreconciled.MassacreMissions);

        await File.WriteAllLinesAsync(
            journal2,
            [
                """{"timestamp":"2026-12-04T18:00:00Z","event":"Fileheader","part":1,"Odyssey":true,"gameversion":"4.0.0.1900"}""",
                """{"timestamp":"2026-12-04T18:00:01Z","event":"Commander","FID":"F123","Name":"CMDR Test"}""",
                """{"timestamp":"2026-12-04T18:00:02Z","event":"Missions","Active":[],"Complete":[],"Failed":[]}""",
                """{"timestamp":"2026-12-04T18:01:00Z","event":"MissionAccepted","Faction":"Giver B","Name":"Mission_Massacre","TargetFaction":"Crimson Pirates","KillCount":4,"MissionID":902}""",
            ]
        );
        CombatSnapshot reconciled = await MassacreMissionJournalImporter.ReadAsync(
            [temporaryDirectory],
            "F123",
            isOdyssey: true,
            stopAt: null,
            openStream: file =>
                file.Name == Path.GetFileName(journal1)
                    ? new FailingAfterPrefixStream(File.ReadAllBytes(file.FullName), failAfterBytes)
                    : File.OpenRead(file.FullName)
        );
        Assert.Equal(902, Assert.Single(reconciled.MassacreMissions).MissionId);
    }

    private sealed class FailingAfterPrefixStream(byte[] payload, int limit) : Stream
    {
        private int position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => payload.Length;
        public override long Position
        {
            get => position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position >= limit)
            {
                throw new IOException("Simulated mid-journal read failure.");
            }

            int bytesToCopy = Math.Min(count, limit - position);
            Array.Copy(payload, position, buffer, offset, bytesToCopy);
            position += bytesToCopy;
            return bytesToCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (position >= limit)
            {
                throw new IOException("Simulated mid-journal read failure.");
            }

            int bytesToCopy = Math.Min(buffer.Length, limit - position);
            payload.AsSpan(position, bytesToCopy).CopyTo(buffer.Span);
            position += bytesToCopy;
            return ValueTask.FromResult(bytesToCopy);
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static long ByteOffsetOfLine(string[] lines, int targetIndex)
    {
        long offset = 0;
        for (int index = 0; index < targetIndex; index++)
        {
            offset += Encoding.UTF8.GetByteCount(lines[index]) + 1;
        }

        return offset;
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}
