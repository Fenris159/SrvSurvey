using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class BoxelSearchStateTests
{
    [Fact]
    public void EmptyStateDefaultsSearchStartToCurrentLocalDate()
    {
        var before = new DateTimeOffset(DateTime.Today);

        var state = new BoxelSearchState();

        var after = new DateTimeOffset(DateTime.Today);
        Assert.True(state.StartedOn == before || state.StartedOn == after);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FreshActivationDoesNotReuseCompletionOrDeferredProgress(bool differentRoot)
    {
        var previous = BoxelAddress.Parse("Col 359 Sector NR-T c4-1");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = previous,
                Current = previous.WithSystemNumber(0),
                CurrentCount = 31,
                CompletedPrefixes = [previous.Prefix],
                CompletedSystems = [previous.GeneratedName],
                EmptySystems = [previous.WithSystemNumber(2).GeneratedName],
                DeferredSystems = [previous.WithSystemNumber(3).GeneratedName],
                DeferredRanges = [new BoxelDeferredRangeSnapshot { Prefix = previous.Prefix, StartSystemNumber = 5 }],
                SavedSearchFileName = "existing-search.json",
            }
        );
        BoxelAddress next = differentRoot ? BoxelAddress.Parse("Praea Euq IL-P c5-1") : previous;

        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = next,
                    LowMassCode = 'c',
                    StartedOn = new DateTimeOffset(2026, 10, 8, 0, 0, 0, TimeSpan.Zero),
                },
                out _
            )
        );
        state.MergeSpanshSystems([Observation(next.WithSystemNumber(0).Name), Observation(next.Name)]);

        Assert.Equal(next.WithSystemNumber(0).Name, state.NextSystem);
        Assert.Equal(2, state.CurrentCount);
        Assert.Equal(0, state.TotalCompletedSystemCount);
        Assert.All(state.Systems, system => Assert.False(system.IsComplete));
        BoxelSearchSnapshot snapshot = state.CreateSnapshot();
        Assert.Empty(snapshot.CompletedPrefixes);
        Assert.Empty(snapshot.CompletedSystems);
        Assert.Empty(snapshot.EmptySystems);
        Assert.Empty(snapshot.DeferredSystems);
        Assert.Empty(snapshot.DeferredRanges);
        Assert.Null(snapshot.SavedSearchFileName);
    }

    [Fact]
    public void ActivationUsesEnteredSystemSuffixAsInitialExpectedCount()
    {
        var state = new BoxelSearchState();
        var enteredSystem = BoxelAddress.Parse("Praea Euq IL-P c5-385");

        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = enteredSystem,
                    LowMassCode = 'c',
                    StartedOn = DateTimeOffset.UtcNow,
                },
                out _
            )
        );

        Assert.Equal(386, state.CurrentCount);
        Assert.Equal(386, state.CreateSnapshot().ProgressByPrefix[enteredSystem.Prefix]);
        Assert.Equal(enteredSystem.WithSystemNumber(0).Name, state.NextSystem);
    }

    [Fact]
    public void AutomaticSourcesOnlyRaiseTheHighestSuffixEstimate()
    {
        var state = new BoxelSearchState();
        var enteredSystem = BoxelAddress.Parse("Praea Euq IL-P c5-385");
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = enteredSystem,
                    LowMassCode = 'c',
                    StartedOn = DateTimeOffset.UtcNow,
                },
                out _
            )
        );

        state.MergeLocalSystems([Observation(enteredSystem.WithSystemNumber(12).Name)]);
        state.MergeRoute([Observation(enteredSystem.WithSystemNumber(240).Name)]);
        state.MergeSpanshSystems([Observation(enteredSystem.WithSystemNumber(384).Name)]);

        Assert.Equal(386, state.CurrentCount);

        state.MergeSpanshSystems([Observation(enteredSystem.WithSystemNumber(410).Name)]);

        Assert.Equal(411, state.CurrentCount);

        state.SetExpectedSystemCount(400);

        Assert.Equal(411, state.CurrentCount);

        state.SetExpectedSystemCount(500);
        state.MergeLocalSystems([Observation(enteredSystem.WithSystemNumber(100).Name)]);

        Assert.Equal(500, state.CurrentCount);
    }

    [Fact]
    public void SnapshotRestoresManualSystemCompletionAndAllBoxelCounts()
    {
        var state = new BoxelSearchState();
        var top = BoxelAddress.Parse("Praea Euq RS-U d2-0");
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = top,
                    LowMassCode = 'c',
                    StartedOn = DateTimeOffset.UtcNow,
                },
                out _
            )
        );
        state.SetExpectedSystemCount(3);
        state.MergeSpanshSystems([
            new BoxelSystemObservation(top.WithSystemNumber(0), null, null, null, true),
            new BoxelSystemObservation(top.WithSystemNumber(1), null, null, null, true),
        ]);
        Assert.True(state.TrySetSystemComplete(top.WithSystemNumber(0).Name, true, out _));
        BoxelAddress child = top.Children[0];
        Assert.True(state.TrySetCurrent(child, out _));
        state.SetExpectedSystemCount(5);

        var restored = new BoxelSearchState(state.CreateSnapshot());
        Assert.True(restored.TrySetCurrent(top, out _));
        restored.MergeSpanshSystems([
            new BoxelSystemObservation(top.WithSystemNumber(0), null, null, null, true),
            new BoxelSystemObservation(top.WithSystemNumber(1), null, null, null, true),
        ]);

        Assert.True(restored.Systems[0].IsComplete);
        Assert.False(restored.Systems[1].IsComplete);
        Assert.Equal(8, restored.TotalKnownSystemCount);
        Assert.Equal(1, restored.TotalCompletedSystemCount);
    }

    [Fact]
    public void LegacyCompletedPrefixKeepsItsSystemsCompleteAfterRefresh()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 2,
                CompletedPrefixes = [top.Prefix],
            }
        );

        state.MergeSpanshSystems([
            new BoxelSystemObservation(top.WithSystemNumber(0), null, null, null, true),
            new BoxelSystemObservation(top.WithSystemNumber(1), null, null, null, true),
        ]);

        Assert.All(state.Systems, system => Assert.True(system.IsComplete));
        Assert.Equal(2, state.TotalCompletedSystemCount);
    }

    [Fact]
    public void HandledSystemCountUsesRecordedCollectionsAndDeduplicatesSystems()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 2,
                CompletionMode = BoxelCompletionMode.FssAllBodies,
                CompletedSystems = [top.WithSystemNumber(500).GeneratedName, top.WithSystemNumber(1).GeneratedName],
                EmptySystems = [top.WithSystemNumber(1).GeneratedName, top.WithSystemNumber(400).GeneratedName],
            }
        );

        state.MergeSpanshSystems([new BoxelSystemObservation(top.WithSystemNumber(0), null, null, null, true, true)]);

        Assert.True(state.TrySetSystemComplete(top.GeneratedName, true, out _));
        Assert.Single(state.Systems);
        Assert.True(state.Systems[0].IsComplete);
        Assert.Contains(top.WithSystemNumber(400).GeneratedName, state.EmptySystems);
        Assert.Equal(4, state.CompletedSystemCount);
    }

    [Fact]
    public void ActivateBuildsChildProgress()
    {
        var state = new BoxelSearchState();

        bool activated = state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq RS-U d2-0"),
                LowMassCode = 'b',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = true,
            },
            out string? error
        );

        Assert.True(activated, error);
        Assert.True(state.IsActive);
        Assert.Equal(73, state.TotalBoxelCount);
        Assert.Equal("Praea Euq RS-U d2-0", state.NextSystem);
    }

    [Fact]
    public void SectorSurveyResumesAtTheSelectedDepth()
    {
        var state = new BoxelSearchState();
        var top = BoxelAddress.Parse("Dryio Flyuae AA-A h0");
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest { TopBoxel = top, LowMassCode = 'h' },
                out string? error
            ),
            error
        );
        var resumed = new BoxelSearchState(state.CreateSnapshot());
        Assert.True(resumed.IsActive);
        Assert.Equal(1, resumed.TotalBoxelCount);
        Assert.Equal("Dryio Flyuae AA-A h0", resumed.NextSystem);
        Assert.True(
            state.TryActivate(new BoxelSearchActivationRequest { TopBoxel = top, LowMassCode = 'a' }, out error),
            error
        );
        Assert.Equal(2396745, state.TotalBoxelCount);
        Assert.True(state.TrySetCurrent(BoxelAddress.Parse("Dryio Flyuae AA-A a0"), out error), error);
        Assert.Equal("Dryio Flyuae AA-A a0", new BoxelSearchState(state.CreateSnapshot()).NextSystem);
    }

    [Fact]
    public void SparseSurveyUsesNamedTargetsAndSkipsReservedNumbers()
    {
        var state = new BoxelSearchState();
        var top = BoxelAddress.Parse("Bleia Dryiae AA-A h0");
        Assert.True(state.TryActivate(new BoxelSearchActivationRequest { TopBoxel = top, LowMassCode = 'h' }, out _));
        state.ApplyPrediction(
            new BoxelPrediction(
                true,
                [
                    top with
                    {
                        PublicName = "Herschel 36",
                        SystemAddress = 2522295,
                    },
                    top with
                    {
                        N2 = 1,
                        PublicName = "Thor's Eye",
                        SystemAddress = 10910903,
                    },
                    top with
                    {
                        N2 = 34,
                        SystemAddress = 287734967,
                    },
                ]
            )
        );
        Assert.Equal(3, state.CurrentCount);
        Assert.Equal("Herschel 36", state.NextSystem);
        Assert.True(state.TrySetSystemComplete("Herschel 36", true, out _));
        Assert.Equal("Thor's Eye", state.NextSystem);
        Assert.True(state.TrySetSystemComplete("Thor's Eye", true, out _));
        Assert.Equal("Bleia Dryiae AA-A h34", state.NextSystem);
        Assert.True(state.TrySetSystemDeferred("Bleia Dryiae AA-A h34", true, out _));
        Assert.Null(state.NextSystem);
        Assert.True(state.TrySetSystemComplete("Bleia Dryiae AA-A h34", true, out _));
        Assert.True(state.CurrentSystemsComplete);
    }

    [Fact]
    public void IncompletePredictionMergesObservationsWithoutCompletingUnknownTail()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.EnterSystem);
        state.ApplyPrediction(new BoxelPrediction(false, [BoxelAddress.Parse("Praea Euq IL-P c5-2")]));
        state.MergeSpanshSystems([Observation("Praea Euq IL-P c5-2"), Observation("Praea Euq IL-P c5-7")]);
        Assert.Equal(2, state.CurrentCount);
        Assert.Equal("Praea Euq IL-P c5-7", state.GetNextSystem(true));
        Assert.True(state.TrySetSystemComplete("Praea Euq IL-P c5-2", true, out _));
        Assert.True(state.TrySetSystemComplete("Praea Euq IL-P c5-7", true, out _));
        Assert.False(state.CurrentSystemsComplete);
        Assert.Null(state.NextSystem);
    }

    [Fact]
    public void CollectionProjectionsKeepStableIdentityUntilStateChanges()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.EnterSystem);
        IReadOnlyList<BoxelSystemState> systems = state.Systems;
        IReadOnlyList<BoxelAddress> boxels = state.Boxels;
        IReadOnlySet<string> emptyBoxels = state.EmptyBoxelPrefixes;

        Assert.Same(systems, state.Systems);
        Assert.Same(boxels, state.Boxels);
        Assert.Same(emptyBoxels, state.EmptyBoxelPrefixes);

        state.MergeSpanshSystems([Observation("Praea Euq IL-P c5-0")]);

        Assert.NotSame(systems, state.Systems);
        Assert.Single(state.Systems);
    }

    [Fact]
    public void ActivatingDifferentTopBoxelResetsExpectedSystemCount()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.EnterSystem);
        state.SetExpectedSystemCount(45);

        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Wregoe BU-Y b2-0"),
                LowMassCode = 'b',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = true,
            },
            out _
        );

        Assert.Equal(1, state.CurrentCount);
        Assert.Equal("Wregoe BU-Y b2-0", state.NextSystem);
    }

    [Fact]
    public void EnterSystemModeCompletesFsdJumpAndSelectsFirstIncompleteSystem()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.EnterSystem);
        state.MergeSpanshSystems([
            Observation("Praea Euq IL-P c5-0"),
            Observation("Praea Euq IL-P c5-1"),
            Observation("Praea Euq IL-P c5-2"),
        ]);

        bool handled = state.Apply(
            Parse(
                """{"timestamp":"2026-07-10T12:00:00Z","event":"FSDJump","StarSystem":"Praea Euq IL-P c5-2","SystemAddress":123,"StarPos":[1,2,3]}"""
            )
        );

        Assert.True(handled);
        Assert.Equal(1, state.CompletedSystemCount);
        Assert.Equal("Praea Euq IL-P c5-0", state.NextSystem);
        Assert.Equal(new GalacticCoordinate(1, 2, 3), state.Systems[2].Position);
    }

    [Fact]
    public void NextSystemUsesLowestIncompleteSuffixInLargeBoxel()
    {
        var top = BoxelAddress.Parse("Leamae UK-D d13-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 893,
                LowMassCode = 'd',
                CompletedSystems = ["Leamae UK-D d13-0", "Leamae UK-D d13-3", "Leamae UK-D d13-890"],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 893 },
            }
        );
        state.MergeSpanshSystems(
            Enumerable
                .Range(0, 893)
                .Select(number => new BoxelSystemObservation(top.WithSystemNumber(number), null, null, null, true))
        );

        Assert.Equal("Leamae UK-D d13-1", state.NextSystem);
    }

    [Fact]
    public void DescendingSearchUsesHighestIncompleteSuffixAndPersistsDirection()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState();
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = top,
                    LowMassCode = 'c',
                    StartedOn = DateTimeOffset.Parse(
                        "2026-07-01T00:00:00Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    ),
                    SortDescending = true,
                },
                out _
            )
        );
        state.SetExpectedSystemCount(5);

        Assert.Equal("Praea Euq IL-P c5-4", state.NextSystem);
        Assert.True(state.TryMarkNextSystemEmpty(out string? marked, out _));
        Assert.Equal("Praea Euq IL-P c5-4", marked);
        Assert.Equal("Praea Euq IL-P c5-3", state.NextSystem);

        var restored = new BoxelSearchState(state.CreateSnapshot());

        Assert.True(restored.SortDescending);
        Assert.Equal("Praea Euq IL-P c5-3", restored.NextSystem);
    }

    [Fact]
    public void DeferredSystemsAreSkippedWithoutCountingAsCompleteAndPersist()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 4,
                LowMassCode = 'c',
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 4 },
            }
        );

        Assert.True(state.TrySetSystemDeferred(top.WithSystemNumber(0).Name, true, out _));
        Assert.True(state.TrySetSystemDeferred(top.WithSystemNumber(1).Name, true, out _));

        Assert.Equal(top.WithSystemNumber(2).Name, state.NextSystem);
        Assert.Equal(0, state.CompletedSystemCount);
        Assert.False(state.CurrentSystemsComplete);
        Assert.Equal(
            [top.WithSystemNumber(0).GeneratedName, top.WithSystemNumber(1).GeneratedName],
            state.DeferredSystems.Order(StringComparer.Ordinal)
        );

        var restored = new BoxelSearchState(state.CreateSnapshot());

        Assert.Equal(top.WithSystemNumber(2).Name, restored.NextSystem);
        Assert.Equal(
            state.DeferredSystems.Order(StringComparer.Ordinal),
            restored.DeferredSystems.Order(StringComparer.Ordinal)
        );

        Assert.True(restored.MergeSpanshSystems([Observation(top.WithSystemNumber(0).Name)]));
        Assert.True(restored.TrySetSystemComplete(top.WithSystemNumber(0).Name, true, out _));
        Assert.DoesNotContain(top.WithSystemNumber(0).GeneratedName, restored.DeferredSystems);
        Assert.Equal(1, restored.CompletedSystemCount);
    }

    [Theory]
    [InlineData(false, 3, 0, 1, 2)]
    [InlineData(true, 2, 5, 4, 3)]
    public void StartAtSystemDefersEarlierUnfinishedSystemsInSearchDirection(
        bool descending,
        int startSuffix,
        params int[] expectedDeferredSuffixes
    )
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 6,
                LowMassCode = 'c',
                SortDescending = descending,
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 6 },
            }
        );

        Assert.True(
            state.TryStartAtSystem(top.WithSystemNumber(startSuffix).Name, out int deferredCount, out string? error)
        );

        Assert.Null(error);
        Assert.Equal(expectedDeferredSuffixes.Length, deferredCount);
        Assert.Equal(top.WithSystemNumber(startSuffix).Name, state.NextSystem);
        Assert.Empty(state.DeferredSystems);
        BoxelDeferredRangeSnapshot range = Assert.Single(state.DeferredRanges);
        Assert.Equal(top.Prefix, range.Prefix);
        Assert.Equal(startSuffix, range.StartSystemNumber);
        Assert.Equal(descending, range.SortDescending);
        Assert.All(expectedDeferredSuffixes, suffix => Assert.True(state.IsSystemDeferred(top.Prefix, suffix)));
        Assert.False(state.IsSystemDeferred(top.Prefix, startSuffix));

        var restored = new BoxelSearchState(state.CreateSnapshot());

        Assert.Equal(top.WithSystemNumber(startSuffix).Name, restored.NextSystem);
        Assert.All(expectedDeferredSuffixes, suffix => Assert.True(restored.IsSystemDeferred(top.Prefix, suffix)));
    }

    [Fact]
    public void StartAtSystemUsesCompactBoundaryAndAllowsOneDeferredSystemToReopen()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 100_000,
                LowMassCode = 'c',
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 100_000 },
            }
        );

        Assert.True(state.TryStartAtSystem(top.WithSystemNumber(90_000).Name, out int deferredCount, out _));

        Assert.Equal(90_000, deferredCount);
        Assert.Empty(state.DeferredSystems);
        BoxelDeferredRangeSnapshot range = Assert.Single(state.CreateSnapshot().DeferredRanges);
        Assert.Empty(range.Exceptions);
        Assert.True(state.IsSystemDeferred(top.Prefix, 42_000));

        Assert.True(state.TrySetSystemDeferred(top.WithSystemNumber(42_000).Name, false, out _));

        Assert.False(state.IsSystemDeferred(top.Prefix, 42_000));
        Assert.Equal([42_000], Assert.Single(state.DeferredRanges).Exceptions);
        Assert.Equal(top.WithSystemNumber(42_000).Name, state.NextSystem);
    }

    [Fact]
    public void DeferredRangeWithUpdatedExceptionsRebuildsItsLookup()
    {
        var range = new BoxelDeferredRangeSnapshot
        {
            Prefix = "Praea Euq IL-P c5-",
            StartSystemNumber = 5,
            Exceptions = [1],
        };

        Assert.False(range.Contains(1));
        Assert.True(range.Contains(2));

        BoxelDeferredRangeSnapshot updated = range with { Exceptions = [2] };

        Assert.True(updated.Contains(1));
        Assert.False(updated.Contains(2));
        Assert.Equal([2], updated.Exceptions);
    }

    [Fact]
    public void DeferredBoundaryValidatesActionsAndExcludesHandledSystems()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 6,
                LowMassCode = 'c',
                CompletedSystems = [top.WithSystemNumber(0).GeneratedName],
                EmptySystems = [top.WithSystemNumber(1).GeneratedName],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 6 },
            }
        );

        Assert.False(state.TrySetSystemDeferred(top.WithSystemNumber(8).Name, true, out string? outsideError));
        Assert.Contains("current boxel", outsideError, StringComparison.Ordinal);
        Assert.False(state.TrySetSystemDeferred(top.WithSystemNumber(0).Name, true, out string? handledError));
        Assert.Contains("already complete", handledError, StringComparison.Ordinal);
        Assert.False(state.TryStartAtSystem(top.WithSystemNumber(0).Name, out _, out handledError));
        Assert.Contains("already complete", handledError, StringComparison.Ordinal);

        Assert.True(state.TryStartAtSystem(top.WithSystemNumber(4).Name, out int deferredCount, out _));

        Assert.Equal(2, deferredCount);
        Assert.Equal([0, 1], Assert.Single(state.DeferredRanges).Exceptions);
        Assert.False(state.IsSystemDeferred(top.Prefix, -1));
        Assert.False(state.IsSystemDeferred(top.Prefix, 0));
        Assert.True(state.IsSystemDeferred(top.Prefix, 2));
        Assert.False(state.TrySetSystemDeferred(top.WithSystemNumber(2).Name, true, out string? alreadyDeferredError));
        Assert.Contains("already deferred", alreadyDeferredError, StringComparison.Ordinal);
        Assert.True(state.TrySetSystemDeferred(top.WithSystemNumber(2).Name, false, out _));
        Assert.False(state.TrySetSystemDeferred(top.WithSystemNumber(2).Name, false, out string? notDeferredError));
        Assert.Contains("not deferred", notDeferredError, StringComparison.Ordinal);
        Assert.True(state.TrySetSystemDeferred(top.WithSystemNumber(2).Name, true, out _));

        Assert.True(state.TrySetSystemDeferred(top.WithSystemNumber(5).Name, true, out _));
        Assert.False(state.TrySetSystemDeferred(top.WithSystemNumber(5).Name, true, out _));
        Assert.True(state.TrySetSystemDeferred(top.WithSystemNumber(5).Name, false, out _));

        Assert.True(state.MergeSpanshSystems([Observation(top.WithSystemNumber(3).Name)]));
        Assert.True(state.TrySetSystemComplete(top.WithSystemNumber(3).Name, true, out _));
        Assert.False(state.IsSystemDeferred(top.Prefix, 3));
        Assert.True(state.TrySetSystemComplete(top.WithSystemNumber(3).Name, false, out _));
        Assert.False(state.IsSystemDeferred(top.Prefix, 3));

        Assert.False(state.TryStartAtSystem(top.WithSystemNumber(0).Name, out _, out _));
        Assert.True(state.MergeSpanshSystems([Observation(top.WithSystemNumber(0).Name)]));
        Assert.True(state.TrySetSystemComplete(top.WithSystemNumber(0).Name, false, out _));
        Assert.True(state.TryStartAtSystem(top.WithSystemNumber(0).Name, out int zeroDeferred, out _));
        Assert.Equal(0, zeroDeferred);
        Assert.Empty(state.DeferredRanges);
        Assert.True(state.TryStartAtSystem(top.WithSystemNumber(2).Name, out _, out _));
        Assert.True(state.TrySetSystemEmpty(top.WithSystemNumber(1).Name, false, out _));
        Assert.False(state.IsSystemDeferred(top.Prefix, 1));
    }

    [Fact]
    public void RestoreNormalizesDeferredBoundariesAndExplicitSystems()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 5,
                DeferredSystems =
                [
                    "not a system",
                    top.WithSystemNumber(1).GeneratedName,
                    top.WithSystemNumber(4).GeneratedName,
                ],
                DeferredRanges =
                [
                    new BoxelDeferredRangeSnapshot { Prefix = "not a prefix", StartSystemNumber = 2 },
                    new BoxelDeferredRangeSnapshot { Prefix = top.Prefix, StartSystemNumber = -1 },
                    new BoxelDeferredRangeSnapshot
                    {
                        Prefix = top.Prefix,
                        StartSystemNumber = 3,
                        Exceptions = [-1, 0, 0],
                    },
                ],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 5 },
            }
        );

        BoxelDeferredRangeSnapshot range = Assert.Single(state.DeferredRanges);
        Assert.Equal([0], range.Exceptions);
        Assert.DoesNotContain(top.WithSystemNumber(1).GeneratedName, state.DeferredSystems);
        Assert.Contains(top.WithSystemNumber(4).GeneratedName, state.DeferredSystems);
        Assert.True(state.IsSystemDeferred(top.Prefix, 1));
        Assert.True(state.IsSystemDeferred(top.Prefix, 4));
    }

    [Fact]
    public void FssModeWaitsForAllBodiesEvent()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.FssAllBodies);

        state.Apply(
            Parse(
                """{"timestamp":"2026-07-10T12:00:00Z","event":"FSDJump","StarSystem":"Praea Euq IL-P c5-0","SystemAddress":123,"StarPos":[1,2,3]}"""
            )
        );
        Assert.Equal(0, state.CompletedSystemCount);

        state.Apply(
            Parse(
                """{"timestamp":"2026-07-10T12:05:00Z","event":"FSSAllBodiesFound","SystemName":"Praea Euq IL-P c5-0","SystemAddress":123,"Count":4}"""
            )
        );

        Assert.Equal(1, state.CompletedSystemCount);
        Assert.True(state.CurrentSystemsComplete);
        Assert.Contains("Praea Euq IL-P c5-", state.CreateSnapshot().CompletedPrefixes);
    }

    [Fact]
    public void OlderSpanshBodiesRemainACompletionRuleInFssMode()
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq IL-P c5-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = true,
                CompletionMode = BoxelCompletionMode.FssAllBodies,
                AutoCopy = false,
            },
            out _
        );

        state.MergeSpanshSystems([
            Observation(
                "Praea Euq IL-P c5-0",
                spansh: DateTimeOffset.Parse(
                    "2026-06-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                hasBodies: true
            ),
            Observation(
                "Praea Euq IL-P c5-1",
                spansh: DateTimeOffset.Parse(
                    "2026-06-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                hasBodies: false
            ),
        ]);

        Assert.True(state.Systems.Single(system => system.Boxel.N2 == 0).IsComplete);
        Assert.False(state.Systems.Single(system => system.Boxel.N2 == 1).IsComplete);
    }

    [Fact]
    public void EarlierVisitRuleStillAppliesWhenFullFssIsRequired()
    {
        var startedOn = DateTimeOffset.Parse(
            "2026-07-01T00:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        var state = new BoxelSearchState();
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = BoxelAddress.Parse("Col 359 Sector NR-T c4-0"),
                    LowMassCode = 'c',
                    StartedOn = startedOn,
                    SkipAlreadyVisited = true,
                    CompletionMode = BoxelCompletionMode.FssAllBodies,
                },
                out _
            )
        );

        state.MergeLocalSystems([
            Observation("Col 359 Sector NR-T c4-0", visited: startedOn.AddDays(-1)),
            Observation("Col 359 Sector NR-T c4-1", visited: startedOn.AddDays(1)),
            Observation("Col 359 Sector NR-T c4-2"),
        ]);

        Assert.True(state.Systems.Single(system => system.Boxel.N2 == 0).IsComplete);
        Assert.False(state.Systems.Single(system => system.Boxel.N2 == 1).IsComplete);
        Assert.False(state.Systems.Single(system => system.Boxel.N2 == 2).IsComplete);
    }

    [Fact]
    public void UpdatingRulesRetainsManualEmptyMarkersWithoutFreshObservations()
    {
        var startedOn = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var state = new BoxelSearchState();
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = BoxelAddress.Parse("Col 359 Sector NR-T c4-0"),
                    LowMassCode = 'c',
                    StartedOn = startedOn,
                },
                out _
            )
        );
        state.MergeSpanshSystems([Observation("Col 359 Sector NR-T c4-0", spansh: startedOn.AddDays(-1))]);
        state.SetExpectedSystemCount(3);
        Assert.True(state.TrySetSystemEmpty("Col 359 Sector NR-T c4-0", true, out _));

        Assert.True(
            state.SetCompletionRules(
                new SetBoxelCompletionRules(startedOn.AddDays(1), true, true, BoxelCompletionMode.FssAllBodies)
            )
        );

        Assert.True(state.IsSystemEmpty("Col 359 Sector NR-T c4-0"));
        Assert.False(Assert.Single(state.Systems).IsComplete);
        Assert.Equal("Col 359 Sector NR-T c4-1", state.NextSystem);
    }

    [Fact]
    public void UpdatingRulesDoesNotReuseFullFssFromAnEarlierVisitForANewVisit()
    {
        var startedOn = DateTimeOffset.Parse(
            "2026-07-01T00:00:00Z",
            global::System.Globalization.CultureInfo.InvariantCulture
        );
        var state = new BoxelSearchState();
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = BoxelAddress.Parse("Col 359 Sector NR-T c4-0"),
                    LowMassCode = 'c',
                    StartedOn = startedOn,
                    CompletionMode = BoxelCompletionMode.FssAllBodies,
                },
                out _
            )
        );
        state.MergeLocalSystems([
            Observation("Col 359 Sector NR-T c4-0", visited: startedOn.AddDays(-1)) with
            {
                FssAllBodies = true,
            },
        ]);
        Assert.True(
            state.Apply(
                Parse(
                    """{"timestamp":"2026-07-02T00:00:00Z","event":"FSDJump","StarSystem":"Col 359 Sector NR-T c4-0","SystemAddress":83517084434}"""
                )
            )
        );
        Assert.False(Assert.Single(state.Systems).IsComplete);

        state.SetCompletionRules(new SetBoxelCompletionRules(startedOn, false, true, BoxelCompletionMode.FssAllBodies));

        Assert.False(Assert.Single(state.Systems).IsComplete);
    }

    [Fact]
    public void SkipRulesMatchLegacyDatesAndKnownBodyRequirement()
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq IL-P c5-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = true,
                SkipKnownToSpansh = true,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = false,
            },
            out _
        );

        state.MergeLocalSystems([
            Observation(
                "Praea Euq IL-P c5-0",
                visited: DateTimeOffset.Parse(
                    "2026-06-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                )
            ),
        ]);
        state.MergeSpanshSystems([
            Observation(
                "Praea Euq IL-P c5-1",
                spansh: DateTimeOffset.Parse(
                    "2026-06-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                hasBodies: true
            ),
            Observation(
                "Praea Euq IL-P c5-2",
                spansh: DateTimeOffset.Parse(
                    "2026-06-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                hasBodies: false
            ),
        ]);

        Assert.True(state.Systems.Single(system => system.Boxel.N2 == 0).IsComplete);
        Assert.True(state.Systems.Single(system => system.Boxel.N2 == 1).IsComplete);
        Assert.False(state.Systems.Single(system => system.Boxel.N2 == 2).IsComplete);
    }

    [Fact]
    public void ManualCompletionRequiresKnownSystemAndEmptyBoxelAdvances()
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq RS-U d2-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = true,
            },
            out _
        );

        Assert.False(state.TrySetSystemComplete("Praea Euq IL-P c5-0", true, out string? error));
        Assert.Contains("discovered or visited", error);

        state.SetCurrentEmpty(true);

        Assert.True(state.CurrentIsEmpty);
        Assert.Equal("Praea Euq IL-P c5-", state.NextSystem);
    }

    [Fact]
    public void MarkingNextSystemEmptySkipsOnlyThatSystemAndCanBeRestored()
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq IL-P c5-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = false,
            },
            out _
        );
        state.SetExpectedSystemCount(3);

        Assert.True(state.TryMarkNextSystemEmpty(out string? marked, out string? error));

        Assert.Null(error);
        Assert.Equal("Praea Euq IL-P c5-0", marked);
        string markedSystem = Assert.IsType<string>(marked);
        Assert.Equal("Praea Euq IL-P c5-1", state.NextSystem);
        Assert.Contains("Praea Euq IL-P c5-0", state.EmptySystems);
        Assert.Equal(1, state.CompletedSystemCount);
        Assert.False(state.CurrentIsEmpty);

        var observed = new BoxelSearchState(state.CreateSnapshot());
        Assert.True(observed.MergeSpanshSystems([Observation("Praea Euq IL-P c5-0")]));
        Assert.DoesNotContain("Praea Euq IL-P c5-0", observed.EmptySystems);
        Assert.Equal("Praea Euq IL-P c5-0", observed.NextSystem);

        var restored = new BoxelSearchState(state.CreateSnapshot());
        Assert.Equal("Praea Euq IL-P c5-1", restored.NextSystem);
        Assert.True(restored.TrySetSystemEmpty(markedSystem, false, out error));
        Assert.Null(error);
        Assert.Equal("Praea Euq IL-P c5-0", restored.NextSystem);
    }

    [Fact]
    public void ObservingPersistedEmptySystemReopensCompletedBoxel()
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq IL-P c5-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = false,
            },
            out _
        );

        Assert.True(state.TryMarkNextSystemEmpty(out _, out _));
        Assert.True(state.CurrentSystemsComplete);

        var restored = new BoxelSearchState(state.CreateSnapshot());
        Assert.True(restored.MergeSpanshSystems([Observation("Praea Euq IL-P c5-0")]));

        Assert.Empty(restored.EmptySystems);
        Assert.False(restored.CurrentSystemsComplete);
        Assert.Equal("Praea Euq IL-P c5-0", restored.NextSystem);
    }

    [Fact]
    public void LegacyEmptyIdsAreAppliedAcrossTheWholeSearchTree()
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq RS-U d2-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = true,
            },
            out _
        );
        BoxelAddress firstChild = state.TopBoxel!.Children[0];

        state.ApplyEmptyBoxels([state.TopBoxel.Id, firstChild.Id]);

        Assert.True(state.CurrentIsEmpty);
        Assert.DoesNotContain(state.TopBoxel.Prefix, state.NextSystem);
        state.SetAutoCopy(false);
        Assert.False(state.AutoCopy);
        Assert.Equal(9, state.Boxels.Count);
    }

    [Fact]
    public void HandAuthoredJournalSystemCompletesDecodedBoxel()
    {
        Assert.True(BoxelAddress.TryFromSystemAddress(10477373803, "Sol", out BoxelAddress? sol));
        var state = new BoxelSearchState();
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = sol,
                    LowMassCode = sol!.MassCode,
                    StartedOn = DateTimeOffset.Parse(
                        "2026-07-01T00:00:00Z",
                        global::System.Globalization.CultureInfo.InvariantCulture
                    ),
                    SkipAlreadyVisited = false,
                    SkipKnownToSpansh = false,
                    CompletionMode = BoxelCompletionMode.EnterSystem,
                    AutoCopy = true,
                },
                out string? error
            ),
            error
        );

        bool handled = state.Apply(
            Parse(
                """{"timestamp":"2026-07-24T12:00:00Z","event":"FSDJump","StarSystem":"Sol","SystemAddress":10477373803,"StarPos":[0,0,0]}"""
            )
        );

        Assert.True(handled);
        BoxelSystemState system = Assert.Single(state.Systems);
        Assert.Equal("Sol", system.Boxel.Name);
        Assert.Equal(sol.GeneratedName, system.Boxel.GeneratedName);
        Assert.True(system.IsComplete);
    }

    [Fact]
    public void CompletionAuditUpdatesContainedProgressWithoutChangingCurrent()
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq RS-U d2-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = BoxelCompletionMode.EnterSystem,
                AutoCopy = true,
            },
            out _
        );
        BoxelAddress? current = state.Current;
        BoxelAddress completed = state.TopBoxel!.Children[0];
        BoxelAddress empty = state.TopBoxel.Children[1];

        bool changed = state.ApplyCompletionAudit([
            new BoxelCompletionAuditEntry(completed, 4, true, false),
            new BoxelCompletionAuditEntry(empty, -1, false, true),
            new BoxelCompletionAuditEntry(BoxelAddress.Parse("Wregoe BU-Y b2-0"), 10, true, false),
        ]);

        Assert.True(changed);
        Assert.Equal(current, state.Current);
        Assert.Equal(1, state.CompletedBoxelCount);
        Assert.Contains(completed.Prefix, state.CreateSnapshot().CompletedPrefixes);
        Assert.Contains(empty.Prefix, state.EmptyBoxelPrefixes);
    }

    [Fact]
    public void AuditReportsNewlyRegisteredSectorBoxels()
    {
        BoxelSearchState state = CreateSectorState();
        int version = state.Version;
        BoxelAddress child = state.TopBoxel!.Children[0];

        Assert.True(state.ApplyCompletionAudit([new BoxelCompletionAuditEntry(child, 0, false, false)]));

        Assert.True(state.Version > version);
        Assert.Contains(state.Boxels, boxel => boxel.Prefix == child.Prefix);
    }

    [Fact]
    public void PartialPredictionStaysPartialAfterResumeWithoutPredictor()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.EnterSystem);
        BoxelAddress top = state.TopBoxel!;
        state.ApplyPrediction(
            new BoxelPrediction(
                false,
                [top.WithSystemNumber(2) with { PublicName = "Herschel 36" }, top.WithSystemNumber(7)]
            )
        );
        Assert.True(state.TrySetSystemComplete("Herschel 36", true, out _));

        var resumed = new BoxelSearchState(state.CreateSnapshot());

        Assert.False(resumed.PredictionComplete);
        Assert.Equal(["Herschel 36", top.Prefix + "7"], resumed.Systems.Select(system => system.Boxel.Name));
        Assert.Equal(top.Prefix + "7", resumed.NextSystem);
        Assert.True(resumed.TrySetSystemComplete(top.Prefix + "7", true, out _));
        Assert.False(resumed.CurrentSystemsComplete);
        Assert.Null(resumed.NextSystem);
    }

    [Fact]
    public void ManualTargetSurvivesNavigationWhileAnOutdatedPredictionIsReplaced()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        state.ApplyPrediction(new BoxelPrediction(false, [top.WithSystemNumber(2)]));
        state.SetExpectedSystemCount(35);

        Assert.True(state.TrySetCurrent(top.Children[0], out _));
        Assert.Empty(state.Systems);
        Assert.True(state.TrySetCurrent(top, out _));
        Assert.Equal([2, 34], state.Systems.Select(system => system.Boxel.N2));

        var resumed = new BoxelSearchState(state.CreateSnapshot());
        resumed.ApplyPrediction(new BoxelPrediction(true, [top.WithSystemNumber(3)]));
        Assert.Equal([3, 34], resumed.Systems.Select(system => system.Boxel.N2));
        Assert.Equal(2, resumed.CurrentCount);
    }

    [Fact]
    public void PredictionKeepsLegacyCompletionAndLeavesNewTargetsUnfinished()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var state = new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 3,
                CompletedPrefixes = [top.Prefix],
            }
        );

        state.ApplyPrediction(new BoxelPrediction(true, [top, top.WithSystemNumber(5)]));
        state.MergeSpanshSystems([Observation("Praea Euq IL-P c5-2"), Observation("Praea Euq IL-P c5-6")]);

        Assert.Equal([0, 2], state.Systems.Where(system => system.IsComplete).Select(system => system.Boxel.N2));
        Assert.Equal([top.Prefix + "0", top.Prefix + "1", top.Prefix + "2"], state.CreateSnapshot().CompletedSystems);
        Assert.Equal(top.Prefix + "5", state.NextSystem);
        Assert.False(state.CurrentSystemsComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AuditedPredictionDoesNotCompleteSystemsAddedLater(bool resume)
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress child = state.TopBoxel!.Children[0];
        state.ApplyCompletionAudit([
            new BoxelCompletionAuditEntry(child, 0, true, false)
            {
                Targets = new BoxelTargetSnapshot { Prefix = child.Prefix, Complete = true },
            },
        ]);
        Assert.True(state.GetProgress(child).IsComplete);
        if (resume)
        {
            state = new BoxelSearchState(state.CreateSnapshot());
        }

        Assert.True(state.TrySetCurrent(child, out _));
        state.ApplyPrediction(new BoxelPrediction(true, []));
        state.SetExpectedSystemCount(1);

        Assert.False(Assert.Single(state.Systems).IsComplete);
        Assert.Equal(child.Prefix + "0", state.NextSystem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialPredictionKeepsTheRestOfALegacyCompletion(bool audited)
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress top = sector.TopBoxel!;
        BoxelAddress child = top.Children[0];
        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                CompletedPrefixes = [child.Prefix],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 1, [child.Prefix] = 3 },
            }
        );
        Assert.Equal(3, state.CompletedRanges[child.Prefix]);
        if (audited)
        {
            state.ApplyCompletionAudit([
                new BoxelCompletionAuditEntry(child, 1, false, false)
                {
                    Targets = new BoxelTargetSnapshot
                    {
                        Prefix = child.Prefix,
                        Complete = false,
                        Predicted = [0],
                    },
                },
            ]);
        }
        else
        {
            Assert.True(state.TrySetCurrent(child, out _));
            state.ApplyPrediction(new BoxelPrediction(false, [child.WithSystemNumber(0)]));
        }

        Assert.Equal(1, state.GetProgress(child).CompletedSystemCount);
        var resumed = new BoxelSearchState(state.CreateSnapshot());
        Assert.True(resumed.TrySetCurrent(child, out _));
        resumed.ApplyPrediction(new BoxelPrediction(true, [.. Enumerable.Range(0, 4).Select(child.WithSystemNumber)]));

        Assert.Equal([true, true, true, false], resumed.Systems.Select(system => system.IsComplete));
        Assert.True(resumed.TrySetSystemComplete(child.Prefix + "0", false, out _));
        Assert.Empty(resumed.CompletedRanges);
    }

    [Fact]
    public void ReopeningOneSystemKeepsTheRestOfAnOlderCompletion()
    {
        BoxelSearchState state = CreateLegacyState(systemCount: 3);
        BoxelAddress top = state.TopBoxel!;
        state.ApplyPrediction(new BoxelPrediction(false, [top.WithSystemNumber(0)]));

        Assert.True(state.TrySetSystemComplete(top.Prefix + "0", false, out _));
        state = new BoxelSearchState(state.CreateSnapshot());
        state.ApplyPrediction(new BoxelPrediction(true, [.. Enumerable.Range(0, 3).Select(top.WithSystemNumber)]));

        Assert.Equal([false, true, true], state.Systems.Select(system => system.IsComplete));
    }

    [Fact]
    public void SuffixEnteredAfterAnOlderCompletionIsUnfinished()
    {
        BoxelSearchState state = CreateLegacyState(systemCount: 3);
        BoxelAddress top = state.TopBoxel!;

        state.SetExpectedSystemCount(6);
        Assert.False(state.GetProgress(top).IsComplete);
        state = new BoxelSearchState(state.CreateSnapshot());
        state.ApplyPrediction(new BoxelPrediction(true, [.. Enumerable.Range(0, 3).Select(top.WithSystemNumber)]));

        Assert.Equal([true, true, true, false], state.Systems.Select(system => system.IsComplete));
        Assert.Equal(top.Prefix + "5", state.NextSystem);
    }

    [Fact]
    public void OlderCompletionLeavesEmptyMarkersAndIgnoresADamagedCount()
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        BoxelSearchSnapshot search = CreateLegacyState(systemCount: 2).CreateSnapshot() with { CompletedSystems = [] };

        var marked = new BoxelSearchState(search with { EmptySystems = [top.Prefix + "1"] });
        var damaged = new BoxelSearchState(
            search with
            {
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = int.MaxValue },
            }
        );

        Assert.Equal([top.Prefix + "0"], marked.CreateSnapshot().CompletedSystems);
        Assert.True(marked.CurrentSystemsComplete);
        Assert.Empty(damaged.CreateSnapshot().CompletedSystems);
    }

    [Theory]
    [InlineData(51, new[] { 2, 34, 50 })]
    [InlineData(21, new[] { 2, 20 })]
    public void EnteredSuffixesAddUpUntilTheLastOneIsLowered(int count, int[] expected)
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        state.SetExpectedSystemCount(35);
        state.SetExpectedSystemCount(count);

        state.ApplyPrediction(new BoxelPrediction(false, [top.WithSystemNumber(2)]));

        Assert.Equal(expected, state.Systems.Select(system => system.Boxel.N2));
    }

    [Fact]
    public void VisitWithoutAnAddressKeepsThePredictedOne()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.EnterSystem);
        BoxelAddress target = state.TopBoxel! with { SystemAddress = 42 };
        state.ApplyPrediction(new BoxelPrediction(true, [target]));

        state.MergeLocalSystems([
            Observation(target.GeneratedName) with
            {
                Boxel = target with { SystemAddress = 0, PublicName = "Herschel 36" },
            },
        ]);

        BoxelAddress merged = Assert.Single(state.Systems).Boxel;
        Assert.Equal(42, merged.SystemAddress);
        Assert.Equal("Herschel 36", merged.PublicName);
    }

    [Fact]
    public void AuditRecordsWhatItFoundInABoxelThatWasNotOpened()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress child = state.TopBoxel!.Children[0];
        BoxelAddress[] systems = [child.WithSystemNumber(2), child.WithSystemNumber(7)];
        state = new BoxelSearchState(
            state.CreateSnapshot() with
            {
                EmptySystems = [systems[1].GeneratedName],
                DeferredSystems = [systems[0].GeneratedName],
            }
        );

        state.ApplyCompletionAudit([
            new BoxelCompletionAuditEntry(child, 2, false, false)
            {
                Targets = new BoxelTargetSnapshot
                {
                    Prefix = child.Prefix,
                    Complete = true,
                    Observed = [2, 7],
                },
                CompletedSystems = [systems[0]],
                SeenSystems = systems,
            },
        ]);

        Assert.Equal(1, state.GetProgress(child).CompletedSystemCount);
        Assert.Empty(state.EmptySystems);
        Assert.Empty(state.DeferredSystems);
        Assert.True(state.TrySetCurrent(child, out _));
        Assert.Equal(systems[1].GeneratedName, state.NextSystem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AuditFromObservationsDoesNotCompleteTheGapsBetweenThem(bool resume)
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress child = state.TopBoxel!.Children[0];
        state.ApplyCompletionAudit([
            new BoxelCompletionAuditEntry(child, 3, true, false)
            {
                Targets = new BoxelTargetSnapshot { Prefix = child.Prefix, Observed = [2] },
                CompletedSystems = [child.WithSystemNumber(2)],
            },
        ]);
        Assert.True(state.GetProgress(child).IsComplete);
        if (resume)
        {
            state = new BoxelSearchState(state.CreateSnapshot());
        }

        Assert.Empty(state.CompletedRanges);
        Assert.True(state.TrySetCurrent(child, out _));
        state.ApplyPrediction(new BoxelPrediction(true, [.. Enumerable.Range(0, 3).Select(child.WithSystemNumber)]));

        Assert.Equal([false, false, true], state.Systems.Select(system => system.IsComplete));
        Assert.False(state.GetProgress(child).IsComplete);
    }

    [Fact]
    public void AuditThatOnlyRecordsAnOlderCompletionStillCountsAsAChange()
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress child = sector.TopBoxel!.Children[0];
        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                CompletedPrefixes = [child.Prefix],
                ProgressByPrefix = new Dictionary<string, int> { [child.Prefix] = 3 },
            }
        );
        BoxelCompletionAuditEntry[] entries = [new BoxelCompletionAuditEntry(child, 3, true, false)];
        int version = state.Version;

        Assert.True(state.ApplyCompletionAudit(entries));
        Assert.Equal(version + 1, state.Version);
        Assert.Equal(3, state.CreateSnapshot().CompletedSystems.Count);
        Assert.False(state.ApplyCompletionAudit(entries));
    }

    [Fact]
    public void AuditLeavesFinishedSystemsOutOfADeferredRange()
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress child = sector.TopBoxel!.Children[0];
        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                DeferredRanges =
                [
                    new BoxelDeferredRangeSnapshot
                    {
                        Prefix = child.Prefix,
                        StartSystemNumber = 5,
                        Exceptions = [4],
                    },
                ],
            }
        );

        state.ApplyCompletionAudit([
            new BoxelCompletionAuditEntry(child, 8, false, false)
            {
                CompletedSystems =
                [
                    child.WithSystemNumber(3),
                    child.WithSystemNumber(1),
                    child.WithSystemNumber(4),
                    child.WithSystemNumber(7),
                ],
            },
        ]);

        Assert.Equal([1, 3, 4], Assert.Single(state.DeferredRanges).Exceptions);
    }

    [Fact]
    public void OlderCompletionsShareOneLimit()
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress top = sector.TopBoxel!;
        BoxelAddress[] children = top.Children.Take(3).ToArray();

        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                CompletedPrefixes = [.. children.Select(child => child.Prefix)],
                ProgressByPrefix = new Dictionary<string, int>
                {
                    [children[0].Prefix] = 700_000,
                    [children[1].Prefix] = 600_000,
                    [children[2].Prefix] = 3,
                },
            }
        );

        Assert.Equal(
            new Dictionary<string, int> { [children[1].Prefix] = 600_000, [children[2].Prefix] = 3 },
            state.CompletedRanges
        );

        // An offline audit finds nothing in the boxel that is too large to record.
        BoxelCompletionAuditEntry[] audit = [new BoxelCompletionAuditEntry(children[0], 0, false, false)];
        Assert.False(state.ApplyCompletionAudit(audit));
        Assert.Equal(new BoxelProgress(700_000, 700_000, true, false), state.GetProgress(children[0]));

        Assert.True(state.TrySetCurrent(children[0], out _));
        Assert.True(state.TrySetCurrent(top, out _));
        Assert.True(state.ApplyCompletionAudit(audit));
        Assert.Equal(new BoxelProgress(0, 0, false, false), state.GetProgress(children[0]));
    }

    [Fact]
    public void LoweringTheEnteredSuffixForgetsHigherEmptyMarkers()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        BoxelAddress child = top.Children[0];
        Assert.True(state.TrySetCurrent(child, out _));
        Assert.True(state.TrySetSystemEmpty(child.Prefix + "4", true, out _));
        Assert.True(state.TrySetCurrent(top, out _));
        state.SetExpectedSystemCount(5);
        Assert.True(state.TrySetSystemEmpty(top.Prefix + "4", true, out _));
        Assert.True(state.TrySetSystemEmpty(top.Prefix + "1", true, out _));

        state.SetExpectedSystemCount(2);

        Assert.Equal([child.Prefix + "4", top.Prefix + "1"], state.EmptySystems.Order(StringComparer.Ordinal));
        Assert.Equal(new BoxelProgress(2, 1, false, false), state.GetProgress(top));
    }

    [Fact]
    public void RouteReportsSurviveNavigationWithoutAPrediction()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        BoxelAddress child = top.Children[0];
        Assert.True(state.TrySetCurrent(child, out _));
        state.SetExpectedSystemCount(5);
        foreach (int number in new[] { 7, 2 })
        {
            // Each visit has another route.
            state.MergeRoute([new BoxelSystemObservation(child.WithSystemNumber(number), null, null, null, false)]);
            Assert.True(state.TrySetCurrent(top, out _));
            Assert.True(state.TrySetCurrent(child, out _));
        }

        state.SetExpectedSystemCount(4);

        Assert.Empty(state.Systems);
        Assert.Equal(7, state.CurrentMaximumSystemNumber);
        Assert.Equal(8, state.CurrentCount);
        BoxelTargetSnapshot saved = Assert.Single(
            state.CreateSnapshot().Targets,
            targets => targets.Prefix == child.Prefix
        );
        Assert.Null(saved.Complete);
        Assert.Equal([2, 7], saved.Observed);
        Assert.Equal([3], saved.Entered);
    }

    [Fact]
    public void EnteredSuffixCannotHideAFinishedSystemWithoutARow()
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress top = sector.TopBoxel!;
        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                CompletedSystems = [top.Prefix + "7", top.Children[0].Prefix + "9"],
                CompletedPrefixes = [top.Prefix],
                Targets = [new BoxelTargetSnapshot { Prefix = top.Prefix, Entered = [0] }],
            }
        );
        Assert.Equal(new BoxelProgress(8, 1, false, false), state.GetProgress(top));

        state.SetExpectedSystemCount(5);

        Assert.Equal(7, state.CurrentMaximumSystemNumber);
        Assert.Equal(new BoxelProgress(8, 1, false, false), state.GetProgress(top));
        Assert.True(state.TrySetCurrent(top.Children[0], out _));
        Assert.Equal(new BoxelProgress(10, 1, false, false), state.GetProgress(top.Children[0]));
    }

    [Fact]
    public void AFinishedSystemZeroCountsAsSoonAsItsBoxelIsOpened()
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress child = sector.TopBoxel!.Children[0];
        var state = new BoxelSearchState(sector.CreateSnapshot() with { CompletedSystems = [child.Prefix + "0"] });

        Assert.True(state.TrySetCurrent(child, out _));

        Assert.Equal(new BoxelProgress(1, 1, true, false), state.GetProgress(child));
        Assert.True(state.TrySetCurrent(sector.TopBoxel.Children[1], out _));
        Assert.Equal(0, state.GetProgress(sector.TopBoxel.Children[1]).ExpectedSystemCount);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(false, 2)]
    public void ScreensAndSavedSearchesCountSystemsLikeTheSurvey(bool? predictionComplete, int handled)
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress top = sector.TopBoxel!;
        BoxelAddress child = top.Children[0];
        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                Current = child,
                CompletedSystems = [top.Prefix + "2"],
                EmptySystems = [top.Prefix + "2", top.Prefix + "7", child.Prefix + "9"],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 3, [child.Prefix] = 1 },
                Targets = predictionComplete is null
                    ? []
                    :
                    [
                        new BoxelTargetSnapshot
                        {
                            Prefix = top.Prefix,
                            Complete = predictionComplete,
                            Predicted = [2, 7, 8],
                        },
                    ],
            }
        );

        BoxelSearchSnapshot saved = state.CreateSnapshot();
        BoxelSearchSessionSearchSnapshot screen = BoxelSearchSessionSearchSnapshot.Empty with { Persistence = saved };

        Assert.Equal(new BoxelProgress(3, handled, false, false), state.GetProgress(top));
        Assert.Equal(new BoxelProgress(1, 0, false, false), state.GetProgress(child));
        Assert.Equal(state.GetProgress(top), screen.GetProgress(top));
        Assert.Equal(state.GetProgress(child), screen.GetProgress(child));
        Assert.Equal(handled, state.TotalCompletedSystemCount);
        Assert.Equal((handled, 4), SavedBoxelSearchStore.CalculateProgress(saved));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public void SavedSearchesWithOnlyACurrentCountUseItForTheCurrentBoxel(bool finished, int handled)
    {
        BoxelAddress top = CreateSectorState().TopBoxel!;
        BoxelSearchSnapshot saved = CreateSectorState().CreateSnapshot() with
        {
            Current = top,
            CurrentCount = 3,
            CompletedPrefixes = finished ? [top.Prefix] : [],
            EmptySystems = [top.Prefix + "0", top.Prefix + "5", top.Children[0].Prefix + "0"],
            ProgressByPrefix = new Dictionary<string, int>(),
        };

        Assert.Equal((handled, 3), SavedBoxelSearchStore.CalculateProgress(saved));
    }

    [Fact]
    public void SavedSearchesDoNotCountAnUncountedBoxelOnlyWhileItIsOpen()
    {
        BoxelAddress top = CreateSectorState().TopBoxel!;
        BoxelAddress first = top.Children[0];
        BoxelAddress second = top.Children[1];
        BoxelSearchSnapshot saved = CreateSectorState().CreateSnapshot() with
        {
            Current = first,
            CurrentCount = 1,
            CompletedPrefixes = [top.Prefix, first.Prefix],
            EmptySystems = [first.Prefix + "0"],
            ProgressByPrefix = new Dictionary<string, int>
            {
                [top.Prefix] = 0,
                [first.Prefix] = 0,
                [second.Prefix] = 0,
            },
        };

        Assert.Equal((0, 1), SavedBoxelSearchStore.CalculateProgress(saved));
        Assert.Equal((0, 1), SavedBoxelSearchStore.CalculateProgress(saved with { Current = second }));
    }

    [Fact]
    public void EmptyMarkersBeyondTheLastSystemDoNotCompleteABoxel()
    {
        BoxelSearchState sector = CreateSectorState();
        BoxelAddress top = sector.TopBoxel!;

        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                CompletedSystems = [top.Prefix + "2"],
                EmptySystems = [top.Prefix + "1", top.Prefix + "3"],
            }
        );

        Assert.Equal(new BoxelProgress(3, 2, false, false), state.GetProgress(top));
        Assert.Equal(2, state.TotalCompletedSystemCount);
        Assert.True(state.TrySetCurrent(top.Children[0], out _));
        Assert.Equal(new BoxelProgress(3, 2, false, false), state.GetProgress(top));
        Assert.Equal(2, state.TotalCompletedSystemCount);
        Assert.True(state.TrySetCurrent(top, out _));
        Assert.Equal(top.GeneratedName, state.NextSystem);
        Assert.True(state.TrySetSystemEmpty(top.GeneratedName, true, out _));
        Assert.Equal(new BoxelProgress(3, 3, true, false), state.GetProgress(top));
    }

    [Fact]
    public void EmptyMarkersOfASparsePredictionCountTowardTheSurveyTotal()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        state.ApplyPrediction(new BoxelPrediction(true, [top.WithSystemNumber(2), top.WithSystemNumber(7)]));

        Assert.True(state.TrySetSystemEmpty(top.Prefix + "7", true, out _));

        Assert.Equal(new BoxelProgress(2, 1, false, false), state.GetProgress(top));
        Assert.Equal(1, state.TotalCompletedSystemCount);
        Assert.True(state.TrySetCurrent(top.Children[0], out _));
        Assert.Equal(new BoxelProgress(2, 1, false, false), state.GetProgress(top));
        Assert.Equal(1, state.TotalCompletedSystemCount);
    }

    [Fact]
    public void ImpossibleSystemNumbersInASaveAreIgnored()
    {
        BoxelSearchState sector = CreateSectorState();
        string prefix = sector.TopBoxel!.Prefix;

        var state = new BoxelSearchState(
            sector.CreateSnapshot() with
            {
                CompletedSystems = [prefix + "1000000", prefix + "2"],
                EmptySystems = [prefix + "1000000000", prefix + "1"],
            }
        );

        Assert.Equal(3, state.CurrentCount);
        Assert.Equal([prefix + "2"], state.CreateSnapshot().CompletedSystems);
        Assert.Equal([prefix + "1"], state.CreateSnapshot().EmptySystems);
    }

    [Fact]
    public void ARecordWithoutAnAddressKeepsTheOneThatARouteReported()
    {
        const long address = 684107179361;
        var top = BoxelAddress.Parse("Col 173 Sector JX-K b24-0");
        var state = new BoxelSearchState();
        Assert.True(state.TryActivate(new BoxelSearchActivationRequest { TopBoxel = top, LowMassCode = 'a' }, out _));
        state.MergeRoute([new BoxelSystemObservation(top with { SystemAddress = address }, null, null, null, false)]);
        Assert.True(state.TrySetCurrent(top.Children[0], out _));
        Assert.True(state.TrySetCurrent(top, out _));

        state.MergeLocalSystems([new BoxelSystemObservation(top, null, null, null, false)]);

        Assert.Equal(address, state.CreateSnapshot().Targets.Single(saved => saved.Prefix == top.Prefix).Address);
    }

    [Fact]
    public void LoweringTheEnteredSuffixAlsoLowersTheProgress()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        state.SetExpectedSystemCount(5);
        state.SetExpectedSystemCount(1);

        Assert.Equal(new BoxelProgress(1, 0, false, false), state.GetProgress(top));
        Assert.True(state.TrySetSystemEmpty(top.GeneratedName, true, out _));

        Assert.Equal(new BoxelProgress(1, 1, true, false), state.GetProgress(top));
    }

    [Fact]
    public void LoweringTheEnteredSuffixKeepsReportedSystems()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress child = state.TopBoxel!.Children[0];
        state.ApplyCompletionAudit([
            new BoxelCompletionAuditEntry(child, 8, false, false)
            {
                Targets = new BoxelTargetSnapshot { Prefix = child.Prefix, Observed = [2, 7] },
            },
        ]);
        Assert.True(state.TrySetCurrent(child, out _));

        state.SetExpectedSystemCount(35);
        state.SetExpectedSystemCount(5);

        Assert.Equal(8, state.CurrentCount);
        state.ApplyPrediction(new BoxelPrediction(false, [child.WithSystemNumber(2)]));
        Assert.Equal([2, 4, 7], state.Systems.Select(system => system.Boxel.N2));
    }

    [Fact]
    public void AuditSkipsBoxelsOpenedAfterItStarted()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        int requestVersion = state.Version;
        BoxelCompletionAuditEntry[] entries =
        [
            .. top.Children.Take(2).Select(child => new BoxelCompletionAuditEntry(child, 1, true, false)),
        ];
        Assert.True(state.TrySetCurrent(top.Children[0], out _));
        state.ApplyPrediction(new BoxelPrediction(true, [top.Children[0]]));
        state.SetExpectedSystemCount(35);
        Assert.True(state.TrySetCurrent(top, out _));

        state.ApplyCompletionAudit(entries, requestVersion);

        Assert.Equal(new BoxelProgress(2, 0, false, false), state.GetProgress(top.Children[0]));
        Assert.True(state.GetProgress(top.Children[1]).IsComplete);
        Assert.Equal(
            [34],
            state.CreateSnapshot().Targets.First(saved => saved.Prefix == top.Children[0].Prefix).Observed
        );
    }

    [Fact]
    public void AuditedTargetsCanBeOpenedWithoutAPredictor()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress child = state.TopBoxel!.Children[0];
        state.ApplyCompletionAudit([
            new BoxelCompletionAuditEntry(child, 2, false, false)
            {
                Targets = new BoxelTargetSnapshot
                {
                    Prefix = child.Prefix,
                    Complete = false,
                    Predicted = [2, 7],
                },
            },
        ]);

        var resumed = new BoxelSearchState(state.CreateSnapshot());
        Assert.True(resumed.TrySetCurrent(child, out _));

        Assert.False(resumed.PredictionComplete);
        Assert.Equal([2, 7], resumed.Systems.Select(system => system.Boxel.N2));
        Assert.Equal(child.Prefix + "2", resumed.NextSystem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnteredSuffixSurvivesAPredictionThatArrivesLater(bool resume)
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        state.SetExpectedSystemCount(35);
        Assert.Null(state.PredictionComplete);
        Assert.Equal(35, state.CurrentCount);
        Assert.Equal(top.Prefix + "0", state.NextSystem);
        if (resume)
        {
            state = new BoxelSearchState(state.CreateSnapshot());
            Assert.Null(state.PredictionComplete);
        }

        state.ApplyPrediction(new BoxelPrediction(false, [top.WithSystemNumber(2), top.WithSystemNumber(34)]));
        state.ApplyPrediction(new BoxelPrediction(false, [top.WithSystemNumber(2)]));

        Assert.Equal([2, 34], state.Systems.Select(system => system.Boxel.N2));
        Assert.Equal([34], Assert.Single(state.CreateSnapshot().Targets).Observed);
    }

    [Fact]
    public void GapsMarkedBeforeAPredictionDoNotCountAsProgress()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        state.SetExpectedSystemCount(2);
        Assert.True(state.TrySetSystemEmpty(top.Prefix + "0", true, out _));
        Assert.True(state.TrySetSystemEmpty(top.Prefix + "1", true, out _));
        Assert.Equal(2, state.GetProgress(top).CompletedSystemCount);

        var predicted = new BoxelSearchState(
            state.CreateSnapshot() with
            {
                Targets =
                [
                    new BoxelTargetSnapshot
                    {
                        Prefix = top.Prefix,
                        Complete = true,
                        Predicted = [2, 7],
                    },
                ],
                CompletedPrefixes = [],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 2 },
            }
        );

        foreach (BoxelAddress current in new[] { top, top.Children[0], top })
        {
            Assert.True(predicted.TrySetCurrent(current, out _));
            Assert.Equal(0, predicted.GetProgress(top).CompletedSystemCount);
            Assert.Equal(0, predicted.TotalCompletedSystemCount);
        }

        Assert.True(predicted.TrySetSystemEmpty(top.Prefix + "7", true, out _));
        BoxelSearchSnapshot saved = predicted.CreateSnapshot();
        Assert.True(predicted.TrySetCurrent(top.Children[0], out _));
        Assert.Equal(1, predicted.GetProgress(top).CompletedSystemCount);
        Assert.Equal(1, predicted.TotalCompletedSystemCount);
        Assert.Equal((1, 2), SavedBoxelSearchStore.CalculateProgress(saved));
        BoxelSearchSessionSearchSnapshot session = BoxelSearchSessionSearchSnapshot.Empty with { Persistence = saved };
        Assert.Equal(1, session.GetProgress(top).CompletedSystemCount);
    }

    [Fact]
    public void ResumedNamedSectorTargetsStillMatchVisitsByAddress()
    {
        const long address = 684107179361;
        long next = address + (1L << BoxelAddress.GetSystemNumberShift('b'));
        var top = BoxelAddress.Parse("Col 173 Sector JX-K b24-0");
        Assert.Equal(0, top.WithSystemNumber(1).SystemAddress);
        Assert.True(BoxelAddress.TryFromSystemAddress(next, null, out BoxelAddress? reported));
        var state = new BoxelSearchState();
        Assert.True(state.TryActivate(new BoxelSearchActivationRequest { TopBoxel = top, LowMassCode = 'b' }, out _));
        state.ApplyPrediction(
            new BoxelPrediction(true, [top with { N2 = 1, SystemAddress = next }, top with { N2 = 3 }])
        );

        var resumed = new BoxelSearchState(state.CreateSnapshot());
        Assert.Equal(address, Assert.Single(resumed.CreateSnapshot().Targets).Address);
        Assert.True(
            resumed.Apply(
                Parse(
                    $$"""{"timestamp":"2026-12-01T00:00:00Z","event":"FSDJump","StarSystem":"{{reported!.GeneratedName}}","SystemAddress":{{next}}}"""
                )
            )
        );

        Assert.Equal(top.Prefix + "3", resumed.NextSystem);
    }

    [Theory]
    [InlineData("Trifid Sector IR-W d1-52")]
    [InlineData(null)]
    public void NewPredictionReplacesASavedPredictedName(string? name)
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress target = state.TopBoxel!.WithSystemNumber(2);
        state.ApplyPrediction(new BoxelPrediction(true, [target with { PublicName = "Herschel 36" }]));

        var resumed = new BoxelSearchState(state.CreateSnapshot());
        resumed.ApplyPrediction(new BoxelPrediction(true, [target with { PublicName = name }]));

        Assert.Equal(name ?? target.GeneratedName, resumed.NextSystem);
    }

    [Fact]
    public void FinishedSingleBoxelPredictionOffersNothingMoreToCopy()
    {
        BoxelSearchState state = CreateActiveState(BoxelCompletionMode.EnterSystem);
        BoxelAddress top = state.TopBoxel!;
        state.ApplyPrediction(new BoxelPrediction(true, [top]));

        Assert.True(state.TrySetSystemComplete(top.GeneratedName, true, out _));

        Assert.True(state.CurrentSystemsComplete);
        Assert.Null(state.NextSystem);
    }

    [Fact]
    public void NewEmptyMarkerRemovesThePrediction()
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;
        state.ApplyPrediction(new BoxelPrediction(true, [top]));

        state.ApplyEmptyBoxels([top.Id]);

        Assert.True(state.CurrentIsEmpty);
        Assert.Empty(state.Systems);
        Assert.Empty(state.CreateSnapshot().Targets);
        Assert.Equal(top.Children[0].Prefix, state.NextSystem);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinishedPredictionOffersTheNextBoxelOnlyWhenComplete(bool complete)
    {
        BoxelSearchState state = CreateSectorState();
        BoxelAddress top = state.TopBoxel!;

        state.ApplyPrediction(new BoxelPrediction(complete, [top]));
        Assert.True(state.TrySetSystemComplete(top.GeneratedName, true, out _));

        Assert.Equal(complete ? top.Children[0].Prefix : null, state.NextSystem);
    }

    [Fact]
    public void JournalCompletesPredictedSystemReportedUnderItsNamedSector()
    {
        const string name = "Col 173 Sector JX-K b24-0";
        const long address = 684107179361;
        Assert.True(BoxelAddress.TryFromSystemAddress(address, null, out BoxelAddress? target));
        var state = new BoxelSearchState();
        Assert.True(
            state.TryActivate(new BoxelSearchActivationRequest { TopBoxel = target, LowMassCode = 'b' }, out _)
        );
        JournalEventEnvelope jump = Parse(
            $$"""{"timestamp":"2026-12-01T00:00:00Z","event":"FSDJump","StarSystem":"{{name}}","SystemAddress":{{address}}}"""
        );
        Assert.False(state.Apply(jump));
        state.ApplyPrediction(new BoxelPrediction(true, [target! with { PublicName = name }]));
        Assert.Equal(name, state.NextSystem);

        Assert.True(state.Apply(jump));

        BoxelSystemState system = Assert.Single(state.Systems);
        Assert.True(system.IsComplete);
        Assert.Equal(name, system.Boxel.Name);
        Assert.Equal([target.GeneratedName], state.CreateSnapshot().CompletedSystems);
        Assert.True(state.CurrentSystemsComplete);
    }

    /// <summary>Loads a boxel that an older save completed without recording its systems.</summary>
    private static BoxelSearchState CreateLegacyState(int systemCount)
    {
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        return new BoxelSearchState(
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CompletedPrefixes = [top.Prefix],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = systemCount },
            }
        );
    }

    private static BoxelSearchState CreateSectorState()
    {
        var state = new BoxelSearchState();
        Assert.True(
            state.TryActivate(
                new BoxelSearchActivationRequest
                {
                    TopBoxel = BoxelAddress.Parse("Dryio Flyuae AA-A h0"),
                    LowMassCode = 'g',
                },
                out string? error
            ),
            error
        );
        return state;
    }

    private static BoxelSearchState CreateActiveState(BoxelCompletionMode mode)
    {
        var state = new BoxelSearchState();
        state.TryActivate(
            new BoxelSearchActivationRequest
            {
                TopBoxel = BoxelAddress.Parse("Praea Euq IL-P c5-0"),
                LowMassCode = 'c',
                StartedOn = DateTimeOffset.Parse(
                    "2026-07-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                SkipAlreadyVisited = false,
                SkipKnownToSpansh = false,
                CompletionMode = mode,
                AutoCopy = true,
            },
            out _
        );
        return state;
    }

    private static BoxelSystemObservation Observation(
        string name,
        DateTimeOffset? visited = null,
        DateTimeOffset? spansh = null,
        bool hasBodies = true
    )
    {
        return new BoxelSystemObservation(BoxelAddress.Parse(name), null, visited, spansh, hasBodies);
    }

    private static JournalEventEnvelope Parse(string json)
    {
        Assert.True(
            JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? journalEvent, out string? error),
            error
        );
        return Assert.IsType<JournalEventEnvelope>(journalEvent);
    }
}
