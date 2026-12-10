using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class OverlayExceptionsTests
{
    private static readonly string[] ExpectedGroups = ["Small", "Medium", "Large", "Vessel / Vehicle"];

    [Theory]
    [InlineData("testbuggy")]
    [InlineData("combat_multicrew_srv_01")]
    [InlineData("mev_rhino")]
    [InlineData("lander01")]
    public void BoardedVehicleOverridesMothershipAndOnFootOverridesParkedVehicle(string vehicle)
    {
        JournalSessionState journal = Journal("python");
        Apply(journal, $$"""{"event":"LaunchSRV","SRVType":"{{vehicle}}","ID":1}""");
        var srv = new EliteStatus { Flags = StatusFlags.InSrv };
        journal.ReconcileVehicleStatus(srv);
        Assert.Equal(vehicle, OverlayVehicleCatalog.Resolve(journal, srv));
        Assert.Equal("on-foot", OverlayVehicleCatalog.Resolve(journal, srv with { Flags2 = StatusFlags2.OnFoot }));
        Assert.Equal(
            "fighters",
            OverlayVehicleCatalog.Resolve(journal, new EliteStatus { Flags = StatusFlags.InFighter })
        );
        Assert.Equal(
            "python",
            OverlayVehicleCatalog.Resolve(journal, new EliteStatus { Flags = StatusFlags.InMainShip })
        );
        Assert.Equal("unknown", OverlayVehicleCatalog.Resolve(journal, null));
    }

    [Theory]
    [InlineData(StatusFlags2.InTaxi)]
    [InlineData(StatusFlags2.InMulticrew)]
    [InlineData(StatusFlags2.TelepresenceMulticrew)]
    [InlineData(StatusFlags2.PhysicalMulticrew)]
    public void PassengerContextsDoNotInheritTheOwnedShipFilter(StatusFlags2 passenger)
    {
        JournalSessionState journal = Journal("python");
        var status = new EliteStatus { Flags = StatusFlags.InMainShip, Flags2 = passenger };
        Assert.Equal("unknown", OverlayVehicleCatalog.Resolve(journal, status));
        Assert.Equal("fighters", OverlayVehicleCatalog.Resolve(journal, status with { Flags = StatusFlags.InFighter }));
    }

    /// <summary>Journal ship symbols resolve case-insensitively to the expected overlay size category.</summary>
    [Theory]
    [InlineData("MediumTransport01", "Medium")]
    [InlineData("SmallCombat01_NX", "Small")]
    [InlineData("Explorer_NX", "Large")]
    [InlineData("PantherMkII", "Large")]
    [InlineData("AnacondaMkII", "Large")]
    [InlineData("MediumSmuggler01", "Medium")]
    public void RecentShipSymbolsResolveToTheirSizeGroups(string symbol, string group)
    {
        string id = OverlayVehicleCatalog.Resolve(Journal(symbol), new EliteStatus { Flags = StatusFlags.InMainShip });
        Assert.Equal(symbol.ToLowerInvariant(), id);
        Assert.Equal(group, OverlayVehicleCatalog.All.Single(v => v.Id == id).Group);
        Assert.Equal(OverlayVehicleCatalog.All.Count, OverlayVehicleCatalog.All.Select(v => v.Id).Distinct().Count());
    }

    [Fact]
    public void LegacyCopperheadAllowancesFollowUnknownAndKeepLaterChoicesAcrossRestarts()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(
                path,
                """{"Unrelated":{"Keep":true},"OverlayVehicleAllowLists":{"Global":["anaconda"],"Exploration":["UNKNOWN","python"],"Colonization":[],"Firegroups":["mediumsmuggler01"]}}"""
            );
            var store = new OverlayVehicleSettingsStore(path);
            var model = new OverlayExceptionsViewModel(store, new OverlayWindowRegistry());
            Assert.True(model.ForCategory(OverlaySettingsCategory.Exploration).Allows("mediumsmuggler01"));
            Assert.False(model.ForCategory(OverlaySettingsCategory.Global).Allows("mediumsmuggler01"));
            Assert.Empty(store.Load(OverlaySettingsCategory.Colonization)!);
            Assert.Equal(["mediumsmuggler01"], store.Load(OverlaySettingsCategory.Firegroups)!);
            Assert.True(model.ForCategory(OverlaySettingsCategory.MineMap).Allows("mediumsmuggler01"));

            model.ForCategory(OverlaySettingsCategory.Global).CheckAllCommand.Execute(null);
            var restarted = new OverlayExceptionsViewModel(
                new OverlayVehicleSettingsStore(path),
                new OverlayWindowRegistry()
            );
            Assert.True(restarted.ForCategory(OverlaySettingsCategory.Exploration).Allows("mediumsmuggler01"));
            restarted
                .ForCategory(OverlaySettingsCategory.Exploration)
                .Entries.Single(e => e.Definition.Id == "mediumsmuggler01")
                .IsAllowed = false;
            var excluded = new OverlayExceptionsViewModel(
                new OverlayVehicleSettingsStore(path),
                new OverlayWindowRegistry()
            );
            Assert.True(excluded.ForCategory(OverlaySettingsCategory.Exploration).Allows("unknown"));
            Assert.False(excluded.ForCategory(OverlaySettingsCategory.Exploration).Allows("mediumsmuggler01"));
            Assert.Equal(["mediumsmuggler01"], store.Load(OverlaySettingsCategory.Firegroups)!);
            using var saved = JsonDocument.Parse(File.ReadAllText(path));
            Assert.True(saved.RootElement.GetProperty("Unrelated").GetProperty("Keep").GetBoolean());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NewCopperheadExclusionDoesNotInheritUnknownAfterRestart()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new OverlayVehicleSettingsStore(path);
            store.Save(OverlaySettingsCategory.Exploration, ["unknown"]);
            var model = new OverlayExceptionsViewModel(
                new OverlayVehicleSettingsStore(path),
                new OverlayWindowRegistry()
            );
            Assert.True(model.ForCategory(OverlaySettingsCategory.Exploration).Allows("unknown"));
            Assert.False(model.ForCategory(OverlaySettingsCategory.Exploration).Allows("mediumsmuggler01"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DedicatedFiregroupsExceptionsInheritOnceAndThenRemainIndependent()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new OverlayVehicleSettingsStore(path);
            store.Save(OverlaySettingsCategory.Global, ["python"]);
            _ = new OverlayExceptionsViewModel(store, new OverlayWindowRegistry());
            store.Save(OverlaySettingsCategory.Global, ["anaconda"]);
            var model = new OverlayExceptionsViewModel(store, new OverlayWindowRegistry());
            Assert.True(model.ForCategory(OverlaySettingsCategory.Firegroups).Allows("python"));
            Assert.False(model.ForCategory(OverlaySettingsCategory.Firegroups).Allows("anaconda"));
            model.ForCategory(OverlaySettingsCategory.Firegroups).UncheckAllCommand.Execute(null);
            Assert.Empty(store.Load(OverlaySettingsCategory.Firegroups)!);
            Assert.Contains("anaconda", store.Load(OverlaySettingsCategory.Global)!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DefaultFiregroupsExceptionsDoNotInheritLaterGlobalChangesAfterRestart()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new OverlayVehicleSettingsStore(path);
            _ = new OverlayExceptionsViewModel(store, new OverlayWindowRegistry());
            store.Save(OverlaySettingsCategory.Global, []);
            var restarted = new OverlayExceptionsViewModel(store, new OverlayWindowRegistry());
            Assert.All(
                restarted.ForCategory(OverlaySettingsCategory.Firegroups).Entries,
                entry => Assert.True(entry.IsAllowed)
            );
            Assert.Null(store.Load(OverlaySettingsCategory.Firegroups));
            Assert.Empty(store.Load(OverlaySettingsCategory.Global)!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void ColonizationDefaultsDisableVehiclesAndPreserveSavedOverrides()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var cargoWindow = new Window();
        var shoppingWindow = new Window();
        try
        {
            var store = new OverlayVehicleSettingsStore(path);
            var registry = new OverlayWindowRegistry();
            var model = new OverlayExceptionsViewModel(store, registry);
            OverlayExceptionCategoryViewModel colonization = model.ForCategory(OverlaySettingsCategory.Colonization);
            Assert.All(
                colonization.Groups.Where(g => g.Name != "Vessel / Vehicle").SelectMany(g => g.Entries),
                entry => Assert.True(entry.IsAllowed)
            );
            Assert.All(
                colonization.Groups.Single(g => g.Name == "Vessel / Vehicle").Entries,
                entry => Assert.False(entry.IsAllowed)
            );

            registry.Register(cargoWindow, "PlotBuildCommodities");
            registry.Register(shoppingWindow, "PlotColonizationWishList");
            registry.SetPresentationVisual(cargoWindow, new Border());
            registry.SetPresentationVisual(shoppingWindow, new Border());
            JournalSessionState journal = Journal("python");
            var docked = new EliteStatus { Flags = StatusFlags.InMainShip | StatusFlags.Docked };
            model.UpdateBoardedVehicle(journal, docked);
            Assert.True(registry.ShouldPresent(cargoWindow));
            Assert.True(registry.ShouldPresent(shoppingWindow));

            model.UpdateBoardedVehicle(journal, docked with { Flags2 = StatusFlags2.OnFoot });
            Assert.False(registry.ShouldPresent(cargoWindow));
            Assert.False(registry.ShouldPresent(shoppingWindow));
            Assert.True(registry.IsUserVisible("PlotBuildCommodities"));
            Assert.True(registry.IsUserVisible("PlotColonizationWishList"));
            model.UpdateBoardedVehicle(journal, docked);
            Assert.True(registry.ShouldPresent(cargoWindow));
            Assert.True(registry.ShouldPresent(shoppingWindow));

            colonization.Entries.Single(entry => entry.Definition.Id == "on-foot").IsAllowed = true;
            colonization.Entries.Single(entry => entry.Definition.Id == "python").IsAllowed = false;
            var restarted = new OverlayExceptionsViewModel(store, registry);
            restarted.UpdateBoardedVehicle(journal, docked with { Flags2 = StatusFlags2.OnFoot });
            Assert.True(registry.ShouldPresent(cargoWindow));
            Assert.True(registry.ShouldPresent(shoppingWindow));
            Assert.False(restarted.ForCategory(OverlaySettingsCategory.Colonization).Allows("python"));
        }
        finally
        {
            cargoWindow.Close();
            shoppingWindow.Close();
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void CategoryExceptionsPersistAndHideLivePresentationsWithoutLosingIntentOrUserToggle()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var window = new Window();
        try
        {
            File.WriteAllText(path, """{"Unrelated":{"Keep":true}}""");
            var registry = new OverlayWindowRegistry();
            var settings = new OverlayVehicleSettingsStore(path);
            var model = new OverlayExceptionsViewModel(settings, registry);
            OverlayExceptionCategoryViewModel exploration = model.ForCategory(OverlaySettingsCategory.Exploration);
            Assert.All(
                model
                    .Categories.Where(c => c.Category != OverlaySettingsCategory.Colonization)
                    .SelectMany(c => c.Entries),
                e => Assert.True(e.IsAllowed)
            );
            model.UpdateBoardedVehicle(Journal("python"), new EliteStatus { Flags = StatusFlags.InMainShip });
            registry.Register(window, "PlotBodyInfo");
            registry.SetPresentationVisual(window, new Border());
            Assert.True(registry.ShouldPresent(window));
            exploration.Entries.Single(e => e.Definition.Id == "python").IsAllowed = false;
            Assert.False(registry.ShouldPresent(window));
            Assert.True(registry.IsUserVisible("PlotBodyInfo"));
            Assert.True(registry.ShouldPresent("PlotJumpInfo"));
            Assert.True(registry.GetDecision(window).Reasons.HasFlag(OverlayVisibilityReasons.VehicleExcluded));
            Assert.DoesNotContain("python", settings.Load(OverlaySettingsCategory.Exploration)!);
            Assert.Contains("Unrelated", File.ReadAllText(path));
            model.UpdateBoardedVehicle(Journal("anaconda"), new EliteStatus { Flags = StatusFlags.InMainShip });
            Assert.True(registry.ShouldPresent(window));
            exploration.UncheckAllCommand.Execute(null);
            Assert.False(registry.ShouldPresent(window));
            Assert.Empty(settings.Load(OverlaySettingsCategory.Exploration)!);
            registry.SetUserVisibility("PlotBodyInfo", false);
            exploration.CheckAllCommand.Execute(null);
            Assert.False(registry.ShouldPresent(window));
            registry.SetUserVisibility("PlotBodyInfo", true);
            Assert.True(registry.ShouldPresent(window));
            Assert.Equal(OverlayVehicleCatalog.All.Count, settings.Load(OverlaySettingsCategory.Exploration)!.Count);
            Assert.All(
                new OverlayExceptionsViewModel(settings, new OverlayWindowRegistry())
                    .ForCategory(OverlaySettingsCategory.Exploration)
                    .Entries,
                e => Assert.True(e.IsAllowed)
            );
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void ExceptionsDialogAndCompactFiregroupsRenderWithVerticalContent()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var model = new OverlayExceptionsViewModel(new OverlayVehicleSettingsStore(path), new OverlayWindowRegistry());
        var dialog = new OverlayExceptionsWindow { DataContext = model.ForCategory(OverlaySettingsCategory.Mining) };
        var firegroup = new MiningActivityOverlayViewModel(null, true);
        var presentation = new MiningActivityOverlayPresentation { DataContext = firegroup };
        var window = new Window { Content = presentation, SizeToContent = SizeToContent.WidthAndHeight };
        try
        {
            dialog.Show();
            using WriteableBitmap? dialogFrame = dialog.CaptureRenderedFrame();
            Assert.Equal(ExpectedGroups, model.ForCategory(OverlaySettingsCategory.Mining).Groups.Select(g => g.Name));
            Assert.Equal(OverlayVehicleCatalog.All.Count, dialog.GetVisualDescendants().OfType<CheckBox>().Count());
            window.Show();
            using WriteableBitmap? frame = window.CaptureRenderedFrame();
            TextBlock[] labels = presentation
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible)
                .ToArray();
            Assert.DoesNotContain(labels, t => t.Text == "FIREGROUPS");
            TextBlock group = Assert.Single(labels, t => t.Text == "Group A");
            TextBlock primary = Assert.Single(labels, t => t.Text == "Primary: Mining laser");
            TextBlock secondary = Assert.Single(labels, t => t.Text == "Secondary: Collector limpet");
            Assert.True(group.Bounds.Y < primary.Bounds.Y && primary.Bounds.Y < secondary.Bounds.Y);
            Assert.Equal(220, presentation.Bounds.Width);
            OverlayLayoutDefinition definition = OverlayLayoutCatalog.GetRequired("PlotMiningFiregroups");
            Assert.Equal("Firegroups", definition.DisplayName);
            Assert.Equal(OverlayLayoutCategory.StatusAndUtilities, definition.Category);
            Assert.Equal(LegacyHorizontalAnchor.Right, definition.DefaultPlacement.Horizontal);
            Assert.Equal(LegacyVerticalAnchor.Bottom, definition.DefaultPlacement.Vertical);
            string? output = Environment.GetEnvironmentVariable("SRVSURVEY_EXCEPTIONS_RENDER_OUTPUT");
            if (output is not null)
            {
                Directory.CreateDirectory(output);
                using FileStream dialogStream = File.Create(Path.Combine(output, "exceptions.png"));
                dialogFrame!.Save(dialogStream, PngBitmapEncoderOptions.Default);
                using FileStream fireStream = File.Create(Path.Combine(output, "firegroups.png"));
                frame!.Save(fireStream, PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            dialog.Close();
            window.Close();
            firegroup.Dispose();
            File.Delete(path);
        }
    }

    private static JournalSessionState Journal(string ship)
    {
        var journal = new JournalSessionState();
        Apply(journal, $$"""{"event":"LoadGame","Commander":"Test","FID":"F1","Ship":"{{ship}}"}""");
        return journal;
    }

    private static void Apply(JournalSessionState journal, string json)
    {
        Assert.True(JournalEventEnvelope.TryParse(json, out JournalEventEnvelope? entry, out _));
        journal.Apply(entry!);
    }
}
