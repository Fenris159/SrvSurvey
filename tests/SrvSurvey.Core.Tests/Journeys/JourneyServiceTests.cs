using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Journeys;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Tests.Journeys;

public sealed partial class JourneyServiceTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-journey-service-tests-{Guid.NewGuid():N}"
    );

    private string DataDirectory => Path.Combine(temporaryDirectory, "data");

    private string JournalDirectory => Path.Combine(temporaryDirectory, "journals");

    [Fact]
    public async Task LiveSavePreservesNotesAddedThroughTheSharedStore()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
        );
        var store = new JourneyStore(DataDirectory);
        JourneyService service = CreateService(store);
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult begun = await service.BeginAsync(
            new JourneyBeginRequest("F123", "Drew", true, "Journey", string.Empty, start.Entry!)
        );
        string fileName = begun.Journey!.FileName;
        await service.ApplyLiveAsync([Parse("""{"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}""")]);
        Assert.True(await store.IncrementNoteCountAsync("F123", fileName, 42));
        await service.ApplyLiveAsync([Parse("""{"timestamp":"2026-07-01T00:07:00Z","event":"Screenshot"}""")]);

        JourneyLoadResult stored = await store.LoadAsync("F123", fileName);
        Assert.Equal(1, stored.Journey!.CurrentSystem!.Counts.Notes);
        Assert.Equal(2, stored.Journey.CurrentSystem.Counts.Screenshots);
    }

    [Fact]
    public async Task BeginCatchesUpPersistsAndActivatesJourney()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            {"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}
            """
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);

        JourneyServiceResult result = await service.BeginAsync(
            new JourneyBeginRequest("F123", "Drew", true, "  The black  ", "First expedition", start.Entry!)
        );

        Assert.NotNull(result.Journey);
        Assert.Equal("The black", result.Journey.Name);
        Assert.Equal(2, result.ProcessedEventCount);
        Assert.Equal(1, result.Journey.CurrentSystem!.Counts.Screenshots);
        Assert.Equal(result.Journey, service.ActiveJourney);
        Assert.True(File.Exists(result.Journey.FilePath));

        CommanderProfileLoadResult profile = await new CommanderProfileStore(DataDirectory).LoadAsync("F123", true);
        Assert.Equal(result.Journey.FileName, profile.Data?.ActiveJourneyFileName);
    }

    [Fact]
    public async Task InitializeActiveCatchesUpOnlyNewEvents()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z", """{"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}""")
        );
        JourneyService firstService = CreateService();
        JourneyJournalSystemSearchResult start = await firstService.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult begun = await firstService.BeginAsync(
            new JourneyBeginRequest("F123", "Drew", true, "Journey", string.Empty, start.Entry!)
        );
        Assert.Equal(1, begun.Journey!.CurrentSystem!.Counts.Screenshots);

        await WriteJournalAsync(
            "Journal.2026-07-02T000000.01.log",
            new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc),
            """
            {"timestamp":"2026-07-02T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-02T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-02T00:01:00Z","event":"Screenshot"}
            """
        );

        JourneyServiceResult resumed = await CreateService().InitializeActiveAsync("F123", true);

        Assert.NotNull(resumed.Journey);
        Assert.Equal(3, resumed.ProcessedEventCount);
        Assert.Equal(2, resumed.Journey.CurrentSystem!.Counts.Screenshots);
        JourneyLoadResult stored = await new JourneyStore(DataDirectory).LoadAsync("F123", resumed.Journey.FileName);
        Assert.Equal(2, stored.Journey!.CurrentSystem!.Counts.Screenshots);
    }

    [Fact]
    public async Task LiveUpdatePersistsAndConcludeClearsActivePointer()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult begun = await service.BeginAsync(
            new JourneyBeginRequest("F123", "Drew", true, "Journey", string.Empty, start.Entry!)
        );

        JourneyServiceResult live = await service.ApplyLiveAsync([
            Parse("""{"timestamp":"2026-07-01T00:07:00Z","event":"Screenshot"}"""),
        ]);
        JourneyDocument? concluded = await service.ConcludeActiveAsync(
            "Drew",
            DateTimeOffset.Parse("2026-07-01T00:08:00Z", global::System.Globalization.CultureInfo.InvariantCulture)
        );

        Assert.Equal(1, live.ProcessedEventCount);
        Assert.Equal(1, concluded!.CurrentSystem!.Counts.Screenshots);
        Assert.Equal(
            DateTimeOffset.Parse("2026-07-01T00:08:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            concluded.EndTime
        );
        Assert.Null(service.ActiveJourney);
        JourneyLoadResult stored = await new JourneyStore(DataDirectory).LoadAsync("F123", begun.Journey!.FileName);
        Assert.Equal(concluded.EndTime, stored.Journey!.EndTime);
        CommanderProfileLoadResult profile = await new CommanderProfileStore(DataDirectory).LoadAsync("F123", true);
        Assert.Null(profile.Data?.ActiveJourneyFileName);
    }

    [Fact]
    public async Task ActiveJourneyBlocksAnotherBeginAndTracksSystemNotes()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        var request = new JourneyBeginRequest("F123", "Drew", true, "Journey", string.Empty, start.Entry!);
        JourneyServiceResult begun = await service.BeginAsync(request);
        JourneyDocument journey = Assert.IsType<JourneyDocument>(begun.Journey);

        Assert.False(await service.IncrementNoteCountAsync(42, journey with { FrontierId = "F456" }));
        Assert.False(await service.IncrementNoteCountAsync(42, journey with { FileName = "another-journey" }));
        Assert.True(await service.IncrementNoteCountAsync(42));
        Assert.False(await service.IncrementNoteCountAsync(999));
        await service.ApplyLiveAsync([
            Parse(
                """{"timestamp":"2026-07-01T00:06:00Z","event":"FSDJump","StarSystem":"Achenar","SystemAddress":43,"StarPos":[1,2,3]}"""
            ),
        ]);
        Assert.False(await service.IncrementNoteCountAsync(42));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.BeginAsync(request));

        JourneyLoadResult stored = await new JourneyStore(DataDirectory).LoadAsync("F123", journey.FileName);
        Assert.Equal(1, stored.Journey!.VisitedSystems[0].Counts.Notes);
        Assert.Equal(0, stored.Journey.CurrentSystem!.Counts.Notes);
        Assert.Equal(1, service.ActiveJourney!.VisitedSystems[0].Counts.Notes);
        Assert.Equal(0, service.ActiveJourney.CurrentSystem!.Counts.Notes);
    }

    [Fact]
    public async Task ReprocessStopsConcludedJourneyAtItsEndTime()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal(
                "2026-07-01T00:05:00Z",
                """
                {"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}
                {"timestamp":"2026-07-01T00:08:00Z","event":"Screenshot"}
                """
            )
        );
        var store = new JourneyStore(DataDirectory);
        JourneyDocument created = await store.CreateAsync(
            new JourneyCreationRequest(
                "F123",
                "Drew",
                "Historic",
                string.Empty,
                "Journal.2026-07-01T000000.01.log",
                DateTimeOffset.Parse("2026-07-01T00:05:00Z", global::System.Globalization.CultureInfo.InvariantCulture)
            )
        );
        created = created with
        {
            EndTime = DateTimeOffset.Parse(
                "2026-07-01T00:07:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            ),
        };
        await store.SaveAsync(created);

        JourneyServiceResult result = await CreateService().ReprocessAsync(created, true);

        Assert.NotNull(result.Journey);
        Assert.Equal(1, result.Journey.CurrentSystem!.Counts.Screenshots);
        Assert.Equal(
            DateTimeOffset.Parse("2026-07-01T00:06:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            result.Journey.Watermark
        );
    }

    [Fact]
    public async Task ConcludeCannotTargetAnotherCommandersJourneyOrADifferentJourney()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            DateTime.UtcNow,
            BasicJournal("2026-07-01T00:05:00Z")
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyServiceResult begun = await service.BeginAsync(new("F123", "Drew", true, "Original", "", start.Entry!));
        JourneyDocument original = begun.Journey!;
        DateTimeOffset end = original.StartTime.AddHours(1);
        Assert.Null(await service.ConcludeActiveAsync("Other", end, original with { FrontierId = "F456" }));
        Assert.Null(await service.ConcludeActiveAsync("Drew", end, original with { FileName = "different" }));
        Assert.Null(service.ActiveJourney!.EndTime);
        Assert.Equal("F123", service.ActiveJourney.FrontierId);
        JourneyDocument? concluded = await service.ConcludeActiveAsync("Drew", end, original);
        Assert.Equal(end, concluded!.EndTime);
        Assert.Null(service.ActiveJourney);
    }

    [Fact]
    public async Task InitializeReportsMalformedCommanderProfile()
    {
        Directory.CreateDirectory(DataDirectory);
        await File.WriteAllTextAsync(Path.Combine(DataDirectory, "F123-live.json"), "{\"fid\":");

        JourneyServiceResult result = await CreateService().InitializeActiveAsync("F123", true);

        Assert.Null(result.Journey);
        Assert.Single(result.Errors);
        Assert.Contains("Could not read", result.Errors[0]);
    }

    [Fact]
    public async Task MetadataSaveQueuedBehindLiveWritesPreservesTheNewArrival()
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyDocument original = (
            await service.BeginAsync(new("F123", "Drew", true, "Original", "", start.Entry!))
        ).Journey!;
        Task<JourneyServiceResult> live;
        Task<JourneyDocument> edit;
        using (
            FileStream lease = File.Open(
                Path.Combine(DataDirectory, "journey", "F123", ".journey.lease"),
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            live = service.ApplyLiveAsync([
                Parse(
                    """{"timestamp":"2026-07-01T00:06:00Z","event":"FSDJump","StarSystem":"Lave","SystemAddress":43,"StarPos":[1,2,3]}"""
                ),
            ]);
            Assert.False(live.IsCompleted);
            edit = service.SaveMetadataAsync(original, "  Renamed  ", "Field notes");
            Assert.False(edit.IsCompleted);
        }
        await live;
        JourneyDocument saved = await edit;
        Assert.Equal("Renamed", saved.Name);
        Assert.Equal("Field notes", saved.Description);
        Assert.Equal(["Sol", "Lave"], saved.VisitedSystems.Select(visit => visit.StarSystem.Name));
        await service.ApplyLiveAsync([Parse("""{"timestamp":"2026-07-01T00:07:00Z","event":"Screenshot"}""")]);
        JourneyDocument stored = (await new JourneyStore(DataDirectory).LoadAsync("F123", original.FileName)).Journey!;
        Assert.Equal("Renamed", stored.Name);
        Assert.Equal(1, stored.CurrentSystem!.Counts.Screenshots);
        Assert.Equal("Lave", service.ActiveJourney!.CurrentSystem!.StarSystem.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingANoteUpdatesTheExactHistoricalVisitWithoutReplacingNewerState(bool complete)
    {
        await WriteJournalAsync(
            "Journal.2026-07-01T000000.01.log",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            BasicJournal("2026-07-01T00:05:00Z")
        );
        JourneyService service = CreateService();
        JourneyJournalSystemSearchResult start = await service.FindLatestStartAsync("F123", true, 42);
        JourneyDocument original = (
            await service.BeginAsync(new("F123", "Drew", true, "Original", "", start.Entry!))
        ).Journey!;
        await service.ApplyLiveAsync([
            Parse(
                """{"timestamp":"2026-07-01T00:06:00Z","event":"FSDJump","StarSystem":"Lave","SystemAddress":43,"StarPos":[1,2,3]}"""
            ),
            Parse(
                """{"timestamp":"2026-07-01T00:07:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}"""
            ),
        ]);
        if (complete)
        {
            await service.ConcludeActiveAsync("Drew", original.StartTime.AddHours(1));
        }
        JourneyDocument saved = await service.RecordNoteAsync(original, 42, original.VisitedSystems[0].Arrived);
        Assert.Equal([1, 0, 0], saved.VisitedSystems.Select(visit => visit.Counts.Notes));
        Assert.Equal(complete, saved.EndTime is not null);
        saved = await service.RecordNoteAsync(saved, 42, new DateTimeOffset(2026, 7, 1, 0, 7, 0, TimeSpan.Zero));
        Assert.Equal([1, 0, 1], saved.VisitedSystems.Select(visit => visit.Counts.Notes));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordNoteAsync(saved, 999, saved.StartTime));
        JourneyDocument stored = (await new JourneyStore(DataDirectory).LoadAsync("F123", original.FileName)).Journey!;
        Assert.Equal([1, 0, 1], stored.VisitedSystems.Select(visit => visit.Counts.Notes));
    }

    private JourneyService CreateService(JourneyStore? store = null)
    {
        return new JourneyService(
            store ?? new JourneyStore(DataDirectory),
            new JourneyJournalHistoryReader(JournalDirectory),
            new CommanderProfileStore(DataDirectory),
            new ExobiologyReferenceCatalog([])
        );
    }

    private async Task WriteJournalAsync(string fileName, DateTime lastWriteTime, string content)
    {
        Directory.CreateDirectory(JournalDirectory);
        string path = Path.Combine(JournalDirectory, fileName);
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, lastWriteTime);
    }

    private static string BasicJournal(string jumpTimestamp, string trailingEvents = "")
    {
        return $$"""
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"{{jumpTimestamp}}","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            {{trailingEvents}}
            """;
    }

    private static JournalEventEnvelope Parse(string json)
    {
        Assert.True(
            JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? journalEvent, out string? error),
            error
        );
        return journalEvent!;
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }
}
