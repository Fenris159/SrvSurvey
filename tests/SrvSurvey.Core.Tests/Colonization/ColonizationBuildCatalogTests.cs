using System.Text;
using System.Text.Json;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Core.Tests.Colonization;

public sealed class ColonizationBuildCatalogTests
{
    [Fact]
    public void EmbeddedCatalogPreservesEveryLegacyBuildDefinition()
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();

        Assert.Equal(55, catalog.Count);
        Assert.Equal(24, catalog.Builds.Count(build => build.Location == ColonizationBuildLocation.Orbital));
        Assert.Equal(31, catalog.Builds.Count(build => build.Location == ColonizationBuildLocation.Surface));
        Assert.Equal(
            110,
            catalog.Builds.SelectMany(build => build.Layouts).Distinct(StringComparer.OrdinalIgnoreCase).Count()
        );
    }

    [Fact]
    public void ListsOnlyCanonicalBuildTypesAndLayouts()
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();

        ColonizationBuildCost? coriolis = catalog.FindByBuildType("NO_TRUSS");
        Assert.NotNull(coriolis);
        Assert.Equal("Coriolis Starport", coriolis.DisplayName);
        Assert.Equal(14_076, coriolis.CommodityCosts["steel"]);
        Assert.Equal(3, coriolis.Layouts.Count);
        Assert.Equal("tellus_e", Assert.Single(catalog.FindByLayout("Tellus_e")).BuildType);
        Assert.Equal("molae", Assert.Single(catalog.FindByLayout("Tellus_i")).BuildType);
        Assert.Empty(catalog.FindByLayout("Tellus"));
        Assert.Contains("Vesta", catalog.SiteBuildTypes, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("no_truss", catalog.SiteBuildTypes, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(catalog.SiteBuildTypes, value => value.EndsWith('?'));
        Assert.Equal(
            catalog
                .Builds.SelectMany(build => build.Layouts.Concat([build.BuildType]))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(),
            catalog.SiteBuildTypes.Count
        );
    }

    [Theory]
    [InlineData("tellus_e", "tellus_e", false, true)]
    [InlineData("tellus_i", "molae", false, true)]
    [InlineData("TELLUS", "molae", false, false)]
    [InlineData("coriolis", "no_truss", true, false)]
    [InlineData("no truss", "no_truss", true, false)]
    [InlineData("no_truss", "no_truss", true, true)]
    [InlineData("Orbis", "apollo", true, false)]
    [InlineData("comos", "comus", false, false)]
    public void ResolvesCanonicalTypesAndLegacyAlternates(
        string input,
        string expectedBuildType,
        bool isOrbital,
        bool isSelectable
    )
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();

        Assert.True(catalog.TryResolveSiteBuildType(input, out ColonizationBuildCost? build));
        Assert.Equal(expectedBuildType, build?.BuildType);
        Assert.Equal(isOrbital, catalog.IsOrbitalSiteBuildType(input));
        Assert.Equal(isSelectable, catalog.SiteBuildTypes.Contains(input, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void ResolvesNormalizedAlternatesAfterCanonicalLayouts()
    {
        using MemoryStream json = Json(
            """
            [
                {"buildType":"relay","category":"Orbital","tier":1,"location":"orbital","displayName":"Relay","layouts":["relay"],"alternates":["old relay","surface"],"cargo":{"steel":1}},
                {"buildType":"base","category":"Surface","tier":1,"location":"surface","displayName":"Base","layouts":["surface"],"cargo":{"steel":1}}
            ]
            """
        );
        var catalog = ColonizationBuildCatalog.Load(json);

        Assert.True(catalog.TryResolveSiteBuildType("OLD RELAY (primary)", out ColonizationBuildCost? relay));
        Assert.Equal("relay", relay?.BuildType);
        Assert.True(catalog.IsOrbitalSiteBuildType("old_relay"));
        Assert.True(catalog.TryResolveSiteBuildType("surface", out ColonizationBuildCost? surface));
        Assert.Equal("base", surface?.BuildType);
        Assert.False(catalog.IsOrbitalSiteBuildType("surface"));
    }

    [Fact]
    public void EmbeddedCostAndEffectsCatalogsShareLayoutsAndAlternates()
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();
        using Stream resource = typeof(ColonizationBuildCatalog).Assembly.GetManifestResourceStream(
            "SrvSurvey.Core.Resources.colonization-effects.json"
        )!;
        ColonizationBuildEffects[] effects = JsonSerializer.Deserialize<ColonizationBuildEffects[]>(resource)!;
        string[] placeholders = ["", "installation", "outpost", "settlement", "facility"];
        ColonizationBuildEffects[] constructionEffects = effects
            .Where(effect => effect.Layouts.Except(placeholders, StringComparer.OrdinalIgnoreCase).Any())
            .ToArray();

        Assert.Equal(catalog.Count, constructionEffects.Length);
        Assert.All(
            catalog.Builds,
            build =>
            {
                ColonizationBuildEffects match = Assert.Single(
                    constructionEffects,
                    effect => effect.Layouts.Contains(build.BuildType, StringComparer.OrdinalIgnoreCase)
                );
                IEnumerable<string> keys = build
                    .Layouts.Append(build.BuildType)
                    .Concat(build.Alternates)
                    .Select(key => key.ToLowerInvariant())
                    .Distinct(StringComparer.Ordinal);
                Assert.Equal(keys.Order(StringComparer.Ordinal), match.Layouts.Order(StringComparer.Ordinal));
            }
        );
    }

    [Theory]
    [InlineData("minerva", "Military Settlement - Large")]
    [InlineData("gaea", "Industrial Settlement - Large")]
    [InlineData("pheobe", "Bio Settlement - Small")]
    [InlineData("tellus_e", "Exploration Hub")]
    [InlineData("tellus_i", "Industrial Hub")]
    public void AuditedLayoutsResolveToTheCorrectTierTwoBuild(string layout, string name)
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();

        Assert.True(catalog.TryResolveSiteBuildType(layout, out ColonizationBuildCost? build));
        Assert.NotNull(build);
        Assert.Equal(name, build.DisplayName);
        Assert.Equal(2, build.Tier);
    }

    [Fact]
    public void LocationResultsUseTierThenNameOrdering()
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();

        IReadOnlyList<ColonizationBuildCost> orbital = catalog.ForLocation(ColonizationBuildLocation.Orbital);

        Assert.Equal(24, orbital.Count);
        Assert.True(orbital[0].Tier <= orbital[^1].Tier);
        Assert.All(orbital, build => Assert.Equal(ColonizationBuildLocation.Orbital, build.Location));
    }

    [Fact]
    public void ClassifiesOrbitalSiteBuildTypesIncludingJournalGuesses()
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();

        Assert.True(catalog.IsOrbitalSiteBuildType("vesta"));
        Assert.True(catalog.IsOrbitalSiteBuildType("Vesta (primary)"));
        Assert.True(catalog.IsOrbitalSiteBuildType("outpost?"));
        Assert.True(catalog.IsOrbitalSiteBuildType("installation?"));
        Assert.True(catalog.IsOrbitalSiteBuildType("no truss"));
        Assert.True(catalog.IsOrbitalSiteBuildType("orbis?"));
        Assert.False(catalog.IsOrbitalSiteBuildType("hestia"));
        Assert.False(catalog.IsOrbitalSiteBuildType("Hestia"));
        Assert.False(catalog.IsOrbitalSiteBuildType("settlement?"));
        Assert.False(catalog.IsOrbitalSiteBuildType("aphrodite"));
        Assert.False(catalog.IsOrbitalSiteBuildType(string.Empty));
        Assert.False(catalog.IsOrbitalSiteBuildType(null));
        Assert.Equal("outpost", ColonizationBuildCatalog.NormalizeSiteBuildTypeKey("outpost?"));
        Assert.Equal("Vesta", ColonizationBuildCatalog.NormalizeSiteBuildTypeKey("Vesta (primary)"));
        Assert.Equal("no_truss", ColonizationBuildCatalog.NormalizeSiteBuildTypeKey("no truss"));
        Assert.True(catalog.TryResolveSiteBuildType("Vesta (primary)", out ColonizationBuildCost? vesta));
        Assert.Equal("vesta", vesta!.BuildType, StringComparer.OrdinalIgnoreCase);
        Assert.False(catalog.TryResolveSiteBuildType("outpost?", out _));
        Assert.False(catalog.TryResolveSiteBuildType("installation?", out _));
    }

    [Fact]
    public void RejectsUnknownLocationAndIncompleteRows()
    {
        using MemoryStream unknownLocation = Json(
            """
            [{"buildType":"x","category":"X","tier":1,"location":"space","displayName":"X","layouts":["x"],"cargo":{"steel":1}}]
            """
        );
        using MemoryStream incomplete = Json(
            """
            [{"buildType":"x","category":"X","tier":1,"location":"orbital","displayName":"X","layouts":[],"cargo":{"steel":1}}]
            """
        );

        Assert.Throws<InvalidDataException>(() => ColonizationBuildCatalog.Load(unknownLocation));
        Assert.Throws<InvalidDataException>(() => ColonizationBuildCatalog.Load(incomplete));
    }

    [Fact]
    public void DeduplicatesSameRowAlternatesAndRejectsCrossBuildDuplicateAlternates()
    {
        using MemoryStream sameRowDuplicates = Json(
            """
            [
                {"buildType":"relay","category":"Orbital","tier":1,"location":"orbital","displayName":"Relay","layouts":["Orbital Relay"],"alternates":["old relay","OLD_RELAY"],"cargo":{"steel":1}}
            ]
            """
        );
        var catalog = ColonizationBuildCatalog.Load(sameRowDuplicates);

        Assert.True(catalog.TryResolveSiteBuildType("old_relay", out ColonizationBuildCost? relay));
        Assert.Equal("relay", relay?.BuildType);
        Assert.True(catalog.IsOrbitalSiteBuildType("Orbital Relay (primary)"));
        Assert.True(catalog.TryResolveSiteBuildType("Orbital Relay (primary)", out ColonizationBuildCost? multiword));
        Assert.Equal("relay", multiword?.BuildType);

        using MemoryStream crossRowDuplicates = Json(
            """
            [
                {"buildType":"relay","category":"Orbital","tier":1,"location":"orbital","displayName":"Relay","layouts":["relay"],"alternates":["shared alias"],"cargo":{"steel":1}},
                {"buildType":"base","category":"Surface","tier":1,"location":"surface","displayName":"Base","layouts":["base"],"alternates":["SHARED_ALIAS"],"cargo":{"steel":1}}
            ]
            """
        );

        Assert.Throws<InvalidDataException>(() => ColonizationBuildCatalog.Load(crossRowDuplicates));
    }

    [Fact]
    public void DisambiguatesLegacyTellusRecordsFromCargoEvidenceWhileDefaultingPlainTellusToIndustrial()
    {
        var catalog = ColonizationBuildCatalog.LoadEmbedded();

        // Positive Exploration-only commodity (including journal symbol casing/decoration).
        var explorationProject = new ColonizationProject
        {
            BuildType = "tellus",
            Commodities = new Dictionary<string, int> { ["$geologicalequipment_name;"] = 621, ["steel"] = 3547 },
            MaximumRequired = 9923,
        };
        Assert.True(
            catalog.TryResolveProjectBuildType(
                explorationProject,
                out ColonizationBuildCost? expBuild,
                out string expKey
            )
        );
        Assert.Equal("tellus_e", expBuild.BuildType);
        Assert.Equal("tellus_e", expKey);

        // Zero/negative phantom template slots must not override Exploration evidence.
        var phantomSlotExploration = new ColonizationProject
        {
            BuildType = "tellus",
            MaximumRequired = 9923,
            Commodities = new Dictionary<string, int>
            {
                ["robotics"] = -1,
                ["mineralextractors"] = 0,
                ["steel"] = 500,
            },
        };
        Assert.True(
            catalog.TryResolveProjectBuildType(
                phantomSlotExploration,
                out ColonizationBuildCost? phantomExpBuild,
                out string phantomExpKey
            )
        );
        Assert.Equal("tellus_e", phantomExpBuild.BuildType);
        Assert.Equal("tellus_e", phantomExpKey);

        // Shared commodity exceeding Industrial max (> 498 * 1.25) when geologicalequipment was pruned.
        var sharedHighExploration = new ColonizationProject
        {
            BuildType = "tellus",
            Commodities = new Dictionary<string, int> { ["surfacestabilisers"] = 1419 },
        };
        Assert.True(
            catalog.TryResolveProjectBuildType(sharedHighExploration, out ColonizationBuildCost? sharedExpBuild, out _)
        );
        Assert.Equal("tellus_e", sharedExpBuild.BuildType);

        // Exact catalog Exploration total (9923) resolves to Exploration, while overlapping Industrial effects average (9950) stays Industrial.
        var completedExploration = new ColonizationProject { BuildType = "tellus", MaximumRequired = 9923 };
        Assert.True(
            catalog.TryResolveProjectBuildType(
                completedExploration,
                out ColonizationBuildCost? compExpBuild,
                out string compExpKey
            )
        );
        Assert.Equal("tellus_e", compExpBuild.BuildType);
        Assert.Equal("tellus_e", compExpKey);

        var effectsAverageIndustrial = new ColonizationProject { BuildType = "tellus", MaximumRequired = 9950 };
        Assert.True(
            catalog.TryResolveProjectBuildType(
                effectsAverageIndustrial,
                out ColonizationBuildCost? avgIndBuild,
                out string avgIndKey
            )
        );
        Assert.Equal("molae", avgIndBuild.BuildType);
        Assert.Equal("tellus_i", avgIndKey);

        // Industrial-only commodity and shared Industrial high-water mark resolve to Tellus_i.
        var industrialProject = new ColonizationProject
        {
            BuildType = "tellus",
            Commodities = new Dictionary<string, int> { ["robotics"] = 332, ["mineralextractors"] = 415 },
            MaximumRequired = 9753,
        };
        Assert.True(
            catalog.TryResolveProjectBuildType(
                industrialProject,
                out ColonizationBuildCost? indBuild,
                out string indKey
            )
        );
        Assert.Equal("molae", indBuild.BuildType);
        Assert.Equal("tellus_i", indKey);

        var sharedHighIndustrial = new ColonizationProject
        {
            BuildType = "tellus",
            Commodities = new Dictionary<string, int> { ["structuralregulators"] = 498 },
        };
        Assert.True(
            catalog.TryResolveProjectBuildType(sharedHighIndustrial, out ColonizationBuildCost? sharedIndBuild, out _)
        );
        Assert.Equal("molae", sharedIndBuild.BuildType);

        // Plain Raven tellus input without Exploration evidence defaults to Industrial Hub (tellus_i).
        var plainRaven = new ColonizationProject { BuildType = "tellus" };
        Assert.True(
            catalog.TryResolveProjectBuildType(plainRaven, out ColonizationBuildCost? plainBuild, out string plainKey)
        );
        Assert.Equal("molae", plainBuild.BuildType);
        Assert.Equal("tellus_i", plainKey);
    }

    private static MemoryStream Json(string json)
    {
        return new MemoryStream(Encoding.UTF8.GetBytes(json));
    }
}
