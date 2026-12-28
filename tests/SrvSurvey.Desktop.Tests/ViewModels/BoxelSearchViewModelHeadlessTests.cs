using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;
using static SrvSurvey.Desktop.Tests.JournalEventEnvelopeTestParser;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class BoxelSearchViewModelHeadlessTests : IAsyncLifetime
{
    private readonly BoxelSearchViewModelTests fixture = new();

    public ValueTask InitializeAsync() => fixture.InitializeAsync();

    public ValueTask DisposeAsync() => fixture.DisposeAsync();

    [AvaloniaFact]
    public async Task BothBoundAutoCopyControlsMirrorSelectionInEitherDirection()
    {
        BoxelSearchViewModel viewModel = fixture.CreateViewModel(
            new CommanderProfileStore(fixture.temporaryDirectory),
            new BoxelSearchViewModelTests.StubResolver([])
        );
        await viewModel.LoadProfileAsync("F123", "Drew", true, BoxelSearchSnapshot.Empty);
        viewModel.TopBoxelText = "Col 359 Sector NR-T c4-1";
        viewModel.LowMassCode = "c";
        await viewModel.ActivateAsync();
        var workspaceToggle = new CheckBox();
        var overlayToggle = new CheckBox();
        using IDisposable workspaceBinding = workspaceToggle.Bind(
            ToggleButton.IsCheckedProperty,
            new Binding(nameof(BoxelSearchViewModel.AutoCopy)) { Source = viewModel, Mode = BindingMode.TwoWay }
        );
        using IDisposable overlayBinding = overlayToggle.Bind(
            ToggleButton.IsCheckedProperty,
            new Binding(nameof(BoxelSearchViewModel.AutoCopy)) { Source = viewModel, Mode = BindingMode.TwoWay }
        );

        workspaceToggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        await viewModel.RefreshCurrentAsync();
        Assert.True(workspaceToggle.IsChecked);
        Assert.True(overlayToggle.IsChecked);

        overlayToggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        await viewModel.RefreshCurrentAsync();
        Assert.False(workspaceToggle.IsChecked);
        Assert.False(overlayToggle.IsChecked);
        Assert.False(viewModel.Session.Current.Search.AutoCopy);
    }

    [AvaloniaFact]
    public async Task LastSystemIsGreyedOutUntilTheCommanderChoosesToSetIt()
    {
        await using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(null);
        BoxelSearchViewModel search = main.BoxelSearch;
        await search.LoadProfileAsync("F123", "Drew", true, BoxelSearchSnapshot.Empty);
        search.TopBoxelText = "Col 359 Sector NR-T c4-3";
        search.LowMassCode = "c";
        await search.ActivateAsync();
        string found = search.LastSystemAvailable;
        var view = new BoxelView { DataContext = main };
        var window = new Window { Content = view };
        try
        {
            window.Show();
            TextBox lastSystem = view.FindControl<TextBox>("LastSystemAvailableTextBox")!;
            CheckBox setManually = view.FindControl<CheckBox>("SetLastSystemManuallyCheckBox")!;
            Button apply = view.FindControl<Button>("ApplyLastSystemAvailableButton")!;
            Assert.False(setManually.IsChecked);
            Assert.False(lastSystem.IsEffectivelyEnabled);
            Assert.Equal(found, lastSystem.Text);

            setManually.IsChecked = true;
            Assert.True(lastSystem.IsEffectivelyEnabled);
            lastSystem.Text = "30";
            Assert.True(apply.IsEffectivelyEnabled);

            setManually.IsChecked = false;
            Assert.False(lastSystem.IsEffectivelyEnabled);
            Assert.Equal(found, lastSystem.Text);
            Assert.False(apply.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ChangingStartDateAndBothRulesUsesTheLatestOptionsAndRetainsTheManualRange()
    {
        var profileStore = new CommanderProfileStore(fixture.temporaryDirectory);
        BoxelSearchViewModel viewModel = fixture.CreateViewModel(
            profileStore,
            new BoxelSearchViewModelTests.StubResolver([
                BoxelSearchViewModelTests.Observation("Col 359 Sector NR-T c4-0", 83517084434),
            ])
        );
        await viewModel.LoadProfileAsync("F123", "Drew", true, BoxelSearchSnapshot.Empty);
        viewModel.TopBoxelText = "Col 359 Sector NR-T c4-0";
        viewModel.LowMassCode = "c";
        viewModel.StartedOn = DateTimeOffset.Parse(
            "2026-05-01T00:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        await viewModel.ActivateAsync();
        viewModel.LastSystemAvailable = "30";
        await viewModel.ApplyLastSystemAvailableAsync();
        Assert.False(viewModel.Systems[0].IsComplete);

        viewModel.SkipAlreadyVisited = true;
        viewModel.SkipKnownToSpansh = true;
        viewModel.StartedOn = DateTimeOffset.Parse(
            "2026-07-01T00:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        viewModel.CompleteOnFssAllBodies = true;
        await viewModel.RefreshCurrentAsync();

        Assert.True(viewModel.Systems[0].IsComplete);
        Assert.Equal("30", viewModel.LastSystemAvailable);
        CommanderProfileLoadResult saved = await profileStore.LoadAsync("F123", true);
        Assert.True(saved.Data?.BoxelSearch.SkipAlreadyVisited);
        Assert.True(saved.Data?.BoxelSearch.SkipKnownToSpansh);
        Assert.Equal(viewModel.StartedOn, saved.Data?.BoxelSearch.StartedOn);
        Assert.Equal(BoxelCompletionMode.FssAllBodies, saved.Data?.BoxelSearch.CompletionMode);
    }

    [AvaloniaFact]
    public async Task InterleavedCompletionRuleEditsRetainTheLatestDesiredOptions()
    {
        var profileStore = new BoxelSearchViewModelTests.DelayedProfileStore();
        var session = new BoxelSearchSession(
            profileStore,
            new LegacySystemDataReader(fixture.temporaryDirectory),
            new EmptyBoxelStore(fixture.temporaryDirectory),
            new SavedBoxelSearchStore(fixture.temporaryDirectory),
            new BoxelSearchViewModelTests.StubResolver([])
        );
        fixture.sessions.Add(session);
        var viewModel = new BoxelSearchViewModel(session);
        await viewModel.LoadProfileAsync("F123", "Drew", true, BoxelSearchSnapshot.Empty);
        viewModel.TopBoxelText = "Col 359 Sector NR-T c4-0";
        await viewModel.ActivateAsync();
        profileStore.BlockWrites = true;
        try
        {
            viewModel.SkipAlreadyVisited = true;
            await profileStore.FirstWriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            viewModel.SkipKnownToSpansh = true;
            profileStore.ReleaseFirstWrite.TrySetResult();
            await profileStore.SecondWriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            viewModel.CompleteOnFssAllBodies = true;
            profileStore.ReleaseSecondWrite.TrySetResult();
            await viewModel.RefreshCurrentAsync();

            Assert.True(viewModel.SkipAlreadyVisited);
            Assert.True(viewModel.SkipKnownToSpansh);
            Assert.True(viewModel.CompleteOnFssAllBodies);
            Assert.True(session.Current.Search.Persistence.SkipKnownToSpansh);
        }
        finally
        {
            profileStore.ReleaseFirstWrite.TrySetResult();
            profileStore.ReleaseSecondWrite.TrySetResult();
            viewModel.CancelPendingOperations();
        }
    }

    [AvaloniaFact]
    public async Task EditsDuringProfileSwitchCannotOverwriteTheNewCommandersRules()
    {
        var profileStore = new BoxelSearchViewModelTests.DelayedProfileStore();
        var session = new BoxelSearchSession(
            profileStore,
            new LegacySystemDataReader(fixture.temporaryDirectory),
            new EmptyBoxelStore(fixture.temporaryDirectory),
            new SavedBoxelSearchStore(fixture.temporaryDirectory),
            new BoxelSearchViewModelTests.StubResolver([])
        );
        fixture.sessions.Add(session);
        var viewModel = new BoxelSearchViewModel(session);
        await viewModel.LoadProfileAsync("F123", "Drew", true, BoxelSearchSnapshot.Empty);
        viewModel.TopBoxelText = "Col 359 Sector NR-T c4-0";
        await viewModel.ActivateAsync();
        profileStore.BlockWrites = true;
        try
        {
            viewModel.SkipAlreadyVisited = true;
            await profileStore.FirstWriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task profileSwitch = viewModel.LoadProfileAsync(
                "F456",
                "Other",
                true,
                new BoxelSearchSnapshot
                {
                    Active = true,
                    TopBoxel = BoxelAddress.Parse("Praea Euq IL-P c5-0"),
                    Current = BoxelAddress.Parse("Praea Euq IL-P c5-0"),
                    CurrentCount = 2,
                    StartedOn = new DateTimeOffset(2026, 9, 10, 0, 0, 0, TimeSpan.Zero),
                }
            );
            viewModel.SkipKnownToSpansh = true;
            profileStore.ReleaseFirstWrite.TrySetResult();
            profileStore.ReleaseSecondWrite.TrySetResult();
            await profileSwitch;
            await viewModel.RefreshCurrentAsync();

            Assert.Equal("F456", session.Current.Context.Profile?.FrontierId);
            Assert.False(session.Current.Search.Persistence.SkipAlreadyVisited);
            Assert.False(session.Current.Search.Persistence.SkipKnownToSpansh);
            Assert.False(viewModel.SkipAlreadyVisited);
            Assert.False(viewModel.SkipKnownToSpansh);
        }
        finally
        {
            profileStore.ReleaseFirstWrite.TrySetResult();
            profileStore.ReleaseSecondWrite.TrySetResult();
            viewModel.CancelPendingOperations();
        }
    }

    [AvaloniaFact]
    public async Task CancellingAuditKeepsSurveyStatisticsUpdatesSubscribed()
    {
        using var coordinator = new BoxelSurveyStatsCoordinator(
            new BoxelSurveyStatsStore(fixture.temporaryDirectory),
            TimeSpan.FromHours(1)
        );
        await coordinator.SwitchCommanderAsync("F123");
        BoxelSearchViewModel viewModel = fixture.CreateViewModel(
            new CommanderProfileStore(fixture.temporaryDirectory),
            new BoxelSearchViewModelTests.StubResolver([]),
            surveyStats: coordinator
        );

        await viewModel.CancelAuditAsync();
        await coordinator.ApplyJournalEventsAsync([
            Parse(
                """{"timestamp":"2026-07-10T12:00:00Z","event":"FSDJump","StarSystem":"Praea Euq IL-P c5-0","SystemAddress":2001}"""
            ),
        ]);

        Assert.Contains("Praea Euq IL-P c5-", viewModel.StatsGlanceText, StringComparison.Ordinal);
        Assert.Contains("1 recorded", viewModel.StatsGlanceText, StringComparison.Ordinal);
        Assert.Contains("highest suffix 0", viewModel.StatsGlanceText, StringComparison.Ordinal);
        Assert.DoesNotContain("1 / 1", viewModel.StatsGlanceText, StringComparison.Ordinal);
        viewModel.CancelPendingOperations();
    }
}
