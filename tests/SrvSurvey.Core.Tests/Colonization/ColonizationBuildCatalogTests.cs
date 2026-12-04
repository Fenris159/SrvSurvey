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

    private static MemoryStream Json(string json)
    {
        return new MemoryStream(Encoding.UTF8.GetBytes(json));
    }
}
