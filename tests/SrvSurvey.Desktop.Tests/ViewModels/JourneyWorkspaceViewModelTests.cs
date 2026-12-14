using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Journeys;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class JourneyWorkspaceViewModelTests : IDisposable
{
    internal readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-journey-view-model-tests-{Guid.NewGuid():N}"
    );

    internal string DataDirectory => Path.Combine(temporaryDirectory, "data");

    internal string JournalDirectory => Path.Combine(temporaryDirectory, "journals");

    [Fact]
    public async Task BeginSaveTrackAndConcludeCoversJourneyWorkspaceFlow()
    {
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        JourneyWorkspaceViewModel viewModel = CreateViewModel();

        Assert.True(await viewModel.UpdateContextAsync("F123", "Drew", true, "Sol", 42));
        var contextNotifications = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => contextNotifications.Add(eventArgs.PropertyName);
        Assert.False(await viewModel.UpdateContextAsync("F123", "Drew", true, "Sol", 42));
        Assert.Empty(contextNotifications);

        await viewModel.StartNewJourneyAsync();
        viewModel.UsePreviousStart = true;
        viewModel.NewJourneyName = "Across the black";
        viewModel.NewJourneyDescription = "A long expedition";
        viewModel.StartSystemQuery = "Sol";
        await viewModel.FindStartAsync();
        Assert.Contains("Start at Sol on", viewModel.StartStatus);
        await viewModel.BeginJourneyAsync();

        Assert.True(viewModel.HasActiveJourney);
        Assert.Single(viewModel.Journeys);
        Assert.Equal("Across the black", viewModel.JourneyName);
        Assert.Single(viewModel.VisitedSystems);

        viewModel.SelectedSystemNotes = "Remember this system";
        viewModel.JourneyDescription = "Updated description";
        await viewModel.SaveAsync();

        Assert.False(viewModel.IsDirty);
        Assert.Equal("Updated description", viewModel.JourneyDescription);
        Assert.Equal(1, viewModel.SelectedSystem!.Visit.Counts.Notes);
        SystemNoteLoadResult note = await new SystemNoteStore(DataDirectory).LoadAsync("F123", "Sol", 42);
        Assert.Equal("Remember this system", note.Notes);

        await viewModel.RefreshAsync();

        Assert.Equal("Active journey: Across the black.", viewModel.StatusMessage);

        await viewModel.ApplyJournalEventsAsync([
            Parse("""{"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}"""),
        ]);
        Assert.Contains(
            viewModel.QuickStatistics,
            statistic => statistic.Label == "Screenshots" && statistic.Value == "1"
        );
        JourneyStatisticViewModel explorationRewards = Assert.Single(
            viewModel.QuickStatistics,
            statistic => statistic.Label == "Exploration rewards"
        );
        Assert.DoesNotContain("~", explorationRewards.Value, StringComparison.Ordinal);
        Assert.EndsWith(" CR", explorationRewards.Value, StringComparison.Ordinal);
        Assert.Contains("Exploration rewards 0 CR", viewModel.SelectedSystemDetails, StringComparison.Ordinal);
        Assert.DoesNotContain("Exploration rewards ~", viewModel.SelectedSystemDetails, StringComparison.Ordinal);

        await viewModel.ConfirmConcludeAsync();

        Assert.False(viewModel.HasActiveJourney);
        Assert.Equal("Complete", viewModel.SelectedJourney!.State);
        Assert.Contains("concluded", viewModel.JourneyByline);
    }

    [Fact]
    public async Task PriorSystemSearchFindsJournalStartAndCanBeCancelled()
    {
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Achenar","SystemAddress":99,"StarPos":[1,2,3]}
            """
        );
        JourneyWorkspaceViewModel viewModel = CreateViewModel();
        await viewModel.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await viewModel.StartNewJourneyAsync();
        viewModel.UsePreviousStart = true;
        viewModel.StartSystemQuery = "Achenar";
        await viewModel.FindStartAsync();

        Assert.Equal("Achenar", Assert.Single(viewModel.StartVisits).SystemName);
        Assert.Contains("Start at Achenar on", viewModel.StartStatus);
        viewModel.CancelNewJourneyCommand.Execute(null);
        Assert.False(viewModel.IsCreating);
    }

    [Fact]
    public void SelectedSystemDisplayValuesRemainSafeWithoutASelection()
    {
        JourneyWorkspaceViewModel viewModel = CreateViewModel();

        Assert.Empty(viewModel.SelectedSystemName);
        Assert.Empty(viewModel.SelectedSystemAddressText);

        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => changed.Add(eventArgs.PropertyName);
        viewModel.SelectedSystem = new JourneySystemItemViewModel(
            new JourneySystemVisit(
                new JourneySystemReference("Sol", 42, new GalacticCoordinate(0, 0, 0)),
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                null,
                JourneyCounts.Empty,
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            string.Empty,
            "Today",
            "Current"
        );

        Assert.Equal("Sol", viewModel.SelectedSystemName);
        Assert.Equal("42", viewModel.SelectedSystemAddress);
        Assert.Equal("id64 42", viewModel.SelectedSystemAddressText);
        Assert.Contains(nameof(viewModel.SelectedSystemName), changed);
        Assert.Contains(nameof(viewModel.SelectedSystemAddress), changed);
        Assert.Contains(nameof(viewModel.SelectedSystemAddressText), changed);
    }

    [Fact]
    public async Task PreferencesPersistAndReformatGalacticTime()
    {
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        JourneyWorkspaceViewModel viewModel = CreateViewModel();
        await viewModel.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await viewModel.StartNewJourneyAsync();
        viewModel.UsePreviousStart = true;
        viewModel.NewJourneyName = "Journey";
        viewModel.StartSystemQuery = "Sol";
        await viewModel.FindStartAsync();
        await viewModel.BeginJourneyAsync();

        await viewModel.SetPreferencesAsync(true, true);

        Assert.True(viewModel.AlwaysOnTop);
        Assert.True(viewModel.UseGalacticTime);
        Assert.Contains("UTC", viewModel.JourneyByline);
        SystemNotesSettingsLoadResult settings = new SystemNotesSettingsStore(DataDirectory).Load();
        Assert.True(settings.Snapshot?.JourneyAlwaysOnTop);
        Assert.True(settings.Snapshot?.JourneyUseGalacticTime);
    }

    [Fact]
    public async Task CurrentLocationFailureShowsJournalReadDiagnostics()
    {
        await WriteJournalAsync("malformed");
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Unreadable location";
        await model.BeginJourneyAsync();
        Assert.False(model.HasActiveJourney);
        Assert.Contains("line 1", model.StartStatus, StringComparison.Ordinal);
        Assert.Contains("current location could not be found", model.StartStatus, StringComparison.Ordinal);
    }

    internal JourneyWorkspaceViewModel CreateViewModel(
        Func<string, string?>? screenshotDirectoryProvider = null,
        ISystemNoteStore? noteStore = null
    )
    {
        ISystemNoteStore resolvedNoteStore = noteStore ?? new SystemNoteStore(DataDirectory);
        var settingsStore = new SystemNotesSettingsStore(DataDirectory);
        return new JourneyWorkspaceViewModel(
            new JourneyService(
                new JourneyStore(DataDirectory),
                new JourneyJournalHistoryReader(JournalDirectory),
                new CommanderProfileStore(DataDirectory),
                new ExobiologyReferenceCatalog([])
            ),
            resolvedNoteStore,
            settingsStore,
            screenshotDirectoryProvider
        );
    }

    internal async Task WriteJournalAsync(string content)
    {
        Directory.CreateDirectory(JournalDirectory);
        string path = Path.Combine(JournalDirectory, "Journal.2026-07-01T000000.01.log");
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedArrivalStartsReplayAtThatVisitIncludingLaterReturns(bool earliest)
    {
        await WriteRepeatedVisitsAsync();
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        model.NewJourneyName = "Chosen start";
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        model.StartSystemQuery = "Sol";
        await model.FindStartAsync();
        Assert.Equal(3, model.StartVisits.Count);
        Assert.Null(model.SelectedStartVisit);
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        await model.BeginJourneyAsync();
        Assert.False(model.HasActiveJourney);
        model.SelectedStartVisit = earliest ? model.StartVisits[^1] : model.StartVisits[0];
        Assert.EndsWith("UTC", model.SelectedStartVisit.Arrived, StringComparison.Ordinal);
        Assert.True(model.BeginJourneyCommand.CanExecute(null));
        DateTimeOffset start = model.SelectedStartVisit.Entry.Event.Timestamp!.Value;
        await model.BeginJourneyAsync();
        Assert.True(model.HasActiveJourney);
        Assert.Equal(start, model.VisitedSystems[^1].Visit.Arrived);
        Assert.Equal(earliest ? 5 : 1, model.VisitedSystems.Count);
        Assert.Equal(earliest ? 3 : 1, model.VisitedSystems.Sum(system => system.Visit.Counts.Screenshots));
    }

    [Fact]
    public async Task ExplicitSystemSearchSurvivesTravelButNotCommanderChangesOrCancellation()
    {
        await WriteRepeatedVisitsAsync();
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        model.NewJourneyName = "Chosen start";
        model.StartSystemQuery = "Sol";
        await model.FindStartAsync();
        model.SelectedStartVisit = model.StartVisits[0];
        JourneyStartVisitViewModel stale = model.SelectedStartVisit;
        await model.UpdateContextAsync("F123", "Drew", true, "Achenar", 99);
        Assert.Equal(3, model.StartVisits.Count);
        Assert.Same(stale, model.SelectedStartVisit);
        Assert.Equal("Sol", model.StartSystemQuery);
        model.StartSystemQuery = "Achenar";
        Assert.Empty(model.StartVisits);
        model.SelectedStartVisit = stale;
        Assert.Null(model.SelectedStartVisit);
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        model.StartSystemQuery = "Sol";
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.FindStartAsync();
        Assert.Equal(3, model.StartVisits.Count);
        model.CancelNewJourneyCommand.Execute(null);
        Assert.Empty(model.StartVisits);
        Assert.False(model.IsCreating);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        model.StartSystemQuery = "Sol";
        await model.FindStartAsync();
        model.SelectedStartVisit = model.StartVisits[0];
        await model.UpdateContextAsync("F999", "Other", true, "Sol", 42);
        Assert.Empty(model.StartVisits);
        Assert.Null(model.SelectedStartVisit);
    }

    [Fact]
    public async Task SystemNameSearchReturnsVisitsDirectlyAndEditingClearsTheSelection()
    {
        await WriteRepeatedVisitsAsync();
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Alpha", 43);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        model.NewJourneyName = "Earlier expedition";
        model.StartSystemQuery = "Sol";
        await model.FindStartAsync();
        Assert.Equal(3, model.StartVisits.Count);
        model.SelectedStartVisit = model.StartVisits[^1];
        Assert.True(model.BeginJourneyCommand.CanExecute(null));
        model.StartSystemQuery = "Alpha";
        Assert.Empty(model.StartVisits);
        Assert.Null(model.SelectedStartVisit);
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        await model.FindStartAsync();
        Assert.Equal(2, model.StartVisits.Count);
        Assert.All(model.StartVisits, visit => Assert.Equal("Alpha", visit.Entry.System.Name));
    }

    [Fact]
    public async Task AutocompleteSelectionRestrictsMatchesToThatSystemAndHandlesAnUnvisitedSuggestion()
    {
        await WriteRepeatedVisitsAsync();
        await File.AppendAllTextAsync(
            Path.Combine(JournalDirectory, "Journal.2026-07-01T000000.01.log"),
            "\n"
                + """{"timestamp":"2026-07-04T00:05:00Z","event":"FSDJump","StarSystem":"Solati","SystemAddress":99,"StarPos":[2,0,0]}"""
        );
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Alpha", 43);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        Assert.Empty(model.StartSystemQuery);
        Assert.False(model.FindStartCommand.CanExecute(null));
        model.NewJourneyName = "Alpha";
        model.NewJourneyDescription = "Alpha";
        model.StartSystemQuery = " sOL ";
        await model.FindStartAsync();
        Assert.Equal(4, model.StartVisits.Count);
        await model.SelectStartingSystemAsync("Sol", 42);
        Assert.Equal(3, model.StartVisits.Count);
        Assert.All(model.StartVisits, visit => Assert.Equal("Sol", visit.SystemName));
        await model.SelectStartingSystemAsync("Unvisited", 777);
        Assert.Empty(model.StartVisits);
        Assert.Null(model.SelectedStartVisit);
        Assert.Contains("No previous visits match Unvisited", model.StartStatus, StringComparison.Ordinal);
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CurrentSystemStartsAutomaticallyFromTheLatestLocationWithoutSearching(bool locationOnly)
    {
        if (locationOnly)
        {
            await WriteJournalAsync(
                """
                {"timestamp":"2026-07-03T00:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-07-03T00:00:01Z","event":"Commander","FID":"F123"}
                {"timestamp":"2026-07-03T00:05:00Z","event":"Location","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0],"Docked":true}
                {"timestamp":"2026-07-03T00:06:00Z","event":"Screenshot"}
                """
            );
        }
        else
        {
            await WriteRepeatedVisitsAsync();
        }
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Current expedition";
        model.VisitsOnOrAfter = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        Assert.True(model.UseCurrentStart);
        Assert.False(model.FindStartCommand.CanExecute(null));
        Assert.True(model.BeginJourneyCommand.CanExecute(null));
        Assert.Empty(model.StartVisits);
        await model.BeginJourneyAsync();
        Assert.True(model.HasActiveJourney);
        Assert.Equal("Sol", model.SelectedSystemName);
        Assert.Equal(3, Assert.Single(model.VisitedSystems).Visit.Arrived.Day);
        Assert.Equal(1, model.VisitedSystems[0].Visit.Counts.Screenshots);
    }

    [Fact]
    public async Task DateCutoffIsInclusiveAndChangingItClearsTheSelectedVisit()
    {
        await WriteRepeatedVisitsAsync();
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        model.NewJourneyName = "Earlier expedition";
        model.StartSystemQuery = "Sol";
        model.VisitsOnOrAfter = new DateTime(2026, 7, 2, 15, 30, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Unspecified), model.VisitsOnOrAfter);
        await model.FindStartAsync();
        Assert.Equal(2, model.StartVisits.Count);
        model.SelectedStartVisit = model.StartVisits[^1];
        Assert.Equal(2, model.SelectedStartVisit.Entry.Event.Timestamp!.Value.Day);
        model.VisitsOnOrAfter = new DateTime(2026, 7, 3, 0, 0, 0, DateTimeKind.Unspecified);
        Assert.Empty(model.StartVisits);
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        await model.FindStartAsync();
        Assert.Equal(3, Assert.Single(model.StartVisits).Entry.Event.Timestamp!.Value.Day);
        model.VisitsOnOrAfter = null;
        await model.FindStartAsync();
        Assert.Equal(3, model.StartVisits.Count);
    }

    [Fact]
    public async Task CurrentSystemChangingDuringPreparationRequiresANewBegin()
    {
        await WriteRepeatedVisitsAsync();
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Current expedition";
        Task<bool>? changed = null;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.IsBusy) && model.IsBusy && changed is null)
            {
                changed = model.UpdateContextAsync("F123", "Drew", true, "Alpha", 43);
            }
        };
        await model.BeginJourneyAsync();
        Assert.NotNull(changed);
        await changed;
        Assert.False(model.HasActiveJourney);
        Assert.Contains("current system changed", model.StartStatus, StringComparison.Ordinal);
        Assert.Empty(model.Journeys);
    }

    [Fact]
    public async Task CurrentSystemRequiresAKnownLocationAndExplainsMissingJournalHistory()
    {
        await WriteRepeatedVisitsAsync();
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Unvisited", 777);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Current expedition";
        await model.BeginJourneyAsync();
        Assert.False(model.HasActiveJourney);
        Assert.Contains("current location could not be found", model.StartStatus, StringComparison.Ordinal);
        await model.UpdateContextAsync("F123", "Drew", true, null, null);
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        await model.StartNewJourneyAsync();
        Assert.True(model.UsePreviousStart);
    }

    [Fact]
    public async Task AChangedSystemNameCancelsTheSearchWithoutRestoringItsResults()
    {
        await WriteRepeatedVisitsAsync();
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        model.PropertyChanged += (_, args) =>
        {
            if (
                args.PropertyName == nameof(model.StartStatus)
                && model.StartStatus.StartsWith("Finding your visits", StringComparison.Ordinal)
            )
            {
                model.StartSystemQuery = "Alpha";
            }
        };
        model.StartSystemQuery = "Sol";
        await model.FindStartAsync();
        Assert.False(model.IsBusy);
        Assert.Empty(model.StartVisits);
        Assert.Equal("Alpha", model.StartSystemQuery);
        Assert.Equal("Search for a system to see your previous visits.", model.StartStatus);
    }

    private async Task WriteRepeatedVisitsAsync() =>
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:01:00Z","event":"Location","StarSystem":"Before","SystemAddress":1,"StarPos":[0,0,0]}
            {"timestamp":"2026-07-01T00:02:00Z","event":"Screenshot"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            {"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}
            {"timestamp":"2026-07-01T00:07:00Z","event":"FSDJump","StarSystem":"Alpha","SystemAddress":43,"StarPos":[1,0,0]}
            {"timestamp":"2026-07-02T00:05:00Z","event":"CarrierJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            {"timestamp":"2026-07-02T00:06:00Z","event":"Screenshot"}
            {"timestamp":"2026-07-02T00:07:00Z","event":"FSDJump","StarSystem":"Alpha","SystemAddress":43,"StarPos":[1,0,0]}
            {"timestamp":"2026-07-03T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            {"timestamp":"2026-07-03T00:06:00Z","event":"Screenshot"}
            """
        );

    [Theory]
    [InlineData("name")]
    [InlineData("description")]
    [InlineData("notes")]
    public async Task UnsavedJourneyEditsBlockBeginningAndUpdateTheCommandUntilDiscarded(string field)
    {
        await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Next expedition";
        Assert.True(model.BeginJourneyCommand.CanExecute(null));
        int notifications = 0;
        model.BeginJourneyCommand.CanExecuteChanged += (_, _) => notifications++;
        switch (field)
        {
            case "name":
                model.JourneyName = "Unsaved name";
                break;
            case "description":
                model.JourneyDescription = "Unsaved description";
                break;
            case "notes":
                model.SelectedSystemNotes = "Unsaved notes";
                break;
            default:
                throw new InvalidOperationException("Unknown edit field.");
        }
        Assert.True(model.IsDirty);
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        Assert.False(model.NewJourneyCommand.CanExecute(null));
        await model.BeginJourneyAsync();
        Assert.False(model.HasActiveJourney);
        Assert.True(model.IsDirty);
        Assert.Single(model.Journeys);
        await model.DiscardAsync();
        Assert.True(model.BeginJourneyCommand.CanExecute(null));
        Assert.True(model.NewJourneyCommand.CanExecute(null));
        Assert.True(notifications >= 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FinishingJourneyOperationsCannotRestoreADisconnectedCommandersReadout(bool conclude)
    {
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Original commander";
        await model.BeginJourneyAsync();
        Assert.True(model.HasActiveJourney);
        Task<bool>? disconnected = null;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.IsBusy) && model.IsBusy && disconnected is null)
            {
                disconnected = model.UpdateContextAsync(null, null, true, null, null);
            }
        };
        if (conclude)
        {
            await model.ConfirmConcludeAsync();
        }
        else
        {
            await model.ConfirmReprocessAsync();
        }
        Assert.NotNull(disconnected);
        await disconnected;
        Assert.False(model.HasProfile);
        Assert.False(model.HasSelectedJourney);
        Assert.Empty(model.Journeys);
        Assert.Equal("Waiting for a commander profile.", model.StatusMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackgroundJournalWriteCannotPublishIntoADisconnectedWorkspace(bool failWrite)
    {
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Original commander";
        await model.BeginJourneyAsync();
        string fileName = Assert.Single(model.Journeys).Document.FileName;
        string directory = Path.Combine(DataDirectory, "journey", "F123");
        Task update;
        await using (
            var lease = new FileStream(
                Path.Combine(directory, ".journey.lease"),
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            update = model.ApplyJournalEventsAsync([
                Parse("""{"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}"""),
            ]);
            Assert.False(update.IsCompleted);
            await model.UpdateContextAsync(null, null, true, null, null);
            if (failWrite)
            {
                await File.WriteAllTextAsync(Path.Combine(directory, fileName + ".json"), "invalid journey");
            }
        }
        await update.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(model.HasProfile);
        Assert.False(model.IsBusy);
        Assert.Empty(model.Journeys);
        Assert.False(model.HasSelectedJourney);
        Assert.Equal("Waiting for a commander profile.", model.StatusMessage);
        if (!failWrite)
        {
            JourneyLoadResult saved = await new JourneyStore(DataDirectory).LoadAsync("F123", fileName);
            Assert.Equal(1, Assert.Single(saved.Journey!.VisitedSystems).Counts.Screenshots);
        }
    }

    [Fact]
    public async Task APreparedReportIsNotReturnedAfterTheCommanderDisconnects()
    {
        await SeedHistoricalJourneyAsync(1);
        Action? duringImageLookup = null;
        JourneyWorkspaceViewModel model = CreateViewModel(_ =>
        {
            duringImageLookup?.Invoke();
            return null;
        });
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Task<bool>? disconnected = null;
        duringImageLookup = () =>
        {
            duringImageLookup = null;
            disconnected = model.UpdateContextAsync(null, null, true, null, null);
        };

        JourneyHtmlExport? report = await model.CreateHtmlReportAsync();

        Assert.NotNull(disconnected);
        await disconnected;
        Assert.Null(report);
        Assert.False(model.HasProfile);
        Assert.False(model.IsBusy);
        Assert.Equal("Waiting for a commander profile.", model.StatusMessage);
    }

    [Fact]
    public async Task LeavingDuringBeginPreparationCannotReplaceTheNewCommandersActiveJourney()
    {
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        string secondJournal = Path.Combine(JournalDirectory, "Journal.2026-07-02T000000.01.log");
        await File.WriteAllTextAsync(
            secondJournal,
            """
            {"timestamp":"2026-07-02T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-02T00:00:01Z","event":"Commander","Name":"Other","FID":"F456"}
            {"timestamp":"2026-07-02T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc));
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Second commander";
        await model.BeginJourneyAsync();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Cancelled preparation";
        bool switchRequested = false;
        Task<bool>? switched = null;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.IsBusy) && model.IsBusy && !switchRequested)
            {
                switchRequested = true;
                switched = model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
            }
        };

        await model.BeginJourneyAsync();
        Assert.NotNull(switched);
        await switched;

        Assert.True(model.HasActiveJourney);
        Assert.Equal("Second commander", model.ActiveJourneyName);
        Assert.Empty((await new JourneyStore(DataDirectory).LoadAllAsync("F123")).Journeys);
    }

    [Fact]
    public async Task ANewerArchiveDecisionDoesNotHideAnUnsavedDraftOnCommanderReturn()
    {
        JourneyDocument document = await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.JourneyDescription = "Draft description";
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        await new JourneyStore(DataDirectory).SetArchivedAsync("F123", document.FileName, true);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.True(model.ShowArchived);
        Assert.Equal("Draft description", model.JourneyDescription);
        Assert.True(model.IsDirty);
    }

    [Fact]
    public async Task ReturningToAJourneyPreservesNewerUneditedFieldsAndDoesNotReviveRevertedNotes()
    {
        JourneyDocument journey = await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.SelectedSystemNotes = "Draft notes";
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        await new JourneyStore(DataDirectory).SaveAsync(
            journey with
            {
                Name = "Newer name",
                Description = "Newer description",
            }
        );
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal("Newer name", model.JourneyName);
        Assert.Equal("Newer description", model.JourneyDescription);
        Assert.Equal("Draft notes", model.SelectedSystemNotes);
        model.SelectedSystemNotes = "";
        Assert.False(model.IsDirty);
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Empty(model.SelectedSystemNotes);
        Assert.False(model.IsDirty);
    }

    [Fact]
    public async Task InterruptingACommanderReturnKeepsAllUnsavedJourneyFields()
    {
        await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.JourneyName = "Unsaved name";
        model.JourneyDescription = "Unsaved description";
        model.SelectedSystemNotes = "Unsaved notes";
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        Task<bool> returning;
        await using (
            var lease = new FileStream(
                Path.Combine(DataDirectory, "journey", "F123", ".journey.lease"),
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            returning = model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
            Assert.False(returning.IsCompleted);
            await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        }
        await returning.WaitAsync(TimeSpan.FromSeconds(10));
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);

        Assert.Equal("Unsaved name", model.JourneyName);
        Assert.Equal("Unsaved description", model.JourneyDescription);
        Assert.Equal("Unsaved notes", model.SelectedSystemNotes);
        Assert.True(model.IsDirty);
    }

    [Fact]
    public async Task CommanderSwitchRetainsUnsavedJourneyMetadataAndSystemNotes()
    {
        await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.JourneyName = "Unsaved name";
        model.JourneyDescription = "Unsaved description";
        model.SelectedSystemNotes = "Unsaved system notes";
        await model.UpdateContextAsync("F456", "Other commander", true, "Sol", 42);
        Assert.False(model.HasSelectedJourney);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal("Unsaved name", model.JourneyName);
        Assert.Equal("Unsaved description", model.JourneyDescription);
        Assert.Equal("Unsaved system notes", model.SelectedSystemNotes);
        Assert.True(model.IsDirty);
        await model.SaveAsync();
        await model.UpdateContextAsync("F456", "Other commander", true, "Sol", 42);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal("Unsaved name", model.JourneyName);
        Assert.False(model.IsDirty);
    }

    [Fact]
    public async Task VisitSummariesKeepPhotosNotesAndLandingsIncludingActivityFromOtherVisits()
    {
        JourneyDocument journey = await SeedHistoricalJourneyAsync(1);
        JourneySystemVisit first = journey.VisitedSystems[0] with
        {
            Counts = JourneyCounts.Empty with { Screenshots = 1, Notes = 2, Touchdowns = 1 },
        };
        JourneySystemVisit revisit = first with { Arrived = first.Arrived.AddMinutes(1), Counts = JourneyCounts.Empty };
        JourneySystemVisit quiet = first with
        {
            StarSystem = new("Sol", 43, new(1, 0, 0)),
            Arrived = first.Arrived.AddMinutes(2),
            Counts = JourneyCounts.Empty,
        };
        await new JourneyStore(DataDirectory).SaveAsync(journey with { VisitedSystems = [first, revisit, quiet] });
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal("1 screenshot, 2 note saves, 1 landing", model.VisitedSystems[2].ActivitySummary);
        Assert.Equal("Screenshots on another visit, Notes on another visit", model.VisitedSystems[1].ActivitySummary);
        Assert.Empty(model.VisitedSystems[0].ActivitySummary);
    }

    [Fact]
    public async Task ArchiveRestoreAndConfirmedDeletePersistWithoutRemovingSystemNotes()
    {
        await SeedHistoricalJourneyAsync(1);
        JourneyDocument second = await SeedHistoricalJourneyAsync(2);
        var notes = new SystemNoteStore(DataDirectory);
        await notes.SaveAsync(new("F123", "Drew", "Sol", 42, new(0, 0, 0)), "A saved field note");
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal(2, model.VisibleJourneys.Count);
        Assert.Equal("A saved field note", model.SelectedSystemNotes);
        Assert.True(model.CanExportReport);
        JourneyHtmlExport report = Assert.IsType<JourneyHtmlExport>(await model.CreateHtmlReportAsync());
        Assert.Contains("A saved field note", report.Html, StringComparison.Ordinal);
        Assert.EndsWith(".html", report.FileName, StringComparison.Ordinal);
        await model.ArchiveSelectedAsync();
        Assert.Single(model.VisibleJourneys);
        Assert.Contains(model.Journeys, item => item.Document.IsArchived);
        Assert.Contains("Archived", model.StatusMessage, StringComparison.Ordinal);
        model.ShowArchived = true;
        Assert.True(Assert.Single(model.VisibleJourneys).Document.IsArchived);
        Assert.Equal("Restore journey", model.ArchiveButtonText);
        Assert.True(model.CanExportReport);
        await model.ArchiveSelectedAsync();
        Assert.Empty(model.VisibleJourneys);
        Assert.False(model.HasSelectedJourney);
        model.ShowArchived = false;
        Assert.Equal(2, model.VisibleJourneys.Count);
        Assert.Equal(second.FileName, model.SelectedJourney!.Document.FileName);
        await model.DeleteSelectedAsync();
        Assert.True(File.Exists(second.FilePath));
        model.RequestDeleteCommand.Execute(null);
        Assert.True(model.IsDeletePending);
        model.CancelDeleteCommand.Execute(null);
        Assert.False(model.IsDeletePending);
        model.RequestDeleteCommand.Execute(null);
        await model.DeleteSelectedAsync();
        Assert.False(model.IsDeletePending);
        Assert.Single(model.Journeys);
        Assert.False(File.Exists(second.FilePath));
        Assert.Equal("A saved field note", (await notes.LoadAsync("F123", "Sol", 42)).Notes);
        JourneyWorkspaceViewModel restarted = CreateViewModel();
        await restarted.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Single(restarted.VisibleJourneys);
    }

    [Fact]
    public async Task ArchiveIsHiddenAfterRestartAndActiveJourneysCannotBeManagedOrExported()
    {
        JourneyDocument historical = await SeedHistoricalJourneyAsync(1);
        await new JourneyStore(DataDirectory).SetArchivedAsync("F123", historical.FileName, true);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Empty(model.VisibleJourneys);
        Assert.False(model.HasSelectedJourney);
        Assert.Contains("Archive (1)", model.ArchiveLabel, StringComparison.Ordinal);
        model.ShowArchived = true;
        Assert.True(model.HasSelectedJourney);
        await model.ArchiveSelectedAsync();
        model.ShowArchived = false;
        JourneyDocument active = await SeedHistoricalJourneyAsync(2, false);
        await model.RefreshAsync();
        model.SelectedJourney = model.Journeys.Single(item => item.Document.FileName == active.FileName);
        Assert.False(model.IsCompletedJourney);
        Assert.False(model.ArchiveCommand.CanExecute(null));
        Assert.False(model.RequestDeleteCommand.CanExecute(null));
        Assert.Null(await model.CreateHtmlReportAsync());
        await model.ArchiveSelectedAsync();
        await model.DeleteSelectedAsync();
        Assert.True(File.Exists(active.FilePath));
    }

    [Fact]
    public async Task DirtyJourneyEditsBlockSwitchingRefreshingAndHistoryActions()
    {
        await SeedHistoricalJourneyAsync(1);
        await SeedHistoricalJourneyAsync(2);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        JourneyListItemViewModel original = model.SelectedJourney!;
        model.JourneyName = "Unsaved expedition name";
        model.ShowArchived = true;
        Assert.False(model.ShowArchived);
        model.SelectedJourney = model.Journeys.First(item => item.Document.FileName != original.Document.FileName);
        Assert.Equal(original, model.SelectedJourney);
        await model.RefreshAsync();
        Assert.Equal("Unsaved expedition name", model.JourneyName);
        Assert.False(model.ArchiveCommand.CanExecute(null));
        Assert.False(model.RequestDeleteCommand.CanExecute(null));
        Assert.False(model.CanExportReport);
        Assert.Null(await model.CreateHtmlReportAsync());
        await model.DiscardAsync();
        Assert.False(model.IsDirty);
        Assert.True(model.CanExportReport);
    }

    [Fact]
    public async Task FailedArchiveAndDeleteKeepTheCatalogAndReportTheFailure()
    {
        JourneyDocument document = await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        File.Delete(document.FilePath);
        await model.ArchiveSelectedAsync();
        Assert.Contains("could not be moved", model.StatusMessage, StringComparison.Ordinal);
        Assert.Single(model.VisibleJourneys);
        model.RequestDeleteCommand.Execute(null);
        await model.DeleteSelectedAsync();
        Assert.Contains("could not be deleted", model.StatusMessage, StringComparison.Ordinal);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task LiveUpdatesKeepTheSelectedHistoricalJourneyAndDisconnectClearsTheReadout()
    {
        JourneyDocument historical = await SeedHistoricalJourneyAsync(1);
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.UsePreviousStart = true;
        model.NewJourneyName = "Live expedition";
        model.StartSystemQuery = "Sol";
        await model.FindStartAsync();
        await model.BeginJourneyAsync();
        model.SelectedJourney = model.Journeys.Single(item => item.Document.FileName == historical.FileName);
        model.JourneyDescription = "Keep this draft";
        await model.ApplyJournalEventsAsync([Parse("""{"timestamp":"2026-07-01T00:06:00Z","event":"Screenshot"}""")]);
        Assert.Equal(historical.FileName, model.SelectedJourney.Document.FileName);
        Assert.Equal("Keep this draft", model.JourneyDescription);
        Assert.True(model.IsDirty);
        await model.UpdateContextAsync(null, null, true, null, null);
        Assert.False(model.HasProfile);
        Assert.False(model.HasActiveJourney);
        Assert.False(model.HasSelectedJourney);
        Assert.Empty(model.Journeys);
        Assert.Equal("No active journey", model.ActiveJourneyName);
    }

    [Fact]
    public async Task InvalidSavedNotesAbortTheReportAndCompletedVisitsDoNotClaimToBeCurrent()
    {
        await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Contains("Journey ended here", model.SelectedSystemDetails, StringComparison.Ordinal);
        Assert.DoesNotContain("Currently in this system", model.SelectedSystemDetails, StringComparison.Ordinal);
        var notes = new SystemNoteStore(DataDirectory);
        string path = await notes.SaveAsync(new("F123", "Drew", "Sol", 42, new(0, 0, 0)), "Saved notes");
        await File.WriteAllTextAsync(path, "{broken");
        Assert.Null(await model.CreateHtmlReportAsync());
        Assert.Contains("report could not be created", model.StatusMessage, StringComparison.Ordinal);
        Assert.False(model.IsBusy);
    }

    internal async Task<JourneyDocument> SeedHistoricalJourneyAsync(int minute, bool complete = true)
    {
        var store = new JourneyStore(DataDirectory);
        DateTimeOffset at = DateTimeOffset.UnixEpoch.AddMinutes(minute);
        JourneyDocument document = await store.CreateAsync(
            new("F123", "Drew", $"Expedition {minute}", "Recorded field log", "Journal.seed.log", at)
        );
        JourneySystemVisit visit = new(
            new("Sol", 42, new(0, 0, 0)),
            at,
            null,
            new(5, 2, 1, 1, 1, 5, 1, 1, 3_000_000_000, 1_000_000, 1),
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );
        document = document with { EndTime = complete ? at.AddHours(1) : null, VisitedSystems = [visit] };
        await store.SaveAsync(document);
        return document;
    }
}
