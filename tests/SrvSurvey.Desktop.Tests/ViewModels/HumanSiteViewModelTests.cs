using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Core.Quests;
using SrvSurvey.Core.Settlements;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

public sealed class HumanSiteViewModelTests
{
    [Fact]
    public async Task CompatibleApproachUsesLegacyVisibilityAndSuppressionRules()
    {
        var viewModel = new HumanSiteViewModel();
        EliteStatus status = OnFootStatus(0, 0, 0);

        await viewModel.ApplyUpdateAsync([Parse(Approach())], status, "foot");

        Assert.True(viewModel.ShouldShow);
        Assert.Equal("Haberlandt Survey", viewModel.SiteName);
        Assert.Equal("Agriculture · type not identified", viewModel.TemplateText);
        Assert.False(viewModel.HasKnownGeometry);

        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => notifications.Add(eventArgs.PropertyName);
        await viewModel.ApplyUpdateAsync([], null, "foot");
        Assert.Empty(notifications);

        viewModel.SetActiveBuildProjects(true);
        Assert.False(viewModel.ShouldShow);
        viewModel.SuppressForActiveBuildProjects = false;
        Assert.True(viewModel.ShouldShow);

        viewModel.UpdateStatus(status with { GuiFocus = GuiFocus.Fss });
        Assert.True(viewModel.ShouldShow);
        viewModel.UpdateStatus(status with { GuiFocus = GuiFocus.RolePanel });
        Assert.True(viewModel.ShouldShow);
        viewModel.UpdateStatus(status with { GuiFocus = GuiFocus.GalaxyMap });
        Assert.False(viewModel.ShouldShow);
    }

