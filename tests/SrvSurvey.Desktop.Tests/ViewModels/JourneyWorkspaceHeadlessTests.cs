using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Journeys;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class JourneyWorkspaceHeadlessTests : IDisposable
{
    private readonly JourneyWorkspaceViewModelTests fixture = new();

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoteSaveFinishingAfterCommanderSwitchDoesNotRestoreAnAlreadySavedDraft(bool beforeWrite)
    {
        await fixture.SeedHistoricalJourneyAsync(1);
        var notes = new PausedNoteStore(new SystemNoteStore(fixture.DataDirectory), pauseWrite: true);
        JourneyWorkspaceViewModel model = fixture.CreateViewModel(noteStore: notes);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        if (beforeWrite)
        {
            notes.PauseNextRead();
        }
        model.SelectedSystemNotes = "Committed during switch";
        Task save = model.SaveAsync();
        await notes.Entered.Task;
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        notes.Release.SetResult();
        await save;
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);

        Assert.False(model.IsDirty);
        Assert.Equal("Committed during switch", model.SelectedSystemNotes);
        await model.SaveAsync();
        Assert.Equal("Committed during switch", (await notes.LoadAsync("F123", "Sol", 42)).Notes);
        Assert.Equal(2, model.SelectedSystem!.Visit.Counts.Notes);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveReadoutChangesWaitForTheOriginalNoteBaseline(bool switchCommander)
    {
        await fixture.SeedHistoricalJourneyAsync(1);
        var store = new SystemNoteStore(fixture.DataDirectory);
        await store.SaveAsync(new("F123", "Drew", "Sol", 42, new(0, 0, 0)), "Stored baseline");
        var notes = new PausedNoteStore(store, pauseWrite: false);
        JourneyWorkspaceViewModel model = fixture.CreateViewModel(noteStore: notes);
        Task initialize = model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await notes.Entered.Task;
        model.SelectedSystemNotes = "Draft addition";
        if (switchCommander)
        {
            await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        }
        else
        {
            await model.SetPreferencesAsync(true, true);
        }
        notes.Release.SetResult();
        await initialize;
        if (switchCommander)
        {
            await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        }
        await model.SaveAsync();

        Assert.False(model.IsDirty, model.StatusMessage);
        Assert.Equal(
            "Stored baseline" + Environment.NewLine + "Draft addition",
            (await store.LoadAsync("F123", "Sol", 42)).Notes
        );
        Assert.Equal(2, model.SelectedSystem!.Visit.Counts.Notes);
    }

    [AvaloniaFact]
    public async Task PendingNoteCountUsesTheCorrectedVisitAfterCommanderReturn()
    {
        JourneyDocument original = await fixture.SeedHistoricalJourneyAsync(1);
        var store = new JourneyStore(fixture.DataDirectory);
        JourneySystemVisit first = original.VisitedSystems[0] with { Counts = JourneyCounts.Empty };
        JourneySystemVisit redundant = first with { Arrived = first.Arrived.AddMinutes(1) };
        original = original with { VisitedSystems = [first, redundant] };
        await store.SaveAsync(original);
        string held = original.FilePath + ".held";
        var notes = new JourneyWorkspaceViewModelTests.NoteWriteBoundary(
            new SystemNoteStore(fixture.DataDirectory),
            () =>
            {
                File.Move(original.FilePath, held);
                Directory.CreateDirectory(original.FilePath);
            }
        );
        JourneyWorkspaceViewModel model = fixture.CreateViewModel(noteStore: notes);
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        Assert.Equal(redundant.Arrived, model.SelectedSystem!.Visit.Arrived);
        model.SelectedSystemNotes = "Count survives correction";
        await model.SaveAsync();
        Assert.True(model.IsDirty);
        Directory.Delete(original.FilePath);
        File.Move(held, original.FilePath);
        await model.UpdateContextAsync("F456", "Other", true, "Sol", 42);
        await store.SaveAsync(original with { VisitedSystems = [first] });
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.SaveAsync();

        Assert.False(model.IsDirty, model.StatusMessage);
        Assert.Equal(first.Arrived, model.SelectedSystem.Visit.Arrived);
        Assert.Equal(1, model.SelectedSystem.Visit.Counts.Notes);
        Assert.Equal("Count survives correction", (await notes.LoadAsync("F123", "Sol", 42)).Notes);
    }

    [AvaloniaFact]
    public async Task RemovedVisitKeepsUnsavedNotesWithTheirOriginalSystem()
    {
        const string file = "Journal.2026-07-01T000000.01.log";
        const string preamble =
            "{\"timestamp\":\"2026-07-01T00:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n{\"timestamp\":\"2026-07-01T00:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n{\"timestamp\":\"2026-07-01T00:05:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sol\",\"SystemAddress\":42,\"StarPos\":[0,0,0]}\n";
        const string location =
            "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"Location\",\"StarSystem\":\"Sol\",\"SystemAddress\":42,\"StarPos\":[0,0,0]}\n";
        const string arrival =
            "{\"timestamp\":\"2026-07-01T00:06:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sirius\",\"SystemAddress\":44,\"StarPos\":[5,0,0]}\n";
        await fixture.WriteJournalAsync(preamble);
        JourneyWorkspaceViewModel model = fixture.CreateViewModel();
        await model.UpdateContextAsync("F123", "Drew", true, "Sol", 42);
        await model.StartNewJourneyAsync();
        model.NewJourneyName = "Notes correction";
        await model.BeginJourneyAsync();
        await File.AppendAllTextAsync(Path.Combine(fixture.JournalDirectory, file), arrival);
        await model.ApplyJournalEventsAsync(
            (await new JournalDirectoryMonitor(fixture.JournalDirectory, "F123").PollAsync()).JournalEvents
        );
        string partial = Path.Combine(fixture.temporaryDirectory, "partial-location");
        Directory.CreateDirectory(partial);
        await File.WriteAllTextAsync(Path.Combine(partial, file), preamble + location);
        await model.ApplyJournalEventsAsync(
            (await new JournalDirectoryMonitor(partial, "F123").PollAsync()).JournalEvents
        );
        Assert.Equal(3, model.VisitedSystems.Count);
        model.SelectedSystem = model.VisitedSystems.Single(item => item.Name == "Sol" && item.Visit.Departed is null);
        model.SelectedSystemNotes = "Sol draft";
        await WithBoundJourneyAsync(
            model,
            async () =>
            {
                string complete = Path.Combine(fixture.temporaryDirectory, "complete-location");
                Directory.CreateDirectory(complete);
                await File.WriteAllTextAsync(Path.Combine(complete, file), preamble + location + arrival);
                await model.ApplyJournalEventsAsync(
                    (await new JournalDirectoryMonitor(complete, "F123").PollAsync()).JournalEvents
                );

                Assert.Equal(2, model.VisitedSystems.Count);
                Assert.Equal("Sol", model.SelectedSystemName);
                Assert.Equal("Sol draft", model.SelectedSystemNotes);
                Assert.True(model.IsDirty);
                await model.SaveAsync();
                Assert.False(model.IsDirty);
                Assert.Equal(
                    "Sol draft",
                    (await new SystemNoteStore(fixture.DataDirectory).LoadAsync("F123", "Sol", 42)).Notes
                );
                Assert.Equal(
                    string.Empty,
                    (await new SystemNoteStore(fixture.DataDirectory).LoadAsync("F123", "Sirius", 44)).Notes
                );
                Assert.Equal(1, model.VisitedSystems.Single(item => item.Name == "Sol").Visit.Counts.Notes);
                Assert.Equal(0, model.VisitedSystems.Single(item => item.Name == "Sirius").Visit.Counts.Notes);
            }
        );
    }

    private static async Task WithBoundJourneyAsync(JourneyWorkspaceViewModel model, Func<Task> action)
    {
        var view = new JourneysView { DataContext = model };
        var window = new Window
        {
            Content = view,
            Width = 1000,
            Height = 800,
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Assert.Same(model.SelectedSystem, view.FindControl<ListBox>("JourneyVisitList")!.SelectedItem);
            await action();
        }
        finally
        {
            window.Close();
        }
    }

    public void Dispose() => fixture.Dispose();

    private sealed class PausedNoteStore(SystemNoteStore store, bool pauseWrite) : ISystemNoteStore
    {
        private bool paused;
        private bool pauseRead;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void PauseNextRead() => pauseRead = true;

        public async Task<SystemNoteLoadResult> LoadAsync(
            string frontierId,
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        )
        {
            if ((!pauseWrite || pauseRead) && !paused)
            {
                paused = true;
                Entered.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await store.LoadAsync(frontierId, systemName, systemAddress, cancellationToken);
        }

        public async Task<string> SaveAsync(
            SystemNoteContext context,
            string? notes,
            CancellationToken cancellationToken = default
        )
        {
            if (pauseWrite && !paused)
            {
                paused = true;
                Entered.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await store.SaveAsync(context, notes, cancellationToken);
        }
    }
}
