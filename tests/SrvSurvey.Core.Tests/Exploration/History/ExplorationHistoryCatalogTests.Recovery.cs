using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SrvSurvey.Core.Exploration.History;

namespace SrvSurvey.Core.Tests.Exploration.History;

public sealed partial class ExplorationHistoryCatalogTests
{
    private const string ProofScan =
        """{"event":"Scan","SystemAddress":100,"BodyID":1,"PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""";
    private const string ProofMap =
        """{"event":"SAAScanComplete","SystemAddress":100,"BodyID":1,"ProbesUsed":5,"EfficiencyTarget":6}""";
    private const string ProofSale =
        """{"event":"SellExplorationData","Systems":["Proof system"],"TotalEarnings":2000000}""";
    private const string ProofMusic = """{"event":"Music","MusicTrack":"MainMenu"}""";

    [Fact]
    public async Task UnverifiedGrowingSourcesRemainBoundedAndCannotLoseEarlierUncertainty()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        string mapping = await WriteProofJournalAsync(fixture, "140000", ProofMap);
        string sale = await WriteProofJournalAsync(fixture, "160000", ProofSale);
        string originalSale = await File.ReadAllTextAsync(sale);
        var interrupt = new SynchronousProgress(progress =>
        {
            if (progress.IsPreparing && !progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(mapping))
            {
                File.Move(sale, sale + ".saved");
            }
        });
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals], interrupt));
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);
        File.Move(mapping, mapping + ".saved");
        File.Move(sale + ".saved", sale);
        await File.WriteAllTextAsync(sale, originalSale.Replace("2000000", "9000000", StringComparison.Ordinal));
        for (int index = 0; index < 10; index++)
        {
            await File.AppendAllTextAsync(sale, ProofMusic + "\n");
            _ = await Record.ExceptionAsync(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        }
        JsonArray bounded = await ReadProofManifestAsync(fixture);
        Assert.Single(bounded, item => item!["Name"]!.GetValue<string>() == Path.GetFileName(sale));
        Assert.Equal(2, bounded.Count);
        File.Move(mapping + ".saved", mapping);
        _ = await Record.ExceptionAsync(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.True(pending.RecoveryConfirmationRequired);
        Assert.False(pending.IsComplete);
        Assert.False((await fixture.Catalog.SynchronizeAsync([fixture.Journals])).IsComplete);
        await File.WriteAllTextAsync(sale, originalSale + string.Concat(Enumerable.Repeat(ProofMusic + "\n", 10)));
        ExplorationHistorySummary recovered = await fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
        Assert.Equal(0, recovered.UnsoldValue);
    }

    [Fact]
    public async Task AFailedConfirmedRebuildRetainsItsConfirmationRequirement()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await WriteProofJournalAsync(fixture, "140000", ProofMap, ProofSale);
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        JsonArray manifest = await ReadProofManifestAsync(fixture);
        JsonNode only = Assert.Single(manifest)!;
        only["PrefixHash"] = null;
        only["FormatVersion"] = 0;
        await WriteProofManifestAsync(fixture, manifest);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]));
        Assert.True((await fixture.Catalog.ReadSummaryAsync()).RecoveryConfirmationRequired);
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);
        ExplorationHistorySummary paused = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(paused.RecoveryConfirmationRequired);
        Assert.False(paused.IsComplete);
        ExplorationHistorySummary recovered = await fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.False(recovered.RecoveryConfirmationRequired);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyRecoveryRetainsItsOnlyKnownRecordOrHeader(bool emptyHeader)
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        string mapping = await WriteProofJournalAsync(fixture, "140000", ProofMap, ProofSale);
        string original = await File.ReadAllTextAsync(mapping);
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        JsonArray manifest = await ReadProofManifestAsync(fixture);
        JsonNode only = Assert.Single(manifest)!;
        only["PrefixHash"] = null;
        only["FormatVersion"] = 0;
        if (!emptyHeader)
        {
            only["RecordOffset"] = original.IndexOf(ProofMap, StringComparison.Ordinal);
            only["RecordHash"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ProofMap)));
        }
        await WriteProofManifestAsync(fixture, manifest);
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);
        await File.WriteAllTextAsync(
            mapping,
            emptyHeader
                ? string.Empty
                : original.Replace("\"ProbesUsed\":5", "\"ProbesUsed\":9", StringComparison.Ordinal)
        );
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]));
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);
        await File.WriteAllTextAsync(mapping, original);
        ExplorationHistorySummary recovered = await fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiscoveryInstabilityKeepsADeliveredSalePendingUntilItsSourceReturns(bool truncateOnce)
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string committed = await File.ReadAllTextAsync(fixture.JournalPath);
        fixture.Append([ProofSale]);
        string completeSale = await File.ReadAllTextAsync(fixture.JournalPath);
        bool truncated = false;
        var append = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(fixture.JournalPath))
            {
                if (truncateOnce)
                {
                    if (!truncated)
                    {
                        File.WriteAllText(fixture.JournalPath, committed);
                        truncated = true;
                    }
                }
                else
                {
                    File.AppendAllText(fixture.JournalPath, " ");
                }
            }
        });
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals], append));
        ExplorationHistorySummary paused = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(paused.IsComplete);
        Assert.False(paused.RecoveryConfirmationRequired);
        Assert.Equal(449200, paused.UnsoldValue);
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);
        if (truncateOnce)
        {
            await File.WriteAllTextAsync(fixture.JournalPath, completeSale);
        }
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(449200, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task DeferredSuffixCannotReuseAChangedCommittedCommander()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string latest = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string original = await File.ReadAllTextAsync(latest);
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await File.AppendAllTextAsync(latest, ProofMap + "\n");
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        await File.WriteAllTextAsync(
            latest,
            original.Replace("\"FID\":\"F100\"", "\"FID\":\"F200\"", StringComparison.Ordinal)
                + ProofMap
                + "\n"
                + ProofMusic
                + "\n"
        );
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        ExplorationHistorySummary paused = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(paused.IsComplete);
        Assert.Equal(449200, paused.UnsoldValue);
        await File.WriteAllTextAsync(latest, original + ProofMap + "\n" + ProofMusic + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        Assert.True((await fixture.Catalog.ReadSummaryAsync()).RecoveryConfirmationRequired);
        ExplorationHistorySummary recovered = await fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(2700541, recovered.UnsoldValue);
    }

    [Fact]
    public async Task ActiveJournalAppendDuringVerificationCompletesAndIndexesSubsequentSales()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        await File.AppendAllTextAsync(fixture.JournalPath, ProofMusic + "\n");
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMusic);

        bool appended = false;
        var liveAppend = new SynchronousProgress(progress =>
        {
            if (
                !appended
                && progress.IsPreparing
                && !progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(fixture.JournalPath)
            )
            {
                appended = true;
                File.AppendAllText(active, ProofMap + "\n");
            }
        });

        ExplorationHistorySummary first = await fixture.Catalog.SynchronizeAsync([fixture.Journals], liveAppend);
        Assert.True(appended);
        Assert.True(first.IsComplete);
        Assert.False(first.RecoveryConfirmationRequired);

        await File.AppendAllTextAsync(active, ProofSale + "\n");
        ExplorationHistorySummary sold = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(sold.IsComplete);
        Assert.False(sold.RecoveryConfirmationRequired);
        Assert.Equal(0, sold.UnsoldValue);
        Assert.Equal(2700541, sold.SoldValue);
        Assert.Equal(2000000, sold.SaleEarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveJournalAppendDuringValuationUpgradeRebuildDoesNotPauseRecovery(bool viaObserve)
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE metadata SET value='6' WHERE key='valuation_version';";
            await command.ExecuteNonQueryAsync();
        }
        await File.AppendAllTextAsync(active, ProofMap + "\n");

        ExplorationHistorySummary upgraded;
        if (viaObserve)
        {
            SrvSurvey.Core.Journal.JournalEventEnvelope[] live = fixture.Append([ProofMusic]);
            await File.AppendAllTextAsync(active, ProofSale + "\n");
            upgraded = await fixture.Catalog.ObserveAsync(live, [fixture.Journals]);
        }
        else
        {
            int activeDiscoveries = 0;
            bool appendedDuringPrepare = false;
            var upgradeProgress = new SynchronousProgress(progress =>
            {
                if (progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(active))
                {
                    activeDiscoveries++;
                }
                if (
                    !appendedDuringPrepare
                    && progress.IsPreparing
                    && !progress.IsDiscovering
                    && progress.CurrentFile == Path.GetFileName(fixture.JournalPath)
                )
                {
                    appendedDuringPrepare = true;
                    File.AppendAllText(active, ProofSale + "\n");
                }
            });
            upgraded = await fixture.Catalog.SynchronizeAsync([fixture.Journals], upgradeProgress);
            Assert.Equal(1, activeDiscoveries);
            Assert.True(appendedDuringPrepare);
        }

        Assert.True(upgraded.IsComplete);
        Assert.False(upgraded.RecoveryConfirmationRequired);
        ExplorationHistorySummary settled = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(settled.IsComplete);
        Assert.False(settled.RecoveryConfirmationRequired);
        Assert.Equal(0, settled.UnsoldValue);
        Assert.Equal(2700541, settled.SoldValue);
        Assert.Equal(2000000, settled.SaleEarnings);
    }

    [Fact]
    public async Task CancelledSynchronizationDuringPreparationDoesNotRequireManualRecoveryAfterJournalGrows()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        await File.AppendAllTextAsync(fixture.JournalPath, ProofMusic + "\n");
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMap);
        using var cts = new CancellationTokenSource();
        var cancelDuringPrepare = new SynchronousProgress(progress =>
        {
            if (
                progress.IsPreparing
                && !progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(fixture.JournalPath)
            )
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], cancelDuringPrepare, cts.Token)
        );

        await File.AppendAllTextAsync(active, ProofSale + "\n{\"event\":\"Shutdown\"}\n");
        ExplorationHistorySummary resumed = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(resumed.IsComplete);
        Assert.False(resumed.RecoveryConfirmationRequired);
        Assert.Equal(0, resumed.UnsoldValue);
        Assert.Equal(2700541, resumed.SoldValue);
        Assert.Equal(2000000, resumed.SaleEarnings);
    }

    [Fact]
    public async Task InPlaceSameLengthMutationDuringVerificationIsNotAcceptedAsAppendOnlyGrowth()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        await File.AppendAllTextAsync(fixture.JournalPath, ProofMusic + "\n");
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string originalSale = await File.ReadAllTextAsync(sale);
        bool tampered = false;
        var mutateInPlace = new SynchronousProgress(progress =>
        {
            if (
                !tampered
                && progress.IsPreparing
                && !progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(fixture.JournalPath)
            )
            {
                tampered = true;
                File.WriteAllText(sale, originalSale.Replace("2000000", "9000000", StringComparison.Ordinal));
                File.SetLastWriteTimeUtc(sale, File.GetLastWriteTimeUtc(sale).AddSeconds(5));
            }
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], mutateInPlace)
        );
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        Assert.True((await fixture.Catalog.ReadSummaryAsync()).RecoveryConfirmationRequired);
    }

    [Fact]
    public async Task RewritePlusAppendWithoutStoredHashLeavesRecoveryPending()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        await File.AppendAllTextAsync(fixture.JournalPath, ProofMusic + "\n");
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string originalSale = await File.ReadAllTextAsync(sale);
        bool tampered = false;
        var rewriteAndAppend = new SynchronousProgress(progress =>
        {
            if (
                !tampered
                && progress.IsPreparing
                && !progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(fixture.JournalPath)
            )
            {
                tampered = true;
                File.WriteAllText(
                    sale,
                    originalSale.Replace("2000000", "9000000", StringComparison.Ordinal) + ProofMusic + "\n"
                );
            }
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], rewriteAndAppend)
        );
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.Equal(0, pending.SaleEarnings);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        Assert.True((await fixture.Catalog.ReadSummaryAsync()).RecoveryConfirmationRequired);
    }

    [Fact]
    public async Task CancelledSynchronizationPreservesVerifiedSaleObligationIfJournalMovesAway()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        Assert.True((await fixture.Catalog.ReadSummaryAsync()).IsComplete);
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        using var cts = new CancellationTokenSource();
        var cancelDuringReplay = new SynchronousProgress(progress =>
        {
            if (!progress.IsPreparing && progress.CurrentFile == Path.GetFileName(fixture.JournalPath))
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], cancelDuringReplay, cts.Token)
        );

        ExplorationHistorySummary afterCancel = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(afterCancel.IsComplete);
        Assert.False(afterCancel.RecoveryConfirmationRequired);

        File.Move(sale, sale + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);

        File.Move(sale + ".saved", sale);
        await File.AppendAllTextAsync(sale, "{\"event\":\"Shutdown\"}\n");
        ExplorationHistorySummary resumed = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(resumed.IsComplete);
        Assert.False(resumed.RecoveryConfirmationRequired);
        Assert.Equal(0, resumed.UnsoldValue);
        Assert.Equal(2000000, resumed.SaleEarnings);
    }

    [Fact]
    public async Task ActiveJournalGrowingAcrossRepeatedMissingArchiveFailuresRecoversAutomatically()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMap);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE metadata SET value='6' WHERE key='valuation_version';";
            await command.ExecuteNonQueryAsync();
        }
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");

        await File.AppendAllTextAsync(active, ProofMusic + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));

        await File.AppendAllTextAsync(active, ProofMusic + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));

        await File.AppendAllTextAsync(active, ProofSale + "\n");
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);

        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.False(recovered.RecoveryConfirmationRequired);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task ActiveJournalGrowingAfterMissingArchiveFailureRecoversAutomaticallyOnceArchiveReturns()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMap);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE metadata SET value='6' WHERE key='valuation_version';";
            await command.ExecuteNonQueryAsync();
        }
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await File.AppendAllTextAsync(active, ProofMusic + "\n");

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));

        // Elite Dangerous appends a sale to the active journal before the missing archive returns.
        await File.AppendAllTextAsync(active, ProofSale + "\n");
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);

        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.False(recovered.RecoveryConfirmationRequired);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task CancelledSynchronizationWithTamperedUnverifiedSaleJournalRequiresConfirmation()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        await File.AppendAllTextAsync(fixture.JournalPath, ProofMusic + "\n");
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string originalSale = await File.ReadAllTextAsync(sale);
        using var cts = new CancellationTokenSource();
        var tamperAndCancel = new SynchronousProgress(progress =>
        {
            if (
                progress.IsPreparing
                && !progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(fixture.JournalPath)
            )
            {
                File.WriteAllText(sale, originalSale.Replace("2000000", "9000000", StringComparison.Ordinal));
                File.SetLastWriteTimeUtc(sale, File.GetLastWriteTimeUtc(sale).AddSeconds(5));
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], tamperAndCancel, cts.Token)
        );

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        ExplorationHistorySummary paused = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(paused.IsComplete);
        Assert.True(paused.RecoveryConfirmationRequired);
        Assert.Equal(0, paused.SaleEarnings);
    }

    [Fact]
    public async Task ExtendedDeferredSuffixAfterFailedRebuildRetainsCommittedCommanderProof()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string latest = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string original = await File.ReadAllTextAsync(latest);

        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await File.AppendAllTextAsync(latest, ProofMap + "\n");
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));

        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE metadata SET value='6' WHERE key='valuation_version';";
            await command.ExecuteNonQueryAsync();
        }
        await File.AppendAllTextAsync(latest, ProofMusic + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));

        await File.WriteAllTextAsync(
            latest,
            original.Replace("\"FID\":\"F100\"", "\"FID\":\"F200\"", StringComparison.Ordinal)
                + ProofMap
                + "\n"
                + ProofMusic
                + "\n"
        );
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        ExplorationHistorySummary paused = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(paused.IsComplete);
        Assert.Equal(449200, paused.UnsoldValue);
    }

    [Fact]
    public async Task CancellationDuringDiscoveryHashingRetainsSaleObligationIfJournalMovesAway()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        Assert.True((await fixture.Catalog.ReadSummaryAsync()).IsComplete);
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        using var cts = new CancellationTokenSource();
        var cancelDuringDiscovery = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(sale))
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], cancelDuringDiscovery, cts.Token)
        );
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);

        File.Move(sale, sale + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);

        File.Move(sale + ".saved", sale);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task PausedRecoverySkipsDiscoveryAndHashingUntilConfirmed()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await WriteProofJournalAsync(fixture, "140000", ProofMap, ProofSale);
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        JsonArray manifest = await ReadProofManifestAsync(fixture);
        JsonNode only = Assert.Single(manifest)!;
        only["PrefixHash"] = null;
        only["FormatVersion"] = 0;
        await WriteProofManifestAsync(fixture, manifest);
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);

        bool discoveredWhilePaused = false;
        var probe = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering)
            {
                discoveredWhilePaused = true;
            }
        });

        ExplorationHistorySummary paused = await fixture.Catalog.SynchronizeAsync([fixture.Journals], probe);
        Assert.True(paused.RecoveryConfirmationRequired);
        Assert.False(paused.IsComplete);
        Assert.False(discoveredWhilePaused);
    }

    [Fact]
    public async Task CancellingAppendOnlyRetryRetainsTrustedBaselineWithoutManualConfirmation()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE metadata SET value='6' WHERE key='valuation_version';";
            await command.ExecuteNonQueryAsync();
        }
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await File.AppendAllTextAsync(active, ProofMap + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));

        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);
        await File.AppendAllTextAsync(active, ProofMusic + "\n");
        using var cts = new CancellationTokenSource();
        var growAndCancel = new SynchronousProgress(progress =>
        {
            if (
                progress.IsPreparing
                && !progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(fixture.JournalPath)
            )
            {
                File.AppendAllText(active, ProofSale + "\n");
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], growAndCancel, cts.Token)
        );

        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.False(recovered.RecoveryConfirmationRequired);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task UnexpectedRebuildWithActiveJournalGrowingDuringArchiveDiscoveryRecoversAutomatically()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string archiveDir = Path.Combine(fixture.Journals, "archive-earlier");
        Directory.CreateDirectory(archiveDir);
        string restoredEarlier = Path.Combine(archiveDir, "Journal.2026-10-01T130000.01.log");
        await File.WriteAllTextAsync(
            restoredEarlier,
            string.Join(
                "\n",
                """{"timestamp":"2026-10-01T13:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"event":"Commander","FID":"F100"}""",
                ProofMap
            ) + "\n"
        );
        await File.AppendAllTextAsync(active, ProofMusic + "\n");

        bool appendedDuringArchiveDiscovery = false;
        var growOnArchive = new SynchronousProgress(progress =>
        {
            if (
                !appendedDuringArchiveDiscovery
                && progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(restoredEarlier)
            )
            {
                appendedDuringArchiveDiscovery = true;
                File.AppendAllText(active, ProofSale + "\n");
            }
        });

        ExplorationHistorySummary rebuilt = await fixture.Catalog.SynchronizeAsync(
            [fixture.Journals, archiveDir],
            growOnArchive
        );
        Assert.True(appendedDuringArchiveDiscovery);
        Assert.True(rebuilt.IsComplete);
        Assert.False(rebuilt.RecoveryConfirmationRequired);
        ExplorationHistorySummary settled = await fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir]);
        Assert.True(settled.IsComplete);
        Assert.Equal(0, settled.UnsoldValue);
        Assert.Equal(2700541, settled.SoldValue);
        Assert.Equal(2000000, settled.SaleEarnings);
    }

    [Fact]
    public async Task ShorterPhysicalCopyCancelledDuringDiscoveryDoesNotEraseLongerSaleObligation()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string saleName = Path.GetFileName(sale);
        string shorterDir = Path.Combine(fixture.Journals, "shorter-copy");
        Directory.CreateDirectory(shorterDir);
        string shorterCopy = Path.Combine(shorterDir, saleName);
        await File.WriteAllTextAsync(
            shorterCopy,
            string.Join(
                "\n",
                """{"timestamp":"2026-10-01T14:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"event":"Commander","FID":"F100"}"""
            ) + "\n"
        );

        int saleObservations = 0;
        using var cts = new CancellationTokenSource();
        var cancelOnShorterCopy = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == saleName && ++saleObservations == 2)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, shorterDir], cancelOnShorterCopy, cts.Token)
        );
        Assert.Equal(2, saleObservations);

        File.Move(sale, sale + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, shorterDir])
        );
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.Equal(449200, pending.UnsoldValue);

        File.Move(sale + ".saved", sale);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals, shorterDir]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task CancellationDuringDiscoveryRetainsIdentitySoRewrittenSaleCannotComplete()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string originalSale = await File.ReadAllTextAsync(sale);
        using var cts = new CancellationTokenSource();
        var cancelDuringDiscovery = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(sale))
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], cancelDuringDiscovery, cts.Token)
        );

        await File.WriteAllTextAsync(sale, originalSale.Replace("2000000", "9000000", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        ExplorationHistorySummary rejected = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(rejected.IsComplete);
        Assert.Equal(0, rejected.SaleEarnings);
        Assert.Equal(449200, rejected.UnsoldValue);

        await File.WriteAllTextAsync(sale, originalSale);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task CancellationDuringUnexpectedRebuildRefreshRetainsNewlyObservedSaleBoundary()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        string activeName = Path.GetFileName(active);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);

        string archiveDir = Path.Combine(fixture.Journals, "archive-earlier");
        Directory.CreateDirectory(archiveDir);
        string restoredEarlier = Path.Combine(archiveDir, "Journal.2026-10-01T130000.01.log");
        await File.WriteAllTextAsync(
            restoredEarlier,
            string.Join(
                "\n",
                """{"timestamp":"2026-10-01T13:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"event":"Commander","FID":"F100"}""",
                ProofMap
            ) + "\n"
        );
        await File.AppendAllTextAsync(active, ProofMusic + "\n");

        string staleArchiveDir = Path.Combine(fixture.Journals, "stale-active-copy");
        Directory.CreateDirectory(staleArchiveDir);
        File.Copy(active, Path.Combine(staleArchiveDir, activeName));

        int activeDiscoveries = 0;
        bool appendedSale = false;
        using var cts = new CancellationTokenSource();
        var growAndCancelOnRefresh = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(restoredEarlier) && !appendedSale)
            {
                appendedSale = true;
                File.AppendAllText(active, ProofSale + "\n");
            }
            else if (progress.IsDiscovering && progress.CurrentFile == activeName && ++activeDiscoveries == 2)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir], growAndCancelOnRefresh, cts.Token)
        );
        Assert.True(appendedSale);
        Assert.Equal(2, activeDiscoveries);

        File.Move(active, active + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir, staleArchiveDir])
        );
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.Equal(449200, pending.UnsoldValue);

        File.Move(active + ".saved", active);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([
            fixture.Journals,
            archiveDir,
            staleArchiveDir,
        ]);
        Assert.True(recovered.IsComplete);
        Assert.False(recovered.RecoveryConfirmationRequired);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task UnexpectedRebuildRefreshRejectsRewrittenCommittedLocationContext()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active1 = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        string active1Name = Path.GetFileName(active1);
        string active2 = await WriteProofJournalAsync(fixture, "150000", Location("System A", 200, 0), ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string committedActive2 = await File.ReadAllTextAsync(active2);

        const string ContextDependentScan =
            """{"timestamp":"2026-10-01T15:05:00Z","event":"Scan","BodyID":2,"BodyName":"Context Earthlike","PlanetClass":"Earthlike body","WasDiscovered":false,"WasMapped":false}""";
        await File.AppendAllTextAsync(active2, ContextDependentScan + "\n");
        using var deferCts = new CancellationTokenSource();
        var cancelBeforeActive2Replay = new SynchronousProgress(progress =>
        {
            if (!progress.IsPreparing && progress.CurrentFile == Path.GetFileName(fixture.JournalPath))
            {
                deferCts.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], cancelBeforeActive2Replay, deferCts.Token)
        );

        string archiveDir = Path.Combine(fixture.Journals, "archive-earlier");
        Directory.CreateDirectory(archiveDir);
        string restoredEarlier = Path.Combine(archiveDir, "Journal.2026-10-01T130000.01.log");
        await File.WriteAllTextAsync(
            restoredEarlier,
            string.Join(
                "\n",
                """{"timestamp":"2026-10-01T13:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"event":"Commander","FID":"F100"}""",
                ProofMap
            ) + "\n"
        );

        int active1Discoveries = 0;
        bool grewActive1 = false;
        bool rewroteActive2 = false;
        var tamperBeforeRefresh = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(restoredEarlier) && !grewActive1)
            {
                grewActive1 = true;
                File.AppendAllText(active1, ProofMusic + "\n");
            }
            else if (
                progress.IsDiscovering
                && progress.CurrentFile == active1Name
                && ++active1Discoveries == 2
                && !rewroteActive2
            )
            {
                rewroteActive2 = true;
                string rewritten =
                    committedActive2.Replace(
                        "\"StarSystem\":\"System A\"",
                        "\"StarSystem\":\"System B\"",
                        StringComparison.Ordinal
                    )
                    + ContextDependentScan
                    + "\n"
                    + ProofMusic
                    + "\n";
                File.WriteAllText(active2, rewritten);
            }
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir], tamperBeforeRefresh)
        );
        Assert.True(rewroteActive2);
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.Equal(449200, pending.UnsoldValue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationAfterConflictingPhysicalCopiesRemainsRecoverableWhenCorrectFolderIsSelected(
        bool keepFirstFolder
    )
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string firstSale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string saleName = Path.GetFileName(firstSale);
        string firstText = await File.ReadAllTextAsync(firstSale);
        string conflictDir = Path.Combine(fixture.Journals, "conflicting-copy");
        Directory.CreateDirectory(conflictDir);
        string secondSale = Path.Combine(conflictDir, saleName);
        await File.WriteAllTextAsync(secondSale, firstText.Replace("2000000", "9000000", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(secondSale, File.GetLastWriteTimeUtc(firstSale).AddSeconds(5));

        int saleDiscoveries = 0;
        using var cts = new CancellationTokenSource();
        var cancelOnSecondCopy = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == saleName && ++saleDiscoveries == 2)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, conflictDir], cancelOnSecondCopy, cts.Token)
        );
        Assert.Equal(2, saleDiscoveries);
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);

        File.Move(firstSale, firstSale + ".saved");
        File.Move(secondSale, secondSale + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, conflictDir])
        );
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);

        if (keepFirstFolder)
        {
            File.Move(firstSale + ".saved", firstSale);
            ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
            Assert.True(recovered.IsComplete);
            Assert.Equal(0, recovered.UnsoldValue);
            Assert.Equal(2000000, recovered.SaleEarnings);
        }
        else
        {
            File.Move(secondSale + ".saved", secondSale);
            ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([
                fixture.Journals,
                conflictDir,
            ]);
            Assert.True(recovered.IsComplete);
            Assert.Equal(0, recovered.UnsoldValue);
            Assert.Equal(9000000, recovered.SaleEarnings);
        }
    }

    [Fact]
    public async Task FailedUnexpectedRebuildRefreshStillRetainsEarlierValidatedRefreshSaleBoundary()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active1 = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        string active1Name = Path.GetFileName(active1);
        string active2 = await WriteProofJournalAsync(fixture, "150000", Location("System A", 200, 0), ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string committedActive2 = await File.ReadAllTextAsync(active2);

        string staleActive1Dir = Path.Combine(fixture.Journals, "stale-active1-copy");
        Directory.CreateDirectory(staleActive1Dir);
        File.Copy(active1, Path.Combine(staleActive1Dir, active1Name));

        string archiveDir = Path.Combine(fixture.Journals, "archive-earlier");
        Directory.CreateDirectory(archiveDir);
        string restoredEarlier = Path.Combine(archiveDir, "Journal.2026-10-01T130000.01.log");
        await File.WriteAllTextAsync(
            restoredEarlier,
            string.Join(
                "\n",
                """{"timestamp":"2026-10-01T13:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"event":"Commander","FID":"F100"}""",
                ProofMap
            ) + "\n"
        );

        bool mutatedDuringArchiveDiscovery = false;
        var mutateOnArchiveDiscovery = new SynchronousProgress(progress =>
        {
            if (
                progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(restoredEarlier)
                && !mutatedDuringArchiveDiscovery
            )
            {
                mutatedDuringArchiveDiscovery = true;
                File.AppendAllText(active1, ProofSale + "\n");
                File.WriteAllText(
                    active2,
                    committedActive2.Replace(
                        "\"StarSystem\":\"System A\"",
                        "\"StarSystem\":\"System B\"",
                        StringComparison.Ordinal
                    )
                        + ProofMusic
                        + "\n"
                );
            }
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir], mutateOnArchiveDiscovery)
        );
        Assert.True(mutatedDuringArchiveDiscovery);

        await File.WriteAllTextAsync(active2, committedActive2);
        File.Move(active1, active1 + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir, staleActive1Dir])
        );
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.Equal(449200, pending.UnsoldValue);

        File.Move(active1 + ".saved", active1);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([
            fixture.Journals,
            archiveDir,
            staleActive1Dir,
        ]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task LongerCompatibleDuplicateCopyRetainsBoundaryOnDiscoveryCancellation()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string shortCopy = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        string journalName = Path.GetFileName(shortCopy);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string shortText = await File.ReadAllTextAsync(shortCopy);

        string longerDir = Path.Combine(fixture.Journals, "longer-copy");
        Directory.CreateDirectory(longerDir);
        string longerCopy = Path.Combine(longerDir, journalName);
        await File.WriteAllTextAsync(longerCopy, shortText + ProofSale + "\n");

        int discoveries = 0;
        using var cts = new CancellationTokenSource();
        var cancelOnLongerCopy = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == journalName && ++discoveries == 2)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, longerDir], cancelOnLongerCopy, cts.Token)
        );
        Assert.Equal(2, discoveries);
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);

        File.Move(longerCopy, longerCopy + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, longerDir])
        );
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);

        File.Move(longerCopy + ".saved", longerCopy);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals, longerDir]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task ShorterDuplicateCopyCancellationDoesNotMarkAlreadyCompleteCatalogIncomplete()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string fullCopy = await WriteProofJournalAsync(fixture, "140000", ProofMusic, ProofSale);
        string journalName = Path.GetFileName(fullCopy);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);

        string shorterDir = Path.Combine(fixture.Journals, "already-indexed-shorter-copy");
        Directory.CreateDirectory(shorterDir);
        string shorterCopy = Path.Combine(shorterDir, journalName);
        await File.WriteAllTextAsync(
            shorterCopy,
            string.Join(
                "\n",
                """{"timestamp":"2026-10-01T14:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"event":"Commander","FID":"F100"}""",
                ProofMusic
            ) + "\n"
        );

        int discoveries = 0;
        using var cts = new CancellationTokenSource();
        var cancelOnShorterCopy = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == journalName && ++discoveries == 2)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, shorterDir], cancelOnShorterCopy, cts.Token)
        );
        Assert.Equal(2, discoveries);
        ExplorationHistorySummary summary = await fixture.Catalog.ReadSummaryAsync();
        Assert.True(summary.IsComplete);
        Assert.Equal(0, summary.UnsoldValue);
        Assert.Equal(2000000, summary.SaleEarnings);
    }

    [Fact]
    public async Task TruncatedConflictingCopyRetryDoesNotShrinkRetainedConflictBoundary()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string firstSale = await WriteProofJournalAsync(fixture, "140000", ProofMusic, ProofSale);
        string saleName = Path.GetFileName(firstSale);
        string firstText = await File.ReadAllTextAsync(firstSale);
        string conflictDir = Path.Combine(fixture.Journals, "conflicting-retry");
        Directory.CreateDirectory(conflictDir);
        string secondSale = Path.Combine(conflictDir, saleName);
        string conflictingText = firstText.Replace(
            "\"MusicTrack\":\"MainMenu\"",
            "\"MusicTrack\":\"Starport\"",
            StringComparison.Ordinal
        );
        string truncatedConflict = conflictingText.Replace(ProofSale + "\n", string.Empty, StringComparison.Ordinal);
        await File.WriteAllTextAsync(secondSale, conflictingText);
        File.SetLastWriteTimeUtc(secondSale, File.GetLastWriteTimeUtc(firstSale).AddSeconds(5));

        int saleDiscoveries = 0;
        using var cts = new CancellationTokenSource();
        var truncateThenCancel = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == saleName)
            {
                saleDiscoveries++;
                if (saleDiscoveries == 2)
                {
                    File.WriteAllText(secondSale, truncatedConflict);
                }
                else if (saleDiscoveries == 3)
                {
                    cts.Cancel();
                }
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, conflictDir], truncateThenCancel, cts.Token)
        );
        Assert.Equal(3, saleDiscoveries);

        File.Move(firstSale, firstSale + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, conflictDir])
        );
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.Equal(449200, pending.UnsoldValue);

        await File.WriteAllTextAsync(secondSale, conflictingText);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals, conflictDir]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task UnrelatedShorterCopyCannotLowerEstablishedConflictBoundary()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string firstSale = await WriteProofJournalAsync(fixture, "140000", ProofMusic, ProofSale);
        string saleName = Path.GetFileName(firstSale);
        string firstText = await File.ReadAllTextAsync(firstSale);

        string secondDir = Path.Combine(fixture.Journals, "conflict-b");
        Directory.CreateDirectory(secondDir);
        string secondSale = Path.Combine(secondDir, saleName);
        string conflictingText = firstText.Replace(
            "\"MusicTrack\":\"MainMenu\"",
            "\"MusicTrack\":\"Starport\"",
            StringComparison.Ordinal
        );
        await File.WriteAllTextAsync(secondSale, conflictingText);
        File.SetLastWriteTimeUtc(secondSale, File.GetLastWriteTimeUtc(firstSale).AddSeconds(5));

        string thirdDir = Path.Combine(fixture.Journals, "shorter-c");
        Directory.CreateDirectory(thirdDir);
        string thirdSale = Path.Combine(thirdDir, saleName);
        await File.WriteAllTextAsync(
            thirdSale,
            firstText.Replace(ProofSale + "\n", string.Empty, StringComparison.Ordinal)
        );

        int saleDiscoveries = 0;
        using var cts = new CancellationTokenSource();
        var resolveBThenCancelOnC = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == saleName)
            {
                saleDiscoveries++;
                if (saleDiscoveries == 2)
                {
                    File.WriteAllText(secondSale, firstText);
                    File.SetLastWriteTimeUtc(secondSale, File.GetLastWriteTimeUtc(secondSale).AddSeconds(10));
                }
                else if (saleDiscoveries == 4)
                {
                    cts.Cancel();
                }
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, secondDir, thirdDir], resolveBThenCancelOnC, cts.Token)
        );
        Assert.Equal(4, saleDiscoveries);

        File.Move(firstSale, firstSale + ".saved");
        File.Move(secondSale, secondSale + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, secondDir, thirdDir])
        );
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.Equal(449200, pending.UnsoldValue);

        File.Move(firstSale + ".saved", firstSale);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals, thirdDir]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task FailedRetryAfterVerifyingRefreshedSaleDoesNotRequireManualConfirmation()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string active0 = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);

        await File.AppendAllTextAsync(active0, ProofMusic + "\n");
        string activeA = await WriteProofJournalAsync(fixture, "150000", ProofMusic);
        string activeAName = Path.GetFileName(activeA);
        string activeB = await WriteProofJournalAsync(fixture, "160000", ProofMusic);
        bool movedA = false;
        var moveABeforePrepare = new SynchronousProgress(progress =>
        {
            if (
                !movedA
                && progress.IsPreparing
                && !progress.IsDiscovering
                && progress.CurrentFile == Path.GetFileName(active0)
            )
            {
                movedA = true;
                File.Move(activeA, activeA + ".saved");
            }
        });
        await Assert.ThrowsAnyAsync<IOException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals], moveABeforePrepare)
        );
        Assert.True(movedA);
        File.Move(activeA + ".saved", activeA);

        string archiveDir = Path.Combine(fixture.Journals, "archive-earlier");
        Directory.CreateDirectory(archiveDir);
        string restoredEarlier = Path.Combine(archiveDir, "Journal.2026-10-01T130000.01.log");
        await File.WriteAllTextAsync(
            restoredEarlier,
            string.Join(
                "\n",
                """{"timestamp":"2026-10-01T13:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"event":"Commander","FID":"F100"}""",
                ProofMap
            ) + "\n"
        );

        int activeADiscoveries = 0;
        bool appendedSale = false;
        bool movedB = false;
        var growAThenMoveB = new SynchronousProgress(progress =>
        {
            if (progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(restoredEarlier) && !appendedSale)
            {
                appendedSale = true;
                File.AppendAllText(activeA, ProofSale + "\n");
            }
            else if (
                progress.IsDiscovering
                && progress.CurrentFile == activeAName
                && ++activeADiscoveries == 2
                && !movedB
            )
            {
                movedB = true;
                File.Move(activeB, activeB + ".saved");
            }
        });

        await Assert.ThrowsAnyAsync<IOException>(() =>
            fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir], growAThenMoveB)
        );
        Assert.True(appendedSale);
        Assert.True(movedB);
        ExplorationHistorySummary pending = await fixture.Catalog.ReadSummaryAsync();
        Assert.False(pending.IsComplete);
        Assert.False(pending.RecoveryConfirmationRequired);

        File.Move(activeB + ".saved", activeB);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals, archiveDir]);
        Assert.True(recovered.IsComplete);
        Assert.False(recovered.RecoveryConfirmationRequired);
        Assert.Equal(0, recovered.UnsoldValue);
        Assert.Equal(2700541, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    private static async Task SeedProofScanAsync(HistoryFixture fixture)
    {
        fixture.Write([Location("Proof system", 100, 0), ProofScan]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
    }

    private static async Task<string> WriteProofJournalAsync(
        HistoryFixture fixture,
        string time,
        params string[] events
    )
    {
        string path = Path.Combine(fixture.Journals, "Journal.2026-10-01T" + time + ".01.log");
        string header =
            "{\"timestamp\":\"2026-10-01T" + time[..2] + ":00:00Z\",\"event\":\"Fileheader\",\"Odyssey\":true}";
        await File.WriteAllTextAsync(
            path,
            string.Join("\n", new[] { header, "{\"event\":\"Commander\",\"FID\":\"F100\"}" }.Concat(events)) + "\n"
        );
        return path;
    }

    private static async Task<JsonArray> ReadProofManifestAsync(HistoryFixture fixture)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
        );
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM metadata WHERE key='reconciliation_pending';";
        return JsonNode.Parse((string)(await command.ExecuteScalarAsync())!)!.AsArray();
    }

    private static async Task WriteProofManifestAsync(HistoryFixture fixture, JsonArray manifest)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
        );
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE metadata SET value=@value WHERE key='reconciliation_pending';";
        command.Parameters.AddWithValue("@value", manifest.ToJsonString());
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task InterruptedLegacyContextUpgradeCanLearnCommanderProofAfterRestoration()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string latest = await WriteProofJournalAsync(fixture, "140000", ProofMusic);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string legacyContext;
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT context FROM sources WHERE name=@name;";
            command.Parameters.AddWithValue("@name", Path.GetFileName(latest));
            JsonObject legacy = JsonNode.Parse((string)(await command.ExecuteScalarAsync())!)!.AsObject();
            legacy.Remove("CommanderRecord");
            legacyContext = legacy.ToJsonString();
            command.CommandText =
                "UPDATE sources SET context=@context WHERE name=@name; UPDATE metadata SET value='5' WHERE key='valuation_version';";
            command.Parameters.AddWithValue("@context", legacyContext);
            await command.ExecuteNonQueryAsync();
        }
        File.Move(fixture.JournalPath, fixture.JournalPath + ".saved");
        await File.AppendAllTextAsync(latest, ProofMap + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        JsonArray manifest = await ReadProofManifestAsync(fixture);
        foreach (JsonNode? item in manifest)
        {
            item!["CheckpointContext"] = legacyContext;
        }
        await WriteProofManifestAsync(fixture, manifest);
        File.Move(fixture.JournalPath + ".saved", fixture.JournalPath);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(2700541, recovered.UnsoldValue);
        using var verified = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
        );
        await verified.OpenAsync();
        using SqliteCommand read = verified.CreateCommand();
        read.CommandText = "SELECT context FROM sources WHERE name=@name;";
        read.Parameters.AddWithValue("@name", Path.GetFileName(latest));
        JsonNode context = JsonNode.Parse((string)(await read.ExecuteScalarAsync())!)!;
        Assert.Equal(Path.GetFileName(latest), context["CommanderRecord"]!["Name"]!.GetValue<string>());
    }

    [Fact]
    public async Task AHashLearnedBeforeALaterInputFailsRemainsMandatory()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string first = await WriteProofJournalAsync(fixture, "130000", ProofMusic);
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string later = await WriteProofJournalAsync(fixture, "160000", ProofMusic);
        string originalSale = await File.ReadAllTextAsync(sale);
        var disappear = new SynchronousProgress(progress =>
        {
            if (progress.IsPreparing && !progress.IsDiscovering && progress.CurrentFile == Path.GetFileName(first))
            {
                File.Move(sale, sale + ".saved");
                File.Move(later, later + ".saved");
            }
        });
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals], disappear));
        File.Move(sale + ".saved", sale);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        JsonArray manifest = await ReadProofManifestAsync(fixture);
        JsonNode learned = Assert.Single(
            manifest,
            item => item!["Name"]!.GetValue<string>() == Path.GetFileName(sale)
        )!;
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(originalSale))),
            learned["PrefixHash"]?.GetValue<string>()
        );
        await File.WriteAllTextAsync(sale, originalSale.Replace("2000000", "9000000", StringComparison.Ordinal));
        File.Move(later + ".saved", later);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]));
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);
        await File.WriteAllTextAsync(sale, originalSale);
        ExplorationHistorySummary recovered = await fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(2000000, recovered.SaleEarnings);
        Assert.Equal(449200, recovered.SoldValue);
    }

    [Fact]
    public async Task ModernCompleteSaleBoundsCannotBeNormalizedAsLegacyRawTails()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string sale = await WriteProofJournalAsync(fixture, "140000", ProofSale);
        string complete = await File.ReadAllTextAsync(sale);
        string incomplete = complete[..(complete.IndexOf(ProofSale, StringComparison.Ordinal) + 30)];
        await File.WriteAllTextAsync(sale, incomplete);
        string missing = await WriteProofJournalAsync(fixture, "160000", ProofMusic);
        string missingText = await File.ReadAllTextAsync(missing);
        string header = complete[..complete.IndexOf('\n')];
        string otherHeader = missingText[..missingText.IndexOf('\n')];
        var manifest = new JsonArray
        {
            new JsonObject
            {
                ["Name"] = Path.GetFileName(missing),
                ["Length"] = Encoding.UTF8.GetByteCount(missingText),
                ["HeaderHash"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(otherHeader))),
                ["PrefixHash"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(missingText))),
            },
            new JsonObject
            {
                ["Name"] = Path.GetFileName(sale),
                ["Length"] = Encoding.UTF8.GetByteCount(incomplete),
                ["HeaderHash"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(header))),
                ["PrefixHash"] = null,
            },
        };
        // This is a persisted format-0 retry from before complete boundaries were stored separately.
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO metadata(key,value) VALUES('reconciliation_pending',@value);";
            command.Parameters.AddWithValue("@value", manifest.ToJsonString());
            await command.ExecuteNonQueryAsync();
        }
        await File.WriteAllTextAsync(sale, complete);
        File.Move(missing, missing + ".saved");
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]));
        await File.WriteAllTextAsync(sale, incomplete);
        File.Move(missing + ".saved", missing);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]));
        Assert.False((await fixture.Catalog.ReadSummaryAsync()).IsComplete);
        await File.WriteAllTextAsync(sale, complete);
        ExplorationHistorySummary recovered = await fixture.Catalog.ConfirmRecoveryAsync([fixture.Journals]);
        Assert.True(recovered.IsComplete);
        Assert.Equal(449200, recovered.SoldValue);
        Assert.Equal(2000000, recovered.SaleEarnings);
    }

    [Fact]
    public async Task ATransactionalChangedSourceRebuildDiscardsOnlyTheCheckpointItReplaces()
    {
        using var fixture = new HistoryFixture();
        await SeedProofScanAsync(fixture);
        string original = await File.ReadAllTextAsync(fixture.JournalPath);
        string changed = original
            .Replace("\"FID\":\"F100\"", "\"FID\":\"F100\",\"Name\":\"Renamed commander\"", StringComparison.Ordinal)
            .Replace("\"event\":\"Scan\"", "\"event\":\"Scan\",\"ScanType\":\"Detailed\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.JournalPath, changed + ProofMusic + "\n");
        ExplorationHistorySummary rebuilt = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(rebuilt.IsComplete);
        Assert.False(rebuilt.RecoveryConfirmationRequired);
        Assert.Equal(449200, rebuilt.UnsoldValue);
        Assert.Equal(0, rebuilt.SaleEarnings);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public async Task ANewJournalInTheResetSecondCountsAfterTheSavedSourceFrontierAndReplay(int resetMilliseconds)
    {
        using var fixture = new HistoryFixture(
            new FrozenLedgerTime(
                new DateTimeOffset(2026, 10, 1, 14, 0, 0, TimeSpan.Zero).AddMilliseconds(resetMilliseconds)
            )
        );
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        await WriteResetSecondSourceAsync(fixture, "14:00:00", "140000");
        ExplorationHistorySummary result = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(result.IsSurveyValueAvailable);
        Assert.Equal(23106, result.TrackedUnsoldValue);
        Assert.Equal(46212, result.UnsoldValue);
        string changed = (await File.ReadAllTextAsync(fixture.JournalPath)).Replace(
            "\"StarSystem\":",
            "\"StarSystem\":      ",
            StringComparison.Ordinal
        );
        await File.WriteAllTextAsync(fixture.JournalPath, changed);
        var reopened = new ExplorationHistoryCatalog(fixture.Data, "F100", true);
        ExplorationHistorySummary replayed = await reopened.SynchronizeAsync([fixture.Journals]);
        Assert.True(replayed.IsSurveyValueAvailable);
        Assert.Equal(23106, replayed.TrackedUnsoldValue);
        Assert.Equal(46212, replayed.UnsoldValue);
    }

    [Fact]
    public async Task AnOlderUnseenSourceInTheResetSecondRemainsUnavailableUntilANewExplicitPeriod()
    {
        using var fixture = new HistoryFixture(
            new FrozenLedgerTime(new DateTimeOffset(2026, 10, 1, 14, 0, 0, TimeSpan.Zero).AddMilliseconds(500))
        );
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        await WriteResetSecondSourceAsync(fixture, "13:00:00", "130000");
        ExplorationHistorySummary ambiguous = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.False(ambiguous.IsSurveyValueAvailable);
        Assert.Null(ambiguous.TrackedUnsoldValue);
        Assert.Equal(46212, ambiguous.UnsoldValue);
        ExplorationHistorySummary fresh = await fixture.Catalog.ResetSurveyValueAsync();
        Assert.True(fresh.IsSurveyValueAvailable);
        Assert.Equal(0, fresh.TrackedUnsoldValue);
        Assert.Equal(46212, fresh.UnsoldValue);
    }

    [Fact]
    public async Task UnconsumedSourcesDoNotAdvanceTheResetSecondsConsumedFrontier()
    {
        using var fixture = new HistoryFixture(
            new FrozenLedgerTime(new DateTimeOffset(2026, 10, 1, 14, 0, 0, TimeSpan.Zero).AddMilliseconds(500))
        );
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await WriteResetSecondSourceAsync(fixture, "14:00:00", "140001");
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync(consumed.Sources);
        await fixture.Catalog.ApplySurveyResetPointAsync(point);
        await WriteResetSecondSourceAsync(fixture, "14:00:00", "140000");
        ExplorationHistorySummary result = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(result.IsSurveyValueAvailable);
        Assert.Equal(23106, result.TrackedUnsoldValue);
        Assert.Equal(46212, result.UnsoldValue);
    }

    private static Task WriteResetSecondSourceAsync(HistoryFixture fixture, string started, string name) =>
        File.WriteAllLinesAsync(
            Path.Combine(fixture.Journals, $"Journal.2026-10-01T{name}.01.log"),
            [
                $$"""{"timestamp":"2026-10-01T{{started}}Z","event":"Fileheader","Odyssey":true}""",
                $$"""{"timestamp":"2026-10-01T{{started}}Z","event":"Commander","FID":"F100"}""",
                """{"timestamp":"2026-10-01T14:00:00Z","event":"Location","StarSystem":"Beta","SystemAddress":200}""",
                """{"timestamp":"2026-10-01T14:00:00Z","event":"Scan","SystemAddress":200,"BodyID":0,"BodyName":"Beta A","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            ]
        );
}
