using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.EdAstro;
using SrvSurvey.Core.Edsm;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Inara;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Mining;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Network;
using SrvSurvey.Core.Quests;
using SrvSurvey.Core.Routes;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Settlements;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.ProfileSync;
using SrvSurvey.Desktop.Theming;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class MainWindowViewModelTests
{
    /// <summary>VR calibration edits must use the same commander layout folder as desktop overlay edits.</summary>
    [Fact]
    public async Task CommanderVrCalibrationDoesNotChangeAnotherCommandersSavedLayout()
    {
        using var temp = new ProfileSyncTestRoot();
        AppDataPaths shared = temp.Paths;
        Directory.CreateDirectory(shared.DataDirectory);
        string sharedPlotters = Path.Combine(shared.DataDirectory, "plotters.json");
        const string original = """{"PlotJumpInfo":"left:10, top:20 { s: 10, p: <1, 2, 3>, r: <4, 5, 6>}"}""";
        await File.WriteAllTextAsync(sharedPlotters, original);
        AppDataPaths firstPaths = shared with { SettingsFrontierId = "F123" };
        AppDataPaths secondPaths = shared with { SettingsFrontierId = "F456" };
        CommanderSettingsProfile.Prepare(firstPaths);
        CommanderSettingsProfile.Prepare(secondPaths);
        await using MainWindowViewModel first = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithAppDataPaths(firstPaths)
        );
        Assert.True(first.VrOverlay.BeginAdjustment());
        first.VrOverlay.SelectedOverlayName = "PlotJumpInfo";
        first.VrOverlay.Scale = 25;
        first.VrOverlay.SaveCommand.Execute(null);
        Assert.StartsWith("Saved", first.VrOverlay.StatusMessage, StringComparison.Ordinal);
        await using MainWindowViewModel second = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithAppDataPaths(secondPaths)
        );

        Assert.Equal(10, second.VrOverlay.GetCalibration("PlotJumpInfo")!.Scale);
        Assert.Equal(
            25,
            new VrOverlayCalibrationStore(firstPaths.OverlaySettingsDirectory)
                .Load()
                .Resolve("PlotJumpInfo", null)!
                .Scale
        );
        Assert.Equal(original, await File.ReadAllTextAsync(sharedPlotters));
    }

    /// <summary>Starting another commander must not attach its journal to an instance using the first commander's overlay settings.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommanderInstancesKeepTheirOwnOverlaySettings(bool explicitFirstCommander)
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-commander-overlays-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string firstJournal = Path.Combine(journals, "Journal.2026-10-14T100000.01.log");
            await File.WriteAllTextAsync(
                firstJournal,
                """
                {"event":"Fileheader","Odyssey":true}
                {"event":"Commander","Name":"Scaled Cmdr","FID":"F123"}
                {"event":"LoadGame","Commander":"Scaled Cmdr","FID":"F123"}

                """
            );
            File.SetLastWriteTimeUtc(firstJournal, new DateTime(2026, 10, 14, 10, 0, 0, DateTimeKind.Utc));
            var sharedPaths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            AppDataPaths firstPaths = sharedPaths with
            {
                SettingsFrontierId = CommanderSettingsProfile.FindLatestJournalFrontierId(
                    sharedPaths.SharedUiSettingsPath,
                    journals
                ),
            };
            CommanderSettingsProfile.Prepare(firstPaths);
            await using MainWindowViewModel first = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(firstPaths).WithTargetFrontierId(explicitFirstCommander ? "F123" : null)
            );
            await first.RefreshAsync();
            first.OverlayScale.ScalePercent = 65;
            OverlayExceptionCategoryViewModel firstExceptions = first.OverlayExceptions.ForCategory(
                OverlaySettingsCategory.Exploration
            );
            firstExceptions.Entries.Single(entry => entry.Definition.Id == "python").IsAllowed = false;
            var firstStore = new LegacyOverlayLayoutStore(first.OverlayLayout.SaveDirectory);
            firstStore.Save(
                new Dictionary<string, LegacyOverlayPlacement>
                {
                    ["PlotJumpInfo"] = new(LegacyHorizontalAnchor.Left, 120, LegacyVerticalAnchor.Top, 80, null)
                    {
                        ScaleIndex = OverlayScaleCatalog.GetIndex(55),
                    },
                }
            );

            string secondJournal = Path.Combine(journals, "Journal.2026-10-14T110000.01.log");
            await File.WriteAllTextAsync(
                secondJournal,
                """
                {"event":"Fileheader","Odyssey":true}
                {"event":"Commander","Name":"Normal Cmdr","FID":"F456"}
                {"event":"LoadGame","Commander":"Normal Cmdr","FID":"F456"}

                """
            );
            File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 10, 14, 11, 0, 0, DateTimeKind.Utc));
            AppDataPaths secondPaths = sharedPaths with { SettingsFrontierId = "F456" };
            CommanderSettingsProfile.Prepare(secondPaths);
            await using MainWindowViewModel second = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(secondPaths).WithTargetFrontierId("F456")
            );
            await second.RefreshAsync();
            OverlayExceptionCategoryViewModel secondExceptions = second.OverlayExceptions.ForCategory(
                OverlaySettingsCategory.Exploration
            );
            Assert.True(secondExceptions.Allows("python"));
            secondExceptions.Entries.Single(entry => entry.Definition.Id == "anaconda").IsAllowed = false;
            second.OverlayScale.ScalePercent = 10;
            second.OverlayScale.ScalePercent = 0;
            second.OverlayLayout.Overlays.Single(overlay => overlay.Name == "PlotJumpInfo").HorizontalOffset = 450;
            second.OverlayLayout.SaveCommand.Execute(null);
            await first.RefreshAsync();

            Assert.Equal("F123", first.FrontierId);
            Assert.Equal("F456", second.FrontierId);
            Assert.Equal(65, first.OverlayScale.ScalePercent);
            Assert.Equal(0, second.OverlayScale.ScalePercent);
            Assert.False(firstExceptions.Allows("python"));
            Assert.True(firstExceptions.Allows("anaconda"));
            Assert.True(secondExceptions.Allows("python"));
            Assert.False(secondExceptions.Allows("anaconda"));
            Assert.Equal(
                OverlayScaleCatalog.GetIndex(65),
                new OverlayScaleSettingsStore(firstPaths.UiSettingsPath).Load().Index
            );
            Assert.Equal(
                OverlayScaleCatalog.BaselineIndex,
                new OverlayScaleSettingsStore(secondPaths.UiSettingsPath).Load().Index
            );
            Assert.Equal(120, firstStore.Load().Placements["PlotJumpInfo"].HorizontalOffset);
            Assert.Equal(OverlayScaleCatalog.GetIndex(55), firstStore.Load().Placements["PlotJumpInfo"].ScaleIndex);
            var secondStore = new LegacyOverlayLayoutStore(second.OverlayLayout.SaveDirectory);
            Assert.Equal(450, secondStore.Load().Placements["PlotJumpInfo"].HorizontalOffset);
            Assert.Null(secondStore.Load().Placements["PlotJumpInfo"].ScaleIndex);

            await first.DisposeAsync();
            await second.DisposeAsync();

            await using MainWindowViewModel reopenedFirst = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(firstPaths)
            );
            await reopenedFirst.RefreshAsync();
            await using MainWindowViewModel reopenedSecond = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(secondPaths)
            );
            await reopenedSecond.RefreshAsync();
            Assert.Equal("F123", reopenedFirst.FrontierId);
            Assert.Equal("F456", reopenedSecond.FrontierId);
            Assert.Equal(65, reopenedFirst.OverlayScale.ScalePercent);
            Assert.Equal(0, reopenedSecond.OverlayScale.ScalePercent);
            Assert.False(
                reopenedFirst.OverlayExceptions.ForCategory(OverlaySettingsCategory.Exploration).Allows("python")
            );
            Assert.True(
                reopenedFirst.OverlayExceptions.ForCategory(OverlaySettingsCategory.Exploration).Allows("anaconda")
            );
            Assert.True(
                reopenedSecond.OverlayExceptions.ForCategory(OverlaySettingsCategory.Exploration).Allows("python")
            );
            Assert.False(
                reopenedSecond.OverlayExceptions.ForCategory(OverlaySettingsCategory.Exploration).Allows("anaconda")
            );
            Assert.Equal(
                120,
                reopenedFirst.OverlayLayout.Overlays.Single(overlay => overlay.Name == "PlotJumpInfo").HorizontalOffset
            );
            Assert.Equal(
                450,
                reopenedSecond.OverlayLayout.Overlays.Single(overlay => overlay.Name == "PlotJumpInfo").HorizontalOffset
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>Automatic mode requests a commander switch when a different commander connects, while deferring for multi-client conflicts.</summary>
    [Fact]
    public async Task AutomaticModeRequestsCommanderSwitchAfterLogoutWhileHonoringMultiCommanderGuards()
    {
        using var temp = new ProfileSyncTestRoot();
        string journals = temp.Path("data", "journals");
        Directory.CreateDirectory(journals);
        string firstJournal = Path.Combine(journals, "Journal.2026-11-23T060157.01.log");
        await File.WriteAllTextAsync(
            firstJournal,
            """
            {"event":"Fileheader","part":1,"Odyssey":true}
            {"event":"Commander","Name":"First Cmdr","FID":"F13228986"}
            {"event":"LoadGame","Commander":"First Cmdr","FID":"F13228986"}

            """
        );
        File.SetLastWriteTimeUtc(firstJournal, new DateTime(2026, 11, 23, 6, 1, 57, DateTimeKind.Utc));
        AppDataPaths firstPaths = temp.Paths with { SettingsFrontierId = "F13228986" };
        CommanderSettingsProfile.Prepare(firstPaths);
        var switcher = new MutableGameWindowSwitcher { AvailableWindowCount = 1 };
        List<string> requestedSwitches = [];
        await using MainWindowViewModel first = MainWindowViewModelTestBuilder.Create(
            journals,
            builder =>
                builder
                    .WithAppDataPaths(firstPaths)
                    .WithGameWindowSwitcher(switcher)
                    .WithAllowAutomaticCommanderSwitch(true)
        );
        first.AutomaticCommanderSwitchRequested += requestedSwitches.Add;

        await first.RefreshAsync();
        Assert.Equal("F13228986", first.FrontierId);
        Assert.Empty(requestedSwitches);

        // Menu-only journal must not switch before the new commander logs in.
        string secondJournal = Path.Combine(journals, "Journal.2026-11-23T073400.01.log");
        await File.WriteAllTextAsync(secondJournal, "{\"event\":\"Fileheader\",\"part\":1,\"Odyssey\":true}\n");
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 0, DateTimeKind.Utc));
        await first.RefreshAsync();
        Assert.Empty(requestedSwitches);

        // Second commander connects while two Elite windows are open -> deferred.
        switcher.AvailableWindowCount = 2;
        await File.AppendAllTextAsync(
            secondJournal,
            """
            {"event":"Commander","Name":"Second Cmdr","FID":"F14004033"}
            {"event":"LoadGame","Commander":"Second Cmdr","FID":"F14004033"}

            """
        );
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 15, DateTimeKind.Utc));
        await first.RefreshAsync();
        Assert.Empty(requestedSwitches);

        // If the second Elite client crashes without writing Shutdown, dropping back to one window must NOT switch to the stale journal.
        switcher.AvailableWindowCount = 1;
        await first.RefreshAsync();
        Assert.Empty(requestedSwitches);

        // Fresh activity on secondJournal proves the second commander is live, yet another SrvSurvey instance owning F14004033 still blocks stealing it.
        await File.AppendAllTextAsync(secondJournal, "{\"event\":\"Music\",\"MusicTrack\":\"MainMenu\"}\n");
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 16, DateTimeKind.Utc));
        AppDataPaths secondPaths = temp.Paths with { SettingsFrontierId = "F14004033" };
        CommanderSettingsProfile.Prepare(secondPaths);
        await using (
            MainWindowViewModel second = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(secondPaths).WithTargetFrontierId("F14004033")
            )
        )
        {
            await first.RefreshAsync();
            Assert.Empty(requestedSwitches);
        }

        // An active Google Drive / profile-sync operation defers automatic switching until it completes.
        await File.AppendAllTextAsync(secondJournal, "{\"event\":\"Music\",\"MusicTrack\":\"NoTrack\"}\n");
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 17, DateTimeKind.Utc));
        var syncStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task syncOperation = first.ProfileSync.FileOperationAsync(async () =>
        {
            syncStarted.TrySetResult();
            await releaseSync.Task;
        });
        await syncStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(first.ProfileSync.IsBusy);
        await first.RefreshAsync();
        Assert.Empty(requestedSwitches);
        releaseSync.TrySetResult();
        await syncOperation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(first.ProfileSync.IsBusy);

        // A closed second commander journal (ending with Shutdown) must not steal focus from the active commander.
        string closedSecondJournal = Path.Combine(journals, "Journal.2026-11-23T073405.01.log");
        await File.WriteAllTextAsync(
            closedSecondJournal,
            """
            {"event":"Fileheader","part":1,"Odyssey":true}
            {"event":"Commander","Name":"Second Cmdr","FID":"F14004033"}
            {"event":"LoadGame","Commander":"Second Cmdr","FID":"F14004033"}
            {"event":"Shutdown"}

            """
        );
        File.SetLastWriteTimeUtc(closedSecondJournal, new DateTime(2026, 11, 23, 7, 34, 18, DateTimeKind.Utc));
        await first.RefreshAsync();
        Assert.Empty(requestedSwitches);

        // Re-activate second commander without Shutdown, then verify VR calibration defers automatic switching.
        await File.AppendAllTextAsync(secondJournal, "{\"event\":\"Location\",\"StarSystem\":\"Sol\"}\n");
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 20, DateTimeKind.Utc));
        Assert.True(first.VrOverlay.BeginAdjustment());
        Assert.True(first.VrOverlay.IsAdjusting);
        await first.RefreshAsync();
        Assert.Empty(requestedSwitches);
        first.VrOverlay.CancelCommand.Execute(null);
        Assert.False(first.VrOverlay.IsAdjusting);

        // Once F14004033 is unowned, idle, not calibrating VR, and only one client runs, automatic switching reserves it exclusively so a racing peer cannot claim it too.
        AppDataPaths thirdPaths = temp.Paths with
        {
            SettingsFrontierId = "F99999999",
        };
        CommanderSettingsProfile.Prepare(thirdPaths);
        List<string> competingSwitches = [];
        await using MainWindowViewModel competing = MainWindowViewModelTestBuilder.Create(
            journals,
            builder =>
                builder
                    .WithAppDataPaths(thirdPaths)
                    .WithTargetFrontierId("F99999999")
                    .WithGameWindowSwitcher(switcher)
                    .WithAllowAutomaticCommanderSwitch(true)
        );
        competing.AutomaticCommanderSwitchRequested += competingSwitches.Add;

        await first.RefreshAsync();
        Assert.Equal(["F14004033"], requestedSwitches);
        await competing.RefreshAsync();
        Assert.Empty(competingSwitches);
        await first.RefreshAsync();
        Assert.Single(requestedSwitches);
    }

    /// <summary>When window enumeration is unavailable (e.g., native Wayland), process counts still block multi-client or unverified switches.</summary>
    [Fact]
    public async Task AutomaticModeProtectsConcurrentClientsWhenWindowEnumerationIsUnavailable()
    {
        using var temp = new ProfileSyncTestRoot();
        string journals = temp.Path("data", "journals");
        Directory.CreateDirectory(journals);
        string firstJournal = Path.Combine(journals, "Journal.2026-11-23T060157.01.log");
        await File.WriteAllTextAsync(
            firstJournal,
            """
            {"event":"Commander","Name":"First Cmdr","FID":"F13228986"}
            {"event":"LoadGame","Commander":"First Cmdr","FID":"F13228986"}

            """
        );
        File.SetLastWriteTimeUtc(firstJournal, new DateTime(2026, 11, 23, 6, 1, 57, DateTimeKind.Utc));
        AppDataPaths firstPaths = temp.Paths with { SettingsFrontierId = "F13228986" };
        CommanderSettingsProfile.Prepare(firstPaths);
        var processDetector = new MutableEliteProcessDetector { ProcessCount = 2 };
        List<string> requestedSwitches = [];
        await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            journals,
            builder =>
                builder
                    .WithAppDataPaths(firstPaths)
                    .WithGameWindowSwitcher(new UnavailableGameWindowSwitcher())
                    .WithEliteGameProcessDetector(processDetector)
                    .WithAllowAutomaticCommanderSwitch(true)
        );
        viewModel.AutomaticCommanderSwitchRequested += requestedSwitches.Add;

        await viewModel.RefreshAsync();
        Assert.False(viewModel.CommanderInstances.IsGameWindowEnumerationAvailable);

        string secondJournal = Path.Combine(journals, "Journal.2026-11-23T073400.01.log");
        await File.WriteAllTextAsync(
            secondJournal,
            """
            {"event":"Commander","Name":"Second Cmdr","FID":"F14004033"}
            {"event":"LoadGame","Commander":"Second Cmdr","FID":"F14004033"}

            """
        );
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 15, DateTimeKind.Utc));

        // Two Elite processes block switching even though window enumeration reports 0.
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);

        // Unavailable process count also fails closed when window enumeration is unavailable.
        processDetector.ProcessCount = null;
        await File.AppendAllTextAsync(secondJournal, "{\"event\":\"Location\",\"StarSystem\":\"Sol\"}\n");
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 20, DateTimeKind.Utc));
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);

        // Once verified single client is running and fresh activity arrives, automatic switching succeeds.
        processDetector.ProcessCount = 1;
        await File.AppendAllTextAsync(secondJournal, "{\"event\":\"Music\",\"MusicTrack\":\"Exploration\"}\n");
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 25, DateTimeKind.Utc));
        await viewModel.RefreshAsync();
        Assert.Equal(["F14004033"], requestedSwitches);
    }

    private sealed class MutableEliteProcessDetector : IEliteGameProcessDetector
    {
        public int? ProcessCount { get; set; } = 1;

        public bool IsRunning() => ProcessCount is > 0;

        public int? TryGetRunningProcessCount() => ProcessCount;
    }

    /// <summary>A retained restart ignores pre-existing newer journals from another commander until new activity occurs, and fresh startups adopt the first commander.</summary>
    [Fact]
    public async Task AutomaticModeRetainedRestartWaitsForNewActivityAndFreshStartupAdoptsFirstCommander()
    {
        using var temp = new ProfileSyncTestRoot();
        string journals = temp.Path("data", "journals");
        Directory.CreateDirectory(journals);
        string firstJournal = Path.Combine(journals, "Journal.2026-11-23T060157.01.log");
        await File.WriteAllTextAsync(
            firstJournal,
            "{\"event\":\"Commander\",\"Name\":\"First\",\"FID\":\"F13228986\"}\n"
        );
        File.SetLastWriteTimeUtc(firstJournal, new DateTime(2026, 11, 23, 6, 1, 57, DateTimeKind.Utc));
        string preExistingOther = Path.Combine(journals, "Journal.2026-11-23T070000.01.log");
        await File.WriteAllTextAsync(
            preExistingOther,
            "{\"event\":\"Commander\",\"Name\":\"Other\",\"FID\":\"F14004033\"}\n"
        );
        File.SetLastWriteTimeUtc(preExistingOther, new DateTime(2026, 11, 23, 7, 0, 0, DateTimeKind.Utc));

        AppDataPaths retainedPaths = temp.Paths with { SettingsFrontierId = "F13228986" };
        CommanderSettingsProfile.Prepare(retainedPaths);
        List<string> retainedSwitches = [];
        await using (
            MainWindowViewModel retained = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(retainedPaths)
                        .WithGameWindowSwitcher(new MutableGameWindowSwitcher { AvailableWindowCount = 1 })
                        .WithAllowAutomaticCommanderSwitch(true, suppressInitialOtherCommanderSwitch: true)
            )
        )
        {
            retained.AutomaticCommanderSwitchRequested += retainedSwitches.Add;
            await retained.RefreshAsync();
            await retained.RefreshAsync();
            Assert.Empty(retainedSwitches);

            await File.AppendAllTextAsync(
                preExistingOther,
                "{\"event\":\"LoadGame\",\"Commander\":\"Other\",\"FID\":\"F14004033\"}\n"
            );
            File.SetLastWriteTimeUtc(preExistingOther, new DateTime(2026, 11, 23, 7, 1, 0, DateTimeKind.Utc));
            await retained.RefreshAsync();
            Assert.Equal(["F14004033"], retainedSwitches);
        }

        // Fresh startup with no journals yet adopts the first identified commander when it arrives.
        string emptyJournals = temp.Path("data", "empty-journals");
        Directory.CreateDirectory(emptyJournals);
        List<string> freshSwitches = [];
        await using MainWindowViewModel fresh = MainWindowViewModelTestBuilder.Create(
            emptyJournals,
            builder =>
                builder
                    .WithAppDataPaths(temp.Paths)
                    .WithGameWindowSwitcher(new MutableGameWindowSwitcher { AvailableWindowCount = 1 })
                    .WithAllowAutomaticCommanderSwitch(true)
        );
        fresh.AutomaticCommanderSwitchRequested += freshSwitches.Add;
        await fresh.RefreshAsync();
        Assert.Empty(freshSwitches);

        await File.WriteAllTextAsync(
            Path.Combine(emptyJournals, "Journal.2026-11-23T080000.01.log"),
            "{\"event\":\"Commander\",\"Name\":\"New\",\"FID\":\"F999\"}\n"
                + "{\"event\":\"LoadGame\",\"Commander\":\"New\",\"FID\":\"F999\"}\n"
        );
        await fresh.RefreshAsync();
        Assert.Equal(["F999"], freshSwitches);
    }

    /// <summary>An unbound instance must hold exclusive commander ownership before projecting commander-scoped mutations, and retain blocked batches until ownership is acquired.</summary>
    [Fact]
    public async Task UnboundInstanceRequiresCommanderOwnershipBeforeWritingAndRetainsBlockedBatches()
    {
        using var temp = new ProfileSyncTestRoot();
        string journals = temp.Path("data", "journals");
        Directory.CreateDirectory(journals);
        var profileStore = new CommanderProfileStore(temp.Paths.DataDirectory);

        // 1. Unbound Automatic mode must neither mutate F14004033's profile nor switch while another instance owns F14004033.
        List<string> switches = [];
        await using (
            MainWindowViewModel autoUnbound = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(temp.Paths)
                        .WithGameWindowSwitcher(new MutableGameWindowSwitcher { AvailableWindowCount = 1 })
                        .WithAllowAutomaticCommanderSwitch(true)
            )
        )
        {
            autoUnbound.AutomaticCommanderSwitchRequested += switches.Add;
            await autoUnbound.RefreshAsync();

            using SrvSurvey.Desktop.Platform.CommanderClaimLease? otherOwner =
                SrvSurvey.Desktop.Platform.CommanderClaimRegistry.TryAcquire(temp.Paths.CacheDirectory, "F14004033");
            Assert.NotNull(otherOwner);

            string journal = Path.Combine(journals, "Journal.2026-11-23T080000.01.log");
            await File.WriteAllTextAsync(
                journal,
                """
                {"timestamp":"2026-11-23T08:00:00Z","event":"Fileheader","part":1,"Odyssey":true}
                {"timestamp":"2026-11-23T08:00:01Z","event":"Commander","Name":"Blocked","FID":"F14004033"}
                {"timestamp":"2026-11-23T08:00:02Z","event":"LoadGame","Commander":"Blocked","FID":"F14004033"}
                {"timestamp":"2026-11-23T08:00:03Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Sol","SystemAddress":10477373803}
                {"timestamp":"2026-11-23T08:00:04Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":10477373803,"JumpDist":25.0}

                """
            );
            await autoUnbound.RefreshAsync();
            Assert.Empty(switches);
            Assert.False((await profileStore.LoadAsync("F14004033", isOdyssey: true)).Exists);

            // Subsequent appends without repeating Commander must remain blocked while another instance holds the claim.
            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-11-23T08:01:03Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Achenar","SystemAddress":10477373804}
                {"timestamp":"2026-11-23T08:01:04Z","event":"FSDJump","StarSystem":"Achenar","SystemAddress":10477373804,"JumpDist":15.0}

                """
            );
            await autoUnbound.RefreshAsync();
            Assert.Empty(switches);
            Assert.False((await profileStore.LoadAsync("F14004033", isOdyssey: true)).Exists);
            // A peer claim alone must never mark an unconfirmed journal file as historical in the local baseline.
            Assert.False(autoUnbound.CurrentJournalBaseline?.FileLengths.ContainsKey(journal) ?? false);
        }

        // 2. Unbound non-switching instance retains blocked batches and replays them once the other instance releases the claim.
        string standaloneJournals = temp.Path("data", "standalone-journals");
        Directory.CreateDirectory(standaloneJournals);
        await using MainWindowViewModel standalone = MainWindowViewModelTestBuilder.Create(
            standaloneJournals,
            builder => builder.WithAppDataPaths(temp.Paths)
        );
        await standalone.RefreshAsync();

        string standaloneJournal = Path.Combine(standaloneJournals, "Journal.2026-11-23T090000.01.log");
        using (
            SrvSurvey.Desktop.Platform.CommanderClaimLease? otherOwner =
                SrvSurvey.Desktop.Platform.CommanderClaimRegistry.TryAcquire(temp.Paths.CacheDirectory, "F14004033")
        )
        {
            Assert.NotNull(otherOwner);
            await File.WriteAllTextAsync(
                standaloneJournal,
                """
                {"timestamp":"2026-11-23T09:00:00Z","event":"Fileheader","part":1,"Odyssey":true}
                {"timestamp":"2026-11-23T09:00:01Z","event":"Commander","Name":"Retained","FID":"F14004033"}
                {"timestamp":"2026-11-23T09:00:02Z","event":"LoadGame","Commander":"Retained","FID":"F14004033"}
                {"timestamp":"2026-11-23T09:00:03Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Sol","SystemAddress":10477373803}
                {"timestamp":"2026-11-23T09:00:04Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":10477373803,"JumpDist":25.0}

                """
            );
            await standalone.RefreshAsync();
            Assert.False((await profileStore.LoadAsync("F14004033", isOdyssey: true)).Exists);

            await File.AppendAllTextAsync(
                standaloneJournal,
                """
                {"timestamp":"2026-11-23T09:01:03Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Achenar","SystemAddress":10477373804}
                {"timestamp":"2026-11-23T09:01:04Z","event":"FSDJump","StarSystem":"Achenar","SystemAddress":10477373804,"JumpDist":15.0}

                """
            );
            await standalone.RefreshAsync();
            Assert.False((await profileStore.LoadAsync("F14004033", isOdyssey: true)).Exists);
        }

        // Once the other instance releases F14004033, the next poll claims ownership and projects all retained batches cleanly.
        await standalone.RefreshAsync();
        CommanderProfileLoadResult reloaded = await profileStore.LoadAsync("F14004033", isOdyssey: true);
        Assert.True(reloaded.Exists);
        Assert.Equal(2, reloaded.Data!.Exploration.JumpCount);
        Assert.Equal(40.0, reloaded.Data.Exploration.DistanceTravelled, 4);
    }

    /// <summary>A failed exploration or exobiology save blocks confirmed checkpoint advancement across idle polls until a retry succeeds.</summary>
    [Fact]
    public async Task FailedProfileSaveBlocksCheckpointAdvancementUntilRetrySucceeds()
    {
        using var temp = new ProfileSyncTestRoot();
        string journals = temp.Path("data", "journals");
        Directory.CreateDirectory(journals);
        string journal = Path.Combine(journals, "Journal.2026-11-23T060157.01.log");
        await File.WriteAllTextAsync(
            journal,
            """
            {"timestamp":"2026-11-23T06:01:57Z","event":"Fileheader","part":1,"Odyssey":true}
            {"timestamp":"2026-11-23T06:01:58Z","event":"Commander","Name":"Checkpoint Cmdr","FID":"F13228986"}
            {"timestamp":"2026-11-23T06:01:59Z","event":"LoadGame","Commander":"Checkpoint Cmdr","FID":"F13228986"}
            {"timestamp":"2026-11-23T06:02:00Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Sol","SystemAddress":10477373803}
            {"timestamp":"2026-11-23T06:02:01Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":10477373803,"JumpDist":12.5}

            """
        );
        AppDataPaths paths = temp.Paths with { SettingsFrontierId = "F13228986" };
        CommanderSettingsProfile.Prepare(paths);
        var profileStore = new CommanderProfileStore(paths.DataDirectory);
        string profilePath = profileStore.GetProfilePath("F13228986", isOdyssey: true);

        await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            journals,
            builder =>
                builder
                    .WithAppDataPaths(paths)
                    .WithTargetFrontierId("F13228986")
                    .WithAllowAutomaticCommanderSwitch(true)
        );

        await viewModel.RefreshAsync();
        Assert.True(viewModel.CanProceedWithAutomaticCommanderSwitch());
        long confirmedInitialOffset = new FileInfo(journal).Length;
        Assert.Equal(confirmedInitialOffset, viewModel.CurrentJournalCheckpoint?.ByteOffset);
        Assert.Equal(
            confirmedInitialOffset,
            CommanderJournalCheckpointStore.TryLoad(paths.CacheDirectory, "F13228986")[journal]
        );

        // Block writes to the commander profile file across both the failing poll and a subsequent idle poll.
        File.Delete(profilePath);
        Directory.CreateDirectory(profilePath);
        try
        {
            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-11-23T06:03:00Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Achenar","SystemAddress":10477373804}
                {"timestamp":"2026-11-23T06:03:01Z","event":"FSDJump","StarSystem":"Achenar","SystemAddress":10477373804,"JumpDist":17.5}

                """
            );
            long updatedLength = new FileInfo(journal).Length;
            Assert.True(updatedLength > confirmedInitialOffset);

            await viewModel.RefreshAsync();
            Assert.Contains(
                "could not be saved",
                viewModel.ExplorationStatusMessage,
                StringComparison.OrdinalIgnoreCase
            );
            Assert.False(viewModel.CanProceedWithAutomaticCommanderSwitch());
            Assert.Equal(confirmedInitialOffset, viewModel.CurrentJournalCheckpoint?.ByteOffset);
            Assert.Equal(
                confirmedInitialOffset,
                CommanderJournalCheckpointStore.TryLoad(paths.CacheDirectory, "F13228986")[journal]
            );

            // An idle poll while saves are still blocked must neither drop the pending save nor advance the checkpoint.
            await viewModel.RefreshAsync();
            Assert.False(viewModel.CanProceedWithAutomaticCommanderSwitch());
            Assert.Equal(confirmedInitialOffset, viewModel.CurrentJournalCheckpoint?.ByteOffset);
            Assert.Equal(
                confirmedInitialOffset,
                CommanderJournalCheckpointStore.TryLoad(paths.CacheDirectory, "F13228986")[journal]
            );

            // Once profile writes can succeed again, the next idle poll retries the save, advances the checkpoint, and re-enables switching.
            Directory.Delete(profilePath);
            await viewModel.RefreshAsync();
            Assert.True(viewModel.CanProceedWithAutomaticCommanderSwitch());
            Assert.Equal(updatedLength, viewModel.CurrentJournalCheckpoint?.ByteOffset);
            Assert.Equal(
                updatedLength,
                CommanderJournalCheckpointStore.TryLoad(paths.CacheDirectory, "F13228986")[journal]
            );
            CommanderProfileLoadResult saved = await profileStore.LoadAsync("F13228986", isOdyssey: true);
            Assert.True(saved.Exists);
            Assert.Equal(2, saved.Data!.Exploration.JumpCount);
            Assert.Equal(30.0, saved.Data.Exploration.DistanceTravelled, 4);
        }
        finally
        {
            if (Directory.Exists(profilePath))
            {
                Directory.Delete(profilePath, recursive: true);
            }
        }
    }

    /// <summary>When shutdown cancels a journal poll during projection after draining persistence, the confirmed checkpoint advances so resuming later does not double-count totals.</summary>
    [Fact]
    public async Task CancelledMonitorPollPersistsCheckpointAfterDrainingExplorationTotals()
    {
        using var temp = new ProfileSyncTestRoot();
        string journals = temp.Path("data", "journals");
        Directory.CreateDirectory(journals);
        string journal = Path.Combine(journals, "Journal.2026-11-23T060157.01.log");
        await File.WriteAllTextAsync(
            journal,
            """
            {"timestamp":"2026-11-23T06:01:57Z","event":"Fileheader","part":1,"Odyssey":true}
            {"timestamp":"2026-11-23T06:01:58Z","event":"Commander","Name":"Checkpoint Cmdr","FID":"F13228986"}
            {"timestamp":"2026-11-23T06:01:59Z","event":"LoadGame","Commander":"Checkpoint Cmdr","FID":"F13228986"}
            {"timestamp":"2026-11-23T06:02:00Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Sol","SystemAddress":10477373803}
            {"timestamp":"2026-11-23T06:02:01Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":10477373803,"JumpDist":12.5}

            """
        );
        AppDataPaths paths = temp.Paths with { SettingsFrontierId = "F13228986" };
        CommanderSettingsProfile.Prepare(paths);
        var profileStore = new CommanderProfileStore(paths.DataDirectory);

        using var cancellation = new CancellationTokenSource();
        bool cancelOnPublication = false;
        var eddn = new RecordingEddnPublisher(() =>
        {
            if (cancelOnPublication)
            {
                cancellation.Cancel();
            }
        });

        long updatedLength;
        await using (
            MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithTargetFrontierId("F13228986")
                        .WithEddnPublisher(eddn)
                        .WithAllowAutomaticCommanderSwitch(true)
            )
        )
        {
            await viewModel.RefreshAsync();
            long initialLength = new FileInfo(journal).Length;
            Assert.Equal(initialLength, viewModel.CurrentJournalCheckpoint?.ByteOffset);

            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-11-23T06:03:00Z","event":"StartJump","JumpType":"Hyperspace","StarSystem":"Achenar","SystemAddress":10477373804}
                {"timestamp":"2026-11-23T06:03:01Z","event":"FSDJump","StarSystem":"Achenar","SystemAddress":10477373804,"JumpDist":17.5}

                """
            );
            updatedLength = new FileInfo(journal).Length;
            Assert.True(updatedLength > initialLength);

            cancelOnPublication = true;
            cancellation.CancelAfter(TimeSpan.FromSeconds(15));
            await viewModel.MonitorAsync(TimeSpan.FromMilliseconds(25), cancellation.Token);

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(updatedLength, viewModel.CurrentJournalCheckpoint?.ByteOffset);
            Assert.Equal(
                updatedLength,
                CommanderJournalCheckpointStore.TryLoad(paths.CacheDirectory, "F13228986")[journal]
            );
        }

        CommanderProfileLoadResult savedAfterCancel = await profileStore.LoadAsync("F13228986", isOdyssey: true);
        Assert.True(savedAfterCancel.Exists);
        Assert.Equal(2, savedAfterCancel.Data!.Exploration.JumpCount);
        Assert.Equal(30.0, savedAfterCancel.Data.Exploration.DistanceTravelled, 4);

        // Resuming the commander later from the persisted checkpoint (as happens after switching to another commander and back) must not double-count the saved jump.
        IReadOnlyDictionary<string, long> persistedCheckpoints = CommanderJournalCheckpointStore.TryLoad(
            paths.CacheDirectory,
            "F13228986"
        );
        await using MainWindowViewModel resumed = MainWindowViewModelTestBuilder.Create(
            journals,
            builder =>
                builder
                    .WithAppDataPaths(paths)
                    .WithTargetFrontierId("F13228986")
                    .WithCommanderSwitchJournalResume(new JournalSwitchResume(ConfirmedOffsets: persistedCheckpoints))
        );
        await resumed.RefreshAsync();
        CommanderProfileLoadResult savedAfterResume = await profileStore.LoadAsync("F13228986", isOdyssey: true);
        Assert.True(savedAfterResume.Exists);
        Assert.Equal(2, savedAfterResume.Data!.Exploration.JumpCount);
        Assert.Equal(30.0, savedAfterResume.Data.Exploration.DistanceTravelled, 4);
    }

    /// <summary>Automatic commander switching defers while Journey or other workspace editors have unsaved edits or while a release update is installing.</summary>
    [Fact]
    public async Task AutomaticCommanderSwitchDefersForUnsavedWorkspaceEditsAndActiveUpdateInstall()
    {
        using var temp = new ProfileSyncTestRoot();
        string journals = temp.Path("data", "journals");
        Directory.CreateDirectory(journals);
        string firstJournal = Path.Combine(journals, "Journal.2026-11-23T060157.01.log");
        await File.WriteAllTextAsync(
            firstJournal,
            """
            {"timestamp":"2026-11-23T06:01:57Z","event":"Fileheader","part":1,"Odyssey":true}
            {"timestamp":"2026-11-23T06:01:58Z","event":"Commander","Name":"Probe","FID":"F13228986"}
            {"timestamp":"2026-11-23T06:01:59Z","event":"LoadGame","Commander":"Probe","FID":"F13228986"}
            {"timestamp":"2026-11-23T06:02:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":42,"StarPos":[0,0,0]}

            """
        );
        File.SetLastWriteTimeUtc(firstJournal, new DateTime(2026, 11, 23, 6, 2, 0, DateTimeKind.Utc));
        AppDataPaths firstPaths = temp.Paths with { SettingsFrontierId = "F13228986" };
        CommanderSettingsProfile.Prepare(firstPaths);
        var colonizationSettings = new ColonizationSettingsStore(firstPaths.UiSettingsPath);
        colonizationSettings.SaveEnabled(true);
        colonizationSettings.SaveShipCargoPublishingEnabled(true);
        await new CommanderProfileStore(firstPaths.DataDirectory).SaveRavenColonialApiKeyAsync(
            "F13228986",
            "Probe",
            true,
            "test-raven-key"
        );
        using var ravenHandler = new StartupRavenCargoHandler { ServeLinkedCarrier = true };
        using var ravenNetwork = new HttpClient(ravenHandler);
        var eddn = new RecordingEddnPublisher();

        List<string> requestedSwitches = [];
        await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            journals,
            builder =>
                builder
                    .WithAppDataPaths(firstPaths)
                    .WithExternalNetworkClient(ravenNetwork)
                    .WithEddnPublisher(eddn)
                    .WithGameWindowSwitcher(new MutableGameWindowSwitcher { AvailableWindowCount = 1 })
                    .WithAllowAutomaticCommanderSwitch(true)
        );
        viewModel.AutomaticCommanderSwitchRequested += requestedSwitches.Add;
        await viewModel.RefreshAsync();

        // Direct construction for an already-claimed commander must fail closed instead of ignoring the failed claim.
        Assert.Throws<InvalidOperationException>(() =>
            MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(firstPaths).WithTargetFrontierId("F13228986")
            )
        );

        // Start a journey and leave unsaved edits (Journey.IsDirty == true).
        await viewModel.Journey.StartNewJourneyAsync();
        viewModel.Journey.UsePreviousStart = true;
        viewModel.Journey.NewJourneyName = "Unsaved expedition";
        viewModel.Journey.StartSystemQuery = "Sol";
        await viewModel.Journey.FindStartAsync();
        await viewModel.Journey.BeginJourneyAsync();
        viewModel.Journey.JourneyDescription = "Draft description not yet saved";
        Assert.True(viewModel.Journey.IsDirty);

        string secondJournal = Path.Combine(journals, "Journal.2026-11-23T073400.01.log");
        await File.WriteAllTextAsync(
            secondJournal,
            """
            {"timestamp":"2026-11-23T07:34:00Z","event":"Fileheader","part":1,"Odyssey":true}
            {"timestamp":"2026-11-23T07:34:01Z","event":"Commander","Name":"Second Cmdr","FID":"F14004033"}
            {"timestamp":"2026-11-23T07:34:02Z","event":"LoadGame","Commander":"Second Cmdr","FID":"F14004033"}

            """
        );
        File.SetLastWriteTimeUtc(secondJournal, new DateTime(2026, 11, 23, 7, 34, 2, DateTimeKind.Utc));

        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        Assert.Equal("Draft description not yet saved", viewModel.Journey.JourneyDescription);

        // Save Journey, then verify unsaved SystemNotes also defers switching.
        await viewModel.Journey.SaveAsync();
        Assert.False(viewModel.Journey.IsDirty);
        Assert.True(await viewModel.SystemNotes.LoadCurrentAsync());
        viewModel.SystemNotes.Notes = "Unsaved system note";
        Assert.True(viewModel.SystemNotes.IsDirty);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        Assert.True(await viewModel.SystemNotes.SaveAsync());
        Assert.False(viewModel.SystemNotes.IsDirty);

        // Unsaved Colonization project visibility edits must also defer switching until saved.
        Assert.True(viewModel.Colonization.HasProjects);
        viewModel.Colonization.Projects[0].IsShown = false;
        Assert.True(viewModel.Colonization.HasUnsavedProjectVisibility);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        await viewModel.Colonization.SaveProjectVisibilityAsync();
        Assert.False(viewModel.Colonization.HasUnsavedProjectVisibility);
        Assert.Equal(("test-raven-key", Convert.ToBase64String("Probe"u8)), ravenHandler.HiddenProjectsSignature);

        // Unsaved Colonization System Editor site edits must also defer switching until cleared or published.
        await viewModel.Colonization.SystemEditor.LoadAsync();
        viewModel.Colonization.SystemEditor.NewSiteName = "Unsaved Draft Outpost";
        viewModel.Colonization.SystemEditor.AddSiteCommand.Execute(null);
        Assert.True(viewModel.Colonization.SystemEditor.HasLocalChanges);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        await viewModel.Colonization.SystemEditor.LoadAsync();
        Assert.False(viewModel.Colonization.SystemEditor.HasLocalChanges);

        // Unsaved Colonization Nexus Editor drafts must also defer switching until closed or saved.
        using (
            ColonizationNexusEditorViewModel nexusEditor = viewModel.Colonization.Nexus.CreateEditor([], edit: false)
        )
        {
            Assert.False(viewModel.Colonization.Nexus.HasActiveEditorWork);
            nexusEditor.Name = "Unsaved Nexus Draft";
            Assert.True(viewModel.Colonization.Nexus.HasActiveEditorWork);
            await viewModel.RefreshAsync();
            Assert.Empty(requestedSwitches);
        }
        Assert.False(viewModel.Colonization.Nexus.HasActiveEditorWork);

        // Unsaved Colonization Carrier Manifest editor changes must also defer switching until closed or saved.
        using (ColonizationCarrierManifestViewModel manifestEditor = viewModel.Colonization.CreateCarrierManifest())
        {
            await manifestEditor.InitializeAsync();
            Assert.True(manifestEditor.HasCarrier);
            Assert.False(viewModel.Colonization.HasActiveCarrierManifestWork);
            manifestEditor.SystemName = "Achenar";
            Assert.True(viewModel.Colonization.HasActiveCarrierManifestWork);
            await viewModel.RefreshAsync();
            Assert.Empty(requestedSwitches);
            manifestEditor.SystemName = "Sol";
            Assert.False(viewModel.Colonization.HasActiveCarrierManifestWork);
            manifestEditor.ToggleTextCommand.Execute(null);
            Assert.True(viewModel.Colonization.HasActiveCarrierManifestWork);
            await viewModel.RefreshAsync();
            Assert.Empty(requestedSwitches);
        }
        Assert.False(viewModel.Colonization.HasActiveCarrierManifestWork);

        // Unsaved Discord carrier announcement changes must also defer switching until saved or discarded.
        viewModel.DiscordCarrierAnnouncements.WebhookUrl = "https://discord.com/api/webhooks/123/unsaved";
        Assert.True(viewModel.DiscordCarrierAnnouncements.HasChanges);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        viewModel.DiscordCarrierAnnouncements.WebhookUrl = string.Empty;
        Assert.False(viewModel.DiscordCarrierAnnouncements.HasChanges);

        // Unsaved bookmark drafts (new or editing an existing bookmark) must also defer switching until saved or cleared.
        Assert.False(viewModel.Bookmarks.HasUnsavedChanges);
        viewModel.Bookmarks.System = "Sol";
        viewModel.Bookmarks.Notes = "Unsaved bookmark draft";
        Assert.True(viewModel.Bookmarks.HasUnsavedChanges);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        viewModel.Bookmarks.SaveCommand.Execute(null);
        Assert.False(viewModel.Bookmarks.HasUnsavedChanges);
        viewModel.Bookmarks.Notes = "Edited selected bookmark draft";
        Assert.True(viewModel.Bookmarks.HasUnsavedChanges);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        viewModel.Bookmarks.NewCommand.Execute(null);
        Assert.False(viewModel.Bookmarks.HasUnsavedChanges);

        // Route notes still being typed in the open route notes dialog must defer switching until saved or cancelled.
        viewModel.Route.NotesCommand.Execute(null);
        Assert.True(viewModel.Route.IsNotesVisible);
        Assert.False(viewModel.Route.HasPendingNotesDraft);
        viewModel.Route.NotesDraft = "Route notes still being typed";
        Assert.True(viewModel.Route.HasPendingNotesDraft);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        await viewModel.Route.SaveNotesAsync();
        Assert.False(viewModel.Route.IsNotesVisible);
        Assert.False(viewModel.Route.HasPendingNotesDraft);
        Assert.True(viewModel.Route.HasNotesChanges);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        viewModel.Route.NotesCommand.Execute(null);
        viewModel.Route.NotesDraft = string.Empty;
        Assert.True(viewModel.Route.HasPendingNotesDraft);
        await viewModel.Route.SaveNotesAsync();
        Assert.False(viewModel.Route.HasPendingNotesDraft);
        Assert.False(viewModel.Route.HasNotesChanges);

        // Route Manager notes and rename dialog drafts must also defer switching until saved or cancelled.
        var routeStore = new FollowRouteStore(firstPaths.DataDirectory);
        await routeStore.SaveAsAsync(
            (await routeStore.CreateNewAsync("F13228986")) with
            {
                Hops =
                [
                    new FollowRouteHop("Sol", 42, null, null, false, false),
                    new FollowRouteHop("Achenar", 43, null, null, false, false),
                ],
                Notes = "Saved manager note",
            },
            "SavedRoute"
        );
        await viewModel.RouteManager.RefreshAsync();
        RouteManagerItemViewModel savedRouteItem = Assert.Single(viewModel.RouteManager.Routes);
        savedRouteItem.EditNotesCommand.Execute(null);
        Assert.True(viewModel.RouteManager.IsNotesVisible);
        Assert.False(viewModel.RouteManager.HasPendingDialogDraft);
        viewModel.RouteManager.NotesDraft = "Edited manager note draft";
        Assert.True(viewModel.RouteManager.HasPendingDialogDraft);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        viewModel.RouteManager.NotesDraft = string.Empty;
        Assert.True(viewModel.RouteManager.HasPendingDialogDraft);
        viewModel.RouteManager.CancelDialogCommand.Execute(null);
        Assert.False(viewModel.RouteManager.HasPendingDialogDraft);

        savedRouteItem.RenameCommand.Execute(null);
        Assert.True(viewModel.RouteManager.IsRenameVisible);
        Assert.False(viewModel.RouteManager.HasPendingDialogDraft);
        viewModel.RouteManager.RenameDraft = "RenamedRouteDraft";
        Assert.True(viewModel.RouteManager.HasPendingDialogDraft);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        viewModel.RouteManager.CancelDialogCommand.Execute(null);
        Assert.False(viewModel.RouteManager.HasPendingDialogDraft);

        // When Commander B writes Cargo.json in the same folder while Commander A's journal lacks Shutdown and switching is deferred,
        // Commander A's cargo must NOT be replaced with Commander B's cargo or published to Raven under Commander A,
        // while a verified final Scan written to Commander A's own journal MUST still publish with AllowSharedData disabled.
        viewModel.Journey.JourneyDescription = "Holding switch during same-folder cargo check";
        await File.AppendAllTextAsync(
            firstJournal,
            "{\"timestamp\":\"2026-11-23T07:33:55Z\",\"event\":\"Scan\",\"BodyName\":\"Sol 1\",\"BodyID\":1,\"StarSystem\":\"Sol\",\"SystemAddress\":42}\n"
        );
        File.SetLastWriteTimeUtc(firstJournal, new DateTime(2026, 11, 23, 7, 33, 55, DateTimeKind.Utc));
        await File.WriteAllTextAsync(
            Path.Combine(journals, "Cargo.json"),
            """{"timestamp":"2026-11-23T07:34:05Z","event":"Cargo","Vessel":"Ship","Count":50,"Inventory":[{"Name":"steel","Name_Localised":"Steel","Count":50,"Stolen":0}]}"""
        );
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        Assert.Empty(ravenHandler.Ships);
        EddnCall finalScanCall = Assert.Single(eddn.Calls, call => call.Events.Any(entry => entry.EventName == "Scan"));
        Assert.True(finalScanCall.AllowPublishing);
        Assert.False(finalScanCall.AllowSharedData);
        await viewModel.Journey.SaveAsync();
        Assert.False(viewModel.Journey.IsDirty);

        // If Elite restarts into a newer menu-only journal while a dirty draft blocked switching to B, clearing the draft must NOT switch to stale B.
        viewModel.Journey.JourneyDescription = "Holding switch while menu-only starts";
        Assert.True(viewModel.Journey.IsDirty);
        string menuOnlyJournal = Path.Combine(journals, "Journal.2026-11-23T073500.01.log");
        await File.WriteAllTextAsync(
            menuOnlyJournal,
            "{\"timestamp\":\"2026-11-23T07:35:00Z\",\"event\":\"Fileheader\",\"part\":1,\"Odyssey\":true}\n"
        );
        File.SetLastWriteTimeUtc(menuOnlyJournal, new DateTime(2026, 11, 23, 7, 35, 0, DateTimeKind.Utc));
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);
        await viewModel.Journey.SaveAsync();
        Assert.False(viewModel.Journey.IsDirty);
        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);

        // Remove the menu-only journal so B becomes newest again for the final active-install and switch-proceeds assertions.
        File.Delete(menuOnlyJournal);

        // Active guarded update installation must also block automatic switching until it completes.
        var installStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInstall = new TaskCompletionSource<SrvSurvey.Desktop.Platform.ReleaseInstallationWorkflowResult>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        viewModel.ReleaseUpdates.ConfigureInstallationWorkflow(
            new GatedReleaseInstallationWorkflow(installStarted, releaseInstall.Task)
        );
        var package = new SrvSurvey.Core.Updates.CrossPlatformReleasePackage(
            "linux-x64",
            "SrvSurvey.tar.gz",
            "tar.gz",
            1024,
            new string('a', 64),
            new Uri("https://example.invalid/SrvSurvey.tar.gz")
        );
        Assert.True(
            viewModel.ReleaseUpdates.TryRestoreSessionState(
                new ReleaseUpdateSessionState(
                    HasCompletedCheck: true,
                    UseDevelopmentReleases: viewModel.ReleaseUpdates.UseDevelopmentReleases,
                    LatestVersion: "2.2.0.0",
                    StatusMessage: "Update available.",
                    IsUpdateAvailable: true,
                    ReleaseUri: new Uri("https://example.invalid/releases"),
                    ReleasePackage: package,
                    ReleaseVersion: SrvSurvey.Core.Updates.ReleaseVersion.Parse("2.2.0.0"),
                    ReleaseNotes: "Notes",
                    DismissedReleaseVersion: null,
                    PreviousInstallationOutcomeMessage: null,
                    HasAttemptedCheck: true
                )
            )
        );
        viewModel.ReleaseUpdates.InstallConfirmed = true;
        Task installing = viewModel.ReleaseUpdates.InstallAsync();
        await installStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(viewModel.ReleaseUpdates.IsInstalling);

        await viewModel.RefreshAsync();
        Assert.Empty(requestedSwitches);

        releaseInstall.SetResult(
            new SrvSurvey.Desktop.Platform.ReleaseInstallationWorkflowResult(
                SrvSurvey.Desktop.Platform.ReleaseInstallationWorkflowStatus.Cancelled,
                SrvSurvey.Desktop.Platform.ReleaseInstallationWorkflowStage.Downloading,
                SrvSurvey.Desktop.Platform.ReleaseInstallationCleanupStatus.Succeeded
            )
        );
        await installing;
        Assert.False(viewModel.ReleaseUpdates.IsInstalling);

        // Once all unsaved editors are saved and installation finishes, automatic switching proceeds.
        await viewModel.RefreshAsync();
        Assert.Equal(["F14004033"], requestedSwitches);
    }

    private sealed class GatedReleaseInstallationWorkflow(
        TaskCompletionSource started,
        Task<SrvSurvey.Desktop.Platform.ReleaseInstallationWorkflowResult> resultTask
    ) : SrvSurvey.Desktop.Platform.IReleaseInstallationWorkflow
    {
        public SrvSurvey.Desktop.Platform.ReleaseInstallationCapability Capability { get; } =
            new(SrvSurvey.Desktop.Platform.ReleaseInstallationCapabilityStatus.Supported);

        public SrvSurvey.Desktop.Platform.ReleaseInstallationCapability RefreshCapability() => Capability;

        public Task<SrvSurvey.Desktop.Platform.ReleaseInstallationWorkflowResult> ExecuteAsync(
            SrvSurvey.Desktop.Platform.ReleaseInstallationRequest request,
            IProgress<SrvSurvey.Desktop.Platform.ReleaseInstallationWorkflowProgress>? progress = null,
            CancellationToken cancellationToken = default
        )
        {
            started.TrySetResult();
            return resultTask;
        }
    }

    /// <summary>Startup publishes only the current Cargo.json snapshot, honoring opt-in, ownership, and cancellation.</summary>
    [Theory]
    [InlineData(true, 1, true, false, true)]
    [InlineData(true, 1, true, false, false)]
    [InlineData(false, 1, true, false, true)]
    [InlineData(true, 2, true, false, true)]
    [InlineData(true, 1, false, false, true)]
    [InlineData(true, 1, true, true, true)]
    public async Task BootstrapPublishesCurrentShipCargoWithoutReplayingHistoricalWrites(
        bool optedIn,
        int gameWindowCount,
        bool hasCurrentCargo,
        bool cancelBeforeCargo,
        bool sessionStarted
    )
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-bootstrap-raven-cargo-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string loadGame = sessionStarted
                ? """{"timestamp":"2026-10-07T12:00:01.500Z","event":"LoadGame","Commander":"Probe","FID":"F123","Ship":"anaconda","Odyssey":true}"""
                : string.Empty;
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-10-07T120000.01.log"),
                $$"""
                {"timestamp":"2026-10-07T12:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-10-07T12:00:01Z","event":"Commander","Name":"Probe","FID":"F123"}
                {{loadGame}}
                {"timestamp":"2026-10-07T12:00:02Z","event":"Loadout","Ship":"anaconda","ShipName":"Hauler","CargoCapacity":64}
                {"timestamp":"2026-10-07T12:00:03Z","event":"ColonisationContribution","MarketID":10,"Contributions":[{"Name":"$steel_name;","Amount":1}]}
                {"timestamp":"2026-10-07T12:00:04Z","event":"Cargo","Vessel":"Ship","Count":1,"Inventory":[{"Name":"steel","Count":1,"Stolen":0}]}

                """
            );
            string cargoPath = Path.Combine(journals, CargoFileReader.FileName);
            if (hasCurrentCargo)
            {
                await File.WriteAllTextAsync(
                    cargoPath,
                    """{"timestamp":"2026-10-07T12:00:05Z","event":"Cargo","Vessel":"Ship","Count":7,"Inventory":[{"Name":"steel","Count":7,"Stolen":0}]}"""
                );
            }
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            var settings = new ColonizationSettingsStore(paths.UiSettingsPath);
            settings.SaveEnabled(true);
            settings.SaveShipCargoPublishingEnabled(optedIn);
            await new CommanderProfileStore(paths.DataDirectory).SaveRavenColonialApiKeyAsync(
                "F123",
                "Probe",
                true,
                "test-raven-key"
            );
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var handler = new StartupRavenCargoHandler();
            if (cancelBeforeCargo)
            {
                handler.OnWorkspaceRead = cancellation.Cancel;
            }
            using var network = new HttpClient(handler);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithExternalNetworkClient(network)
                        .WithGameWindowSwitcher(
                            new MutableGameWindowSwitcher { AvailableWindowCount = gameWindowCount }
                        )
            );

            if (cancelBeforeCargo)
            {
                await viewModel.MonitorAsync(cancellationToken: cancellation.Token);
                Assert.True(cancellation.IsCancellationRequested);
            }
            else
            {
                await viewModel.RefreshAsync();
            }

            Assert.True(viewModel.Colonization.HasStoredRavenApiKey);
            Assert.True(viewModel.Colonization.HasProjects);
            bool shouldPublish =
                optedIn && sessionStarted && gameWindowCount == 1 && hasCurrentCargo && !cancelBeforeCargo;
            Assert.Equal(shouldPublish ? 1 : 0, handler.Ships.Count);
            if (!shouldPublish)
            {
                Assert.Empty(handler.Mutations);
                return;
            }
            ColonizationCurrentShip ship = Assert.Single(handler.Ships);
            Assert.Equal("Probe", ship.CommanderName);
            Assert.Equal("anaconda", ship.Type);
            Assert.Equal("Hauler", ship.Name);
            Assert.Equal(64, ship.MaximumCargo);
            Assert.Equal(7, Assert.Single(ship.Cargo).Value);
            Assert.Equal(["/api/cmdr/currentShip"], handler.Mutations);

            await viewModel.RefreshAsync();
            Assert.Single(handler.Ships);
            await File.WriteAllTextAsync(
                cargoPath,
                """{"timestamp":"2026-10-07T12:01:00Z","event":"Cargo","Vessel":"Ship","Count":9,"Inventory":[{"Name":"steel","Count":9,"Stolen":0}]}"""
            );
            await viewModel.RefreshAsync();

            Assert.Equal(2, handler.Ships.Count);
            Assert.Equal(9, handler.Ships[1].Cargo["steel"]);
            Assert.All(handler.Mutations, path => Assert.Equal("/api/cmdr/currentShip", path));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class StartupRavenCargoHandler : HttpMessageHandler
    {
        public List<ColonizationCurrentShip> Ships { get; } = [];

        public List<string> Mutations { get; } = [];

        public (string Key, string Commander)? HiddenProjectsSignature { get; private set; }

        public Action? OnWorkspaceRead { get; set; }

        public bool ServeLinkedCarrier { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get && path.StartsWith("/api/", StringComparison.Ordinal))
            {
                Mutations.Add(path);
            }
            if (request.Method == HttpMethod.Post && path == "/api/cmdr/Probe/hiddenIDs")
            {
                HiddenProjectsSignature = (
                    Assert.Single(request.Headers.GetValues("rcc-key")),
                    Assert.Single(request.Headers.GetValues("rcc-cmdr0"))
                );
            }
            if (request.Method == HttpMethod.Post && path == "/api/cmdr/currentShip")
            {
                Ships.Add((await request.Content!.ReadFromJsonAsync<ColonizationCurrentShip>(cancellationToken))!);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            string? payload = path switch
            {
                "/api/cmdr/Probe/active" =>
                    """[{"buildId":"build-1","buildType":"no_truss","buildName":"Port","marketId":10,"systemAddress":42,"maxNeed":100,"sumNeed":100,"commodities":{"steel":100}}]""",
                "/api/cmdr/Probe/hiddenIDs" => "[]",
                "/api/cmdr/Probe/fc/all" => ServeLinkedCarrier
                    ? """[{"marketId":3700000001,"name":"TEST-01","displayName":"Test Carrier","owner":"Probe","systemName":"Sol","cargo":{"steel":10}}]"""
                    : "[]",
                "/api/fc/3700000001" when ServeLinkedCarrier =>
                    """{"marketId":3700000001,"name":"TEST-01","displayName":"Test Carrier","owner":"Probe","systemName":"Sol","cargo":{"steel":10}}""",
                "/api/cmdr/Probe/primary" => "null",
                "/api/v2/system/42" =>
                    """{"id64":42,"name":"Sol","architect":"Probe","rev":1,"sites":[],"bodies":[{"num":0,"name":"Sol","type":"Star","subType":"G"}]}""",
                _ => null,
            };
            if (payload is null)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            if (path == "/api/cmdr/Probe/active")
            {
                OnWorkspaceRead?.Invoke();
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    /// <summary>Checks startup history never starts a mining survey, even before a commander profile exists.</summary>
    [Fact]
    public async Task FirstCommanderBootstrapDoesNotExecuteOldMiningSurveyCommand()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-bootstrap-mining-command-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journal = Path.Combine(journals, "Journal.2026-10-03T090000.01.log");
            await File.WriteAllTextAsync(
                journal,
                """
                {"timestamp":"2026-10-03T14:00:00Z","event":"Commander","Name":"Probe","FID":"F123"}
                {"timestamp":"2026-10-03T14:00:01Z","event":"Location","StarSystem":"Test System","SystemAddress":42,"StarPos":[1,2,3],"Body":"Test System 1","BodyID":7,"BodyType":"Planet"}
                {"timestamp":"2026-10-03T14:00:02Z","event":"Scan","SystemAddress":42,"BodyName":"Test System 1","BodyID":7,"PlanetClass":"Rocky body","Landable":true,"Radius":1000}
                {"timestamp":"2026-10-03T14:00:03Z","event":"SendText","Message":".mining survey"}

                """
            );
            await WriteSurfaceStatusAsync(Path.Combine(journals, StatusFileReader.FileName), 1, 2);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithTargetFrontierId("F123")
            );

            await viewModel.RefreshAsync();

            Assert.False(viewModel.MineMap.ShouldShowSurveyGuideOverlay);
            Assert.False(File.Exists(Path.Combine(paths.DataDirectory, "surface-mining-survey-progress.json")));
            await File.AppendAllTextAsync(
                journal,
                "{\"timestamp\":\"2026-10-03T14:05:00Z\",\"event\":\"SendText\",\"Message\":\".mining survey\"}\n"
            );
            await viewModel.RefreshAsync();

            Assert.True(viewModel.MineMap.ShouldShowSurveyGuideOverlay);
            Assert.EndsWith("BORDER", viewModel.MineMap.SurveyGuideTitle, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SecondaryCommanderListsIncludeJournalOnlyProfiles()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-journal-commanders-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-09-12T120000.01.log"),
                """
                {"timestamp":"2026-09-12T12:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-09-12T12:00:01Z","event":"Commander","Name":"Epic Commander","FID":"F456"}

                """
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profiles"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.JournalPostProcessor.RefreshCommandersAsync();
            await viewModel.VisitedStarsCache.RefreshAsync();

            Assert.Contains(viewModel.JournalPostProcessor.Commanders, commander => commander.FrontierId == "F456");
            Assert.Contains(viewModel.VisitedStarsCache.Commanders, commander => commander.FrontierId == "F456");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SurfaceMiningSettingsOwnRhinoOverlayAndShareInputBindings()
    {
        using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")
        );
        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "mining");
        Assert.True(viewModel.IsMiningSelected);
        Assert.True(viewModel.IsActivitiesNavigationExpanded);
        IReadOnlyList<OverlayPanelVisibilityEntryViewModel> panels = viewModel.OverlayPanelVisibility.ForCategory(
            OverlaySettingsCategory.Mining
        );
        Assert.Equal(5, panels.Count);
        Assert.Contains(panels, item => item.PlotterName == "PlotMiningSession");
        Assert.Contains(panels, item => item.PlotterName == "PlotMiningMissions");
        Assert.Contains(panels, item => item.PlotterName == "PlotMiningNotifications");
        Assert.Contains(panels, item => item.PlotterName == "PlotMiningCargo");
        Assert.Contains(panels, item => item.PlotterName == "PlotMiningReference");
        Assert.DoesNotContain(panels, item => item.PlotterName == "PlotMiningWarning");
        Assert.DoesNotContain(panels, item => item.PlotterName == "PlotSurfaceMining");
        IReadOnlyList<OverlayPanelVisibilityEntryViewModel> surfacePanels =
            viewModel.OverlayPanelVisibility.ForCategory(OverlaySettingsCategory.MineMap);
        Assert.Equal(4, surfacePanels.Count);
        Assert.Contains(surfacePanels, item => item.PlotterName == "PlotMiningWarning");
        Assert.Contains(surfacePanels, item => item.PlotterName == "PlotSurfaceMiningSurvey");
        OverlayPanelVisibilityEntryViewModel panel = Assert.Single(
            surfacePanels,
            item => item.PlotterName == "PlotSurfaceMining"
        );
        Assert.Equal("PlotSurfaceMining", panel.PlotterName);
        Assert.Same(
            viewModel.InputSettings.Bindings.Single(binding =>
                binding.Definition.OverlayPlotterName == "PlotSurfaceMining"
            ),
            panel.Shortcut
        );
        Assert.Equal(6, viewModel.InputSettings.MiningBindings.Count);
        foreach (InputBindingViewModel binding in viewModel.InputSettings.MiningBindings)
        {
            Assert.Same(
                viewModel.InputSettings.Bindings.Single(candidate =>
                    candidate.Definition.Action == binding.Definition.Action
                ),
                binding
            );
        }

        await viewModel.ShowProfileAsync();
        Assert.False(viewModel.IsMiningSelected);
    }

    [Fact]
    public void NavigationContainsEveryImplementedSurface()
    {
        using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")
        );

        Assert.Equal(19, viewModel.NavigationItems.Count);
        Assert.Equal(
            [
                "Overview",
                "Fleet Carrier",
                "Firegroups",
                "Exploration",
                "Exobiology",
                "Travel",
                "Journeys",
                "Boxel",
                "Search",
                "Bookmarks",
                "Mining",
                "Surface Mining",
                "Guardian",
                "Quests",
                "Colonization",
                "Diagnostics",
                "Settings",
                "Theme",
                "Guides",
            ],
            viewModel.NavigationItems.Select(item => item.Label)
        );
        Assert.Equal(
            [
                "firegroups",
                "exploration",
                "exobiology",
                "travel",
                "boxel",
                "mining",
                "mine-map",
                "guardian",
                "quests",
                "colonisation",
            ],
            viewModel.NavigationItems.Where(item => item.HasOverlaySettings).Select(item => item.Key)
        );
        Assert.DoesNotContain(viewModel.NavigationItems, item => item.Key == "search" && item.HasOverlaySettings);
        Assert.DoesNotContain(typeof(NavigationItemViewModel).GetProperties(), property => property.Name == "Glyph");
        Assert.True(viewModel.IsOverviewSelected);
        Assert.Equal(
            ["Overview", "Fleet Carrier", "Firegroups"],
            viewModel.OverviewNavigationItems.Select(item => item.Label)
        );
        Assert.Equal(
            ["Exploration", "Exobiology", "Boxel"],
            viewModel.SurveyNavigationItems.Select(item => item.Label)
        );
        Assert.Equal(
            ["Travel", "Journeys", "Search", "Bookmarks"],
            viewModel.NavigationWorkspaceItems.Select(item => item.Label)
        );
        Assert.Equal(
            ["Mining", "Surface Mining", "Guardian", "Quests", "Colonization"],
            viewModel.ActivityNavigationItems.Select(item => item.Label)
        );
        Assert.Equal(
            ["Settings", "Theme", "Guides", "Diagnostics"],
            viewModel.UtilityNavigationItems.Select(item => item.Label)
        );
        Assert.False(viewModel.IsSurveyNavigationExpanded);
        Assert.False(viewModel.IsNavigationNavigationExpanded);
        Assert.False(viewModel.IsActivitiesNavigationExpanded);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "exobiology");

        Assert.True(viewModel.IsExobiologySelected);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "travel");

        Assert.True(viewModel.IsTravelSelected);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "boxel");

        Assert.True(viewModel.IsBoxelSelected);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "search");

        Assert.True(viewModel.IsSearchSelected);
        Assert.False(viewModel.IsSurveyNavigationExpanded);
        Assert.True(viewModel.IsNavigationNavigationExpanded);
        Assert.False(viewModel.IsActivitiesNavigationExpanded);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "guardian");

        Assert.True(viewModel.IsGuardianSelected);
        Assert.False(viewModel.IsSurveyNavigationExpanded);
        Assert.False(viewModel.IsNavigationNavigationExpanded);
        Assert.True(viewModel.IsActivitiesNavigationExpanded);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "quests");

        Assert.True(viewModel.IsQuestsSelected);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "colonisation");

        Assert.True(viewModel.IsColonizationSelected);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "theme");

        Assert.True(viewModel.IsThemeSelected);

        viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "guides");

        Assert.True(viewModel.IsGuidesSelected);
        Assert.True(viewModel.IsActivitiesNavigationExpanded);
    }

    [Fact]
    public void OpeningSharedSurfaceMiningBookmarkLoadsItsSurveyWorkspace()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-surface-bookmark-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            var id = Guid.NewGuid();
            var map = new MineMapSurvey
            {
                Id = id,
                FrontierId = "F123",
                SystemName = "Wille",
                SystemAddress = 42,
                SystemPosition = new GalacticCoordinate(1, 2, 3),
                BodyId = 2,
                BodyName = "Wille 2 d",
                BodyType = "Rocky body",
                LocationSignal = 4,
                LocationRadiusMeters = 6_380,
                PlanetRadiusMeters = 855_573,
                Center = new SurfaceCoordinate(1, 2),
            };
            new BookmarkCatalog(paths.DataDirectory).Save(
                new GalacticBookmark
                {
                    Id = id,
                    System = map.SystemName,
                    Body = map.BodyName,
                    Position = map.SystemPosition,
                    CategoryAssignments = [BookmarkCategoryCatalog.SurfaceMining],
                    SurfaceMiningMap = map,
                }
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                null,
                builder => builder.WithAppDataPaths(paths)
            );
            viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "bookmarks");
            viewModel.Bookmarks.Selected = Assert.Single(
                viewModel.Bookmarks.Items,
                bookmark => bookmark.IsSurfaceMiningMap
            );

            Assert.True(viewModel.Bookmarks.OpenSelectedSurfaceMiningMap());

            Assert.True(viewModel.IsMineMapSelected);
            Assert.Equal(1, viewModel.MineMap.SelectedTab);
            Assert.Equal(viewModel.Bookmarks.Selected.Id, viewModel.MineMap.ActiveSurvey?.Id);

            viewModel.SelectedNavigation = viewModel.NavigationItems.Single(item => item.Key == "bookmarks");
            Assert.True(viewModel.Bookmarks.OpenSelectedSurfaceMiningMap());
            Assert.True(viewModel.IsMineMapSelected);
            Assert.Equal(1, viewModel.MineMap.SelectedTab);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void NavigationAccordionIsExclusiveAndCanCollapseWithoutChevrons()
    {
        using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")
        );

        viewModel.ToggleNavigationGroup("navigation");

        Assert.False(viewModel.IsSurveyNavigationExpanded);
        Assert.True(viewModel.IsNavigationNavigationExpanded);
        Assert.False(viewModel.IsActivitiesNavigationExpanded);

        viewModel.ToggleNavigationGroup("navigation");

        Assert.False(viewModel.IsSurveyNavigationExpanded);
        Assert.False(viewModel.IsNavigationNavigationExpanded);
        Assert.False(viewModel.IsActivitiesNavigationExpanded);

        viewModel.ToggleNavigationGroup("activities");

        Assert.False(viewModel.IsSurveyNavigationExpanded);
        Assert.False(viewModel.IsNavigationNavigationExpanded);
        Assert.True(viewModel.IsActivitiesNavigationExpanded);
    }

    [Fact]
    public void ThemeGalleryContainsEveryRavenTheme()
    {
        using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")
        );

        Assert.Equal(6, viewModel.ThemeOptions.Count);
        Assert.Contains(viewModel.ThemeOptions, option => option.Definition.Key == "monochrome-dark");
        Assert.Equal("Blue (dark)", viewModel.SelectedThemeName);
        Assert.False(viewModel.IsMonochromeTheme);

        viewModel.ThemeOptions.Single(option => option.Definition.Key == "monochrome-dark").SelectCommand.Execute(null);

        Assert.Equal("Monochrome (dark)", viewModel.SelectedThemeName);
        Assert.True(viewModel.IsMonochromeTheme);
    }

    [Fact]
    public void SettingsLinkResultReportsSuccessAndFailureWithoutChangingData()
    {
        using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")
        );

        viewModel.ReportSettingsLinkResult("the guide", true);
        Assert.Equal("Opened the guide in the default browser.", viewModel.SettingsLinkStatusMessage);

        viewModel.ReportSettingsLinkResult("the guide", false, "No launcher");
        Assert.Equal("Could not open the guide: No launcher", viewModel.SettingsLinkStatusMessage);
    }

    [Fact]
    public async Task AutomaticStartupAfterMenuOnlyShutdownRestoresCommanderAndAllowsNextAccountLogin()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-automatic-journal-bootstrap-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string statusPath = Path.Combine(journals, StatusFileReader.FileName);
            await File.WriteAllTextAsync(statusPath, "{\"event\":\"Status\",\"Flags\":0,\"Flags2\":0}");
            string previous = Path.Combine(journals, "Journal.2026-08-10T100000.01.log");
            await File.WriteAllTextAsync(
                previous,
                "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Shutdown\"}\n"
            );
            File.SetLastWriteTimeUtc(previous, new DateTime(2026, 8, 10, 10, 0, 0, DateTimeKind.Utc));
            string newest = Path.Combine(journals, "Journal.2026-08-10T110000.01.log");
            await File.WriteAllTextAsync(newest, "{\"event\":\"Fileheader\"}\n{\"event\":\"Shutdown\"}\n");
            File.SetLastWriteTimeUtc(newest, new DateTime(2026, 8, 10, 11, 0, 0, DateTimeKind.Utc));
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.Null(viewModel.TargetFrontierId);
            Assert.Equal("Drew", viewModel.CommanderName);
            Assert.Equal("F123", viewModel.FrontierId);
            Assert.True(viewModel.OverlayBehavior.ShouldSuppressForSession);
            await viewModel.RefreshAsync();
            Assert.Equal("Drew", viewModel.CommanderName);
            Assert.Equal("Session closed", viewModel.SessionState);
            Assert.True(viewModel.OverlayBehavior.ShouldSuppressForSession);

            string login = Path.Combine(journals, "Journal.2026-08-10T120000.01.log");
            await File.WriteAllTextAsync(
                statusPath,
                "{\"timestamp\":\"2026-08-10T12:00:00Z\",\"event\":\"Status\",\"Flags\":0,\"Flags2\":0}"
            );
            await File.WriteAllTextAsync(
                login,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Other\",\"FID\":\"F999\"}\n"
                    + "{\"event\":\"LoadGame\",\"Commander\":\"Other\",\"FID\":\"F999\"}\n"
            );
            await viewModel.RefreshAsync();
            Assert.Equal("Other", viewModel.CommanderName);
            Assert.Equal("F999", viewModel.FrontierId);
            Assert.Equal("Session active", viewModel.SessionState);
            Assert.False(viewModel.OverlayBehavior.ShouldSuppressForSession);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task NewPreLoginJournalSuppressesTargetCommanderOverlaysUntilLoadGame()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-menu-session-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string activeJournal = Path.Combine(journals, "Journal.2026-08-10T100000.01.log");
            await File.WriteAllTextAsync(
                activeJournal,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\"}\n"
            );
            File.SetLastWriteTimeUtc(activeJournal, new DateTime(2026, 8, 10, 10, 0, 0, DateTimeKind.Utc));
            await File.WriteAllTextAsync(
                Path.Combine(journals, StatusFileReader.FileName),
                "{\"event\":\"Status\",\"Flags\":0,\"Flags2\":0}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithTargetFrontierId("F123")
            );

            await viewModel.RefreshAsync();
            Assert.False(viewModel.OverlayBehavior.ShouldSuppressForSession);

            string preLoginJournal = Path.Combine(journals, "Journal.2026-08-10T110000.01.log");
            await File.WriteAllTextAsync(preLoginJournal, "{\"event\":\"Fileheader\",\"Odyssey\":true}\n");
            File.SetLastWriteTimeUtc(preLoginJournal, new DateTime(2026, 8, 10, 11, 0, 0, DateTimeKind.Utc));

            await viewModel.RefreshAsync();
            Assert.True(viewModel.OverlayBehavior.ShouldSuppressForSession);

            await File.AppendAllTextAsync(
                preLoginJournal,
                "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\"}\n"
            );

            await viewModel.RefreshAsync();
            Assert.False(viewModel.OverlayBehavior.ShouldSuppressForSession);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void ImportedReadOnlyReferenceCachesActivateWithoutBeingRewritten()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-regional-codex-vm-{Guid.NewGuid():N}");
        try
        {
            string data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            string catalogPath = Path.Combine(data, RegionalCodexCandidateCatalog.LegacyFileName);
            const string json = "{\"Inner Orion Spur\":[\"2310101_Aleoida Arcus - Green\"]}";
            File.WriteAllText(catalogPath, json);
            string published = Path.Combine(data, "pub");
            Directory.CreateDirectory(published);
            string knownSystemsPath = Path.Combine(published, KnownSystemAddressCatalog.LegacyFileName);
            const string knownSystems = "known_systems = {\n  \"sol\": 10477373803,\n}\n" + "known_missing = [\n]\n";
            File.WriteAllText(knownSystemsPath, knownSystems);
            var paths = new AppDataPaths(Path.Combine(root, "config"), data, Path.Combine(root, "cache"), []);

            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "journals"),
                builder => builder.WithAppDataPaths(paths)
            );

            Assert.Contains("Imported regional Codex candidates: 1.", viewModel.ReferenceDataStatus);
            Assert.Contains("Imported known system addresses: 1.", viewModel.ReferenceDataStatus);
            Assert.Equal(json, File.ReadAllText(catalogPath));
            Assert.Equal(knownSystems, File.ReadAllText(knownSystemsPath));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LiveShowCommandOpensTheLatestBiologyCodexEntry()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-codex-show-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-07-25T12:00:00Z","event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[0,0,0],"Population":0}
                {"timestamp":"2026-07-25T12:00:01Z","event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}
                {"timestamp":"2026-07-25T12:00:02Z","event":"CodexEntry","SystemAddress":42,"BodyID":1,"EntryID":2310101,"Name_Localised":"Aleoida Arcus - Green","SubCategory":"$Codex_SubCategory_Organic_Structures;","Latitude":1,"Longitude":2}

                """
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );
            long? selectedAtOpen = null;
            viewModel.BiologyCodex.SetWindowOpener(() =>
            {
                selectedAtOpen = viewModel.BiologyCodex.SelectedOrganism?.EntryId;
                return Task.FromResult(true);
            });

            await viewModel.RefreshAsync();
            Assert.Null(selectedAtOpen);

            await File.AppendAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-07-25T12:00:03Z","event":"SendText","Message":".show"}

                """
            );
            await viewModel.RefreshAsync();

            Assert.Equal(2310101, selectedAtOpen);
            Assert.Equal(2310101, viewModel.BiologyCodex.SelectedOrganism!.EntryId);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task GreenGasGiantOptInPublishesOnlyNewLiveScans()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-ggg-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Commander\",\"Name\":\"Test Cmdr\"}\n"
                    + "{\"event\":\"Location\",\"StarPos\":[1,2,3]}\n"
                    + GreenGasGiantScanJson
                    + "\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            new NetworkPrivacySettingsStore(paths.UiSettingsPath).Save(
                new NetworkPrivacyPreferences(false, true, true)
            );
            var client = new RecordingGreenGasGiantClient();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithGreenGasGiantPublicationCoordinator(
                            new GreenGasGiantPublicationCoordinator(GreenGasGiantCriteriaCatalog.LoadEmbedded(), client)
                        )
            );

            await viewModel.RefreshAsync();

            Assert.Empty(client.Candidates);

            await File.AppendAllTextAsync(journalPath, GreenGasGiantScanJson + "\n");
            await viewModel.RefreshAsync();

            GreenGasGiantCandidate candidate = Assert.Single(client.Candidates);
            Assert.Equal("Test Cmdr", candidate.CommanderName);
            Assert.Equal("potential", candidate.Tag);
            Assert.Contains("Uploaded a potential Green Gas Giant candidate", viewModel.NetworkPrivacy.StatusMessage);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Verifies eddn receives context but publishes only new live events.</summary>
    [Fact]
    public async Task EddnReceivesContextButPublishesOnlyNewLiveEvents()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-eddn-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true,\"gameversion\":\"4.1\",\"build\":\"r1\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:01Z\",\"event\":\"LoadGame\",\"Commander\":\"Test Cmdr\",\"FID\":\"F123\",\"Horizons\":true,\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test A\",\"SystemAddress\":123,\"StarPos\":[1,2,3]}\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            new NetworkPrivacySettingsStore(paths.UiSettingsPath).Save(
                new NetworkPrivacyPreferences(true, true, false, EdAstroUploadEnabled: true)
            );
            var publisher = new RecordingEddnPublisher();
            var edAstro = new RecordingEdAstroPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithEddnPublisher(publisher).WithEdAstroPublisher(edAstro)
            );

            await viewModel.RefreshAsync();

            EddnCall bootstrap = Assert.Single(publisher.Calls);
            Assert.False(bootstrap.AllowPublishing);
            Assert.True(edAstro.Enabled);
            Assert.False(Assert.Single(edAstro.Calls).AllowPublishing);
            Assert.True(bootstrap.Enabled);
            Assert.Equal("Test Cmdr", bootstrap.CommanderName);
            Assert.Equal("F123", bootstrap.FrontierId);
            Assert.Equal("4.1", bootstrap.GameVersion);
            Assert.Equal("r1", bootstrap.GameBuild);
            Assert.Equal(3, bootstrap.Events.Count);
            Assert.DoesNotContain("Queued", viewModel.NetworkPrivacy.StatusMessage);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:01:00Z\",\"event\":\"DockingGranted\",\"MarketID\":1,\"StationName\":\"Port\",\"LandingPad\":2}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(2, publisher.Calls.Count);
            EddnCall live = publisher.Calls[1];
            Assert.True(live.AllowPublishing);
            Assert.True(edAstro.Calls[1].AllowPublishing);
            Assert.True(edAstro.Calls[1].IsOdyssey);
            Assert.True(edAstro.Calls[1].IsLiveGame);
            Assert.Equal("Test Cmdr", edAstro.Calls[1].CommanderName);
            Assert.Equal("DockingGranted", Assert.Single(live.Events).EventName);
            Assert.Contains("Queued DockingGranted for EDDN.", viewModel.NetworkPrivacy.StatusMessage);
            viewModel.NetworkPrivacy.EdAstroUploadEnabled = false;
            Assert.False(edAstro.Enabled);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task VoxStellarReceivesOnlyNewLiveJournalEventsAfterOptIn()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-voxstellar-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-08-13T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-08-13T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"4.1\",\"build\":\"r1\"}\n"
                    + "{\"timestamp\":\"2026-08-13T12:00:01Z\",\"event\":\"LoadGame\",\"Commander\":\"Test Cmdr\",\"FID\":\"F123\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-08-13T12:00:02Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Test A\",\"SystemAddress\":123,\"StarPos\":[1,2,3]}\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            new VoxStellarSettingsStore(paths.UiSettingsPath).Save(new VoxStellarPreferences(true));
            var publisher = new RecordingVoxStellarPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithVoxStellarPublisher(publisher)
            );

            await viewModel.RefreshAsync();

            VoxStellarCall bootstrap = Assert.Single(publisher.Calls);
            Assert.False(bootstrap.AllowPublishing);
            Assert.True(bootstrap.Enabled);
            Assert.Equal("Test Cmdr", bootstrap.CommanderName);
            Assert.Equal(3, bootstrap.Events.Count);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-08-13T12:01:00Z\",\"event\":\"Scan\",\"BodyName\":\"Test A 1\",\"BodyID\":1}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(2, publisher.Calls.Count);
            VoxStellarCall live = publisher.Calls[1];
            Assert.True(live.AllowPublishing);
            Assert.Equal("Scan", Assert.Single(live.Events).EventName);
            Assert.Contains("Queued Scan for VoxStellar", viewModel.VoxStellar.StatusMessage);

            viewModel.VoxStellar.JournalUploadEnabled = false;
            Assert.False(publisher.EnabledStates[^1]);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData("3.8.0.0")]
    [InlineData("4.1.0.0")]
    [InlineData("")]
    public async Task UnknownGalaxyPreservesPublisherVersionFallback(string gameVersion)
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-unknown-galaxy-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-09-05T120000.01.log"),
                $$"""
                {"timestamp":"2026-09-05T12:00:00Z","event":"Fileheader","gameversion":"{{gameVersion}}"}
                {"timestamp":"2026-09-05T12:00:01Z","event":"LoadGame","Commander":"Test Cmdr","FID":"F123"}
                {"timestamp":"2026-09-05T12:00:02Z","event":"Location","StarSystem":"Sol","SystemAddress":123,"StarPos":[0,0,0]}

                """
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            var inara = new RecordingInaraPublisher();
            var edsm = new RecordingEdsmPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithInaraPublisher(inara).WithEdsmPublisher(edsm)
            );

            await viewModel.RefreshAsync();

            InaraPublicationUpdate inaraUpdate = Assert.Single(inara.Calls);
            EdsmPublicationUpdate edsmUpdate = Assert.Single(edsm.Calls);
            Assert.False(inaraUpdate.Options.IsOdyssey);
            Assert.False(edsmUpdate.Options.IsOdyssey);
            Assert.Equal(gameVersion, inaraUpdate.Options.GameVersion ?? "");
            Assert.Equal(gameVersion, edsmUpdate.Options.GameVersion ?? "");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task InaraReceivesCommanderProfileAndMultiboxSafetyContext()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-inara-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"4.1\",\"build\":\"r1\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:01Z\",\"event\":\"LoadGame\",\"Commander\":\"Test Cmdr\",\"FID\":\"F123\",\"Odyssey\":true,\"Ship\":\"mandalay\",\"ShipID\":42}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test A\",\"SystemAddress\":123,\"StarPos\":[1,2,3]}\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            await new CommanderProfileStore(paths.DataDirectory).SaveInaraApiKeyAsync(
                "F123",
                "Test Cmdr",
                isOdyssey: true,
                "personal-key"
            );
            var publisher = new RecordingInaraPublisher();
            var gameWindows = new MutableGameWindowSwitcher { AvailableWindowCount = 2 };
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(paths).WithGameWindowSwitcher(gameWindows).WithInaraPublisher(publisher)
            );

            await viewModel.RefreshAsync();

            InaraPublicationUpdate bootstrap = Assert.Single(publisher.Calls);
            Assert.False(bootstrap.AllowPublishing);
            Assert.False(bootstrap.AllowSharedData);
            Assert.Equal("personal-key", bootstrap.Options.ApiKey);
            Assert.Equal("Test Cmdr", bootstrap.Options.CommanderName);
            Assert.Equal("F123", bootstrap.Options.FrontierId);
            Assert.Equal("mandalay", bootstrap.ShipType);
            Assert.Equal(42, bootstrap.ShipId);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:01:00Z\",\"event\":\"Docked\",\"StarSystem\":\"Test A\",\"SystemAddress\":123,\"StationName\":\"Test Port\"}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(2, publisher.Calls.Count);
            InaraPublicationUpdate live = publisher.Calls[1];
            Assert.True(live.AllowPublishing);
            Assert.False(live.AllowSharedData);
            Assert.Equal("Test Port", live.StationName);
            Assert.Contains("Inara accepted", viewModel.Inara.PublicationStatus);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task EdsmReceivesProfileCredentialsAndRequiresAttributableLiveEvents()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-edsm-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-08-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-08-25T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"4.1\",\"build\":\"r1\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-08-25T12:00:01Z\",\"event\":\"LoadGame\",\"Commander\":\"Test Cmdr\",\"FID\":\"F123\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-08-25T12:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test A\",\"SystemAddress\":123,\"StarPos\":[1,2,3]}\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            await new CommanderProfileStore(paths.DataDirectory).SaveEdsmCredentialsAsync(
                "F123",
                "Test Cmdr",
                isOdyssey: true,
                "EDSM Test Cmdr",
                "personal-key"
            );
            var publisher = new RecordingEdsmPublisher();
            var gameWindows = new MutableGameWindowSwitcher { AvailableWindowCount = 2 };
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(paths).WithGameWindowSwitcher(gameWindows).WithEdsmPublisher(publisher)
            );

            await viewModel.RefreshAsync();

            EdsmPublicationUpdate bootstrap = Assert.Single(publisher.Calls);
            Assert.False(bootstrap.AllowPublishing);
            Assert.Equal("Test Cmdr", bootstrap.Options.EdsmCommanderName);
            Assert.Equal("personal-key", bootstrap.Options.ApiKey);
            Assert.Equal("Test Cmdr", bootstrap.Options.ActiveCommanderName);
            Assert.Equal("F123", bootstrap.Options.FrontierId);
            Assert.Equal("4.1", bootstrap.Options.GameVersion);
            Assert.Equal("r1", bootstrap.Options.GameBuild);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-08-25T12:01:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Test B\",\"SystemAddress\":456,\"StarPos\":[4,5,6]}\n"
            );
            await viewModel.RefreshAsync();
            Assert.False(publisher.Calls[1].AllowPublishing);

            gameWindows.AvailableWindowCount = 1;
            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-08-25T12:02:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Test C\",\"SystemAddress\":789,\"StarPos\":[7,8,9]}\n"
            );
            await viewModel.RefreshAsync();

            Assert.True(publisher.Calls[2].AllowPublishing);
            Assert.Contains("EDSM accepted", viewModel.Edsm.PublicationStatus);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task InaraFailureDoesNotInterruptExistingJournalTracking()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-inara-isolation-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-25T120000.01.log"),
                "{\"event\":\"Commander\",\"Name\":\"Test Cmdr\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Location\",\"StarSystem\":\"Test A\",\"SystemAddress\":123,\"StarPos\":[1,2,3]}\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithInaraPublisher(new ThrowingInaraPublisher())
            );

            await viewModel.RefreshAsync();

            Assert.Equal("Test Cmdr", viewModel.CommanderName);
            Assert.Contains("Test A", viewModel.SystemDescription);
            Assert.Contains("without affecting journal tracking", viewModel.Inara.PublicationStatus);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Verifies that confirmed key removal immediately cancels publication and requests retained-report deletion.</summary>
    [Fact]
    public async Task ClearingInaraKeyImmediatelyCancelsPendingPublication()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-inara-opt-out-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            var publisher = new RecordingInaraPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                null,
                builder => builder.WithAppDataPaths(paths).WithInaraPublisher(publisher)
            );

            viewModel.Inara.SetCommanderProfile("F123", "Test Cmdr", isOdyssey: true, inaraApiKey: "personal-key");
            Assert.Equal(0, publisher.CancellationCount);
            viewModel.Inara.RequestClearApiKeyCommand.Execute(null);
            viewModel.Inara.ConfirmClearApiKeyCommand.Execute(null);

            await publisher.CancellationRecorded.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, publisher.CancellationCount);
            Assert.Equal(true, publisher.LastDiscardRetainedReports);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Rotating credentials pauses sends but retains captured uploads; confirmed removal requests account-scoped deletion.</summary>
    [Theory]
    [InlineData("Inara", false)]
    [InlineData("Inara", true)]
    [InlineData("EDSM", false)]
    [InlineData("EDSM", true)]
    public async Task CredentialEditingDiscardsRetainedReportsOnlyForExplicitRemoval(string provider, bool remove)
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-credential-edit-{Guid.NewGuid():N}");
        try
        {
            var inara = new RecordingInaraPublisher();
            var edsm = new RecordingEdsmPublisher();
            using MainWindowViewModel main = MainWindowViewModelTestBuilder.Create(
                null,
                builder =>
                    builder
                        .WithAppDataPaths(
                            new(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "data"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithInaraPublisher(inara)
                        .WithEdsmPublisher(edsm)
            );
            if (provider == "Inara")
            {
                main.Inara.SetCommanderProfile("F123", "Explorer", true, "old-key");
                if (remove)
                {
                    main.Inara.RequestClearApiKeyCommand.Execute(null);
                    main.Inara.ConfirmClearApiKeyCommand.Execute(null);
                }
                else
                {
                    main.Inara.ApiKey = "new-key";
                    main.Inara.SaveApiKeyCommand.Execute(null);
                }
            }
            else
            {
                main.Edsm.SetCommanderProfile("F123", "Explorer", true, "old-key");
                if (remove)
                {
                    main.Edsm.RequestClearCredentialsCommand.Execute(null);
                    main.Edsm.ConfirmClearCredentialsCommand.Execute(null);
                }
                else
                {
                    main.Edsm.ApiKey = "new-key";
                    main.Edsm.SaveCredentialsCommand.Execute(null);
                }
            }
            Task cancellation = provider == "Inara" ? inara.CancellationRecorded : edsm.CancellationRecorded;
            await cancellation.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(1, inara.CancellationCount + edsm.CancellationCount);
            Assert.Equal(
                remove,
                provider == "Inara" ? inara.LastDiscardRetainedReports : edsm.LastDiscardRetainedReports
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void GuardianOverlayPreferencesAreWiredIntoMainViewModel()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-guardian-settings-{Guid.NewGuid():N}");
        try
        {
            var settingsStore = new GuardianOverlaySettingsStore(Path.Combine(root, "ui-settings.json"));
            settingsStore.Save(
                new GuardianOverlayPreferences(
                    EnableGuardianSites: false,
                    AutoShowGuardianSummary: false,
                    AutoShowRamTah: true,
                    SuppressForActiveBuildProjects: true,
                    AutoZoomNearObelisks: false,
                    AutoZoomInSrvTurret: true,
                    ShowComponentMaterials: true,
                    OverlaySizeIndex: 3,
                    DisableRuinsMeasurementGrid: true,
                    DisableAerialAlignmentGrid: false,
                    ShowMapNotes: false,
                    ShowMapLegend: false
                )
            );

            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "data"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithGuardianOverlaySettingsStore(settingsStore)
            );

            Assert.False(viewModel.Guardian.EnableGuardianSites);
            Assert.False(viewModel.Guardian.AutoShowGuardianSummary);
            Assert.True(viewModel.Guardian.AutoShowRamTah);
            Assert.True(viewModel.Guardian.SuppressForActiveBuildProjects);
            Assert.False(viewModel.Guardian.AutoZoomNearObelisks);
            Assert.True(viewModel.Guardian.AutoZoomInSrvTurret);
            Assert.True(viewModel.Guardian.ShowComponentMaterials);
            Assert.False(viewModel.Guardian.ShowRuinsMeasurementGrid);
            Assert.True(viewModel.Guardian.ShowAerialAlignmentGrid);
            Assert.False(viewModel.Guardian.ShowMapNotes);
            Assert.False(viewModel.Guardian.ShowMapLegend);
            Assert.Equal(800, viewModel.Guardian.PreferredOverlayWidth);
            Assert.Equal(1_000, viewModel.Guardian.PreferredOverlayHeight);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void StationInfoPreferencesAreWiredIntoMainViewModel()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-station-settings-{Guid.NewGuid():N}");
        try
        {
            var settingsStore = new StationInfoSettingsStore(Path.Combine(root, "ui-settings.json"));
            settingsStore.Save(new StationInfoPreferences(AutoShow: false));

            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "data"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithStationInfoSettingsStore(settingsStore)
            );

            Assert.False(viewModel.StationInfo.AutoShow);
            viewModel.StationInfo.Dispose();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void HumanSitePreferencesAreWiredIntoMainViewModel()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-human-site-settings-{Guid.NewGuid():N}");
        try
        {
            var settingsStore = new HumanSiteSettingsStore(Path.Combine(root, "ui-settings.json"));
            settingsStore.Save(
                HumanSitePreferences.Default with
                {
                    AutoShow = false,
                    FootZoom = 3,
                    ShowMedkits = false,
                }
            );

            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder =>
                    builder
                        .WithAppDataPaths(
                            new AppDataPaths(
                                Path.Combine(root, "config"),
                                Path.Combine(root, "data"),
                                Path.Combine(root, "cache"),
                                []
                            )
                        )
                        .WithHumanSiteSettingsStore(settingsStore)
            );

            Assert.False(viewModel.HumanSite.AutoShow);
            Assert.Equal(3, viewModel.HumanSite.FootZoom);
            Assert.False(viewModel.HumanSite.ShowMedkits);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LegacyProfileCanBeImportedFromSettingsWorkflow()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string source = Path.Combine(root, "legacy");
            string data = Path.Combine(root, "current");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(
                Path.Combine(source, "settings.json"),
                "{\"unknownFutureField\":42,\"darkTheme\":true," + "\"autoShowPlotJumpInfo\":false}"
            );
            await File.WriteAllTextAsync(
                Path.Combine(source, "plotters.json"),
                "{\"PlotBodyInfo\":\"left:12, top:16\"}"
            );
            Directory.CreateDirectory(Path.Combine(data, "logs"));
            await File.WriteAllTextAsync(Path.Combine(data, "logs", "startup.txt"), "startup log");
            const string currentLayout = "{\"PlotBodyInfo\":\"right:60, top:80\"}";
            await File.WriteAllTextAsync(Path.Combine(data, "plotters.json"), currentLayout);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                data,
                Path.Combine(root, "cache"),
                [new LegacyProfileCandidate(LegacyProfileLocationKind.Desktop, source)]
            )
            {
                SettingsFrontierId = "F123",
            };
            Directory.CreateDirectory(paths.OverlaySettingsDirectory);
            await File.WriteAllTextAsync(Path.Combine(paths.OverlaySettingsDirectory, "plotters.json"), currentLayout);
            var applicationLog = new ApplicationLogService(data);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths).WithApplicationLogService(applicationLog)
            );

            Assert.Equal(source, viewModel.LegacyProfileSourcePath);
            await viewModel.ImportLegacyProfileAsync();

            Assert.True(File.Exists(Path.Combine(data, "settings.json")));
            Assert.True(File.Exists(Path.Combine(data, "logs", "startup.txt")));
            Assert.True(File.Exists(applicationLog.CurrentLogPath));
            Assert.Contains("Profile import:", await File.ReadAllTextAsync(applicationLog.CurrentLogPath));
            Assert.Contains("Imported 1 legacy files", viewModel.ProfileStatusMessage);
            Assert.Contains("current-only files", viewModel.ProfileStatusMessage);
            Assert.Contains("Translated 1 legacy UI preferences", viewModel.ProfileStatusMessage);
            Assert.Contains("Restart SrvSurvey", viewModel.ProfileStatusMessage);
            Assert.Equal("blue-dark", new ThemePreferenceStore(paths.UiSettingsPath).LoadThemeKey());
            Assert.True(new JumpInfoSettingsStore(paths.UiSettingsPath).Load().AutoShow);
            Assert.Equal(currentLayout, await File.ReadAllTextAsync(Path.Combine(data, "plotters.json")));
            Assert.Equal(
                currentLayout,
                await File.ReadAllTextAsync(Path.Combine(paths.OverlaySettingsDirectory, "plotters.json"))
            );
            Assert.Contains("Overlay settings and layouts were skipped", viewModel.ProfileStatusMessage);
            Assert.True(viewModel.HasCompletedLegacyImport);
            Assert.True(viewModel.ImportLegacyProfileCommand.CanExecute(null));
            Assert.True(Directory.Exists(viewModel.ProfileBackupDirectory));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LegacyProfileImportConvertsRetiredOrganicClaimsAfterVerification()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-organic-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string source = Path.Combine(root, "legacy");
            string data = Path.Combine(root, "current");
            Directory.CreateDirectory(source);
            ExobiologyReference reference = ExobiologyReferenceCatalog
                .LoadEmbedded()
                .BiologyEntries.First(entry =>
                    string.Equals(entry.VariantName, "$Codex_Ent_Aleoids_01_B_Name;", StringComparison.Ordinal)
                );
            string sourceProfilePath = Path.Combine(source, "F123-live.json");
            await File.WriteAllTextAsync(
                sourceProfilePath,
                $$"""
                {
                  "fid": "F123",
                  "futureProfile": true,
                  "organicRewards": 1,
                  "scannedBioEntryIds": ["42_1_{{reference.EntryId}}"]
                }
                """
            );
            byte[] sourceBytes = await File.ReadAllBytesAsync(sourceProfilePath);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                data,
                Path.Combine(root, "cache"),
                [new LegacyProfileCandidate(LegacyProfileLocationKind.Desktop, source)]
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.ImportLegacyProfileAsync();

            Assert.Contains("Converted retired organic history", viewModel.ProfileStatusMessage);
            Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(sourceProfilePath));
            JsonObject profile = JsonNode
                .Parse(await File.ReadAllTextAsync(Path.Combine(data, "F123-live.json")))!
                .AsObject();
            Assert.True(profile["futureProfile"]!.GetValue<bool>());
            Assert.True(profile["migratedScannedOrganicsInEntryId"]!.GetValue<bool>());
            Assert.Equal(reference.Reward, profile["organicRewards"]!.GetValue<long>());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LegacyProfileImportPreservesCurrentUiSettingsWhenLegacySettingsAreMalformed()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            $"SrvSurvey-profile-malformed-settings-tests-{Guid.NewGuid():N}"
        );
        try
        {
            string source = Path.Combine(root, "legacy");
            string data = Path.Combine(root, "current");
            string config = Path.Combine(root, "config");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(config);
            await File.WriteAllTextAsync(Path.Combine(source, "settings.json"), "{\"darkTheme\":true,");
            var paths = new AppDataPaths(
                config,
                data,
                Path.Combine(root, "cache"),
                [new LegacyProfileCandidate(LegacyProfileLocationKind.Desktop, source)]
            );
            const string currentSettings = "{\"Version\":1,\"Theme\":\"green-light\"}";
            await File.WriteAllTextAsync(paths.UiSettingsPath, currentSettings);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );

            // Startup migrations may add their own settings before import starts.
            string settingsBeforeImport = await File.ReadAllTextAsync(paths.UiSettingsPath);
            using (var settingsDocument = System.Text.Json.JsonDocument.Parse(settingsBeforeImport))
            {
                Assert.Equal("green-light", settingsDocument.RootElement.GetProperty("Theme").GetString());
            }

            await viewModel.ImportLegacyProfileAsync();

            Assert.True(viewModel.HasCompletedLegacyImport);
            Assert.Contains("legacy UI preferences could not be translated", viewModel.ProfileStatusMessage);
            Assert.Equal(settingsBeforeImport, await File.ReadAllTextAsync(paths.UiSettingsPath));
            Assert.Equal(
                "{\"darkTheme\":true,",
                await File.ReadAllTextAsync(Path.Combine(paths.DataDirectory, "settings.json"))
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LegacyProfileImportWaitsForJournalMonitorShutdown()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-monitor-tests-{Guid.NewGuid():N}");
        try
        {
            string source = Path.Combine(root, "legacy");
            string data = Path.Combine(root, "current");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "settings.json"), "before monitor shutdown");
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                data,
                Path.Combine(root, "cache"),
                [new LegacyProfileCandidate(LegacyProfileLocationKind.Desktop, source)]
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );
            bool monitorStopped = false;
            viewModel.ProfileImportPreparing += async () =>
            {
                await Task.Yield();
                monitorStopped = true;
                await File.WriteAllTextAsync(Path.Combine(source, "settings.json"), "after monitor shutdown");
            };

            await viewModel.ImportLegacyProfileAsync();

            Assert.True(monitorStopped);
            Assert.Equal("after monitor shutdown", await File.ReadAllTextAsync(Path.Combine(data, "settings.json")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task VerifiedLegacyProfileImportRequestsImmediateRestart()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-profile-restart-tests-{Guid.NewGuid():N}");
        try
        {
            string source = Path.Combine(root, "legacy");
            string data = Path.Combine(root, "current");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "settings.json"), "{\"darkTheme\":true}");
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                data,
                Path.Combine(root, "cache"),
                [new LegacyProfileCandidate(LegacyProfileLocationKind.Desktop, source)]
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );
            bool restartRequested = false;
            viewModel.ProfileImportCompleted += () =>
            {
                Assert.True(viewModel.HasCompletedLegacyImport);
                Assert.Equal("{\"darkTheme\":true}", File.ReadAllText(Path.Combine(data, "settings.json")));
                restartRequested = true;
                return Task.CompletedTask;
            };

            await viewModel.ImportLegacyProfileAsync();

            Assert.True(restartRequested);
            Assert.Contains("checksum-verified", viewModel.ProfileStatusMessage);
            Assert.Contains("restarting SrvSurvey", viewModel.ProfileStatusMessage);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LegacyProfileCanBeImportedFromManuallySelectedFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-manual-profile-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string source = Path.Combine(root, "copied-windows-profile");
            string data = Path.Combine(root, "current");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(
                Path.Combine(source, "F123-live.json"),
                "{\"fid\":\"F123\",\"commander\":\"Drew\"}"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), data, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );

            Assert.Empty(viewModel.LegacyProfiles);
            Assert.False(viewModel.ImportLegacyProfileCommand.CanExecute(null));

            viewModel.LegacyProfileSourcePath = source;

            Assert.True(viewModel.ImportLegacyProfileCommand.CanExecute(null));
            await viewModel.ImportLegacyProfileAsync();

            Assert.Equal(
                "{\"fid\":\"F123\",\"commander\":\"Drew\"}",
                await File.ReadAllTextAsync(Path.Combine(data, "F123-live.json"))
            );
            Assert.True(viewModel.HasCompletedLegacyImport);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void SelectingAWindowsApplicationDataRootFindsItsVersionedLegacyProfile()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-manual-root-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string selectedRoot = Path.Combine(root, "SrvSurvey");
            string legacyProfile = Path.Combine(selectedRoot, "SrvSurvey", "1.1.0.0");
            Directory.CreateDirectory(legacyProfile);
            File.WriteAllText(Path.Combine(legacyProfile, "settings.json"), "{}");
            Directory.CreateDirectory(Path.Combine(selectedRoot, "cross-platform"));
            Directory.CreateDirectory(Path.Combine(selectedRoot, "legacy-backups"));
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "current"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );

            viewModel.LegacyProfileSourcePath = selectedRoot;

            Assert.Equal(Path.GetFullPath(legacyProfile), viewModel.LegacyProfileSourcePath);
            Assert.True(viewModel.ImportLegacyProfileCommand.CanExecute(null));
            Assert.Contains("ready for verified import", viewModel.ProfileStatusMessage);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task OriginalProfileSelectionSkipsTheRunningXpDestination()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-original-profile-vm-{Guid.NewGuid():N}");
        try
        {
            string selectedRoot = Path.Combine(root, "SrvSurvey");
            string source = Path.Combine(selectedRoot, "SrvSurvey", "1.1.0.0");
            string data = Path.Combine(selectedRoot, "cross-platform");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(data);
            const string player = """
                {"fid":"F123","commander":"Original","explRewards":1000000,"organicRewards":5000000,
                 "scannedBioEntryIds":["42_1_2310101_1000000_True"],
                 "migratedNonSystemDataOrganics":true,"migratedScannedOrganicsInEntryId":true}
                """;
            const string codex = """
                {"fid":"F123","commander":"Original","codexFirsts":{"2310101":"2022-08-31T05:38:57_669611992529_11"}}
                """;
            await File.WriteAllTextAsync(Path.Combine(source, "F123-live.json"), player);
            await File.WriteAllTextAsync(Path.Combine(source, "F123-codex.json"), codex);
            await File.WriteAllTextAsync(Path.Combine(source, "F123-codex-18.json"), codex);
            await File.WriteAllTextAsync(Path.Combine(data, "F123-live.json"), "{\"fid\":\"F123\"}");
            var paths = new AppDataPaths(selectedRoot, data, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );

            viewModel.LegacyProfileSourcePath = selectedRoot;
            await viewModel.ImportLegacyProfileAsync();

            Assert.Equal(source, viewModel.LegacyProfileSourcePath);
            Assert.True(viewModel.HasCompletedLegacyImport, viewModel.ProfileStatusMessage);
            Assert.Equal(player, await File.ReadAllTextAsync(Path.Combine(data, "F123-live.json")));
            CommanderProfileLoadResult imported = await new CommanderProfileStore(data).LoadAsync("F123", true);
            Assert.Equal(1000000, imported.Data!.Exploration.EstimatedRewards);
            Assert.Equal(5000000, imported.Data.Exobiology.OrganicRewards);
            Assert.Equal("42_1_2310101_1000000_True", Assert.Single(imported.Data.Exobiology.ScannedBioEntryIds));
            foreach (int region in new[] { 0, 18 })
            {
                CommanderCodexLoadResult ledger = await new CommanderCodexStore(data).LoadAsync("F123", null, region);
                Assert.Empty(ledger.Warnings);
                Assert.Equal(669611992529, ledger.Data!.Firsts[2310101].SystemAddress);
                Assert.Equal(11, ledger.Data.Firsts[2310101].BodyId);
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ProfileImportRetainsPlayerDataAndRestartsWhenAdjacentUiSettingsAreIncompatible()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-recover-ui-{Guid.NewGuid():N}");
        try
        {
            string sourceRoot = Path.Combine(root, "source");
            string source = Path.Combine(sourceRoot, "cross-platform");
            Directory.CreateDirectory(source);
            const string player = """{"fid":"F123","commander":"Recovered","explRewards":12345}""";
            await File.WriteAllTextAsync(Path.Combine(source, "F123-live.json"), player);
            await File.WriteAllTextAsync(Path.Combine(sourceRoot, "cross-platform-ui.json"), "{broken");
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );
            bool restarted = false;
            viewModel.ProfileImportCompleted += () =>
            {
                restarted = true;
                return Task.CompletedTask;
            };
            viewModel.LegacyProfileSourcePath = sourceRoot;

            await viewModel.ImportLegacyProfileAsync();

            Assert.True(LegacyProfileImporter.CanRetryRecovery(paths.DataDirectory));
            await using MainWindowViewModel nextStart = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );
            Assert.Contains("warning", nextStart.ProfileStatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(LegacyProfileImporter.RecoveryReportFileName, nextStart.ProfileStatusMessage);
            Assert.True(restarted, viewModel.ProfileStatusMessage);
            Assert.True(viewModel.HasCompletedLegacyImport);
            Assert.Contains("Warning", viewModel.ProfileStatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("cross-platform-ui.json", viewModel.ProfileStatusMessage);
            Assert.DoesNotContain("Profile import stopped", viewModel.ProfileStatusMessage);
            Assert.Equal(player, await File.ReadAllTextAsync(Path.Combine(paths.DataDirectory, "F123-live.json")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task PartialOriginalImportKeepsCurrentBingoAndPlayerDataAndActivatesRecoveredData()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-partial-merge-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string prefix = Path.Combine(root, "wine");
            string source = Path.Combine(
                prefix,
                "drive_c",
                "users",
                "cmdr",
                "AppData",
                "Roaming",
                "SrvSurvey",
                "SrvSurvey",
                "1.1.0.0"
            );
            Directory.CreateDirectory(source);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            Directory.CreateDirectory(paths.DataDirectory);
            const string currentPlayer = """{"fid":"F123","explRewards":200,"scannedBioEntryIds":[]}""";
            await File.WriteAllTextAsync(Path.Combine(paths.DataDirectory, "F123-live.json"), currentPlayer);
            await new CommanderCodexStore(paths.DataDirectory).SetManualDiscoveryAsync("F123", null, 2310206, true);
            await File.WriteAllTextAsync(
                Path.Combine(source, "F123-live.json"),
                """{"fid":"F123","explRewards":100}"""
            );
            await File.WriteAllTextAsync(
                Path.Combine(source, "F123-codex.json"),
                """{"fid":"F123","codexFirsts":{"2310101":"2022-08-31T05:38:57_42_1"}}"""
            );
            await File.WriteAllTextAsync(Path.Combine(source, "F456-live.json"), "{broken");
            await File.WriteAllTextAsync(
                Path.Combine(source, "F789-live.json"),
                """{"fid":"F789","explRewards":1234}"""
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );
            bool restarted = false;
            viewModel.ProfileImportCompleted += () =>
            {
                restarted = true;
                return Task.CompletedTask;
            };
            viewModel.LegacyProfileSourcePath = prefix;

            await viewModel.ImportLegacyProfileAsync();

            Assert.True(restarted, viewModel.ProfileStatusMessage);
            Assert.Equal(
                currentPlayer,
                await File.ReadAllTextAsync(Path.Combine(paths.DataDirectory, "F123-live.json"))
            );
            var codex = new CommanderCodexStore(paths.DataDirectory);
            Assert.Equal(2, (await codex.LoadAsync("F123", null)).Data!.Firsts.Count);
            Assert.Equal(
                1234,
                (await new CommanderProfileStore(paths.DataDirectory).LoadAsync("F789", true))
                    .Data!
                    .Exploration
                    .EstimatedRewards
            );
            Assert.Contains("F456-live.json", viewModel.ProfileStatusMessage);
            Assert.Contains("Recovered data was kept", viewModel.ProfileStatusMessage);
            Assert.DoesNotContain("Profile import stopped", viewModel.ProfileStatusMessage);
            Assert.Equal("Retry profile recovery", viewModel.ImportProfileButtonText);
            Assert.True(viewModel.ImportLegacyProfileCommand.CanExecute(null));
            string backup = Assert.Single(Directory.GetDirectories(viewModel.ProfileBackupDirectory));
            Assert.Contains(
                "F456-live.json",
                await File.ReadAllTextAsync(Path.Combine(backup, LegacyProfileImporter.RecoveryReportFileName))
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LayoutOnlyXpSourcesStillMergeTheirAdjacentPreferences(bool nested)
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-preferences-only-{Guid.NewGuid():N}");
        try
        {
            string sourceRoot = Path.Combine(root, "source");
            string source = Path.Combine(sourceRoot, "cross-platform");
            string layouts = nested ? Path.Combine(source, "commanders", "F123", "overlays") : source;
            Directory.CreateDirectory(layouts);
            await File.WriteAllTextAsync(
                Path.Combine(layouts, "plotters.json"),
                """{"PlotBodyInfo":"left:960, top:540"}"""
            );
            await File.WriteAllTextAsync(
                Path.Combine(sourceRoot, "cross-platform-ui.json"),
                """{"Version":1,"Theme":"orange-dark","JumpInfo":{"AutoShow":false}}"""
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            Directory.CreateDirectory(paths.ConfigDirectory);
            await File.WriteAllTextAsync(paths.UiSettingsPath, """{"Version":1,"Theme":"blue-dark"}""");
            await using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );
            bool restarted = false;
            model.ProfileImportCompleted += () =>
            {
                restarted = true;
                return Task.CompletedTask;
            };
            model.LegacyProfileSourcePath = sourceRoot;

            await model.ImportLegacyProfileAsync();

            Assert.True(model.HasCompletedLegacyImport, model.ProfileStatusMessage);
            Assert.True(restarted, model.ProfileStatusMessage);
            Assert.Equal("blue-dark", new ThemePreferenceStore(paths.UiSettingsPath).LoadThemeKey());
            Assert.True(new JumpInfoSettingsStore(paths.UiSettingsPath).Load().AutoShow);
            Assert.Empty(Directory.EnumerateFiles(paths.DataDirectory, "plotters.json", SearchOption.AllDirectories));
            string backup = Directory.GetDirectories(model.ProfileBackupDirectory, "profile-import-*").Single();
            Assert.True(File.Exists(Path.Combine(backup, "incoming-cross-platform-ui.json")));
            Assert.Contains("Overlay settings and layouts were skipped", model.ProfileStatusMessage);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task CurrentWindowsProfileAndUiSettingsCanBeImportedFromApplicationDataRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-current-profile-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string selectedRoot = Path.Combine(root, "windows", "SrvSurvey");
            string source = Path.Combine(selectedRoot, "cross-platform");
            string sourceUiSettings = Path.Combine(selectedRoot, "cross-platform-ui.json");
            string data = Path.Combine(root, "linux", "data");
            string config = Path.Combine(root, "linux", "config");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(config);
            await File.WriteAllTextAsync(Path.Combine(source, "F123-live.json"), "{\"fid\":\"F123\"}");
            await File.WriteAllTextAsync(sourceUiSettings, "{\"Version\":1,\"Theme\":\"orange-dark\"}");
            await File.WriteAllTextAsync(Path.Combine(data, "local-only.json"), "{}");
            var paths = new AppDataPaths(config, data, Path.Combine(root, "cache"), []);
            await File.WriteAllTextAsync(
                paths.UiSettingsPath,
                """{"Version":1,"Theme":"blue-dark","CurrentOnly":42}"""
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                Path.Combine(root, "missing-journals"),
                builder => builder.WithAppDataPaths(paths)
            );

            viewModel.LegacyProfileSourcePath = selectedRoot;

            Assert.Equal(Path.GetFullPath(source), viewModel.LegacyProfileSourcePath);
            await viewModel.ImportLegacyProfileAsync();

            Assert.Equal("{\"fid\":\"F123\"}", await File.ReadAllTextAsync(Path.Combine(data, "F123-live.json")));
            Assert.True(File.Exists(Path.Combine(data, "local-only.json")));
            Assert.Equal("blue-dark", new ThemePreferenceStore(paths.UiSettingsPath).LoadThemeKey());
            Assert.Equal(
                42,
                JsonNode.Parse(await File.ReadAllTextAsync(paths.UiSettingsPath))!["CurrentOnly"]!.GetValue<int>()
            );
            Assert.Contains("current-format files", viewModel.ProfileStatusMessage);
            Assert.Contains("Imported the current-format UI settings", viewModel.ProfileStatusMessage);
            string importBackup = Assert.Single(Directory.GetDirectories(viewModel.ProfileBackupDirectory));
            Assert.True(File.Exists(Path.Combine(importBackup, LegacyUiSettingsMigrator.BackupFileName)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void PersistedJournalFolderIsUsedWhenNoStartupOverrideIsPresent()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-persisted-journal-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string config = Path.Combine(root, "config");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(config);
            var paths = new AppDataPaths(config, Path.Combine(root, "data"), Path.Combine(root, "cache"), []);
            new JournalSettingsStore(paths.UiSettingsPath).Save(new JournalPreferences(journals));

            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                null,
                builder => builder.WithAppDataPaths(paths)
            );

            Assert.Equal(journals, viewModel.JournalFolderPath);
            Assert.Equal([journals], viewModel.JournalSettings.SavedFolders);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task SavedSteamAndEpicFoldersPopulateMultipleCommanders()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-multiple-journals-{Guid.NewGuid():N}");
        try
        {
            string steam = Path.Combine(root, "steam");
            string epic = Path.Combine(root, "epic");
            string config = Path.Combine(root, "config");
            Directory.CreateDirectory(steam);
            Directory.CreateDirectory(epic);
            Directory.CreateDirectory(config);
            await File.WriteAllTextAsync(
                Path.Combine(steam, "Journal.2026-09-01T100000.01.log"),
                "{\"event\":\"Commander\",\"Name\":\"Steam Cmdr\",\"FID\":\"F123\"}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(epic, "Journal.2026-09-01T110000.01.log"),
                "{\"event\":\"Commander\",\"Name\":\"Epic Cmdr\",\"FID\":\"F456\"}\n"
            );
            var paths = new AppDataPaths(config, Path.Combine(root, "data"), Path.Combine(root, "cache"), []);
            new JournalSettingsStore(paths.UiSettingsPath).Save(new JournalPreferences(steam, [epic]));

            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                null,
                builder => builder.WithAppDataPaths(paths)
            );
            await viewModel.CommanderInstances.RefreshAsync();

            Assert.Contains(viewModel.CommanderInstances.Commanders, commander => commander.JournalDirectory == steam);
            Assert.Contains(viewModel.CommanderInstances.Commanders, commander => commander.JournalDirectory == epic);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task PinnedJournalInstanceCanDiscoverEpicCommanderAfterSavingFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-pinned-journal-commanders-{Guid.NewGuid():N}");
        try
        {
            string steam = Path.Combine(root, "steam");
            string epic = Path.Combine(root, "epic");
            Directory.CreateDirectory(steam);
            Directory.CreateDirectory(epic);
            await File.WriteAllTextAsync(
                Path.Combine(steam, "Journal.2026-09-01T100000.01.log"),
                "{\"event\":\"Commander\",\"Name\":\"Steam Cmdr\",\"FID\":\"F123\"}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(epic, "Journal.2026-09-01T110000.01.log"),
                "{\"event\":\"Commander\",\"Name\":\"Epic Cmdr\",\"FID\":\"F456\"}\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            var settings = new JournalSettingsStore(paths.UiSettingsPath);
            settings.Save(new JournalPreferences(steam));
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                steam,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.CommanderInstances.RefreshAsync();
            Assert.DoesNotContain(viewModel.CommanderInstances.Commanders, commander => commander.FrontierId == "F456");

            settings.Save(new JournalPreferences(steam, [epic]));
            await viewModel.CommanderInstances.RefreshAsync();
            await viewModel.CommanderPreference.RefreshAsync();

            Assert.Contains(
                viewModel.CommanderInstances.Commanders,
                commander => commander.FrontierId == "F456" && commander.JournalDirectory == epic
            );
            Assert.Contains(viewModel.CommanderPreference.Options, commander => commander.FrontierId == "F456");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshAppliesLiveJournalAndStatusState()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-live-vm-tests-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Sol\",\"SystemAddress\":10477373803,\"StarPos\":[0,0,0],\"Body\":\"Earth\",\"BodyType\":\"Planet\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:02Z\",\"event\":\"LaunchSRV\",\"SRVType\":\"testbuggy\",\"ID\":7}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(root, StatusFileReader.FileName),
                "{\"timestamp\":\"2026-07-24T10:00:02Z\",\"event\":\"Status\",\"Flags\":69206016,\"Flags2\":0,\"Latitude\":12.5,\"Longitude\":-44.25,\"Heading\":-1,\"Altitude\":123.4}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.Equal("Drew", viewModel.CommanderName);
            Assert.Contains("Sol", viewModel.SystemDescription);
            Assert.Equal("Sol", viewModel.OverviewSystemName);
            Assert.Equal(10477373803, viewModel.OverviewSystemAddress);
            Assert.True(viewModel.HasOverviewSystemAddress);
            Assert.Equal("id64 10477373803", viewModel.OverviewSystemAddressText);
            Assert.Equal("Earth", viewModel.BodyName);
            Assert.Equal("SRV", viewModel.VehicleState);
            Assert.Equal("12.500000, -44.250000", viewModel.SurfacePosition);
            Assert.Equal("359° / 123 m", viewModel.HeadingAndAltitude);
            Assert.Equal("Sol", viewModel.Search.CurrentSystemName);
            Assert.Equal("[ 0, 0, 0 ]", viewModel.Search.CurrentPosition);
            Assert.Equal("Sol", viewModel.NearestSystems.ReferenceSystemName);
            Assert.Equal("[ 0, 0, 0 ]", viewModel.NearestSystems.ReferencePosition);
            Assert.Equal("Searching from Sol", viewModel.NearestSystems.ReferenceSummary);
            Assert.True(viewModel.SystemNotes.HasCurrentSystem);
            Assert.Equal("Sol", viewModel.SystemNotes.SystemName);
            Assert.Equal("10477373803", viewModel.SystemNotes.SystemAddress);
            Assert.True(viewModel.Route.HasProfile);
            Assert.Equal("Sol", viewModel.Route.CurrentSystem);
            Assert.Equal("Sol", viewModel.SystemSurvey.Snapshot.SystemName);
            Assert.Equal(10477373803, viewModel.SystemSurvey.Snapshot.SystemAddress);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshRecognizesNomadHybridVehicleTelemetry()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-nomad-vm-tests-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-08-11T020000.01.log"),
                "{\"timestamp\":\"2026-08-11T02:03:24Z\",\"event\":\"LaunchFighter\",\"Loadout\":\"base\",\"ID\":44,\"PlayerControlled\":true}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(root, StatusFileReader.FileName),
                "{\"timestamp\":\"2026-08-11T02:05:05Z\",\"event\":\"Status\",\"Flags\":69206020,\"Flags2\":0,\"Latitude\":74.729782,\"Longitude\":-153.820694,\"Altitude\":296}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.Equal("Nomad", viewModel.VehicleState);
            Assert.Equal(EliteSrvTypes.Nomad, viewModel.CurrentVrOverlayMode);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshPreservesKnownNomadAcrossIntermediateStatus()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-known-nomad-vm-tests-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-08-11T063600.01.log"),
                "{\"timestamp\":\"2026-08-11T16:34:30Z\",\"event\":\"DockSRV\",\"SRVType\":\"lander01\",\"ID\":44}\n"
                    + "{\"timestamp\":\"2026-08-11T16:35:00Z\",\"event\":\"LaunchFighter\",\"ID\":44,\"PlayerControlled\":true}\n"
            );
            string statusPath = Path.Combine(root, StatusFileReader.FileName);
            await File.WriteAllTextAsync(
                statusPath,
                "{\"timestamp\":\"2026-08-11T16:34:59Z\",\"event\":\"Status\",\"Flags\":16777216,\"Flags2\":0}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();
            await File.WriteAllTextAsync(
                statusPath,
                "{\"timestamp\":\"2026-08-11T16:35:01Z\",\"event\":\"Status\",\"Flags\":67108864,\"Flags2\":0}"
            );
            await viewModel.RefreshAsync();
            viewModel.SystemSurvey.AutoHideSurfaceRadarWithoutLandingGear = true;

            Assert.Equal("Nomad", viewModel.VehicleState);
            Assert.Equal(EliteSrvTypes.Nomad, viewModel.CurrentVrOverlayMode);
            Assert.True(viewModel.SystemSurvey.ShouldSuppressSurfaceNavigationForLandingGear);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshRecognizesNomadLoadedAsTheActiveVehicle()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-loaded-nomad-vm-tests-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-08-11T063600.01.log"),
                "{\"timestamp\":\"2026-08-11T11:36:59Z\",\"event\":\"LoadGame\",\"Ship\":\"Lander01\",\"Ship_Localised\":\"Nomad\",\"ShipID\":44,\"StartLanded\":true}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(root, StatusFileReader.FileName),
                "{\"timestamp\":\"2026-08-11T11:42:38Z\",\"event\":\"Status\",\"Flags\":67108864,\"Flags2\":0,\"Latitude\":16.533182,\"Longitude\":32.519001,\"Altitude\":77}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();
            viewModel.SystemSurvey.AutoHideSurfaceRadarWithoutLandingGear = true;

            Assert.Equal("Nomad", viewModel.VehicleState);
            Assert.Equal(EliteSrvTypes.Nomad, viewModel.CurrentVrOverlayMode);
            Assert.True(viewModel.SystemSurvey.ShouldSuppressSurfaceNavigationForLandingGear);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshPreservesNomadAcrossSuitLoadGameAndEmbark()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-nomad-suit-load-vm-tests-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-08-19T154645.01.log"),
                "{\"timestamp\":\"2026-08-19T20:46:42Z\",\"event\":\"Fileheader\"}\n"
                    + "{\"timestamp\":\"2026-08-19T20:47:46Z\",\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\",\"Ship\":\"Explorer_NX\",\"ShipID\":31}\n"
                    + "{\"timestamp\":\"2026-08-19T21:23:50Z\",\"event\":\"DockSRV\",\"SRVType\":\"lander01\",\"ID\":44}\n"
                    + "{\"timestamp\":\"2026-08-19T21:29:42Z\",\"event\":\"LaunchFighter\",\"ID\":44,\"PlayerControlled\":true}\n"
                    + "{\"timestamp\":\"2026-08-19T21:33:12Z\",\"event\":\"Disembark\",\"SRV\":true,\"ID\":44}\n"
                    + "{\"timestamp\":\"2026-08-19T21:35:07Z\",\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\",\"Ship\":\"ExplorationSuit_Class5\"}\n"
                    + "{\"timestamp\":\"2026-08-19T21:36:29Z\",\"event\":\"Embark\",\"SRV\":true,\"ID\":44}\n"
            );
            string statusPath = Path.Combine(root, StatusFileReader.FileName);
            await File.WriteAllTextAsync(
                statusPath,
                "{\"timestamp\":\"2026-08-19T22:03:47Z\",\"event\":\"Status\",\"Flags\":67108868,\"Flags2\":0}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();
            viewModel.SystemSurvey.AutoHideSurfaceRadarWithoutLandingGear = true;

            Assert.Equal("Nomad", viewModel.VehicleState);
            Assert.Equal(EliteSrvTypes.Nomad, viewModel.CurrentVrOverlayMode);
            Assert.False(viewModel.SystemSurvey.ShouldSuppressSurfaceNavigationForLandingGear);

            await File.WriteAllTextAsync(
                statusPath,
                "{\"timestamp\":\"2026-08-19T22:03:48Z\",\"event\":\"Status\",\"Flags\":67108864,\"Flags2\":0}"
            );
            await viewModel.RefreshAsync();

            Assert.True(viewModel.SystemSurvey.ShouldSuppressSurfaceNavigationForLandingGear);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshDoesNotPresentNomadAsAnSrvWhenOnFoot()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-nomad-surface-marker-vm-tests-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-08-19T154645.01.log"),
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\",\"Ship\":\"Explorer_NX\",\"ShipID\":31}\n"
                    + "{\"event\":\"Location\",\"StarSystem\":\"Test System\",\"SystemAddress\":42,\"Body\":\"Test System 1\",\"BodyType\":\"Planet\"}\n"
                    + "{\"event\":\"Scan\",\"ScanType\":\"Detailed\",\"SystemAddress\":42,\"BodyName\":\"Test System 1\",\"BodyID\":7,\"PlanetClass\":\"Rocky body\",\"Landable\":true,\"Radius\":1000}\n"
                    + "{\"event\":\"LaunchFighter\",\"ID\":44,\"PlayerControlled\":true}\n"
            );
            string statusPath = Path.Combine(root, StatusFileReader.FileName);
            await File.WriteAllTextAsync(
                statusPath,
                "{\"event\":\"Status\",\"Flags\":69206020,\"Flags2\":0,\"Latitude\":1,\"Longitude\":2,\"Heading\":0,\"Altitude\":0,\"BodyName\":\"Test System 1\",\"PlanetRadius\":1000}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();
            Assert.Equal("Nomad", viewModel.VehicleState);

            await File.AppendAllTextAsync(
                Path.Combine(root, "Journal.2026-08-19T154645.01.log"),
                "{\"event\":\"Touchdown\",\"StarSystem\":\"Test System\",\"SystemAddress\":42,\"Body\":\"Test System 1\",\"BodyID\":7,\"Latitude\":1,\"Longitude\":2}\n"
                    + "{\"event\":\"Disembark\",\"SRV\":true,\"ID\":44}\n"
            );
            await File.WriteAllTextAsync(
                statusPath,
                "{\"event\":\"Status\",\"Flags\":2097152,\"Flags2\":17,\"Latitude\":1.001,\"Longitude\":2,\"Heading\":0,\"Altitude\":0,\"BodyName\":\"Test System 1\",\"PlanetRadius\":1000}"
            );
            await viewModel.RefreshAsync();

            SurfaceRadarMarkerViewModel marker = Assert.Single(viewModel.SurfaceSurvey.NavigationMarkers);
            Assert.Equal(SurfaceRadarMarkerKind.Ship, marker.Kind);
            Assert.DoesNotContain(
                viewModel.SurfaceSurvey.RadarMarkers,
                candidate => candidate.Kind == SurfaceRadarMarkerKind.Srv
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshLosslesslyUpdatesImportedSystemHistoryAndRepeatState()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-history-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            string systems = Path.Combine(profile, "systems", "F123");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(systems);
            string systemPath = Path.Combine(systems, "Test_42.json");
            await File.WriteAllTextAsync(
                systemPath,
                """
                {
                  "name":"Test",
                  "address":42,
                  "firstVisited":"2026-07-20T00:00:00Z",
                  "lastVisited":"2026-07-20T00:00:00Z",
                  "futureRoot":{"keep":true},
                  "bodies":[{
                    "name":"Test 1",
                    "id":1,
                    "type":"LandableBody",
                    "planetClass":"Rocky body",
                    "surfaceTemperature":180,
                    "materials":{"iron":20},
                    "bioSignalCount":1,
                    "bookmarks":{"Aleoida":[{"latitude":1}]},
                    "organisms":[{"genus":"Aleoida","analyzed":true}]
                  }]
                }
                """
            );
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:02Z\",\"event\":\"FSSBodySignals\",\"SystemAddress\":42,\"BodyName\":\"Test 1\",\"BodyID\":1,\"Signals\":[{\"Type\":\"$SAA_SignalType_Biological;\",\"Count\":1}]}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.True(viewModel.SystemSurvey.AreBiologyOverlaysSuppressedForRepeatVisit);
            SystemScanBodySnapshot restoredBody = Assert.Single(viewModel.SystemSurvey.Snapshot.Bodies);
            Assert.Equal(SystemBodyKind.LandablePlanet, restoredBody.Kind);
            Assert.Equal("Rocky body", restoredBody.PlanetClass);
            Assert.Equal(180, restoredBody.SurfaceTemperature);
            Assert.Equal(20, restoredBody.Materials["iron"]);
            Assert.True(Assert.Single(restoredBody.Organisms).IsAnalyzed);
            JsonObject saved = JsonNode.Parse(await File.ReadAllTextAsync(systemPath))!.AsObject();
            Assert.True(saved["futureRoot"]!["keep"]!.GetValue<bool>());
            Assert.NotNull(saved["bodies"]![0]!["bookmarks"]);
            Assert.Equal("2026-07-24T10:00:01.0000000+00:00", saved["lastVisited"]!.GetValue<string>());

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:05:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"New Test\",\"SystemAddress\":84,\"StarPos\":[4,5,6]}\n"
            );
            await viewModel.RefreshAsync();

            Assert.False(viewModel.SystemSurvey.AreBiologyOverlaysSuppressedForRepeatVisit);
            Assert.True(File.Exists(Path.Combine(systems, "New Test_84.json")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshHydratesExternalBodiesWithSeparateBiologyConsent()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-data-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:02Z\",\"event\":\"Scan\",\"SystemAddress\":42,\"BodyName\":\"Test 1\",\"BodyID\":1,\"PlanetClass\":\"Rocky body\",\"Landable\":true,\"SurfaceGravity\":20}\n"
            );
            var externalState = new SystemScanState();
            externalState.Apply(ParseJournalEvent("""{"event":"Location","StarSystem":"Test","SystemAddress":42}"""));
            externalState.Apply(
                ParseJournalEvent(
                    """{"event":"Scan","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"PlanetClass":"Icy body","Landable":true,"SurfaceGravity":9,"SurfaceTemperature":180,"Materials":[{"Name":"iron","Percent":20}]}"""
                )
            );
            externalState.Apply(
                ParseJournalEvent(
                    """{"event":"FSSBodySignals","SystemAddress":42,"BodyName":"Test 1","BodyID":1,"Signals":[{"Type":"$SAA_SignalType_Biological;","Count":2}],"Genuses":[{"Genus":"$Codex_Ent_Aleoids_Genus_Name;","Genus_Localised":"Aleoida"}]}"""
                )
            );
            var external = new RecordingSystemBodyDataClient(
                new SystemBodyDataLoadResult(
                    [new SystemBodyDataProviderSnapshot("Spansh", externalState.CreateSnapshot())],
                    []
                )
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(external)
                        .WithEliteGameProcessDetector(new StubEliteGameProcessDetector(true))
            );

            viewModel.SystemSurvey.UseExternalData = false;
            await viewModel.RefreshAsync();
            Assert.Equal(0, external.CallCount);
            Assert.Equal(0, Assert.Single(viewModel.SystemSurvey.Snapshot.Bodies).SurfaceTemperature);

            viewModel.SystemSurvey.UseExternalData = true;
            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;

            Assert.Equal(1, external.CallCount);
            SystemScanBodySnapshot body = Assert.Single(viewModel.SystemSurvey.Snapshot.Bodies);
            Assert.Equal("Rocky body", body.PlanetClass);
            Assert.Equal(20, body.SurfaceGravity);
            Assert.Equal(180, body.SurfaceTemperature);
            Assert.Equal(20, body.Materials["iron"]);
            Assert.Equal(2, body.BiologicalSignalCount);
            Assert.Empty(body.Organisms);
            string savedPath = Path.Combine(profile, "systems", "F123", "Test_42.json");
            JsonObject saved = JsonNode.Parse(await File.ReadAllTextAsync(savedPath))!.AsObject();
            Assert.Equal(180, saved["bodies"]![0]!["surfaceTemperature"]!.GetValue<double>());

            await viewModel.RefreshAsync();
            Assert.Equal(1, external.CallCount);

            viewModel.SystemSurvey.UseExternalBioData = true;
            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;

            Assert.Equal(2, external.CallCount);
            Assert.Equal("Aleoida", Assert.Single(viewModel.SystemSurvey.Snapshot.Bodies[0].Organisms).GenusLocalized);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task NotIndexedExternalBodiesRetryAndStopAfterSuccess()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-retry-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            var external = new SequenceSystemBodyDataClient(
                new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"]),
                new SystemBodyDataLoadResult([], [], [])
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(external)
                        .WithEliteGameProcessDetector(new StubEliteGameProcessDetector(true))
                        .WithSystemBodyDataRetryDelay(TimeSpan.Zero)
            );

            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;
            Assert.Equal(1, external.CallCount);

            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;
            Assert.Equal(2, external.CallCount);

            await viewModel.RefreshAsync();
            Assert.Equal(2, external.CallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ExternalBodiesWaitForActiveEliteSession()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-session-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            var external = new RecordingSystemBodyDataClient(new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"]));
            var detector = new StubEliteGameProcessDetector(false);
            AppDataPaths paths = CreateAppDataPaths(root);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(external)
                        .WithEliteGameProcessDetector(detector)
                        .WithSystemBodyDataRetryDelay(TimeSpan.Zero)
            );

            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;
            Assert.Equal(0, external.CallCount);

            detector.IsGameRunning = true;
            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;
            Assert.Equal(0, external.CallCount);

            string liveJournalPath = Path.Combine(journals, "Journal.2026-07-24T110000.01.log");
            await File.WriteAllTextAsync(
                liveJournalPath,
                "{\"timestamp\":\"2026-07-24T11:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n"
            );
            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;
            Assert.Equal(0, external.CallCount);

            await File.AppendAllTextAsync(
                liveJournalPath,
                "{\"timestamp\":\"2026-07-24T11:00:01Z\",\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\",\"Ship\":\"SideWinder\"}\n"
            );
            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;
            Assert.Equal(0, external.CallCount);

            await File.AppendAllTextAsync(
                liveJournalPath,
                "{\"timestamp\":\"2026-07-24T11:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            await viewModel.RefreshAsync();
            await viewModel.PendingSystemBodyDataLoad;
            Assert.Equal(1, external.CallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task NotIndexedExternalBodiesScheduleOnlyThreeRetries()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-limit-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            var external = new RecordingSystemBodyDataClient(new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"]));
            var log = new ApplicationLogService(Path.Combine(root, "profile"));
            AppDataPaths paths = CreateAppDataPaths(root);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithApplicationLogService(log)
                        .WithSystemBodyDataClient(external)
                        .WithEliteGameProcessDetector(new StubEliteGameProcessDetector(true))
                        .WithSystemBodyDataRetryDelay(TimeSpan.Zero)
            );

            for (int attempt = 0; attempt < 7; attempt++)
            {
                await viewModel.RefreshAsync();
                await viewModel.PendingSystemBodyDataLoad;
            }

            Assert.Equal(4, external.CallCount);
            Assert.Contains(log.Entries, entry => entry.Contains("retry 1 of 3", StringComparison.Ordinal));
            Assert.Contains(
                log.Entries,
                entry =>
                    entry.Contains(
                        "automatic retries are paused until the system context changes",
                        StringComparison.Ordinal
                    )
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ExternalBodyRetryBudgetSurvivesRestartAndResetsOnReturnVisit()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-visit-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\",\"Ship\":\"SideWinder\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            AppDataPaths paths = CreateAppDataPaths(root);
            var detector = new StubEliteGameProcessDetector(true);
            var firstClient = new RecordingSystemBodyDataClient(
                new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"])
            );
            await using (
                MainWindowViewModel first = MainWindowViewModelTestBuilder.Create(
                    journals,
                    builder =>
                        builder
                            .WithAppDataPaths(paths)
                            .WithSystemBodyDataClient(firstClient)
                            .WithEliteGameProcessDetector(detector)
                            .WithSystemBodyDataRetryDelay(TimeSpan.Zero)
                )
            )
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    await first.RefreshAsync();
                    await first.PendingSystemBodyDataLoad;
                }
            }

            Assert.Equal(4, firstClient.CallCount);

            var secondClient = new RecordingSystemBodyDataClient(
                new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"])
            );
            await using MainWindowViewModel second = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(secondClient)
                        .WithEliteGameProcessDetector(detector)
                        .WithSystemBodyDataRetryDelay(TimeSpan.Zero)
            );

            await second.RefreshAsync();
            await second.PendingSystemBodyDataLoad;
            Assert.Equal(0, secondClient.CallCount);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:10:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Away\",\"SystemAddress\":84,\"StarPos\":[4,5,6]}\n"
                    + "{\"timestamp\":\"2026-07-24T10:20:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            await second.RefreshAsync();
            await second.PendingSystemBodyDataLoad;

            Assert.Equal(1, secondClient.CallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ExternalBodyRetryDelaySurvivesRestart()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-delay-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            AppDataPaths paths = CreateAppDataPaths(root);
            var detector = new StubEliteGameProcessDetector(true);
            var firstClient = new RecordingSystemBodyDataClient(
                new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"])
            );
            await using (
                MainWindowViewModel first = MainWindowViewModelTestBuilder.Create(
                    journals,
                    builder =>
                        builder
                            .WithAppDataPaths(paths)
                            .WithSystemBodyDataClient(firstClient)
                            .WithEliteGameProcessDetector(detector)
                            .WithSystemBodyDataRetryDelay(TimeSpan.FromHours(1))
                )
            )
            {
                await first.RefreshAsync();
                await first.PendingSystemBodyDataLoad;
            }

            Assert.Equal(1, firstClient.CallCount);

            var secondClient = new RecordingSystemBodyDataClient(
                new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"])
            );
            await using MainWindowViewModel second = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(secondClient)
                        .WithEliteGameProcessDetector(detector)
                        .WithSystemBodyDataRetryDelay(TimeSpan.FromHours(1))
            );

            await second.RefreshAsync();
            await second.PendingSystemBodyDataLoad;

            Assert.Equal(0, secondClient.CallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task InFlightExternalBodyAttemptSurvivesRestart()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-in-flight-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            AppDataPaths paths = CreateAppDataPaths(root);
            var detector = new StubEliteGameProcessDetector(true);
            var firstClient = new BlockingSystemBodyDataClient();
            MainWindowViewModel first = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(firstClient)
                        .WithEliteGameProcessDetector(detector)
                        .WithSystemBodyDataRetryDelay(TimeSpan.FromHours(1))
            );

            await first.RefreshAsync();
            await firstClient.FirstRequestStarted.WaitAsync(TimeSpan.FromSeconds(2));
            await first.DisposeAsync();

            var secondClient = new RecordingSystemBodyDataClient(
                new SystemBodyDataLoadResult([], [], ["EDSM", "Spansh"])
            );
            await using MainWindowViewModel second = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(secondClient)
                        .WithEliteGameProcessDetector(detector)
                        .WithSystemBodyDataRetryDelay(TimeSpan.FromHours(1))
            );

            await second.RefreshAsync();
            await second.PendingSystemBodyDataLoad;

            Assert.Equal([42], firstClient.CanceledAddresses);
            Assert.Equal(0, secondClient.CallCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task SystemChangeCancelsStaleExternalBodyRequest()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-cancel-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            var client = new BlockingSystemBodyDataClient();
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(client)
                        .WithEliteGameProcessDetector(new StubEliteGameProcessDetector(true))
                        .WithSystemBodyDataRetryDelay(TimeSpan.Zero)
            );

            await viewModel.RefreshAsync();
            await client.FirstRequestStarted.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal([42], client.RequestedAddresses);

            await viewModel.RefreshAsync();
            Assert.Equal([42], client.RequestedAddresses);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:05:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"New Test\",\"SystemAddress\":84,\"StarPos\":[4,5,6]}\n"
            );
            await viewModel.RefreshAsync();
            await client.WaitForRequestAsync(84).WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal([42, 84], client.RequestedAddresses);
            Assert.Contains(42, client.CanceledAddresses);
            Assert.Equal(84, viewModel.SystemSurvey.Snapshot.SystemAddress);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task DisposeWaitsForCanceledExternalBodyRequest()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-system-body-dispose-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"StarPos\":[1,2,3]}\n"
            );
            var client = new BlockingSystemBodyDataClient();
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithSystemBodyDataClient(client)
                        .WithEliteGameProcessDetector(new StubEliteGameProcessDetector(true))
            );

            await viewModel.RefreshAsync();
            Task pendingLoad = viewModel.PendingSystemBodyDataLoad;

            await viewModel.DisposeAsync();

            Assert.True(pendingLoad.IsCompletedSuccessfully);
            Assert.Equal([42], client.CanceledAddresses);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task DisposePreservesSingleCleanupFailure()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-disposal-failure-vm-tests-{Guid.NewGuid():N}");
        try
        {
            var expected = new InvalidOperationException("inference disposal failed");
            var inference = new StubFirstFootfallInferenceService(
                new FirstFootfallInferenceResult(FirstFootfallInferenceOutcome.Disabled, 0, 0, null),
                expected
            );
            MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                configuredJournalDirectory: null,
                builder =>
                    builder.WithAppDataPaths(CreateAppDataPaths(root)).WithFirstFootfallInferenceService(inference)
            );

            InvalidOperationException actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                viewModel.DisposeAsync().AsTask()
            );

            Assert.Same(expected, actual);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task DisposeAggregatesMultipleCleanupFailures()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-disposal-aggregate-vm-tests-{Guid.NewGuid():N}");
        try
        {
            var inferenceFailure = new InvalidOperationException("inference disposal failed");
            var publisherFailure = new InvalidOperationException("publisher disposal failed");
            var inference = new StubFirstFootfallInferenceService(
                new FirstFootfallInferenceResult(FirstFootfallInferenceOutcome.Disabled, 0, 0, null),
                inferenceFailure
            );
            MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                configuredJournalDirectory: null,
                builder =>
                    builder
                        .WithAppDataPaths(CreateAppDataPaths(root))
                        .WithFirstFootfallInferenceService(inference)
                        .WithInaraPublisher(new ThrowingInaraPublisher(publisherFailure))
            );

            AggregateException actual = await Assert.ThrowsAsync<AggregateException>(() =>
                viewModel.DisposeAsync().AsTask()
            );

            Assert.Equal([inferenceFailure, publisherFailure], actual.InnerExceptions);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshFeedsHumanSettlementJournalAndStatusPipeline()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-human-site-main-tests-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-07-25T030000.01.log"),
                "{\"timestamp\":\"2026-07-25T03:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-25T03:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test System\",\"SystemAddress\":42,\"StarPos\":[1,2,3],\"Body\":\"Test System 1\",\"BodyType\":\"Planet\"}\n"
                    + "{\"timestamp\":\"2026-07-25T03:00:02Z\",\"event\":\"Loadout\",\"Ship\":\"sidewinder\"}\n"
                    + "{\"timestamp\":\"2026-07-25T03:00:03Z\",\"event\":\"ApproachSettlement\",\"Name\":\"Haberlandt Survey\",\"Name_Localised\":\"Haberlandt Survey\",\"MarketID\":12345,\"SystemAddress\":42,\"BodyID\":3,\"BodyName\":\"Test System 1\",\"Latitude\":0,\"Longitude\":0,\"StationEconomy\":\"$economy_Agri;\",\"StationEconomy_Localised\":\"Agriculture\",\"StationFaction\":{\"Name\":\"Raven Colonial\",\"FactionState\":\"Boom\"},\"StationGovernment\":\"$government_Democracy;\",\"StationGovernment_Localised\":\"Democracy\",\"StationServices\":[\"dock\",\"refuel\"]}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(root, StatusFileReader.FileName),
                "{\"timestamp\":\"2026-07-25T03:00:04Z\",\"event\":\"Status\",\"Flags\":2097152,\"Flags2\":32785,\"Latitude\":0,\"Longitude\":0,\"Heading\":0,\"Altitude\":10,\"PlanetRadius\":6000000}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.NotNull(viewModel.HumanSite.ActiveSite);
            Assert.Equal("Haberlandt Survey", viewModel.HumanSite.SiteName);
            Assert.True(viewModel.HumanSite.ShouldShow);
            Assert.True(File.Exists(Path.Combine(paths.DataDirectory, "systems", "F123", "Test System_42.json")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Replays Codex firsts and disposes background session work before deleting the profile fixture.</summary>
    [Fact]
    public async Task RefreshReplaysCommanderCodexFirstsToLegacyLedgers()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-codex-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Sol\",\"SystemAddress\":10477373803,\"StarPos\":[0,0,0]}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:02Z\",\"event\":\"CodexEntry\",\"EntryID\":2310101,\"SystemAddress\":10477373803,\"BodyID\":3}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.Contains("2 Commander Codex ledger entries", viewModel.CommanderCodexStatusMessage);
            Assert.Contains("2 files", viewModel.CommanderCodexStatusMessage);
            var store = new CommanderCodexStore(profile);
            CommanderCodexLoadResult global = await store.LoadAsync("F123", "Drew");
            CommanderCodexFirst first = Assert.Single(global.Data!.Firsts).Value;
            Assert.Equal(10477373803, first.SystemAddress);
            Assert.Equal(3, first.BodyId);
            Assert.Single(Directory.GetFiles(profile, "F123-codex-*.json"));
            Assert.Equal("F123", viewModel.CodexBingo.SelectedCommander?.FrontierId);
            Assert.Equal(1, viewModel.CodexBingo.DiscoveredCount);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshConnectsFollowedRouteAndLiveFsdProgress()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-live-route-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Location\",\"StarSystem\":\"Sol\","
                    + "\"SystemAddress\":1,\"StarPos\":[0,0,0]}\n"
            );
            var store = new FollowRouteStore(profile);
            await store.SaveAsync(
                new FollowRouteDocument(
                    "F123",
                    store.GetPath("F123"),
                    true,
                    true,
                    0,
                    [
                        new FollowRouteHop("Sol", 1, new GalacticCoordinate(0, 0, 0), null, false, false),
                        new FollowRouteHop("Second", 2, new GalacticCoordinate(3, 4, 0), null, false, false),
                    ]
                )
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.Equal("Second", viewModel.Route.NextHopName);
            Assert.Equal(1, viewModel.Route.ReachedCount);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T12:00:00Z\","
                    + "\"event\":\"FSDJump\",\"StarSystem\":\"Second\","
                    + "\"SystemAddress\":2,\"StarPos\":[3,4,0]}\n"
            );
            await viewModel.RefreshAsync();

            Assert.True(viewModel.Route.IsComplete);
            Assert.False(viewModel.Route.IsActive);
            Assert.Equal(2, viewModel.Route.ReachedCount);
            Assert.True((await store.LoadAsync("F123")).Route!.IsComplete);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshConnectsPersistedBoxelSearchRouteAndLiveCompletion()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-live-boxel-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Location\",\"StarSystem\":\"Praea Euq IL-P c5-0\","
                    + "\"SystemAddress\":100,\"StarPos\":[1,2,3]}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(journals, NavRouteFileReader.FileName),
                "{\"event\":\"NavRoute\",\"Route\":[{"
                    + "\"StarSystem\":\"Praea Euq IL-P c5-1\","
                    + "\"SystemAddress\":101,\"StarPos\":[4,5,6]}]}"
            );
            var store = new CommanderProfileStore(profile);
            var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
            await store.SaveBoxelSearchAsync(
                "F123",
                "Drew",
                true,
                new BoxelSearchSnapshot
                {
                    Active = true,
                    TopBoxel = top,
                    StartedOn = DateTimeOffset.Parse(
                        "2026-07-01T00:00:00Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    ),
                    Current = top,
                    CurrentCount = 2,
                    LowMassCode = 'c',
                    CompletedPrefixes = [],
                    AutoCopy = true,
                    Collapsed = false,
                    SkipAlreadyVisited = false,
                    SkipKnownToSpansh = false,
                    CompletionMode = BoxelCompletionMode.EnterSystem,
                }
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithBoxelSystemResolver(new StubBoxelResolver([BoxelObservation("Praea Euq IL-P c5-0", 100)]))
            );

            await viewModel.RefreshAsync();

            Assert.True(viewModel.BoxelSearch.IsActive);
            Assert.Equal(2, viewModel.BoxelSearch.Systems.Count);
            Assert.True(viewModel.BoxelSearch.Systems[1].IsKnown);
            Assert.False(viewModel.BoxelSearch.Systems[1].IsComplete);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T12:00:00Z\",\"event\":\"FSDJump\","
                    + "\"StarSystem\":\"Praea Euq IL-P c5-1\","
                    + "\"SystemAddress\":101,\"StarPos\":[4,5,6]}\n"
            );
            await viewModel.RefreshAsync();

            Assert.True(viewModel.BoxelSearch.Systems[1].IsComplete);
            Assert.Equal("Praea Euq IL-P c5-0", viewModel.BoxelSearch.NextSystem);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ExplorationUsesImportedTotalsThenPersistsNewEventsAndReset(bool isLive, bool hasOdyssey)
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-exploration-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(profile);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                $$"""{"timestamp":"2026-07-24T10:00:00Z","event":"Fileheader","Odyssey":{{(isLive ? "true" : "false")}}}"""
                    + "\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + $$"""{"timestamp":"2026-07-24T10:00:01Z","event":"LoadGame","Commander":"Drew","FID":"F123","Odyssey":{{(hasOdyssey ? "true" : "false")}}}"""
                    + "\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:02Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}\n"
            );
            var store = new CommanderProfileStore(profile);
            await store.SaveExplorationAsync(
                "F123",
                "Drew",
                isOdyssey: isLive,
                new ExplorationSnapshot(1000, 100, 10, 2, 3, 4, new Dictionary<string, long> { ["Alpha"] = 400 })
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.Equal("10", viewModel.ExplorationJumps);
            Assert.Equal("100.0 ly", viewModel.ExplorationDistance);
            Assert.Equal("1,000 CR", viewModel.EstimatedExplorationValue);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:00:03Z\",\"event\":\"SellExplorationData\",\"Systems\":[\"Alpha\"],\"Discovered\":[\"Alpha\"]}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal("600 CR", viewModel.EstimatedExplorationValue);
            CommanderProfileLoadResult saved = await store.LoadAsync("F123", isOdyssey: isLive);
            Assert.Equal(600, saved.Data!.Exploration.EstimatedRewards);
            Assert.Null(saved.Data.Exploration.EstimatedRewardsBySystem);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-24T10:00:04Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:05Z\",\"event\":\"FSDJump\",\"JumpDist\":5.25}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal("11", viewModel.ExplorationJumps);
            Assert.Equal("105.2 ly", viewModel.ExplorationDistance);
            saved = await store.LoadAsync("F123", isOdyssey: isLive);
            Assert.Equal(11, saved.Data!.Exploration.JumpCount);
            Assert.Equal(105.25, saved.Data.Exploration.DistanceTravelled);

            await viewModel.ResetExplorationAsync();
            Assert.True(viewModel.IsResetExplorationPending);
            await viewModel.ResetExplorationAsync();

            Assert.False(viewModel.IsResetExplorationPending);
            Assert.Equal("0", viewModel.ExplorationJumps);
            saved = await store.LoadAsync("F123", isOdyssey: isLive);
            Assert.Equal(ExplorationSnapshot.Empty, saved.Data!.Exploration);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ExobiologyUsesImportedStateThenPersistsLiveScanAndClear()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-exobiology-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(profile);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            const string variant = "$Codex_Ent_Aleoids_01_B_Name;";
            const string species = "$Codex_Ent_Aleoids_01_Name;";
            const string genus = "$Codex_Ent_Aleoids_Genus_Name;";
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Log\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":123,\"Body\":1}}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Sample\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":123,\"Body\":1}}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Analyse\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":123,\"Body\":1}}\n"
            );
            var store = new CommanderProfileStore(profile);
            await store.SaveExobiologyAsync(
                "F123",
                "Drew",
                true,
                new ExobiologySnapshot(null, null, null, 500, ["999_1_2310101_500_False"], 0)
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            Assert.Equal("500 CR", viewModel.UnclaimedBioRewards);
            Assert.Equal("1 organism", viewModel.UnclaimedBioScans);

            await File.AppendAllTextAsync(
                journalPath,
                $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Log\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":456,\"Body\":2}}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Sample\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":456,\"Body\":2}}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Analyse\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":456,\"Body\":2}}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal("7,253,000 CR", viewModel.UnclaimedBioRewards);
            Assert.Equal("2 organisms", viewModel.UnclaimedBioScans);
            CommanderProfileLoadResult saved = await store.LoadAsync("F123", true);
            Assert.Equal(7_253_000, saved.Data!.Exobiology.OrganicRewards);
            Assert.Equal(2, saved.Data.Exobiology.ScannedBioEntryIds.Count);

            await viewModel.ResetExobiologyAsync();
            Assert.True(viewModel.IsResetExobiologyPending);
            await viewModel.ResetExobiologyAsync();

            Assert.False(viewModel.IsResetExobiologyPending);
            Assert.Equal("0 CR", viewModel.UnclaimedBioRewards);
            saved = await store.LoadAsync("F123", true);
            Assert.Equal(0, saved.Data!.Exobiology.OrganicRewards);
            Assert.Empty(saved.Data.Exobiology.ScannedBioEntryIds);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ClearSurfaceTrackersCommandUpdatesExobiologyStatus()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-clear-surface-trackers-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(profile);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-24T100000.01.log"),
                "{\"timestamp\":\"2026-07-24T10:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-07-24T10:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );
            Assert.NotNull(viewModel.ClearSurfaceTrackersCommand);
            Assert.False(
                viewModel.ClearSurfaceTrackersCommand.CanExecute(null),
                "Command should stay disabled until a commander profile is loaded."
            );

            await viewModel.RefreshAsync();

            Assert.True(
                viewModel.ClearSurfaceTrackersCommand.CanExecute(null),
                "Command must raise CanExecuteChanged after profile load."
            );

            await viewModel.ClearSurfaceTrackersAsync();

            Assert.Contains("required", viewModel.ExobiologyStatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.ExobiologyStatusMessage));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task FirstFootfallGlobalActionUpdatesAndPersistsOrganicRewards()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-first-footfall-action-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            const string variant = "$Codex_Ent_Aleoids_01_B_Name;";
            const string species = "$Codex_Ent_Aleoids_01_Name;";
            const string genus = "$Codex_Ent_Aleoids_Genus_Name;";
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-25T120000.01.log"),
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"Population\":0}\n"
                    + "{\"event\":\"Scan\",\"SystemAddress\":42,\"BodyName\":\"Test 1\",\"BodyID\":7,\"PlanetClass\":\"Rocky body\",\"WasFootfalled\":true}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Log\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":7}}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Sample\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":7}}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Analyse\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":7}}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );
            await viewModel.RefreshAsync();
            Assert.Equal("Not first footfall", viewModel.BioFirstFootfall);
            string originalReward = viewModel.UnclaimedBioRewards;

            Assert.True(await viewModel.ToggleCurrentBodyFirstFootfallAsync());

            Assert.Equal("Confirmed; 5x reward applies", viewModel.BioFirstFootfall);
            Assert.NotEqual(originalReward, viewModel.UnclaimedBioRewards);
            CommanderProfileLoadResult saved = await new CommanderProfileStore(profile).LoadAsync("F123", true);
            Assert.All(saved.Data!.Exobiology.ScannedBioEntryIds, entry => Assert.EndsWith("_True", entry));

            Assert.True(await viewModel.ToggleCurrentBodyFirstFootfallAsync());
            Assert.Equal("Not first footfall", viewModel.BioFirstFootfall);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LiveFirstFootfallTextCommandCanTargetAnotherBody()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-first-footfall-text-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:03Z\",\"event\":\"Scan\",\"SystemAddress\":42,\"BodyName\":\"Test 1\",\"BodyID\":1,\"PlanetClass\":\"Rocky body\",\"WasFootfalled\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:04Z\",\"event\":\"Scan\",\"SystemAddress\":42,\"BodyName\":\"Test 2\",\"BodyID\":2,\"PlanetClass\":\"Rocky body\",\"WasFootfalled\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:05Z\",\"event\":\"ApproachBody\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"Body\":\"Test 1\",\"BodyID\":1}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );
            await viewModel.RefreshAsync();
            Assert.Equal(1, viewModel.SystemSurvey.Snapshot.CurrentBodyId);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:06Z\",\"event\":\"SendText\",\"Message\":\".ff 2\"}\n"
            );
            await viewModel.RefreshAsync();

            Assert.False(viewModel.SystemSurvey.Snapshot.Bodies.Single(body => body.BodyId == 1).IsFirstFootfall);
            Assert.True(viewModel.SystemSurvey.Snapshot.Bodies.Single(body => body.BodyId == 2).IsFirstFootfall);
            string systemPath = Assert.Single(
                Directory.GetFiles(Path.Combine(profile, "systems"), "*.json", SearchOption.AllDirectories)
            );
            JsonArray bodies = JsonNode.Parse(await File.ReadAllTextAsync(systemPath))!["bodies"]!.AsArray();
            Assert.True(bodies.Single(body => body!["id"]!.GetValue<int>() == 2)!["firstFootFall"]!.GetValue<bool>());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData("Named World", 2)]
    [InlineData("Named World 2", 1)]
    public async Task LiveFirstFootfallCommandResolvesSharedNamesToTheMatchingPlanet(
        string currentBodyName,
        int expectedBodyId
    )
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-first-footfall-shared-name-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                $$"""
                {"timestamp":"2026-07-25T12:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-07-25T12:00:01Z","event":"Commander","Name":"Test","FID":"F123"}
                {"timestamp":"2026-07-25T12:00:02Z","event":"Location","StarSystem":"Named World","SystemAddress":42}
                {"timestamp":"2026-07-25T12:00:03Z","event":"Scan","SystemAddress":42,"BodyName":"Named World","BodyID":0,"StarType":"K"}
                {"timestamp":"2026-07-25T12:00:04Z","event":"Scan","SystemAddress":42,"BodyName":"Named World","BodyID":1,"PlanetClass":"Rocky body","Landable":true}
                {"timestamp":"2026-07-25T12:00:05Z","event":"Scan","SystemAddress":42,"BodyName":"{{currentBodyName}}","BodyID":2,"PlanetClass":"Rocky body","Landable":true}
                {"timestamp":"2026-07-25T12:00:06Z","event":"ApproachBody","StarSystem":"Named World","SystemAddress":42,"Body":"{{currentBodyName}}","BodyID":2}
                """ + "\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );
            await viewModel.RefreshAsync();
            Assert.Equal(2, viewModel.SystemSurvey.Snapshot.CurrentBodyId);

            await File.AppendAllTextAsync(
                journalPath,
                """{"timestamp":"2026-07-25T12:00:07Z","event":"SendText","Message":".ff Named World"}""" + "\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(
                [expectedBodyId],
                viewModel.SystemSurvey.Snapshot.Bodies.Where(body => body.IsFirstFootfall).Select(body => body.BodyId)
            );
            string systemPath = Assert.Single(
                Directory.GetFiles(Path.Combine(profile, "systems"), "*.json", SearchOption.AllDirectories)
            );
            JsonArray bodies = JsonNode.Parse(await File.ReadAllTextAsync(systemPath))!["bodies"]!.AsArray();
            Assert.Equal(
                [expectedBodyId],
                bodies
                    .Where(body => body?["firstFootFall"]?.GetValue<bool>() == true)
                    .Select(body => body!["id"]!.GetValue<int>())
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task DesktopTextCommandsAreLiveOnlyAndUsePlatformBoundaries()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-desktop-text-commands-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            string screenshots = Path.Combine(root, "screenshots");
            string systemScreenshots = Path.Combine(screenshots, "Test");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(systemScreenshots);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:03Z\",\"event\":\"ApproachSettlement\",\"Name\":\"Haberlandt Survey\",\"MarketID\":12345,\"SystemAddress\":42,\"BodyID\":3,\"BodyName\":\"Test 1\",\"Latitude\":-12.5,\"Longitude\":44.25,\"StationEconomy\":\"$economy_Agri;\",\"StationEconomy_Localised\":\"Agriculture\",\"StationServices\":[\"dock\"]}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:04Z\",\"event\":\"SendText\",\"Message\":\".imgs\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:05Z\",\"event\":\"SendText\",\"Message\":\"!\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:06Z\",\"event\":\"SendText\",\"Message\":\".kill\"}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            new ScreenshotProcessingSettingsStore(paths.UiSettingsPath).Save(
                ScreenshotProcessingPreferences.CreateDefaults() with
                {
                    TargetFolder = screenshots,
                }
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );
            DirectoryInfo? launchedDirectory = null;
            int shutdownCount = 0;
            viewModel.SetJournalCommandPlatformServices(
                directory =>
                {
                    launchedDirectory = directory;
                    return Task.FromResult(true);
                },
                () =>
                {
                    shutdownCount++;
                    return Task.CompletedTask;
                },
                _ => Task.CompletedTask
            );

            await viewModel.RefreshAsync();

            Assert.Null(launchedDirectory);
            Assert.Equal(0, shutdownCount);
            Assert.False(viewModel.GroundTarget.IsTargetActive);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:07Z\",\"event\":\"SendText\",\"Message\":\".imgs\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:08Z\",\"event\":\"SendText\",\"Message\":\"!\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:09Z\",\"event\":\"SendText\",\"Message\":\".kill\"}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(Path.GetFullPath(systemScreenshots), launchedDirectory?.FullName);
            Assert.Equal(1, shutdownCount);
            Assert.True(viewModel.GroundTarget.IsTargetActive);
            Assert.Equal(-12.5, double.Parse(viewModel.GroundTarget.TargetLatitude, CultureInfo.CurrentCulture));
            Assert.Equal(44.25, double.Parse(viewModel.GroundTarget.TargetLongitude, CultureInfo.CurrentCulture));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task DeveloperMeasurementCommandsUsePortableGeometryAndClipboard()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-developer-measurement-commands-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            const string shipType = "test_measurement_ship";
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + $"{{\"timestamp\":\"2026-07-25T12:00:02Z\",\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\",\"Ship\":\"{shipType}\"}}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:03Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:04Z\",\"event\":\"ApproachSettlement\",\"Name\":\"Haberlandt Survey\",\"MarketID\":12345,\"SystemAddress\":42,\"BodyID\":3,\"BodyName\":\"Test 1\",\"Latitude\":-12.5,\"Longitude\":44.25,\"StationEconomy\":\"$economy_Agri;\",\"StationEconomy_Localised\":\"Agriculture\",\"StationServices\":[\"dock\"]}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Status.json"),
                "{\"event\":\"Status\",\"Flags\":69206016,\"Flags2\":0,\"Latitude\":-12.49,\"Longitude\":44.26,\"Heading\":90,\"Altitude\":10,\"BodyName\":\"Test 1\",\"PlanetRadius\":1000}"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            await new GroundTargetSettingsStore(profile).SaveAsync(
                new GroundTargetSnapshot(true, new SurfaceCoordinate(-12.5, 44.25))
            );
            await new HumanSiteKnowledgeStore(profile).SaveAsync(
                new HumanSiteKnowledgeContext("F123", "Drew", "Test", 42, null, 1000),
                new HumanSiteLiveSnapshot(
                    "Haberlandt Survey",
                    "Haberlandt Survey",
                    12345,
                    42,
                    3,
                    "Test 1",
                    new HumanSiteSurfaceLocation(-12.5, 44.25),
                    HumanSiteEconomy.Agriculture,
                    "$economy_Agri;",
                    "Agriculture",
                    string.Empty,
                    null,
                    string.Empty,
                    string.Empty,
                    ["dock"],
                    "OnFootSettlement",
                    HumanSiteLandingPads.Empty,
                    1,
                    null,
                    30,
                    HumanSiteDockingStatus.None,
                    0,
                    null,
                    false,
                    DateTimeOffset.Parse(
                        "2026-07-25T12:00:04Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    ),
                    DateTimeOffset.Parse(
                        "2026-07-25T12:00:04Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    )
                ),
                HumanSiteGeometrySource.ManualFoot
            );
            var log = new ApplicationLogService(profile);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithApplicationLogService(log)
            );
            var clipboardWrites = new List<string>();
            viewModel.SetJournalCommandPlatformServices(
                null,
                null,
                text =>
                {
                    clipboardWrites.Add(text);
                    return Task.CompletedTask;
                }
            );
            await viewModel.RefreshAsync();
            Assert.Equal(30, viewModel.HumanSite.ActiveSite?.Heading);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:05Z\",\"event\":\"SendText\",\"Message\":\"@@\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:06Z\",\"event\":\"SendText\",\"Message\":\"!!\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:07Z\",\"event\":\"SendText\",\"Message\":\"..\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:08Z\",\"event\":\"SendText\",\"Message\":\"//\"}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Collection(
                clipboardWrites,
                text =>
                {
                    Assert.Contains(shipType, text);
                    Assert.Contains("HumanSiteMapPoint", text);
                },
                text =>
                {
                    Assert.StartsWith("\"offset\":", text);
                    Assert.Contains("\"rot\": 60", text);
                },
                text => Assert.StartsWith("{ \"X\":", text)
            );
            Assert.NotEqual(default, HumanSiteVehicleOffsets.Find(shipType));
            Assert.Contains("Settlement offset comparison:", log.Text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LiveFirstFootfallInferenceSynchronizesBothLegacyStores()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-first-footfall-inference-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"Population\":0}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            var inference = new StubFirstFootfallInferenceService(
                new FirstFootfallInferenceResult(FirstFootfallInferenceOutcome.Detected, 0.004, 2, null)
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithFirstFootfallInferenceService(inference)
            );
            await viewModel.RefreshAsync();
            Assert.Equal(0, inference.CallCount);

            await File.AppendAllTextAsync(
                journalPath,
                "{\"timestamp\":\"2026-07-25T12:00:03Z\",\"event\":\"Disembark\",\"SystemAddress\":42,\"Body\":\"Test 1\",\"BodyID\":1,\"OnPlanet\":true,\"OnStation\":false}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(1, inference.CallCount);
            Assert.True(Assert.Single(viewModel.SystemSurvey.Snapshot.Bodies).IsFirstFootfall);
            string systemPath = Assert.Single(
                Directory.GetFiles(Path.Combine(profile, "systems"), "*.json", SearchOption.AllDirectories)
            );
            JsonObject system = JsonNode.Parse(await File.ReadAllTextAsync(systemPath))!.AsObject();
            Assert.True(system["bodies"]![0]!["firstFootFall"]!.GetValue<bool>());

            const string variant = "$Codex_Ent_Aleoids_01_B_Name;";
            const string species = "$Codex_Ent_Aleoids_01_Name;";
            const string genus = "$Codex_Ent_Aleoids_Genus_Name;";
            await File.AppendAllTextAsync(
                journalPath,
                $"{{\"timestamp\":\"2026-07-25T12:00:04Z\",\"event\":\"ScanOrganic\",\"ScanType\":\"Log\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":1}}\n"
                    + $"{{\"timestamp\":\"2026-07-25T12:00:05Z\",\"event\":\"ScanOrganic\",\"ScanType\":\"Sample\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":1}}\n"
                    + $"{{\"timestamp\":\"2026-07-25T12:00:06Z\",\"event\":\"ScanOrganic\",\"ScanType\":\"Analyse\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":1}}\n"
            );
            await viewModel.RefreshAsync();
            CommanderProfileLoadResult saved = await new CommanderProfileStore(profile).LoadAsync("F123", true);
            Assert.All(saved.Data!.Exobiology.ScannedBioEntryIds, entry => Assert.EndsWith("_True", entry));

            Assert.True(await viewModel.ToggleCurrentBodyFirstFootfallAsync());
            saved = await new CommanderProfileStore(profile).LoadAsync("F123", true);
            Assert.All(saved.Data!.Exobiology.ScannedBioEntryIds, entry => Assert.EndsWith("_False", entry));
            system = JsonNode.Parse(await File.ReadAllTextAsync(systemPath))!.AsObject();
            Assert.False(system["bodies"]![0]!["firstFootFall"]!.GetValue<bool>());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledMonitorPersistsConsumedExplorationAndExobiologyBeforeStoppingPublication(
        bool cancelBeforeReducers
    )
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-canceled-journal-projection-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            string screenshots = Path.Combine(root, "screenshots");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(Path.Combine(screenshots, "Test"));
            string journalPath = Path.Combine(journals, "Journal.2026-10-07T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-10-07T12:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-10-07T12:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
                {"timestamp":"2026-10-07T12:00:02Z","event":"Location","StarSystem":"Test","SystemAddress":42,"StarPos":[1,2,3],"Population":0}

                """
            );
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var inference = new StubFirstFootfallInferenceService(
                new FirstFootfallInferenceResult(FirstFootfallInferenceOutcome.Detected, 0.004, 2, null),
                whenDetected: cancelBeforeReducers ? null : cancellation.Cancel
            );
            var publisher = new RecordingEddnPublisher();
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            new ScreenshotProcessingSettingsStore(paths.UiSettingsPath).Save(
                ScreenshotProcessingPreferences.CreateDefaults() with
                {
                    TargetFolder = screenshots,
                }
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithFirstFootfallInferenceService(inference)
                        .WithEddnPublisher(publisher)
            );
            viewModel.SetJournalCommandPlatformServices(
                _ =>
                {
                    if (cancelBeforeReducers)
                    {
                        cancellation.Cancel();
                    }
                    return Task.FromResult(true);
                },
                null,
                null
            );
            await viewModel.RefreshAsync();
            int publicationsBefore = publisher.Calls.Count;
            await File.AppendAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-10-07T12:00:03Z","event":"SendText","Message":".imgs"}
                {"timestamp":"2026-10-07T12:00:03Z","event":"StartJump","JumpType":"Hyperspace"}
                {"timestamp":"2026-10-07T12:00:04Z","event":"FSDJump","StarSystem":"Test","SystemAddress":42,"StarPos":[1,2,3],"JumpDist":5.25,"Population":0}
                {"timestamp":"2026-10-07T12:00:05Z","event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test 2","BodyID":2,"PlanetClass":"Rocky body","Landable":true,"Radius":1000}
                {"timestamp":"2026-10-07T12:00:06Z","event":"Disembark","SystemAddress":42,"Body":"Test 1","BodyID":1,"OnPlanet":true,"OnStation":false}
                {"timestamp":"2026-10-07T12:00:07Z","event":"ScanOrganic","ScanType":"Log","Genus":"$Codex_Ent_Aleoids_Genus_Name;","Species":"$Codex_Ent_Aleoids_01_Name;","Variant":"$Codex_Ent_Aleoids_01_B_Name;","SystemAddress":42,"Body":1}
                {"timestamp":"2026-10-07T12:00:08Z","event":"ScanOrganic","ScanType":"Sample","Genus":"$Codex_Ent_Aleoids_Genus_Name;","Species":"$Codex_Ent_Aleoids_01_Name;","Variant":"$Codex_Ent_Aleoids_01_B_Name;","SystemAddress":42,"Body":1}
                {"timestamp":"2026-10-07T12:00:09Z","event":"ScanOrganic","ScanType":"Analyse","Genus":"$Codex_Ent_Aleoids_Genus_Name;","Species":"$Codex_Ent_Aleoids_01_Name;","Variant":"$Codex_Ent_Aleoids_01_B_Name;","SystemAddress":42,"Body":1}

                """
            );

            await viewModel.MonitorAsync(cancellationToken: cancellation.Token);

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(cancelBeforeReducers ? 0 : 1, inference.CallCount);
            CommanderProfileLoadResult saved = await new CommanderProfileStore(profile).LoadAsync("F123", true);
            Assert.Equal(1, saved.Data!.Exploration.JumpCount);
            Assert.Equal(5.25, saved.Data.Exploration.DistanceTravelled);
            Assert.NotEmpty(saved.Data.Exobiology.ScannedBioEntryIds);
            Assert.Equal(publicationsBefore, publisher.Calls.Count);
            string systemPath = Assert.Single(
                Directory.GetFiles(Path.Combine(profile, "systems"), "*.json", SearchOption.AllDirectories)
            );
            JsonObject system = JsonNode.Parse(await File.ReadAllTextAsync(systemPath))!.AsObject();
            JsonArray bodies = system["bodies"]!.AsArray();
            Assert.Equal(2, bodies.Count);
            Assert.Equal(!cancelBeforeReducers, bodies[0]!["firstFootFall"]!.GetValue<bool>());
            Assert.Equal("Test 2", bodies[1]!["name"]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task BootstrapReplayNeverRunsFirstFootfallInference()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-first-footfall-bootstrap-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-25T120000.01.log"),
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-07-25T12:00:02Z\",\"event\":\"Location\",\"StarSystem\":\"Test\",\"SystemAddress\":42,\"Population\":0}\n"
                    + "{\"event\":\"Disembark\",\"SystemAddress\":42,\"Body\":\"Test 1\",\"BodyID\":1,\"OnPlanet\":true,\"OnStation\":false}\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            var inference = new StubFirstFootfallInferenceService(
                new FirstFootfallInferenceResult(FirstFootfallInferenceOutcome.Detected, 1, 1, null)
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithFirstFootfallInferenceService(inference)
            );

            await viewModel.RefreshAsync();

            Assert.Equal(0, inference.CallCount);
            Assert.False(Assert.Single(viewModel.SystemSurvey.Snapshot.Bodies).IsFirstFootfall);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LiveOrganicSamplesPopulateGroundedSurfaceHistory()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-surface-history-vm-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            const string variant = "$Codex_Ent_Aleoids_01_B_Name;";
            const string species = "$Codex_Ent_Aleoids_01_Name;";
            const string genus = "$Codex_Ent_Aleoids_Genus_Name;";
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Location\",\"StarSystem\":\"Test System\",\"SystemAddress\":42}\n"
                    + "{\"event\":\"Scan\",\"ScanType\":\"Detailed\",\"SystemAddress\":42,\"BodyName\":\"Test System 1\",\"BodyID\":7,\"PlanetClass\":\"Rocky body\",\"Landable\":true,\"Radius\":1000}\n"
                    + $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Log\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":7}}\n"
            );
            string statusPath = Path.Combine(journals, "Status.json");
            await WriteSurfaceStatusAsync(statusPath, 1, 2);
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();
            await WriteSurfaceStatusAsync(statusPath, 2, 3);
            await File.AppendAllTextAsync(
                journalPath,
                $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Sample\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":7}}\n"
            );
            await viewModel.RefreshAsync();
            await WriteSurfaceStatusAsync(statusPath, 3, 4);
            await File.AppendAllTextAsync(
                journalPath,
                $"{{\"event\":\"ScanOrganic\",\"ScanType\":\"Analyse\",\"Genus\":\"{genus}\",\"Species\":\"{species}\",\"Variant\":\"{variant}\",\"SystemAddress\":42,\"Body\":7}}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(3, viewModel.SurfaceSurvey.CurrentSurface!.BioScans.Count);
            Assert.True(viewModel.SurfaceSurvey.ShouldShow);
            Assert.Equal(
                [new SurfaceCoordinate(3, 4), new SurfaceCoordinate(1, 2), new SurfaceCoordinate(2, 3)],
                viewModel.SurfaceSurvey.CurrentSurface.BioScans.Select(scan => scan.Location)
            );

            await File.AppendAllTextAsync(journalPath, "{\"event\":\"Died\"}\n");
            await viewModel.RefreshAsync();

            Assert.All(viewModel.SurfaceSurvey.CurrentSurface.BioScans, scan => Assert.Equal("Died", scan.Status));
            CommanderProfileLoadResult savedProfile = await new CommanderProfileStore(profile).LoadAsync("F123", true);
            Assert.Empty(savedProfile.Data!.Exobiology.ScannedBioEntryIds);
            viewModel.SurfaceSurvey.Dispose();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ScreenshotsProcessOnlyAfterBootstrapReplay()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-screenshot-monitor-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Screenshot\",\"Filename\":\"\\\\ED_Pictures\\\\old.bmp\"}\n"
            );
            var paths = new AppDataPaths(Path.Combine(root, "config"), profile, Path.Combine(root, "cache"), []);
            var processor = new CountingScreenshotProcessor();
            await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithScreenshotProcessingService(processor)
            );

            await viewModel.RefreshAsync();

            Assert.Equal(0, processor.CallCount);
            await File.AppendAllTextAsync(
                journalPath,
                "{\"event\":\"Screenshot\",\"Filename\":\"\\\\ED_Pictures\\\\new.bmp\"}\n"
            );
            await viewModel.RefreshAsync();

            Assert.Equal(1, processor.CallCount);
            Assert.Equal("Drew", processor.CommanderName);
            Assert.Equal(
                "new.bmp",
                Path.GetFileName(
                    Assert.Single(processor.Events).Payload.GetProperty("Filename").GetString()!.Replace('\\', '/')
                )
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ScreenshotConversionFindsItsSourceFromTheConfiguredProtonJournal()
    {
        using var temp = new ProfileSyncTestRoot();
        string profile = Path.Combine(temp.Paths.DataDirectory, "proton", "drive_c", "users", "steamuser");
        string journals = Path.Combine(profile, "Saved Games", "Frontier Developments", "Elite Dangerous");
        string pictures = Path.Combine(profile, "Pictures", "Frontier Developments", "Elite Dangerous");
        Directory.CreateDirectory(journals);
        Directory.CreateDirectory(pictures);
        string journalPath = Path.Combine(journals, "Journal.2026-11-03T050000.01.log");
        await File.WriteAllTextAsync(journalPath, """{"event":"Commander","FID":"F123","Name":"Test"}""" + "\n");
        await File.WriteAllBytesAsync(
            Path.Combine(pictures, "source.bmp"),
            Convert.FromBase64String("Qk06AAAAAAAAADYAAAAoAAAAAQAAAAEAAAABABgAAAAAAAQAAAATCwAAEwsAAAAAAAAAAAAA/wAAAA==")
        );
        new UiSettingsDocumentStore(temp.Paths.UiSettingsPath).Update(root =>
            root["Screenshots"] = new JsonObject { ["Enabled"] = true, ["AddBanner"] = false }
        );
        await using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(
            journals,
            builder => builder.WithAppDataPaths(temp.Paths)
        );
        await model.RefreshAsync();
        await File.AppendAllTextAsync(
            journalPath,
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"\\ED_Pictures\\source.bmp","System":"Sol","Body":"Earth"}"""
                + "\n"
        );

        await model.RefreshAsync();

        string output = Path.Combine(pictures, "converted", "Sol", "Earth (2026-11-03 050653).png");
        Assert.True(File.Exists(output), model.ScreenshotProcessing.StatusMessage);
        using var image = SkiaSharp.SKBitmap.Decode(output);
        Assert.NotNull(image);
        Assert.Equal(SkiaSharp.SKColors.Blue, image.GetPixel(0, 0));
        Assert.True(File.Exists(Path.Combine(pictures, "source.bmp")));
    }

    [Fact]
    public async Task EnabledMigratedQuestRunsOnlyForLiveDesktopJournalEvents()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-quest-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            string profile = Path.Combine(root, "profile");
            string config = Path.Combine(root, "config");
            string questDirectory = Path.Combine(profile, "quests");
            Directory.CreateDirectory(journals);
            Directory.CreateDirectory(questDirectory);
            string journalPath = Path.Combine(journals, "Journal.2026-07-24T100000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n"
                    + "{\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"event\":\"Scan\",\"BodyName\":\"Historical body\"}\n"
            );
            string statePath = Path.Combine(questDirectory, "F123.json");
            await File.WriteAllTextAsync(
                statePath,
                """
                {
                  "fid":"F123",
                  "cmdr":"Drew",
                  "devRef":"Raven|desktop|1",
                  "devQuest":{
                    "startTime":"2026-07-01T00:00:00Z",
                    "chapters":[{"id":"start","startTime":"2026-07-01T00:00:00Z"}],
                    "vars":{},
                    "future":"preserve"
                  },
                  "futureRoot":true
                }
                """
            );
            await File.WriteAllTextAsync(
                Path.Combine(questDirectory, "dev-desktop.json"),
                """
                {
                  "publisher":"Raven",
                  "id":"desktop",
                  "ver":1,
                  "title":"Desktop Integration Quest",
                  "firstChapter":"start",
                  "objectives":{},
                  "strings":{},
                  "msgs":[],
                  "chapters":{
                    "start":"function on_Scan(entry) quest:set('body', entry.BodyName); return true end"
                  }
                }
                """
            );
            var paths = new AppDataPaths(config, profile, Path.Combine(root, "cache"), []);
            new QuestSettingsStore(paths.UiSettingsPath).SaveEnabled(true);
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();

            QuestRuntimeSnapshot quest = Assert.Single(viewModel.Quests);
            Assert.True(quest.IsDevelopment);
            Assert.Equal("Desktop Integration Quest", quest.Title);
            Assert.Single(viewModel.QuestWorkspace.ActiveQuests);
            Assert.False(viewModel.QuestIndicator.ShouldShow);
            viewModel.ShowQuests();
            Assert.True(viewModel.IsQuestsSelected);
            Assert.DoesNotContain("Historical body", await File.ReadAllTextAsync(statePath), StringComparison.Ordinal);

            await File.AppendAllTextAsync(journalPath, "{\"event\":\"Scan\",\"BodyName\":\"Live body\"}\n");
            await viewModel.RefreshAsync();

            Assert.Contains("Live body", await File.ReadAllTextAsync(statePath), StringComparison.Ordinal);
            Assert.Contains("futureRoot", await File.ReadAllTextAsync(statePath), StringComparison.Ordinal);
            Assert.True(
                JournalEventEnvelope.TryParse(
                    "{\"event\":\"Scan\",\"BodyName\":\"Replay body\"}",
                    out JournalEventEnvelope? replayEvent,
                    out string? replayError
                ),
                replayError
            );
            viewModel.JournalInspector.ApplyUpdate([replayEvent!], null);
            viewModel.JournalInspector.SelectedEvent = viewModel.JournalInspector.Events[0];
            viewModel.JournalInspector.ReplayConfirmed = true;

            await viewModel.JournalInspector.ReplayAsync();

            Assert.Contains("Replay body", await File.ReadAllTextAsync(statePath), StringComparison.Ordinal);
            Assert.Contains("Replayed Scan", viewModel.JournalInspector.StatusMessage);
            Assert.Equal(2, Directory.GetFiles(Path.Combine(questDirectory, "quest-state-backups")).Length);
            Assert.Contains("1 active quest", viewModel.QuestStatusMessage);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void MultipleGameWindowInventoryControlsSharedCargoSuppression()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-multi-cargo-tests-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            var switcher = new MutableGameWindowSwitcher { AvailableWindowCount = 2 };
            var eddnPublisher = new RecordingEddnPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(paths).WithGameWindowSwitcher(switcher).WithEddnPublisher(eddnPublisher)
            );

            Assert.True(viewModel.IsSharedCargoSuppressed);
            Assert.True(viewModel.DockToDock.SharedCargoSuppressed);
            Assert.True(viewModel.Colonization.SharedCargoSuppressed);
            Assert.False(eddnPublisher.CompanionStates[^1]);
            Assert.False(eddnPublisher.SuspensionStates[^1]);

            switcher.AvailableWindowCount = 1;
            viewModel.CommanderInstances.RefreshGameWindowCount();

            Assert.False(viewModel.IsSharedCargoSuppressed);
            Assert.False(viewModel.DockToDock.SharedCargoSuppressed);
            Assert.False(viewModel.Colonization.SharedCargoSuppressed);
            Assert.False(eddnPublisher.SuspensionStates[^1]);
            Assert.True(eddnPublisher.CompanionStates[^1]);

            switcher.AvailableWindowCount = 2;
            viewModel.CommanderInstances.RefreshGameWindowCount();

            Assert.True(viewModel.IsSharedCargoSuppressed);
            Assert.False(eddnPublisher.CompanionStates[^1]);
            Assert.False(eddnPublisher.SuspensionStates[^1]);
            Assert.Contains("cannot be attributed safely", viewModel.DockToDock.StatusMessage);
            Assert.Contains("cannot be attributed safely", viewModel.Colonization.ShipCargoPublishingStatus);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task SwitchingJournalSeriesResetsStaleGameVersionBeforeNewFileheaderArrives()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-eddn-series-reset-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            var switcher = new MutableGameWindowSwitcher { AvailableWindowCount = 1 };
            var eddnPublisher = new RecordingEddnPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(paths).WithGameWindowSwitcher(switcher).WithEddnPublisher(eddnPublisher)
            );

            // Empty folder exercises null JournalPath series-key handling.
            await viewModel.RefreshAsync();

            string oldJournal = Path.Combine(journals, "Journal.2024-10-08T120000.01.log");
            await File.WriteAllTextAsync(
                oldJournal,
                """
                {"timestamp":"2024-10-08T12:00:00Z","event":"Fileheader","part":1,"gameversion":"4.0.0.1809","build":"r305000/r0 ","Odyssey":true}
                {"timestamp":"2024-10-08T12:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
                {"timestamp":"2024-10-08T12:00:02Z","event":"LoadGame","Commander":"Drew","FID":"F123","Horizons":true,"Odyssey":true}

                """
            );
            await viewModel.RefreshAsync();
            Assert.Equal("4.0.0.1809", eddnPublisher.Calls[^1].GameVersion);
            Assert.Equal("r305000/r0 ", eddnPublisher.Calls[^1].GameBuild);

            // Switching to a new journal series before its Fileheader arrives must clear stale 2024 metadata.
            string newJournal = Path.Combine(journals, "Journal.2026-11-17T180000.01.log");
            await File.WriteAllTextAsync(newJournal, string.Empty);
            File.SetLastWriteTimeUtc(newJournal, DateTime.UtcNow.AddSeconds(5));
            await viewModel.RefreshAsync();
            Assert.Null(eddnPublisher.Calls[^1].GameVersion);
            Assert.Null(eddnPublisher.Calls[^1].GameBuild);

            await File.AppendAllTextAsync(
                newJournal,
                """
                {"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}
                {"timestamp":"2026-11-17T18:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
                {"timestamp":"2026-11-17T18:00:02Z","event":"LoadGame","Commander":"Drew","FID":"F123","Horizons":true,"Odyssey":true}
                {"timestamp":"2026-11-17T18:59:59Z","event":"Continued","Part":2}

                """
            );
            await viewModel.RefreshAsync();
            Assert.Equal("4.4.2.1", eddnPublisher.Calls[^1].GameVersion);
            Assert.Equal("r339999/r0 ", eddnPublisher.Calls[^1].GameBuild);

            // Continuing the same journal series (.02.log) preserves the session's game version and build even without re-supplying them.
            string continuationJournal = Path.Combine(journals, "Journal.2026-11-17T180000.02.log");
            await File.WriteAllTextAsync(
                continuationJournal,
                """
                {"timestamp":"2026-11-17T19:00:00Z","event":"Fileheader","part":2,"Odyssey":true}
                {"timestamp":"2026-11-17T19:00:01Z","event":"Location","StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0]}

                """
            );
            File.SetLastWriteTimeUtc(continuationJournal, DateTime.UtcNow.AddSeconds(10));
            await viewModel.RefreshAsync();
            EddnCall continuationCall = Assert.Single(
                eddnPublisher.Calls,
                call => call.Events.Any(e => e.EventName == "Location")
            );
            Assert.Equal("4.4.2.1", continuationCall.GameVersion);
            Assert.Equal("r339999/r0 ", continuationCall.GameBuild);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LegacyFlushedTailPersistsToLegacyProfileWhenSwitchingToEmptyJournalSeries()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-legacy-tail-switch-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            var profileStore = new CommanderProfileStore(paths.DataDirectory);
            var switcher = new MutableGameWindowSwitcher { AvailableWindowCount = 1 };
            var eddnPublisher = new RecordingEddnPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(paths).WithGameWindowSwitcher(switcher).WithEddnPublisher(eddnPublisher)
            );

            // Legacy journal ends with an FSDJump lacking a trailing newline so it stays buffered until switch.
            string legacyJournal = Path.Combine(journals, "Journal.2024-10-08T120000.01.log");
            await File.WriteAllTextAsync(
                legacyJournal,
                "{\"timestamp\":\"2024-10-08T12:00:00Z\",\"event\":\"Fileheader\",\"part\":1,\"gameversion\":\"3.8.0.409\",\"build\":\"r289563/r0 \",\"Odyssey\":false}\n"
                    + "{\"timestamp\":\"2024-10-08T12:00:01Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2024-10-08T12:00:02Z\",\"event\":\"LoadGame\",\"Commander\":\"Drew\",\"FID\":\"F123\",\"Horizons\":true}\n"
                    + "{\"timestamp\":\"2024-10-08T12:00:03Z\",\"event\":\"Location\",\"StarSystem\":\"Sol\",\"SystemAddress\":10477373803,\"StarPos\":[0,0,0]}\n"
                    + "{\"timestamp\":\"2024-10-08T12:01:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Alpha Centauri\",\"SystemAddress\":200,\"StarPos\":[3.03,0.09,3.15],\"JumpDist\":4.38}"
            );
            await viewModel.RefreshAsync();
            Assert.Equal("3.8.0.409", eddnPublisher.Calls[^1].GameVersion);

            // Switching to an empty newer journal flushes the buffered Legacy FSDJump before changing files.
            string nextJournal = Path.Combine(journals, "Journal.2026-11-17T180000.01.log");
            await File.WriteAllTextAsync(nextJournal, string.Empty);
            File.SetLastWriteTimeUtc(nextJournal, DateTime.UtcNow.AddSeconds(5));
            await viewModel.RefreshAsync();

            Assert.Null(eddnPublisher.Calls[^1].GameVersion);
            Assert.Null(eddnPublisher.Calls[^1].GameBuild);
            Assert.True(File.Exists(profileStore.GetProfilePath("F123", isOdyssey: false)));
            Assert.False(File.Exists(profileStore.GetProfilePath("F123", isOdyssey: true)));
            CommanderProfileLoadResult legacyProfile = await profileStore.LoadAsync("F123", isOdyssey: false);
            Assert.True(legacyProfile.IsSuccess);
            Assert.Equal(4.38, legacyProfile.Data!.Exploration.DistanceTravelled, precision: 2);

            // Once the new journal writes a Live Fileheader, version/build and Live galaxy activate normally.
            await File.WriteAllTextAsync(
                nextJournal,
                """
                {"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}
                {"timestamp":"2026-11-17T18:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
                {"timestamp":"2026-11-17T18:00:02Z","event":"LoadGame","Commander":"Drew","FID":"F123","Horizons":true,"Odyssey":true}
                {"timestamp":"2026-11-17T18:00:03Z","event":"FSDJump","StarSystem":"Lave","SystemAddress":300,"StarPos":[75.75,48.75,70.75],"JumpDist":12.5}

                """
            );
            await viewModel.RefreshAsync();
            Assert.Equal("4.4.2.1", eddnPublisher.Calls[^1].GameVersion);
            Assert.Equal("r339999/r0 ", eddnPublisher.Calls[^1].GameBuild);
            Assert.True(File.Exists(profileStore.GetProfilePath("F123", isOdyssey: true)));
            CommanderProfileLoadResult liveProfile = await profileStore.LoadAsync("F123", isOdyssey: true);
            Assert.True(liveProfile.IsSuccess);
            Assert.Equal(12.5, liveProfile.Data!.Exploration.DistanceTravelled, precision: 2);

            // Switching directly to a populated new journal without a Fileheader resets version/build before its first event.
            string thirdJournal = Path.Combine(journals, "Journal.2026-11-18T180000.01.log");
            await File.WriteAllTextAsync(
                thirdJournal,
                """
                {"timestamp":"2026-11-18T18:00:00Z","event":"Location","StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0]}

                """
            );
            File.SetLastWriteTimeUtc(thirdJournal, DateTime.UtcNow.AddSeconds(10));
            await viewModel.RefreshAsync();
            Assert.Null(eddnPublisher.Calls[^1].GameVersion);
            Assert.Null(eddnPublisher.Calls[^1].GameBuild);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task FlushedBetaTailAndContinuationSwitchDoNotLeakIntoNextLiveEddnSession()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-eddn-beta-tail-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            var switcher = new MutableGameWindowSwitcher { AvailableWindowCount = 1 };
            var uploadedPayloads = new List<string>();
            using var httpClient = new HttpClient(
                new EddnRecordingHttpMessageHandler(async request =>
                {
                    byte[] compressed = await request.Content!.ReadAsByteArrayAsync();
                    using var gzip = new System.IO.Compression.GZipStream(
                        new MemoryStream(compressed),
                        System.IO.Compression.CompressionMode.Decompress
                    );
                    using var reader = new StreamReader(gzip);
                    uploadedPayloads.Add(await reader.ReadToEndAsync());
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
                })
            );
            using var eddnPublisher = new EddnCommanderPublisher(
                "2.1.3.0",
                Path.Combine(root, "eddn-accounts"),
                Path.Combine(root, "eddn-legacy.json"),
                httpClient,
                automaticProcessing: false
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(paths).WithGameWindowSwitcher(switcher).WithEddnPublisher(eddnPublisher)
            );
            viewModel.NetworkPrivacy.EddnUploadEnabled = true;
            viewModel.NetworkPrivacy.EdAstroUploadEnabled = true;

            DateTime baseTime = DateTime.UtcNow.AddMinutes(-5);
            // Start in a known-beta journal series (.01 -> .02 verified continuation) ending with an unterminated FSDJump.
            string betaPart1 = Path.Combine(journals, "Journal.2026-10-01T100000.01.log");
            await File.WriteAllTextAsync(
                betaPart1,
                "{\"timestamp\":\"2026-10-01T10:00:00Z\",\"event\":\"Fileheader\",\"part\":1,\"gameversion\":\"4.4.1.0\",\"build\":\"r332668/r0 \",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-10-01T10:00:01Z\",\"event\":\"Commander\",\"Name\":\"Cmdr Beta\",\"FID\":\"F100\"}\n"
                    + "{\"timestamp\":\"2026-10-01T10:00:02Z\",\"event\":\"LoadGame\",\"Commander\":\"Cmdr Beta\",\"FID\":\"F100\",\"Horizons\":true,\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-10-01T10:00:03Z\",\"event\":\"Location\",\"StarSystem\":\"Sol\",\"SystemAddress\":10477373803,\"StarPos\":[0,0,0]}\n"
                    + "{\"timestamp\":\"2026-10-01T10:05:00Z\",\"event\":\"Continued\",\"Part\":2}\n"
            );
            File.SetLastWriteTimeUtc(betaPart1, baseTime);
            await viewModel.RefreshAsync();

            string betaPart2 = Path.Combine(journals, "Journal.2026-10-01T100000.02.log");
            await File.WriteAllTextAsync(
                betaPart2,
                "{\"timestamp\":\"2026-10-01T10:05:01Z\",\"event\":\"Fileheader\",\"part\":2,\"gameversion\":\"4.4.1.0\",\"build\":\"r332668/r0 \",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-10-01T10:06:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Beta Destination\",\"SystemAddress\":200,\"StarPos\":[10,20,30]}"
            );
            File.SetLastWriteTimeUtc(betaPart2, baseTime.AddSeconds(10));
            await viewModel.RefreshAsync();

            // Switching from the verified .02 continuation to a new empty live .01 file flushes the beta FSDJump
            // (which still carries IsVerifiedJournalContinuation = true). It must be suppressed as beta and must NOT
            // prevent resetting the stale beta version/build on the new empty live journal.
            string liveJournal = Path.Combine(journals, "Journal.2026-11-17T180000.01.log");
            await File.WriteAllTextAsync(liveJournal, string.Empty);
            File.SetLastWriteTimeUtc(liveJournal, baseTime.AddSeconds(20));
            await viewModel.RefreshAsync();
            await eddnPublisher.FlushAsync();
            Assert.Empty(uploadedPayloads);

            // Once the live journal writes its own events without repeating beta metadata, live events upload cleanly.
            await File.WriteAllTextAsync(
                liveJournal,
                """
                {"timestamp":"2026-11-17T18:00:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}
                {"timestamp":"2026-11-17T18:00:01Z","event":"Commander","Name":"Cmdr Live","FID":"F200"}
                {"timestamp":"2026-11-17T18:00:02Z","event":"LoadGame","Commander":"Cmdr Live","FID":"F200","Horizons":true,"Odyssey":true}
                {"timestamp":"2026-11-17T18:00:03Z","event":"Location","StarSystem":"Live Origin","SystemAddress":300,"StarPos":[4,5,6]}

                """
            );
            File.SetLastWriteTimeUtc(liveJournal, baseTime.AddSeconds(30));
            await viewModel.RefreshAsync();
            await eddnPublisher.FlushAsync();

            string uploaded = Assert.Single(uploadedPayloads);
            using var document = JsonDocument.Parse(uploaded);
            JsonElement header = document.RootElement.GetProperty("header");
            JsonElement message = document.RootElement.GetProperty("message");
            Assert.Equal("Cmdr Live", header.GetProperty("uploaderID").GetString());
            Assert.Equal("4.4.2.1", header.GetProperty("gameversion").GetString());
            Assert.Equal("r339999/r0 ", header.GetProperty("gamebuild").GetString());
            Assert.Equal("Live Origin", message.GetProperty("StarSystem").GetString());

            // Now buffer an unterminated live FSDJump for Cmdr Live, then switch directly to a populated journal for Cmdr Second.
            await File.AppendAllTextAsync(
                liveJournal,
                "{\"timestamp\":\"2026-11-17T18:05:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Cmdr Live Jump\",\"SystemAddress\":301,\"StarPos\":[7,8,9]}"
            );
            File.SetLastWriteTimeUtc(liveJournal, baseTime.AddSeconds(40));
            await viewModel.RefreshAsync();
            await eddnPublisher.FlushAsync();
            Assert.Single(uploadedPayloads);

            string secondLiveJournal = Path.Combine(journals, "Journal.2026-11-17T181000.01.log");
            await File.WriteAllTextAsync(
                secondLiveJournal,
                """
                {"timestamp":"2026-11-17T18:10:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.2","build":"r340000/r0 ","Odyssey":true}
                {"timestamp":"2026-11-17T18:10:01Z","event":"Commander","Name":"Cmdr Second","FID":"F300"}
                {"timestamp":"2026-11-17T18:10:02Z","event":"LoadGame","Commander":"Cmdr Second","FID":"F300","Horizons":true,"Odyssey":true}
                {"timestamp":"2026-11-17T18:10:03Z","event":"Location","StarSystem":"Second Origin","SystemAddress":400,"StarPos":[11,12,13]}

                """
            );
            File.SetLastWriteTimeUtc(secondLiveJournal, baseTime.AddSeconds(50));
            await viewModel.RefreshAsync();
            await eddnPublisher.FlushAsync();

            Assert.Equal(3, uploadedPayloads.Count);
            using var flushedDoc = JsonDocument.Parse(uploadedPayloads[1]);
            Assert.Equal(
                "Cmdr Live",
                flushedDoc.RootElement.GetProperty("header").GetProperty("uploaderID").GetString()
            );
            Assert.Equal(
                "4.4.2.1",
                flushedDoc.RootElement.GetProperty("header").GetProperty("gameversion").GetString()
            );
            Assert.Equal(
                "Cmdr Live Jump",
                flushedDoc.RootElement.GetProperty("message").GetProperty("StarSystem").GetString()
            );

            using var secondDoc = JsonDocument.Parse(uploadedPayloads[2]);
            Assert.Equal(
                "Cmdr Second",
                secondDoc.RootElement.GetProperty("header").GetProperty("uploaderID").GetString()
            );
            Assert.Equal("4.4.2.2", secondDoc.RootElement.GetProperty("header").GetProperty("gameversion").GetString());
            Assert.Equal(
                "Second Origin",
                secondDoc.RootElement.GetProperty("message").GetProperty("StarSystem").GetString()
            );
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task CrossFolderSameFilenameSwitchSuppressesBetaTailAndPreservesOdysseyEdAstroTail()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-cross-folder-tail-{Guid.NewGuid():N}");
        try
        {
            string folderA = Path.Combine(root, "folder-a");
            string folderB = Path.Combine(root, "folder-b");
            Directory.CreateDirectory(folderA);
            Directory.CreateDirectory(folderB);
            string config = Path.Combine(root, "config");
            Directory.CreateDirectory(config);
            var paths = new AppDataPaths(config, Path.Combine(root, "profile"), Path.Combine(root, "cache"), []);
            new JournalSettingsStore(paths.UiSettingsPath).Save(new JournalPreferences(folderA, [folderB]));
            var switcher = new MutableGameWindowSwitcher { AvailableWindowCount = 1 };
            var eddnPayloads = new List<string>();
            using var eddnClient = new HttpClient(
                new EddnRecordingHttpMessageHandler(async request =>
                {
                    byte[] compressed = await request.Content!.ReadAsByteArrayAsync();
                    using var gzip = new System.IO.Compression.GZipStream(
                        new MemoryStream(compressed),
                        System.IO.Compression.CompressionMode.Decompress
                    );
                    using var reader = new StreamReader(gzip);
                    eddnPayloads.Add(await reader.ReadToEndAsync());
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
                })
            );
            using var eddnPublisher = new EddnCommanderPublisher(
                "2.1.3.0",
                Path.Combine(root, "eddn-accounts"),
                Path.Combine(root, "eddn-legacy.json"),
                eddnClient,
                automaticProcessing: false
            );
            var edAstroRecorder = new RecordingEdAstroPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                null,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithGameWindowSwitcher(switcher)
                        .WithEddnPublisher(eddnPublisher)
                        .WithEdAstroPublisher(edAstroRecorder)
            );
            viewModel.NetworkPrivacy.EddnUploadEnabled = true;
            viewModel.NetworkPrivacy.EdAstroUploadEnabled = true;

            DateTime baseTime = DateTime.UtcNow.AddMinutes(-5);
            // Folder A has a beta journal ending with an unterminated FSDJump.
            string sameFileName = "Journal.2026-11-17T180000.01.log";
            string journalA = Path.Combine(folderA, sameFileName);
            await File.WriteAllTextAsync(
                journalA,
                "{\"timestamp\":\"2026-11-17T18:00:00Z\",\"event\":\"Fileheader\",\"part\":1,\"gameversion\":\"4.4.1.0\",\"build\":\"r332668/r0 \",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-11-17T18:00:01Z\",\"event\":\"Commander\",\"Name\":\"Cmdr A\",\"FID\":\"F100\"}\n"
                    + "{\"timestamp\":\"2026-11-17T18:00:02Z\",\"event\":\"LoadGame\",\"Commander\":\"Cmdr A\",\"FID\":\"F100\",\"Horizons\":true,\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-11-17T18:00:03Z\",\"event\":\"Location\",\"StarSystem\":\"Sol\",\"SystemAddress\":10477373803,\"StarPos\":[0,0,0]}\n"
                    + "{\"timestamp\":\"2026-11-17T18:01:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Beta CrossFolder\",\"SystemAddress\":200,\"StarPos\":[10,20,30]}"
            );
            File.SetLastWriteTimeUtc(journalA, baseTime);
            await viewModel.RefreshAsync();

            // Folder B has a newer live journal with the exact same filename stem.
            string journalB = Path.Combine(folderB, sameFileName);
            await File.WriteAllTextAsync(
                journalB,
                """
                {"timestamp":"2026-11-17T18:05:00Z","event":"Fileheader","part":1,"gameversion":"4.4.2.1","build":"r339999/r0 ","Odyssey":true}
                {"timestamp":"2026-11-17T18:05:01Z","event":"Commander","Name":"Cmdr B","FID":"F200"}
                {"timestamp":"2026-11-17T18:05:02Z","event":"LoadGame","Commander":"Cmdr B","FID":"F200","Horizons":true,"Odyssey":true}
                {"timestamp":"2026-11-17T18:05:03Z","event":"Location","StarSystem":"Live Folder B","SystemAddress":300,"StarPos":[4,5,6]}

                """
            );
            File.SetLastWriteTimeUtc(journalB, baseTime.AddSeconds(10));
            await viewModel.RefreshAsync();
            await eddnPublisher.FlushAsync();

            // The flushed beta FSDJump from folder A must be suppressed rather than uploaded under folder B's live header.
            string sent = Assert.Single(eddnPayloads);
            Assert.Contains("\"Live Folder B\"", sent, StringComparison.Ordinal);
            Assert.DoesNotContain("Beta CrossFolder", sent, StringComparison.Ordinal);

            // Buffer an unterminated live FSDJump and Odyssey ScanOrganic in folder B, then switch back to a newer
            // journal in folder A with a different filename stem. The live FSDJump must still publish under folder B's
            // session (not dropped by destination-directory lookup) and EDAstro must preserve IsOdyssey == true.
            await File.AppendAllTextAsync(
                journalB,
                "{\"timestamp\":\"2026-11-17T18:06:00Z\",\"event\":\"ScanOrganic\",\"ScanType\":\"Analyse\",\"Genus\":\"$Codex_Ent_Stratum_Genus_Name;\",\"Species\":\"$Codex_Ent_Stratum_07_Name;\",\"SystemAddress\":300,\"Body\":1}\n"
                    + "{\"timestamp\":\"2026-11-17T18:06:01Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Live Folder B Flushed\",\"SystemAddress\":301,\"StarPos\":[7,8,9]}"
            );
            File.SetLastWriteTimeUtc(journalB, baseTime.AddSeconds(20));
            await viewModel.RefreshAsync();
            await eddnPublisher.FlushAsync();
            Assert.Single(eddnPayloads);
            edAstroRecorder.Calls.Clear();
            eddnPayloads.Clear();

            string emptyJournalA2 = Path.Combine(folderA, "Journal.2026-11-17T181000.01.log");
            await File.WriteAllTextAsync(emptyJournalA2, string.Empty);
            File.SetLastWriteTimeUtc(emptyJournalA2, baseTime.AddSeconds(30));
            await viewModel.RefreshAsync();
            await eddnPublisher.FlushAsync();

            // Flushed live FSDJump from folder B must survive cross-folder switch under Cmdr B's session.
            string flushedLive = Assert.Single(eddnPayloads);
            Assert.Contains("\"uploaderID\":\"Cmdr B\"", flushedLive, StringComparison.Ordinal);
            Assert.Contains("\"Live Folder B Flushed\"", flushedLive, StringComparison.Ordinal);

            // Now buffer an unterminated ScanOrganic in folder B (re-activated via a newer file) and switch to an empty journal.
            string journalB2 = Path.Combine(folderB, "Journal.2026-11-17T181500.01.log");
            await File.WriteAllTextAsync(
                journalB2,
                "{\"timestamp\":\"2026-11-17T18:15:00Z\",\"event\":\"Fileheader\",\"part\":1,\"gameversion\":\"4.4.2.1\",\"build\":\"r339999/r0 \",\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-11-17T18:15:01Z\",\"event\":\"Commander\",\"Name\":\"Cmdr B\",\"FID\":\"F200\"}\n"
                    + "{\"timestamp\":\"2026-11-17T18:15:02Z\",\"event\":\"LoadGame\",\"Commander\":\"Cmdr B\",\"FID\":\"F200\",\"Horizons\":true,\"Odyssey\":true}\n"
                    + "{\"timestamp\":\"2026-11-17T18:15:03Z\",\"event\":\"ScanOrganic\",\"ScanType\":\"Analyse\",\"Genus\":\"$Codex_Ent_Stratum_Genus_Name;\",\"Species\":\"$Codex_Ent_Stratum_07_Name;\",\"SystemAddress\":300,\"Body\":1}"
            );
            File.SetLastWriteTimeUtc(journalB2, baseTime.AddSeconds(40));
            await viewModel.RefreshAsync();
            edAstroRecorder.Calls.Clear();

            string emptyJournalB3 = Path.Combine(folderB, "Journal.2026-11-17T182000.01.log");
            await File.WriteAllTextAsync(emptyJournalB3, string.Empty);
            File.SetLastWriteTimeUtc(emptyJournalB3, baseTime.AddSeconds(50));
            await viewModel.RefreshAsync();

            // EDAstro must receive the flushed ScanOrganic under folder B's prior Odyssey session with publishing enabled.
            EdAstroApplyRequest flushedCall = Assert.Single(
                edAstroRecorder.Calls,
                call => call.JournalEvents.Any(e => e.EventName == "ScanOrganic")
            );
            Assert.True(flushedCall.AllowPublishing);
            Assert.True(flushedCall.IsOdyssey);
            Assert.Equal(journalB2, flushedCall.JournalPath);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private sealed class EddnRecordingHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => respond(request);
    }

    [Fact]
    public async Task CargoProjectionAppliesJournalDeltasAndRequiresFreshFileAfterAmbiguity()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-cargo-projection-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-07-25T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-07-25T12:00:00Z","event":"Commander","Name":"Drew","FID":"F123"}
                {"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"Drew","FID":"F123","Odyssey":true}

                """
            );
            string cargoPath = Path.Combine(journals, CargoFileReader.FileName);
            await File.WriteAllTextAsync(
                cargoPath,
                """
                {"timestamp":"2026-07-25T12:00:02Z","event":"Cargo","Vessel":"Ship","Count":2,"Inventory":[{"Name":"gold","Count":2,"Stolen":0}]}
                """
            );
            string shipLockerPath = Path.Combine(journals, ShipLockerFileReader.FileName);
            await File.WriteAllTextAsync(
                shipLockerPath,
                """
                {"timestamp":"2026-07-25T12:00:02Z","event":"ShipLocker","Items":[{"Name":"healthmonitor","Name_Localised":"Health Monitor","Count":2}],"Components":[],"Consumables":[],"Data":[]}
                """
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            var switcher = new MutableGameWindowSwitcher { AvailableWindowCount = 1 };
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithGameWindowSwitcher(switcher)
            );

            await viewModel.RefreshAsync();
            Assert.Equal(2, viewModel.CurrentCargo?.GetCount("gold"));
            Assert.Single(viewModel.FrontierProfile.CurrentShipCargo);
            Assert.Single(viewModel.FrontierProfile.CurrentShipLocker);
            using var cargoOverlay = new MiningCargoOverlayViewModel(viewModel.MiningWorkspace);
            var cargoChanges = new List<string?>();
            cargoOverlay.PropertyChanged += (_, args) => cargoChanges.Add(args.PropertyName);

            await File.AppendAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-07-25T12:00:02Z","event":"MiningRefined","Type":"platinum","Type_Localised":"Platinum"}

                """
            );
            await viewModel.RefreshAsync();

            Assert.Equal(1, viewModel.CurrentCargo?.GetCount("platinum"));
            Assert.Equal(1, Assert.Single(cargoOverlay.Items, item => item.Name == "Platinum").Count);
            Assert.Contains(nameof(MiningCargoOverlayViewModel.Items), cargoChanges);

            await File.AppendAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-07-25T12:00:03Z","event":"CollectCargo","Type":"silver","Type_Localised":"Silver"}

                """
            );
            await viewModel.RefreshAsync();

            Assert.Equal(2, viewModel.CurrentCargo?.GetCount("gold"));
            Assert.Equal(1, viewModel.CurrentCargo?.GetCount("silver"));

            switcher.AvailableWindowCount = 2;
            viewModel.CommanderInstances.RefreshGameWindowCount();
            Assert.Null(viewModel.CurrentCargo);
            Assert.True(viewModel.IsWaitingForFreshCargoSnapshot);
            Assert.Empty(viewModel.FrontierProfile.CurrentShipCargo);
            Assert.Empty(viewModel.FrontierProfile.CurrentShipLocker);
            Assert.Contains("multiple Elite windows", viewModel.FrontierProfile.LocalInventoryStatus);

            switcher.AvailableWindowCount = 1;
            viewModel.CommanderInstances.RefreshGameWindowCount();
            await File.AppendAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-07-25T12:00:04Z","event":"CollectCargo","Type":"gold"}

                """
            );
            await viewModel.RefreshAsync();

            Assert.Null(viewModel.CurrentCargo);
            Assert.True(viewModel.IsWaitingForFreshCargoSnapshot);

            await File.WriteAllTextAsync(
                cargoPath,
                """
                {"timestamp":"2026-07-25T12:00:05Z","event":"Cargo","Vessel":"Ship","Count":5,"Inventory":[{"Name":"gold","Count":5,"Stolen":0}]}
                """
            );
            await viewModel.RefreshAsync();

            Assert.Equal(5, viewModel.CurrentCargo?.GetCount("gold"));
            Assert.False(viewModel.IsWaitingForFreshCargoSnapshot);
            Assert.Single(viewModel.FrontierProfile.CurrentShipCargo);
            Assert.Empty(viewModel.FrontierProfile.CurrentShipLocker);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Ending gameplay revokes companion ingestion while idle polls leave captured EDDN and EDAstro delivery active.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndedSessionIdlePollKeepsAttributedOutboxesActive(bool shutdown)
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-ended-outbox-{Guid.NewGuid():N}");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        bool stopOnIdle = false;
        var eddn = new RecordingEddnPublisher(() =>
        {
            if (stopOnIdle)
            {
                stop.Cancel();
            }
        });
        var astro = new RecordingEdAstroPublisher();
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journal = Path.Combine(journals, "Journal.ended.log");
            await File.WriteAllTextAsync(
                journal,
                """
                {"event":"Fileheader","Odyssey":true,"gameversion":"4.1","build":"r1"}
                {"event":"Commander","Name":"Test Cmdr","FID":"F123"}
                {"event":"LoadGame","Commander":"Test Cmdr","FID":"F123","Odyssey":true}
                """ + "\n"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder
                        .WithAppDataPaths(paths)
                        .WithEddnPublisher(eddn)
                        .WithEdAstroPublisher(astro)
                        .WithIdleHousekeepingInterval(TimeSpan.Zero)
            );
            await model.RefreshAsync();
            await File.AppendAllTextAsync(
                journal,
                (shutdown ? """{"event":"Shutdown"}""" : """{"event":"Music","MusicTrack":"MainMenu"}""") + "\n"
            );
            await model.RefreshAsync();
            stopOnIdle = true;

            await model.MonitorAsync(TimeSpan.FromMilliseconds(5), stop.Token);

            Assert.Empty(eddn.Calls[^1].Events);
            Assert.False(eddn.Calls[^1].AllowSharedData);
            Assert.False(eddn.SuspensionStates[^1]);
            Assert.False(astro.SuspensionStates[^1]);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task IdleMonitorPollsDoNotRepeatUiOrPublicationProjection()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-idle-monitor-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            var publisher = new RecordingEddnPublisher();
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithEddnPublisher(publisher)
            );
            await viewModel.RefreshAsync();
            string statusBefore = viewModel.StatusMessage;
            string lastUpdatedBefore = viewModel.LastUpdated;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

            await viewModel.MonitorAsync(TimeSpan.FromMilliseconds(5), cancellation.Token);

            Assert.Single(publisher.Calls);
            Assert.Equal(statusBefore, viewModel.StatusMessage);
            Assert.Equal(lastUpdatedBefore, viewModel.LastUpdated);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task LiveStatusReadRecoveryClearsShutdownWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-status-recovery-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-08-09T010000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                "{\"event\":\"Fileheader\",\"Odyssey\":true}\n" + "{\"event\":\"Shutdown\"}\n"
            );
            string statusPath = Path.Combine(journals, StatusFileReader.FileName);
            await File.WriteAllTextAsync(statusPath, string.Empty);
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "data"),
                Path.Combine(root, "cache"),
                []
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths)
            );

            await viewModel.RefreshAsync();
            await viewModel.RefreshAsync();

            Assert.Contains("Could not read", viewModel.StatusMessage);
            Assert.Equal("Session closed", viewModel.SessionState);

            await File.WriteAllTextAsync(statusPath, "{\"event\":\"Status\",\"Flags\":0}");
            const string recoveredMessage = "Elite session closed normally; waiting for the next journal session.";
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            PropertyChangedEventHandler cancelWhenRecovered = (_, eventArgs) =>
            {
                if (
                    eventArgs.PropertyName == nameof(MainWindowViewModel.StatusMessage)
                    && viewModel.StatusMessage == recoveredMessage
                )
                {
                    cancellation.Cancel();
                }
            };
            viewModel.PropertyChanged += cancelWhenRecovered;
            try
            {
                await viewModel.MonitorAsync(TimeSpan.FromMilliseconds(5), cancellation.Token);
            }
            finally
            {
                viewModel.PropertyChanged -= cancelWhenRecovered;
            }

            Assert.Equal(recoveredMessage, viewModel.StatusMessage);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task StatusReadRecoveryClearsWarningWithoutAChangedPayload()
    {
        using var temp = new ProfileSyncTestRoot();
        await using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
            null,
            builder => builder.WithAppDataPaths(temp.Paths)
        );
        const string warning =
            "Could not read Status.json after 3 attempts: The input does not contain any JSON tokens.";
        var failure = new JournalMonitorUpdate(null, [], null, null, null, null, [warning], IsBootstrapRead: false);
        await viewModel.ApplyMonitorUpdateAsync(failure, isManualRefresh: false);
        Assert.Equal(warning, viewModel.StatusMessage);

        var recovered = new JournalMonitorUpdate(null, [], null, null, null, null, [], IsBootstrapRead: false)
        {
            StatusReadErrorRecovered = true,
        };
        await viewModel.ApplyMonitorUpdateAsync(recovered, isManualRefresh: false);

        Assert.Equal("Status.json is readable again.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task CommanderSwitchRejectsPreviousAccountsCompanionInventory()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-commander-inventory-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-25T120000.01.log"),
                """
                {"timestamp":"2026-07-25T12:00:00Z","event":"Commander","Name":"First","FID":"F123"}
                {"timestamp":"2026-07-25T12:00:01Z","event":"LoadGame","Commander":"First","FID":"F123","Odyssey":true}

                """
            );
            string cargoPath = Path.Combine(journals, CargoFileReader.FileName);
            string lockerPath = Path.Combine(journals, ShipLockerFileReader.FileName);
            await File.WriteAllTextAsync(
                cargoPath,
                """
                {"timestamp":"2026-07-25T12:00:02Z","event":"Cargo","Vessel":"Ship","Count":2,"Inventory":[{"Name":"gold","Count":2,"Stolen":0}]}
                """
            );
            await File.WriteAllTextAsync(
                lockerPath,
                """
                {"timestamp":"2026-07-25T12:00:02Z","event":"ShipLocker","Items":[{"Name":"healthmonitor","Count":2}],"Components":[],"Consumables":[],"Data":[]}
                """
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(
                        new AppDataPaths(
                            Path.Combine(root, "config"),
                            Path.Combine(root, "profile"),
                            Path.Combine(root, "cache"),
                            []
                        )
                    )
            );

            await viewModel.RefreshAsync();
            Assert.Equal(2, viewModel.CurrentCargo?.GetCount("gold"));
            Assert.Single(viewModel.FrontierProfile.CurrentShipLocker);

            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-07-25T130000.01.log"),
                """
                {"timestamp":"2026-07-25T13:00:00Z","event":"Commander","Name":"Second","FID":"F456"}
                {"timestamp":"2026-07-25T13:00:01Z","event":"LoadGame","Commander":"Second","FID":"F456","Odyssey":true}

                """
            );
            await viewModel.RefreshAsync();

            Assert.Equal("Second", viewModel.CommanderName);
            Assert.Null(viewModel.CurrentCargo);
            Assert.Empty(viewModel.FrontierProfile.CurrentShipLocker);
            Assert.True(viewModel.IsWaitingForFreshCargoSnapshot);

            await File.WriteAllTextAsync(
                cargoPath,
                """
                {"timestamp":"2026-07-25T13:00:02Z","event":"Cargo","Vessel":"Ship","Count":3,"Inventory":[{"Name":"silver","Count":3,"Stolen":0}]}
                """
            );
            await File.WriteAllTextAsync(
                lockerPath,
                """
                {"timestamp":"2026-07-25T13:00:02Z","event":"ShipLocker","Items":[],"Components":[{"Name":"microelectrode","Count":4}],"Consumables":[],"Data":[]}
                """
            );
            await viewModel.RefreshAsync();

            Assert.Equal(3, viewModel.CurrentCargo?.GetCount("silver"));
            Assert.False(viewModel.IsWaitingForFreshCargoSnapshot);
            Assert.Equal("Microelectrode", Assert.Single(viewModel.FrontierProfile.CurrentShipLocker).Name);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RhinoSurfaceMiningTracksShipCargoAcrossTransferBoardingAndRedeploy()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-rhino-ship-cargo-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journalPath = Path.Combine(journals, "Journal.2026-12-13T120000.01.log");
            await File.WriteAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-12-13T12:00:00Z","event":"Fileheader","Odyssey":true,"gameversion":"4.5.0.0","build":"r1"}
                {"timestamp":"2026-12-13T12:00:01Z","event":"Commander","Name":"Fenris","FID":"F123"}
                {"timestamp":"2026-12-13T12:00:02Z","event":"LoadGame","Commander":"Fenris","FID":"F123","Odyssey":true,"Ship":"Type9"}
                {"timestamp":"2026-12-13T12:00:03Z","event":"Loadout","Ship":"Type9","CargoCapacity":512}
                {"timestamp":"2026-12-13T12:00:04Z","event":"Cargo","Vessel":"Ship","Count":80}
                {"timestamp":"2026-12-13T12:00:05Z","event":"Location","StarSystem":"Test System","SystemAddress":42,"StarPos":[1,2,3],"Body":"Test System 1","BodyID":7,"BodyType":"Planet"}
                {"timestamp":"2026-12-13T12:00:06Z","event":"Scan","ScanType":"Detailed","SystemAddress":42,"BodyName":"Test System 1","BodyID":7,"PlanetClass":"Rocky body","Landable":true,"Radius":1000000}
                {"timestamp":"2026-12-13T12:00:07Z","event":"LaunchSRV","SRVType":"mev_rhino","PlayerControlled":true}
                """ + "\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(journals, StatusFileReader.FileName),
                """{"timestamp":"2026-12-13T12:00:08Z","event":"Status","Flags":69206016,"Flags2":0,"Latitude":1,"Longitude":2,"Heading":0,"Altitude":0,"Cargo":24,"BodyName":"Test System 1","PlanetRadius":1000000}"""
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(
                        new AppDataPaths(
                            Path.Combine(root, "config"),
                            Path.Combine(root, "profile"),
                            Path.Combine(root, "cache"),
                            []
                        )
                    )
            );

            await viewModel.RefreshAsync();
            Assert.True(viewModel.Mining.HasShipCargoTracker);
            Assert.Equal(80, viewModel.Mining.ShipCargoUsed);
            Assert.Equal(512, viewModel.Mining.ShipCargoCapacity);
            Assert.Equal("Ship cargo: 80 of 512", viewModel.Mining.ShipCargoText);

            await File.AppendAllTextAsync(
                journalPath,
                """{"timestamp":"2026-12-13T12:01:00Z","event":"CargoTransfer","Transfers":[{"Type":"gold","Count":24,"Direction":"toship"}]}"""
                    + "\n"
            );
            await viewModel.RefreshAsync();
            Assert.Equal(104, viewModel.Mining.ShipCargoUsed);
            Assert.Equal("Ship cargo: 104 of 512", viewModel.Mining.ShipCargoText);

            await File.AppendAllTextAsync(
                journalPath,
                """{"timestamp":"2026-12-13T12:02:00Z","event":"DockSRV","SRVType":"mev_rhino"}""" + "\n"
            );
            await viewModel.RefreshAsync();
            Assert.False(viewModel.Mining.HasShipCargoTracker);

            await File.AppendAllTextAsync(
                journalPath,
                """
                {"timestamp":"2026-12-13T12:03:00Z","event":"Cargo","Vessel":"Ship","Count":12}
                {"timestamp":"2026-12-13T12:03:05Z","event":"LaunchSRV","SRVType":"mev_rhino","PlayerControlled":true}
                """ + "\n"
            );
            await viewModel.RefreshAsync();
            Assert.True(viewModel.Mining.HasShipCargoTracker);
            Assert.Equal(12, viewModel.Mining.ShipCargoUsed);
            Assert.Equal(512, viewModel.Mining.ShipCargoCapacity);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task GuardianSiteRecoversThroughJournalProjectionInUnPolicedSystemWithoutApproachEvent()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-main-guardian-unpoliced-{Guid.NewGuid():N}");
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Journal.2026-12-13T120000.01.log"),
                """
                {"timestamp":"2026-12-13T12:00:00Z","event":"Fileheader","Odyssey":true,"gameversion":"4.5.0.0","build":"r1"}
                {"timestamp":"2026-12-13T12:00:01Z","event":"Commander","Name":"Fenris","FID":"F123"}
                {"timestamp":"2026-12-13T12:00:02Z","event":"LoadGame","Commander":"Fenris","FID":"F123","Odyssey":true}
                {"timestamp":"2026-12-13T12:00:03Z","event":"Location","StarSystem":"Synuefe XR-H d11-102","SystemAddress":3515254557027,"StarPos":[1,2,3],"SystemSecurity":"$GALAXY_MAP_INFO_state_lawless;","SystemSecurity_Localised":"Un-Policed","SystemGovernment":"$government_Anarchy;","SystemGovernment_Localised":"Criminal","Body":"Synuefe XR-H d11-102 1 b","BodyID":13,"BodyType":"Planet"}
                """ + "\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(journals, StatusFileReader.FileName),
                """{"timestamp":"2026-12-13T12:00:04Z","event":"Status","Flags":69206016,"Flags2":0,"Latitude":-46.576923,"Longitude":133.985107,"Heading":45,"Altitude":0,"BodyName":"Synuefe XR-H d11-102 1 b","PlanetRadius":1200000}"""
            );
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder =>
                    builder.WithAppDataPaths(
                        new AppDataPaths(
                            Path.Combine(root, "config"),
                            Path.Combine(root, "profile"),
                            Path.Combine(root, "cache"),
                            []
                        )
                    )
            );

            await viewModel.RefreshAsync();
            Assert.NotNull(viewModel.Guardian.ActiveSite);
            Assert.Equal("GR 1", viewModel.Guardian.ActiveSite.Reference?.DisplayId);
            Assert.True(viewModel.Guardian.ShouldShowLiveSiteOverlay);
            Assert.True(viewModel.Guardian.ShouldShowGuardianStatusOverlay);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData(-91, 2)]
    [InlineData(91, 2)]
    [InlineData(1, -181)]
    [InlineData(1, 181)]
    public async Task MonitorKeepsProjectingAfterMalformedSurfaceStatus(double latitude, double longitude)
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "SrvSurvey-invalid-mine-map-position-" + Guid.NewGuid().ToString("N")
        );
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(
                Path.Combine(root, "Journal.2026-09-11T010000.01.log"),
                "{\"timestamp\":\"2026-09-11T01:00:00Z\",\"event\":\"Commander\",\"Name\":\"Drew\",\"FID\":\"F123\"}\n"
                    + "{\"timestamp\":\"2026-09-11T01:00:01Z\",\"event\":\"Location\",\"StarSystem\":\"Test System\",\"SystemAddress\":42,\"StarPos\":[1,2,3],\"Body\":\"Test System 1\",\"BodyID\":7,\"BodyType\":\"Planet\"}\n"
                    + "{\"timestamp\":\"2026-09-11T01:00:02Z\",\"event\":\"Scan\",\"ScanType\":\"Detailed\",\"SystemAddress\":42,\"BodyName\":\"Test System 1\",\"BodyID\":7,\"PlanetClass\":\"Rocky body\",\"Landable\":true,\"Radius\":1000}\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(root, StatusFileReader.FileName),
                "{\"event\":\"Status\",\"Flags\":69206016,\"Flags2\":0,\"Latitude\":1,\"Longitude\":2,\"Heading\":0,\"Altitude\":0,\"BodyName\":\"Test System 1\",\"PlanetRadius\":1000}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            );
            using var cancellation = new CancellationTokenSource();
            bool stopAfterPublication = false;
            var publisher = new RecordingEddnPublisher(() =>
            {
                if (stopAfterPublication)
                {
                    cancellation.Cancel();
                }
            });
            using MainWindowViewModel viewModel = MainWindowViewModelTestBuilder.Create(
                root,
                builder => builder.WithAppDataPaths(paths).WithEddnPublisher(publisher)
            );
            await viewModel.RefreshAsync();
            int publicationsBefore = publisher.Calls.Count;
            await File.WriteAllTextAsync(
                Path.Combine(root, StatusFileReader.FileName),
                JsonSerializer.Serialize(
                    new EliteStatus
                    {
                        Flags = (StatusFlags)69206016,
                        Latitude = latitude,
                        Longitude = longitude,
                        BodyName = "Test System 1",
                        PlanetRadius = 1000,
                    }
                )
            );
            await File.AppendAllTextAsync(
                Path.Combine(root, "Journal.2026-09-11T010000.01.log"),
                """
                {"timestamp":"2026-09-11T01:00:59Z","event":"StartJump","JumpType":"Hyperspace"}
                {"timestamp":"2026-09-11T01:01:00Z","event":"FSDJump","StarSystem":"Test System","SystemAddress":42,"StarPos":[1,2,3],"JumpDist":2.5}
                {"timestamp":"2026-09-11T01:01:01Z","event":"SendText","Message":".mining survey"}

                """
            );
            stopAfterPublication = true;
            cancellation.CancelAfter(TimeSpan.FromSeconds(30));

            await viewModel.MonitorAsync(cancellationToken: cancellation.Token);

            Assert.True(publisher.Calls.Count > publicationsBefore);
            Assert.Contains("SendText", publisher.Calls[^1].Events.Select(journalEvent => journalEvent.EventName));
            Assert.Null(viewModel.MineMap.ActiveLiveSurvey);
            Assert.Contains("surface position are required", viewModel.MineMap.StatusText, StringComparison.Ordinal);
            CommanderProfileLoadResult saved = await new CommanderProfileStore(paths.DataDirectory).LoadAsync(
                "F123",
                true
            );
            Assert.Equal(1, saved.Data!.Exploration.JumpCount);
            Assert.Equal(2.5, saved.Data.Exploration.DistanceTravelled);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static Task WriteSurfaceStatusAsync(string path, double latitude, double longitude)
    {
        return File.WriteAllTextAsync(
            path,
            $$"""
            {"event":"Status","Flags":69206016,"Flags2":0,"Latitude":{{latitude}},"Longitude":{{longitude}},"Heading":90,"Altitude":10,"BodyName":"Test System 1","PlanetRadius":1000}
            """
        );
    }

    private const string GreenGasGiantScanJson =
        "{\"event\":\"Scan\"," + "\"PlanetClass\":\"Sudarsky class III gas giant\"," + "\"SurfaceTemperature\":310}";

    private static BoxelSystemObservation BoxelObservation(string name, long address)
    {
        return new BoxelSystemObservation(
            BoxelAddress.Parse(name) with
            {
                SystemAddress = address,
            },
            new GalacticCoordinate(address, 0, 0),
            null,
            DateTimeOffset.Parse("2026-06-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            true
        );
    }

    private static AppDataPaths CreateAppDataPaths(string root)
    {
        return new AppDataPaths(
            Path.Combine(root, "config"),
            Path.Combine(root, "data"),
            Path.Combine(root, "cache"),
            []
        );
    }

    private static JournalEventEnvelope ParseJournalEvent(string json)
    {
        Assert.True(
            JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? journalEvent, out string? error),
            error
        );
        return Assert.IsType<JournalEventEnvelope>(journalEvent);
    }

    private sealed class RecordingSystemBodyDataClient(SystemBodyDataLoadResult result) : ISystemBodyDataClient
    {
        public int CallCount { get; private set; }

        public Task<SystemBodyDataLoadResult> GetAsync(
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        )
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private sealed class StubEliteGameProcessDetector(bool isGameRunning) : IEliteGameProcessDetector
    {
        public bool IsGameRunning { get; set; } = isGameRunning;

        public bool IsRunning() => IsGameRunning;
    }

    private sealed class SequenceSystemBodyDataClient : ISystemBodyDataClient
    {
        private readonly Queue<SystemBodyDataLoadResult> results;

        public SequenceSystemBodyDataClient(params SystemBodyDataLoadResult[] results)
        {
            this.results = new Queue<SystemBodyDataLoadResult>(results);
        }

        public int CallCount { get; private set; }

        public Task<SystemBodyDataLoadResult> GetAsync(
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        )
        {
            CallCount++;
            return Task.FromResult(results.Dequeue());
        }
    }

    private sealed class BlockingSystemBodyDataClient : ISystemBodyDataClient
    {
        private readonly Lock sync = new();
        private readonly List<long> requestedAddresses = [];
        private readonly List<long> canceledAddresses = [];
        private readonly Dictionary<long, TaskCompletionSource> requestStartedByAddress = [];
        private readonly TaskCompletionSource firstRequestStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public Task FirstRequestStarted => firstRequestStarted.Task;

        public IReadOnlyList<long> RequestedAddresses
        {
            get
            {
                lock (sync)
                {
                    return requestedAddresses.ToArray();
                }
            }
        }

        public IReadOnlyList<long> CanceledAddresses
        {
            get
            {
                lock (sync)
                {
                    return canceledAddresses.ToArray();
                }
            }
        }

        public Task WaitForRequestAsync(long systemAddress)
        {
            lock (sync)
            {
                if (requestedAddresses.Contains(systemAddress))
                {
                    return Task.CompletedTask;
                }

                if (!requestStartedByAddress.TryGetValue(systemAddress, out TaskCompletionSource? requestStarted))
                {
                    requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    requestStartedByAddress.Add(systemAddress, requestStarted);
                }

                return requestStarted.Task;
            }
        }

        public Task<SystemBodyDataLoadResult> GetAsync(
            string systemName,
            long systemAddress,
            CancellationToken cancellationToken = default
        )
        {
            lock (sync)
            {
                requestedAddresses.Add(systemAddress);
                if (requestStartedByAddress.Remove(systemAddress, out TaskCompletionSource? requestStarted))
                {
                    requestStarted.TrySetResult();
                }
            }

            firstRequestStarted.TrySetResult();

            var completion = new TaskCompletionSource<SystemBodyDataLoadResult>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            cancellationToken.Register(() =>
            {
                lock (sync)
                {
                    canceledAddresses.Add(systemAddress);
                }

                completion.TrySetCanceled(cancellationToken);
            });
            return completion.Task;
        }
    }

    private sealed class StubBoxelResolver(IReadOnlyList<BoxelSystemObservation> systems) : IBoxelSystemResolver
    {
        public Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            return Task.FromResult<IReadOnlyList<BoxelSystemObservation>>(
                systems
                    .Where(system => string.Equals(system.Boxel.Prefix, boxel.Prefix, StringComparison.Ordinal))
                    .ToArray()
            );
        }
    }

    private sealed class RecordingGreenGasGiantClient : IGreenGasGiantClient
    {
        public List<GreenGasGiantCandidate> Candidates { get; } = [];

        public Task PublishAsync(GreenGasGiantCandidate candidate, CancellationToken cancellationToken = default)
        {
            Candidates.Add(candidate);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingInaraPublisher : IInaraPublisher
    {
        private readonly TaskCompletionSource cancellationRecorded = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public List<InaraPublicationUpdate> Calls { get; } = [];

        public Task CancellationRecorded => cancellationRecorded.Task;

        public int CancellationCount { get; private set; }

        /// <summary>Records whether the workspace requested durable account-specific removal.</summary>
        public bool? LastDiscardRetainedReports { get; private set; }

        public Task<InaraPublicationResult> ApplyAsync(
            InaraPublicationUpdate update,
            CancellationToken cancellationToken = default
        )
        {
            Calls.Add(update);
            return Task.FromResult(
                new InaraPublicationResult(
                    QueuedEventCount: 0,
                    AcceptedEventCount: update.AllowPublishing && update.JournalEvents.Count > 0 ? 1 : 0,
                    PendingEventCount: 0,
                    QueuedEventNames: [],
                    Warnings: []
                )
            );
        }

        public Task<InaraPublicationResult> StopAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(InaraPublicationResult.Empty);
        }

        /// <summary>Implements the test publisher cancellation contract without contacting an external provider.</summary>
        public void CancelPendingPublication(bool discardRetainedReports = false)
        {
            CancellationCount++;
            LastDiscardRetainedReports = discardRetainedReports;
            cancellationRecorded.TrySetResult();
        }

        public void Dispose() { }
    }

    private sealed class RecordingEdsmPublisher : IEdsmPublisher
    {
        private readonly TaskCompletionSource cancellationRecorded = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public List<EdsmPublicationUpdate> Calls { get; } = [];

        public Task CancellationRecorded => cancellationRecorded.Task;

        public int CancellationCount { get; private set; }

        /// <summary>Records whether the workspace requested durable account-specific removal.</summary>
        public bool? LastDiscardRetainedReports { get; private set; }

        public Task<EdsmPublicationResult> ApplyAsync(
            EdsmPublicationUpdate update,
            CancellationToken cancellationToken = default
        )
        {
            Calls.Add(update);
            return Task.FromResult(
                new EdsmPublicationResult(
                    QueuedEventCount: 0,
                    AcceptedEventCount: update.AllowPublishing && update.JournalEvents.Count > 0 ? 1 : 0,
                    PendingEventCount: 0,
                    QueuedEventNames: [],
                    Warnings: []
                )
            );
        }

        public Task<EdsmPublicationResult> StopAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(EdsmPublicationResult.Empty);
        }

        /// <summary>Implements the test publisher cancellation contract without contacting an external provider.</summary>
        public void CancelPendingPublication(bool discardRetainedReports = false)
        {
            CancellationCount++;
            LastDiscardRetainedReports = discardRetainedReports;
            cancellationRecorded.TrySetResult();
        }

        public void Dispose() { }
    }

    private sealed class ThrowingInaraPublisher(Exception? disposeException = null) : IInaraPublisher
    {
        public Task<InaraPublicationResult> ApplyAsync(
            InaraPublicationUpdate update,
            CancellationToken cancellationToken = default
        )
        {
            throw new InvalidOperationException("simulated Inara failure");
        }

        public Task<InaraPublicationResult> StopAsync(CancellationToken cancellationToken = default)
        {
            if (disposeException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(disposeException).Throw();
            }

            return Task.FromResult(InaraPublicationResult.Empty);
        }

        /// <summary>Implements the test publisher cancellation contract without contacting an external provider.</summary>
        public void CancelPendingPublication(bool discardRetainedReports = false) { }

        public void Dispose() { }
    }

    private sealed class RecordingEdAstroPublisher : IEdAstroPublisher
    {
        internal List<bool> SuspensionStates { get; } = [];
        internal bool Enabled { get; private set; }
        internal List<EdAstroApplyRequest> Calls { get; } = [];

        /// <summary>Provides apply for the isolated test fixture.</summary>
        public void Apply(EdAstroApplyRequest request) => Calls.Add(request);

        /// <summary>Provides set enabled for the isolated test fixture.</summary>
        public void SetEnabled(bool enabled) => Enabled = enabled;

        /// <summary>Provides set suspended for the isolated test fixture.</summary>
        public void SetSuspended(bool suspended) => SuspensionStates.Add(suspended);

        /// <summary>Releases the isolated test resources after assertions complete.</summary>
        public void Dispose() { }
    }

    private sealed class RecordingEddnPublisher(Action? whenApplied = null) : IEddnPublisher
    {
        public List<EddnCall> Calls { get; } = [];

        public List<bool> SuspensionStates { get; } = [];
        public List<bool> CompanionStates { get; } = [];

        /// <summary>Records source revocation independently of transport suspension.</summary>
        public void SetCompanionDataAllowed(bool allowed) => CompanionStates.Add(allowed);

        public Task<EddnPublicationResult> ApplyAsync(
            EddnApplyRequest request,
            CancellationToken cancellationToken = default
        )
        {
            ArgumentNullException.ThrowIfNull(request);
            Calls.Add(
                new EddnCall(
                    request.JournalEvents.ToArray(),
                    request.Enabled,
                    request.AllowPublishing,
                    request.AllowSharedData,
                    request.CommanderName,
                    request.FrontierId,
                    request.GameVersion,
                    request.GameBuild
                )
            );
            IReadOnlyList<EddnPublishedEvent> published =
                request.Enabled && request.AllowPublishing && request.JournalEvents.Count > 0
                    ?
                    [
                        new EddnPublishedEvent(
                            request.JournalEvents[0].EventName,
                            "https://eddn.edcd.io/schemas/test/1",
                            UsesTestSchemas: false
                        ),
                    ]
                    : [];
            whenApplied?.Invoke();
            return Task.FromResult(new EddnPublicationResult(published, []));
        }

        public void SetEnabled(bool enabled) { }

        public void SetSuspended(bool suspended)
        {
            SuspensionStates.Add(suspended);
        }
    }

    private sealed class RecordingVoxStellarPublisher : IVoxStellarPublisher
    {
        public bool IsConfigured => true;

        public List<VoxStellarCall> Calls { get; } = [];

        public List<bool> EnabledStates { get; } = [];

        public Task<VoxStellarPublicationResult> ApplyAsync(
            VoxStellarApplyRequest request,
            CancellationToken cancellationToken = default
        )
        {
            Calls.Add(
                new VoxStellarCall(
                    request.JournalEvents.ToArray(),
                    request.CommanderName,
                    request.Enabled,
                    request.AllowPublishing
                )
            );
            IReadOnlyList<string> queued =
                request.Enabled && request.AllowPublishing
                    ? request.JournalEvents.Select(journalEvent => journalEvent.EventName).ToArray()
                    : [];
            return Task.FromResult(new VoxStellarPublicationResult(queued, []));
        }

        public void SetEnabled(bool enabled)
        {
            EnabledStates.Add(enabled);
        }
    }

    private sealed record VoxStellarCall(
        IReadOnlyList<JournalEventEnvelope> Events,
        string? CommanderName,
        bool Enabled,
        bool AllowPublishing
    );

    private sealed record EddnCall(
        IReadOnlyList<JournalEventEnvelope> Events,
        bool Enabled,
        bool AllowPublishing,
        bool AllowSharedData,
        string? CommanderName,
        string? FrontierId,
        string? GameVersion,
        string? GameBuild
    );

    private sealed class CountingScreenshotProcessor : IScreenshotProcessingService
    {
        public int CallCount { get; private set; }

        public IReadOnlyList<JournalEventEnvelope> Events { get; private set; } = [];

        public string? CommanderName { get; private set; }

        public Task<ScreenshotProcessingResult> ProcessAsync(
            IReadOnlyList<JournalEventEnvelope> journalEvents,
            ScreenshotProcessingPreferences preferences,
            string? commanderName,
            IReadOnlyDictionary<JournalEventEnvelope, ScreenshotGuardianContext>? guardianContexts = null,
            ScreenshotNavigationContext? navigationContext = null,
            CancellationToken cancellationToken = default
        )
        {
            CallCount++;
            Events = journalEvents;
            CommanderName = commanderName;
            return Task.FromResult(ScreenshotProcessingResult.Empty);
        }
    }

    private sealed class StubFirstFootfallInferenceService(
        FirstFootfallInferenceResult result,
        Exception? disposeException = null,
        Action? whenDetected = null
    ) : IFirstFootfallInferenceService
    {
        public int CallCount { get; private set; }

        public bool IsAvailable => true;

        public string? UnavailableReason => null;

        public Task<FirstFootfallInferenceResult> DetectAsync(
            FirstFootfallInferencePreferences preferences,
            CancellationToken cancellationToken = default
        )
        {
            CallCount++;
            whenDetected?.Invoke();
            return Task.FromResult(result);
        }

        public void Dispose()
        {
            if (disposeException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(disposeException).Throw();
            }
        }
    }

    private sealed class MutableGameWindowSwitcher : IGameWindowSwitcher
    {
        public int AvailableWindowCount { get; set; }

        public int GetAvailableWindowCount() => AvailableWindowCount;

        public bool TryActivateCurrent() => AvailableWindowCount > 0;

        public bool TryActivateNext() => AvailableWindowCount > 1;

        public void Dispose() { }
    }
}
