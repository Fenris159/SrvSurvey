using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Core.Tests.Colonization;

public sealed class ColonizationProjectFactoryTests
{
    private readonly ColonizationProjectFactory factory = new(ColonizationBuildCatalog.LoadEmbedded());

    [Fact]
    public void CreatesLegacyCompatiblePayloadFromLiveDepot()
    {
        ColonizationProjectCreateResult result = factory.Create(Draft(), Dock(), Depot());

        Assert.True(result.IsValid);
        ColonizationProjectCreate project = Assert.IsType<ColonizationProjectCreate>(result.Project);
        Assert.Equal("no_truss", project.BuildType);
        Assert.Equal("Primary port", project.BuildName);
        Assert.Equal(42, project.MarketId);
        Assert.Equal(99, project.SystemAddress);
        Assert.Equal([1d, 2d, 3d], project.StarPosition);
        Assert.Equal(140, project.MaximumRequired);
        Assert.Equal(75, project.Commodities["steel"]);
        Assert.Equal(30, project.Commodities["water"]);
        Assert.Contains("Test Cmdr", project.Commanders.Keys);
        Assert.Equal("site-1", project.SystemSiteId);
        Assert.Equal(2, project.ConstructionDepot?.ResourcesRequired.Count);
        Assert.Equal(3, project.BodyNumber);
        Assert.Equal("Test System 3", project.BodyName);
    }

