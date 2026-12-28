using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class BoxelCompletionAuditorTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-boxel-audit-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public async Task AuditCountsSparseTargetsAndDoesNotCompleteAnUnvisitedPrediction()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        var last = BoxelAddress.Parse("Bleia Dryiae AA-A h34");
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ => [Observation(last, DateTimeOffset.UnixEpoch, true)]),
            (_, _) => Task.FromResult<BoxelPrediction?>(new BoxelPrediction(true, [top, last]))
        );
        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [top],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.UnixEpoch.AddDays(1),
                false,
                true,
                BoxelCompletionMode.EnterSystem,
                []
            )
        );
        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal(2, entry.SystemCount);
        Assert.False(entry.IsComplete);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AuditKeepsHandledTargetsOnlyWhenThePredictionIsComplete(bool complete)
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        BoxelAddress last = top.WithSystemNumber(34);
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ => []),
            (_, _) => Task.FromResult<BoxelPrediction?>(new BoxelPrediction(complete, [top, last]))
        );

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [top],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.UnixEpoch,
                false,
                false,
                BoxelCompletionMode.EnterSystem,
                []
            )
            {
                CompletedSystems = new HashSet<string>(StringComparer.Ordinal) { top.GeneratedName },
                EmptySystems = new HashSet<string>(StringComparer.Ordinal) { last.GeneratedName },
            }
        );

        Assert.Equal(complete, Assert.Single(result.Entries).IsComplete);
    }

    [Fact]
    public async Task AuditKeepsAnUnfinishedTargetTheCommanderAdded()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        BoxelAddress predicted = top.WithSystemNumber(2);

        BoxelCompletionAuditEntry entry = Assert.Single(
            (
                await AuditAsync(
                    top,
                    new BoxelPrediction(true, [predicted]),
                    request =>
                        request with
                        {
                            CompletedSystems = new HashSet<string>(StringComparer.Ordinal) { predicted.GeneratedName },
                            SavedTargets = SavedTargets(top, complete: true, predicted: [2], observed: [34]),
                        }
                )
            ).Entries
        );

        Assert.Equal(2, entry.SystemCount);
        Assert.False(entry.IsComplete);
        Assert.True(entry.Targets!.Complete);
        Assert.Equal([2], entry.Targets.Predicted);
        Assert.Equal([34], entry.Targets.Observed);
    }

    [Fact]
    public async Task AuditWithoutAPredictionUsesTheSavedTargets()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        await WriteLocalSystemAsync(top.WithSystemNumber(2), DateTimeOffset.UnixEpoch.AddDays(1));

        BoxelCompletionAuditEntry entry = Assert.Single(
            (
                await AuditAsync(
                    top,
                    prediction: null,
                    request =>
                        request with
                        {
                            SavedTargets = SavedTargets(top, complete: false, predicted: [2, 7], observed: []),
                        }
                )
            ).Entries
        );

        Assert.Equal(2, entry.SystemCount);
        Assert.False(entry.IsComplete);
        Assert.False(entry.Targets!.Complete);
        Assert.Equal([7], entry.Targets.Predicted);
        Assert.Equal([2], entry.Targets.Observed);
    }

    [Theory]
    [InlineData(34, false)]
    [InlineData(0, true)]
    public async Task AuditWithoutAnyPredictionExpectsEveryNumberUpToTheEnteredSuffix(int firstEmpty, bool isComplete)
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        await WriteLocalSystemAsync(top.WithSystemNumber(2), DateTimeOffset.UnixEpoch.AddDays(1));

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            prediction: null,
            request =>
                request with
                {
                    // The commander entered a suffix, but no prediction ever arrived.
                    SavedTargets = new Dictionary<string, BoxelTargetSnapshot>
                    {
                        [top.Prefix] = new BoxelTargetSnapshot { Prefix = top.Prefix, Entered = [34] },
                    },
                    EmptySystems = Enumerable
                        .Range(firstEmpty, 35 - firstEmpty)
                        .Where(number => number != 2)
                        .Select(number => top.Prefix + number)
                        .ToHashSet(),
                }
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal(35, entry.SystemCount);
        Assert.Equal(isComplete, entry.IsComplete);
        Assert.Null(entry.Targets!.Complete);
        Assert.Equal([2], entry.Targets.Observed);
        Assert.Equal([34], entry.Targets.Entered);
        Assert.Equal([2], entry.CompletedSystems.Select(system => system.N2));
    }

    [Fact]
    public async Task AuditKeepsAnEnteredSuffixThatThePredictionLeavesOut()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            new BoxelPrediction(false, [top.WithSystemNumber(2)]),
            request =>
                request with
                {
                    SavedTargets = new Dictionary<string, BoxelTargetSnapshot>
                    {
                        [top.Prefix] = new BoxelTargetSnapshot { Prefix = top.Prefix, Entered = [34] },
                    },
                }
        );

        BoxelTargetSnapshot targets = Assert.Single(result.Entries).Targets!;
        Assert.Equal([2], targets.Predicted);
        Assert.Equal([34], targets.Observed);
        Assert.Empty(targets.Entered);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task AuditWithoutPredictionOrObservationsCountsRecordedSystems(int firstEmpty, bool isComplete)
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");

        // An earlier audit replaced an older completion with a record of each system.
        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            prediction: null,
            request =>
                request with
                {
                    CompletedSystems = new HashSet<string> { top.Prefix + "0", "damaged" },
                    EmptySystems = Enumerable
                        .Range(firstEmpty, 4 - firstEmpty)
                        .Select(number => top.Prefix + number)
                        .ToHashSet(),
                }
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal(4, entry.SystemCount);
        Assert.Equal(isComplete, entry.IsComplete);
    }

    [Fact]
    public async Task AuditMatchesANamedVisitToATargetThatTheRouteReported()
    {
        const string name = "Col 173 Sector JX-K b24-0";
        Assert.True(BoxelAddress.TryFromSystemAddress(684107179361, null, out BoxelAddress? target));
        await WriteNamedSystemAsync(name, target!.SystemAddress);

        BoxelCompletionAuditResult result = await AuditAsync(
            target,
            new BoxelPrediction(false, []),
            request =>
                request with
                {
                    RouteSystems = [Observation(target)],
                    SavedTargets = SavedTargets(target, complete: false, predicted: [target.N2], observed: []),
                }
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal([target.N2], entry.CompletedSystems.Select(system => system.N2));
        Assert.Equal([target.N2], entry.Targets!.Observed);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(5, 5, true)]
    [InlineData(5, 99_999, true)]
    [InlineData(5, 4, false)]
    public async Task AuditMatchesANamedVisitInTheEnteredRange(int number, int entered, bool isMatched)
    {
        Assert.True(BoxelAddress.TryFromSystemAddress(684107179361, null, out BoxelAddress? boxel));
        BoxelAddress target = boxel!.WithSystemNumber(number);
        await WriteNamedSystemAsync($"Col 173 Sector JX-K b24-{number}", target.SystemAddress);

        BoxelCompletionAuditResult result = await AuditAsync(
            target,
            prediction: null,
            request =>
                request with
                {
                    SavedTargets = new Dictionary<string, BoxelTargetSnapshot>
                    {
                        [target.Prefix] = new BoxelTargetSnapshot { Prefix = target.Prefix, Entered = [entered] },
                    },
                }
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        int[] matched = isMatched ? [number] : [];
        Assert.Equal(matched, entry.CompletedSystems.Select(system => system.N2));
        Assert.Equal(matched, entry.SeenSystems.Select(system => system.N2));
        Assert.Equal(matched, entry.Targets!.Observed);
        Assert.Equal([entered], entry.Targets.Entered);
        Assert.Equal(entered + 1, entry.SystemCount);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public async Task AuditExpectsARecordForEveryNumberAboveTheHighestReport(int firstEmpty, bool isComplete)
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        await WriteLocalSystemAsync(top, DateTimeOffset.UnixEpoch.AddDays(1));

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            prediction: null,
            request =>
                request with
                {
                    EmptySystems = Enumerable
                        .Range(firstEmpty, 4 - firstEmpty)
                        .Select(number => top.Prefix + number)
                        .ToHashSet(),
                }
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal([0], entry.CompletedSystems.Select(system => system.N2));
        Assert.Equal(4, entry.SystemCount);
        Assert.Equal(isComplete, entry.IsComplete);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(3, 3, true)]
    public async Task AuditWithoutPredictionOrObservationsKeepsAnOlderCompletion(int range, int count, bool isComplete)
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            prediction: null,
            request => request with { CompletedRanges = new Dictionary<string, int> { [top.Prefix] = range } }
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal(count, entry.SystemCount);
        Assert.Equal(isComplete, entry.IsComplete);
        Assert.Null(entry.Targets);
    }

    [Fact]
    public async Task AuditKeepsHandledSystemsThatANewPredictionLeavesOut()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            new BoxelPrediction(true, [top.WithSystemNumber(2)]),
            request =>
                request with
                {
                    SavedTargets = SavedTargets(top, complete: true, predicted: [2, 5, 7], observed: []),
                    CompletedSystems = new HashSet<string>(StringComparer.Ordinal) { top.Prefix + "7" },
                }
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal(2, entry.SystemCount);
        Assert.Equal([2, 7], entry.Targets!.Predicted);
    }

    [Fact]
    public async Task AuditUsesTheNewPredictionsNameInsteadOfTheSavedOne()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        Dictionary<string, BoxelTargetSnapshot> saved = SavedTargets(top, true, predicted: [2], observed: []);
        saved[top.Prefix] = saved[top.Prefix] with { Names = new Dictionary<int, string> { [2] = "Herschel 36" } };

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            new BoxelPrediction(true, [top.WithSystemNumber(2)]),
            request => request with { SavedTargets = saved }
        );

        Assert.Empty(Assert.Single(result.Entries).Targets!.Names);
    }

    [Fact]
    public async Task AuditKeepsThePredictedAddressWhenAVisitHasNone()
    {
        const long address = 684107179361;
        var top = BoxelAddress.Parse("Col 173 Sector JX-K b24-0");
        await WriteLocalSystemAsync(top, DateTimeOffset.UnixEpoch.AddDays(1));

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            new BoxelPrediction(true, [top with { SystemAddress = address }])
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.True(entry.IsComplete);
        Assert.Equal(address, entry.Targets!.Address);
    }

    [Fact]
    public async Task SeeingASystemReopensItInABoxelAnOlderSaveCompleted()
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            new BoxelPrediction(true, [top, top.WithSystemNumber(1)]),
            request =>
                request with
                {
                    CompletedRanges = new Dictionary<string, int> { [top.Prefix] = 2 },
                    EmptySystems = new HashSet<string>(StringComparer.Ordinal) { top.Prefix + "1" },
                },
            [Observation(top.WithSystemNumber(1))]
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.False(entry.IsComplete);
        Assert.Equal([1], entry.SeenSystems.Select(system => system.N2));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AuditIgnoresAnEmptyMarkerOnlyWhenTheSystemWasSeen(bool onSpansh, bool onRoute)
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        BoxelAddress target = top.WithSystemNumber(2);
        // The game reports this id64 under another sector's name.
        BoxelAddress routed = BoxelAddress.Parse("Col 173 Sector JX-K b24-0") with
        {
            SystemAddress = target.SystemAddress,
        };

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            new BoxelPrediction(true, [target]),
            request =>
                request with
                {
                    EmptySystems = new HashSet<string>(StringComparer.Ordinal) { target.GeneratedName },
                    RouteSystems = onRoute ? [Observation(routed)] : [],
                },
            onSpansh ? [Observation(target)] : []
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal(1, entry.SystemCount);
        Assert.Equal(!onSpansh && !onRoute, entry.IsComplete);
    }

    [Fact]
    public async Task AuditDoesNotMatchVisitsThatHaveNoAddressToOtherSystems()
    {
        var target = BoxelAddress.Parse("Bleia Dryiae AA-A h2");
        Assert.Equal(0, target.SystemAddress);
        await WriteLocalSystemAsync(BoxelAddress.Parse("Praea Euq IL-P c5-0"), DateTimeOffset.UnixEpoch.AddDays(1));

        BoxelCompletionAuditResult result = await AuditAsync(target, new BoxelPrediction(true, [target]));

        Assert.False(Assert.Single(result.Entries).IsComplete);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(2, false)]
    public async Task AuditKeepsTheRangeAnOlderSaveCompleted(int completedRange, bool isComplete)
    {
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");

        BoxelCompletionAuditResult result = await AuditAsync(
            top,
            new BoxelPrediction(true, [top, top.WithSystemNumber(2)]),
            request => request with { CompletedRanges = new Dictionary<string, int> { [top.Prefix] = completedRange } }
        );

        Assert.Equal(isComplete, Assert.Single(result.Entries).IsComplete);
    }

    [Fact]
    public async Task AuditCountsVisitsReportedUnderANamedSector()
    {
        const string name = "Col 173 Sector JX-K b24-0";
        Assert.True(BoxelAddress.TryFromSystemAddress(684107179361, null, out BoxelAddress? target));
        await WriteNamedSystemAsync(name, target!.SystemAddress);
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ => []),
            (_, _) => Task.FromResult<BoxelPrediction?>(new BoxelPrediction(true, [target with { PublicName = name }]))
        );

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [target],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.UnixEpoch,
                false,
                false,
                BoxelCompletionMode.EnterSystem,
                []
            )
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.Equal(1, entry.SystemCount);
        Assert.True(entry.IsComplete);
    }

    [Fact]
    public async Task AuditAppliesLegacySkipRulesAndSkipsCurrentAndEmptyBoxels()
    {
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        BoxelAddress localBoxel = top.Children[0];
        BoxelAddress spanshBoxel = top.Children[1];
        BoxelAddress emptyBoxel = top.Children[2];
        await WriteLocalSystemAsync(
            localBoxel.WithSystemNumber(3),
            DateTimeOffset.Parse("2026-06-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture)
        );
        var resolver = new StubResolver(boxel =>
            string.Equals(boxel.Prefix, spanshBoxel.Prefix, StringComparison.Ordinal)
                ?
                [
                    Observation(
                        spanshBoxel.WithSystemNumber(5),
                        spanshUpdated: DateTimeOffset.Parse(
                            "2026-06-01T00:00:00Z",
                            global::System.Globalization.CultureInfo.InvariantCulture
                        ),
                        hasKnownBodies: true
                    ),
                ]
                : []
        );
        var auditor = new BoxelCompletionAuditor(new LegacySystemDataReader(temporaryDirectory), resolver);

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [top, localBoxel, spanshBoxel, emptyBoxel],
                new HashSet<string>(StringComparer.Ordinal) { emptyBoxel.Prefix },
                top.Prefix,
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                true,
                true,
                BoxelCompletionMode.EnterSystem,
                []
            )
        );

        Assert.False(result.WasCancelled);
        Assert.Equal(4, result.Processed);
        Assert.Equal(3, result.Entries.Count);
        Assert.Equal(2, resolver.Requests.Count);
        Assert.DoesNotContain(
            result.Entries,
            entry => string.Equals(entry.Boxel.Prefix, top.Prefix, StringComparison.Ordinal)
        );
        Assert.Contains(
            result.Entries,
            entry => entry.Boxel.Prefix == localBoxel.Prefix && entry.SystemCount == 4 && entry.IsComplete
        );
        Assert.Contains(
            result.Entries,
            entry => entry.Boxel.Prefix == spanshBoxel.Prefix && entry.SystemCount == 6 && entry.IsComplete
        );
        Assert.Contains(
            result.Entries,
            entry => entry.Boxel.Prefix == emptyBoxel.Prefix && entry.SystemCount == -1 && entry.IsEmpty
        );
    }

    [Fact]
    public async Task AuditReturnsCompletedPartialResultWhenCancelled()
    {
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        BoxelAddress[] boxels = top.Children.Take(2).ToArray();
        using var cancellation = new CancellationTokenSource();
        var resolver = new StubResolver(boxel =>
        {
            cancellation.Cancel();
            return [Observation(boxel.WithSystemNumber(0))];
        });
        var auditor = new BoxelCompletionAuditor(new LegacySystemDataReader(temporaryDirectory), resolver);

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                boxels,
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                false,
                false,
                BoxelCompletionMode.EnterSystem,
                []
            ),
            cancellationToken: cancellation.Token
        );

        Assert.True(result.WasCancelled);
        Assert.Equal(1, result.Processed);
        Assert.Single(result.Entries);
        Assert.Single(resolver.Requests);
    }

    [Fact]
    public async Task AuditRetainsLocalResultWhenSpanshFails()
    {
        var boxel = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        await WriteLocalSystemAsync(
            boxel,
            DateTimeOffset.Parse("2026-07-20T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture)
        );
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ => throw new HttpRequestException("offline"))
        );

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [boxel],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                false,
                false,
                BoxelCompletionMode.EnterSystem,
                []
            )
        );

        BoxelCompletionAuditEntry entry = Assert.Single(result.Entries);
        Assert.True(entry.IsComplete);
        Assert.Single(result.Errors);
        Assert.Contains("offline", result.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuditContinuesAfterInvalidSpanshResponse()
    {
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        BoxelAddress invalidBoxel = top.Children[0];
        BoxelAddress validBoxel = top.Children[1];
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(boxel =>
                boxel.Prefix == invalidBoxel.Prefix
                    ? throw new InvalidDataException("response exceeded the limit")
                    : [Observation(boxel.WithSystemNumber(2))]
            )
        );

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [invalidBoxel, validBoxel],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                false,
                false,
                BoxelCompletionMode.EnterSystem,
                []
            )
        );

        Assert.Equal(2, result.Processed);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(3, Assert.Single(result.Entries, entry => entry.Boxel.Prefix == validBoxel.Prefix).SystemCount);
        Assert.Contains(
            result.Errors,
            error => error.Contains("response exceeded the limit", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task FssAuditRequiresAllBodiesAfterSearchStart()
    {
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        BoxelAddress beforeStart = top.Children[0];
        BoxelAddress afterStart = top.Children[1];
        await WriteLocalSystemAsync(
            beforeStart,
            DateTimeOffset.Parse("2026-06-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            true
        );
        await WriteLocalSystemAsync(
            afterStart,
            DateTimeOffset.Parse("2026-07-20T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            true
        );
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ => [])
        );

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [beforeStart, afterStart],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                false,
                false,
                BoxelCompletionMode.FssAllBodies,
                []
            )
        );

        Assert.False(result.Entries[0].IsComplete);
        Assert.True(result.Entries[1].IsComplete);
    }

    [Fact]
    public async Task FssAuditStillAppliesTheEarlierVisitRule()
    {
        var boxel = BoxelAddress.Parse("Col 359 Sector NR-T c4-0");
        await WriteLocalSystemAsync(
            boxel,
            DateTimeOffset.Parse("2026-06-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture)
        );
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ => [])
        );

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [boxel],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                true,
                false,
                BoxelCompletionMode.FssAllBodies,
                []
            )
        );

        Assert.True(Assert.Single(result.Entries).IsComplete);
    }

    [Fact]
    public async Task FssAuditStillAppliesTheOlderSpanshBodyRule()
    {
        var boxel = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ =>
                [
                    Observation(
                        boxel,
                        DateTimeOffset.Parse(
                            "2026-06-01T00:00:00Z",
                            global::System.Globalization.CultureInfo.InvariantCulture
                        ),
                        hasKnownBodies: true
                    ),
                ]
            )
        );

        BoxelCompletionAuditResult result = await auditor.AuditAsync(
            new BoxelCompletionAuditRequest(
                "F123",
                [boxel],
                new HashSet<string>(StringComparer.Ordinal),
                null,
                DateTimeOffset.Parse("2026-07-01T00:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
                false,
                true,
                BoxelCompletionMode.FssAllBodies,
                []
            )
        );

        Assert.True(Assert.Single(result.Entries).IsComplete);
    }

    private Task<BoxelCompletionAuditResult> AuditAsync(
        BoxelAddress boxel,
        BoxelPrediction? prediction,
        Func<BoxelCompletionAuditRequest, BoxelCompletionAuditRequest>? configure = null,
        IReadOnlyList<BoxelSystemObservation>? spanshSystems = null
    )
    {
        var auditor = new BoxelCompletionAuditor(
            new LegacySystemDataReader(temporaryDirectory),
            new StubResolver(_ => spanshSystems ?? []),
            (_, _) => Task.FromResult(prediction)
        );
        var request = new BoxelCompletionAuditRequest(
            "F123",
            [boxel],
            new HashSet<string>(StringComparer.Ordinal),
            null,
            DateTimeOffset.UnixEpoch,
            false,
            false,
            BoxelCompletionMode.EnterSystem,
            []
        );
        return auditor.AuditAsync(configure?.Invoke(request) ?? request);
    }

    private static Dictionary<string, BoxelTargetSnapshot> SavedTargets(
        BoxelAddress boxel,
        bool? complete,
        int[] predicted,
        int[] observed
    )
    {
        return new Dictionary<string, BoxelTargetSnapshot>(StringComparer.Ordinal)
        {
            [boxel.Prefix] = new BoxelTargetSnapshot
            {
                Prefix = boxel.Prefix,
                Complete = complete,
                Predicted = predicted,
                Observed = observed,
            },
        };
    }

    private async Task WriteNamedSystemAsync(string name, long address)
    {
        string directory = Path.Combine(temporaryDirectory, "systems", "F123");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            Path.Combine(directory, $"{name}_{address}.json"),
            $$"""{"name":"{{name}}","address":{{address}},"lastVisited":"2026-12-01T00:00:00Z"}"""
        );
    }

    private async Task WriteLocalSystemAsync(BoxelAddress boxel, DateTimeOffset visitedAt, bool fssAllBodies = false)
    {
        string directory = Path.Combine(temporaryDirectory, "systems", "F123");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            Path.Combine(directory, boxel.GeneratedName + ".json"),
            $$"""
            {
              "name": "{{boxel.GeneratedName}}",
              "address": 0,
              "lastVisited": "{{visitedAt:O}}",
              "fssAllBodies": {{fssAllBodies.ToString().ToLowerInvariant()}}
            }
            """
        );
    }

    private static BoxelSystemObservation Observation(
        BoxelAddress boxel,
        DateTimeOffset? spanshUpdated = null,
        bool hasKnownBodies = false
    )
    {
        return new BoxelSystemObservation(boxel, null, null, spanshUpdated, hasKnownBodies);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private sealed class StubResolver(Func<BoxelAddress, IReadOnlyList<BoxelSystemObservation>> resolve)
        : IBoxelSystemResolver
    {
        public List<BoxelAddress> Requests { get; } = [];

        public Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(boxel);
            return Task.FromResult(resolve(boxel));
        }
    }
}
