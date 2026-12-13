using System.Text.Json.Nodes;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Journeys;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Tests.Journeys;

public sealed partial class JourneyServiceTests
{
    [Fact]
    public async Task AnIndependentMetadataWriterKeepsChangesCommittedWhileWaitingForTheSharedLease()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
        );
        JourneyService initial = CreateService();
        JourneyJournalSystemSearchResult start = await initial.FindLatestStartAsync("F123", true, 42);
        JourneyDocument original = (
            await initial.BeginAsync(new("F123", "Test", true, "Original", "", start.Entry!))
        ).Journey!;
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var editingStore = new JourneyStore(
            DataDirectory,
            (path, token) =>
            {
                requested.TrySetResult();
                return FileMutationLease.AcquireAsync(path, token);
            }
        );
        var editing = new JourneyService(
            editingStore,
            new JourneyJournalHistoryReader(JournalDirectory),
            new CommanderProfileStore(DataDirectory),
            new ExobiologyReferenceCatalog([])
        );
        var otherStore = new JourneyStore(DataDirectory);
        Task<JourneyDocument> save;
        await using (FileStream lease = await otherStore.AcquireMutationAsync("F123", CancellationToken.None))
        {
            save = editing.SaveMetadataAsync(original, "Renamed", "Edited metadata");
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(original.FilePath))!.AsObject();
            root["visitedSystems"]![0]!["count"]!["notes"] = 7;
            await File.WriteAllTextAsync(original.FilePath, root.ToJsonString());
        }
        JourneyDocument result = await save;
        Assert.Equal("Renamed", result.Name);
        Assert.Equal(7, Assert.Single(result.VisitedSystems).Counts.Notes);
        JourneyDocument stored = (await otherStore.LoadAsync("F123", original.FileName)).Journey!;
        Assert.Equal("Renamed", stored.Name);
        Assert.Equal(7, Assert.Single(stored.VisitedSystems).Counts.Notes);
    }

    [Fact]
    public void LateSameSecondContextIsOrderedBeforeMapping()
    {
        var original = new JourneyJournalProcessor(LegacyScanJourney(), new ExobiologyReferenceCatalog([]), true);
        string scan = ReviewScan.Replace("00:07:00", "00:08:00", StringComparison.Ordinal);
        Assert.False(original.Apply(TimelineEntry(scan, "same:2")));
        var resumed = new JourneyJournalProcessor(original.Journey, new ExobiologyReferenceCatalog([]), true);
        JourneyReplaySummary mapped = resumed.ApplyCatchUp([
            TimelineEntry(scan.Replace(":false", ":true", StringComparison.Ordinal), "same:1"),
            TimelineEntry(ReviewMapping, "same:3"),
        ]);
        Assert.Equal(1, mapped.Journey.CurrentSystem!.Counts.BodyScans);
        Assert.Equal(2_700_541, mapped.Journey.CurrentSystem.Counts.ExplorationRewards);
    }

    private const string OrderArrival =
        "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}";
    private const string OrderMusic = "{\"timestamp\":\"2026-07-01T00:08:00Z\",\"event\":\"Music\"}";
    private const string ReviewScan =
        "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Scan\",\"SystemAddress\":42,\"BodyID\":4,\"PlanetClass\":\"High metal content body\",\"TerraformState\":\"Terraformable\",\"MassEM\":1,\"WasDiscovered\":false,\"WasMapped\":false}";
    private const string ReviewMapping =
        "{\"timestamp\":\"2026-07-01T00:10:00Z\",\"event\":\"SAAScanComplete\",\"SystemAddress\":42,\"BodyID\":4,\"ProbesUsed\":4,\"EfficiencyTarget\":6}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyLiveScanContextPersistsWithoutRecountingStatistics(bool atBoundary)
    {
        JourneyDocument legacy = LegacyScanJourney();
        var store = new JourneyStore(DataDirectory);
        await store.SaveAsync(legacy);
        await new CommanderProfileStore(DataDirectory).SaveActiveJourneyAsync("F123", "Test", true, legacy.FileName);
        JourneyService service = BoundaryService([JournalDirectory]);
        await service.InitializeActiveAsync("F123", true);
        string json = atBoundary ? ReviewScan.Replace("00:07:00", "00:08:00", StringComparison.Ordinal) : ReviewScan;
        JourneyServiceResult primed = await service.ApplyLiveAsync([TimelineEntry(json, "legacy:7")]);
        Assert.Equal(0, primed.ProcessedEventCount);
        await service.ApplyLiveAsync([TimelineEntry(ReviewMapping, "legacy:10")]);
        JourneyDocument saved = (await store.LoadAsync("F123", legacy.FileName)).Journey!;
        Assert.Equal(1, saved.CurrentSystem!.Counts.BodyScans);
        Assert.Equal(1, saved.CurrentSystem.Counts.DetailedSurfaceScans);
        Assert.Equal(2_700_541, saved.CurrentSystem.Counts.ExplorationRewards);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordedScanRestoresContextAfterOlderBaselinePriming(bool replayNewerScan)
    {
        var processor = new JourneyJournalProcessor(LegacyScanJourney(), new ExobiologyReferenceCatalog([]), true);
        JournalEventEnvelope old = TimelineEntry(
            ReviewScan.Replace(":false", ":true", StringComparison.Ordinal),
            "context:7"
        );
        JournalEventEnvelope newer = TimelineEntry(
            ReviewScan.Replace("00:07:00", "00:09:00", StringComparison.Ordinal),
            "context:9"
        );
        processor.ApplyCatchUp([old]);
        Assert.True(processor.Apply(newer));
        var resumed = new JourneyJournalProcessor(processor.Journey, new ExobiologyReferenceCatalog([]), true);
        JournalEventEnvelope mapping = TimelineEntry(ReviewMapping, "context:10");
        JourneyReplaySummary mapped = resumed.ApplyCatchUp(replayNewerScan ? [old, newer, mapping] : [old, mapping]);
        Assert.Equal(1, mapped.Journey.CurrentSystem!.Counts.BodyScans);
        Assert.Equal(2_700_541, mapped.Journey.CurrentSystem.Counts.ExplorationRewards);
    }

    [Fact]
    public void LateActivityAtTheBaselineDepartureBelongsToTheClosedVisit()
    {
        JourneyDocument baseline = LegacyScanJourney();
        var processor = new JourneyJournalProcessor(
            baseline with
            {
                RecordTrackingStart = baseline.StartTime,
                RecordTrackingStartComplete = true,
                VisitedSystems = [baseline.VisitedSystems[0] with { Departed = baseline.Watermark }],
            },
            new ExobiologyReferenceCatalog([]),
            true
        );
        Assert.True(
            processor.Apply(
                TimelineEntry(BoundaryShot.Replace("00:06:00", "00:08:00", StringComparison.Ordinal), "boundary:0")
            )
        );
        Assert.Equal(1, Assert.Single(processor.Journey.VisitedSystems).Counts.Screenshots);
        Assert.Null(processor.Journey.CurrentSystem);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConsistentPartialCopiesWithRepeatedSameSecondCapturesRemainUsable(
        bool partialFirst,
        bool savedPartial
    )
    {
        string copy = Path.Combine(temporaryDirectory, partialFirst ? "a-copy" : "z-copy");
        if (savedPartial)
        {
            await WriteJournalAsync(
                BoundaryJournal,
                new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                BasicJournal("2026-07-01T00:05:00Z", string.Join('\n', OrderArrival, BoundaryShot, OrderMusic)) + "\n"
            );
            JourneyService earlier = CreateService();
            JourneyJournalSystemSearchResult selected = await earlier.FindLatestStartAsync("F123", true, 42);
            await earlier.BeginAsync(new("F123", "Test", true, "Copies", "", selected.Entry!));
            Assert.Equal([0, 1], earlier.ActiveJourney!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        }
        Directory.CreateDirectory(copy);
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal(
                "2026-07-01T00:05:00Z",
                string.Join('\n', BoundaryShot, OrderArrival, BoundaryShot, OrderMusic)
            ) + "\n"
        );
        await File.WriteAllTextAsync(
            Path.Combine(copy, BoundaryJournal),
            BasicJournal("2026-07-01T00:05:00Z", string.Join('\n', OrderArrival, BoundaryShot, OrderMusic)) + "\n"
        );
        JourneyService service = BoundaryService(partialFirst ? [copy, JournalDirectory] : [JournalDirectory, copy]);
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult begun = savedPartial
            ? await BoundaryService([JournalDirectory, copy, Path.Combine(temporaryDirectory, "missing")])
                .InitializeActiveAsync("F123", true)
            : await service.BeginAsync(new("F123", "Test", true, "Copies", "", start.Entry!));
        if (!savedPartial)
        {
            Assert.Empty(begun.Errors);
        }
        Assert.Equal(["Sol", "Sirius"], begun.Journey!.VisitedSystems.Select(visit => visit.StarSystem.Name));
        Assert.Equal([1, 1], begun.Journey.VisitedSystems.Select(visit => visit.Counts.Screenshots));
    }

    [Fact]
    public async Task CompleteReplayRetainsOrderingLearnedBeforeTheSourcesBecamePartial()
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z", string.Join('\n', OrderArrival, BoundaryShot, OrderMusic)) + "\n"
        );
        JourneyService original = CreateService();
        JourneyJournalSystemSearchResult start = await original.FindLatestStartAsync("F123", true, 42);
        await original.BeginAsync(new("F123", "Test", true, "Order", "", start.Entry!));
        string copy = Path.Combine(temporaryDirectory, "z-copy");
        Directory.CreateDirectory(copy);
        await File.WriteAllTextAsync(
            Path.Combine(JournalDirectory, BoundaryJournal),
            BasicJournal("2026-07-01T00:05:00Z", BoundaryShot + "\n" + OrderMusic) + "\n"
        );
        await File.WriteAllTextAsync(
            Path.Combine(copy, BoundaryJournal),
            BasicJournal("2026-07-01T00:05:00Z", OrderArrival + "\n" + OrderMusic) + "\n"
        );
        JourneyServiceResult rebuilt = await BoundaryService([JournalDirectory, copy])
            .InitializeActiveAsync("F123", true);
        Assert.Equal([0, 1], rebuilt.Journey!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        Assert.Equal("Sirius", rebuilt.Journey.CurrentSystem!.StarSystem.Name);
    }

    [Fact]
    public async Task ShiftedMonitorCopyDoesNotLinkItsRootToAnotherSourcesTail()
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        await service.BeginAsync(new("F123", "Test", true, "Roots", "", start.Entry!));
        string file = "Journal.2026-07-01T000800.01.log";
        string content =
            BasicJournal("2026-07-01T00:08:00Z")
                .Replace("00:00:00", "00:08:00", StringComparison.Ordinal)
                .Replace("00:00:01", "00:08:00", StringComparison.Ordinal) + "\n";
        await WriteJournalAsync(file, new DateTime(2026, 7, 1, 0, 8, 0, DateTimeKind.Utc), content);
        await service.ApplyLiveAsync(
            (await new JournalDirectoryMonitor(JournalDirectory, "F123").PollAsync()).JournalEvents
        );
        await service.ApplyLiveAsync(
            (await new JournalDirectoryMonitor(JournalDirectory, "F123").PollAsync()).JournalEvents
        );
        string copy = Path.Combine(temporaryDirectory, "shifted");
        Directory.CreateDirectory(copy);
        await File.WriteAllTextAsync(Path.Combine(copy, file), new string('\n', 1000) + content);
        await service.ApplyLiveAsync((await new JournalDirectoryMonitor(copy, "F123").PollAsync()).JournalEvents);
        await service.ApplyLiveAsync([
            TimelineEntry(BoundaryShot.Replace("00:06:00", "00:09:00", StringComparison.Ordinal), "root:9"),
        ]);
        Assert.Equal(1, service.ActiveJourney!.CurrentSystem!.Counts.Screenshots);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingObservationReachesAFileConcludedByAnotherWriter(bool edit)
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        bool reject = false;
        var store = new JourneyStore(
            DataDirectory,
            (path, token) =>
                reject
                    ? Task.FromException<FileStream>(new IOException("Unavailable"))
                    : FileMutationLease.AcquireAsync(path, token)
        );
        JourneyService pending = BoundaryService([JournalDirectory], store);
        JourneyJournalSystemSearchResult start = await pending.FindLatestStartAsync("F123", true, 42);
        JourneyDocument begun = (
            await pending.BeginAsync(new("F123", "Test", true, "Pending", "", start.Entry!))
        ).Journey!;
        reject = true;
        await Assert.ThrowsAsync<IOException>(() =>
            pending.ApplyLiveAsync([
                TimelineEntry(BoundaryShot.Replace("00:06:00", "00:07:00", StringComparison.Ordinal), "pending:7"),
            ])
        );
        JourneyService other = CreateService();
        await other.InitializeActiveAsync("F123", true);
        JourneyDocument completed = (
            await other.ConcludeActiveAsync("Test", new DateTimeOffset(2026, 7, 1, 0, 9, 0, TimeSpan.Zero))
        )!;
        reject = false;
        if (edit)
        {
            await pending.InitializeActiveAsync("F456", true);
            await pending.SaveMetadataAsync(completed, "Completed edit", "");
        }
        else
        {
            Assert.Null((await pending.InitializeActiveAsync("F123", true)).Journey);
        }
        JourneyDocument result = (await store.LoadAsync("F123", begun.FileName)).Journey!;
        Assert.False(result.IsActive);
        Assert.Equal(completed.EndTime, result.EndTime);
        Assert.Equal(1, Assert.Single(result.VisitedSystems).Counts.Screenshots);
        Assert.Null(
            (await new CommanderProfileStore(DataDirectory).LoadAsync("F123", true)).Data!.ActiveJourneyFileName
        );
    }

    private JourneyDocument LegacyScanJourney()
    {
        var start = new DateTimeOffset(2026, 7, 1, 0, 5, 0, TimeSpan.Zero);
        var visit = new JourneySystemVisit(
            new("Sol", 42, new GalacticCoordinate(0, 0, 0)),
            start,
            null,
            JourneyCounts.Empty with
            {
                BodyScans = 1,
                ExplorationRewards = 449_200,
            },
            null,
            null,
            new HashSet<int> { 4 },
            null,
            null,
            null,
            null
        );
        return new(
            "legacy",
            Path.Combine(DataDirectory, "journey", "F123", "legacy.json"),
            "F123",
            "Test",
            "Legacy",
            "",
            BoundaryJournal,
            start,
            null,
            start.AddMinutes(3),
            [visit]
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEditRetainsUnpersistedLiveProgressAndAnotherWritersSavedNotes(bool noteEdit)
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
        );
        bool rejectWrites = false;
        var store = new JourneyStore(
            DataDirectory,
            (path, token) =>
                rejectWrites
                    ? Task.FromException<FileStream>(new IOException("Temporarily unavailable Journey storage"))
                    : FileMutationLease.AcquireAsync(path, token)
        );
        var service = new JourneyService(
            store,
            new JourneyJournalHistoryReader(JournalDirectory),
            new CommanderProfileStore(DataDirectory),
            new ExobiologyReferenceCatalog([])
        );
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyDocument original = (
            await service.BeginAsync(new("F123", "Test", true, "Original", "", start.Entry!))
        ).Journey!;
        rejectWrites = true;
        await Assert.ThrowsAsync<IOException>(() =>
            service.ApplyLiveAsync([
                Parse("""{"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}"""),
                Parse(
                    """{"timestamp":"2026-07-01T00:07:00Z","event":"FSDJump","StarSystem":"Lave","SystemAddress":43,"StarPos":[1,2,3]}"""
                ),
                Parse("""{"timestamp":"2026-07-01T00:08:00Z","event":"Screenshot"}"""),
            ])
        );
        rejectWrites = false;
        await CreateService().RecordNoteAsync(original, 42, original.VisitedSystems[0].Arrived);
        JourneyDocument saved = noteEdit
            ? await service.RecordNoteAsync(original, 43, new DateTimeOffset(2026, 7, 1, 0, 7, 0, TimeSpan.Zero))
            : await service.SaveMetadataAsync(original, "Renamed", "Field notes");
        Assert.Equal(["Sol", "Lave"], saved.VisitedSystems.Select(visit => visit.StarSystem.Name));
        Assert.Equal([1, 1], saved.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        Assert.Equal([1, noteEdit ? 1 : 0], saved.VisitedSystems.Select(visit => visit.Counts.Notes));
        Assert.Equal(noteEdit ? "Original" : "Renamed", saved.Name);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 0, 8, 0, TimeSpan.Zero), saved.Watermark);
        await service.ApplyLiveAsync([]);
        JourneyDocument stored = (await store.LoadAsync("F123", original.FileName)).Journey!;
        Assert.Equal([1, 1], stored.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        Assert.Equal([1, noteEdit ? 1 : 0], service.ActiveJourney!.VisitedSystems.Select(visit => visit.Counts.Notes));
    }

    [Fact]
    public async Task ApparentlyCompleteHistoryCannotReplaceDifferentSavedRecordsWithEqualTotals()
    {
        await BeginBoundaryJourneyAsync();
        string path = Path.Combine(JournalDirectory, BoundaryJournal);
        string replacement = "{\"timestamp\":\"2026-07-01T00:06:30Z\",\"event\":\"Screenshot\"}";
        await File.WriteAllTextAsync(path, BasicJournal("2026-07-01T00:05:00Z", replacement) + "\n");
        JourneyServiceResult resumed = await CreateService().InitializeActiveAsync("F123", true);
        Assert.Equal(2, Assert.Single(resumed.Journey!.VisitedSystems).Counts.Screenshots);
    }

    [Theory]
    [InlineData("screenshots")]
    [InlineData("departure")]
    [InlineData("older-touchdown")]
    [InlineData("refresh")]
    [InlineData("later-visit")]
    [InlineData("missing-arrival")]
    [InlineData("conclude")]
    [InlineData("unknown-coverage")]
    [InlineData("older-body-count")]
    [InlineData("newer-body-count")]
    [InlineData("equal-body-count")]
    public async Task IndependentPendingRecordsMergeWithoutLosingActivityOrVisitLifecycle(string scenario)
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        bool reject = false;
        var store = new JourneyStore(
            DataDirectory,
            (path, token) =>
                reject
                    ? Task.FromException<FileStream>(new IOException("Unavailable"))
                    : FileMutationLease.AcquireAsync(path, token)
        );
        JourneyService pending = BoundaryService([JournalDirectory], store);
        JourneyJournalSystemSearchResult start = await pending.FindLatestStartAsync("F123", true, 42);
        JourneyDocument saved = (
            await pending.BeginAsync(new("F123", "Test", true, "Records", "", start.Entry!))
        ).Journey!;
        reject = true;
        JournalEventEnvelope[] local = scenario switch
        {
            "older-body-count" =>
            [
                Parse("{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSSDiscoveryScan\",\"BodyCount\":100}") with
                {
                    SourceRecordIdentity = "J1:1",
                },
            ],
            "equal-body-count" =>
            [
                Parse("{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"FSSDiscoveryScan\",\"BodyCount\":100}") with
                {
                    SourceRecordIdentity = "J1:1",
                },
            ],
            "newer-body-count" =>
            [
                Parse("{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"FSSDiscoveryScan\",\"BodyCount\":110}") with
                {
                    SourceRecordIdentity = "J1:1",
                },
            ],
            "missing-arrival" =>
            [
                Parse(
                    "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}"
                ) with
                {
                    SourceRecordIdentity = "J1:1",
                },
                Parse("{\"timestamp\":\"2026-07-01T00:06:01Z\",\"event\":\"Screenshot\"}") with
                {
                    SourceRecordIdentity = "J1:2",
                },
            ],
            _ => [Parse(BoundaryShot) with { SourceRecordIdentity = "J1:1" }],
        };
        await Assert.ThrowsAsync<IOException>(() => pending.ApplyLiveAsync(local));
        reject = false;
        JourneyService other = CreateService();
        await other.InitializeActiveAsync("F123", true);
        JournalEventEnvelope second = scenario switch
        {
            "older-body-count" or "equal-body-count" => Parse(
                "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"FSSAllBodiesFound\",\"Count\":110}"
            ),
            "newer-body-count" => Parse(
                "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSSAllBodiesFound\",\"Count\":100}"
            ),
            "later-visit" or "missing-arrival" => Parse(
                "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Lave\",\"SystemAddress\":43,\"StarPos\":[10,0,0]}"
            ),
            "screenshots" => Parse("{\"timestamp\":\"2026-07-01T00:06:30Z\",\"event\":\"Screenshot\"}"),
            "departure" => Parse(
                "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}"
            ),
            _ => Parse("{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Touchdown\",\"Body\":\"Sol A 1\"}"),
        };
        second = second with { SourceRecordIdentity = "J2:1" };
        JournalEventEnvelope music = Parse("{\"timestamp\":\"2026-07-01T00:08:00Z\",\"event\":\"Music\"}") with
        {
            SourceRecordIdentity = "J2:2",
        };
        await other.ApplyLiveAsync([second, music]);
        if (scenario == "unknown-coverage")
        {
            JourneyDocument covered = (
                await new JourneyStore(DataDirectory).LoadAsync("F123", saved.FileName)
            ).Journey!;
            await new JourneyStore(DataDirectory).SaveAsync(
                covered with
                {
                    WatermarkRecords = null,
                    WatermarkRecordsComplete = null,
                    RecordTrackingStart = null,
                    RecordedJournalRecords = null,
                    ObservationHistory = null,
                }
            );
            await Assert.ThrowsAsync<IOException>(() => pending.ApplyLiveAsync([music]));
            Assert.Equal(1, pending.ActiveJourney!.CurrentSystem!.Counts.Screenshots);
            JourneyDocument unchanged = (
                await new JourneyStore(DataDirectory).LoadAsync("F123", saved.FileName)
            ).Journey!;
            Assert.Equal(0, Assert.Single(unchanged.VisitedSystems).Counts.Screenshots);
            await new JourneyStore(DataDirectory).SaveAsync(covered);
            await pending.ApplyLiveAsync([]);
        }
        else if (scenario == "conclude")
        {
            JourneyDocument? concluded = await pending.ConcludeActiveAsync(
                "Test",
                new DateTimeOffset(2026, 7, 1, 0, 9, 0, TimeSpan.Zero)
            );
            Assert.False(concluded!.IsActive);
        }
        else if (scenario == "refresh")
        {
            await pending.InitializeActiveAsync("F123", true);
        }
        else
        {
            await pending.ApplyLiveAsync([music]);
        }
        await pending.ApplyLiveAsync([second, music]);
        JourneyDocument stored = (await new JourneyStore(DataDirectory).LoadAsync("F123", saved.FileName)).Journey!;
        if (scenario is "later-visit" or "missing-arrival")
        {
            Assert.Equal(
                scenario == "later-visit" ? ["Sol", "Lave"] : ["Sol", "Sirius", "Lave"],
                stored.VisitedSystems.Select(visit => visit.StarSystem.Name)
            );
            Assert.Equal(
                scenario == "later-visit" ? [1, 0] : [0, 1, 0],
                stored.VisitedSystems.Select(visit => visit.Counts.Screenshots)
            );
            Assert.Equal(
                new DateTimeOffset(2026, 7, 1, 0, scenario == "later-visit" ? 7 : 6, 0, TimeSpan.Zero),
                stored.VisitedSystems[0].Departed
            );
            Assert.Equal("Lave", stored.CurrentSystem!.StarSystem.Name);
            return;
        }
        JourneySystemVisit visit = Assert.Single(stored.VisitedSystems);
        int expectedScreenshots = scenario == "screenshots" ? 2 : 1;
        if (scenario is "older-body-count" or "newer-body-count" or "equal-body-count")
        {
            expectedScreenshots = 0;
        }
        Assert.Equal(expectedScreenshots, visit.Counts.Screenshots);
        if (scenario is "older-body-count" or "newer-body-count" or "equal-body-count")
        {
            Assert.Equal(110, visit.Counts.BodyCount);
        }
        Assert.Equal(
            scenario is "older-touchdown" or "refresh" or "conclude" or "unknown-coverage" ? 1 : 0,
            visit.Counts.Touchdowns
        );
        Assert.Equal(
            scenario == "departure" ? new DateTimeOffset(2026, 7, 1, 0, 7, 0, TimeSpan.Zero) : (DateTimeOffset?)null,
            visit.Departed
        );
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 0, 8, 0, TimeSpan.Zero), stored.Watermark);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownLiveRecordsAtAnUnknownLegacyBoundaryAreNotRepeatedAfterTruncation(bool failCatchUpSave)
    {
        JourneyDocument saved = await BeginBoundaryJourneyAsync();
        await new JourneyStore(DataDirectory).SaveAsync(
            saved with
            {
                WatermarkRecords = null,
                WatermarkRecordsComplete = null,
                RecordTrackingStart = null,
                RecordedJournalRecords = null,
                ObservationHistory = null,
            }
        );
        string path = Path.Combine(JournalDirectory, BoundaryJournal);
        int leases = 0;
        bool failed = false;
        var store = new JourneyStore(
            DataDirectory,
            (file, token) =>
            {
                if (failCatchUpSave && ++leases == 2)
                {
                    failed = true;
                    return Task.FromException<FileStream>(new IOException("Injected catch-up write failure"));
                }
                return FileMutationLease.AcquireAsync(file, token);
            }
        );
        JourneyService service = BoundaryService(
            [JournalDirectory, Path.Combine(temporaryDirectory, "unavailable")],
            store
        );
        JourneyServiceResult initialized = await service.InitializeActiveAsync("F123", true);
        if (failCatchUpSave)
        {
            Assert.True(failed);
            Assert.Contains(
                initialized.Errors,
                error => error.Contains("Injected catch-up write failure", StringComparison.Ordinal)
            );
        }
        await service.SaveMetadataAsync(service.ActiveJourney!, "Renamed legacy Journey", "");
        var monitor = new JournalDirectoryMonitor(JournalDirectory, "F123");
        await monitor.PollAsync();
        await File.AppendAllTextAsync(path, BoundaryShot + "\n  \n");
        await service.ApplyLiveAsync((await monitor.PollAsync()).JournalEvents);
        Assert.Equal(2, service.ActiveJourney!.CurrentSystem!.Counts.Screenshots);
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            stream.SetLength(stream.Length - 3);
        }
        await service.ApplyLiveAsync((await monitor.PollAsync()).JournalEvents);
        Assert.Equal(2, service.ActiveJourney.CurrentSystem.Counts.Screenshots);
    }

    [Fact]
    public async Task IncompleteHistoryRecognizesThePreviousPhysicalReceiptFormat()
    {
        JourneyDocument saved = await BeginBoundaryJourneyAsync();
        var monitor = new JournalDirectoryMonitor(JournalDirectory, "F123");
        JournalEventEnvelope shot = (await monitor.PollAsync()).JournalEvents.Single(entry =>
            entry.EventName == "Screenshot"
        );
        // Previous on-disk contract: original byte identity followed by the raw JSON SHA-256.
        string physical =
            shot.SourceRecordIdentity
            + ":"
            + Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(BoundaryShot))
            );
        await new JourneyStore(DataDirectory).SaveAsync(
            saved with
            {
                WatermarkRecords = new HashSet<string> { physical },
                WatermarkRecordsComplete = null,
                RecordTrackingStart = null,
                RecordedJournalRecords = null,
                ObservationHistory = null,
            }
        );
        JourneyService service = BoundaryService([JournalDirectory, Path.Combine(temporaryDirectory, "unavailable")]);
        JourneyServiceResult resumed = await service.InitializeActiveAsync("F123", true);
        Assert.Equal(1, Assert.Single(resumed.Journey!.VisitedSystems).Counts.Screenshots);
    }

    private const string BoundaryJournal = "Journal.2026-07-01T000000.01.log";
    private const string BoundaryShot = "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"Screenshot\"}";

    [Fact]
    public async Task LegacyBoundaryRemainsUnknownUntilNewerActivityArrives()
    {
        JourneyDocument saved = await BeginBoundaryJourneyAsync();
        await new JourneyStore(DataDirectory).SaveAsync(
            saved with
            {
                WatermarkRecords = null,
                WatermarkRecordsComplete = null,
                RecordTrackingStart = null,
                RecordedJournalRecords = null,
                ObservationHistory = null,
            }
        );
        JourneyService legacy = BoundaryService([JournalDirectory, Path.Combine(temporaryDirectory, "unavailable")]);
        await legacy.InitializeActiveAsync("F123", true);
        var monitor = new JournalDirectoryMonitor(JournalDirectory, "F123");
        await monitor.PollAsync();
        await File.AppendAllTextAsync(Path.Combine(JournalDirectory, BoundaryJournal), BoundaryShot + "\n");
        await legacy.ApplyLiveAsync((await monitor.PollAsync()).JournalEvents);
        Assert.Equal(2, legacy.ActiveJourney!.CurrentSystem!.Counts.Screenshots);

        JourneyService resumed = BoundaryService([JournalDirectory, Path.Combine(temporaryDirectory, "unavailable")]);
        await resumed.InitializeActiveAsync("F123", true);
        Assert.Equal(2, resumed.ActiveJourney!.CurrentSystem!.Counts.Screenshots);
    }

    [Fact]
    public async Task EqualWatermarkCatchUpSurvivesAnEditAndRestart()
    {
        await BeginBoundaryJourneyAsync();
        await File.AppendAllTextAsync(Path.Combine(JournalDirectory, BoundaryJournal), BoundaryShot + "\n");
        JourneyService resumed = BoundaryService([JournalDirectory, Path.Combine(temporaryDirectory, "unavailable")]);
        JourneyServiceResult result = await resumed.InitializeActiveAsync("F123", true);
        Assert.Equal(2, result.Journey!.CurrentSystem!.Counts.Screenshots);
        JourneyDocument edited = await resumed.SaveMetadataAsync(result.Journey, "Renamed", "Kept");
        Assert.Equal(2, edited.CurrentSystem!.Counts.Screenshots);
        JourneyDocument stored = (await new JourneyStore(DataDirectory).LoadAsync("F123", edited.FileName)).Journey!;
        Assert.Equal(2, stored.CurrentSystem!.Counts.Screenshots);
    }

    [Fact]
    public async Task ShiftedCopyResumeDoesNotDuplicateSavedBoundaryCaptures()
    {
        JourneyDocument saved = await BeginBoundaryJourneyAsync();
        string shifted = Path.Combine(temporaryDirectory, "shifted");
        Directory.CreateDirectory(shifted);
        string original = Path.Combine(JournalDirectory, BoundaryJournal);
        string contents = await File.ReadAllTextAsync(original);
        await File.WriteAllTextAsync(
            Path.Combine(shifted, BoundaryJournal),
            contents.Replace(
                BoundaryShot,
                "{\"timestamp\":\"2026-07-01T00:05:30Z\",\"event\":\"Music\"}\n" + BoundaryShot,
                StringComparison.Ordinal
            )
        );
        File.Delete(original);
        JourneyService resumed = BoundaryService([shifted, Path.Combine(temporaryDirectory, "unavailable")]);
        JourneyServiceResult result = await resumed.InitializeActiveAsync("F123", true);
        Assert.Equal(1, result.Journey!.CurrentSystem!.Counts.Screenshots);
        JourneyDocument edited = await resumed.SaveMetadataAsync(saved, "Relocated", "");
        Assert.Equal(1, edited.CurrentSystem!.Counts.Screenshots);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CoveringBoundaryCannotDiscardEarlierUnsavedActivity(
        bool newerStoredWatermark,
        bool divergentActivity
    )
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        bool reject = false;
        var store = new JourneyStore(
            DataDirectory,
            (path, token) =>
                reject
                    ? Task.FromException<FileStream>(new IOException("Storage temporarily unavailable"))
                    : FileMutationLease.AcquireAsync(path, token)
        );
        JourneyService pending = BoundaryService([JournalDirectory], store);
        JourneyJournalSystemSearchResult start = await pending.FindLatestStartAsync("F123", true, 42);
        JourneyDocument saved = (
            await pending.BeginAsync(new("F123", "Test", true, "Pending", "", start.Entry!))
        ).Journey!;
        reject = true;
        await Assert.ThrowsAsync<IOException>(() =>
            pending.ApplyLiveAsync([Parse(BoundaryShot) with { SourceRecordIdentity = "J1:1" }])
        );
        reject = false;
        JourneyService other = CreateService();
        await other.InitializeActiveAsync("F123", true);
        JournalEventEnvelope music = Parse("{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Music\"}") with
        {
            SourceRecordIdentity = "J2:1",
        };
        await other.ApplyLiveAsync([music]);
        if (newerStoredWatermark)
        {
            await other.ApplyLiveAsync([
                Parse("{\"timestamp\":\"2026-07-01T00:08:00Z\",\"event\":\"Music\"}") with
                {
                    SourceRecordIdentity = "J2:2",
                },
            ]);
        }
        if (divergentActivity)
        {
            JournalEventEnvelope touchdown = Parse(
                "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Touchdown\",\"Body\":\"Sol A 1\"}"
            ) with
            {
                SourceRecordIdentity = "J2:2",
            };
            await other.ApplyLiveAsync([touchdown]);
            await pending.ApplyLiveAsync([music]);
            JourneyDocument conflicted = (
                await new JourneyStore(DataDirectory).LoadAsync("F123", saved.FileName)
            ).Journey!;
            Assert.Equal(1, conflicted.CurrentSystem!.Counts.Touchdowns);
            Assert.Equal(1, conflicted.CurrentSystem.Counts.Screenshots);
            Assert.Equal(1, pending.ActiveJourney!.CurrentSystem!.Counts.Screenshots);
            await pending.ApplyLiveAsync([touchdown]);
            Assert.Equal(1, pending.ActiveJourney.CurrentSystem.Counts.Touchdowns);
        }
        else
        {
            await pending.ApplyLiveAsync([music]);
        }
        Assert.Equal(1, pending.ActiveJourney!.CurrentSystem!.Counts.Screenshots);
        JourneyDocument stored = (await new JourneyStore(DataDirectory).LoadAsync("F123", saved.FileName)).Journey!;
        Assert.Equal(1, stored.CurrentSystem!.Counts.Screenshots);
        Assert.Equal(
            new DateTimeOffset(2026, 7, 1, 0, newerStoredWatermark ? 8 : 7, 0, TimeSpan.Zero),
            stored.Watermark
        );
    }

    private async Task<JourneyDocument> BeginBoundaryJourneyAsync()
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z", BoundaryShot) + "\n"
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        return (await service.BeginAsync(new("F123", "Test", true, "Boundary", "", start.Entry!))).Journey!;
    }

    private JourneyService BoundaryService(IReadOnlyList<string> folders, JourneyStore? store = null) =>
        new(
            store ?? new JourneyStore(DataDirectory),
            new JourneyJournalHistoryReader(folders),
            new CommanderProfileStore(DataDirectory),
            new ExobiologyReferenceCatalog([])
        );

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task StaggeredReadersKeepEachDistinctSameSecondEventExactlyOnce(
        bool historyCatchUp,
        bool sameSecondPrefix
    )
    {
        const string fileName = "Journal.2026-07-01T000000.01.log";
        await WriteJournalAsync(
            fileName,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
                .Replace("Drew", "Pilot 🚀", StringComparison.Ordinal)
                .ReplaceLineEndings("\r\n") + "\r\n"
        );
        string path = Path.Combine(JournalDirectory, fileName);
        var slowMonitor = new JournalDirectoryMonitor(JournalDirectory, "F123");
        var fastMonitor = new JournalDirectoryMonitor(JournalDirectory, "F123");
        await slowMonitor.PollAsync();
        await fastMonitor.PollAsync();
        JourneyService slow = CreateService();
        JourneyJournalSystemSearchResult start = await slow.FindLatestStartAsync("F123", true, 42);
        JourneyDocument original = (
            await slow.BeginAsync(new("F123", "Pilot", true, "Shared expedition", "", start.Entry!))
        ).Journey!;
        JourneyService fast = CreateService();
        if (!historyCatchUp)
        {
            await fast.InitializeActiveAsync("F123", true);
        }
        const string shot = "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Screenshot\"}\n";
        await File.AppendAllTextAsync(
            path,
            "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"Music\",\"MusicTrack\":\"Exploration\"}\n"
        );
        if (sameSecondPrefix)
        {
            await File.AppendAllTextAsync(path, shot);
        }
        JournalMonitorUpdate slowPrefix = await slowMonitor.PollAsync();
        await File.AppendAllTextAsync(path, shot);
        if (historyCatchUp)
        {
            await fast.InitializeActiveAsync("F123", true);
        }
        else
        {
            await fast.ApplyLiveAsync((await fastMonitor.PollAsync()).JournalEvents);
        }
        Assert.Equal(sameSecondPrefix ? 2 : 1, fast.ActiveJourney?.CurrentSystem?.Counts.Screenshots);
        await slow.ApplyLiveAsync(slowPrefix.JournalEvents);
        Assert.Equal(sameSecondPrefix ? 2 : 1, slow.ActiveJourney?.CurrentSystem?.Counts.Screenshots);
        // Identical payloads at different physical positions are distinct captures.
        await File.AppendAllTextAsync(path, shot);
        await slow.ApplyLiveAsync((await slowMonitor.PollAsync()).JournalEvents);
        Assert.Equal(sameSecondPrefix ? 3 : 2, slow.ActiveJourney?.CurrentSystem?.Counts.Screenshots);
        await fast.ApplyLiveAsync((await fastMonitor.PollAsync()).JournalEvents);
        JourneyDocument stored = (await new JourneyStore(DataDirectory).LoadAsync("F123", original.FileName)).Journey!;
        Assert.Equal(sameSecondPrefix ? 3 : 2, stored.CurrentSystem!.Counts.Screenshots);
        Assert.Equal(sameSecondPrefix ? 3 : 2, fast.ActiveJourney?.CurrentSystem?.Counts.Screenshots);
    }

    [Fact]
    public async Task ShiftedPartialJournalRetainsSameSecondVisitOrderAcrossRestart()
    {
        const string shot = "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"Screenshot\"}";
        const string arrival =
            "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}";
        const string music = "{\"timestamp\":\"2026-07-01T00:08:00Z\",\"event\":\"Music\"}";
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z", shot + "\n" + music) + "\n"
        );
        JourneyService partial = CreateService();
        JourneyJournalSystemSearchResult start = await partial.FindLatestStartAsync("F123", true, 42);
        await partial.BeginAsync(new("F123", "Test", true, "Same-second arrival", "", start.Entry!));
        Assert.Equal(1, partial.ActiveJourney!.CurrentSystem!.Counts.Screenshots);
        await File.WriteAllTextAsync(
            Path.Combine(JournalDirectory, BoundaryJournal),
            BasicJournal("2026-07-01T00:05:00Z", arrival + "\n" + shot + "\n" + music) + "\n"
        );
        string[] sources = [JournalDirectory, Path.Combine(temporaryDirectory, "missing-source")];
        JourneyService corrected = BoundaryService(sources);
        JourneyServiceResult result = await corrected.InitializeActiveAsync("F123", true);
        Assert.Equal(["Sol", "Sirius"], result.Journey!.VisitedSystems.Select(visit => visit.StarSystem.Name));
        Assert.Equal([0, 1], result.Journey.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        JourneyServiceResult restarted = await BoundaryService(sources).InitializeActiveAsync("F123", true);
        Assert.Equal([0, 1], restarted.Journey!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        Assert.Equal("Sirius", restarted.Journey.CurrentSystem!.StarSystem.Name);
    }

    [Theory]
    [InlineData("activity")]
    [InlineData("closed-gap")]
    [InlineData("return")]
    [InlineData("departure")]
    [InlineData("location")]
    public async Task LearningAnEarlierArrivalReplaysAlreadyObservedHistory(string scenario)
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        JourneyService complete = CreateService();
        JourneyJournalSystemSearchResult start = await complete.FindLatestStartAsync("F123", true, 42);
        JourneyDocument saved = (
            await complete.BeginAsync(new("F123", "Test", true, "Timeline", "", start.Entry!))
        ).Journey!;
        JourneyService partial = CreateService();
        await partial.InitializeActiveAsync("F123", true);
        JournalEventEnvelope arrival = TimelineEntry(
            "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}",
            "shared:1"
        );
        JournalEventEnvelope screenshot = TimelineEntry(
            "{\"timestamp\":\"2026-07-01T00:06:01Z\",\"event\":\"Screenshot\"}",
            "shared:2"
        );
        JournalEventEnvelope departure = TimelineEntry(
            "{\"timestamp\":\"2026-07-01T00:06:30Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}",
            "shared:3"
        );
        JournalEventEnvelope onward = TimelineEntry(
            scenario == "return"
                ? "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sol\",\"SystemAddress\":42,\"StarPos\":[0,0,0]}"
                : "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Lave\",\"SystemAddress\":43,\"StarPos\":[10,0,0]}",
            "shared:4"
        );
        JournalEventEnvelope location = TimelineEntry(
            "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Location\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}",
            "shared:5"
        );
        JournalEventEnvelope music = TimelineEntry(
            "{\"timestamp\":\"2026-07-01T00:08:00Z\",\"event\":\"Music\"}",
            "shared:6"
        );
        JournalEventEnvelope[] suffix = scenario switch
        {
            "activity" => [screenshot, music],
            "closed-gap" =>
            [
                TimelineEntry(
                    "{\"timestamp\":\"2026-07-01T00:05:30Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}",
                    "shared:0"
                ),
                screenshot,
                music,
            ],
            "return" => [onward, music],
            "departure" => [departure, onward, music],
            _ => [location, music],
        };
        await partial.ApplyLiveAsync(suffix);
        if (scenario == "location")
        {
            await partial.RecordNoteAsync(
                partial.ActiveJourney!,
                44,
                new DateTimeOffset(2026, 7, 1, 0, 7, 0, TimeSpan.Zero)
            );
        }
        await complete.ApplyLiveAsync([arrival, .. suffix]);
        JourneyDocument result = (await new JourneyStore(DataDirectory).LoadAsync("F123", saved.FileName)).Journey!;
        string[] names = scenario switch
        {
            "return" => ["Sol", "Sirius", "Sol"],
            "departure" => ["Sol", "Sirius", "Lave"],
            _ => ["Sol", "Sirius"],
        };
        Assert.Equal(names, result.VisitedSystems.Select(visit => visit.StarSystem.Name));
        Assert.Equal(
            scenario is "activity" or "closed-gap" ? [0, 1] : Enumerable.Repeat(0, names.Length),
            result.VisitedSystems.Select(visit => visit.Counts.Screenshots)
        );
        Assert.Equal(names[^1], result.CurrentSystem!.StarSystem.Name);
        if (scenario == "departure")
        {
            Assert.Equal(new DateTimeOffset(2026, 7, 1, 0, 6, 30, TimeSpan.Zero), result.VisitedSystems[1].Departed);
        }
        if (scenario == "location")
        {
            Assert.Equal(new DateTimeOffset(2026, 7, 1, 0, 6, 0, TimeSpan.Zero), result.VisitedSystems[1].Arrived);
            Assert.Equal([0, 1], result.VisitedSystems.Select(visit => visit.Counts.Notes));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MappingUsesScanContextAtTheTimeOfMappingAcrossAWholeBatch(bool failSave)
    {
        const string scan =
            "{\"timestamp\":\"2026-07-01T00:05:30Z\",\"event\":\"Scan\",\"SystemAddress\":42,\"BodyID\":4,\"PlanetClass\":\"High metal content body\",\"TerraformState\":\"Terraformable\",\"MassEM\":1,\"WasDiscovered\":false,\"WasMapped\":false}";
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z", scan) + "\n"
        );
        bool reject = false;
        var store = new JourneyStore(
            DataDirectory,
            (path, token) =>
                reject
                    ? Task.FromException<FileStream>(new IOException("Unavailable"))
                    : FileMutationLease.AcquireAsync(path, token)
        );
        JourneyService service = BoundaryService([JournalDirectory], store);
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        await service.BeginAsync(new("F123", "Test", true, "Mapping", "", start.Entry!));
        string[] events =
        [
            "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"SAAScanComplete\",\"SystemAddress\":42,\"BodyID\":4,\"ProbesUsed\":4,\"EfficiencyTarget\":6}",
            "{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}",
            "{\"timestamp\":\"2026-07-01T00:08:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}",
            "{\"timestamp\":\"2026-07-01T00:09:00Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}",
            "{\"timestamp\":\"2026-07-01T00:10:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sol\",\"SystemAddress\":42,\"StarPos\":[0,0,0]}",
            "{\"timestamp\":\"2026-07-01T00:11:00Z\",\"event\":\"Scan\",\"SystemAddress\":42,\"BodyID\":4,\"PlanetClass\":\"High metal content body\",\"TerraformState\":\"Terraformable\",\"MassEM\":1,\"WasDiscovered\":true,\"WasMapped\":true}",
        ];
        JournalEventEnvelope[] batch = events
            .Select((json, index) => TimelineEntry(json, "mapping:" + index))
            .ToArray();
        if (failSave)
        {
            reject = true;
            await Assert.ThrowsAsync<IOException>(() => service.ApplyLiveAsync(batch));
            reject = false;
            await service.ApplyLiveAsync([]);
        }
        else
        {
            await service.ApplyLiveAsync(batch);
        }
        // Established HMC, terraformable, one-Earth-mass reference values.
        Assert.Equal(
            [2_700_541L, 0L, 172_769L],
            service.ActiveJourney!.VisitedSystems.Select(visit => visit.Counts.ExplorationRewards)
        );
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("missing")]
    [InlineData("malformed")]
    public async Task PendingFailureDoesNotBlockAnotherProfileOrUnavailableSelectionRecovery(string scenario)
    {
        JourneyDocument original = await BeginBoundaryJourneyAsync();
        string originalBytes = await File.ReadAllTextAsync(original.FilePath);
        bool reject = false;
        var store = new JourneyStore(
            DataDirectory,
            (path, token) =>
                reject && Path.GetFileName(Path.GetDirectoryName(path)) == "F123"
                    ? Task.FromException<FileStream>(new IOException("Unavailable A"))
                    : FileMutationLease.AcquireAsync(path, token)
        );
        JourneyService service = BoundaryService([JournalDirectory], store);
        await service.InitializeActiveAsync("F123", true);
        reject = true;
        await Assert.ThrowsAsync<IOException>(() =>
            service.ApplyLiveAsync([
                TimelineEntry("{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Screenshot\"}", "A:1"),
            ])
        );
        if (scenario == "switch")
        {
            await WriteJournalAsync(
                "Journal.2026-07-02T000000.01.log",
                new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc),
                BasicJournal("2026-07-02T00:05:00Z")
                    .Replace("F123", "F456", StringComparison.Ordinal)
                    .Replace("Sol", "Lave", StringComparison.Ordinal)
                    .Replace("42", "43", StringComparison.Ordinal)
            );
            JourneyService other = CreateService();
            JourneyJournalSystemSearchResult start = await other.FindLatestStartAsync("F456", true, 43);
            JourneyDocument healthy = (
                await other.BeginAsync(new("F456", "Other", true, "Healthy", "", start.Entry!))
            ).Journey!;
            JourneyServiceResult switched = await service.InitializeActiveAsync("F456", true);
            Assert.Equal(healthy.FileName, switched.Journey!.FileName);
            Assert.Equal("F456", service.ActiveJourney!.FrontierId);
        }
        else
        {
            reject = false;
            if (scenario == "missing")
            {
                File.Delete(original.FilePath);
            }
            else
            {
                await File.WriteAllTextAsync(original.FilePath, "{");
            }
            JourneyServiceResult unavailable = await service.InitializeActiveAsync("F123", true);
            Assert.Null(unavailable.Journey);
            Assert.NotEmpty(unavailable.Errors);
            if (scenario == "missing")
            {
                Assert.Null(
                    (await new CommanderProfileStore(DataDirectory).LoadAsync("F123", true)).Data!.ActiveJourneyFileName
                );
            }
            else
            {
                Assert.Equal(original.FileName, unavailable.Recovery!.FileName);
            }
            await File.WriteAllTextAsync(original.FilePath, originalBytes);
            await new CommanderProfileStore(DataDirectory).SaveActiveJourneyAsync(
                "F123",
                "Test",
                true,
                original.FileName
            );
        }
        reject = false;
        JourneyServiceResult resumed = await service.InitializeActiveAsync("F123", true);
        Assert.Equal(2, resumed.Journey!.CurrentSystem!.Counts.Screenshots);
    }

    [Fact]
    public async Task FailedBeginCatchUpKeepsItsRecordingSelectionAndRecovers()
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        bool failed = false;
        string folder = Path.Combine(DataDirectory, "journey", "F123");
        var store = new JourneyStore(
            DataDirectory,
            (path, token) =>
            {
                if (!failed && Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json").Any())
                {
                    failed = true;
                    return Task.FromException<FileStream>(new IOException("Injected begin catch-up failure"));
                }
                return FileMutationLease.AcquireAsync(path, token);
            }
        );
        JourneyService service = BoundaryService([JournalDirectory], store);
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult begun = await service.BeginAsync(
            new("F123", "Test", true, "Begin retry", "", start.Entry!)
        );
        Assert.Contains(
            begun.Errors,
            error => error.Contains("Injected begin catch-up failure", StringComparison.Ordinal)
        );
        string selected = (await new CommanderProfileStore(DataDirectory).LoadAsync("F123", true))
            .Data!
            .ActiveJourneyFileName!;
        Assert.Equal(begun.Journey!.FileName, selected);
        Assert.Equal(selected, service.ActiveJourney!.FileName);
        await service.ApplyLiveAsync([
            TimelineEntry("{\"timestamp\":\"2026-07-01T00:07:00Z\",\"event\":\"Screenshot\"}", "begin:1"),
        ]);
        JourneyServiceResult resumed = await service.InitializeActiveAsync("F123", true);
        Assert.Equal(selected, resumed.Journey!.FileName);
        Assert.Equal(1, resumed.Journey.CurrentSystem!.Counts.Screenshots);
    }

    [Fact]
    public void ReceiptlessCatchUpDoesNotRepeatAnUnknownCurrentBoundary()
    {
        var start = new DateTimeOffset(2026, 7, 1, 0, 5, 0, TimeSpan.Zero);
        var visit = new JourneySystemVisit(
            new("Sol", 42, new GalacticCoordinate(0, 0, 0)),
            start,
            null,
            JourneyCounts.Empty,
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );
        var document = new JourneyDocument(
            "receiptless",
            "receiptless.json",
            "F123",
            "Test",
            "Receiptless",
            "",
            BoundaryJournal,
            start,
            null,
            start,
            [visit]
        );
        var processor = new JourneyJournalProcessor(document, new ExobiologyReferenceCatalog([]), true);
        JournalEventEnvelope screenshot = Parse(BoundaryShot);
        Assert.True(processor.Apply(screenshot));
        JourneyReplaySummary repeated = processor.ApplyCatchUp([screenshot]);
        Assert.Equal(0, repeated.ProcessedEventCount);
        Assert.Equal(1, repeated.IgnoredEventCount);
        Assert.Equal(1, repeated.Journey.CurrentSystem!.Counts.Screenshots);
    }

    private static JournalEventEnvelope TimelineEntry(string json, string identity) =>
        Parse(json) with
        {
            SourceRecordIdentity = identity,
        };

    private const string RepeatedOrderMusic =
        "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"Music\",\"MusicTrack\":\"Exploration\"}";

    [Fact]
    public async Task PhysicalReceiptsUseSourcePositionWhenCanonicalWitnessesArriveLater()
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        await service.BeginAsync(new("F123", "Test", true, "Physical receipts", "", start.Entry!));
        await service.ApplyLiveAsync([
            TimelineEntry(BoundaryShot, BoundaryJournal + ":200") with
            {
                SourceOrderEvidence = [],
            },
            TimelineEntry(BoundaryShot, BoundaryJournal + ":100") with
            {
                SourceOrderEvidence = [],
            },
        ]);
        await File.AppendAllTextAsync(
            Path.Combine(JournalDirectory, BoundaryJournal),
            string.Join('\n', BoundaryShot, OrderArrival, BoundaryShot, OrderMusic) + "\n"
        );
        JourneyServiceResult corrected = await service.ApplyLiveAsync(
            (await new JournalDirectoryMonitor(JournalDirectory, "F123").PollAsync()).JournalEvents
        );

        Assert.Empty(corrected.Errors);
        Assert.Equal(["Sol", "Sirius"], corrected.Journey!.VisitedSystems.Select(visit => visit.StarSystem.Name));
        Assert.Equal([1, 1], corrected.Journey.VisitedSystems.Select(visit => visit.Counts.Screenshots));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentRecordsCannotExhaustOrderingSearchForAConsistentRoute(bool sharedPredecessor)
    {
        string end = RepeatedOrderMusic.Replace("Exploration", "End", StringComparison.Ordinal);
        var suffixes = new List<string>
        {
            BoundaryShot,
            string.Join('\n', RepeatedOrderMusic, BoundaryShot, OrderArrival),
            string.Join('\n', OrderArrival, BoundaryShot, end),
            BoundaryShot + "\n" + BoundaryShot,
        };
        for (int index = 0; index < 9; index++)
        {
            string independent = RepeatedOrderMusic.Replace(
                "Exploration",
                "Independent" + index,
                StringComparison.Ordinal
            );
            suffixes.Add(sharedPredecessor ? RepeatedOrderMusic + "\n" + independent : independent);
        }
        var folders = new List<string>();
        for (int index = 0; index < suffixes.Count; index++)
        {
            string folder = Path.Combine(
                temporaryDirectory,
                index.ToString("D2", global::System.Globalization.CultureInfo.InvariantCulture)
            );
            folders.Add(folder);
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(
                Path.Combine(folder, BoundaryJournal),
                BasicJournal("2026-07-01T00:05:00Z", suffixes[index] + "\n" + OrderMusic) + "\n"
            );
        }
        JourneyService service = BoundaryService(folders);
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult result = await service.BeginAsync(
            new("F123", "Test", true, "Independent records", "", start.Entry!)
        );

        Assert.Empty(result.Errors);
        Assert.Equal([1, 1], result.Journey!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
    }

    [Fact]
    public async Task PartialCopyKeepsARepeatedScreenshotBeforeItsFollowingArrival()
    {
        string[] folders = ["a-arrival", "b-placement", "c-repeated"];
        string[] suffixes =
        [
            OrderArrival,
            string.Join('\n', RepeatedOrderMusic, BoundaryShot, OrderArrival),
            BoundaryShot + "\n" + BoundaryShot,
        ];
        for (int index = 0; index < folders.Length; index++)
        {
            folders[index] = Path.Combine(temporaryDirectory, folders[index]);
            Directory.CreateDirectory(folders[index]);
            await File.WriteAllTextAsync(
                Path.Combine(folders[index], BoundaryJournal),
                BasicJournal("2026-07-01T00:05:00Z", suffixes[index] + "\n" + OrderMusic) + "\n"
            );
        }
        JourneyService service = BoundaryService(folders);
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult result = await service.BeginAsync(
            new("F123", "Test", true, "Placement", "", start.Entry!)
        );

        Assert.Empty(result.Errors);
        Assert.Equal(["Sol", "Sirius"], result.Journey!.VisitedSystems.Select(visit => visit.StarSystem.Name));
        Assert.Equal([1, 1], result.Journey.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        JourneyServiceResult resumed = await BoundaryService(folders).InitializeActiveAsync("F123", true);
        Assert.Empty(resumed.Errors);
        Assert.Equal([1, 1], resumed.Journey!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UniqueVisitOrderSurvivesRepeatedIntermediariesAndRejectsConflicts(bool conflicting)
    {
        string[] folders =
        [
            Path.Combine(temporaryDirectory, "a-first"),
            Path.Combine(temporaryDirectory, "b-chain"),
            Path.Combine(temporaryDirectory, "c-repeats"),
        ];
        string[] suffixes =
        [
            conflicting ? BoundaryShot + "\n" + OrderArrival : BoundaryShot,
            string.Join('\n', OrderArrival, RepeatedOrderMusic, BoundaryShot),
            RepeatedOrderMusic + "\n" + RepeatedOrderMusic,
        ];
        for (int index = 0; index < folders.Length; index++)
        {
            Directory.CreateDirectory(folders[index]);
            await File.WriteAllTextAsync(
                Path.Combine(folders[index], BoundaryJournal),
                BasicJournal("2026-07-01T00:05:00Z", suffixes[index] + "\n" + OrderMusic) + "\n"
            );
        }
        JourneyService service = BoundaryService(folders);
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult result = await service.BeginAsync(
            new("F123", "Test", true, "Witnesses", "", start.Entry!)
        );
        if (conflicting)
        {
            Assert.Contains(
                result.Errors,
                error => error.Contains("conflicting record order", StringComparison.Ordinal)
            );
            Assert.Empty(
                (await new JourneyStore(DataDirectory).LoadAsync("F123", result.Journey!.FileName))
                    .Journey!
                    .VisitedSystems
            );
            await File.WriteAllTextAsync(
                Path.Combine(folders[0], BoundaryJournal),
                BasicJournal("2026-07-01T00:05:00Z", BoundaryShot + "\n" + OrderMusic) + "\n"
            );
            result = await service.InitializeActiveAsync("F123", true);
        }
        Assert.Empty(result.Errors);
        Assert.Equal(["Sol", "Sirius"], result.Journey!.VisitedSystems.Select(visit => visit.StarSystem.Name));
        Assert.Equal([0, 1], result.Journey.VisitedSystems.Select(visit => visit.Counts.Screenshots));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveSourceGrowthPreservesVisitAttributionAcrossPollingBoundaries(bool splitPoll)
    {
        await WriteJournalAsync(
            BoundaryJournal,
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z") + "\n"
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        await service.BeginAsync(new("F123", "Test", true, "Growing source", "", start.Entry!));
        const string file = "Journal.2026-07-01T000600.01.log";
        await WriteJournalAsync(
            file,
            new DateTime(2026, 7, 1, 0, 6, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z", OrderArrival) + "\n"
        );
        await service.ApplyLiveAsync(
            (await new JournalDirectoryMonitor(JournalDirectory, "F123").PollAsync()).JournalEvents
        );
        string copy = Path.Combine(temporaryDirectory, "live-copy");
        Directory.CreateDirectory(copy);
        string content =
            new string('\n', 1000) + BasicJournal("2026-07-01T00:05:00Z", BoundaryShot + "\n" + OrderArrival) + "\n";
        await File.WriteAllTextAsync(Path.Combine(copy, file), content + (splitPoll ? "" : BoundaryShot + "\n"));
        var monitor = new JournalDirectoryMonitor(copy, "F123");
        await service.ApplyLiveAsync((await monitor.PollAsync()).JournalEvents);
        if (splitPoll)
        {
            Assert.Equal([1, 0], service.ActiveJourney!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
            await File.AppendAllTextAsync(Path.Combine(copy, file), BoundaryShot + "\n");
            await service.ApplyLiveAsync((await monitor.PollAsync()).JournalEvents);
        }
        Assert.Equal([1, 1], service.ActiveJourney!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        JourneyServiceResult resumed = await BoundaryService([JournalDirectory, copy])
            .InitializeActiveAsync("F123", true);
        Assert.Equal([1, 1], resumed.Journey!.VisitedSystems.Select(visit => visit.Counts.Screenshots));
    }
}