    [Theory]
    [InlineData("Tellus_e", "tellus_e")]
    [InlineData("Tellus_i", "tellus_i")]
    [InlineData("tellus", "tellus_i")]
    [InlineData("orbis", "apollo")]
    [InlineData("Artemis", "artemis")]
    public void PublishesCanonicalBuildType(string input, string expected)
    {
        ColonizationProjectCreateResult result = factory.Create(Draft() with { BuildType = input }, Dock(), Depot());

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.Project?.BuildType);
    }

    [Fact]
    public void UnknownBodyIdPublishesTheRequiredBodyName()
    {
        ColonizationProjectCreateResult result = factory.Create(
            Draft() with
            {
                BodyNumber = -1,
                BodyName = "Peralta 4 a",
            },
            Dock(),
            Depot()
        );

        Assert.True(result.IsValid);
        Assert.Equal(-1, result.Project!.BodyNumber);
        Assert.Equal("Peralta 4 a", result.Project.BodyName);
    }

    [Fact]
    public void MissingBodyNameCannotPublish()
    {
        ColonizationProjectCreateResult result = factory.Create(Draft() with { BodyName = " " }, Dock(), Depot());

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CombinesDuplicateCommodityRowsWithoutLosingRemainingCargo()
    {
        ColonizationConstructionDepotSnapshot depot = Depot() with
        {
            Resources =
            [
                new ColonizationResourceRequirement("steel", "Steel", 100, 25, 1),
                new ColonizationResourceRequirement("STEEL", "Steel", 50, 10, 1),
            ],
        };

        ColonizationProjectCreateResult result = factory.Create(Draft(), Dock(), depot);

        Assert.True(result.IsValid);
        Assert.Equal(115, result.Project?.Commodities["steel"]);
        Assert.Equal(150, result.Project?.MaximumRequired);
    }

    [Fact]
    public void RejectsStaleDepotUnknownLayoutAndInvalidPosition()
    {
        ColonizationProjectDraft draft = Draft() with
        {
            BuildType = "unknown-layout",
            StarPosition = [double.NaN, 2, 3],
        };
        ColonizationConstructionDepotSnapshot depot = Depot() with { MarketId = 999 };

        ColonizationProjectCreateResult result = factory.Create(draft, Dock(), depot);

        Assert.False(result.IsValid);
        Assert.Null(result.Project);
        Assert.Contains(result.Errors, error => error.Contains("different market"));
        Assert.Contains(result.Errors, error => error.Contains("known"));
        Assert.Contains(result.Errors, error => error.Contains("finite"));
    }

    [Fact]
    public void RejectsMissingDockDepotAndCommander()
    {
        ColonizationProjectCreateResult result = factory.Create(
            Draft() with
            {
                CommanderName = string.Empty,
            },
            dock: null,
            depot: null
        );

        Assert.False(result.IsValid);
        Assert.Equal(3, result.Errors.Count);
    }

    [Fact]
    public void RejectsCompletedOrFailedDepot()
    {
        ColonizationProjectCreateResult result = factory.Create(
            Draft(),
            Dock(),
            Depot() with
            {
                IsComplete = true,
                IsFailed = true,
            }
        );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("complete"));
        Assert.Contains(result.Errors, error => error.Contains("failed"));
    }

    [Fact]
    public void CreateUsesDepotRequirementsToDistinguishLegacyTellusExplorationAndIndustrialHubs()
    {
        ColonizationProjectDraft draft = Draft() with { BuildType = "tellus" };
        ColonizationConstructionDepotSnapshot explorationDepot = Depot() with
        {
            Resources =
            [
                // Even if geologicalequipment was already delivered, RequiredAmount still identifies Exploration Hub.
                new ColonizationResourceRequirement("geologicalequipment", "Geological Equipment", 621, 621, 1),
                new ColonizationResourceRequirement("steel", "Steel", 3547, 100, 1),
            ],
        };
        ColonizationConstructionDepotSnapshot industrialDepot = Depot() with
        {
            Resources =
            [
                new ColonizationResourceRequirement("robotics", "Robotics", 332, 0, 1),
                new ColonizationResourceRequirement("steel", "Steel", 3320, 0, 1),
            ],
        };

        ColonizationProjectCreateResult explorationResult = factory.Create(draft, Dock(), explorationDepot);
        ColonizationProjectCreateResult industrialResult = factory.Create(draft, Dock(), industrialDepot);

        Assert.True(explorationResult.IsValid);
        Assert.Equal("tellus_e", explorationResult.Project!.BuildType);
        Assert.True(industrialResult.IsValid);
        Assert.Equal("tellus_i", industrialResult.Project!.BuildType);
    }

    [Fact]
    public void OversizedDuplicateDepotRequirementsReturnValidationErrorWithoutOverflow()
    {
        ColonizationConstructionDepotSnapshot oversizedDepot = Depot() with
        {
            Resources =
            [
                new ColonizationResourceRequirement("steel", "Steel", int.MaxValue - 10, 0, 1),
                new ColonizationResourceRequirement("steel", "Steel", 100, 0, 1),
            ],
        };

        ColonizationProjectCreateResult result = factory.Create(
            Draft() with
            {
                BuildType = "tellus",
            },
            Dock(),
            oversizedDepot
        );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("exceeds the supported size"));
    }

    private static ColonizationProjectDraft Draft()
    {
        return new ColonizationProjectDraft(
            "Test Cmdr",
            "Test System",
            [1, 2, 3],
            "No_Truss",
            " Primary port ",
            " Architect ",
            " Notes ",
            BodyNumber: 3,
            BodyName: "Test System 3",
            SystemSiteId: " site-1 "
        );
    }

    private static ColonizationDockingSnapshot Dock()
    {
        return new ColonizationDockingSnapshot(
            42,
            99,
            "Test System",
            "$EXT_PANEL_ColonisationShip; Primary",
            "Test Faction",
            ["colonisationcontribution"]
        );
    }

    private static ColonizationConstructionDepotSnapshot Depot()
    {
        return new ColonizationConstructionDepotSnapshot(
            DateTimeOffset.UtcNow,
            42,
            0.25,
            IsComplete: false,
            IsFailed: false,
            [
                new ColonizationResourceRequirement("steel", "Steel", 100, 25, 1),
                new ColonizationResourceRequirement("water", "Water", 40, 10, 1),
            ]
        );
    }
}
