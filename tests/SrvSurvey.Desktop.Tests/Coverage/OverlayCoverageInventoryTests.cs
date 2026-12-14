using System.Text.RegularExpressions;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Infrastructure;

namespace SrvSurvey.Desktop.Tests.Coverage;

[Trait("Category", "SourceContract")]
public sealed partial class OverlayCoverageInventoryTests
{
    private static readonly IReadOnlyDictionary<string, string> PreviewProductionWindows = new Dictionary<
        string,
        string
    >(StringComparer.Ordinal)
    {
        ["PlotBioStatus"] = "BiologyStatusOverlayWindow.axaml",
        ["PlotBioSystem"] = "BiologySurveyOverlayWindow.axaml",
        ["PlotBodyInfo"] = "BodyInformationOverlayWindow.axaml",
        ["PlotBuildCommodities"] = "ColonizationCommodityOverlayWindow.axaml",
        ["PlotColonizationWishList"] = "ColonizationWishListOverlayWindow.axaml",
        ["PlotFlightWarning"] = "FlightWarningOverlayWindow.axaml",
        ["PlotFloatie"] = "NotificationOverlayWindow.axaml",
        ["PlotFootCombat"] = "FootCombatOverlayWindow.axaml",
        ["PlotFSS"] = "LastFssBodyOverlayWindow.axaml",
        ["PlotFSSInfo"] = "FssInfoOverlayWindow.axaml",
        ["PlotGalMap"] = "GalaxyMapOverlayWindow.axaml",
        ["PlotExplorationPois"] = "ExplorationPoiOverlayWindow.axaml",
        ["PlotMiningNotifications"] = "MiningActivityOverlayWindow.axaml",
        ["PlotMiningSession"] = "MiningSessionOverlayWindow.axaml",
        ["PlotMiningMissions"] = "MiningMissionsOverlayWindow.axaml",
        ["PlotMiningCargo"] = "MiningCargoOverlayWindow.axaml",
        ["PlotMiningReference"] = "MiningReferenceOverlayWindow.axaml",
        ["PlotMiningFiregroups"] = "MiningActivityOverlayWindow.axaml",
        ["PlotMiningWarning"] = "MiningWarningOverlayWindow.axaml",
        ["PlotSurfaceMining"] = "SurfaceMiningOverlayWindow.axaml",
        ["PlotMineMap"] = "MineMapOverlayWindow.axaml",
        ["PlotSurfaceMiningSurvey"] = "SurfaceMiningSurveyOverlayWindow.axaml",
        ["PlotGrounded"] = "SurfaceSurveyOverlayWindow.axaml",
        ["PlotGuardians"] = "GuardianOverlayWindow.axaml",
        ["PlotGuardianStatus"] = "GuardianStatusOverlayWindow.axaml",
        ["PlotGuardianSystem"] = "GuardianSystemOverlayWindow.axaml",
        ["PlotHumanSite"] = "HumanSiteOverlayWindow.axaml",
        ["PlotJumpInfo"] = "JumpInfoOverlayWindow.axaml",
        ["PlotFleetCarrierRoute"] = "FleetCarrierRouteOverlayWindow.axaml",
        ["PlotSquadronCarrierRoute"] = "FleetCarrierRouteOverlayWindow.axaml",
        ["PlotRouteBio"] = "RouteBioOverlayWindow.axaml",
        ["PlotMassacre"] = "MassacreMissionsOverlayWindow.axaml",
        ["PlotMiniTrack"] = "MiniTrackOverlayWindow.axaml",
        ["PlotMultiGameCommander"] = "MultiGameCommanderOverlayWindow.axaml",
        ["PlotPriorScans"] = "PriorScansOverlayWindow.axaml",
        ["PlotPulse"] = "PulseOverlayWindow.axaml",
        ["PlotQuestMini"] = "QuestIndicatorOverlayWindow.axaml",
        ["PlotRamTah"] = "RamTahOverlayWindow.axaml",
        ["PlotSphericalSearch"] = "SphericalSearchOverlayWindow.axaml",
        ["PlotStationInfo"] = "StationInfoOverlayWindow.axaml",
        ["PlotSysStatus"] = "SystemStatusOverlayWindow.axaml",
        ["PlotTrackTarget"] = "GroundTargetOverlayWindow.axaml",
    };

