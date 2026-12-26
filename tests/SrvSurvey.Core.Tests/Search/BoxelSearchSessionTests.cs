using System.Collections.Concurrent;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Tests.Search;

public sealed class BoxelSearchSessionTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-BoxelSessionTests-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public async Task CompletionRuleChangesPreserveLinkedProgressAndDoNotRepeatRemoteRequests()
    {
        var profiles = new RecordingProfileStore();
        var resolver = new StaticResolver([Observation("Col 359 Sector NR-T c4-0", 83517084434)]);
        await using BoxelSearchSession session = CreateSession(profiles, systemResolver: resolver);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        var rules = new SetBoxelCompletionRules(
            Activation("Col 359 Sector NR-T c4-0").StartedOn,
            false,
            true,
            BoxelCompletionMode.FssAllBodies
        );
        Assert.Equal(BoxelSearchOutcomeKind.Rejected, (await session.ExecuteAsync(rules)).Kind);
        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Col 359 Sector NR-T c4-0")));
        await session.ExecuteAsync(new SetExpectedSystemCount(31));
        BoxelSearchOutcome saved = await session.ExecuteAsync(new SaveBoxelSearchToLibrary("Col 359 progress", null));
        string fileName = Assert.IsType<SavedBoxelSearchDocument>(saved.SavedSearch).FileName;

        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(rules)).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.NoChange, (await session.ExecuteAsync(rules)).Kind);

        Assert.True(Assert.Single(session.Current.Search.Systems).IsComplete);
        Assert.Equal(31, session.Current.Search.CurrentCount);
        Assert.Equal(fileName, session.Current.Search.Persistence.SavedSearchFileName);
        SavedBoxelSearchDocument linked = await new SavedBoxelSearchStore(temporaryDirectory).LoadAsync(
            "F123",
            fileName
        );
        Assert.True(linked.Search.SkipKnownToSpansh);
        Assert.Equal(31, linked.Search.CurrentCount);
        Assert.Equal(1, resolver.RequestCount);
    }

    [Fact]
    public async Task SessionOwnsActivationPersistenceAndStableSnapshotSections()
    {
        var profileStore = new RecordingProfileStore();
        await using BoxelSearchSession session = CreateSession(profileStore);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        BoxelSearchContextSnapshot context = session.Current.Context;
        BoxelSearchHealthSnapshot health = session.Current.Health;

        BoxelSearchOutcome outcome = await session.ExecuteAsync(
            new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2"))
        );

        Assert.Equal(BoxelSearchOutcomeKind.Success, outcome.Kind);
        Assert.True(session.Current.Search.IsActive);
        Assert.Equal("Praea Euq IL-P c5-0", session.Current.Search.NextSystem);
        Assert.Equal("Praea Euq IL-P c5-0", session.Current.Search.NextSystemAscending);
        Assert.Equal("Praea Euq IL-P c5-2", session.Current.Search.NextSystemDescending);
        Assert.Same(context, session.Current.Context);
        Assert.Same(health, session.Current.Health);
        Assert.NotEmpty(profileStore.Snapshots);
        Assert.True(profileStore.Snapshots[^1].Active);
    }

    [Fact]
    public async Task ReplayedContextUpdateDoesNotPublishAnotherSnapshot()
    {
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore());
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        int changes = 0;
        session.Changed += (_, _) => changes++;
        var update = new BoxelSearchUpdate
        {
            HasCurrentSystem = true,
            CurrentSystemName = "Praea Euq IL-P c5-0",
            CurrentSystemAddress = 123,
            CurrentPosition = new GalacticCoordinate(1, 2, 3),
        };

        BoxelSearchOutcome first = await session.ApplyAsync(update);
        BoxelSearchOutcome second = await session.ApplyAsync(update);

        Assert.Equal(BoxelSearchOutcomeKind.Success, first.Kind);
        Assert.Equal(BoxelSearchOutcomeKind.NoChange, second.Kind);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task SwitchingProfilesClearsPreviousProfileContext()
    {
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore());
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        await session.ApplyAsync(
            new BoxelSearchUpdate
            {
                HasCurrentSystem = true,
                CurrentSystemName = "Praea Euq IL-P c5-0",
                CurrentPosition = new GalacticCoordinate(1, 2, 3),
                CurrentSystemAddress = 123,
                HasRoute = true,
                Route = new NavRouteSnapshot(DateTimeOffset.UtcNow, "NavRoute", []),
                HasStatus = true,
                Status = new EliteStatus(),
                MusicTrack = "GalaxyMap",
                IsGalaxyMapOpen = true,
            }
        );

        await session.SwitchProfileAsync(new BoxelSearchProfile("F456", "Aisling", true, BoxelSearchSnapshot.Empty));

        BoxelSearchContextSnapshot context = session.Current.Context;
        Assert.Equal("F456", context.Profile?.FrontierId);
        Assert.Null(context.CurrentSystemName);
        Assert.Null(context.CurrentPosition);
        Assert.Null(context.CurrentSystemAddress);
        Assert.Null(context.Route);
        Assert.Null(context.Status);
        Assert.Null(context.MusicTrack);
        Assert.False(context.IsGalaxyMapOpen);
    }

    [Fact]
    public async Task LinkedSearchAutomaticallyReceivesStoppedProgress()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var profiles = new CommanderProfileStore(temporaryDirectory);
        var library = new SavedBoxelSearchStore(temporaryDirectory);
        await using BoxelSearchSession session = CreateSession(profiles, library);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2")));

        BoxelSearchOutcome saved = await session.ExecuteAsync(new SaveBoxelSearchToLibrary("Survey bookmark", "notes"));
        await session.ExecuteAsync(new MarkNextBoxelSystemEmpty());
        string fileName = Assert.IsType<SavedBoxelSearchDocument>(saved.SavedSearch).FileName;
        SavedBoxelSearchDocument runningDocument = await library.LoadAsync("F123", fileName);
        Assert.Equal(["Praea Euq IL-P c5-0"], runningDocument.Search.EmptySystems);
        await session.ExecuteAsync(StopBoxelSearch.Instance);

        SavedBoxelSearchDocument document = await library.LoadAsync("F123", fileName);
        CommanderProfileLoadResult profile = await profiles.LoadAsync("F123", true);
        Assert.False(document.Search.Active);
        Assert.Equal(fileName, document.Search.SavedSearchFileName);
        Assert.Equal(fileName, profile.Data!.BoxelSearch.SavedSearchFileName);
    }

    /// <summary>Persistence stays unavailable until failure assertions finish, then the scheduled retry restores health.</summary>
    [Fact]
    public async Task FailedProfilePersistenceRetriesAndRestoresHealth()
    {
        var profiles = new FlakyProfileStore();
        await using BoxelSearchSession session = CreateSession(
            profiles,
            options: new BoxelSearchSessionOptions
            {
                InitialRetryDelay = TimeSpan.FromMilliseconds(25),
                MaximumRetryDelay = TimeSpan.FromMilliseconds(25),
            }
        );
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));

        BoxelSearchOutcome outcome = await session.ExecuteAsync(
            new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2"))
        );

        Assert.Contains(
            outcome.Warnings ?? [],
            warning => warning.Subsystem == BoxelSearchHealthSubsystem.ProfilePersistence
        );
        Assert.Equal(BoxelSearchOutcomeKind.AppliedNotPersisted, outcome.Kind);
        Assert.Contains(BoxelSearchHealthSubsystem.ProfilePersistence, session.Current.Health.Issues.Keys);
        profiles.AllowSaves();
        await WaitUntilAsync(() => profiles.Snapshots.Length == 1 && session.Current.Health.IsHealthy);
        Assert.True(profiles.Snapshots[0].Active);
    }

    [Fact]
    public async Task MissingLinkedEntryIsUnlinkedWithoutLosingProfileProgress()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var profiles = new CommanderProfileStore(temporaryDirectory);
        var snapshot = new BoxelSearchState();
        Assert.True(snapshot.TryActivate(Activation("Praea Euq IL-P c5-2"), out _));
        snapshot.SetSavedSearchFileName("missing.json");
        await using BoxelSearchSession session = CreateSession(profiles, new SavedBoxelSearchStore(temporaryDirectory));

        BoxelSearchOutcome outcome = await session.SwitchProfileAsync(Profile(snapshot.CreateSnapshot()));

        Assert.Null(session.Current.Search.SavedSearchFileName);
        Assert.True(session.Current.Search.IsActive);
        CommanderProfileLoadResult persisted = await profiles.LoadAsync("F123", true);
        Assert.Null(persisted.Data!.BoxelSearch.SavedSearchFileName);
        Assert.NotEqual(BoxelSearchOutcomeKind.Rejected, outcome.Kind);
    }

    [Fact]
    public async Task RepeatedRefreshAwaitsTheCancelledRequestBeforeRestarting()
    {
        var resolver = new BlockingRefreshResolver();
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore(), systemResolver: resolver);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2")));
        resolver.Arm();

        Task<BoxelSearchOutcome> cancelledRefresh = session.ExecuteAsync(new RefreshCurrentBoxel());
        await resolver.Blocked.WaitAsync(TimeSpan.FromSeconds(2));
        Task<BoxelSearchOutcome>[] replacementRefreshes = new[]
        {
            session.ExecuteAsync(new RefreshCurrentBoxel()),
            session.ExecuteAsync(new RefreshCurrentBoxel()),
        };
        BoxelSearchOutcome[] outcomes = await Task.WhenAll(replacementRefreshes.Prepend(cancelledRefresh))
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(2, outcomes.Count(outcome => outcome.Kind == BoxelSearchOutcomeKind.Cancelled));
        Assert.Single(outcomes, outcome => outcome.Kind == BoxelSearchOutcomeKind.Success);
        Assert.Equal(2, resolver.CancellationsObserved);
    }

    [Fact]
    public async Task ClipboardNotReadyDoesNotConsumeAutomaticCopyOpportunity()
    {
        var clipboard = new RecordingClipboard();
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore(), clipboard: clipboard);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2", autoCopy: true)));
        await session.ApplyAsync(
            new BoxelSearchUpdate { HasCurrentSystem = true, CurrentSystemName = "Praea Euq IL-P c5-0" }
        );

        await session.ApplyAsync(new BoxelSearchUpdate { HasStatus = true, IsGalaxyMapOpen = true });
        clipboard.IsReady = true;
        await session.ApplyAsync(new BoxelSearchUpdate { HasStatus = true, IsGalaxyMapOpen = true });

        Assert.Equal(["Praea Euq IL-P c5-0"], clipboard.Writes);
    }

    [Theory]
    [InlineData("Col 173 Sector JX-K b24-0", 684107179361, true)]
    [InlineData("A named system", 684107179361, true)]
    [InlineData("A named system", 10477373803, false)]
    [InlineData("A named system", null, false)]
    public async Task AutomaticCopyRecognizesNamedSystemsInsideTheSearchByAddress(
        string systemName,
        long? systemAddress,
        bool copies
    )
    {
        Assert.True(BoxelAddress.TryFromSystemAddress(684107179361, null, out BoxelAddress? inside));
        var clipboard = new RecordingClipboard { IsReady = true };
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore(), clipboard: clipboard);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        await session.ExecuteAsync(
            new ActivateBoxelSearch(Activation(inside!.GeneratedName, autoCopy: true, lowMassCode: 'b'))
        );
        await session.ApplyAsync(
            new BoxelSearchUpdate
            {
                HasCurrentSystem = true,
                CurrentSystemName = systemName,
                CurrentSystemAddress = systemAddress,
            }
        );

        await session.ApplyAsync(new BoxelSearchUpdate { HasStatus = true, IsGalaxyMapOpen = true });

        Assert.Equal(copies ? [inside.GeneratedName] : [], clipboard.Writes);
    }

    [Fact]
    public async Task CommandsWithoutAProfileReturnStableRejectedOutcomes()
    {
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore());

        Assert.Empty((await session.GetLibraryAsync()).Entries);
        Assert.Equal(BoxelSearchOutcomeKind.NoChange, (await session.ExecuteAsync(StopBoxelSearch.Instance)).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Rejected, (await session.ExecuteAsync(new SetExpectedSystemCount(3))).Kind);
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new MarkNextBoxelSystemEmpty())).Kind
        );
        Assert.Equal(
            BoxelSearchMessageCode.SearchNotConfigured,
            (await session.ExecuteAsync(new SaveBoxelSearchToLibrary("Later", null))).Code
        );
        Assert.Equal(
            BoxelSearchMessageCode.ProfileUnavailable,
            (await session.ExecuteAsync(new ResumeSavedBoxelSearch("missing.json"))).Code
        );
        Assert.Equal(
            BoxelSearchMessageCode.ProfileUnavailable,
            (await session.ExecuteAsync(new DeleteSavedBoxelSearch("missing.json"))).Code
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new RenameSavedBoxelSearch("missing.json", "Renamed"))).Kind
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new UpdateSavedBoxelSearchNotes("missing.json", "notes"))).Kind
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new SetSavedBoxelSearchFavorite("missing.json", true))).Kind
        );

        BoxelSearchOutcome cleared = await session.ClearProfileAsync(BoxelSearchMessageCode.ProfileUnavailable);

        Assert.Equal(BoxelSearchOutcomeKind.Success, cleared.Kind);
        Assert.Null(session.Current.Context.Profile);
    }

    [Fact]
    public async Task ActiveSessionCommandsCoverSearchAndLibraryLifecycle()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var profiles = new CommanderProfileStore(temporaryDirectory);
        var library = new SavedBoxelSearchStore(temporaryDirectory);
        var clipboard = new RecordingClipboard { IsReady = true };
        await using BoxelSearchSession session = CreateSession(
            profiles,
            library,
            clipboard,
            new StaticResolver([
                Observation("Praea Euq IL-P c5-0", 100),
                Observation("Praea Euq IL-P c5-1", 101),
                Observation("Praea Euq IL-P c5-2", 102),
            ])
        );
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2")));

        Assert.Equal(BoxelSearchOutcomeKind.NoChange, (await session.ExecuteAsync(new SetBoxelAutoCopy(false))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new SetBoxelAutoCopy(true))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new SetBoxelAutoCopy(false))).Kind);
        Assert.Equal(
            BoxelSearchOutcomeKind.NoChange,
            (await session.ExecuteAsync(new SetBoxelSortDirection(false))).Kind
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Success,
            (await session.ExecuteAsync(new SetBoxelSortDirection(true))).Kind
        );
        Assert.Equal(BoxelSearchOutcomeKind.Rejected, (await session.ExecuteAsync(new SetExpectedSystemCount(0))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.NoChange, (await session.ExecuteAsync(new SetExpectedSystemCount(3))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new SetExpectedSystemCount(4))).Kind);

        const string first = "Praea Euq IL-P c5-0";
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new CompleteBoxelSystem(first))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new ReopenBoxelSystem(first))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new DeferBoxelSystem(first))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new ReopenBoxelSystem(first))).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new MarkNextBoxelSystemEmpty())).Kind);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new ReopenBoxelSystem(first))).Kind);
        Assert.Equal(
            BoxelSearchOutcomeKind.Success,
            (await session.ExecuteAsync(new StartBoxelSurveyAt("Praea Euq IL-P c5-1"))).Kind
        );
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new CopyNextBoxelSystem())).Kind);
        Assert.NotEmpty(clipboard.Writes);

        Assert.Equal(
            BoxelSearchMessageCode.LibraryDetailsRequired,
            (await session.ExecuteAsync(new SaveBoxelSearchToLibrary(null, null))).Code
        );
        BoxelSearchOutcome saved = await session.ExecuteAsync(new SaveBoxelSearchToLibrary("Survey bookmark", "notes"));
        SavedBoxelSearchDocument document = Assert.IsType<SavedBoxelSearchDocument>(saved.SavedSearch);
        Assert.Equal(
            BoxelSearchMessageCode.SearchAlreadySavedToLibrary,
            (await session.ExecuteAsync(new SaveBoxelSearchToLibrary("Duplicate", null))).Code
        );
        Assert.Equal(
            "Renamed",
            (await session.ExecuteAsync(new RenameSavedBoxelSearch(document.FileName, "Renamed"))).SavedSearch?.Name
        );
        Assert.Equal(
            "updated",
            (await session.ExecuteAsync(new UpdateSavedBoxelSearchNotes(document.FileName, "updated")))
                .SavedSearch
                ?.Notes
        );
        Assert.True(
            (await session.ExecuteAsync(new SetSavedBoxelSearchFavorite(document.FileName, true)))
                .SavedSearch
                ?.IsFavorite
        );
        Assert.Single((await session.GetLibraryAsync()).Entries);

        await session.ExecuteAsync(StopBoxelSearch.Instance);
        Assert.Equal(
            BoxelSearchMessageCode.SavedSearchResumed,
            (await session.ExecuteAsync(new ResumeSavedBoxelSearch(document.FileName))).Code
        );
        Assert.Equal(
            BoxelSearchMessageCode.SavedSearchDeleted,
            (await session.ExecuteAsync(new DeleteSavedBoxelSearch(document.FileName))).Code
        );
        Assert.Empty((await session.GetLibraryAsync()).Entries);
    }

    [Fact]
    public async Task InvalidAndUnavailableCommandsReturnSpecificOutcomes()
    {
        var diagnostics = new RecordingDiagnosticSink();
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore(), diagnostics: diagnostics);
        session.Changed += (_, _) => throw new InvalidOperationException("subscriber");

        Assert.Equal(
            BoxelSearchMessageCode.ProfileUnavailable,
            (await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2")))).Code
        );
        Assert.Equal(
            BoxelSearchMessageCode.RefreshFailed,
            (await session.ExecuteAsync(new RefreshCurrentBoxel())).Code
        );
        Assert.Equal(BoxelSearchMessageCode.AuditFailed, (await session.ExecuteAsync(new AuditAllBoxels())).Code);
        Assert.Equal(
            BoxelSearchMessageCode.NextSystemCopied,
            (await session.ExecuteAsync(new CopyNextBoxelSystem())).Code
        );
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ExecuteAsync(new UnsupportedAction()));

        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        var invalidActivation = new BoxelSearchActivationRequest
        {
            TopBoxel = BoxelAddress.Parse("Praea Euq IL-P c5-2"),
            LowMassCode = 'z',
            StartedOn = DateTimeOffset.Parse(
                "2026-08-20T00:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            ),
        };
        Assert.Equal(
            BoxelSearchMessageCode.SearchInvalid,
            (await session.ExecuteAsync(new ActivateBoxelSearch(invalidActivation))).Code
        );
        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2")));
        BoxelAddress current = Assert.IsType<BoxelAddress>(session.Current.Search.CurrentBoxel);
        Assert.Equal(BoxelSearchOutcomeKind.Success, (await session.ExecuteAsync(new NavigateToBoxel(current))).Kind);
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new NavigateToBoxel(BoxelAddress.Parse("Bleia Dryiae AA-A h0")))).Kind
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new CompleteBoxelSystem("invalid"))).Kind
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new ReopenBoxelSystem("invalid"))).Kind
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new DeferBoxelSystem("invalid"))).Kind
        );
        Assert.Equal(
            BoxelSearchOutcomeKind.Rejected,
            (await session.ExecuteAsync(new StartBoxelSurveyAt("invalid"))).Kind
        );

        Assert.Contains(diagnostics.Items, diagnostic => diagnostic.Context == "Changed subscriber");
    }

    [Fact]
    public async Task ExternalFailuresBecomeWarningsAndDiagnostics()
    {
        var diagnostics = new RecordingDiagnosticSink();
        await using BoxelSearchSession session = CreateSession(
            new RecordingProfileStore(),
            clipboard: new ThrowingClipboard(),
            systemResolver: new ThrowingResolver(),
            localSystemReader: new FaultingLocalSystemReader(),
            emptyBoxelStore: new ThrowingEmptyStore(),
            diagnostics: diagnostics
        );
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));

        BoxelSearchOutcome activation = await session.ExecuteAsync(
            new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2"))
        );
        BoxelSearchOutcome copy = await session.ExecuteAsync(new CopyNextBoxelSystem());
        BoxelSearchOutcome audit = await session.ExecuteAsync(new AuditAllBoxels());

        Assert.Equal(BoxelSearchOutcomeKind.AppliedWithWarnings, activation.Kind);
        Assert.Contains(activation.Warnings ?? [], warning => warning.Subsystem == BoxelSearchHealthSubsystem.Resolver);
        Assert.Contains(
            activation.Warnings ?? [],
            warning => warning.Subsystem == BoxelSearchHealthSubsystem.LocalData
        );
        Assert.False(session.Current.Health.IsHealthy);
        Assert.Contains(BoxelSearchHealthSubsystem.Resolver, session.Current.Health.Issues.Keys);
        Assert.Contains(BoxelSearchHealthSubsystem.LocalData, session.Current.Health.Issues.Keys);
        Assert.Equal(BoxelSearchMessageCode.ClipboardFailed, copy.Code);
        Assert.Equal(BoxelSearchMessageCode.AuditFailed, audit.Code);
        Assert.Contains(diagnostics.Items, diagnostic => diagnostic.Subsystem == BoxelSearchHealthSubsystem.Resolver);
        Assert.Contains(diagnostics.Items, diagnostic => diagnostic.Subsystem == BoxelSearchHealthSubsystem.Clipboard);
        Assert.Contains(diagnostics.Items, diagnostic => diagnostic.Code == BoxelSearchMessageCode.AuditFailed);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{\"Complete\":true}")]
    public async Task InvalidPredictionIsReportedWithoutLosingObservations(string prediction)
    {
        var diagnostics = new RecordingDiagnosticSink();
        using var predictor = new PegeBoxelPredictor(new StubPegeRuntime(prediction));
        await using BoxelSearchSession session = CreateSession(
            new RecordingProfileStore(),
            systemResolver: new StaticResolver([Observation("Praea Euq IL-P c5-1", 1)]),
            diagnostics: diagnostics,
            predictor: predictor
        );
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));

        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2")));

        Assert.Equal(BoxelSearchActivityKind.Idle, session.Current.Activity.Kind);
        Assert.Null(session.Current.Search.PredictionComplete);
        Assert.Equal("Praea Euq IL-P c5-1", Assert.Single(session.Current.Search.Systems).Boxel.Name);
        Assert.IsType<InvalidDataException>(Assert.Single(diagnostics.Items).Exception);
    }

    [Fact]
    public async Task AuditKeepsManuallyCompletedPredictionsAndTheirTargets()
    {
        var profiles = new RecordingProfileStore();
        using var predictor = new PegeBoxelPredictor(
            new StubPegeRuntime("""{"Complete":true,"Systems":{"2522295":"Herschel 36"}}""")
        );
        await using BoxelSearchSession session = CreateSession(profiles, predictor: predictor);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        BoxelSearchActivationRequest sector = Activation("Bleia Dryiae AA-A h0");
        await session.ExecuteAsync(
            new ActivateBoxelSearch(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = sector.TopBoxel,
                    StartedOn = sector.StartedOn,
                    LowMassCode = 'g',
                }
            )
        );
        await session.ExecuteAsync(new CompleteBoxelSystem("Herschel 36"));
        await session.ExecuteAsync(new NavigateToBoxel(sector.TopBoxel!.Children[0]));

        await session.ExecuteAsync(new AuditAllBoxels());

        Assert.Contains(sector.TopBoxel.Prefix, profiles.Snapshots[^1].CompletedPrefixes);
        Assert.Contains(profiles.Snapshots[^1].Targets, targets => targets.Names.Values.Contains("Herschel 36"));
    }

    [Fact]
    public async Task AuditChecksTargetsRangesAndMarkersSavedWithTheSearch()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        BoxelAddress[] children = top.Children.Take(4).ToArray();
        (BoxelAddress manual, BoxelAddress ranged, BoxelAddress marked, BoxelAddress failed) = (
            children[0],
            children[1],
            children[2],
            children[3]
        );
        var profiles = new RecordingProfileStore();
        using var predictor = new PegeBoxelPredictor(
            new StubPegeRuntime(name =>
            {
                var boxel = BoxelAddress.Parse(name);
                return boxel.Prefix == failed.Prefix
                    ? "not json"
                    : $$$"""{"Complete":true,"Systems":{"{{{boxel.WithSystemNumber(0).SystemAddress}}}":null}}""";
            })
        );
        await using BoxelSearchSession session = CreateSession(profiles, predictor: predictor);
        await session.SwitchProfileAsync(
            Profile(
                new BoxelSearchSnapshot
                {
                    Active = true,
                    TopBoxel = top,
                    Current = top,
                    LowMassCode = 'g',
                    StartedOn = DateTimeOffset.UnixEpoch,
                    CompletedPrefixes = [manual.Prefix, ranged.Prefix],
                    CompletedSystems = [manual.Prefix + "0", failed.Prefix + "0"],
                    EmptySystems = [marked.Prefix + "0"],
                    Targets =
                    [
                        new BoxelTargetSnapshot
                        {
                            Prefix = manual.Prefix,
                            Complete = true,
                            Observed = [34],
                        },
                        new BoxelTargetSnapshot
                        {
                            Prefix = failed.Prefix,
                            Complete = true,
                            Predicted = [0, 1],
                        },
                    ],
                    ProgressByPrefix = new Dictionary<string, int>
                    {
                        [manual.Prefix] = 1,
                        [ranged.Prefix] = 1,
                        [marked.Prefix] = 1,
                        [failed.Prefix] = 2,
                    },
                }
            )
        );

        await session.ExecuteAsync(new AuditAllBoxels());

        BoxelSearchSnapshot saved = profiles.Snapshots[^1];
        Assert.DoesNotContain(manual.Prefix, saved.CompletedPrefixes);
        Assert.Equal(2, saved.ProgressByPrefix[manual.Prefix]);
        Assert.Contains(ranged.Prefix, saved.CompletedPrefixes);
        Assert.Contains(marked.Prefix, saved.CompletedPrefixes);
        Assert.DoesNotContain(failed.Prefix, saved.CompletedPrefixes);
        Assert.Equal(2, saved.ProgressByPrefix[failed.Prefix]);
        Assert.Contains(ranged.Prefix + "0", saved.CompletedSystems);
        Assert.All(top.Children, child => Assert.Contains(saved.Targets, targets => targets.Prefix == child.Prefix));
    }

    [Fact]
    public async Task AuditKeepsWorkDoneInABoxelWhileItRan()
    {
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        BoxelAddress edited = top.Children[0];
        var resolver = new HoldingResolver(top.Children[^1].Prefix);
        var profiles = new RecordingProfileStore();
        await using BoxelSearchSession session = CreateSession(profiles, systemResolver: resolver);
        await session.SwitchProfileAsync(
            Profile(
                new BoxelSearchSnapshot
                {
                    Active = true,
                    TopBoxel = top,
                    Current = top,
                    LowMassCode = 'c',
                }
            )
        );

        Task<BoxelSearchOutcome> audit = session.ExecuteAsync(new AuditAllBoxels());
        await resolver.Held.WaitAsync(TimeSpan.FromSeconds(30));
        await session.ExecuteAsync(new NavigateToBoxel(edited));
        await session.ExecuteAsync(new SetExpectedSystemCount(35));
        await session.ExecuteAsync(new NavigateToBoxel(top));
        resolver.Release();

        Assert.Equal(BoxelSearchMessageCode.AuditCompleted, (await audit).Code);
        Assert.Equal(35, profiles.Snapshots[^1].ProgressByPrefix[edited.Prefix]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AuditDoesNotApplyToASearchWithOtherRules(bool startsAnotherSearch)
    {
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        BoxelAddress child = top.Children[0];
        var resolver = new HoldingResolver(top.Children[^1].Prefix, [Observation(child.GeneratedName, 1)]);
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore(), systemResolver: resolver);
        var rules = new SetBoxelCompletionRules(
            new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero),
            SkipAlreadyVisited: false,
            SkipKnownToSpansh: false,
            BoxelCompletionMode.EnterSystem
        );
        await session.SwitchProfileAsync(
            Profile(
                new BoxelSearchSnapshot
                {
                    Active = true,
                    TopBoxel = top,
                    Current = top,
                    LowMassCode = 'c',
                    StartedOn = rules.StartedOn,
                    SkipKnownToSpansh = true,
                }
            )
        );

        Task<BoxelSearchOutcome> audit = session.ExecuteAsync(new AuditAllBoxels());
        await resolver.Held.WaitAsync(TimeSpan.FromSeconds(30));
        await session.ExecuteAsync(
            startsAnotherSearch ? new ActivateBoxelSearch(Activation(top.GeneratedName)) : rules
        );
        resolver.Release();

        Assert.Equal(BoxelSearchMessageCode.Superseded, (await audit).Code);
        Assert.Equal(BoxelSearchActivityKind.Idle, session.Current.Activity.Kind);
        Assert.Equal(new BoxelProgress(0, 0, false, false), session.Current.Search.GetProgress(child));
    }

    [Fact]
    public async Task RepeatedAuditsWithoutPredictionsKeepAnOlderCompletion()
    {
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        BoxelAddress child = top.Children[0];
        var profiles = new RecordingProfileStore();
        await using BoxelSearchSession session = CreateSession(profiles);
        await session.SwitchProfileAsync(
            Profile(
                new BoxelSearchSnapshot
                {
                    Active = true,
                    TopBoxel = top,
                    Current = top,
                    LowMassCode = 'c',
                    CompletedPrefixes = [child.Prefix],
                    EmptySystems = [child.Prefix + "2"],
                    ProgressByPrefix = new Dictionary<string, int> { [child.Prefix] = 3 },
                }
            )
        );

        await session.ExecuteAsync(new AuditAllBoxels());
        await session.ExecuteAsync(new AuditAllBoxels());

        Assert.Contains(child.Prefix, profiles.Snapshots[^1].CompletedPrefixes);
        Assert.Equal(3, profiles.Snapshots[^1].ProgressByPrefix[child.Prefix]);
    }

    [Fact]
    public async Task EnteredSuffixCannotHideAReportedSystem()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        await using BoxelSearchSession session = CreateSession(new RecordingProfileStore());
        await session.SwitchProfileAsync(
            Profile(
                new BoxelSearchSnapshot
                {
                    Active = true,
                    TopBoxel = top,
                    Current = top,
                    LowMassCode = 'c',
                    Targets = [new BoxelTargetSnapshot { Prefix = top.Prefix, Observed = [2, 7] }],
                    ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 8 },
                }
            )
        );

        BoxelSearchOutcome outcome = await session.ExecuteAsync(new SetExpectedSystemCount(5));

        Assert.Equal(BoxelSearchOutcomeKind.Rejected, outcome.Kind);
        Assert.Equal(7, outcome.Count);
        Assert.Equal(7, session.Current.Search.CurrentMaximumSystemNumber);
        Assert.Equal(8, session.Current.Search.CurrentCount);
    }

    [Fact]
    public async Task DamagedEmptyMarkersKeepTheOnesSavedWithTheSearch()
    {
        var top = BoxelAddress.Parse("Dryio Flyuae AA-A h0");
        BoxelAddress child = top.Children[0];
        var emptyStore = new EmptyBoxelStore(temporaryDirectory);
        await emptyStore.SetEmptyAsync(child, true);
        await File.WriteAllTextAsync(emptyStore.GetFilePath(top.Children[1]), "{");
        var library = new SavedBoxelSearchStore(temporaryDirectory);
        var search = new BoxelSearchSnapshot
        {
            Active = true,
            TopBoxel = top,
            Current = top,
            LowMassCode = 'g',
            ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 1, [child.Prefix] = -1 },
        };
        SavedBoxelSearchDocument saved = await library.CreateAsync("F123", "Sector", null, search);
        var profiles = new RecordingProfileStore();
        await using BoxelSearchSession session = CreateSession(profiles, library);

        await session.SwitchProfileAsync(Profile(search));
        BoxelSearchOutcome refreshed = await session.ExecuteAsync(new RefreshCurrentBoxel());
        IReadOnlySet<string> refreshedMarkers = session.Current.Search.EmptyBoxelPrefixes;
        BoxelSearchOutcome resumed = await session.ExecuteAsync(new ResumeSavedBoxelSearch(saved.FileName));

        Assert.Equal(BoxelSearchOutcomeKind.AppliedWithWarnings, refreshed.Kind);
        Assert.Contains(child.Prefix, refreshedMarkers);
        Assert.Equal(BoxelSearchMessageCode.SavedSearchResumed, resumed.Code);
        Assert.Equal(BoxelSearchOutcomeKind.AppliedWithWarnings, resumed.Kind);
        Assert.Contains(child.Prefix, session.Current.Search.EmptyBoxelPrefixes);
        Assert.Equal(-1, profiles.Snapshots[^1].ProgressByPrefix[child.Prefix]);
    }

    [Fact]
    public async Task CancellingAResumeThatAlreadyAppliedStillRefreshesIt()
    {
        var library = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        SavedBoxelSearchDocument saved = await library.CreateAsync(
            "F123",
            "Saved",
            null,
            new BoxelSearchSnapshot { TopBoxel = top, Current = top }
        );
        using var cancellation = new CancellationTokenSource();
        using var predictor = new PegeBoxelPredictor(new StubPegeRuntime("""{"Complete":true,"Systems":{}}"""));
        await using BoxelSearchSession session = CreateSession(
            new RecordingProfileStore(),
            library,
            emptyBoxelStore: new CancellingEmptyStore(cancellation),
            predictor: predictor
        );
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));

        BoxelSearchOutcome outcome = await session.ExecuteAsync(
            new ResumeSavedBoxelSearch(saved.FileName),
            cancellation.Token
        );

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(BoxelSearchMessageCode.SavedSearchResumed, outcome.Code);
        Assert.True(session.Current.Search.PredictionComplete);
    }

    [Fact]
    public async Task CancelledResumeLeavesTheCurrentRefreshRunning()
    {
        var resolver = new BlockingRefreshResolver();
        using var predictor = new PegeBoxelPredictor(new StubPegeRuntime("""{"Complete":true,"Systems":{}}"""));
        await using BoxelSearchSession session = CreateSession(
            new RecordingProfileStore(),
            systemResolver: resolver,
            predictor: predictor
        );
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
        await session.ExecuteAsync(new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2")));
        resolver.Arm();
        Task<BoxelSearchOutcome> refresh = session.ExecuteAsync(new RefreshCurrentBoxel());
        await resolver.Blocked;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.ExecuteAsync(new ResumeSavedBoxelSearch("saved.json"), new CancellationToken(true))
        );

        Assert.Equal(0, resolver.CancellationsObserved);
        Assert.False(refresh.IsCompleted);
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));
    }

    [Fact]
    public async Task ResolverTimeoutCompletesRefreshWithAWarning()
    {
        var diagnostics = new RecordingDiagnosticSink();
        await using BoxelSearchSession session = CreateSession(
            new RecordingProfileStore(),
            systemResolver: new TimeoutResolver(),
            diagnostics: diagnostics
        );
        await session.SwitchProfileAsync(Profile(BoxelSearchSnapshot.Empty));

        BoxelSearchOutcome activation = await session.ExecuteAsync(
            new ActivateBoxelSearch(Activation("Praea Euq IL-P c5-2"))
        );

        Assert.Equal(BoxelSearchOutcomeKind.AppliedWithWarnings, activation.Kind);
        Assert.Equal(BoxelSearchMessageCode.SearchActivated, activation.Code);
        Assert.Equal(BoxelSearchActivityKind.Idle, session.Current.Activity.Kind);
        Assert.Contains(BoxelSearchHealthSubsystem.Resolver, session.Current.Health.Issues.Keys);
        Assert.Contains(diagnostics.Items, diagnostic => diagnostic.Exception is TaskCanceledException);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temporary files may still be in use during best-effort test cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // The test environment may deny cleanup after the assertions have completed.
        }
    }

    private BoxelSearchSession CreateSession(
        IBoxelSearchProfileStore profileStore,
        IBoxelSearchLibraryStore? library = null,
        IBoxelClipboard? clipboard = null,
        IBoxelSystemResolver? systemResolver = null,
        BoxelSearchSessionOptions? options = null,
        IBoxelLocalSystemReader? localSystemReader = null,
        IBoxelEmptyStore? emptyBoxelStore = null,
        IBoxelSearchDiagnosticSink? diagnostics = null,
        PegeBoxelPredictor? predictor = null
    )
    {
        Directory.CreateDirectory(temporaryDirectory);
        return new BoxelSearchSession(
            profileStore,
            localSystemReader ?? new LegacySystemDataReader(temporaryDirectory),
            emptyBoxelStore ?? new EmptyBoxelStore(temporaryDirectory),
            library ?? new SavedBoxelSearchStore(temporaryDirectory),
            systemResolver ?? new StubResolver(),
            new BoxelSearchSessionServices
            {
                Clipboard = clipboard,
                Diagnostics = diagnostics,
                Options = options,
                Predictor = predictor,
            }
        );
    }

    private static BoxelSearchProfile Profile(BoxelSearchSnapshot snapshot)
    {
        return new BoxelSearchProfile("F123", "Drew", true, snapshot);
    }

    private static BoxelSearchActivationRequest Activation(string name, bool autoCopy = false, char lowMassCode = 'c')
    {
        return new BoxelSearchActivationRequest
        {
            TopBoxel = BoxelAddress.Parse(name),
            LowMassCode = lowMassCode,
            StartedOn = DateTimeOffset.Parse(
                "2026-08-20T00:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            ),
            AutoCopy = autoCopy,
        };
    }

    private static BoxelSystemObservation Observation(string name, long address)
    {
        return new BoxelSystemObservation(
            BoxelAddress.Parse(name) with
            {
                SystemAddress = address,
            },
            new GalacticCoordinate(address, 0, 0),
            null,
            DateTimeOffset.Parse("2026-06-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            HasKnownBodies: true
        );
    }

    private sealed class RecordingProfileStore : IBoxelSearchProfileStore
    {
        private readonly ConcurrentQueue<BoxelSearchSnapshot> snapshots = new();

        public BoxelSearchSnapshot[] Snapshots => snapshots.ToArray();

        public Task SaveBoxelSearchAsync(
            string frontierId,
            string? commanderName,
            bool isOdyssey,
            BoxelSearchSnapshot boxelSearch,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshots.Enqueue(boxelSearch);
            return Task.CompletedTask;
        }
    }

    private sealed class FlakyProfileStore : IBoxelSearchProfileStore
    {
        private readonly ConcurrentQueue<BoxelSearchSnapshot> snapshots = new();
        private int savesAllowed;

        /// <summary>Releases the deterministic persistence failure only after the test has observed it.</summary>
        public void AllowSaves() => Volatile.Write(ref savesAllowed, 1);

        public BoxelSearchSnapshot[] Snapshots => snapshots.ToArray();

        /// <summary>Rejects saves until the test permits recovery, then delegates to the real profile store.</summary>
        public Task SaveBoxelSearchAsync(
            string frontierId,
            string? commanderName,
            bool isOdyssey,
            BoxelSearchSnapshot boxelSearch,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref savesAllowed) == 0)
            {
                throw new IOException("locked");
            }

            snapshots.Enqueue(boxelSearch);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingClipboard : IBoxelClipboard
    {
        private readonly ConcurrentQueue<string> writes = new();
        private int isReady;

        public bool IsReady
        {
            get => Volatile.Read(ref isReady) != 0;
            set => Volatile.Write(ref isReady, value ? 1 : 0);
        }

        public IReadOnlyList<string> Writes => writes.ToArray();

        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writes.Enqueue(text);
            return Task.CompletedTask;
        }
    }

    private sealed class StubPegeRuntime(Func<string, string> predict) : IPegeRuntime
    {
        public StubPegeRuntime(string prediction)
            : this(_ => prediction) { }

        public string Predict(long systemAddress, string generatedName) => predict(generatedName);

        public void Dispose() { }
    }

    private sealed class StubResolver : IBoxelSystemResolver
    {
        public Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<BoxelSystemObservation>>([]);
        }
    }

    private sealed class StaticResolver(IReadOnlyList<BoxelSystemObservation> systems) : IBoxelSystemResolver
    {
        public int RequestCount { get; private set; }

        public Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            return Task.FromResult(systems);
        }
    }

    private sealed class BlockingRefreshResolver : IBoxelSystemResolver
    {
        private readonly TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int armed;
        private int cancellationsObserved;

        public Task Blocked => blocked.Task;

        public int CancellationsObserved => Volatile.Read(ref cancellationsObserved);

        public void Arm()
        {
            Volatile.Write(ref armed, 1);
        }

        public async Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            if (Volatile.Read(ref armed) == 0)
            {
                return [];
            }

            blocked.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return [];
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (Interlocked.Increment(ref cancellationsObserved) == 2)
                {
                    Volatile.Write(ref armed, 0);
                }

                throw;
            }
        }
    }

    private sealed record UnsupportedAction : IBoxelSearchAction;

    private sealed class ThrowingClipboard : IBoxelClipboard
    {
        public bool IsReady => true;

        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default)
        {
            throw new IOException("clipboard unavailable");
        }
    }

    /// <summary>Holds the first search for one boxel until the test releases it.</summary>
    private sealed class HoldingResolver(string heldPrefix, BoxelSystemObservation[]? systems = null)
        : IBoxelSystemResolver
    {
        private readonly TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Held => held.Task;

        public void Release() => released.TrySetResult();

        public async Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            if (string.Equals(boxel.Prefix, heldPrefix, StringComparison.Ordinal))
            {
                held.TrySetResult();
                await released.Task.WaitAsync(cancellationToken);
            }
            return systems?.Where(system => system.Boxel.Prefix == boxel.Prefix).ToArray() ?? [];
        }
    }

    private sealed class ThrowingResolver : IBoxelSystemResolver
    {
        public Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            throw new HttpRequestException("resolver unavailable");
        }
    }

    private sealed class TimeoutResolver : IBoxelSystemResolver
    {
        public Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            throw new TaskCanceledException(
                "The request timed out.",
                new TimeoutException("The operation was canceled.")
            );
        }
    }

    private sealed class FaultingLocalSystemReader : IBoxelLocalSystemReader
    {
        public Task<LegacySystemDataReadResult> ReadAsync(
            string frontierId,
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            return Task.FromResult(new LegacySystemDataReadResult([], ["local history could not be read"]));
        }

        public Task<LegacySystemDataReadResult> ReadAllAsync(
            string frontierId,
            CancellationToken cancellationToken = default
        )
        {
            throw new IOException("local history unavailable");
        }
    }

    private sealed class CancellingEmptyStore(CancellationTokenSource cancellation) : IBoxelEmptyStore
    {
        public async Task<IReadOnlySet<string>> LoadGroupAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            await cancellation.CancelAsync();
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private sealed class ThrowingEmptyStore : IBoxelEmptyStore
    {
        public Task<IReadOnlySet<string>> LoadGroupAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            throw new InvalidDataException("empty-boxel data is invalid");
        }
    }

    private sealed class RecordingDiagnosticSink : IBoxelSearchDiagnosticSink
    {
        private readonly ConcurrentQueue<BoxelSearchDiagnostic> items = new();

        public IReadOnlyList<BoxelSearchDiagnostic> Items => items.ToArray();

        public void Report(BoxelSearchDiagnostic diagnostic)
        {
            items.Enqueue(diagnostic);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition() && !timeout.IsCancellationRequested)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
