using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Diagnostics;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed partial class MainWindowJournalSerializationTests
{
    /// <summary>Refresh waits for an earlier poll to finish using its dock, including when another waiting monitor is canceled.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RefreshKeepsEventTimeDockUntilEarlierMonitorFinishes(
        bool cancelWaitingMonitor,
        bool closeDuringManualRefresh
    )
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-journal-serialization-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        using var handler = new CargoRecoveryHandler();
        using var network = new HttpClient(handler);
        using var monitorCancellation = new CancellationTokenSource();
        Task monitor = Task.CompletedTask;
        Task refresh = Task.CompletedTask;
        MainWindowViewModel? viewModel = null;
        try
        {
            string journals = Path.Combine(root, "journals");
            Directory.CreateDirectory(journals);
            string journal = Path.Combine(journals, "Journal.2026-10-08T120000.01.log");
            await File.WriteAllTextAsync(
                journal,
                """
                {"timestamp":"2026-10-08T12:00:00Z","event":"Fileheader","Odyssey":true}
                {"timestamp":"2026-10-08T12:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
                {"timestamp":"2026-10-08T12:00:02Z","event":"LoadGame","Commander":"Drew","FID":"F123","Ship":"CobraMkIII"}
                {"timestamp":"2026-10-08T12:00:03Z","event":"Docked","MarketID":42,"SystemAddress":20,"StarSystem":"Test","StationName":"ABC-123","StationType":"FleetCarrier","StationServices":["commodities"]}
                """ + "\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(journals, "Status.json"),
                "{\"event\":\"Status\",\"Flags\":16777216}"
            );
            var paths = new AppDataPaths(
                Path.Combine(root, "config"),
                Path.Combine(root, "profile"),
                Path.Combine(root, "cache"),
                []
            )
            {
                SettingsFrontierId = "F123",
            };
            var settings = new ColonizationSettingsStore(paths.UiSettingsPath);
            settings.SaveEnabled(true);
            settings.SaveFleetCarrierCargoSyncEnabled(true);
            settings.SavePendingCargoAdjustments([
                new ColonizationPendingCargoAdjustment(
                    "Drew|F123|True",
                    42,
                    new() { ["steel"] = 1 },
                    null,
                    new() { ["steel"] = 100 },
                    Attempted: false,
                    OutcomeUnknown: false
                ),
            ]);
            await new CommanderProfileStore(paths.DataDirectory).SaveRavenColonialApiKeyAsync(
                "F123",
                "Drew",
                true,
                "test-key"
            );
            viewModel = MainWindowViewModelTestBuilder.Create(
                journals,
                builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(network)
            );
            await viewModel.RefreshAsync();
            Assert.Equal("ABC-123", viewModel.Colonization.ConstructionTitle);
            await File.AppendAllTextAsync(
                journal,
                "{\"timestamp\":\"2026-10-08T12:00:04Z\",\"event\":\"CargoTransfer\",\"Transfers\":[{\"Type\":\"Steel\",\"Count\":4,\"Direction\":\"tocarrier\"}]}\n"
            );
            handler.BlockRecovery = true;
            monitor = closeDuringManualRefresh
                ? viewModel.RefreshAsync()
                : viewModel.MonitorAsync(TimeSpan.FromSeconds(10), monitorCancellation.Token);
            await handler.EnteredRecovery.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (closeDuringManualRefresh)
            {
                Task closing = viewModel.DisposeAsync().AsTask();
                Assert.False(closing.IsCompleted);
                handler.ReleaseRecovery.TrySetResult(true);
                await Task.WhenAll(monitor, closing).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Contains(handler.Adjustments, call => call.MarketId == 42 && call.Cargo["steel"] == 4);
                return;
            }
            if (cancelWaitingMonitor)
            {
                using var waiterCancellation = new CancellationTokenSource();
                Task waiter = viewModel.MonitorAsync(TimeSpan.FromSeconds(10), waiterCancellation.Token);
                await waiterCancellation.CancelAsync();
                await waiter.WaitAsync(TimeSpan.FromSeconds(5));
            }
            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-10-08T12:00:05Z","event":"Docked","MarketID":43,"SystemAddress":30,"StarSystem":"Later","StationName":"XYZ-456","StationType":"FleetCarrier","StationServices":["commodities"]}
                {"timestamp":"2026-10-08T12:00:06Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":2,"Direction":"tocarrier"}]}
                """ + "\n"
            );
            var refreshing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.IsBusy) && viewModel.IsBusy)
                {
                    refreshing.TrySetResult(true);
                }
            };
            refresh = viewModel.RefreshAsync();
            await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAny(refresh, Task.Delay(TimeSpan.FromMilliseconds(200)));
            Assert.False(refresh.IsCompleted);
            Assert.Equal("ABC-123", viewModel.Colonization.ConstructionTitle);
            handler.ReleaseRecovery.TrySetResult(true);
            await refresh.WaitAsync(TimeSpan.FromSeconds(10));
            await monitorCancellation.CancelAsync();
            await monitor.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Contains(handler.Adjustments, call => call.MarketId == 42 && call.Cargo["steel"] == 4);
            Assert.Contains(handler.Adjustments, call => call.MarketId == 43 && call.Cargo["steel"] == 2);
            Assert.DoesNotContain(handler.Adjustments, call => call.MarketId == 43 && call.Cargo["steel"] == 4);
        }
        finally
        {
            handler.ReleaseRecovery.TrySetResult(true);
            await monitorCancellation.CancelAsync();
            await Task.WhenAll(monitor, refresh);
            if (viewModel is not null)
            {
                await viewModel.DisposeAsync();
            }
            Directory.Delete(root, true);
        }
    }

    private sealed class CargoRecoveryHandler : HttpMessageHandler
    {
        public bool? ProjectMember { get; init; }
        public bool RejectCargo { get; init; }
        public bool BlockRecovery { get; set; }
        public TaskCompletionSource<bool> EnteredRecovery { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseRecovery { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<(long MarketId, Dictionary<string, int> Cargo)> Adjustments { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/api/fc/42" && BlockRecovery)
            {
                EnteredRecovery.TrySetResult(true);
                await ReleaseRecovery.Task.WaitAsync(cancellationToken);
            }
            if (request.Method == HttpMethod.Patch && path.EndsWith("/cargo", StringComparison.Ordinal))
            {
                Dictionary<string, int> cargo = (
                    await request.Content!.ReadFromJsonAsync<Dictionary<string, int>>(cancellationToken)
                )!;
                long market = long.Parse(path.Split('/')[3], System.Globalization.CultureInfo.InvariantCulture);
                Adjustments.Add((market, cargo));
                if (RejectCargo)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden)
                    {
                        Content = new StringContent("private response"),
                    };
                }
                return Json(new Dictionary<string, int> { ["steel"] = 100 + cargo["steel"] });
            }
            if (path is "/api/fc/42" or "/api/fc/43")
            {
                return Json(Carrier(path.EndsWith("42", StringComparison.Ordinal) ? 42 : 43));
            }
            if (path.EndsWith("/fc/all", StringComparison.Ordinal))
            {
                return Json(ProjectMember.HasValue ? new[] { Carrier(43) } : new[] { Carrier(42), Carrier(43) });
            }
            if (path.EndsWith("/active", StringComparison.Ordinal) && ProjectMember is { } member)
            {
                return Json(
                    new[]
                    {
                        new ColonizationProject
                        {
                            BuildId = "shared",
                            BuildType = "no_truss",
                            BuildName = "Port",
                            SystemName = "Test",
                            Commanders = new()
                            {
                                ["Owner"] = [],
                                ["Other"] = [],
                                [member ? "Drew" : "Guest"] = [],
                            },
                            LinkedFleetCarriers = [new() { MarketId = 42, Name = "ABC-123" }],
                        },
                    }
                );
            }
            if (
                path.EndsWith("/active", StringComparison.Ordinal)
                || path.EndsWith("/hiddenIDs", StringComparison.Ordinal)
            )
            {
                return Json(Array.Empty<string>());
            }
            if (path.EndsWith("/primary", StringComparison.Ordinal))
            {
                return Json<string?>(null);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static ColonizationFleetCarrier Carrier(long market) =>
            new()
            {
                MarketId = market,
                Name = market == 42 ? "ABC-123" : "XYZ-456",
                Cargo = new() { ["steel"] = 100 },
            };

        private static HttpResponseMessage Json<T>(T value) =>
            new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(value, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            };
    }

    [Theory]
    [InlineData(true, false, "acknowledged")]
    [InlineData(true, true, "Forbidden")]
    [InlineData(false, false, "not linked")]
    public async Task SharedBuildCargoReportsDeliveryOrReasonForSkipping(bool member, bool rejected, string outcome)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        using var handler = new CargoRecoveryHandler { ProjectMember = member, RejectCargo = rejected };
        using var network = new HttpClient(handler);
        try
        {
            (string journal, AppDataPaths paths) = await PrepareCargoShutdownSessionAsync(root, false);
            var log = new ApplicationLogService(paths.DataDirectory);
            await using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(
                Path.GetDirectoryName(journal)!,
                builder =>
                    builder.WithAppDataPaths(paths).WithExternalNetworkClient(network).WithApplicationLogService(log)
            );
            await model.RefreshAsync();
            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-10-08T12:00:05Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}]}
                """ + "\n"
            );
            await model.RefreshAsync();
            if (member)
            {
                (long MarketId, Dictionary<string, int> Cargo) adjustment = Assert.Single(handler.Adjustments);
                Assert.Equal(42, adjustment.MarketId);
                Assert.Equal(10, adjustment.Cargo["steel"]);
                Assert.Contains("steel=+10", log.Text, StringComparison.Ordinal);
            }
            else
            {
                Assert.Empty(handler.Adjustments);
            }
            Assert.Contains(
                log.Entries,
                line =>
                    line.Contains("market=42", StringComparison.Ordinal)
                    && line.Contains(outcome, StringComparison.Ordinal)
            );
            Assert.DoesNotContain("test-key", log.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("private response", log.Text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SquadronBankIgnoresOnFootCargoAndStartsFromTheBoardedShipsInventory(bool separatePoll)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        using var handler = new CargoRecoveryHandler();
        using var network = new HttpClient(handler);
        try
        {
            (string journal, AppDataPaths paths) = await PrepareCargoShutdownSessionAsync(root, true);
            string folder = Path.GetDirectoryName(journal)!;
            await using MainWindowViewModel model = MainWindowViewModelTestBuilder.Create(
                folder,
                builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(network)
            );
            await model.RefreshAsync();
            await File.WriteAllTextAsync(
                Path.Combine(folder, "Status.json"),
                """{"timestamp":"2026-10-08T12:00:07Z","event":"Status","Flags":0,"Flags2":9}"""
            );
            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-10-08T12:00:05Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}]}
                {"timestamp":"2026-10-08T12:00:06Z","event":"Cargo","Vessel":"Ship","Inventory":[{"Name":"steel","Count":35}]}
                """ + "\n"
            );
            if (separatePoll)
            {
                await model.RefreshAsync();
                Assert.Equal(15, Assert.Single(handler.Adjustments).Cargo["steel"]);
            }
            await File.AppendAllTextAsync(
                journal,
                """{"timestamp":"2026-10-08T12:00:07Z","event":"Disembark","OnStation":true,"SRV":false}""" + "\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(folder, "Cargo.json"),
                """{"timestamp":"2026-10-08T12:00:08Z","event":"Cargo","Vessel":"Ship","Count":0,"Inventory":[]}"""
            );
            await model.RefreshAsync();
            Assert.Equal(15, Assert.Single(handler.Adjustments).Cargo["steel"]);
            await File.AppendAllTextAsync(
                journal,
                """{"timestamp":"2026-10-08T12:00:08Z","event":"Cargo","Vessel":"Ship","Inventory":[{"Name":"steel","Count":4}]}"""
                    + "\n"
            );
            await model.RefreshAsync();
            await File.AppendAllTextAsync(
                journal,
                """{"timestamp":"2026-10-08T12:00:09Z","event":"Embark","OnStation":true,"SRV":false}""" + "\n"
            );
            await model.RefreshAsync();
            await File.WriteAllTextAsync(
                Path.Combine(folder, "Cargo.json"),
                """{"timestamp":"2026-10-08T12:00:10Z","event":"Cargo","Vessel":"Ship","Count":20,"Inventory":[{"Name":"steel","Count":20}]}"""
            );
            await model.RefreshAsync();
            Assert.Single(handler.Adjustments);
            await File.AppendAllTextAsync(
                journal,
                """{"timestamp":"2026-10-08T12:00:11Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":3,"Direction":"toship"}]}"""
                    + "\n"
            );
            await model.RefreshAsync();
            Assert.Equal([15, -3], handler.Adjustments.Select(item => item.Cargo["steel"]));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Application and game shutdown retain the final personal or squadron movement without needing undocking.</summary>
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, false, true)]
    public async Task ShutdownCapturesTheLastUnpolledCargoWithoutRequiringUndock(
        bool gameShutdown,
        bool squadron,
        bool consumeWhileRunning,
        bool mainMenuFirst
    )
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-cargo-shutdown-{Guid.NewGuid():N}");
        using var handler = new CargoRecoveryHandler();
        using var network = new HttpClient(handler);
        MainWindowViewModel? viewModel = null;
        try
        {
            (string journal, AppDataPaths paths) = await PrepareCargoShutdownSessionAsync(root, squadron);
            viewModel = MainWindowViewModelTestBuilder.Create(
                Path.GetDirectoryName(journal)!,
                builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(network)
            );
            await viewModel.RefreshAsync();
            string tail =
                """
                    {"timestamp":"2026-10-08T12:00:05Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}]}
                    """ + "\n";
            if (squadron)
            {
                // The shared bank journal count differs from the actual ship inventory movement.
                tail +=
                    """
                        {"timestamp":"2026-10-08T12:00:06Z","event":"Cargo","Vessel":"Ship","Count":35,"Inventory":[{"Name":"steel","Count":35,"Stolen":0}]}
                        """ + "\n";
            }
            if (mainMenuFirst)
            {
                tail += "{\"timestamp\":\"2026-10-08T12:00:07Z\",\"event\":\"Music\",\"MusicTrack\":\"MainMenu\"}\n";
            }
            if (gameShutdown)
            {
                tail += "{\"timestamp\":\"2026-10-08T12:00:07Z\",\"event\":\"Shutdown\"}\n";
            }
            await File.AppendAllTextAsync(journal, tail);
            if (gameShutdown || mainMenuFirst)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(Path.GetDirectoryName(journal)!, "Status.json"),
                    "{\"timestamp\":\"2026-10-08T12:00:08Z\",\"event\":\"Status\",\"Flags\":0}"
                );
            }
            if (consumeWhileRunning)
            {
                await viewModel.RefreshAsync();
                Assert.Equal(squadron ? 15 : 10, Assert.Single(handler.Adjustments).Cargo["steel"]);
            }

            await viewModel.DisposeAsync();

            Assert.Equal(squadron ? 15 : 10, Assert.Single(handler.Adjustments).Cargo["steel"]);
            Assert.Empty(new ColonizationSettingsStore(paths.UiSettingsPath).LoadPendingCargoAdjustments());
        }
        finally
        {
            if (viewModel is not null)
            {
                await viewModel.DisposeAsync();
            }
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Final capture rejects companion cargo newer than the first end marker, including across separate polls.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task FinalCargoCaptureAcceptsOnlyCompanionSnapshotsBeforeSessionEnd(
        bool laterForeignSnapshot,
        bool mainMenuFirst,
        bool separatePolls
    )
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-cargo-final-source-{Guid.NewGuid():N}");
        using var handler = new CargoRecoveryHandler();
        using var network = new HttpClient(handler);
        MainWindowViewModel? viewModel = null;
        try
        {
            (string journal, AppDataPaths paths) = await PrepareCargoShutdownSessionAsync(root, true);
            viewModel = MainWindowViewModelTestBuilder.Create(
                Path.GetDirectoryName(journal)!,
                builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(network)
            );
            await viewModel.RefreshAsync();
            string ending = mainMenuFirst
                ? """{"timestamp":"2026-10-08T12:00:07Z","event":"Music","MusicTrack":"MainMenu"}"""
                : """{"timestamp":"2026-10-08T12:00:07Z","event":"Shutdown"}""";
            await File.AppendAllTextAsync(
                journal,
                """{"timestamp":"2026-10-08T12:00:05Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}]}"""
                    + "\n"
                    + ending
                    + "\n"
            );
            if (separatePolls)
            {
                await viewModel.RefreshAsync();
            }
            if (mainMenuFirst)
            {
                await File.AppendAllTextAsync(
                    journal,
                    """{"timestamp":"2026-10-08T12:00:10Z","event":"Shutdown"}""" + "\n"
                );
            }
            int count = laterForeignSnapshot ? 90 : 35;
            int second = laterForeignSnapshot ? 8 : 6;
            await File.WriteAllTextAsync(
                Path.Combine(Path.GetDirectoryName(journal)!, "Cargo.json"),
                $$"""{"timestamp":"2026-10-08T12:00:0{{second}}Z","event":"Cargo","Vessel":"Ship","Count":{{count}},"Inventory":[{"Name":"steel","Count":{{count}}}]}"""
            );

            await viewModel.RefreshAsync();
            await viewModel.DisposeAsync();

            Assert.Equal(laterForeignSnapshot ? 10 : 15, Assert.Single(handler.Adjustments).Cargo["steel"]);
            Assert.Empty(new ColonizationSettingsStore(paths.UiSettingsPath).LoadPendingCargoAdjustments());
        }
        finally
        {
            if (viewModel is not null)
            {
                await viewModel.DisposeAsync();
            }
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>A resumed session accepts its current inventory even when the batch also contains an earlier MainMenu event.</summary>
    [Fact]
    public async Task ResumedSessionAcceptsFreshCompanionCargoInTheSamePoll()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-cargo-resume-{Guid.NewGuid():N}");
        using var handler = new CargoRecoveryHandler();
        using var network = new HttpClient(handler);
        MainWindowViewModel? model = null;
        try
        {
            (string journal, AppDataPaths paths) = await PrepareCargoShutdownSessionAsync(root, true);
            model = MainWindowViewModelTestBuilder.Create(
                Path.GetDirectoryName(journal)!,
                builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(network)
            );
            await model.RefreshAsync();
            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-10-08T12:00:05Z","event":"Music","MusicTrack":"MainMenu"}
                {"timestamp":"2026-10-08T12:00:06Z","event":"LoadGame","Commander":"Drew","FID":"F123","Ship":"CobraMkIII"}
                {"timestamp":"2026-10-08T12:00:07Z","event":"Location","Docked":true,"MarketID":42,"SystemAddress":20,"StarSystem":"Test","StationName":"ABC-123","StationType":"FleetCarrier","StationServices":["commodities","squadronBank"]}
                {"timestamp":"2026-10-08T12:00:08Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":10,"Direction":"tocarrier"}]}
                """ + "\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(Path.GetDirectoryName(journal)!, "Cargo.json"),
                """{"timestamp":"2026-10-08T12:00:09Z","event":"Cargo","Vessel":"Ship","Count":35,"Inventory":[{"Name":"steel","Count":35}]}"""
            );

            await model.RefreshAsync();

            Assert.Equal(15, Assert.Single(handler.Adjustments).Cargo["steel"]);
        }
        finally
        {
            if (model is not null)
            {
                await model.DisposeAsync();
            }
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Losing the journal drive does not throw during disposal or prevent the retained cargo drain.</summary>
    [Fact]
    public async Task MissingJournalFolderAtShutdownStillFlushesRetainedCargo()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-cargo-missing-{Guid.NewGuid():N}");
        using var handler = new CargoRecoveryHandler();
        using var network = new HttpClient(handler);
        MainWindowViewModel? model = null;
        try
        {
            (string journal, AppDataPaths paths) = await PrepareCargoShutdownSessionAsync(root, false);
            new ColonizationSettingsStore(paths.UiSettingsPath).SavePendingCargoAdjustments([
                new("Drew|F123|True", 42, new() { ["steel"] = 4 }, null, null, Attempted: false, OutcomeUnknown: false),
            ]);
            model = MainWindowViewModelTestBuilder.Create(
                Path.GetDirectoryName(journal)!,
                builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(network)
            );
            await model.RefreshAsync();
            Directory.Delete(Path.GetDirectoryName(journal)!, true);

            await model.DisposeAsync();

            Assert.Equal(4, Assert.Single(handler.Adjustments).Cargo["steel"]);
            Assert.Empty(new ColonizationSettingsStore(paths.UiSettingsPath).LoadPendingCargoAdjustments());
        }
        finally
        {
            if (model is not null)
            {
                await model.DisposeAsync();
            }
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Canceling an earlier recovery keeps newly consumed cargo durable for the final shutdown attempt.</summary>
    [Fact]
    public async Task CancellationDuringRecoveryRetainsTheNewBatchAndShutdownFinishesIt()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-cargo-cancel-{Guid.NewGuid():N}");
        using var handler = new CargoRecoveryHandler();
        using var network = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        MainWindowViewModel? viewModel = null;
        Task monitoring = Task.CompletedTask;
        try
        {
            (string journal, AppDataPaths paths) = await PrepareCargoShutdownSessionAsync(root, false);
            var settings = new ColonizationSettingsStore(paths.UiSettingsPath);
            settings.SavePendingCargoAdjustments([
                new("Drew|F123|True", 42, new() { ["steel"] = 1 }, null, null, Attempted: false, OutcomeUnknown: false),
            ]);
            viewModel = MainWindowViewModelTestBuilder.Create(
                Path.GetDirectoryName(journal)!,
                builder => builder.WithAppDataPaths(paths).WithExternalNetworkClient(network)
            );
            await viewModel.RefreshAsync();
            await File.AppendAllTextAsync(
                journal,
                """
                {"timestamp":"2026-10-08T12:00:05Z","event":"CargoTransfer","Transfers":[{"Type":"Steel","Count":4,"Direction":"tocarrier"}]}
                """ + "\n"
            );
            handler.BlockRecovery = true;
            monitoring = viewModel.MonitorAsync(TimeSpan.FromSeconds(10), cancellation.Token);
            await handler.EnteredRecovery.Task.WaitAsync(TimeSpan.FromSeconds(5));

            IReadOnlyList<ColonizationPendingCargoAdjustment> pending = settings.LoadPendingCargoAdjustments();
            Assert.Equal(2, pending.Count);
            Assert.Contains(pending, item => item.Delta["steel"] == 4 && !item.Attempted);
            await cancellation.CancelAsync();
            await monitoring.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(handler.Adjustments);
            Assert.Equal(2, settings.LoadPendingCargoAdjustments().Count);
            handler.BlockRecovery = false;
            handler.ReleaseRecovery.TrySetResult(true);

            await viewModel.DisposeAsync();

            Assert.Collection(
                handler.Adjustments,
                item => Assert.Equal(1, item.Cargo["steel"]),
                item => Assert.Equal(4, item.Cargo["steel"])
            );
            Assert.Empty(settings.LoadPendingCargoAdjustments());
        }
        finally
        {
            handler.BlockRecovery = false;
            handler.ReleaseRecovery.TrySetResult(true);
            await cancellation.CancelAsync();
            await monitoring;
            if (viewModel is not null)
            {
                await viewModel.DisposeAsync();
            }
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Creates a commander-scoped carrier session and explicit sync consent using isolated journal and settings files.</summary>
    private static async Task<(string Journal, AppDataPaths Paths)> PrepareCargoShutdownSessionAsync(
        string root,
        bool squadron
    )
    {
        string journals = Path.Combine(root, "journals");
        Directory.CreateDirectory(journals);
        string journal = Path.Combine(journals, "Journal.2026-10-08T120000.01.log");
        string services = squadron ? "\"commodities\",\"squadronBank\"" : "\"commodities\"";
        await File.WriteAllTextAsync(
            journal,
            $$"""
            {"timestamp":"2026-10-08T12:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"2026-10-08T12:00:01Z","event":"Commander","Name":"Drew","FID":"F123"}
            {"timestamp":"2026-10-08T12:00:02Z","event":"LoadGame","Commander":"Drew","FID":"F123","Ship":"CobraMkIII"}
            {"timestamp":"2026-10-08T12:00:03Z","event":"Cargo","Vessel":"Ship","Count":50,"Inventory":[{"Name":"steel","Count":50,"Stolen":0}]}
            {"timestamp":"2026-10-08T12:00:04Z","event":"Docked","MarketID":42,"SystemAddress":20,"StarSystem":"Test","StationName":"ABC-123","StationType":"FleetCarrier","StationServices":[{{services}}]}
            """ + "\n"
        );
        await File.WriteAllTextAsync(
            Path.Combine(journals, "Status.json"),
            "{\"event\":\"Status\",\"Flags\":16777216}"
        );
        var paths = new AppDataPaths(
            Path.Combine(root, "config"),
            Path.Combine(root, "profile"),
            Path.Combine(root, "cache"),
            []
        )
        {
            SettingsFrontierId = "F123",
        };
        var settings = new ColonizationSettingsStore(paths.UiSettingsPath);
        settings.SaveEnabled(true);
        settings.SaveFleetCarrierCargoSyncEnabled(true);
        await new CommanderProfileStore(paths.DataDirectory).SaveRavenColonialApiKeyAsync(
            "F123",
            "Drew",
            true,
            "test-key"
        );
        return (journal, paths);
    }
}