    private static readonly OverlayMapping[] Mappings =
    [
        Map(
            "PlotBase",
            [
                "src/SrvSurvey.Desktop/Platform/Overlay/CombinedOverlayPresentationController.cs",
                "src/SrvSurvey.Desktop/Platform/Overlay/OverlayPresentationMode.cs",
                "src/SrvSurvey.Desktop/Platform/Overlay/OverlayPresentationSession.cs",
                "src/SrvSurvey.Desktop/Platform/Overlay/OverlayPlatformService.cs",
                "src/SrvSurvey.Desktop/Platform/Overlay/OverlayWindowRegistry.cs",
                "src/SrvSurvey.Desktop/Platform/Overlay/X11OverlayWindowManagerPolicy.cs",
            ],
            [
                "tests/SrvSurvey.Desktop.Tests/Platform/CombinedOverlayProjectionTests.cs",
                "tests/SrvSurvey.Desktop.Tests/Platform/OverlayPlatformCapabilitiesTests.cs",
                "tests/SrvSurvey.Desktop.Tests/Platform/OverlayPresentationModeSelectorTests.cs",
                "tests/SrvSurvey.Desktop.Tests/Platform/OverlayWindowPlacementTests.cs",
                "tests/SrvSurvey.Desktop.Tests/Platform/X11OverlayWindowManagerPolicyTests.cs",
            ]
        ),
        Map(
            "PlotBioStatus",
            [
                "src/SrvSurvey.Desktop/BiologyStatusOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/BiologyStatusOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/BiologyStatusViewModelTests.cs"]
        ),
        Map(
            "PlotBioSystem",
            [
                "src/SrvSurvey.Desktop/BiologySurveyOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/BiologySurveyOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SystemSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotBodyInfo",
            [
                "src/SrvSurvey.Desktop/BodyInformationOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/BodyInformationOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SystemSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotBuildCommodities",
            ["src/SrvSurvey.Desktop/ColonizationCommodityOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/ColonizationCommodityOverlayViewModelTests.cs"]
        ),
        Map(
            "PlotColonizationWishList",
            [
                "src/SrvSurvey.Desktop/ColonizationWishListOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/ColonizationWishListOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/Presentation/ColonizationWishListOverlayTests.cs"]
        ),
        Map(
            "PlotFlightWarning",
            ["src/SrvSurvey.Desktop/FlightWarningOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SystemSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotFloatie",
            ["src/SrvSurvey.Desktop/NotificationOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/NotificationViewModelTests.cs"]
        ),
        Map(
            "PlotFootCombat",
            ["src/SrvSurvey.Desktop/FootCombatOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/CombatViewModelTests.cs"]
        ),
        Map(
            "PlotFSS",
            ["src/SrvSurvey.Desktop/LastFssBodyOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SystemSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotFSSInfo",
            ["src/SrvSurvey.Desktop/FssInfoOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SystemSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotGalMap",
            ["src/SrvSurvey.Desktop/GalaxyMapOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/GalaxyMapOverlayViewModelTests.cs"]
        ),
        Map(
            "PlotExplorationPois",
            [
                "src/SrvSurvey.Desktop/ExplorationPoiOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/ExplorationPoiOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/ExplorationPoiViewModelTests.cs"]
        ),
        Map(
            "PlotGrounded",
            ["src/SrvSurvey.Desktop/SurfaceSurveyOverlayWindow.axaml"],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/SurfaceSurveyOverlayViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/SurfaceSurveyViewModelTests.cs",
            ]
        ),
        Map(
            "PlotGuardians",
            [
                "src/SrvSurvey.Desktop/GuardianOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/GuardianSiteOverlayPresentation.axaml",
            ],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/GuardianOverlayViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/GuardianViewModelTests.cs",
            ]
        ),
        Map(
            "PlotGuardianStatus",
            [
                "src/SrvSurvey.Desktop/GuardianStatusOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/GuardianStatusOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/GuardianViewModelTests.cs"]
        ),
        Map(
            "PlotGuardianSystem",
            [
                "src/SrvSurvey.Desktop/GuardianSystemOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/GuardianSystemOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/GuardianViewModelTests.cs"]
        ),
        Map(
            "PlotHumanSite",
            ["src/SrvSurvey.Desktop/HumanSiteOverlayWindow.axaml"],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/HumanSiteOverlayViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/HumanSiteViewModelTests.cs",
            ]
        ),
        Map(
            "PlotJumpInfo",
            ["src/SrvSurvey.Desktop/JumpInfoOverlayWindow.axaml"],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/JumpInfoOverlayViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/JumpInfoViewModelTests.cs",
            ]
        ),
        Map(
            "PlotFleetCarrierRoute",
            ["src/SrvSurvey.Desktop/FleetCarrierRouteOverlayWindow.axaml"],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/FleetCarrierRouteOverlayViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/FleetCarrierJumpCountdownTrackerTests.cs",
            ]
        ),
        Map(
            "PlotSquadronCarrierRoute",
            ["src/SrvSurvey.Desktop/FleetCarrierRouteOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/Presentation/SquadronCarrierRoutesPresentationTests.cs"]
        ),
        Map(
            "PlotRouteBio",
            [
                "src/SrvSurvey.Desktop/RouteBioOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/Controls/RouteBioTargetRow.axaml",
                "src/SrvSurvey.Desktop/Controls/RouteBioTargetList.axaml",
            ],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/RouteWorkspaceViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/OverlayPositionPreviewViewModelTests.cs",
            ]
        ),
        Map(
            "PlotMassacre",
            ["src/SrvSurvey.Desktop/MassacreMissionsOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/CombatViewModelTests.cs"]
        ),
        Map(
            "PlotMiningNotifications",
            [
                "src/SrvSurvey.Desktop/MiningActivityOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiningActivityOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/MiningWorkspaceViewModelTests.cs"]
        ),
        Map(
            "PlotMiningSession",
            [
                "src/SrvSurvey.Desktop/MiningSessionOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiningSessionOverlayPresentation.axaml",
            ],
            [
                "tests/SrvSurvey.Desktop.Tests/Presentation/MiningSessionOverlayPresentationTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/MiningWorkspaceViewModelTests.Session.cs",
            ]
        ),
        Map(
            "PlotMiningMissions",
            [
                "src/SrvSurvey.Desktop/MiningMissionsOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiningMissionsOverlayPresentation.axaml",
            ],
            [
                "tests/SrvSurvey.Desktop.Tests/Presentation/MiningMissionsPresentationTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/MiningWorkspaceViewModelTests.Missions.cs",
            ]
        ),
        Map(
            "PlotMiningCargo",
            [
                "src/SrvSurvey.Desktop/MiningCargoOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiningCargoOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/MiningWorkspaceViewModelTests.cs"]
        ),
        Map(
            "PlotMiningFiregroups",
            [
                "src/SrvSurvey.Desktop/MiningActivityOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiningActivityOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/MiningWorkspaceViewModelTests.cs"]
        ),
        Map(
            "PlotMiningWarning",
            [
                "src/SrvSurvey.Desktop/MiningWarningOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiningWarningOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SurfaceMiningViewModelTests.cs"]
        ),
        Map(
            "PlotSurfaceMining",
            [
                "src/SrvSurvey.Desktop/SurfaceMiningOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/SurfaceMiningOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SurfaceMiningViewModelTests.cs"]
        ),
        Map(
            "PlotMineMap",
            [
                "src/SrvSurvey.Desktop/MineMapOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MineMapOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/MineMapViewModelTests.cs"]
        ),
        Map(
            "PlotSurfaceMiningSurvey",
            [
                "src/SrvSurvey.Desktop/SurfaceMiningSurveyOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/SurfaceMiningSurveyOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/MineMapViewModelTests.cs"]
        ),
        Map(
            "PlotMiningReference",
            [
                "src/SrvSurvey.Desktop/MiningReferenceOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiningReferenceOverlayPresentation.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/MineMapViewModelTests.cs"]
        ),
        Map(
            "PlotMiniTrack",
            ["src/SrvSurvey.Desktop/MiniTrackOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SurfaceSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotMultiGameCommander",
            ["src/SrvSurvey.Desktop/MultiGameCommanderOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/CommanderInstancesViewModelTests.cs"]
        ),
        Map(
            "PlotPriorScans",
            ["src/SrvSurvey.Desktop/PriorScansOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/PriorScansOverlayViewModelTests.cs"]
        ),
        Map(
            "PlotPulse",
            ["src/SrvSurvey.Desktop/PulseOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/PulseOverlayViewModelTests.cs"]
        ),
        Map(
            "PlotQuestMini",
            ["src/SrvSurvey.Desktop/QuestIndicatorOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/QuestIndicatorViewModelTests.cs"]
        ),
        Map(
            "PlotRamTah",
            [
                "src/SrvSurvey.Desktop/RamTahOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/RamTahOverlayPresentation.axaml",
            ],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/GuardianViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/RamTahViewModelTests.cs",
            ]
        ),
        Map(
            "PlotSphericalSearch",
            ["src/SrvSurvey.Desktop/SphericalSearchOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SphericalSearchOverlayViewModelTests.cs"]
        ),
        Map(
            "PlotStationInfo",
            ["src/SrvSurvey.Desktop/StationInfoOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/StationInfoViewModelTests.cs"]
        ),
        Map(
            "PlotSysStatus",
            ["src/SrvSurvey.Desktop/SystemStatusOverlayWindow.axaml"],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SystemSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotTrackers",
            [
                "src/SrvSurvey.Desktop/SurfaceSurveyOverlayWindow.axaml",
                "src/SrvSurvey.Desktop/MiniTrackOverlayWindow.axaml",
            ],
            ["tests/SrvSurvey.Desktop.Tests/ViewModels/SurfaceSurveyViewModelTests.cs"]
        ),
        Map(
            "PlotTrackTarget",
            ["src/SrvSurvey.Desktop/GroundTargetOverlayWindow.axaml"],
            [
                "tests/SrvSurvey.Desktop.Tests/ViewModels/GroundTargetOverlayViewModelTests.cs",
                "tests/SrvSurvey.Desktop.Tests/ViewModels/GroundTargetViewModelTests.cs",
            ]
        ),
    ];

    /// <summary>Verifies inventory contains every supported overlay exactly once.</summary>
    [Fact]
    public void InventoryContainsEverySupportedOverlayExactlyOnce()
    {
        Assert.Equal(44, Mappings.Length);
        Assert.Equal(Mappings.Length, Mappings.Select(mapping => mapping.ContractName).Distinct().Count());
    }

    /// <summary>Checks the inventory's file references as navigation metadata rather than treating source tokens as behavioral evidence.</summary>
    [Fact]
    public void EveryInventoryReferenceNamesAnExistingSourceFile()
    {
        string root = FindRepositoryRoot();
        foreach (OverlayMapping mapping in Mappings)
        {
            Assert.NotEmpty(mapping.ProductionFiles);
            Assert.NotEmpty(mapping.TestFiles);
            foreach (string path in mapping.ProductionFiles)
            {
                Assert.True(
                    File.Exists(Path.Combine(root, Native(path))),
                    $"Missing {mapping.ContractName} production evidence: {path}"
                );
            }

            foreach (string path in mapping.TestFiles)
            {
                string absolutePath = Path.Combine(root, Native(path));
                Assert.True(File.Exists(absolutePath), $"Missing {mapping.ContractName} test evidence: {path}");
            }
        }
    }

    [Fact]
    public void EveryForcedPreviewMapsToAnExistingProductionWindow()
    {
        string root = FindRepositoryRoot();
        Assert.Equal(
            OverlayLayoutCatalog.Supported.Select(definition => definition.Name).Order(StringComparer.Ordinal),
            PreviewProductionWindows.Keys.Order(StringComparer.Ordinal)
        );
        foreach (string productionWindow in PreviewProductionWindows.Values)
        {
            Assert.True(
                File.Exists(Path.Combine(root, "src", "SrvSurvey.Desktop", productionWindow)),
                $"Missing production overlay for preview: {productionWindow}"
            );
        }
    }

    [Fact]
    public void FixedRuntimeWidthsMatchTheirEditorPresentationWidths()
    {
        string root = FindRepositoryRoot();
        foreach (KeyValuePair<string, string> pair in PreviewProductionWindows)
        {
            // Human-site dimensions are commander settings in the legacy app.
            if (pair.Key == "PlotHumanSite")
            {
                continue;
            }

            string markup = File.ReadAllText(Path.Combine(root, "src", "SrvSurvey.Desktop", pair.Value));
            // Content-driven WidthAndHeight hosts may set only a soft MinWidth
            // that is lower than the catalog anchor; only pin-check fixed hosts.
            if (markup.Contains("SizeToContent=\"WidthAndHeight\"", StringComparison.Ordinal))
            {
                continue;
            }

            Match match = WindowWidthRegex().Match(markup);
            if (!match.Success)
            {
                continue;
            }

            int expected = OverlayLayoutCatalog.GetRequired(pair.Key).PreviewSize.Width;
            Assert.Equal(
                expected,
                int.Parse(match.Groups["width"].Value, global::System.Globalization.CultureInfo.InvariantCulture)
            );
        }
    }

    [GeneratedRegex(
        """
            <Window[\s\S]*?\bWidth="(?<width>\d+)"
            """
    )]
    private static partial Regex WindowWidthRegex();

    [Fact]
    public void CommodityOverlayUsesLegacyContentDrivenHeight()
    {
        string root = FindRepositoryRoot();
        string markup = File.ReadAllText(
            Path.Combine(root, "src", "SrvSurvey.Desktop", PreviewProductionWindows["PlotBuildCommodities"])
        );

        Assert.Contains("MinHeight=\"1\"", markup);
        Assert.Contains("SizeToContent=\"WidthAndHeight\"", markup);
        Assert.DoesNotContain("MaxHeight=\"480\"", markup);
    }

    [Fact]
    public void EveryIndividualRuntimeOverlayWindowIsAvailableInTheEditor()
    {
        string root = FindRepositoryRoot();
        string overlayDirectory = Path.Combine(root, "src", "SrvSurvey.Desktop");
        var containerWindows = new HashSet<string>(StringComparer.Ordinal)
        {
            "CombinedOverlayWindow.axaml",
            "GuardianZoomOverlayWindow.axaml",
            "MineMapZoomOverlayWindow.axaml",
            "SurfaceMiningAlignmentOverlayWindow.axaml",
            "StreamOverlayWindow.axaml",
        };
        string[] runtimePanels = Directory
            .GetFiles(overlayDirectory, "*OverlayWindow.axaml")
            .Select(Path.GetFileName)
            .Where(name => name is not null && !containerWindows.Contains(name))
            .Cast<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            PreviewProductionWindows.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            runtimePanels
        );
    }

    private static OverlayMapping Map(
        string contractName,
        IReadOnlyList<string> productionFiles,
        IReadOnlyList<string> testFiles
    )
    {
        return new OverlayMapping(contractName, productionFiles, testFiles);
    }

    private static string FindRepositoryRoot() => TestRepositoryRoot.Find();

    private static string Native(string relativePath)
    {
        return relativePath.Replace('/', Path.DirectorySeparatorChar);
    }

    private sealed record OverlayMapping(
        string ContractName,
        IReadOnlyList<string> ProductionFiles,
        IReadOnlyList<string> TestFiles
    );
}
