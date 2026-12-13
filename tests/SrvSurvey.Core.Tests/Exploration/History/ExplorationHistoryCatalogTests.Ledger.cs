using Microsoft.Data.Sqlite;
using SrvSurvey.Core.Exploration.History;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Tests.Exploration.History;

public sealed partial class ExplorationHistoryCatalogTests
{
    [Fact]
    public async Task AWhollyUnreadNewSourceRemainsAfterTheConsumedResetFrontier()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Beta", 200, richPlanet: true);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync(consumed.Sources);
        ExplorationHistorySummary reset = await fixture.Catalog.ApplySurveyResetPointAsync(point);
        Assert.Equal(449200, reset.TrackedUnsoldValue);
        Assert.Equal(472306, reset.UnsoldValue);
    }

    [Fact]
    public async Task AConsumedJournalMissingFromTheIndexBlocksResetEvenWhenAnotherIsIndexed()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint indexed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Beta", 200);
        string newJournal = Path.Combine(fixture.Journals, "Journal.2026-10-01T150000.01.log");
        JournalEventEnvelope entry = Assert.Single(
            fixture.Append(["""{"event":"StartJump","JumpType":"Hyperspace"}"""], newJournal)
        );
        File.Delete(newJournal);
        await fixture.Catalog.ObserveAsync([entry], [fixture.Journals]);

        ExplorationSurveySourceCheckpoint consumed = ExplorationSurveySourceCheckpoint.FromEntry(entry)!;
        ExplorationSurveyResetRecoveryException error =
            await Assert.ThrowsAsync<ExplorationSurveyResetRecoveryException>(() =>
                fixture.Catalog.CaptureSurveyResetPointAsync(
                    [.. indexed.Sources, consumed],
                    includeEarlierSources: true
                )
            );
        Assert.Equal(Path.GetFileName(newJournal), error.JournalName);
    }

    [Fact]
    public async Task AReplacedIndexedRecordCannotAnchorTheResetEvenWhenItMatchesTheCachedTip()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        JournalEventEnvelope entry = Assert.Single(
            fixture.Append(["""{"event":"StartJump","JumpType":"Hyperspace","StarSystem":"Alpha"}"""])
        );
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string contents = await File.ReadAllTextAsync(fixture.JournalPath);
        string replacement = entry.RawJson.Replace("Alpha", "Delta", StringComparison.Ordinal);
        await File.WriteAllTextAsync(
            fixture.JournalPath,
            contents.Replace(entry.RawJson, replacement, StringComparison.Ordinal)
        );

        ExplorationSurveySourceCheckpoint cursor = ExplorationSurveySourceCheckpoint.FromEntry(entry)!;
        ExplorationSurveyResetRecoveryException error =
            await Assert.ThrowsAsync<ExplorationSurveyResetRecoveryException>(() =>
                fixture.Catalog.CaptureSurveyResetPointAsync([cursor], includeEarlierSources: true)
            );
        Assert.Equal(Path.GetFileName(fixture.JournalPath), error.JournalName);
    }

    [Fact]
    public async Task AnUnobservedOlderJournalDoesNotBlockSavingTheActiveJournalReset()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Beta", 200);
        string activeJournal = Path.Combine(fixture.Journals, "Journal.2026-10-01T150000.01.log");
        JournalEventEnvelope entry = Assert.Single(
            fixture.Append(["""{"event":"StartJump","JumpType":"Hyperspace"}"""], activeJournal)
        );
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        string header = (await File.ReadAllLinesAsync(fixture.JournalPath))[0];
        await File.WriteAllLinesAsync(fixture.JournalPath, [header]);

        ExplorationSurveySourceCheckpoint cursor = ExplorationSurveySourceCheckpoint.FromEntry(entry)!;
        ExplorationSurveyResetPoint reset = await fixture.Catalog.CaptureSurveyResetPointAsync(
            [cursor],
            includeEarlierSources: true
        );
        ExplorationHistorySummary summary = await fixture.Catalog.ApplySurveyResetPointAsync(reset);
        Assert.Equal(46212, summary.UnsoldValue);
        Assert.False(summary.IsSurveyValueAvailable);
    }

    [Fact]
    public async Task AFreshPeriodUsesCoherentCachedHistoryWhenItsOriginalWasArchived()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        File.Delete(fixture.JournalPath);
        ExplorationHistorySummary reset = await fixture.Catalog.ResetSurveyValueAsync();
        Assert.True(reset.IsSurveyValueAvailable);
        Assert.Equal(0, reset.TrackedUnsoldValue);
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Beta", 200);
        ExplorationHistorySummary later = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(later.IsSurveyValueAvailable);
        Assert.Equal(23106, later.TrackedUnsoldValue);
        Assert.Equal(46212, later.UnsoldValue);
    }

    [Theory]
    [InlineData(false, 472306)]
    [InlineData(true, 449200)]
    public async Task AConsumerExplicitlyAcknowledgesOlderClosedSourcesWithoutConsumingNewerOnes(
        bool includeEarlier,
        int expectedValue
    )
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await WriteLedgerSourceAsync(fixture, "130000", "13", "Beta", 200);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint known = await fixture.Catalog.CaptureSurveyResetPointAsync();
        ExplorationSurveySourceCheckpoint consumed = Assert.Single(
            known.Sources,
            source => source.SourceName.Contains("T130000", StringComparison.Ordinal)
        );
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Gamma", 300, richPlanet: true);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync(
            [consumed],
            includeEarlierSources: includeEarlier
        );
        ExplorationHistorySummary result = await fixture.Catalog.ApplySurveyResetPointAsync(point);
        Assert.Equal(expectedValue, result.TrackedUnsoldValue);
        Assert.Equal(495412, result.UnsoldValue);
    }

    [Fact]
    public async Task ACachedCatalogCannotTrustAnOlderCoordinatePointAfterReplayWithoutItsOriginal()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint original = await fixture.Catalog.CaptureSurveyResetPointAsync();
        string changed = (await File.ReadAllTextAsync(fixture.JournalPath)).Replace(
            "\"StarSystem\":",
            "\"StarSystem\":      ",
            StringComparison.Ordinal
        );
        await File.WriteAllTextAsync(fixture.JournalPath, changed);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        File.Delete(fixture.JournalPath);
        ExplorationHistorySummary unavailable = await fixture.Catalog.ApplySurveyResetPointAsync(original);
        Assert.False(unavailable.IsSurveyValueAvailable);
        Assert.Null(unavailable.TrackedUnsoldValue);
        Assert.Equal(23106, unavailable.UnsoldValue);
        ExplorationHistorySummary fresh = await fixture.Catalog.ResetSurveyValueAsync();
        Assert.True(fresh.IsSurveyValueAvailable);
        Assert.Equal(0, fresh.TrackedUnsoldValue);
    }

    [Fact]
    public async Task ExplicitConsumerCursorsRemainAuthoritativeForOlderSources()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await WriteLedgerSourceAsync(fixture, "130000", "13", "Beta", 200);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await fixture.Catalog.ObserveAsync(
            fixture.Append([
                """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Alpha 1","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
            ]),
            [fixture.Journals]
        );
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync(
            consumed.Sources,
            includeEarlierSources: true
        );
        ExplorationHistorySummary result = await fixture.Catalog.ApplySurveyResetPointAsync(point);
        Assert.Equal(449200, result.TrackedUnsoldValue);
        Assert.Equal(495412, result.UnsoldValue);
    }

    [Fact]
    public async Task AnExplicitlyUnreadCursorCannotAcknowledgeOtherUnconsumedJournals()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Gamma", 300, richPlanet: true);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint withUnread = await fixture.Catalog.CaptureSurveyResetPointAsync(consumed.Sources);
        await WriteLedgerSourceAsync(fixture, "130000", "13", "Beta", 200);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint recaptured = await fixture.Catalog.CaptureSurveyResetPointAsync(
            withUnread.Sources,
            includeEarlierSources: true
        );
        ExplorationHistorySummary result = await fixture.Catalog.ApplySurveyResetPointAsync(recaptured);
        Assert.True(result.IsSurveyValueAvailable);
        Assert.Equal(472306, result.TrackedUnsoldValue);
        Assert.Equal(495412, result.UnsoldValue);
    }

    [Fact]
    public async Task RecapturingAStaleConsumerDoesNotTrustItsOffsetsAfterReplayAndArchive()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        string changed = (await File.ReadAllTextAsync(fixture.JournalPath)).Replace(
            "\"StarSystem\":",
            "\"StarSystem\":      ",
            StringComparison.Ordinal
        );
        await File.WriteAllTextAsync(fixture.JournalPath, changed);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        File.Delete(fixture.JournalPath);
        ExplorationSurveyResetPoint recaptured = await fixture.Catalog.CaptureSurveyResetPointAsync(consumed.Sources);
        ExplorationHistorySummary result = await fixture.Catalog.ApplySurveyResetPointAsync(recaptured);
        Assert.False(result.IsSurveyValueAvailable);
        Assert.Null(result.TrackedUnsoldValue);
        Assert.Equal(23106, result.UnsoldValue);
        ExplorationHistorySummary fresh = await fixture.Catalog.ResetSurveyValueAsync();
        Assert.True(fresh.IsSurveyValueAvailable);
        Assert.Equal(0, fresh.TrackedUnsoldValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task AmbiguousLandingNamesCannotBeAssignedByTheNextSignalsBody(int signalsBody)
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            Star(100),
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":0,"OnPlanet":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyName":"Test star","OnPlanet":true}""",
            $$"""{"event":"FSSBodySignals","SystemAddress":100,"BodyID":{{signalsBody}},"BodyName":"Test star","Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}""",
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":46212}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(2, paid.ScannedBodies);
        Assert.Equal(1, paid.Payment!.LandedBodies);
    }

    [Fact]
    public async Task APromotedNameKeyCannotReceiveAnAmbiguousLanding()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            """{"event":"Scan","SystemAddress":100,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            Star(100),
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":1,"OnPlanet":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyName":"Test star","OnPlanet":true}""",
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":46212}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(2, paid.ScannedBodies);
        Assert.Equal(1, paid.Payment!.LandedBodies);
    }

    [Fact]
    public async Task ANewBodyIdCannotClaimAnAmbiguousNameOnlyLanding()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            Star(100),
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":0,"OnPlanet":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyName":"Test star","OnPlanet":true}""",
            """{"event":"Scan","SystemAddress":100,"BodyID":2,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":69318}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(3, paid.ScannedBodies);
        Assert.Equal(1, paid.Payment!.LandedBodies);
    }

    [Fact]
    public async Task VerifiedArchivedSourcesRemainAvailableWhenAnotherConsumerMarkerIsRecovered()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await WriteLedgerSourceAsync(fixture, "130000", "13", "Beta", 200);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        string changed = (await File.ReadAllTextAsync(fixture.JournalPath)).Replace(
            "\"StarSystem\":",
            "\"StarSystem\":      ",
            StringComparison.Ordinal
        );
        await File.WriteAllTextAsync(fixture.JournalPath, changed);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        DateTime modified = File.GetLastWriteTimeUtc(fixture.JournalPath);
        File.Delete(fixture.JournalPath);
        File.Delete(Path.Combine(fixture.Journals, "Journal.2026-10-01T130000.01.log"));
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync(
            consumed.Sources,
            includeEarlierSources: true
        );
        ExplorationHistorySummary missing = await fixture.Catalog.ApplySurveyResetPointAsync(point);
        Assert.False(missing.IsSurveyValueAvailable);
        await File.WriteAllTextAsync(fixture.JournalPath, changed);
        File.SetLastWriteTimeUtc(fixture.JournalPath, modified);
        ExplorationHistorySummary recovered = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(recovered.IsSurveyValueAvailable);
        Assert.Equal(0, recovered.TrackedUnsoldValue);
        Assert.Equal(46212, recovered.UnsoldValue);
    }

    [Fact]
    public async Task ALandingNameAliasCannotMakeAnAlreadySoldIdBodyEarnAgain()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            """{"event":"Touchdown","SystemAddress":100,"BodyName":"Test star","OnPlanet":true}""",
            """{"event":"Scan","SystemAddress":100,"BodyID":0,"StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            Star(100),
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":23106}""",
            """{"event":"Scan","SystemAddress":100,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
        ]);
        ExplorationHistorySummary summary = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.Equal(0, summary.UnsoldValue);
        Assert.Equal(23106, summary.SoldValue);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(1, paid.Payment!.LandedBodies);
        Assert.Equal(1, paid.ScannedBodies);
    }

    [Fact]
    public async Task ASignalsEventAttachesTheLandingAliasToItsAlreadyScannedBody()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            """{"event":"Scan","SystemAddress":100,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":0,"OnPlanet":true}""",
            """{"event":"FSSBodySignals","SystemAddress":100,"BodyID":0,"BodyName":"Test star","Signals":[{"Type":"$SAA_SignalType_Biological;","Count":1}]}""",
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":23106}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(1, paid.Payment!.LandedBodies);
        Assert.Equal(1, paid.ScannedBodies);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAmbiguousMappingRemainsIncompleteUntilItsSystemIsSettled(bool promotedNameKey)
    {
        using var fixture = new HistoryFixture();
        var entries = new List<string> { Location("Alpha", 100, 0) };
        if (promotedNameKey)
        {
            entries.Add(
                """{"event":"Scan","SystemAddress":100,"BodyName":"Shared planet","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}"""
            );
        }
        entries.AddRange([
            """{"event":"Scan","SystemAddress":100,"BodyID":0,"BodyName":"Shared planet","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Shared planet","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
            """{"event":"SAAScanComplete","SystemAddress":100,"BodyName":"Shared planet","ProbesUsed":5,"EfficiencyTarget":6}""",
        ]);
        fixture.Write(entries);
        ExplorationHistorySummary unresolved = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.False(unresolved.IsComplete);
        Assert.Equal(898400, unresolved.UnsoldValue);
        ExplorationHistoryRow row = Assert.Single((await fixture.Catalog.QueryAsync(new())).Rows);
        Assert.Equal(2, row.ScannedBodies);
        Assert.Equal(0, row.MappedBodies);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Catalog.ResetSurveyValueAsync());
        var reopened = new ExplorationHistoryCatalog(fixture.Data, "F100", true);
        Assert.False((await reopened.SynchronizeAsync([fixture.Journals])).IsComplete);
        ExplorationHistorySummary identified = await fixture.Catalog.ObserveAsync(
            fixture.Append([
                """{"event":"SAAScanComplete","SystemAddress":100,"BodyID":0,"BodyName":"Shared planet","ProbesUsed":5,"EfficiencyTarget":6}""",
            ]),
            [fixture.Journals]
        );
        Assert.False(identified.IsComplete);
        Assert.Equal(3149741, identified.UnsoldValue);
        ExplorationHistorySummary settled = await fixture.Catalog.ObserveAsync(
            fixture.Append(["""{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":3000000}"""]),
            [fixture.Journals]
        );
        Assert.True(settled.IsComplete);
        Assert.Equal(0, settled.UnsoldValue);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(2, paid.ScannedBodies);
        Assert.Equal(1, paid.MappedBodies);
    }

    [Fact]
    public async Task AnAmbiguousPositiveScanCannotSilentlyCompleteTheValuation()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            Star(100),
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            """{"event":"Scan","SystemAddress":100,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":false,"WasMapped":false}""",
        ]);
        ExplorationHistorySummary summary = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.False(summary.IsComplete);
        Assert.Equal(46212, summary.UnsoldValue);
        Assert.Equal(2, Assert.Single((await fixture.Catalog.QueryAsync(new())).Rows).ScannedBodies);
    }

    [Fact]
    public async Task RecapturingAnArchivedInteriorCursorPreservesItsCurrentGenerationProof()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await fixture.Catalog.ObserveAsync(
            fixture.Append([
                """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Alpha 1","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
            ]),
            [fixture.Journals]
        );
        File.Delete(fixture.JournalPath);
        ExplorationSurveyResetPoint recaptured = await fixture.Catalog.CaptureSurveyResetPointAsync(consumed.Sources);
        ExplorationHistorySummary result = await fixture.Catalog.ApplySurveyResetPointAsync(recaptured);
        Assert.True(result.IsSurveyValueAvailable);
        Assert.Equal(449200, result.TrackedUnsoldValue);
        Assert.Equal(472306, result.UnsoldValue);
        var reopened = new ExplorationHistoryCatalog(fixture.Data, "F100", true);
        ExplorationHistorySummary persisted = await reopened.ReadSummaryAsync();
        Assert.True(persisted.IsSurveyValueAvailable);
        Assert.Equal(449200, persisted.TrackedUnsoldValue);
    }

    [Fact]
    public async Task NewHistoricalSourcesStayBeforeTheResetWhileLaterScansCount()
    {
        using var fixture = new HistoryFixture(new FrozenLedgerTime(new(2026, 10, 1, 14, 0, 0, TimeSpan.Zero)));
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        await WriteLedgerSourceAsync(fixture, "130000", "13", "Beta", 200, richPlanet: true);
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Gamma", 300);
        ExplorationHistorySummary result = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.Equal(495412, result.UnsoldValue);
        Assert.Equal(23106, result.TrackedUnsoldValue);
    }

    [Fact]
    public async Task RewritingAPrecedingRecordDoesNotMoveAnOldScanIntoTheNewSurveyPeriod()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        string original = await File.ReadAllTextAsync(fixture.JournalPath);
        await File.WriteAllTextAsync(
            fixture.JournalPath,
            original.Replace("\"StarSystem\":", "\"StarSystem\":     ", StringComparison.Ordinal)
        );
        ExplorationHistorySummary result = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.Equal(23106, result.UnsoldValue);
        Assert.Equal(0, result.TrackedUnsoldValue);
    }

    [Fact]
    public async Task ReconstructingWithoutTheSavedBoundaryPausesValueUntilItsJournalReturns()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync();
        string original = await File.ReadAllTextAsync(fixture.JournalPath);
        File.Delete(fixture.JournalPath);
        await WriteLedgerSourceAsync(fixture, "150000", "15", "Alpha", 100);
        var rebuilt = new ExplorationHistoryCatalog(Path.Combine(fixture.Data, "rebuilt"), "F100", true);
        await rebuilt.SynchronizeAsync([fixture.Journals]);
        ExplorationHistorySummary missing = await rebuilt.ApplySurveyResetPointAsync(point);
        Assert.True(missing.IsComplete);
        Assert.False(missing.IsSurveyValueAvailable);
        Assert.Null(missing.TrackedUnsoldValue);
        Assert.Equal(23106, missing.UnsoldValue);
        await File.WriteAllTextAsync(fixture.JournalPath, original);
        ExplorationHistorySummary restored = await rebuilt.SynchronizeAsync([fixture.Journals]);
        Assert.True(restored.IsSurveyValueAvailable);
        Assert.Equal(0, restored.TrackedUnsoldValue);
        Assert.Equal(23106, restored.UnsoldValue);
    }

    [Fact]
    public async Task IncrementalUpdatesRetainVerifiedMarkersFromOtherAvailableJournals()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await WriteLedgerSourceAsync(fixture, "130000", "13", "Beta", 200);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        string activeJournal = Path.Combine(fixture.Journals, "Journal.2026-10-01T130000.01.log");
        ExplorationHistorySummary scanned = await fixture.Catalog.ObserveAsync(
            fixture.Append(
                [
                    """{"event":"Scan","SystemAddress":200,"BodyID":1,"BodyName":"Beta 1","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
                ],
                activeJournal
            ),
            [fixture.Journals]
        );
        Assert.True(scanned.IsSurveyValueAvailable);
        Assert.Equal(449200, scanned.TrackedUnsoldValue);
        Assert.Equal(495412, scanned.UnsoldValue);
        ExplorationHistorySummary sold = await fixture.Catalog.ObserveAsync(
            fixture.Append(
                ["""{"event":"SellExplorationData","Systems":["Beta"],"TotalEarnings":500000}"""],
                activeJournal
            ),
            [fixture.Journals]
        );
        Assert.True(sold.IsSurveyValueAvailable);
        Assert.Equal(0, sold.TrackedUnsoldValue);
        Assert.Equal(23106, sold.UnsoldValue);
    }

    [Fact]
    public async Task EditingAnUntouchedOlderJournalCannotReclassifyItsCachedCredits()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        string original = (await File.ReadAllTextAsync(fixture.JournalPath)).ReplaceLineEndings("\r\n");
        await File.WriteAllTextAsync(fixture.JournalPath, original);
        await WriteLedgerSourceAsync(fixture, "130000", "13", "Beta", 200);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        await File.WriteAllTextAsync(fixture.JournalPath, original.ReplaceLineEndings("\n"));
        string active = Path.Combine(fixture.Journals, "Journal.2026-10-01T130000.01.log");
        ExplorationHistorySummary incremental = await fixture.Catalog.ObserveAsync(
            fixture.Append(["""{"event":"FSDJump","JumpDist":5}"""], active),
            [fixture.Journals]
        );
        Assert.Equal(0, incremental.TrackedUnsoldValue);
        Assert.Equal(46212, incremental.UnsoldValue);
        ExplorationHistorySummary replayed = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(replayed.IsSurveyValueAvailable);
        Assert.Equal(0, replayed.TrackedUnsoldValue);
        Assert.Equal(46212, replayed.UnsoldValue);
    }

    [Fact]
    public async Task ApplyingASavedPointWaitsForReplayBeforeMovingAnEditedMarker()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        string original = (await File.ReadAllTextAsync(fixture.JournalPath)).ReplaceLineEndings("\r\n");
        await File.WriteAllTextAsync(fixture.JournalPath, original);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await File.WriteAllTextAsync(fixture.JournalPath, original.ReplaceLineEndings("\n"));
        ExplorationHistorySummary edited = await fixture.Catalog.ApplySurveyResetPointAsync(point);
        Assert.False(edited.IsSurveyValueAvailable);
        Assert.Null(edited.TrackedUnsoldValue);
        ExplorationHistorySummary replayed = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(replayed.IsSurveyValueAvailable);
        Assert.Equal(0, replayed.TrackedUnsoldValue);
        Assert.Equal(23106, replayed.UnsoldValue);
    }

    [Fact]
    public async Task ReceiptSearchUsesSoldSystemsWithoutItsSyntheticTitle()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Ledger Alpha", 100, 0),
            Star(100),
            """{"event":"SellExplorationData","Systems":["Ledger Alpha"],"TotalEarnings":10}""",
            Location("Sol", 200, 0),
            Star(200),
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.Single((await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows);
        ExplorationHistoryPage filtered = await fixture.Catalog.QueryAsync(
            new(SearchText: "Sol") { IncludePayments = true }
        );
        Assert.Equal("Sol", Assert.Single(filtered.Rows).SystemName);
        Assert.Empty((await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid, "Sol"))).Rows);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task LandingBeforeTheFirstScanIsRetainedOnlyUntilTheNextSale(bool sellBeforeScan, int expectedLandings)
    {
        using var fixture = new HistoryFixture();
        var events = new List<string>
        {
            Location("Alpha", 100, 0),
            """{"event":"Touchdown","SystemAddress":100,"BodyID":0,"OnPlanet":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":0,"OnPlanet":true}""",
        };
        if (sellBeforeScan)
        {
            events.Add("""{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":1}""");
        }

        events.Add(Star(100));
        events.Add("""{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":23106}""");
        fixture.Write(events);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow receipt = (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows[0];
        Assert.Equal(expectedLandings, receipt.Payment!.LandedBodies);
        Assert.Equal(1, receipt.ScannedBodies);
    }

    [Fact]
    public async Task BatchOnlyQueriesCannotSelectAPaymentAnchor()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            Star(100),
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":10}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        ExplorationHistoryPage batches = await fixture.Catalog.QueryAsync(new(SelectionAnchor: paid.Anchor));
        Assert.Null(batches.SelectedRowId);
        Assert.Null(batches.SelectedRow);
    }

    [Fact]
    public async Task AnUnverifiableStartingPointPausesAutomaticValueUntilTheOriginalRecordReturns()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        string original = await File.ReadAllTextAsync(fixture.JournalPath);
        await File.WriteAllTextAsync(
            fixture.JournalPath,
            original.Replace("\"BodyName\":", "\"BodyName\": ", StringComparison.Ordinal)
        );
        ExplorationHistorySummary changed = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(changed.IsComplete);
        Assert.False(changed.IsSurveyValueAvailable);
        Assert.Null(changed.TrackedUnsoldValue);
        Assert.Equal(23106, changed.UnsoldValue);
        await File.WriteAllTextAsync(fixture.JournalPath, original);
        ExplorationHistorySummary restored = await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        Assert.True(restored.IsSurveyValueAvailable);
        Assert.Equal(0, restored.TrackedUnsoldValue);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"JumpDist\":-1")]
    public async Task MissingOrInvalidDistancesStayUnavailableAndDoNotPoisonTheNextReceipt(string field)
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            $$"""{"event":"FSDJump"{{field}}}""",
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":10}""",
            """{"event":"FSDJump","JumpDist":5.5}""",
            """{"event":"SellExplorationData","Systems":["Beta"],"TotalEarnings":20}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryPage receipts = await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid));
        Assert.Equal(2, receipts.TotalRows);
        Assert.Equal(5.5, receipts.Rows[0].Payment!.DistanceTravelled);
        Assert.Equal(1, receipts.Rows[0].Payment!.JumpCount);
        Assert.Null(receipts.Rows[1].Payment!.DistanceTravelled);
        Assert.Equal(1, receipts.Rows[1].Payment!.JumpCount);
    }

    [Fact]
    public async Task ProfileResetPersistsTheOriginalPointAndBothMetricScopesInOneProfileUpdate()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync();
        var profiles = new CommanderProfileStore(fixture.Data);
        await profiles.SaveExplorationAsync("F100", "Commander", true, new(777, 123.5, 42, 9, 4, 2));
        await profiles.SaveExplorationResetAsync("F100", "Commander", true, new(0, 123.5, 42, 0, 0, 0), point);
        CommanderProfileData saved = (await profiles.LoadAsync("F100", true)).Data!;
        Assert.Equal(0, saved.Exploration.EstimatedRewards);
        Assert.Equal(123.5, saved.Exploration.DistanceTravelled);
        Assert.Equal(42, saved.Exploration.JumpCount);
        Assert.Equal(0, saved.Exploration.ScanCount);
        Assert.Equal(0, saved.Exploration.DetailedSurfaceScanCount);
        Assert.Equal(0, saved.Exploration.LandedBodyCount);
        Assert.Equal(point.Id, saved.ExplorationSurveyStart!.Id);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            profiles.SaveExplorationResetAsync("F200", "Other", true, new(0, 0, 0, 0, 0, 0), point)
        );
        Assert.False(File.Exists(profiles.GetProfilePath("F200", true)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task AnInvalidResetIntentCannotReplaceAValidProfile(int invalidKind)
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync();
        ExplorationSurveySourceCheckpoint source = Assert.Single(point.Sources);
        IReadOnlyList<ExplorationSurveySourceCheckpoint> invalid = invalidKind switch
        {
            0 => [null!],
            1 => [source with { SourceName = "../other.log" }],
            2 => [source with { Offset = -2 }],
            3 => [source with { Hash = "not-a-record-hash" }],
            5 => [new(source.SourceName, -1, null!)],
            _ => [source, source],
        };
        var profiles = new CommanderProfileStore(fixture.Data);
        await profiles.SaveExplorationAsync("F100", "Commander", true, new(777, 123.5, 42, 9, 4, 2));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            profiles.SaveExplorationResetAsync(
                "F100",
                "Commander",
                true,
                new(0, 0, 0, 0, 0, 0),
                point with
                {
                    Sources = invalid,
                }
            )
        );
        CommanderProfileData saved = (await profiles.LoadAsync("F100", true)).Data!;
        Assert.Equal(777, saved.Exploration.EstimatedRewards);
        Assert.Equal(9, saved.Exploration.ScanCount);
        Assert.Null(saved.ExplorationSurveyStart);
    }

    [Fact]
    public async Task AnUnreadableResetIntentIsReportedAsAProfileLoadFailure()
    {
        using var fixture = new HistoryFixture();
        var profiles = new CommanderProfileStore(fixture.Data);
        Directory.CreateDirectory(fixture.Data);
        await File.WriteAllTextAsync(
            profiles.GetProfilePath("F100", true),
            """{"fid":"F100","explRewards":777,"explorationSurveyStart":"invalid-object"}"""
        );
        CommanderProfileLoadResult result = await profiles.LoadAsync("F100", true);
        Assert.Null(result.Data);
        Assert.Contains("starting point", result.Error);
    }

    [Fact]
    public async Task AConsumedFrontierKeepsLaterIndexedCreditsAfterTheReset()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationSurveyResetPoint consumed = await fixture.Catalog.CaptureSurveyResetPointAsync();
        await fixture.Catalog.ObserveAsync(
            fixture.Append([
                """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Alpha 1","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
            ]),
            [fixture.Journals]
        );
        ExplorationSurveyResetPoint point = await fixture.Catalog.CaptureSurveyResetPointAsync(consumed.Sources);
        ExplorationHistorySummary result = await fixture.Catalog.ApplySurveyResetPointAsync(point);
        Assert.Equal(449200, result.TrackedUnsoldValue);
        Assert.Equal(472306, result.UnsoldValue);
    }

    [Fact]
    public async Task AnIdOnlyLandingFollowsTheBodysPreviouslyCollectedNameAlias()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            """{"event":"Scan","SystemAddress":100,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":0,"OnPlanet":true}""",
            Star(100),
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":23106}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow paid = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(1, paid.ScannedBodies);
        Assert.Equal(1, paid.Payment!.LandedBodies);
    }

    [Fact]
    public async Task OverflowingRecordedDistanceIsUnavailableInsteadOfAnInfiniteTrip()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            """{"event":"FSDJump","JumpDist":1e308}""",
            """{"event":"FSDJump","JumpDist":1e308}""",
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":10}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationPaymentDetails receipt = Assert
            .Single((await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows)
            .Payment!;
        Assert.Equal(2, receipt.JumpCount);
        Assert.Null(receipt.DistanceTravelled);
    }

    private static Task WriteLedgerSourceAsync(
        HistoryFixture fixture,
        string name,
        string hour,
        string system,
        long address,
        bool richPlanet = false
    )
    {
        string fields = richPlanet
            ? """
                "BodyID":1,"PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false
                """
            : """
                "BodyID":0,"StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true
                """;
        return File.WriteAllLinesAsync(
            Path.Combine(fixture.Journals, $"Journal.2026-10-01T{name}.01.log"),
            [
                $$"""{"timestamp":"2026-10-01T{{hour}}:00:00Z","event":"Fileheader","Odyssey":true}""",
                $$"""{"timestamp":"2026-10-01T{{hour}}:00:01Z","event":"Commander","FID":"F100"}""",
                $$"""{"timestamp":"2026-10-01T{{hour}}:01:00Z","event":"Location","StarSystem":"{{system}}","SystemAddress":{{address}}}""",
                $$"""{"timestamp":"2026-10-01T{{hour}}:02:00Z","event":"Scan","SystemAddress":{{address}},"BodyName":"{{system}} A",{{fields}}}""",
            ]
        );
    }

    private sealed class FrozenLedgerTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Theory]
    [InlineData("SellExplorationData", "\"Systems\":[\"Ledger Alpha\"]")]
    [InlineData("MultiSellExplorationData", "\"Discovered\":[{\"SystemName\":\"Ledger Alpha\",\"NumBodies\":1}]")]
    public async Task APaidReceiptUsesTheActualCreditedAmountAndRetainsItsCollectedData(
        string eventName,
        string systems
    )
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Ledger Alpha", 100, 0),
            Star(100),
            $$"""{"event":"{{eventName}}",{{systems}},"BaseValue":10822,"Bonus":3959,"TotalEarnings":44343}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);

        ExplorationHistoryPage paid = await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid));

        ExplorationHistoryRow receipt = Assert.Single(paid.Rows);
        Assert.Equal(ExplorationDataStatus.Paid, receipt.Status);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 12, 3, 0, TimeSpan.Zero), receipt.LastCollected);
        Assert.Equal(44343, receipt.Payment!.ActualEarnings);
        Assert.Equal(["Ledger Alpha"], receipt.Payment.Systems);
        Assert.Equal(1, receipt.ScannedBodies);
        ExplorationHistoryPage ledger = await fixture.Catalog.QueryAsync(new() { IncludePayments = true });
        Assert.Equal(2, ledger.TotalRows);
        Assert.Equal(ExplorationDataStatus.Paid, ledger.Rows[0].Status);
        Assert.Equal(ExplorationDataStatus.Sold, ledger.Rows[1].Status);
        Assert.Equal(44343, ledger.Summary.ActualSaleEarnings);
        Assert.Equal(1, ledger.Summary.SoldSystems);
    }

    [Fact]
    public async Task ReceiptTravelAndBodyTotalsAreScopedToEachSaleAndSurviveDuplicateDeliveryAndRestart()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Ledger Alpha", 100, 0),
            """{"event":"FSDJump","JumpDist":12.5}""",
            """{"event":"FSDJump","JumpDist":7.25}""",
            Star(100),
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Ledger Alpha 1","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
            """{"event":"SAAScanComplete","SystemAddress":100,"BodyID":1,"ProbesUsed":1,"EfficiencyTarget":2}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":1,"OnPlanet":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":1,"OnPlanet":true}""",
            """{"event":"Touchdown","SystemAddress":100,"BodyID":0,"OnPlanet":false}""",
            """{"event":"SellExplorationData","Systems":["Ledger Alpha"],"TotalEarnings":9000000}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow first = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(2, first.Payment!.JumpCount);
        Assert.Equal(19.75, first.Payment.DistanceTravelled);
        Assert.Equal(2, first.ScannedBodies);
        Assert.Equal(1, first.MappedBodies);
        Assert.Equal(1, first.Payment.LandedBodies);
        Assert.True(first.Payment.HasBodyDetails);

        JournalEventEnvelope[] next = fixture.Append([
            """{"event":"FSDJump","JumpDist":5.5}""",
            """{"event":"MultiSellExplorationData","Discovered":[{"SystemName":"Unrecorded system","NumBodies":2}],"BaseValue":100,"Bonus":20}""",
        ]);
        await fixture.Catalog.ObserveAsync(next, [fixture.Journals]);
        await fixture.Catalog.ObserveAsync(next, [fixture.Journals]);
        var reopened = new ExplorationHistoryCatalog(fixture.Data, "F100", true);
        await reopened.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryPage paid = await reopened.QueryAsync(new(ExplorationDataStatus.Paid));
        Assert.Equal(2, paid.TotalRows);
        ExplorationHistoryRow second = paid.Rows[0];
        Assert.Null(second.Payment!.ActualEarnings);
        Assert.Equal(1, second.Payment.JumpCount);
        Assert.Equal(5.5, second.Payment.DistanceTravelled);
        Assert.False(second.Payment.HasBodyDetails);
        Assert.Equal(9000000, paid.Summary.ActualSaleEarnings);
        Assert.Equal(1, paid.Summary.UnrecordedPayouts);
        ExplorationHistoryDetails details = await reopened.ReadDetailsAsync(first);
        Assert.Equal("SellExplorationData", Assert.Single(details.Events).EventName);

        ExplorationHistoryPage selected = await reopened.QueryAsync(
            new(ExplorationDataStatus.Paid, "Unrecorded", PageSize: 1, SelectionAnchor: first.Anchor)
        );
        Assert.Equal(1, selected.TotalRows);
        Assert.Equal(first.Anchor, selected.SelectedRow!.Anchor);
        Assert.Equal(first.Id, selected.SelectedRowId);
        Assert.Empty(
            (
                await reopened.QueryAsync(
                    new(ExplorationDataStatus.Paid, FromUtc: new DateTimeOffset(2026, 10, 2, 0, 0, 0, TimeSpan.Zero))
                )
            ).Rows
        );
    }

    [Fact]
    public async Task ResettingTheAutomaticValuePreservesTheLedgerAndCountsOnlyNewUnsoldCreditsAfterRestartAndReplay()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Previous sale", 200, 0),
            """{"event":"FSDJump","JumpDist":3.5}""",
            Star(200),
            """{"event":"SellExplorationData","Systems":["Previous sale"],"TotalEarnings":12345}""",
            Location("Ledger Alpha", 100, 0),
            Star(100),
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow originalReceipt = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        ExplorationHistorySummary reset = await fixture.Catalog.ResetSurveyValueAsync();
        Assert.Equal(23106, reset.UnsoldValue);
        Assert.Equal(0, reset.TrackedUnsoldValue);
        ExplorationHistoryRow retained = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows
        );
        Assert.Equal(originalReceipt.Anchor, retained.Anchor);
        Assert.Equal(12345, retained.Payment!.ActualEarnings);
        Assert.Equal(1, retained.Payment.JumpCount);
        Assert.Equal(3.5, retained.Payment.DistanceTravelled);

        JournalEventEnvelope[] scan = fixture.Append([
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Ledger Alpha 1","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
        ]);
        await fixture.Catalog.ObserveAsync(scan, [fixture.Journals]);
        var reopened = new ExplorationHistoryCatalog(fixture.Data, "F100", true);
        ExplorationHistorySummary next = await reopened.SynchronizeAsync([fixture.Journals]);
        Assert.Equal(472306, next.UnsoldValue);
        Assert.Equal(449200, next.TrackedUnsoldValue);

        // An earlier copy of the old scan becomes the credited observation during canonical replay.
        await File.WriteAllLinesAsync(
            Path.Combine(fixture.Journals, "Journal.2026-09-30T120000.01.log"),
            [
                """{"timestamp":"2026-09-30T12:00:00Z","event":"Fileheader","Odyssey":true}""",
                """{"timestamp":"2026-09-30T12:00:01Z","event":"Commander","FID":"F100"}""",
                """{"timestamp":"2026-09-30T12:01:00Z","event":"Location","StarSystem":"Ledger Alpha","SystemAddress":100}""",
                """{"timestamp":"2026-09-30T12:02:00Z","event":"Scan","SystemAddress":100,"BodyID":0,"BodyName":"Test star","StarType":"NS","StellarMass":1.4,"WasDiscovered":true,"WasMapped":true}""",
            ]
        );
        next = await reopened.SynchronizeAsync([fixture.Journals]);
        Assert.True(next.IsComplete);
        Assert.Equal(449200, next.TrackedUnsoldValue);
        Assert.Equal(472306, next.UnsoldValue);
        next = await reopened.ObserveAsync(
            fixture.Append(["""{"event":"SellExplorationData","Systems":["Ledger Alpha"],"TotalEarnings":600000}"""]),
            [fixture.Journals]
        );
        Assert.Equal(0, next.TrackedUnsoldValue);
        ExplorationHistoryPage ledger = await reopened.QueryAsync(new() { IncludePayments = true });
        Assert.Equal(4, ledger.TotalRows);
        Assert.Equal(600000, ledger.Rows[0].Payment!.ActualEarnings);
        Assert.Equal(472306, ledger.Rows[1].EstimatedValue);
    }

    [Fact]
    public async Task ValueResetRejectsAnIncompleteCatalogWithoutDiscardingItsPendingBalance()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([Location("Ledger Alpha", 100, 0), Star(100)]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ObserveAsync(
            fixture.Append([
                """{"event":"SAAScanComplete","SystemAddress":100,"BodyID":99,"ProbesUsed":1,"EfficiencyTarget":2}""",
            ]),
            [fixture.Journals]
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Catalog.ResetSurveyValueAsync());
        Assert.Equal(23106, (await fixture.Catalog.ReadSummaryAsync()).TrackedUnsoldValue);
    }

    [Fact]
    public async Task SurveyPeriodCountsANewMappingUpgradeAndPartialSalesAndLossesRemoveOnlyTheirCredits()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            """{"event":"Scan","SystemAddress":100,"BodyID":1,"BodyName":"Alpha 1","PlanetClass":"High metal content body","TerraformState":"Terraformable","MassEM":1,"WasDiscovered":false,"WasMapped":false}""",
            Location("Beta", 200, 0),
            Star(200),
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        await fixture.Catalog.ResetSurveyValueAsync();
        ExplorationHistorySummary summary = await fixture.Catalog.ObserveAsync(
            fixture.Append([
                Location("Alpha", 100, 0),
                """{"event":"SAAScanComplete","SystemAddress":100,"BodyID":1,"ProbesUsed":1,"EfficiencyTarget":2}""",
                Location("Gamma", 300, 0),
                Star(300),
            ]),
            [fixture.Journals]
        );
        Assert.Equal(2_274_447, summary.TrackedUnsoldValue);
        Assert.Equal(2_746_753, summary.UnsoldValue);
        summary = await fixture.Catalog.ObserveAsync(
            fixture.Append(["""{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":3000000}"""]),
            [fixture.Journals]
        );
        Assert.Equal(23_106, summary.TrackedUnsoldValue);
        Assert.Equal(46_212, summary.UnsoldValue);
        summary = await fixture.Catalog.ObserveAsync(
            fixture.Append(["""{"event":"Died"}""", """{"event":"Resurrect","Option":"rebuy"}"""]),
            [fixture.Journals]
        );
        Assert.Equal(0, summary.TrackedUnsoldValue);
        Assert.Equal(0, summary.UnsoldValue);
        Assert.Equal(46_212, summary.LostValue);
    }

    [Fact]
    public async Task AnOlderCatalogKeepsItsSaleVisibleWithoutInventingMissingReceiptDetailsUntilJournalsReturn()
    {
        using var fixture = new HistoryFixture();
        fixture.Write([
            Location("Alpha", 100, 0),
            Star(100),
            """{"event":"FSDJump","JumpDist":12.5}""",
            """{"event":"SellExplorationData","Systems":["Alpha"],"TotalEarnings":44343}""",
        ]);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = fixture.Catalog.FilePath, Pooling = false }.ToString()
            )
        )
        {
            await connection.OpenAsync();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "DROP TABLE sale_receipts; DROP TABLE value_credits; DROP TABLE survey_value_checkpoints; UPDATE metadata SET value='6' WHERE key='valuation_version'; PRAGMA user_version=5;";
            await command.ExecuteNonQueryAsync();
        }
        string original = fixture.JournalPath;
        File.Move(original, original + ".saved");
        ExplorationHistoryPage cached = await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid));
        ExplorationHistoryRow retained = Assert.Single(cached.Rows);
        Assert.False(cached.Summary.IsComplete);
        Assert.Null(retained.Payment!.ActualEarnings);
        Assert.Null(retained.Payment.JumpCount);
        Assert.Null(retained.Payment.DistanceTravelled);
        Assert.Null(retained.Payment.LandedBodies);
        Assert.Equal(["Alpha"], retained.Payment.Systems);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Catalog.SynchronizeAsync([fixture.Journals]));
        Assert.Single((await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid))).Rows);
        File.Move(original + ".saved", original);
        await fixture.Catalog.SynchronizeAsync([fixture.Journals]);
        ExplorationHistoryRow recovered = Assert.Single(
            (await fixture.Catalog.QueryAsync(new(ExplorationDataStatus.Paid, SelectionAnchor: retained.Anchor))).Rows
        );
        Assert.Equal(44343, recovered.Payment!.ActualEarnings);
        Assert.Equal(1, recovered.Payment.JumpCount);
        Assert.Equal(12.5, recovered.Payment.DistanceTravelled);
        Assert.Equal(retained.Anchor, recovered.Anchor);
    }
}