    [Fact]
    public async Task FootPositionAtKnownPadRequiresSettlementCommandToAlignMap()
    {
        const double radius = 6_000_000;
        const double siteHeading = 231;
        var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
        HumanSiteTemplate template = catalog.Find(HumanSiteEconomy.Extraction, 5)!;
        var origin = new SurfaceCoordinate(-12.5, 44.25);
        HumanSiteLandingPad pad = Assert.Single(template.LandingPads);
        double observerHeading = SurfaceNavigation.NormalizeDegrees(siteHeading + pad.Rotation);
        SurfaceCoordinate location = HumanSiteNavigation.GetSurfaceLocation(origin, pad.Offset, radius, siteHeading);
        var viewModel = new HumanSiteViewModel(new HumanSiteViewModelOptions { TemplateCatalog = catalog });
        EliteStatus status = OnFootStatus(location.Latitude, location.Longitude, (int)Math.Round(observerHeading)) with
        {
            PlanetRadius = (decimal)radius,
        };

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    Approach(
                        economy: "$economy_Extraction;",
                        economyLocalized: "Extraction",
                        latitude: origin.Latitude,
                        longitude: origin.Longitude
                    )
                ),
                Parse(
                    """
                    {"event":"DockingRequested","MarketID":12345,"StationType":"OnFootSettlement","LandingPads":{"Small":1,"Medium":0,"Large":0}}
                    """
                ),
            ],
            status,
            "foot"
        );

        Assert.False(viewModel.HasKnownGeometry);

        await viewModel.ApplyUpdateAsync([Parse("""{"event":"SendText","Message":".settlement"}""")], status, "foot");

        Assert.True(viewModel.HasKnownGeometry);
        Assert.Equal(5, viewModel.ActiveSite!.SubType);
        Assert.Equal("Ourea", viewModel.ActiveSite.Template!.Name);
        Assert.Equal(siteHeading, viewModel.ActiveSite.Heading!.Value, 0);
        Assert.NotNull(viewModel.MapProjection);
        Assert.NotNull(viewModel.CommanderOffset);
        Assert.InRange(viewModel.DistanceToOriginMeters, 0, 500);
        Assert.Equal(2, viewModel.Zoom);
    }

    [Fact]
    public async Task DockedShipAlignsSettlementWithoutManualCommand()
    {
        const double radius = 6_000_000;
        const double siteHeading = 231;
        var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
        HumanSiteTemplate template = catalog.Find(HumanSiteEconomy.Extraction, 5)!;
        var origin = new SurfaceCoordinate(-12.5, 44.25);
        HumanSiteLandingPad pad = Assert.Single(template.LandingPads);
        double observerHeading = SurfaceNavigation.NormalizeDegrees(siteHeading + pad.Rotation);
        SurfaceCoordinate cockpitLocation = HumanSiteNavigation.GetSurfaceLocation(
            origin,
            pad.Offset,
            radius,
            siteHeading
        );
        var status = new EliteStatus
        {
            Flags = StatusFlags.HasLatLong | StatusFlags.Docked | StatusFlags.InMainShip,
            Latitude = cockpitLocation.Latitude,
            Longitude = cockpitLocation.Longitude,
            Heading = (int)Math.Round(observerHeading),
            PlanetRadius = (decimal)radius,
        };
        var viewModel = new HumanSiteViewModel(new HumanSiteViewModelOptions { TemplateCatalog = catalog });

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    Approach(
                        economy: "$economy_Extraction;",
                        economyLocalized: "Extraction",
                        latitude: origin.Latitude,
                        longitude: origin.Longitude
                    )
                ),
                Parse(
                    """
                    {"event":"DockingRequested","MarketID":12345,"StationType":"OnFootSettlement","LandingPads":{"Small":1,"Medium":0,"Large":0}}
                    """
                ),
            ],
            status
        );

        Assert.True(viewModel.HasKnownGeometry);
        Assert.Equal(siteHeading, viewModel.ActiveSite!.Heading!.Value, 0);
    }

    [Fact]
    public async Task QuestLocationsAndRoutesAreProjectedOntoAlignedSettlement()
    {
        const double radius = 6_000_000;
        const double siteHeading = 231;
        var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
        HumanSiteTemplate template = catalog.Find(HumanSiteEconomy.Extraction, 5)!;
        var origin = new SurfaceCoordinate(-12.5, 44.25);
        HumanSiteLandingPad pad = Assert.Single(template.LandingPads);
        double observerHeading = SurfaceNavigation.NormalizeDegrees(siteHeading + pad.Rotation);
        SurfaceCoordinate current = HumanSiteNavigation.GetSurfaceLocation(origin, pad.Offset, radius, siteHeading);
        SurfaceCoordinate routeEnd = HumanSiteNavigation.GetSurfaceLocation(
            origin,
            new HumanSiteMapPoint(40, 75),
            radius,
            siteHeading
        );
        EliteStatus status = OnFootStatus(current.Latitude, current.Longitude, (int)Math.Round(observerHeading)) with
        {
            PlanetRadius = (decimal)radius,
        };
        var viewModel = new HumanSiteViewModel(new HumanSiteViewModelOptions { TemplateCatalog = catalog });
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    Approach(
                        economy: "$economy_Extraction;",
                        economyLocalized: "Extraction",
                        latitude: origin.Latitude,
                        longitude: origin.Longitude
                    )
                ),
                Parse(
                    """
                    {"event":"DockingRequested","MarketID":12345,"StationType":"OnFootSettlement","LandingPads":{"Small":1,"Medium":0,"Large":0}}
                    """
                ),
                Parse("""{"event":"SendText","Message":".settlement"}"""),
            ],
            status,
            "foot"
        );

        viewModel.UpdateQuests([
            CreateQuestSnapshot(
                new Dictionary<string, string>
                {
                    ["Target"] = string.Create(
                        global::System.Globalization.CultureInfo.InvariantCulture,
                        $"{origin.Latitude:R},{origin.Longitude:R},500"
                    ),
                    ["Invalid"] = "not-a-location",
                },
                [
                    new RavenQuestRoute
                    {
                        Id = "approach",
                        Width = 2.5,
                        Waypoints =
                        [
                            [origin.Latitude, origin.Longitude],
                            [routeEnd.Latitude, routeEnd.Longitude],
                        ],
                    },
                    new RavenQuestRoute
                    {
                        Id = "invalid",
                        Width = double.NaN,
                        Waypoints =
                        [
                            [999, 999],
                            [998, 998],
                        ],
                    },
                ],
                new HashSet<string>(["Haberlandt Survey"])
            ),
        ]);

        Assert.True(viewModel.IsQuestTagged);
        HumanSiteQuestMarker marker = Assert.Single(viewModel.QuestMarkers);
        Assert.Equal("Target", marker.Name);
        Assert.InRange(marker.Offset.X, -0.01, 0.01);
        Assert.InRange(marker.Offset.Y, -0.01, 0.01);
        Assert.True(marker.IsWithinTarget);
        HumanSiteQuestRoute route = Assert.Single(viewModel.QuestRoutes);
        Assert.Equal("approach", route.Id);
        Assert.Equal(2.5, route.Width);
        Assert.Equal(2, route.Waypoints.Count);
        Assert.InRange(route.Waypoints[1].X, 39.99, 40.01);
        Assert.InRange(route.Waypoints[1].Y, 74.99, 75.01);
    }

    [Fact]
    public void AutomaticAndManualZoomMatchLegacyModePrecedence()
    {
        var viewModel = new HumanSiteViewModel();
        EliteStatus exterior = OnFootStatus(0, 0, 0);

        viewModel.UpdateStatus(exterior);
        Assert.Equal(2, viewModel.Zoom);
        viewModel.UpdateStatus(exterior with { Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet });
        Assert.Equal(4, viewModel.Zoom);
        viewModel.UpdateStatus(exterior with { SelectedWeapon = "$humanoid_companalyser_name;" });
        Assert.Equal(6, viewModel.Zoom);

        viewModel.AdjustZoom(zoomIn: false);
        Assert.False(viewModel.AutoZoom);
        Assert.Equal(5.8, viewModel.Zoom);
        viewModel.EnableAutomaticZoom();
        Assert.True(viewModel.AutoZoom);
        Assert.Equal(6, viewModel.Zoom);
    }

    [Fact]
    public async Task DockingDenialAndPoiSettingsAreExposedToOverlay()
    {
        var viewModel = new HumanSiteViewModel();
        EliteStatus status = OnFootStatus(0, 0, 0);
        await viewModel.ApplyUpdateAsync(
            [Parse(Approach()), Parse("""{"event":"DockingDenied","MarketID":12345,"Reason":"NoSpace"}""")],
            status,
            "foot"
        );

        Assert.True(viewModel.HasDockingStatus);
        Assert.Equal("Docking denied · NoSpace", viewModel.DockingStatusText);

        viewModel.ShowMedkits = false;
        viewModel.ShowBatteries = false;
        viewModel.ShowDataTerminals = false;
        Assert.False(viewModel.ShowMedkits);
        Assert.False(viewModel.ShowBatteries);
        Assert.False(viewModel.ShowDataTerminals);
    }

    [Fact]
    public async Task SettlementMapTracksShipSrvAndDismissalBoundary()
    {
        const double radius = 6_000_000;
        const double siteHeading = 231;
        var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
        HumanSiteTemplate template = catalog.Find(HumanSiteEconomy.Extraction, 5)!;
        var origin = new SurfaceCoordinate(-12.5, 44.25);
        HumanSiteLandingPad pad = Assert.Single(template.LandingPads);
        double observerHeading = SurfaceNavigation.NormalizeDegrees(siteHeading + pad.Rotation);
        SurfaceCoordinate shipLocation = HumanSiteNavigation.GetSurfaceLocation(
            origin,
            pad.Offset,
            radius,
            siteHeading
        );
        EliteStatus landedStatus = OnFootStatus(
            shipLocation.Latitude,
            shipLocation.Longitude,
            (int)Math.Round(observerHeading)
        ) with
        {
            PlanetRadius = (decimal)radius,
        };
        var viewModel = new HumanSiteViewModel(new HumanSiteViewModelOptions { TemplateCatalog = catalog });
        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    Approach(
                        economy: "$economy_Extraction;",
                        economyLocalized: "Extraction",
                        latitude: origin.Latitude,
                        longitude: origin.Longitude
                    )
                ),
                Parse(
                    """
                    {"event":"DockingRequested","MarketID":12345,"StationType":"OnFootSettlement","LandingPads":{"Small":1,"Medium":0,"Large":0}}
                    """
                ),
                Parse(
                    $$"""
                    {"event":"Touchdown","Latitude":{{shipLocation.Latitude}},"Longitude":{{shipLocation.Longitude}}}
                    """
                ),
                Parse("""{"event":"SendText","Message":".settlement"}"""),
            ],
            landedStatus,
            "sidewinder"
        );

        Assert.NotNull(viewModel.ShipOffset);
        Assert.False(viewModel.HasShipDeparted);
        Assert.True(viewModel.ShowShipDismissalBoundary);

        SurfaceCoordinate distantLocation = HumanSiteNavigation.GetSurfaceLocation(
            shipLocation,
            new HumanSiteMapPoint(0, 1_900),
            radius,
            siteHeading: 0
        );
        viewModel.UpdateStatus(
            landedStatus with
            {
                Latitude = distantLocation.Latitude,
                Longitude = distantLocation.Longitude,
            }
        );
        Assert.InRange(viewModel.DistanceToShipMeters, 1_899, 1_901);
        Assert.True(viewModel.ShowShipDismissalWarning);

        await viewModel.ApplyUpdateAsync(
            [Parse("""{"event":"Disembark","SRV":true}""")],
            landedStatus with
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.InSrv,
                Flags2 = StatusFlags2.None,
            },
            "sidewinder"
        );
        Assert.NotNull(viewModel.SrvOffset);

        await viewModel.ApplyUpdateAsync([Parse("""{"event":"Liftoff"}""")], landedStatus, "sidewinder");
        Assert.True(viewModel.HasShipDeparted);
        Assert.False(viewModel.ShowShipDismissalBoundary);
        Assert.False(viewModel.ShowShipDismissalWarning);
    }

    [Fact]
    public async Task SettlementActivityProcessesTerminalPersistsDotsAndCompletesSurvey()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-human-activity-view-model-{Guid.NewGuid():N}");
        try
        {
            const double radius = 6_000_000;
            const double siteHeading = 231;
            var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
            HumanSiteTemplate template = catalog.Find(HumanSiteEconomy.Extraction, 5)!;
            var origin = new SurfaceCoordinate(-12.5, 44.25);
            HumanSiteLandingPad pad = Assert.Single(template.LandingPads);
            double padHeading = SurfaceNavigation.NormalizeDegrees(siteHeading + pad.Rotation);
            SurfaceCoordinate padLocation = HumanSiteNavigation.GetSurfaceLocation(
                origin,
                pad.Offset,
                radius,
                siteHeading
            );
            var viewModel = new HumanSiteViewModel(
                new HumanSiteViewModelOptions
                {
                    MaterialStore = new HumanSiteMaterialStore(root),
                    TemplateCatalog = catalog,
                }
            );
            viewModel.UpdateContext("F123", "Drew", "Test", 42, null);
            viewModel.TrackMaterialCollection = true;
            await viewModel.ApplyUpdateAsync(
                [
                    Parse(
                        Approach(
                            economy: "$economy_Extraction;",
                            economyLocalized: "Extraction",
                            latitude: origin.Latitude,
                            longitude: origin.Longitude
                        )
                    ),
                    Parse(
                        """
                        {"event":"DockingRequested","MarketID":12345,"StationType":"OnFootSettlement","LandingPads":{"Small":1,"Medium":0,"Large":0}}
                        """
                    ),
                    Parse("""{"event":"SendText","Message":".settlement"}"""),
                ],
                OnFootStatus(padLocation.Latitude, padLocation.Longitude, (int)Math.Round(padHeading)) with
                {
                    PlanetRadius = (decimal)radius,
                },
                "foot"
            );
            HumanSitePointOfInterest terminal = template.DataTerminals[0];
            SurfaceCoordinate terminalLocation = HumanSiteNavigation.GetSurfaceLocation(
                origin,
                terminal.Offset,
                radius,
                siteHeading
            );

            await viewModel.ApplyUpdateAsync(
                [
                    Parse(
                        """
                        {"event":"BackpackChange","Added":[{"Name":"opinionpolls","Name_Localised":"Opinion Polls","Count":1,"Type":"Data"}]}
                        """
                    ),
                ],
                OnFootStatus(terminalLocation.Latitude, terminalLocation.Longitude, (int)siteHeading) with
                {
                    PlanetRadius = (decimal)radius,
                },
                "foot"
            );

            Assert.Contains(terminal.Offset, viewModel.ProcessedTerminalOffsets);
            Assert.Same(viewModel.ProcessedTerminalOffsets, viewModel.ProcessedTerminalOffsets);
            Assert.Single(viewModel.CollectedMaterials);
            Assert.Equal(1, viewModel.CollectedMaterialLocationCount);
            var context = new HumanSiteMaterialContext("F123", viewModel.ActiveSite!);
            var store = new HumanSiteMaterialStore(root);
            HumanSiteMaterialLoadResult saved = await store.LoadActiveAsync(context);
            Assert.True(saved.IsActive);
            Assert.Single(saved.Survey!.Materials);

            await viewModel.ApplyUpdateAsync([Parse("""{"event":"SendText","Message":".stop"}""")], null, "foot");

            Assert.Equal("Settlement material survey completed.", viewModel.StatusMessage);
            Assert.False((await store.LoadActiveAsync(context)).Exists);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ThreatCommandPersistsWithoutEnablingMaterialTracking()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-human-threat-view-model-{Guid.NewGuid():N}");
        try
        {
            var store = new HumanSiteMaterialStore(root);
            var viewModel = new HumanSiteViewModel(new HumanSiteViewModelOptions { MaterialStore = store });
            viewModel.UpdateContext("F123", "Drew", "Test", 42, null);
            await viewModel.ApplyUpdateAsync([Parse(Approach())], OnFootStatus(0, 0, 0), "foot");

            await viewModel.ApplyUpdateAsync([Parse("""{"event":"SendText","Message":".threat 2"}""")], null, "foot");

            Assert.False(viewModel.TrackMaterialCollection);
            Assert.True(viewModel.HasThreatLevel);
            Assert.Equal(2, viewModel.ThreatLevel);
            Assert.Equal("Threat level 2 · full shield", viewModel.ThreatLevelText);
            HumanSiteMaterialLoadResult loaded = await store.LoadActiveAsync(
                new HumanSiteMaterialContext("F123", viewModel.ActiveSite!)
            );
            Assert.Equal(2, loaded.Survey!.ThreatLevel);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task CanonnGeometryLoadsForALiveApproachWithoutReplacingJournalIdentity()
    {
        var client = new StubCanonnClient(new CanonnHumanSiteLookupResult([CreateCanonnKnowledge()], []));
        var publisher = new StubCanonnPublisher();
        var viewModel = new HumanSiteViewModel(
            new HumanSiteViewModelOptions
            {
                TemplateCatalog = HumanSiteTemplateCatalog.LoadEmbedded(),
                CanonnClient = client,
                UseExternalData = () => true,
                CanonnPublisher = publisher,
                PublishCanonnGeometry = () => true,
            }
        );

        await viewModel.ApplyUpdateAsync([Parse(Approach())], OnFootStatus(0, 0, 0), "foot");

        Assert.Equal(1, client.RequestCount);
        Assert.Equal(42, client.SystemAddress);
        Assert.Equal("Haberlandt Survey", viewModel.SiteName);
        Assert.Equal(4, viewModel.ActiveSite!.SubType);
        Assert.Equal(275, viewModel.ActiveSite.Heading);
        Assert.Equal("Fornax", viewModel.ActiveSite.Template!.Name);
        Assert.Contains("Canonn", viewModel.StatusMessage);
        Assert.Empty(publisher.Submissions);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task CanonnGeometryRespectsPrivacyAndBootstrapGates(bool externalDataEnabled, bool allowExternalData)
    {
        var client = new StubCanonnClient(new CanonnHumanSiteLookupResult([CreateCanonnKnowledge()], []));
        var viewModel = new HumanSiteViewModel(
            new HumanSiteViewModelOptions { CanonnClient = client, UseExternalData = () => externalDataEnabled }
        );

        await viewModel.ApplyUpdateAsync([Parse(Approach())], OnFootStatus(0, 0, 0), "foot", allowExternalData);

        Assert.Equal(0, client.RequestCount);
        Assert.False(viewModel.HasKnownGeometry);
    }

    [Fact]
    public async Task CanonnFailureDoesNotInterruptJournalProcessing()
    {
        var client = new StubCanonnClient(new HttpRequestException("offline"));
        var viewModel = new HumanSiteViewModel(
            new HumanSiteViewModelOptions { CanonnClient = client, UseExternalData = () => true }
        );

        await viewModel.ApplyUpdateAsync([Parse(Approach())], OnFootStatus(0, 0, 0), "foot");

        Assert.NotNull(viewModel.ActiveSite);
        Assert.Contains("unavailable", viewModel.StatusMessage);
    }

    [Fact]
    public async Task LoadedGeometryRetainsItsProvenanceAfterApproachSave()
    {
        string root = Path.Combine(Path.GetTempPath(), $"SrvSurvey-human-provenance-{Guid.NewGuid():N}");
        try
        {
            var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
            var seed = new HumanSiteLiveState(catalog);
            seed.Apply(Parse(Approach()));
            HumanSiteLiveSnapshot site = seed.CurrentSite! with
            {
                SubType = 4,
                Template = catalog.Find(HumanSiteEconomy.Agriculture, 4),
                Heading = 275,
            };
            var context = new HumanSiteKnowledgeContext("F123", "Drew", "Test", 42, null, 6_000_000);
            var store = new HumanSiteKnowledgeStore(root);
            await store.SaveAsync(context, site, HumanSiteGeometrySource.AutoDock);
            var viewModel = new HumanSiteViewModel(
                new HumanSiteViewModelOptions { KnowledgeStore = store, TemplateCatalog = catalog }
            );
            viewModel.UpdateContext("F123", "Drew", "Test", 42, null);

            await viewModel.ApplyUpdateAsync([Parse(Approach())], OnFootStatus(0, 0, 0), "foot");

            HumanSiteKnowledgeLoadResult reloaded = await store.LoadAsync(context, 12345);
            Assert.Equal(HumanSiteGeometrySource.AutoDock, reloaded.Knowledge!.GeometrySource);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task NewlyInferredLiveGeometryPublishesOnlyAfterConsent()
    {
        const double radius = 6_000_000;
        const double siteHeading = 231;
        var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
        HumanSiteTemplate template = catalog.Find(HumanSiteEconomy.Extraction, 5)!;
        var origin = new SurfaceCoordinate(-12.5, 44.25);
        HumanSiteLandingPad pad = Assert.Single(template.LandingPads);
        double observerHeading = SurfaceNavigation.NormalizeDegrees(siteHeading + pad.Rotation);
        SurfaceCoordinate cockpitLocation = HumanSiteNavigation.GetSurfaceLocation(
            origin,
            pad.Offset,
            radius,
            siteHeading
        );
        var status = new EliteStatus
        {
            Timestamp = DateTimeOffset.Parse(
                "2026-07-25T12:00:00Z",
                global::System.Globalization.CultureInfo.InvariantCulture
            ),
            Flags = StatusFlags.HasLatLong | StatusFlags.Docked | StatusFlags.InMainShip,
            Latitude = cockpitLocation.Latitude,
            Longitude = cockpitLocation.Longitude,
            Heading = (int)Math.Round(observerHeading),
            PlanetRadius = (decimal)radius,
        };
        var publisher = new StubCanonnPublisher();
        CanonnHumanSitePublicationResult? reported = null;
        var viewModel = new HumanSiteViewModel(
            new HumanSiteViewModelOptions
            {
                TemplateCatalog = catalog,
                CanonnPublisher = publisher,
                PublishCanonnGeometry = () => true,
                ReportCanonnPublication = result => reported = result,
                ClientVersion = new Version(2, 0, 95, 0),
            }
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    Approach(
                        economy: "$economy_Extraction;",
                        economyLocalized: "Extraction",
                        latitude: origin.Latitude,
                        longitude: origin.Longitude
                    )
                ),
                Parse(
                    """
                    {"event":"DockingRequested","MarketID":12345,"StationType":"OnFootSettlement","LandingPads":{"Small":1,"Medium":0,"Large":0}}
                    """
                ),
            ],
            status,
            "sidewinder"
        );

        CanonnHumanSiteSubmission submission = Assert.Single(publisher.Submissions);
        Assert.Equal(new Version(2, 0, 95, 0), submission.ClientVersion);
        Assert.Equal(HumanSiteGeometrySource.AutoDock, submission.GeometrySource);
        Assert.Equal("sidewinder", submission.CommanderVehicle);
        Assert.Equal(siteHeading, submission.Heading, 0);
        Assert.Same(submission, reported!.Published);
        Assert.Contains("Uploaded", viewModel.StatusMessage);

        await viewModel.ApplyUpdateAsync(
            [Parse("""{"event":"DockingGranted","MarketID":12345,"LandingPad":1}""")],
            status,
            "sidewinder"
        );
        Assert.Single(publisher.Submissions);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SettlementPublicationRespectsConsentAndBootstrapGates(bool consent, bool allowPublishing)
    {
        const double radius = 6_000_000;
        const double siteHeading = 231;
        var catalog = HumanSiteTemplateCatalog.LoadEmbedded();
        HumanSiteTemplate template = catalog.Find(HumanSiteEconomy.Extraction, 5)!;
        var origin = new SurfaceCoordinate(-12.5, 44.25);
        HumanSiteLandingPad pad = Assert.Single(template.LandingPads);
        double heading = SurfaceNavigation.NormalizeDegrees(siteHeading + pad.Rotation);
        SurfaceCoordinate location = HumanSiteNavigation.GetSurfaceLocation(origin, pad.Offset, radius, siteHeading);
        var publisher = new StubCanonnPublisher();
        var viewModel = new HumanSiteViewModel(
            new HumanSiteViewModelOptions
            {
                TemplateCatalog = catalog,
                CanonnPublisher = publisher,
                PublishCanonnGeometry = () => consent,
            }
        );

        await viewModel.ApplyUpdateAsync(
            [
                Parse(
                    Approach(
                        economy: "$economy_Extraction;",
                        economyLocalized: "Extraction",
                        latitude: origin.Latitude,
                        longitude: origin.Longitude
                    )
                ),
                Parse(
                    """
                    {"event":"DockingRequested","MarketID":12345,"StationType":"OnFootSettlement","LandingPads":{"Small":1,"Medium":0,"Large":0}}
                    """
                ),
            ],
            new EliteStatus
            {
                Flags = StatusFlags.HasLatLong | StatusFlags.Docked | StatusFlags.InMainShip,
                Latitude = location.Latitude,
                Longitude = location.Longitude,
                Heading = (int)Math.Round(heading),
                PlanetRadius = (decimal)radius,
            },
            "sidewinder",
            allowPublishing
        );

        Assert.Empty(publisher.Submissions);
    }

    [Fact]
    public async Task GovernmentDisplayAndCriminalFlagsHandleLawAndDisorderRename()
    {
        var viewModel = new HumanSiteViewModel();
        Assert.Equal(string.Empty, viewModel.GovernmentText);
        Assert.False(viewModel.IsAnarchy);
        Assert.False(viewModel.IsCriminal);

        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, eventArgs) => notifications.Add(eventArgs.PropertyName);
        EliteStatus status = OnFootStatus(0, 0, 0);

        await viewModel.ApplyUpdateAsync(
            [Parse(Approach(government: "$government_Anarchy;", governmentLocalized: "Criminal"))],
            status,
            "foot"
        );
        Assert.Equal(EliteSystemSecurity.CriminalGovernment, viewModel.GovernmentText);
        Assert.True(viewModel.IsAnarchy);
        Assert.True(viewModel.IsCriminal);
        Assert.Contains(nameof(HumanSiteViewModel.GovernmentText), notifications);
        Assert.Contains(nameof(HumanSiteViewModel.IsAnarchy), notifications);
        Assert.Contains(nameof(HumanSiteViewModel.IsCriminal), notifications);

        await viewModel.ApplyUpdateAsync(
            [Parse(Approach(government: "$government_Anarchy;", governmentLocalized: ""))],
            status,
            "foot"
        );
        Assert.Equal(EliteSystemSecurity.CriminalGovernment, viewModel.GovernmentText);
        Assert.True(viewModel.IsAnarchy);
        Assert.True(viewModel.IsCriminal);

        await viewModel.ApplyUpdateAsync(
            [Parse(Approach(government: "$government_Anarchy;", governmentLocalized: "Anarchy"))],
            status,
            "foot"
        );
        Assert.Equal("Anarchy", viewModel.GovernmentText);
        Assert.True(viewModel.IsAnarchy);
        Assert.True(viewModel.IsCriminal);

        await viewModel.ApplyUpdateAsync(
            [Parse(Approach(government: "", governmentLocalized: "Criminal"))],
            status,
            "foot"
        );
        Assert.Equal(EliteSystemSecurity.CriminalGovernment, viewModel.GovernmentText);
        Assert.True(viewModel.IsAnarchy);
        Assert.True(viewModel.IsCriminal);

        await viewModel.ApplyUpdateAsync(
            [Parse(Approach(government: "$government_Democracy;", governmentLocalized: "Democracy"))],
            status,
            "foot"
        );
        Assert.Equal("Democracy", viewModel.GovernmentText);
        Assert.False(viewModel.IsAnarchy);
        Assert.False(viewModel.IsCriminal);

        await viewModel.ApplyUpdateAsync([Parse(Approach(government: "", governmentLocalized: ""))], status, "foot");
        Assert.Equal(string.Empty, viewModel.GovernmentText);
        Assert.False(viewModel.IsAnarchy);
        Assert.False(viewModel.IsCriminal);
    }

    private static EliteStatus OnFootStatus(double latitude, double longitude, int heading)
    {
        return new EliteStatus
        {
            Flags = StatusFlags.HasLatLong,
            Flags2 = StatusFlags2.OnFoot | StatusFlags2.OnFootOnPlanet | StatusFlags2.OnFootExterior,
            GuiFocus = GuiFocus.NoFocus,
            Latitude = latitude,
            Longitude = longitude,
            Heading = heading,
            PlanetRadius = 6_000_000,
        };
    }

    private static string Approach(
        string economy = "$economy_Agri;",
        string economyLocalized = "Agriculture",
        double latitude = 0,
        double longitude = 0,
        string government = "$government_Democracy;",
        string governmentLocalized = "Democracy"
    )
    {
        return $$"""
            {"timestamp":"2026-07-25T03:00:00Z","event":"ApproachSettlement","Name":"Haberlandt Survey","Name_Localised":"Haberlandt Survey","MarketID":12345,"SystemAddress":42,"BodyID":3,"BodyName":"Test 1","Latitude":{{latitude}},"Longitude":{{longitude}},"StationEconomy":"{{economy}}","StationEconomy_Localised":"{{economyLocalized}}","StationFaction":{"Name":"Raven Colonial","FactionState":"War"},"StationGovernment":"{{government}}","StationGovernment_Localised":"{{governmentLocalized}}","StationServices":["dock","refuel"]}
            """;
    }

    private static JournalEventEnvelope Parse(string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? value, out string? error), error);
        return Assert.IsType<JournalEventEnvelope>(value);
    }

    private static HumanSiteKnowledge CreateCanonnKnowledge()
    {
        return new HumanSiteKnowledge(
            "Remote name",
            12345,
            42,
            3,
            HumanSiteEconomy.Agriculture,
            "$economy_Agri;",
            new HumanSiteSurfaceLocation(0, 0),
            4,
            275,
            new HumanSiteLandingPads(2, 0, 1),
            HumanSiteGeometrySource.AutoDock
        );
    }

    private static QuestRuntimeSnapshot CreateQuestSnapshot(
        IReadOnlyDictionary<string, string> locations,
        IReadOnlyList<RavenQuestRoute> routes,
        IReadOnlySet<string>? tags = null
    )
    {
        return new QuestRuntimeSnapshot(
            new RavenQuestReference("Raven", "settlement-map", 1),
            "Settlement map quest",
            null,
            false,
            false,
            null,
            0,
            new Dictionary<string, string>(),
            new Dictionary<string, string>(),
            [],
            tags ?? new HashSet<string>(),
            locations,
            routes
        );
    }

    private sealed class StubCanonnClient : ICanonnHumanSiteClient
    {
        private readonly CanonnHumanSiteLookupResult? result;
        private readonly Exception? exception;

        public StubCanonnClient(CanonnHumanSiteLookupResult result)
        {
            this.result = result;
        }

        public StubCanonnClient(Exception exception)
        {
            this.exception = exception;
        }

        public int RequestCount { get; private set; }

        public long SystemAddress { get; private set; }

        public Task<CanonnHumanSiteLookupResult> GetStationsAsync(
            long systemAddress,
            CancellationToken cancellationToken = default
        )
        {
            RequestCount++;
            SystemAddress = systemAddress;
            return exception is null
                ? Task.FromResult(result!)
                : Task.FromException<CanonnHumanSiteLookupResult>(exception);
        }
    }

    private sealed class StubCanonnPublisher : ICanonnHumanSitePublisher
    {
        public List<CanonnHumanSiteSubmission> Submissions { get; } = [];

        public Task<string> PublishStationAsync(
            CanonnHumanSiteSubmission submission,
            CancellationToken cancellationToken = default
        )
        {
            Submissions.Add(submission);
            return Task.FromResult("accepted");
        }
    }
}
