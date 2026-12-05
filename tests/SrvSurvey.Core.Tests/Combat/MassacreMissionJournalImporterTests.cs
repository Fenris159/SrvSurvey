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
