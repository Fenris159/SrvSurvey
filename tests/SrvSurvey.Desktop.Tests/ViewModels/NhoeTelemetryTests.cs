using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(WaylandCaptureTestGroup.Name)]
public sealed class NhoeTelemetryTests : IDisposable
{
    private const long Now = 1784980800000;
    private readonly string root = Directory.CreateTempSubdirectory("SrvSurvey-nhoe-").FullName;
    private string Game =>
        Path.Combine(root, "steamapps", "common", "Elite Dangerous", "Products", "elite-dangerous-odyssey-64");
    private string Journals => Path.Combine(root, "steamapps", "compatdata", "359320", "pfx", "journals");
    private string Ini => Path.Combine(Game, "nhoe.ini");
    private string Bridge => Path.Combine(Journals, "edup-nhoe-events.bin");
    private string Settings => Path.Combine(root, "ui.json");

    public NhoeTelemetryTests()
    {
        Directory.CreateDirectory(Game);
        Directory.CreateDirectory(Journals);
        File.WriteAllText(Path.Combine(Game, "dinput8.dll"), "");
        File.WriteAllText(Ini, "[Telemetry]\r\nPublishEvents=1\r\n");
    }

    [Fact]
    public void SwitchingSourcesChangesOnlyTelemetryAndKeepsTheChosenTrackers()
    {
        const string off =
            "[Space]\r\nPublishEvents=1\r\n[telemetry]\r\n; PublishEvents=1\r\n PublishEvents = 0 ; café\r\n[SRV]\r\nEnabled=0\r\n";
        File.WriteAllText(Ini, off, Encoding.UTF8);
        var wayland = new WaylandCaptureSettingsViewModel(root, true) { IsEnabled = true };
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        var survey = new SystemSurveyViewModel(new SystemSurveySettingsStore(Settings));
        var store = new NhoeSettingsStore(Settings);
        using var nhoe = new NhoeTelemetryViewModel(store, wayland, survey, mining, Journals, false);
        Assert.True(nhoe.IsInstalled);
        Assert.False(nhoe.IsEnabled);
        nhoe.IsEnabled = true;
        Assert.False(wayland.IsEnabled);
        Assert.Equal(
            "[Space]\r\nPublishEvents=1\r\n[telemetry]\r\n; PublishEvents=1\r\n PublishEvents = 1 ; café\r\n[SRV]\r\nEnabled=0\r\n",
            File.ReadAllText(Ini)
        );
        nhoe.IsFirstFootfallEnabled = true;
        nhoe.IsFssTuningEnabled = true;
        nhoe.IsSurfaceMiningRigEnabled = true;
        nhoe.IsFssTuningEnabled = false;
        wayland.IsEnabled = true;
        Assert.False(nhoe.IsEnabled);
        Assert.Equal(off, File.ReadAllText(Ini));
        Assert.True(File.ReadAllBytes(Ini).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        wayland.IsEnabled = false;
        using var reopened = new NhoeTelemetryViewModel(store, wayland, survey, mining, null, false);
        Assert.Equal(Game, reopened.GameFolder);
        Assert.True(reopened.IsSurfaceMiningRigEnabled);
        Assert.True(reopened.IsFirstFootfallEnabled);
        Assert.False(reopened.IsFssTuningEnabled);
        File.WriteAllText(Ini, "[Telemetry]\n; notes\n[Game]\nEnabled=1", Encoding.Unicode);
        reopened.IsEnabled = true;
        Assert.Equal("[Telemetry]\nPublishEvents=1\n; notes\n[Game]\nEnabled=1", File.ReadAllText(Ini));
        Assert.True(File.ReadAllBytes(Ini).AsSpan().StartsWith(Encoding.Unicode.Preamble));
        File.Delete(Ini);
        wayland.IsEnabled = true;
        Assert.False(wayland.IsEnabled);
        Assert.True(reopened.IsEnabled);
    }

    [Fact]
    public void MissingDllAndDiagnosticReplayCannotEnablePublishing()
    {
        File.WriteAllText(Ini, "[SRV]\nStrength=40\n");
        File.Delete(Path.Combine(Game, "dinput8.dll"));
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(Journals);
        NhoeTelemetryViewModel nhoe = main.NhoeTelemetry;
        Assert.False(nhoe.IsInstalled);
        Assert.Contains("dinput8.dll", nhoe.StatusMessage);
        nhoe.IsEnabled = true;
        Assert.False(nhoe.IsEnabled);
        File.WriteAllText(Path.Combine(Game, "dinput8.dll"), "");
        using var replay = new NhoeTelemetryViewModel(
            new NhoeSettingsStore(Settings),
            main.WaylandCapture,
            main.SystemSurvey,
            main.Mining,
            Journals,
            true
        );
        replay.SelectFolder(Game);
        replay.IsEnabled = true;
        Assert.False(replay.IsEnabled);
        Assert.Equal("[SRV]\nStrength=40\n", File.ReadAllText(Ini));
        nhoe.SelectFolder(Game);
        nhoe.IsEnabled = true;
        Assert.Equal("[SRV]\nStrength=40\n\n[Telemetry]\nPublishEvents=1\n", File.ReadAllText(Ini));
        Assert.Contains("Waiting", nhoe.StatusMessage);
    }

    [Fact]
    public void ReaderSkipsHistoryStaleOrTornSlotsAndDuplicateOrUnverifiedRigs()
    {
        using var reader = new NhoeEventReader();
        Assert.Empty(reader.Read(Bridge, Now - 2000));
        File.WriteAllBytes(Bridge, [1, 2, 3]);
        Assert.Empty(reader.Read(Bridge, Now - 1000));
        using MemoryMappedViewAccessor file = CreateBridge();
        Post(file, 1, 1146059115);
        Assert.Empty(reader.Read(Bridge, Now));
        Post(file, 2, 1588410310, 0x103, 0x61);
        Post(file, 3, 1588410310, 0x103, 1);
        Post(file, 4, 1146059115, at: Now - 3001);
        Post(file, 5, 1588410310, 0x103, 0x21);
        file.Write(320, 3L);
        Assert.Empty(reader.Read(Bridge, Now));
        file.Write(320, 4L);
        Assert.Equal(new NhoeEvent(Now, 35, 1588410310, 0x103), Assert.Single(reader.Read(Bridge, Now)));
        Assert.Empty(reader.Read(Bridge, Now));
        Post(file, 6, 1588410310, NhoeEvent.RigSpawned, 0x25);
        Post(file, 7, 677351325, 0x104, 0x21);
        Post(file, 8, 677351322, NhoeEvent.RigUnpacked, 1);
        Post(file, 9, 677351322, NhoeEvent.RigUnpacked, 0x21);
        Assert.Equal(NhoeEvent.RigUnpacked, Assert.Single(reader.Read(Bridge, Now)).SemanticId);
        file.Write(24, 88L);
        Post(file, 1, 1146059115);
        Assert.Empty(reader.Read(Bridge, Now));
        Post(file, 2, 4025397154);
        Assert.Equal(4025397154u, Assert.Single(reader.Read(Bridge, Now)).EventId);
        Post(file, 3, 1146059115, at: Now + 3001);
        Assert.Empty(reader.Read(Bridge, Now + 3001));
        Assert.Equal(0UL, reader.Session);
    }

    [Fact]
    public async Task FssUsesOnlyFreshTuningCuesInFssAndReturnsToCaptureOnLostHeartbeat()
    {
        using MemoryMappedViewAccessor file = CreateBridge();
        var wayland = new WaylandCaptureSettingsViewModel(root, false);
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        long now = Now;
        var survey = new SystemSurveyViewModel(
            new SystemSurveySettingsStore(Settings),
            utcNow: () => DateTimeOffset.FromUnixTimeMilliseconds(now)
        );
        using var telemetry = new NhoeTelemetryViewModel(
            new NhoeSettingsStore(Settings),
            wayland,
            survey,
            mining,
            Journals,
            false
        );
        telemetry.IsFssTuningEnabled = true;
        telemetry.ObserveJournal(
            new JournalMonitorUpdate(Path.Combine(Journals, "Journal.log"), [], null, null, null, null, [], false)
        );
        await telemetry.PollAsync(now);
        Assert.Contains("Receiving", telemetry.StatusMessage);
        Post(file, 1, 4025397154);
        await telemetry.PollAsync(now);
        survey.ApplyUpdate(
            [
                Parse("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""),
                Parse("""{"event":"FSSDiscoveryScan","SystemAddress":42,"BodyCount":4}"""),
            ],
            new EliteStatus { GuiFocus = GuiFocus.Fss }
        );
        JournalEventEnvelope scan = Parse(
            """{"event":"Scan","SystemAddress":42,"BodyName":"Test A","BodyID":1,"StarType":"K"}"""
        );
        survey.ApplyUpdate([scan], null);
        Assert.True(survey.IsFssTuningDetectionPending);
        Assert.Null(survey.CreateFssTuningCaptureRequest());
        Post(file, 2, 4025397154);
        await telemetry.PollAsync(now);
        now += 500;
        Assert.Equal("📡", survey.FssTuningIndicator);
        Post(file, 3, 4025397154, at: now);
        await telemetry.PollAsync(now);
        survey.ApplyUpdate([scan], null);
        Assert.Equal(FssTuningDetectionState.Yellow, survey.FssTuningState);
        survey.ApplyUpdate([scan], null);
        Assert.True(survey.IsFssTuningDetectionPending);
        now += 3100;
        survey.RefreshTransientState();
        Assert.False(survey.IsFssTuningDetectionPending);
        Assert.Empty(survey.FssTuningIndicator);
        await telemetry.PollAsync(Now + 4000);
        survey.ApplyUpdate([scan], null);
        Assert.NotNull(survey.CreateFssTuningCaptureRequest());
    }

    // Replays a drop and pickup captured from Elite. About six seconds after the pickup, the Rhino's
    // own cockpit posts Spawned again, which is the rig returning on board and not another drop.
    [Fact]
    public async Task RigReturningOnBoardIsNotTrackedAsAnotherDrop()
    {
        const long rhino = 0x2c9f0a80;
        const long rig = 0xcdcd0f40;
        const uint outside = 0x31;
        const uint cockpit = 0x35;
        using MemoryMappedViewAccessor file = CreateBridge();
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        using var telemetry = new NhoeTelemetryViewModel(
            new NhoeSettingsStore(Settings),
            new WaylandCaptureSettingsViewModel(root, false),
            new SystemSurveyViewModel(new SystemSurveySettingsStore(Settings)),
            mining,
            Journals,
            false
        );
        telemetry.IsSurfaceMiningRigEnabled = true;
        telemetry.ObserveJournal(
            new JournalMonitorUpdate(Path.Combine(Journals, "Journal.log"), [], null, null, null, null, [], false)
        );
        await telemetry.PollAsync(Now);
        await mining.ApplyUpdateAsync(
            new("F123", "Test", "Test", 42, null),
            SurfaceMiningViewModelTests.Snapshot(),
            SurfaceMiningViewModelTests.Status(),
            "mev_rhino"
        );

        Post(file, 1, 1588410310, NhoeEvent.RigSpawned, outside, gameObject: rig);
        Post(file, 2, 677351322, NhoeEvent.RigUnpacked, outside, gameObject: rig);
        await telemetry.PollAsync(Now);
        Assert.Equal(1, Assert.Single(mining.Rigs, candidate => candidate.IsSet).Number);

        Post(file, 3, 138697363, NhoeEvent.RigPacked, outside, gameObject: rig);
        Post(file, 4, 1588410310, NhoeEvent.RigSpawned, cockpit, gameObject: rhino);
        await telemetry.PollAsync(Now);
        Assert.DoesNotContain(mining.Rigs, candidate => candidate.IsSet);

        Post(file, 5, 1588410310, NhoeEvent.RigSpawned, outside, gameObject: rig + 64);
        await telemetry.PollAsync(Now);
        Assert.Single(mining.Rigs, candidate => candidate.IsSet);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PopupBeforeOrAfterLiveDisembarkRecordsFirstFootfall(bool popupFirst)
    {
        using MemoryMappedViewAccessor file = CreateBridge();
        string journal = Path.Combine(Journals, "Journal.2026-07-25T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            """
            {"timestamp":"2026-07-25T11:59:50Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-25T11:59:51Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-25T11:59:52Z","event":"Location","StarSystem":"Test","SystemAddress":42,"Population":0}

            """
        );
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(Journals);
        await main.RefreshAsync();
        main.NhoeTelemetry.IsFirstFootfallEnabled = true;
        await main.NhoeTelemetry.PollAsync(Now);
        await File.AppendAllTextAsync(
            journal,
            """{"timestamp":"2026-07-25T12:00:00Z","event":"Disembark","SystemAddress":42,"Body":"Test 1","BodyID":1,"OnPlanet":true,"OnStation":false}"""
                + "\n"
        );
        if (!popupFirst)
        {
            await main.RefreshAsync();
            Assert.False(Assert.Single(main.SystemSurvey.Snapshot.Bodies).IsFirstFootfall);
        }

        // The app does both on its UI thread, so they never run at the same time.
        Post(file, 1, 1146059115);
        await main.NhoeTelemetry.PollAsync(Now);
        if (popupFirst)
        {
            await main.RefreshAsync();
        }

        Assert.True(Assert.Single(main.SystemSurvey.Snapshot.Bodies).IsFirstFootfall);
        string systems = Path.Combine(main.AppDataPaths.DataDirectory, "systems");
        string saved = Assert.Single(Directory.GetFiles(systems, "*.json", SearchOption.AllDirectories));
        var system = JsonNode.Parse(await File.ReadAllTextAsync(saved));
        Assert.True(system!["bodies"]![0]!["firstFootFall"]!.GetValue<bool>());
    }

    [Fact]
    public async Task FirstFootfallCannotCrossTheTimeWindowOrAProducerRestart()
    {
        using MemoryMappedViewAccessor file = CreateBridge();
        using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(Journals);
        NhoeTelemetryViewModel telemetry = main.NhoeTelemetry;
        telemetry.IsFirstFootfallEnabled = true;
        telemetry.ObserveJournal(
            new JournalMonitorUpdate(Path.Combine(Journals, "Journal.log"), [], null, null, null, null, [], false)
        );
        await telemetry.PollAsync(Now);
        Task<bool> late = telemetry.DetectFootfallAsync(Now - 15001, CancellationToken.None);
        Post(file, 1, 1146059115);
        await telemetry.PollAsync(Now);
        Assert.False(await late);
        Task<bool> interrupted = telemetry.DetectFootfallAsync(Now, CancellationToken.None);
        file.Write(24, 88L);
        await telemetry.PollAsync(Now);
        Assert.False(await interrupted);
        Task<bool> current = telemetry.DetectFootfallAsync(Now, CancellationToken.None);
        Post(file, 2, 1146059115);
        await telemetry.PollAsync(Now);
        Assert.True(await current);
    }

    [Fact]
    public void EnablingNhoePreservesActiveWaylandSessionWhenIniWriteFails()
    {
        File.WriteAllText(Ini, "[Telemetry]\r\nPublishEvents=0\r\n");
        var wayland = new WaylandCaptureSettingsViewModel(root, true) { IsEnabled = true };
        using var mining = new SurfaceMiningViewModel(new SystemSurfaceStore(root));
        var survey = new SystemSurveyViewModel(new SystemSurveySettingsStore(Settings));
        var store = new NhoeSettingsStore(Settings);
        using var nhoe = new NhoeTelemetryViewModel(store, wayland, survey, mining, Journals, false);
        Assert.True(nhoe.IsInstalled);
        Assert.False(nhoe.IsEnabled);

        var portalTransitions = new List<bool>();
        void OnPortalChanged(bool enabled) => portalTransitions.Add(enabled);
        GameScreenCapture.WaylandPortalEnabledChanged += OnPortalChanged;
        try
        {
            File.Delete(Ini);
            nhoe.IsEnabled = true;

            Assert.False(nhoe.IsEnabled);
            Assert.True(wayland.IsEnabled);
            Assert.Empty(portalTransitions);

            File.WriteAllText(Ini, "[Telemetry]\r\nPublishEvents=0\r\n");
            string failedSettingsPath = Path.Combine(root, "wayland-fail.json");
            var failingWayland = new WaylandCaptureSettingsViewModel(
                root,
                true,
                settingsStore: new WaylandCaptureSettingsStore(failedSettingsPath)
            )
            {
                IsEnabled = true,
            };
            File.Delete(failedSettingsPath);
            Directory.CreateDirectory(failedSettingsPath);
            using var nhoeFailWayland = new NhoeTelemetryViewModel(
                store,
                failingWayland,
                survey,
                mining,
                Journals,
                false
            );
            portalTransitions.Clear();
            nhoeFailWayland.IsEnabled = true;

            Assert.False(nhoeFailWayland.IsEnabled);
            Assert.True(failingWayland.IsEnabled);
            Assert.Empty(portalTransitions);
            Assert.False(NhoeSettingsStore.Publishing(Game));

            // Pre-existing PublishEvents=1 must not be overwritten to 0 if disabling Wayland fails.
            File.WriteAllText(Ini, "[Telemetry]\r\nPublishEvents=1\r\n");
            using var nhoePreEnabled = new NhoeTelemetryViewModel(
                store,
                failingWayland,
                survey,
                mining,
                Journals,
                false
            );
            Assert.False(nhoePreEnabled.IsEnabled);
            nhoePreEnabled.IsEnabled = true;

            Assert.False(nhoePreEnabled.IsEnabled);
            Assert.True(failingWayland.IsEnabled);
            Assert.Empty(portalTransitions);
            Assert.True(NhoeSettingsStore.Publishing(Game));
        }
        finally
        {
            GameScreenCapture.WaylandPortalEnabledChanged -= OnPortalChanged;
        }
    }

    [Fact]
    public async Task PendingLiveTailDetachesNhoeTelemetryUntilLiveSessionCatchesUp()
    {
        using MemoryMappedViewAccessor file = CreateBridge();
        string journal = Path.Combine(Journals, "Journal.2026-07-25T120000.01.log");
        await File.WriteAllTextAsync(
            journal,
            """
            {"timestamp":"2026-07-25T11:59:50Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-25T11:59:51Z","event":"Commander","Name":"CmdrA","FID":"F123"}
            {"timestamp":"2026-07-25T11:59:52Z","event":"Location","StarSystem":"Test","SystemAddress":42,"Population":0}

            """
        );
        await using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(Journals);
        await model.RefreshAsync();
        await model.NhoeTelemetry.PollAsync(Now);
        Assert.Contains("Receiving", model.NhoeTelemetry.StatusMessage);

        await model.ApplyMonitorUpdateAsync(
            new JournalMonitorUpdate(journal, [], null, null, null, null, [], false) { HasPendingLiveTail = true },
            isManualRefresh: true
        );
        await model.NhoeTelemetry.PollAsync(Now);
        Assert.DoesNotContain("Receiving", model.NhoeTelemetry.StatusMessage);

        await model.ApplyMonitorUpdateAsync(
            new JournalMonitorUpdate(journal, [], null, null, null, null, [], false) { HasPendingLiveTail = true },
            isManualRefresh: false
        );
        await model.NhoeTelemetry.PollAsync(Now);
        Assert.DoesNotContain("Receiving", model.NhoeTelemetry.StatusMessage);
    }

    [Fact]
    public async Task SharedJournalFolderCollisionImmediatelyClearsNhoeTelemetryBridge()
    {
        using MemoryMappedViewAccessor file = CreateBridge();
        string journalA = Path.Combine(Journals, "Journal.2026-07-25T120000.01.log");
        await File.WriteAllTextAsync(
            journalA,
            """
            {"timestamp":"2026-07-25T11:59:50Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-25T11:59:51Z","event":"Commander","Name":"CmdrA","FID":"F123"}
            {"timestamp":"2026-07-25T11:59:52Z","event":"Location","StarSystem":"Test","SystemAddress":42,"Population":0}

            """
        );
        var sharedPaths = new AppDataPaths(
            Path.Combine(root, "config"),
            Path.Combine(root, "profile"),
            Path.Combine(root, "cache"),
            []
        );
        await using MainWindowViewModel first = MainWindowViewModelTestBuilder.Create(
            Journals,
            builder => builder.WithAppDataPaths(sharedPaths)
        );
        await first.RefreshAsync();
        await first.NhoeTelemetry.PollAsync(Now);
        Assert.Contains("Receiving", first.NhoeTelemetry.StatusMessage);

        string journalB = Path.Combine(Journals, "Journal.2026-07-25T120100.01.log");
        await File.WriteAllTextAsync(
            journalB,
            """
            {"timestamp":"2026-07-25T12:00:50Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-25T12:00:51Z","event":"Commander","Name":"CmdrB","FID":"F456"}
            {"timestamp":"2026-07-25T12:00:52Z","event":"Location","StarSystem":"Test","SystemAddress":42,"Population":0}

            """
        );
        await using MainWindowViewModel second = MainWindowViewModelTestBuilder.Create(
            Journals,
            builder => builder.WithAppDataPaths(sharedPaths)
        );
        await second.RefreshAsync();
        await second.NhoeTelemetry.PollAsync(Now);
        Assert.DoesNotContain("Receiving", second.NhoeTelemetry.StatusMessage);

        await first.ApplyMonitorUpdateAsync(
            new JournalMonitorUpdate(journalA, [], null, null, null, null, [], false),
            isManualRefresh: false
        );
        await first.NhoeTelemetry.PollAsync(Now);
        Assert.DoesNotContain("Receiving", first.NhoeTelemetry.StatusMessage);
    }

    private static JournalEventEnvelope Parse(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? result, out _));
        return result!;
    }

    private MemoryMappedViewAccessor CreateBridge()
    {
        using var map = MemoryMappedFile.CreateFromFile(Bridge, FileMode.Create, null, 16448);
        MemoryMappedViewAccessor file = map.CreateViewAccessor();
        file.Write(0, 0x56454445);
        file.Write(4, 1);
        file.Write(8, 64);
        file.Write(12, 64);
        file.Write(16, 256);
        file.Write(24, 77L);
        file.Write(40, Now);
        file.Write(48, 1);
        return file;
    }

    private static void Post(
        MemoryMappedViewAccessor file,
        int sequence,
        uint id,
        ushort semantic = 0,
        uint flags = 1,
        long at = Now,
        long gameObject = 35
    )
    {
        int offset = sequence * 64;
        file.Write(offset, 2L);
        file.Write(offset + 8, (long)sequence);
        file.Write(offset + 24, at);
        file.Write(offset + 32, gameObject);
        file.Write(offset + 40, id);
        file.Write(offset + 44, (ushort)1);
        file.Write(offset + 46, semantic);
        file.Write(offset + 48, flags);
        file.Write(32, (long)sequence);
    }

    public void Dispose() => Directory.Delete(root, true);
}
