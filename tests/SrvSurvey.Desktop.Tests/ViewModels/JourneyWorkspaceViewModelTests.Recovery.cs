using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Journeys;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class JourneyWorkspaceViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommittedNoteCountCanFinishAfterAnExternalEditWithoutOverwritingIt(bool furtherLocalEdit)
    {
        JourneyDocument document = await SeedHistoricalJourneyAsync(1);
        document = document with
        {
            VisitedSystems = [document.VisitedSystems[0] with { Counts = JourneyCounts.Empty }],
        };
        var journeys = new JourneyStore(DataDirectory);
        await journeys.SaveAsync(document);
        var store = new SystemNoteStore(DataDirectory);
        bool block = true;
        string held = document.FilePath + ".held";
        var boundary = new NoteWriteBoundary(
            store,
            () =>
            {
                if (block)
                {
                    block = false;
                    File.Move(document.FilePath, held);
                    Directory.CreateDirectory(document.FilePath);
                }
            }
        );
        JourneyWorkspaceViewModel model = CreateViewModel(noteStore: boundary);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.SelectedSystemNotes = "Committed first edit";
        await model.SaveAsync();
        Assert.Contains("not fully saved", model.StatusMessage, StringComparison.Ordinal);
        Directory.Delete(document.FilePath);
        File.Move(held, document.FilePath);
        await store.SaveAsync(new("F123", "Drew", "Sol", 42, new(0, 0, 0)), "External edit");
        if (furtherLocalEdit)
        {
            model.SelectedSystemNotes = "Unsaved later edit";
        }

        await model.SaveAsync();

        JourneyDocument saved = (await journeys.LoadAsync("F123", document.FileName)).Journey!;
        Assert.Equal(1, Assert.Single(saved.VisitedSystems).Counts.Notes);
        Assert.Equal("External edit", (await store.LoadAsync("F123", "Sol", 42)).Notes);
        Assert.Equal(furtherLocalEdit, model.IsDirty);
        if (furtherLocalEdit)
        {
            Assert.Contains("stored system notes changed", model.StatusMessage, StringComparison.Ordinal);
            Assert.True(model.DiscardCommand.CanExecute(null));
            await model.DiscardAsync();
        }
        await model.RefreshAsync();
        Assert.False(model.IsDirty);
        Assert.Equal("External edit", model.SelectedSystemNotes);
        await model.SaveAsync();
        Assert.Equal(
            1,
            Assert.Single((await journeys.LoadAsync("F123", document.FileName)).Journey!.VisitedSystems).Counts.Notes
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOriginalSystemRetainsItsNoteDraftAcrossCommanderChanges(bool initialReadFails)
    {
        JourneyDocument original = await SeedHistoricalJourneyAsync(1);
        var notes = new SystemNoteStore(DataDirectory);
        if (initialReadFails)
        {
            await notes.SaveAsync(new("F123", "Drew", "Sol", 42, new(0, 0, 0)), "Stored baseline");
        }
        JourneyWorkspaceViewModel model = CreateViewModel(
            noteStore: initialReadFails ? new FirstNoteReadFailure(notes) : notes
        );
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Empty(model.SelectedSystemNotes);
        model.SelectedSystemNotes = "Sol only";
        await model.UpdateContextAsync("F456", "Other", true, "Sirius", 44);
        var store = new JourneyStore(DataDirectory);
        await store.SaveAsync(
            original with
            {
                VisitedSystems = [original.VisitedSystems[0] with { StarSystem = new("Sirius", 44, new(5, 0, 0)) }],
            }
        );
        await model.UpdateContextAsync("F123", "Drew", true, "Sirius", 44);
        Assert.Null(model.SelectedSystem);
        Assert.False(model.CanEditSystemNotes);
        Assert.Equal("Sol only", model.SelectedSystemNotes);
        await model.SaveAsync();
        Assert.True(model.IsDirty);
        Assert.Contains("notes were retained", model.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(string.Empty, (await new SystemNoteStore(DataDirectory).LoadAsync("F123", "Sirius", 44)).Notes);

        await model.UpdateContextAsync("F456", "Other", true, "Sirius", 44);
        await store.SaveAsync(original);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        string expected = initialReadFails ? "Stored baseline" + Environment.NewLine + "Sol only" : "Sol only";
        Assert.Equal("Sol", model.SelectedSystemName);
        Assert.Equal(expected, model.SelectedSystemNotes);
        await model.SaveAsync();
        Assert.False(model.IsDirty, model.StatusMessage);
        Assert.Equal(expected, (await notes.LoadAsync("F123", "Sol", 42)).Notes);
        Assert.Equal(2, model.SelectedSystem!.Visit.Counts.Notes);
    }

    private sealed class FirstNoteReadFailure(ISystemNoteStore store) : ISystemNoteStore
    {
        private int failNextRead = 1;

        public async Task<SystemNoteLoadResult> LoadAsync(
            string frontierId,
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        )
        {
            bool fail = Interlocked.Exchange(ref failNextRead, 0) == 1;
            SystemNoteLoadResult result = await store.LoadAsync(
                frontierId,
                systemName,
                systemAddress,
                cancellationToken
            );
            return fail ? result with { Notes = null, Error = "Injected note read failure." } : result;
        }

        public Task<string> SaveAsync(
            SystemNoteContext context,
            string? notes,
            CancellationToken cancellationToken = default
        ) => store.SaveAsync(context, notes, cancellationToken);
    }

    [Fact]
    public async Task KnownRecordsWithNewOrderingRefreshTheReadoutWithoutDiscardingDrafts()
    {
        const string file = "Journal.2026-07-01T000000.01.log";
        const string preamble =
            "{\"timestamp\":\"2026-07-01T00:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n{\"timestamp\":\"2026-07-01T00:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n{\"timestamp\":\"2026-07-01T00:05:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sol\",\"SystemAddress\":42,\"StarPos\":[0,0,0]}\n";
        const string shot = "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"Screenshot\"}\n";
        const string arrival =
            "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}\n";
        await WriteJournalAsync(preamble);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Live corrections";
        await model.BeginJourneyAsync();
        await File.AppendAllTextAsync(Path.Combine(JournalDirectory, file), shot);
        await model.ApplyJournalEventsAsync(
            (await new JournalDirectoryMonitor(JournalDirectory, "F123").PollAsync()).JournalEvents
        );
        string partial = Path.Combine(temporaryDirectory, "partial");
        Directory.CreateDirectory(partial);
        await File.WriteAllTextAsync(Path.Combine(partial, file), preamble + arrival);
        await model.ApplyJournalEventsAsync(
            (await new JournalDirectoryMonitor(partial, "F123").PollAsync()).JournalEvents
        );
        Assert.Equal(1, model.VisitedSystems.Single(item => item.Name == "Sol").Visit.Counts.Screenshots);
        Assert.Equal(0, model.VisitedSystems.Single(item => item.Name == "Sirius").Visit.Counts.Screenshots);
        model.JourneyDescription = "Unsaved description";
        string complete = Path.Combine(temporaryDirectory, "complete");
        Directory.CreateDirectory(complete);
        await File.WriteAllTextAsync(Path.Combine(complete, file), preamble + arrival + shot);
        await model.ApplyJournalEventsAsync(
            (await new JournalDirectoryMonitor(complete, "F123").PollAsync()).JournalEvents
        );
        JourneyDocument stored = (
            await new JourneyStore(DataDirectory).LoadAsync("F123", model.SelectedJourney!.Document.FileName)
        ).Journey!;
        Assert.Equal([0, 1], stored.VisitedSystems.Select(visit => visit.Counts.Screenshots));
        Assert.Equal(0, model.VisitedSystems.Single(item => item.Name == "Sol").Visit.Counts.Screenshots);
        Assert.Equal(1, model.VisitedSystems.Single(item => item.Name == "Sirius").Visit.Counts.Screenshots);
        Assert.Equal("Unsaved description", model.JourneyDescription);
        Assert.True(model.IsDirty);
    }

    [Fact]
    public async Task RefreshKeepsCatalogAccessErrorsVisibleAlongsideTheActiveJourney()
    {
        if (OperatingSystem.IsWindows() || string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
        {
            return;
        }
        JourneyDocument saved = await SeedHistoricalJourneyAsync(1, complete: false);
        await new CommanderProfileStore(DataDirectory).SaveActiveJourneyAsync("F123", "Drew", true, saved.FileName);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        string folder = Path.GetDirectoryName(saved.FilePath)!;
        UnixFileMode permissions = File.GetUnixFileMode(folder);
        try
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await model.RefreshAsync();
            Assert.True(model.HasActiveJourney);
            Assert.Contains("Journey history could not be loaded", model.StatusMessage, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(folder, permissions);
        }
    }

    [Fact]
    public async Task AnOlderJourneyStaysVisibleAndCanBeCompletedWithoutItsOriginalJournals()
    {
        JourneyDocument original = await SeedHistoricalJourneyAsync(1, complete: false);
        await new CommanderProfileStore(DataDirectory).SaveActiveJourneyAsync("F123", "Drew", true, original.FileName);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.True(model.HasActiveJourney);
        Assert.Equal(original.FileName, Assert.Single(model.Journeys).Document.FileName);
        Assert.True(model.RequestConcludeCommand.CanExecute(null));
        Assert.Contains("restored from its saved history", model.StatusMessage, StringComparison.Ordinal);
        await model.ConfirmConcludeAsync();
        Assert.False(model.HasActiveJourney);
        Assert.False(Assert.IsType<JourneyListItemViewModel>(model.SelectedJourney).Document.IsActive);
        Assert.Null(
            (await new CommanderProfileStore(DataDirectory).LoadAsync("F123", true)).Data!.ActiveJourneyFileName
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnavailableJourneyDoesNotBlockStartingFromAnEmptyLibrary(bool futureVersion)
    {
        await WriteJournalAsync(
            """
            {"timestamp":"2026-07-01T00:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-07-01T00:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-07-01T00:05:00Z","event":"Location","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}
            """
        );
        string folder = Path.Combine(DataDirectory, "journey", "F123");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "unavailable.json");
        string original = futureVersion ? """{"schemaVersion":999,"startTime":"2026-07-01T00:00:00Z"}""" : "{broken";
        await File.WriteAllTextAsync(path, original);
        var profiles = new CommanderProfileStore(DataDirectory);
        await profiles.SaveActiveJourneyAsync("F123", "Drew", true, "unavailable");
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.True(model.HasUnavailableJourney);
        Assert.False(model.HasActiveJourney);
        Assert.Empty(model.Journeys);
        Assert.True(model.NewJourneyCommand.CanExecute(null));
        Assert.True(model.ClearUnavailableJourneyCommand.CanExecute(null));
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Recovered";
        Assert.True(model.BeginJourneyCommand.CanExecute(null));
        await model.BeginJourneyAsync();
        Assert.False(model.HasUnavailableJourney);
        Assert.True(model.HasActiveJourney, model.StartStatus);
        Assert.Equal("Recovered", model.JourneyName);
        Assert.Equal(
            model.SelectedJourney!.Document.FileName,
            (await profiles.LoadAsync("F123", true)).Data!.ActiveJourneyFileName
        );
        Assert.Equal(original, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task RefreshRetriesInitializationAfterAnUnavailableJourneyIsRepaired()
    {
        JourneyDocument saved = await SeedHistoricalJourneyAsync(1, complete: false);
        string original = await File.ReadAllTextAsync(saved.FilePath);
        await File.WriteAllTextAsync(saved.FilePath, "{broken");
        await new CommanderProfileStore(DataDirectory).SaveActiveJourneyAsync("F123", "Drew", true, saved.FileName);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.True(model.HasUnavailableJourney);
        await File.WriteAllTextAsync(saved.FilePath, original);
        await model.RefreshAsync();
        Assert.False(model.HasUnavailableJourney);
        Assert.True(model.HasActiveJourney);
        Assert.Equal(saved.Name, model.JourneyName);
        Assert.True(model.RequestConcludeCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReadableSavedJourneyCanBeResumedFromTheLibraryAndCompleted(bool unavailableReference)
    {
        JourneyDocument original = await SeedHistoricalJourneyAsync(1, complete: false);
        if (unavailableReference)
        {
            await new CommanderProfileStore(DataDirectory).SaveActiveJourneyAsync("F123", "Drew", true, ".");
        }
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.False(model.HasActiveJourney);
        Assert.Equal(unavailableReference, model.HasUnavailableJourney);
        Assert.Equal("Active", Assert.Single(model.Journeys).State);
        Assert.False(model.NewJourneyCommand.CanExecute(null));
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Another";
        Assert.False(model.BeginJourneyCommand.CanExecute(null));
        Assert.True(model.CanResumeJourney);
        Assert.True(model.ResumeJourneyCommand.CanExecute(null));
        await model.ResumeJourneyAsync();
        Assert.True(model.HasActiveJourney);
        Assert.False(model.HasUnavailableJourney);
        Assert.False(model.CanResumeJourney);
        Assert.False(model.NewJourneyCommand.CanExecute(null));
        Assert.Equal(original.FileName, model.SelectedJourney!.Document.FileName);
        Assert.True(model.RequestConcludeCommand.CanExecute(null));
        await model.ConfirmConcludeAsync();
        Assert.False(model.HasActiveJourney);
        Assert.False(model.CanResumeJourney);
        Assert.True(model.NewJourneyCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStoredNoteCanRetryItsFailedVisitCountWithoutRewritingOrFalselyConflicting(bool switchCommander)
    {
        JourneyDocument document = await SeedHistoricalJourneyAsync(1);
        document = document with
        {
            VisitedSystems = [document.VisitedSystems[0] with { Counts = JourneyCounts.Empty }],
        };
        await new JourneyStore(DataDirectory).SaveAsync(document);
        string held = document.FilePath + ".held";
        bool fault = true;
        var notes = new NoteWriteBoundary(
            new SystemNoteStore(DataDirectory),
            () =>
            {
                if (fault)
                {
                    fault = false;
                    File.Move(document.FilePath, held);
                    Directory.CreateDirectory(document.FilePath);
                }
            }
        );
        JourneyWorkspaceViewModel model = CreateViewModel(noteStore: notes);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.SelectedSystemNotes = "Saved note awaiting its visit count";
        await model.SaveAsync();
        Assert.Contains("not fully saved", model.StatusMessage, StringComparison.Ordinal);
        Assert.False(model.DiscardCommand.CanExecute(null));
        await model.DiscardAsync();
        Assert.True(model.IsDirty);
        Assert.Equal("Saved note awaiting its visit count", (await notes.LoadAsync("F123", "Sol", 42)).Notes);
        Directory.Delete(document.FilePath);
        File.Move(held, document.FilePath);
        if (switchCommander)
        {
            await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
            await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        }
        Assert.True(model.IsDirty);
        await model.SaveAsync();
        Assert.False(model.IsDirty, model.StatusMessage);
        Assert.Equal("Saved note awaiting its visit count", model.SelectedSystemNotes);
        await model.SaveAsync();
        JourneyDocument stored = (await new JourneyStore(DataDirectory).LoadAsync("F123", document.FileName)).Journey!;
        Assert.Equal(1, Assert.Single(stored.VisitedSystems).Counts.Notes);
    }

    internal sealed class NoteWriteBoundary(SystemNoteStore store, Action afterWrite) : ISystemNoteStore
    {
        public Task<SystemNoteLoadResult> LoadAsync(
            string frontierId,
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        ) => store.LoadAsync(frontierId, systemName, systemAddress, cancellationToken);

        public async Task<string> SaveAsync(
            SystemNoteContext context,
            string? notes,
            CancellationToken cancellationToken = default
        )
        {
            string path = await store.SaveAsync(context, notes, cancellationToken);
            afterWrite();
            return path;
        }
    }

    [Fact]
    public async Task ClearingAnUnavailableActiveSelectionKeepsItsHistoryReadErrorVisible()
    {
        JourneyDocument journey = await SeedHistoricalJourneyAsync(1, complete: false);
        await File.WriteAllTextAsync(journey.FilePath, "{broken");
        await new CommanderProfileStore(DataDirectory).SaveActiveJourneyAsync("F123", "Drew", true, journey.FileName);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.ClearUnavailableJourneyAsync();
        Assert.False(model.HasUnavailableJourney);
        Assert.Contains("was cleared", model.StartStatus, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(journey.FilePath), model.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("was cleared", model.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("{broken", await File.ReadAllTextAsync(journey.FilePath));
    }

    [Fact]
    public async Task NewEditsToAReadableJourneyTakePriorityOverAnUnavailableRetainedDraft()
    {
        JourneyDocument missing = await SeedHistoricalJourneyAsync(1);
        JourneyDocument readable = await SeedHistoricalJourneyAsync(2);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.SelectedJourney = model.Journeys.Single(item => item.Document.FileName == missing.FileName);
        model.JourneyDescription = "Older unavailable draft";
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        File.Delete(missing.FilePath);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal(readable.FileName, model.SelectedJourney.Document.FileName);
        model.JourneyDescription = "Newer readable draft";
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal(readable.FileName, model.SelectedJourney.Document.FileName);
        Assert.Equal("Newer readable draft", model.JourneyDescription);
        Assert.True(model.IsDirty);
    }

    [Fact]
    public async Task AReportCannotBeSavedOrPublishPickerStatusThroughAnotherCommander()
    {
        await SeedHistoricalJourneyAsync(1);
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        JourneyHtmlExport report = Assert.IsType<JourneyHtmlExport>(await model.CreateHtmlReportAsync());
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        string status = model.StatusMessage;
        string destination = Path.Combine(temporaryDirectory, "wrong-commander-report");
        await model.SaveHtmlReportAsync(report, destination);
        model.SetExportStatus(report, "Old picker canceled");
        Assert.False(Directory.Exists(destination));
        Assert.Equal(status, model.StatusMessage);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task EditsEnteredDuringANoteLoadKeepTheStoredBaselineAndSelectedVisit()
    {
        JourneyDocument document = await SeedHistoricalJourneyAsync(1);
        JourneySystemVisit sol = document.VisitedSystems[0] with { Counts = JourneyCounts.Empty };
        JourneySystemVisit lave = sol with
        {
            StarSystem = new("Lave", 43, new(1, 2, 3)),
            Arrived = sol.Arrived.AddMinutes(1),
        };
        await new JourneyStore(DataDirectory).SaveAsync(document with { VisitedSystems = [sol, lave] });
        var notes = new SystemNoteStore(DataDirectory);
        await notes.SaveAsync(new("F123", "Drew", "Sol", 42, new(0, 0, 0)), "Stored Sol note");
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Lave", 43);
        bool entered = false;
        model.PropertyChanged += (_, args) =>
        {
            if (
                !entered
                && args.PropertyName == nameof(model.SelectedSystemNotes)
                && model.SelectedSystem?.Name == "Sol"
            )
            {
                entered = true;
                Assert.False(model.CanEditSystemNotes);
                model.SelectedSystemNotes = "New draft";
            }
        };
        model.SelectedSystem = model.VisitedSystems.Single(item => item.Name == "Sol");
        await model.SaveAsync();
        Assert.True(entered);
        Assert.True(model.CanEditSystemNotes);
        Assert.Equal("Stored Sol note" + Environment.NewLine + "New draft", model.SelectedSystemNotes);
        Assert.Equal(
            "Stored Sol note" + Environment.NewLine + "New draft",
            (await notes.LoadAsync("F123", "Sol", 42)).Notes
        );
        JourneyDocument saved = (await new JourneyStore(DataDirectory).LoadAsync("F123", document.FileName)).Journey!;
        Assert.Equal([1, 0], saved.VisitedSystems.Select(visit => visit.Counts.Notes));
    }

    [Fact]
    public async Task SavingNotesDoesNotOverwriteAStoredEditThatWasNeverLoaded()
    {
        await SeedHistoricalJourneyAsync(1);
        var notes = new SystemNoteStore(DataDirectory);
        var context = new SystemNoteContext("F123", "Drew", "Sol", 42, new(0, 0, 0));
        await notes.SaveAsync(context, "Initial");
        JourneyWorkspaceViewModel model = CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        model.SelectedSystemNotes = "Draft";
        await notes.SaveAsync(context, "External edit");
        await model.SaveAsync();
        Assert.Equal("External edit", (await notes.LoadAsync("F123", "Sol", 42)).Notes);
        Assert.Equal("Draft", model.SelectedSystemNotes);
        Assert.Contains("stored system notes changed", model.StatusMessage, StringComparison.Ordinal);
        Assert.True(model.IsDirty);
    }
}
