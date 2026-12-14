using SrvSurvey.Core.Guardian;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Tests.Guardian;

public sealed class GuardianSiteProximityEvaluatorTests
{
    private const double Radius = 1_000_000;
    private static readonly GuardianSurfaceLocation SiteLocation = new(0, 0);

    [Fact]
    public void SelectsActiveObeliskWithinLegacyTwentyFiveMeterThreshold()
    {
        GuardianSiteTemplate template = Template(
            new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 10, 0)
        );
        EliteStatus status = StatusAt(Bearing.North, 10, inSrv: true);
        var obelisk = new GuardianObelisk("A01", "H1", false, ["ca"]);

        GuardianSiteProximitySnapshot? result = new GuardianSiteProximityEvaluator().Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                ActiveObelisks = [obelisk],
                ObeliskGroups = new HashSet<char> { 'A' },
            }
        );

        GuardianSiteProximitySnapshot proximity = Assert.IsType<GuardianSiteProximitySnapshot>(result);
        GuardianNearbyPoint nearby = Assert.IsType<GuardianNearbyPoint>(proximity.NearestPoint);
        Assert.Equal(0, nearby.Distance, precision: 5);
        Assert.Equal(0, proximity.MapX, precision: 5);
        Assert.Equal(-10, proximity.MapY, precision: 5);
        Assert.Same(obelisk, proximity.CurrentObelisk);
    }

    [Fact]
    public void AppliesSiteHeadingToObeliskPosition()
    {
        GuardianSiteTemplate template = Template(
            new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 10, 0)
        );
        EliteStatus status = StatusAt(Bearing.East, 10, inSrv: true);
        var obelisk = new GuardianObelisk("A01", "H1", false, ["ca"]);

        GuardianSiteProximitySnapshot? result = new GuardianSiteProximityEvaluator().Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 90,
                Template = template,
                ActiveObelisks = [obelisk],
            }
        );

        GuardianSiteProximitySnapshot proximity = Assert.IsType<GuardianSiteProximitySnapshot>(result);
        GuardianNearbyPoint nearby = Assert.IsType<GuardianNearbyPoint>(proximity.NearestPoint);
        Assert.Equal(0, nearby.Distance, precision: 5);
        Assert.Equal(0, proximity.MapX, precision: 5);
        Assert.Equal(-10, proximity.MapY, precision: 5);
        Assert.Same(obelisk, proximity.CurrentObelisk);
    }

    [Fact]
    public void AppliesMapMarkerOffsetToNearbyPointTargeting()
    {
        GuardianSiteTemplate template = Template(new GuardianPointOfInterest("p1", GuardianPoiType.Orb, 180, 10, 0));

        GuardianSiteProximitySnapshot? result = new GuardianSiteProximityEvaluator().Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = StatusAt(Bearing.North, 0, inSrv: true),
                SiteLocation = SiteLocation,
                SiteHeading = 90,
                Template = template,
                MarkerOffset = new GuardianMapPoint(0, 10),
            }
        );

        GuardianNearbyPoint nearby = Assert.IsType<GuardianNearbyPoint>(result?.NearestPoint);
        Assert.Equal(0, nearby.Distance, precision: 5);
        Assert.Equal(0, nearby.X, precision: 5);
        Assert.Equal(0, nearby.Y, precision: 5);
    }

    [Fact]
    public void ClosestSelectablePointMustBeObeliskAndWithinThreshold()
    {
        GuardianSiteTemplate template = Template(
            new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 20, 0),
            new GuardianPointOfInterest("p1", GuardianPoiType.Orb, 180, 10, 0)
        );
        EliteStatus status = StatusAt(Bearing.North, 10, inSrv: true);
        var obelisk = new GuardianObelisk("A01", "H1", false, ["ca"]);

        GuardianSiteProximitySnapshot? nearArtifact = new GuardianSiteProximityEvaluator().Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                ActiveObelisks = [obelisk],
            }
        );
        GuardianSiteProximitySnapshot? outsideObeliskRange = new GuardianSiteProximityEvaluator().Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = StatusAt(Bearing.South, 10, inSrv: true),
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = Template(new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 20, 0)),
                ActiveObelisks = [obelisk],
            }
        );

        Assert.Equal("p1", nearArtifact?.NearestPoint?.Point.Name);
        Assert.Null(nearArtifact?.CurrentObelisk);
        Assert.True(outsideObeliskRange?.NearestPoint?.Distance > 25);
        Assert.Null(outsideObeliskRange?.CurrentObelisk);
    }

    [Fact]
    public void DoesNotExposeMappedPointsBeyondLegacySeventyFiveMeterRange()
    {
        GuardianSiteProximitySnapshot? result = new GuardianSiteProximityEvaluator().Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = StatusAt(Bearing.South, 100, inSrv: true),
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = Template(new GuardianPointOfInterest("p1", GuardianPoiType.Orb, 180, 10, 0)),
            }
        );

        Assert.NotNull(result);
        Assert.Null(result.NearestPoint);
        Assert.Null(result.CurrentObelisk);
    }

    [Fact]
    public void IgnoresInactiveFilteredAndVehicleIncompatibleObelisks()
    {
        GuardianSiteTemplate template = Template(
            new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 10, 0),
            new GuardianPointOfInterest("B01", GuardianPoiType.Obelisk, 180, 11, 0)
        );
        var active = new GuardianObelisk("B01", "H1", false, ["ca"]);
        var evaluator = new GuardianSiteProximityEvaluator();

        GuardianSiteProximitySnapshot? filtered = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = StatusAt(Bearing.North, 11, inSrv: true),
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                ActiveObelisks = [active],
                ObeliskGroups = new HashSet<char> { 'A' },
            }
        );
        GuardianSiteProximitySnapshot? inShip = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = StatusAt(Bearing.North, 11, inSrv: false),
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                ActiveObelisks = [active],
            }
        );

        Assert.Null(filtered?.NearestPoint);
        Assert.Null(inShip?.NearestPoint);
    }

    [Fact]
    public void GeneticSamplerSelectsOnlyRelicTowers()
    {
        GuardianSiteTemplate template = Template(
            new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 10, 0),
            new GuardianPointOfInterest("t1", GuardianPoiType.Relic, 180, 12, 0)
        );
        EliteStatus status = StatusAt(Bearing.North, 10, inSrv: true) with
        {
            SelectedWeapon = "$humanoid_companalyser_name;",
        };

        GuardianSiteProximitySnapshot? result = new GuardianSiteProximityEvaluator().Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                ActiveObelisks = [new GuardianObelisk("A01", "H1", false, ["ca"])],
            }
        );

        Assert.Equal("t1", result?.NearestPoint?.Point.Name);
        Assert.Null(result?.CurrentObelisk);
    }

    [Fact]
    public void ComponentModeMakesDestructiblePanelsSelectable()
    {
        var template = new GuardianSiteTemplate(
            "Test",
            "Test",
            string.Empty,
            new GuardianMapPoint(0, 0),
            1,
            [],
            [new GuardianPointOfInterest("d1", GuardianPoiType.DestructiblePanel, 180, 10, 0)],
            new Dictionary<string, GuardianMapPoint>()
        );
        EliteStatus status = StatusAt(Bearing.North, 10, inSrv: true);
        var evaluator = new GuardianSiteProximityEvaluator();

        GuardianSiteProximitySnapshot? standard = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
            }
        );
        GuardianSiteProximitySnapshot? componentMode = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                IncludeComponentMaterials = true,
            }
        );

        Assert.Null(standard?.NearestPoint);
        GuardianNearbyPoint nearby = Assert.IsType<GuardianNearbyPoint>(componentMode?.NearestPoint);
        Assert.Equal("d1", nearby.Point.Name);
        Assert.Equal(0, nearby.Distance, precision: 5);
    }

    [Fact]
    public void ReturnsUnavailableWithoutSurfaceGeometryOrKnownHeading()
    {
        var evaluator = new GuardianSiteProximityEvaluator();
        EliteStatus status = StatusAt(Bearing.North, 10, inSrv: true);
        GuardianSiteTemplate template = Template(
            new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 10, 0)
        );

        Assert.Null(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = status with { Flags = StatusFlags.InSrv },
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = template,
                }
            )
        );
        Assert.Null(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = status with { PlanetRadius = 0 },
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = template,
                }
            )
        );
        Assert.Null(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = status,
                    SiteLocation = SiteLocation,
                    SiteHeading = -1,
                    Template = template,
                }
            )
        );
    }

    [Fact]
    public void PreferIncompleteMarkersSkipsCompletedTargetsBeyondSeventyFiveMetersAndFallsBackWhenComplete()
    {
        GuardianSiteTemplate template = Template(
            new GuardianPointOfInterest("A01", GuardianPoiType.Obelisk, 180, 2, 0),
            new GuardianPointOfInterest("e1", GuardianPoiType.EmptyPuddle, 180, 3, 0),
            new GuardianPointOfInterest("b1", GuardianPoiType.BrokenObelisk, 180, 4, 0),
            new GuardianPointOfInterest("p1", GuardianPoiType.Orb, 180, 5, 0),
            new GuardianPointOfInterest("p2", GuardianPoiType.Casket, 180, 120, 0),
            new GuardianPointOfInterest("p3", GuardianPoiType.Tablet, 180, 200, 0)
        );
        var obelisk = new GuardianObelisk("A01", "H1", false, ["ca"]);
        var evaluator = new GuardianSiteProximityEvaluator();
        var survey = new GuardianSurveyData
        {
            SiteType = "Bear",
            PoiStatuses = new Dictionary<string, GuardianPoiStatus> { ["p1"] = GuardianPoiStatus.Present },
        };

        GuardianSiteProximitySnapshot defaultResult = Assert.IsType<GuardianSiteProximitySnapshot>(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = StatusAt(Bearing.North, 0, inSrv: true),
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = template,
                    Survey = survey,
                    ActiveObelisks = [obelisk],
                    PreferIncompleteMarkers = false,
                }
            )
        );
        Assert.Equal("A01", defaultResult.NearestPoint?.Point.Name);
        Assert.Same(obelisk, defaultResult.CurrentObelisk);
        Assert.Equal("p2", defaultResult.NearestIncompletePoint?.Point.Name);
        Assert.Equal(120, defaultResult.NearestIncompletePoint!.Distance, precision: 2);

        GuardianSiteProximitySnapshot farIncomplete = Assert.IsType<GuardianSiteProximitySnapshot>(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = StatusAt(Bearing.North, 0, inSrv: true),
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = template,
                    Survey = survey,
                    ActiveObelisks = [obelisk],
                    PreferIncompleteMarkers = true,
                }
            )
        );
        Assert.Null(farIncomplete.NearestPoint);
        Assert.Same(obelisk, farIncomplete.CurrentObelisk);
        Assert.Equal("p2", farIncomplete.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot nearIncomplete = Assert.IsType<GuardianSiteProximitySnapshot>(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = StatusAt(Bearing.North, 100, inSrv: true),
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = template,
                    Survey = survey,
                    ActiveObelisks = [obelisk],
                    PreferIncompleteMarkers = true,
                }
            )
        );
        Assert.Equal("p2", nearIncomplete.NearestPoint?.Point.Name);
        Assert.Equal("p2", nearIncomplete.NearestIncompletePoint?.Point.Name);

        var afterP2Survey = new GuardianSurveyData
        {
            SiteType = "Bear",
            PoiStatuses = new Dictionary<string, GuardianPoiStatus>
            {
                ["p1"] = GuardianPoiStatus.Present,
                ["p2"] = GuardianPoiStatus.Absent,
            },
        };
        GuardianSiteProximitySnapshot advancedToP3 = Assert.IsType<GuardianSiteProximitySnapshot>(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = StatusAt(Bearing.North, 100, inSrv: true),
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = template,
                    Survey = afterP2Survey,
                    ActiveObelisks = [obelisk],
                    PreferIncompleteMarkers = true,
                }
            )
        );
        Assert.Equal("p3", advancedToP3.NearestIncompletePoint?.Point.Name);
        Assert.Null(advancedToP3.NearestPoint);

        var completeSurvey = new GuardianSurveyData
        {
            SiteType = "Bear",
            PoiStatuses = new Dictionary<string, GuardianPoiStatus>
            {
                ["p1"] = GuardianPoiStatus.Present,
                ["p2"] = GuardianPoiStatus.Absent,
                ["p3"] = GuardianPoiStatus.Empty,
            },
        };
        GuardianSiteProximitySnapshot allComplete = Assert.IsType<GuardianSiteProximitySnapshot>(
            evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = StatusAt(Bearing.North, 0, inSrv: true),
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = template,
                    Survey = completeSurvey,
                    ActiveObelisks = [obelisk],
                    PreferIncompleteMarkers = true,
                }
            )
        );
        Assert.Null(allComplete.NearestIncompletePoint);
        Assert.Equal("A01", allComplete.NearestPoint?.Point.Name);
        Assert.Same(obelisk, allComplete.CurrentObelisk);
    }

    [Fact]
    public void RelicIncompleteRuleRequiresIndividualHeadingAtStructuresButNotAtRuins()
    {
        var evaluator = new GuardianSiteProximityEvaluator();
        GuardianPointOfInterest[] points =
        [
            new("t1", GuardianPoiType.Relic, 180, 10, 0),
            new("p1", GuardianPoiType.Orb, 180, 30, 0),
        ];
        var structureTemplate = new GuardianSiteTemplate(
            "Lacrosse",
            "Lacrosse",
            string.Empty,
            new GuardianMapPoint(0, 0),
            1,
            points,
            [],
            new Dictionary<string, GuardianMapPoint>()
        );
        EliteStatus status = StatusAt(Bearing.North, 0, inSrv: true);

        GuardianSiteProximitySnapshot? unknownRelic = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = structureTemplate,
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("t1", unknownRelic?.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot? presentWithoutHeading = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = structureTemplate,
                Survey = new GuardianSurveyData
                {
                    SiteType = "Lacrosse",
                    PoiStatuses = new Dictionary<string, GuardianPoiStatus> { ["t1"] = GuardianPoiStatus.Present },
                    RelicHeadings = new Dictionary<string, int> { ["t1"] = -1 },
                },
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("t1", presentWithoutHeading?.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot? presentWithHeading = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = structureTemplate,
                Survey = new GuardianSurveyData
                {
                    SiteType = "Lacrosse",
                    PoiStatuses = new Dictionary<string, GuardianPoiStatus> { ["t1"] = GuardianPoiStatus.Present },
                    RelicHeadings = new Dictionary<string, int> { ["t1"] = 120 },
                },
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("p1", presentWithHeading?.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot? absentRelic = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = structureTemplate,
                Survey = new GuardianSurveyData
                {
                    SiteType = "Lacrosse",
                    PoiStatuses = new Dictionary<string, GuardianPoiStatus> { ["t1"] = GuardianPoiStatus.Absent },
                },
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("p1", absentRelic?.NearestIncompletePoint?.Point.Name);

        foreach (string ruinsType in new[] { "Alpha", "Beta", "Gamma" })
        {
            var ruinsTemplate = new GuardianSiteTemplate(
                ruinsType,
                ruinsType,
                string.Empty,
                new GuardianMapPoint(0, 0),
                1,
                points,
                [],
                new Dictionary<string, GuardianMapPoint>()
            );
            GuardianSiteProximitySnapshot? ruinsPresentRelic = evaluator.Evaluate(
                new GuardianSiteProximityEvaluateRequest
                {
                    Status = status,
                    SiteLocation = SiteLocation,
                    SiteHeading = 0,
                    Template = ruinsTemplate,
                    Survey = new GuardianSurveyData
                    {
                        SiteType = ruinsType,
                        PoiStatuses = new Dictionary<string, GuardianPoiStatus> { ["t1"] = GuardianPoiStatus.Present },
                    },
                    PreferIncompleteMarkers = true,
                }
            );
            Assert.Equal("p1", ruinsPresentRelic?.NearestIncompletePoint?.Point.Name);
        }
    }

    [Fact]
    public void DestructiblePanelsAndRawPointsFollowCanonicalIncompleteRules()
    {
        var evaluator = new GuardianSiteProximityEvaluator();
        var template = new GuardianSiteTemplate(
            "Bear",
            "Bear",
            string.Empty,
            new GuardianMapPoint(0, 0),
            1,
            [new GuardianPointOfInterest("p1", GuardianPoiType.Orb, 180, 40, 0)],
            [new GuardianPointOfInterest("d1", GuardianPoiType.DestructiblePanel, 180, 10, 0)],
            new Dictionary<string, GuardianMapPoint>()
        );
        EliteStatus status = StatusAt(Bearing.North, 0, inSrv: true);

        GuardianSiteProximitySnapshot? unknownPanel = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                IncludeComponentMaterials = true,
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("d1", unknownPanel?.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot? surveyedPanel = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                Survey = new GuardianSurveyData
                {
                    SiteType = "Bear",
                    ComponentMaterials = new Dictionary<string, GuardianComponentLoadout>
                    {
                        ["d1"] = new("d1", [GuardianComponentMaterial.Cell]),
                    },
                },
                IncludeComponentMaterials = true,
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("p1", surveyedPanel?.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot? rawPanelIgnoredWhenDisabled = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                Survey = new GuardianSurveyData
                {
                    SiteType = "Bear",
                    RawPointsOfInterest =
                    [
                        new GuardianPointOfInterest("x1", GuardianPoiType.DestructiblePanel, 180, 5, 0),
                        new GuardianPointOfInterest("x2", GuardianPoiType.Orb, 180, 6, 0),
                    ],
                },
                IncludeComponentMaterials = false,
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("p1", rawPanelIgnoredWhenDisabled?.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot? rawRelicMissingHeading = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                Survey = new GuardianSurveyData
                {
                    SiteType = "Bear",
                    RawPointsOfInterest = [new GuardianPointOfInterest("x3", GuardianPoiType.Relic, 180, 8, -1)],
                },
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("x3", rawRelicMissingHeading?.NearestIncompletePoint?.Point.Name);

        GuardianSiteProximitySnapshot? rawRelicWithHeading = evaluator.Evaluate(
            new GuardianSiteProximityEvaluateRequest
            {
                Status = status,
                SiteLocation = SiteLocation,
                SiteHeading = 0,
                Template = template,
                Survey = new GuardianSurveyData
                {
                    SiteType = "Bear",
                    RawPointsOfInterest = [new GuardianPointOfInterest("x3", GuardianPoiType.Relic, 180, 8, 45)],
                },
                PreferIncompleteMarkers = true,
            }
        );
        Assert.Equal("p1", rawRelicWithHeading?.NearestIncompletePoint?.Point.Name);
    }

    private static GuardianSiteTemplate Template(params GuardianPointOfInterest[] points)
    {
        return new GuardianSiteTemplate(
            "Test",
            "Test",
            string.Empty,
            new GuardianMapPoint(0, 0),
            1,
            points,
            [],
            new Dictionary<string, GuardianMapPoint>()
        );
    }

    private static EliteStatus StatusAt(Bearing bearing, double distance, bool inSrv)
    {
        double angularDistance = distance / Radius;
        double latitude = bearing switch
        {
            Bearing.North => angularDistance * 180 / Math.PI,
            Bearing.South => -angularDistance * 180 / Math.PI,
            _ => 0,
        };
        double longitude = bearing switch
        {
            Bearing.East => angularDistance * 180 / Math.PI,
            Bearing.West => -angularDistance * 180 / Math.PI,
            _ => 0,
        };
        return new EliteStatus
        {
            Flags = StatusFlags.HasLatLong | (inSrv ? StatusFlags.InSrv : StatusFlags.InMainShip),
            Latitude = latitude,
            Longitude = longitude,
            PlanetRadius = (decimal)Radius,
        };
    }

    private enum Bearing
    {
        North,
        East,
        South,
        West,
    }
}
