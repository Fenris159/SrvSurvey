using System.Text.Json;
using System.Text.Json.Nodes;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class SavedBoxelSearchStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "SrvSurvey-SavedBoxelSearchStoreTests-" + Guid.NewGuid().ToString("N")
    );

    [Fact]
    public async Task CreateUpdateListLoadAndDeletePreserveFullProgress()
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        var initial = new BoxelSearchSnapshot
        {
            Active = true,
            TopBoxel = top,
            Current = top,
            CurrentCount = 3,
            LowMassCode = 'c',
            SortDescending = true,
            CompletedSystems = ["Praea Euq IL-P c5-0"],
            EmptySystems = ["Praea Euq IL-P c5-2"],
            DeferredSystems = ["Praea Euq IL-P c5-1"],
            DeferredRanges =
            [
                new BoxelDeferredRangeSnapshot
                {
                    Prefix = top.Prefix,
                    StartSystemNumber = 1,
                    Exceptions = [0],
                },
            ],
            Targets =
            [
                new BoxelTargetSnapshot
                {
                    Prefix = top.Prefix,
                    Predicted = [2, 7],
                    Observed = [34],
                    Entered = [40],
                    Names = new Dictionary<int, string> { [2] = "Herschel 36" },
                    Complete = true,
                    Address = 684107179361,
                },
            ],
            ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 3 },
        };

        SavedBoxelSearchDocument created = await store.CreateAsync("F123", "My boxel search", "Initial notes", initial);
        SavedBoxelSearchDocument renamed = await store.RenameAsync("F123", created.FileName, "Return later");
        SavedBoxelSearchDocument noted = await store.SaveNotesAsync("F123", created.FileName, "Updated notes");
        SavedBoxelSearchDocument favorite = await store.SetFavoriteAsync("F123", created.FileName, true);
        SavedBoxelSearchDocument updated = await store.SaveProgressAsync(
            "F123",
            created.FileName,
            initial with
            {
                CompletedSystems = ["Praea Euq IL-P c5-0", "Praea Euq IL-P c5-3"],
            }
        );

        IReadOnlyList<SavedBoxelSearchCatalogEntry> entries = await store.ListAsync("F123");
        SavedBoxelSearchDocument loaded = await store.LoadAsync("F123", created.FileName);

        Assert.Equal("Return later", renamed.Name);
        Assert.Equal("Updated notes", noted.Notes);
        Assert.True(favorite.IsFavorite);
        Assert.Equal(2, updated.Search.CompletedSystems.Count);
        Assert.Equal(["Praea Euq IL-P c5-2"], updated.Search.EmptySystems);
        SavedBoxelSearchCatalogEntry entry = Assert.Single(entries);
        Assert.Equal("Return later", entry.Name);
        Assert.Equal("Updated notes", entry.Notes);
        Assert.True(entry.IsFavorite);
        // Only system 2 is both handled and one of the predicted boxel's systems.
        Assert.Equal(1, entry.CompletedSystems);
        Assert.Equal(3, entry.TotalSystems);
        Assert.False(entry.HasUncountedBoxels);
        Assert.Equal(top.Prefix, entry.TopBoxelPrefix);
        Assert.Equal('c', entry.LowMassCode);
        Assert.Contains(top.Prefix, entry.Prefixes);
        Assert.Equal(created.CreatedAt, loaded.CreatedAt);
        Assert.Equal(["Praea Euq IL-P c5-2"], loaded.Search.EmptySystems);
        Assert.Equal(["Praea Euq IL-P c5-1"], loaded.Search.DeferredSystems);
        BoxelDeferredRangeSnapshot deferredRange = Assert.Single(loaded.Search.DeferredRanges);
        Assert.Equal(top.Prefix, deferredRange.Prefix);
        Assert.Equal(1, deferredRange.StartSystemNumber);
        Assert.Equal([0], deferredRange.Exceptions);
        BoxelTargetSnapshot targets = Assert.Single(loaded.Search.Targets);
        Assert.Equal(top.Prefix, targets.Prefix);
        Assert.True(targets.Complete);
        Assert.Equal([2, 7], targets.Predicted);
        Assert.Equal([40], targets.Entered);
        Assert.Equal([34], targets.Observed);
        Assert.Equal("Herschel 36", targets.Names[2]);
        Assert.Equal(684107179361, targets.Address);
        Assert.Equal(created.FileName, loaded.Search.SavedSearchFileName);
        Assert.True(loaded.Search.SortDescending);

        string trashPath = await store.DeleteAsync("F123", created.FileName);

        Assert.False(File.Exists(created.FilePath));
        Assert.True(File.Exists(trashPath));
        Assert.Empty(await store.ListAsync("F123"));
    }

    [Fact]
    public async Task SectorSearchReportsBoxelsThatWereNeverOpened()
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Dryio Flyuae AA-A h0");
        await store.CreateAsync(
            "F123",
            "Sector",
            null,
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = 492,
                LowMassCode = 'g',
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 492 },
            }
        );

        Assert.True(Assert.Single(await store.ListAsync("F123")).HasUncountedBoxels);
    }

    [Theory]
    [InlineData(2, false, true)]
    [InlineData(2, true, false)]
    [InlineData(2, null, false)]
    [InlineData(0, true, false)]
    [InlineData(0, null, true)]
    [InlineData(-1, null, false)]
    public async Task PredictionDecidesWhetherASystemCountIsFinal(int count, bool? complete, bool hasUncountedBoxels)
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Dryio Flyuae AA-A h0");
        await store.CreateAsync(
            "F123",
            "Sector",
            null,
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
                CurrentCount = count,
                LowMassCode = 'h',
                Targets = [new BoxelTargetSnapshot { Prefix = top.Prefix, Complete = complete }],
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = count },
            }
        );

        Assert.Equal(hasUncountedBoxels, Assert.Single(await store.ListAsync("F123")).HasUncountedBoxels);
    }

    [Theory]
    [InlineData("z")]
    [InlineData("7")]
    [InlineData("")]
    public async Task InvalidLowMassCodeDoesNotHideTheLibrary(string lowMassCode)
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Dryio Flyuae AA-A h0");
        var search = new BoxelSearchSnapshot
        {
            TopBoxel = top,
            Current = top,
            CurrentCount = 2,
            LowMassCode = 'g',
            ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 2 },
        };
        await store.CreateAsync("F123", "Valid", null, search);
        SavedBoxelSearchDocument damaged = await store.CreateAsync("F123", "Damaged", null, search);
        string json = await File.ReadAllTextAsync(damaged.FilePath);
        await File.WriteAllTextAsync(
            damaged.FilePath,
            json.Replace("\"lowMassCode\": \"g\"", $"\"lowMassCode\": \"{lowMassCode}\"", StringComparison.Ordinal)
        );

        IReadOnlyList<SavedBoxelSearchCatalogEntry> entries = await store.ListAsync("F123");

        Assert.Equal(['c', 'g'], entries.OrderBy(entry => entry.Name).Select(entry => entry.LowMassCode));
    }

    [Theory]
    [InlineData(new int[0], "")]
    [InlineData(new[] { 7 }, "7")]
    [InlineData(new[] { 0, 1, 2, 4, 6, 7 }, "0-2,4,6-7")]
    public async Task SystemNumbersAreStoredAsRanges(int[] numbers, string stored)
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        SavedBoxelSearchDocument created = await store.CreateAsync(
            "F123",
            "Ranges",
            null,
            new BoxelSearchSnapshot
            {
                TopBoxel = top,
                Current = top,
                Targets = [new BoxelTargetSnapshot { Prefix = top.Prefix, Predicted = numbers }],
            }
        );

        JsonNode root = JsonNode.Parse(await File.ReadAllTextAsync(created.FilePath))!;
        SavedBoxelSearchDocument loaded = await store.LoadAsync("F123", created.FileName);

        Assert.Equal(stored, root["search"]!["targets"]![0]!["predicted"]!.GetValue<string>());
        Assert.Equal(numbers, Assert.Single(loaded.Search.Targets).Predicted);
        Assert.Null(loaded.Search.Targets[0].Complete);
    }

    [Fact]
    public async Task DamagedEntriesDoNotDiscardOtherBoxels()
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        SavedBoxelSearchDocument created = await store.CreateAsync(
            "F123",
            "Damaged",
            null,
            new BoxelSearchSnapshot
            {
                Active = true,
                TopBoxel = top,
                Current = top,
            }
        );
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(created.FilePath))!.AsObject();
        JsonObject search = root["search"]!.AsObject();
        search["targets"] = JsonNode.Parse(
            $$"""[null, {"prefix": "x", "observed": "none"}, 5, {"prefix": "{{top.Prefix}}", "predicted": [7, 2, 7], "observed": "34"}]"""
        );
        await File.WriteAllTextAsync(created.FilePath, root.ToJsonString());

        SavedBoxelSearchDocument loaded = await store.LoadAsync("F123", created.FileName);

        BoxelTargetSnapshot targets = Assert.Single(loaded.Search.Targets);
        Assert.Equal([34], targets.Observed);
        // Early test builds stored plain arrays.
        Assert.Equal([2, 7], targets.Predicted);
    }

    [Theory]
    [InlineData(SystemNumberListConverter.MaximumCount, true)]
    [InlineData(SystemNumberListConverter.MaximumCount + 1, false)]
    public void ListsFromTestBuildsHaveTheSameLimitAsRanges(int count, bool isRead)
    {
        string json = $$"""{"predicted":[{{string.Join(',', Enumerable.Repeat(1, count))}}]}""";
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        if (isRead)
        {
            Assert.Equal([1], JsonSerializer.Deserialize<BoxelTargetSnapshot>(json, options)?.Predicted);
        }
        else
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BoxelTargetSnapshot>(json, options));
        }
    }

    [Theory]
    [InlineData("""[{"observed": "none"}]""")]
    [InlineData("""[{"names": null}]""")]
    [InlineData("""[null]""")]
    [InlineData("""{"prefix": "x"}""")]
    [InlineData("""[{"predicted": [1, -4]}]""")]
    [InlineData("""[{"predicted": ["1"]}]""")]
    [InlineData("""[{"predicted": 1}]""")]
    [InlineData("""[{"predicted": "0-599999,0-599999"}]""")]
    [InlineData("""[{"predicted": "5-2"}]""")]
    [InlineData("""[{"predicted": "0-2147483647"}]""")]
    [InlineData("""[{"predicted": "1,-4"}]""")]
    [InlineData("""[{"entered": "2147483646"}]""")]
    [InlineData("""[{"entered": [1000000]}]""")]
    public async Task DamagedTargetsDoNotHideTheSearch(string targets)
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        SavedBoxelSearchDocument created = await store.CreateAsync(
            "F123",
            "Damaged",
            null,
            new BoxelSearchSnapshot { TopBoxel = top, Current = top }
        );
        string json = await File.ReadAllTextAsync(created.FilePath);
        await File.WriteAllTextAsync(
            created.FilePath,
            json.Replace("\"targets\": []", "\"targets\": " + targets, StringComparison.Ordinal)
        );
        Assert.NotEqual(json, await File.ReadAllTextAsync(created.FilePath));

        SavedBoxelSearchDocument loaded = await store.LoadAsync("F123", created.FileName);

        Assert.Empty(loaded.Search.Targets);
        Assert.Equal(top.Prefix, loaded.Search.TopBoxel?.Prefix);
    }

    [Fact]
    public async Task ListIgnoresDamagedEntryWithoutHidingValidSearches()
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        SavedBoxelSearchDocument created = await store.CreateAsync(
            "F123",
            "Valid",
            null,
            new BoxelSearchSnapshot
            {
                TopBoxel = top,
                Current = top,
                CurrentCount = 1,
                ProgressByPrefix = new Dictionary<string, int> { [top.Prefix] = 1 },
            }
        );
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(created.FilePath)!, "broken.json"), "not json");

        SavedBoxelSearchCatalogEntry entry = Assert.Single(await store.ListAsync("F123"));

        Assert.Equal("Valid", entry.Name);
    }

    [Fact]
    public async Task LoadFallsBackToTopBoxelWhenCurrentIsOutsideSearch()
    {
        var store = new SavedBoxelSearchStore(temporaryDirectory);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        SavedBoxelSearchDocument created = await store.CreateAsync(
            "F123",
            "Corrupted current",
            null,
            new BoxelSearchSnapshot
            {
                TopBoxel = top,
                Current = top,
                CurrentCount = 1,
            }
        );
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(created.FilePath))!.AsObject();
        root["search"]!["currentBoxel"] = "Sol";
        await File.WriteAllTextAsync(created.FilePath, root.ToJsonString());

        SavedBoxelSearchDocument loaded = await store.LoadAsync("F123", created.FileName);

        Assert.Equal(top.Prefix, loaded.Search.Current?.Prefix);
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }
}
