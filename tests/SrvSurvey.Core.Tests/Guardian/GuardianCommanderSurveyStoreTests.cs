using System.Text.Json.Nodes;
using SrvSurvey.Core.Guardian;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Guardian;

public sealed class GuardianCommanderSurveyStoreTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-guardian-survey-store-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public async Task UncataloguedRuinsKeepTheirIdentityAfterSaveAndReload()
    {
        var store = new GuardianCommanderSurveyStore(temporaryDirectory);
        GuardianCommanderSiteSurvey survey = CreateSurvey() with
        {
            Name = "$ancient:#index=1;",
            SiteType = "Unknown",
            Survey = new GuardianSurveyData { SiteType = "Unknown" },
        };

        string path = await store.SaveAsync("F123", true, survey);
        Assert.Equal("Synuefe XR-H d11-102 1 b-ruins-1.json", Path.GetFileName(path));
        GuardianCommanderDataReadResult loaded = await new GuardianCommanderDataReader(temporaryDirectory).ReadAsync(
            "F123",
            true
        );
        var visits = GuardianSiteVisitCatalog.Merge(
            new GuardianSiteCatalog([]),
            loaded,
            new GuardianPublishedSiteCatalog([]),
            new GuardianSurveyCompletionCalculator(GuardianSiteTemplateCatalog.LoadEmbedded())
        );
        Assert.Equal(GuardianSiteKind.Ruins, Assert.Single(visits.Visits).Reference.Kind);
    }

    [Fact]
    public async Task SaveRoundTripsCompactLegacyContractAndUnknownFields()
    {
        var store = new GuardianCommanderSurveyStore(temporaryDirectory);
        GuardianCommanderSiteSurvey survey = CreateSurvey();
        string path = store.GetSurveyPath("F123", true, survey.BodyName, survey.Index, isRuins: true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "futureSurveyOption":{"enabled":true},
              "location":{"lat":0,"long":0,"futureCoordinate":8},
              "poiStatus":{"old":"present"},
              "confirmedPOI":{"older":true},
              "components":[
                "future-format",
                "c1,unknown,unknown,unknown",
                "future,quantum"
              ]
            }
            """
        );

        string savedPath = await store.SaveAsync("F123", true, survey);

        Assert.Equal(path, savedPath);
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.True(root["futureSurveyOption"]!["enabled"]!.GetValue<bool>());
        Assert.Equal(8, root["location"]!["futureCoordinate"]!.GetValue<int>());
        Assert.Null(root["poiStatus"]);
        Assert.Null(root["confirmedPOI"]);
        Assert.Equal("p1,t1", root["poiPresent"]!.GetValue<string>());
        Assert.Equal("p2", root["poiAbsent"]!.GetValue<string>());
        Assert.Equal("p3", root["poiEmpty"]!.GetValue<string>());
        Assert.Equal("ACD", root["obeliskGroups"]!.GetValue<string>());
        Assert.Equal("A08!-ca,ca-H9-", root["activeObelisks"]![0]!.GetValue<string>());
        Assert.Equal("brokeObelisk", root["rawPoi"]![0]!["type"]!.GetValue<string>());
        Assert.Equal(
            ["future-format", "c1,cell,conduit,tech", "future,quantum", "d1,tech"],
            root["components"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray()
        );

        GuardianCommanderDataReadResult loaded = await new GuardianCommanderDataReader(temporaryDirectory).ReadAsync(
            "F123",
            true
        );
        GuardianCommanderSiteSurvey roundTrip = Assert.Single(loaded.Surveys);
        Assert.Empty(loaded.Errors);
        Assert.Equal(survey.Name, roundTrip.Name);
        Assert.Equal(7, roundTrip.LocalSiteId);
        Assert.Equal("1 b", roundTrip.CatalogBodyName);
        Assert.Equal(new GalacticCoordinate(10, 20, 30), roundTrip.StarPosition);
        Assert.Equal(1234.5, roundTrip.DistanceToArrivalLs);
        Assert.Equal(new GuardianMapPoint(12.5, -7.25), roundTrip.MapMarkerOffset);
        Assert.Equal(survey.Survey.Location, roundTrip.Survey.Location);
        Assert.Equal(GuardianPoiStatus.Present, roundTrip.Survey.PoiStatuses["p1"]);
        Assert.Equal(45, roundTrip.Survey.RelicHeadings["t1"]);
        Assert.Equal(GuardianComponentMaterial.Conduit, roundTrip.Survey.ComponentMaterials["c1"].GetItem(1));
        Assert.Equal(GuardianComponentMaterial.Tech, roundTrip.Survey.ComponentMaterials["d1"].GetItem(0));
        Assert.Equal(['A', 'C', 'D'], roundTrip.ObeliskGroups.Order());
        Assert.True(Assert.Single(roundTrip.ActiveObelisks).Scanned);
        Assert.Equal(GuardianPoiType.BrokenObelisk, Assert.Single(roundTrip.Survey.RawPointsOfInterest!).Type);
    }

    [Fact]
    public async Task SavePreservesExistingComponentEntriesWhenDuplicateNamesAppear()
    {
        var store = new GuardianCommanderSurveyStore(temporaryDirectory);
        GuardianCommanderSiteSurvey source = CreateSurvey();
        string path = store.GetSurveyPath("F123", true, source.BodyName, source.Index, isRuins: true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "components":[
                "c1,cell,conduit,tech",
                "c1,cell,conduit,tech",
                "future-format"
              ]
            }
            """
        );
        GuardianCommanderSiteSurvey survey = source with
        {
            Survey = new GuardianSurveyData
            {
                SiteType = source.Survey.SiteType,
                SiteHeading = source.Survey.SiteHeading,
                RelicTowerHeading = source.Survey.RelicTowerHeading,
                Location = source.Survey.Location,
                PoiStatuses = source.Survey.PoiStatuses,
                RelicHeadings = source.Survey.RelicHeadings,
                ComponentMaterials = new Dictionary<string, GuardianComponentLoadout>
                {
                    ["c1"] = new GuardianComponentLoadout("c1", [GuardianComponentMaterial.Tech]),
                },
                RawPointsOfInterest = source.Survey.RawPointsOfInterest,
            },
        };

        await store.SaveAsync("F123", true, survey);

        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        string[] components = root["components"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
        Assert.Equal(3, components.Length);
        Assert.All(components.Take(2), component => Assert.StartsWith("c1,", component, StringComparison.Ordinal));
        Assert.Equal("future-format", components[2]);
    }

    [Fact]
    public async Task SaveUsesLegacyFolderAndStructureFilename()
    {
        var store = new GuardianCommanderSurveyStore(temporaryDirectory);
        GuardianCommanderSiteSurvey source = CreateSurvey();
        GuardianCommanderSiteSurvey survey = source with
        {
            Name = "$Ancient_Tiny_001:#index=1;",
            SiteType = "Lacrosse",
            Survey = new GuardianSurveyData
            {
                SiteType = "Lacrosse",
                SiteHeading = source.Survey.SiteHeading,
                RelicTowerHeading = source.Survey.RelicTowerHeading,
                Location = source.Survey.Location,
                PoiStatuses = source.Survey.PoiStatuses,
                RelicHeadings = source.Survey.RelicHeadings,
                ComponentMaterials = source.Survey.ComponentMaterials,
                RawPointsOfInterest = source.Survey.RawPointsOfInterest,
            },
        };

        string path = await store.SaveAsync("F123", false, survey);

        Assert.EndsWith(
            Path.Combine("guardian", "F123", "legacy", $"{survey.BodyName}-structure-1.json"),
            path,
            StringComparison.Ordinal
        );
        GuardianCommanderDataReadResult loaded = await new GuardianCommanderDataReader(temporaryDirectory).ReadAsync(
            "F123",
            false
        );
        Assert.True(Assert.Single(loaded.Surveys).Legacy);
    }

    [Fact]
    public async Task SavePreservesStaleComponentsIfMissingFromMemory()
    {
        var store = new GuardianCommanderSurveyStore(temporaryDirectory);
        GuardianCommanderSiteSurvey source = CreateSurvey();
        string path = store.GetSurveyPath("F123", true, source.BodyName, source.Index, isRuins: true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "components":[
                "c1,cell,conduit,tech",
                "future-format",
                "future,quantum"
              ]
            }
            """
        );
        GuardianCommanderSiteSurvey survey = source with
        {
            Survey = new GuardianSurveyData
            {
                SiteType = source.Survey.SiteType,
                SiteHeading = source.Survey.SiteHeading,
                RelicTowerHeading = source.Survey.RelicTowerHeading,
                Location = source.Survey.Location,
                PoiStatuses = source.Survey.PoiStatuses,
                RelicHeadings = source.Survey.RelicHeadings,
                ComponentMaterials = new Dictionary<string, GuardianComponentLoadout>(),
                RawPointsOfInterest = source.Survey.RawPointsOfInterest,
            },
        };

        await store.SaveAsync("F123", true, survey);

        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.Equal(
            ["c1,cell,conduit,tech", "future-format", "future,quantum"],
            root["components"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray()
        );
        GuardianCommanderDataReadResult loaded = await new GuardianCommanderDataReader(temporaryDirectory).ReadAsync(
            "F123",
            true
        );
        GuardianCommanderSiteSurvey loadedSurvey = Assert.Single(loaded.Surveys);
        KeyValuePair<string, GuardianComponentLoadout> saved = Assert.Single(loadedSurvey.Survey.ComponentMaterials);
        Assert.Equal("c1", saved.Key);
        Assert.Equal(GuardianComponentMaterial.Cell, saved.Value.GetItem(0));
        Assert.Equal(GuardianComponentMaterial.Conduit, saved.Value.GetItem(1));
        Assert.Equal(GuardianComponentMaterial.Tech, saved.Value.GetItem(2));
    }

    [Fact]
    public async Task SaveRefusesMalformedExistingSurveyAndUnsafeNames()
    {
        var store = new GuardianCommanderSurveyStore(temporaryDirectory);
        GuardianCommanderSiteSurvey survey = CreateSurvey();
        string path = store.GetSurveyPath("F123", true, survey.BodyName, survey.Index, isRuins: true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string malformed = "{\"name\":";
        await File.WriteAllTextAsync(path, malformed);

        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync("F123", true, survey));

        Assert.Equal(malformed, await File.ReadAllTextAsync(path));
        Assert.Throws<ArgumentException>(() => store.GetSurveyPath("../F123", true, survey.BodyName, 1, true));
        Assert.Throws<ArgumentException>(() => store.GetSurveyPath("F123", true, "Body/escape", 1, true));
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private static GuardianCommanderSiteSurvey CreateSurvey()
    {
        return new GuardianCommanderSiteSurvey(
            string.Empty,
            "$Ancient:#index=1;",
            "Guardian Ruins",
            "Drew",
            DateTimeOffset.Parse("2026-07-01T10:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse("2026-07-02T11:00:00Z", global::System.Globalization.CultureInfo.InvariantCulture),
            "Beta",
            1,
            3515254557027,
            "Synuefe XR-H d11-102",
            13,
            "Synuefe XR-H d11-102 1 b",
            "survey note",
            false,
            new GuardianSurveyData
            {
                SiteType = "Beta",
                SiteHeading = 332,
                RelicTowerHeading = 93,
                Location = new GuardianSurfaceLocation(-46.5, 133.9),
                PoiStatuses = new Dictionary<string, GuardianPoiStatus>
                {
                    ["p3"] = GuardianPoiStatus.Empty,
                    ["p1"] = GuardianPoiStatus.Present,
                    ["t1"] = GuardianPoiStatus.Present,
                    ["p2"] = GuardianPoiStatus.Absent,
                    ["unknown"] = GuardianPoiStatus.Unknown,
                },
                RelicHeadings = new Dictionary<string, int> { ["t1"] = 45 },
                ComponentMaterials = new Dictionary<string, GuardianComponentLoadout>
                {
                    ["c1"] = new GuardianComponentLoadout(
                        "c1",
                        [
                            GuardianComponentMaterial.Cell,
                            GuardianComponentMaterial.Conduit,
                            GuardianComponentMaterial.Tech,
                        ]
                    ),
                    ["d1"] = new GuardianComponentLoadout("d1", [GuardianComponentMaterial.Tech]),
                },
                RawPointsOfInterest = [new GuardianPointOfInterest("x1", GuardianPoiType.BrokenObelisk, 12.5, 30, 180)],
            },
            [new GuardianObelisk("A08", "H9", true, ["ca", "ca"])],
            new HashSet<char>(['D', 'A', 'C'])
        )
        {
            LocalSiteId = 7,
            CatalogBodyName = "1 b",
            StarPosition = new GalacticCoordinate(10, 20, 30),
            DistanceToArrivalLs = 1234.5,
            MapMarkerOffset = new GuardianMapPoint(12.5, -7.25),
        };
    }
}
