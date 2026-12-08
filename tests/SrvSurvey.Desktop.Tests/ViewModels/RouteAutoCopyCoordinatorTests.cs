using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Routes;
using SrvSurvey.Core.Search;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class RouteAutoCopyCoordinatorTests : IAsyncLifetime
{
    private readonly List<BoxelSearchSession> sessions = [];
    private readonly List<RouteWorkspaceViewModel> workspaces = [];
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-route-autocopy-tests-{Guid.NewGuid():N}"
    );

    [AvaloniaFact]
    public async Task CarrierAutoCopyCoexistsUntilRegularRoutesOrBoxelClaimsTheClipboard()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        RouteWorkspaceViewModel sc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Squadron
        );
        BoxelSearchViewModel boxel = await CreateConfiguredBoxelAsync(false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, boxel.Session, sc);
        await coordinator.ClaimAsync(fc);
        await coordinator.ClaimAsync(sc);
        Assert.True(fc.AutoCopy);
        Assert.True(sc.AutoCopy);
        Assert.False(standard.AutoCopy);
        await coordinator.ReconcileAsync();
        Assert.True(fc.AutoCopy);
        Assert.True(sc.AutoCopy);
        await standard.SetAutoCopyAsync(true);
        await coordinator.ClaimAsync(standard);
        Assert.False(fc.AutoCopy);
        Assert.False(sc.AutoCopy);
        var library = new FollowRouteStore(temporaryDirectory, FollowRouteKind.FleetCarrier);
        Assert.False((await library.ForCarrier(FollowRouteCarrierKind.Personal).LoadAsync("F123")).Route!.AutoCopy);
        Assert.False((await library.ForCarrier(FollowRouteCarrierKind.Squadron).LoadAsync("F123")).Route!.AutoCopy);
        await fc.SetAutoCopyAsync(true);
        await sc.SetAutoCopyAsync(true);
        await coordinator.ClaimAsync(sc);
        Assert.False(standard.AutoCopy);
        await boxel.Session.ExecuteAsync(new SetBoxelAutoCopy(true));
        await WaitUntilAsync(() => !fc.AutoCopy && !sc.AutoCopy);
        await coordinator.ClaimAsync(boxel.Session);
        Assert.True(boxel.AutoCopy);
        Assert.False(fc.AutoCopy);
        Assert.False(sc.AutoCopy);
        Assert.False(standard.AutoCopy);
    }

    [AvaloniaFact]
    public async Task OneMapOpeningCopiesOnlyTheSelectedCarrierWithoutDisablingTheOther()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        RouteWorkspaceViewModel sc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Squadron
        );
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, CreateInactiveBoxel().Session, sc);
        var copies = new List<string>();
        fc.SetClipboardWriter(text =>
        {
            copies.Add("FC:" + text);
            return Task.CompletedTask;
        });
        sc.SetClipboardWriter(text =>
        {
            copies.Add("SC:" + text);
            return Task.CompletedTask;
        });
        await coordinator.ClaimAsync(sc);
        var open = new EliteStatus { GuiFocus = GuiFocus.GalaxyMap };
        await fc.UpdateStatusAsync(open, allowAutoCopy: coordinator.CanAutoCopyOnMapOpen(fc));
        await sc.UpdateStatusAsync(open, allowAutoCopy: coordinator.CanAutoCopyOnMapOpen(sc));
        Assert.StartsWith("SC:", Assert.Single(copies));
        var closed = new EliteStatus { GuiFocus = GuiFocus.NoFocus };
        await fc.UpdateStatusAsync(closed);
        await sc.UpdateStatusAsync(closed);
        copies.Clear();
        fc.SelectCarrierAutoCopyTarget();
        await coordinator.ClaimAsync(fc);
        await coordinator.ReconcileAsync();
        await fc.UpdateStatusAsync(open, allowAutoCopy: coordinator.CanAutoCopyOnMapOpen(fc));
        await sc.UpdateStatusAsync(open, allowAutoCopy: coordinator.CanAutoCopyOnMapOpen(sc));
        Assert.StartsWith("FC:", Assert.Single(copies));
        Assert.True(fc.AutoCopy);
        Assert.True(sc.AutoCopy);
    }

    [Fact]
    public async Task PausedOrCompletedCarrierDoesNotBlockTheOtherCarriersMapOpenCopy()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        RouteWorkspaceViewModel sc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Squadron
        );
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, CreateInactiveBoxel().Session, sc);
        var copies = new List<string>();
        fc.SetClipboardWriter(text =>
        {
            copies.Add("FC:" + text);
            return Task.CompletedTask;
        });
        sc.SetClipboardWriter(text =>
        {
            copies.Add("SC:" + text);
            return Task.CompletedTask;
        });
        await coordinator.ClaimAsync(fc);
        fc.IsActive = false;
        await AssertCopiesOnlyAsync(sc, "SC:");
        fc.IsActive = true;
        await coordinator.ClaimAsync(sc);
        sc.SetProgressThrough(sc.RouteCount - 1, true);
        Assert.True(sc.IsComplete);
        await AssertCopiesOnlyAsync(fc, "FC:");
        fc.IsActive = false;
        Assert.False(coordinator.CanAutoCopyOnMapOpen(fc));
        Assert.False(coordinator.CanAutoCopyOnMapOpen(sc));
        Assert.True(fc.AutoCopy);
        Assert.True(sc.AutoCopy);

        async Task AssertCopiesOnlyAsync(RouteWorkspaceViewModel expected, string prefix)
        {
            Assert.True(coordinator.CanAutoCopyOnMapOpen(expected));
            var open = new EliteStatus { GuiFocus = GuiFocus.GalaxyMap };
            copies.Clear();
            await fc.UpdateStatusAsync(open, allowAutoCopy: coordinator.CanAutoCopyOnMapOpen(fc));
            await sc.UpdateStatusAsync(open, allowAutoCopy: coordinator.CanAutoCopyOnMapOpen(sc));
            Assert.StartsWith(prefix, Assert.Single(copies));
            var closed = new EliteStatus { GuiFocus = GuiFocus.NoFocus };
            await fc.UpdateStatusAsync(closed);
            await sc.UpdateStatusAsync(closed);
        }
    }

    [Fact]
    public async Task DefaultCarrierMapCopySkipsPausedFleetCarrierWithoutChangingItsSelection()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        RouteWorkspaceViewModel sc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Squadron
        );
        standard.AutoCopy = false;
        fc.IsActive = false;
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, CreateInactiveBoxel().Session, sc);
        Assert.False(coordinator.CanAutoCopyOnMapOpen(fc));
        Assert.True(coordinator.CanAutoCopyOnMapOpen(sc));
        Assert.True(fc.AutoCopy);
    }

    [Fact]
    public async Task ClaimingClipboardDisablesAndPersistsTheCompetingRoute()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier);
        BoxelSearchViewModel boxel = CreateInactiveBoxel();
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, boxel.Session);

        Assert.True(standard.ShouldAutoCopyNextHop);
        Assert.True(carrier.ShouldAutoCopyNextHop);

        await coordinator.ClaimAsync(standard);

        Assert.True(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);

        await carrier.SetAutoCopyAsync(true);
        await coordinator.ClaimAsync(carrier);

        Assert.True(carrier.AutoCopy);
        Assert.False(standard.AutoCopy);

        FollowRouteLoadResult standardSaved = await new FollowRouteStore(temporaryDirectory).LoadAsync("F123");
        FollowRouteLoadResult carrierSaved = await new FollowRouteStore(
            temporaryDirectory,
            FollowRouteKind.FleetCarrier
        ).LoadAsync("F123");
        Assert.False(standardSaved.Route!.AutoCopy);
        Assert.True(carrierSaved.Route!.AutoCopy);
    }

    [Fact]
    public async Task InactiveRouteSelectionStillOwnsTheAutoCopySetting()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier, isActive: false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, CreateInactiveBoxel().Session);

        await coordinator.ClaimAsync(carrier);

        Assert.False(standard.ShouldAutoCopyNextHop);
        Assert.False(carrier.ShouldAutoCopyNextHop);
        Assert.False(standard.AutoCopy);
        Assert.True(carrier.AutoCopy);
    }

    [AvaloniaFact]
    public async Task UnmanagedBoxelCannotClaimClipboardOwnership()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier);
        BoxelSearchViewModel managed = CreateInactiveBoxel();
        BoxelSearchViewModel unrelated = await CreateConfiguredBoxelAsync(autoCopy: true);
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, managed.Session);
        await coordinator.ClaimAsync(carrier);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(() =>
            coordinator.ClaimAsync(unrelated.Session)
        );

        Assert.Equal("source", error.ParamName);
        Assert.False(standard.AutoCopy);
        Assert.True(carrier.AutoCopy);
        Assert.False(managed.AutoCopy);
    }

    [Fact]
    public async Task LatePropertyChangeClaimIsIgnoredAfterDisposal()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier);
        var coordinator = new RouteAutoCopyCoordinator(standard, carrier, CreateInactiveBoxel().Session);
        coordinator.Dispose();

        await coordinator.ClaimAfterPropertyChangeAsync(standard);

        Assert.True(standard.AutoCopy);
        Assert.True(carrier.AutoCopy);
    }

    [Fact]
    public async Task BoxelAndBothRouteTypesShareOneAutoCopyOwner()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier);
        BoxelSearchViewModel boxel = await CreateConfiguredBoxelAsync(autoCopy: true);
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, boxel.Session);

        await coordinator.ReconcileAsync();

        Assert.True(boxel.AutoCopy);
        Assert.False(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);

        await standard.SetAutoCopyAsync(true);
        await WaitUntilAsync(() => !boxel.AutoCopy);
        // The selection event starts an asynchronous ownership claim. Entering
        // the coordinator once more drains that work before the test removes
        // its profile directory.
        await coordinator.ClaimAsync(standard);

        Assert.True(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);
        Assert.False(boxel.AutoCopy);
        CommanderProfileLoadResult savedProfile = await new CommanderProfileStore(temporaryDirectory).LoadAsync(
            "F123",
            true
        );
        Assert.False(savedProfile.Data!.BoxelSearch.AutoCopy);
    }

    [AvaloniaFact]
    public async Task SelectingBoxelAutoCopyAutomaticallyClearsBothRouteSelections()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier);
        BoxelSearchViewModel boxel = await CreateConfiguredBoxelAsync(autoCopy: false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, boxel.Session);
        await coordinator.ClaimAsync(standard);

        await Task.Run(() => boxel.AutoCopy = true);
        await WaitUntilAsync(() => !standard.AutoCopy && !carrier.AutoCopy);
        await coordinator.ClaimAsync(boxel.Session);
        var profileStore = new CommanderProfileStore(temporaryDirectory);
        await WaitUntilAsync(async () =>
            (await profileStore.LoadAsync("F123", true)).Data?.BoxelSearch.AutoCopy == true
        );

        Assert.True(boxel.AutoCopy);
        FollowRouteLoadResult standardSaved = await new FollowRouteStore(temporaryDirectory).LoadAsync("F123");
        FollowRouteLoadResult carrierSaved = await new FollowRouteStore(
            temporaryDirectory,
            FollowRouteKind.FleetCarrier
        ).LoadAsync("F123");
        Assert.False(standardSaved.Route!.AutoCopy);
        Assert.False(carrierSaved.Route!.AutoCopy);
    }

    [AvaloniaFact]
    public async Task BoundBoxelControlsAndRouteSelectionsKeepOneGalaxyMapClipboardOwner()
    {
        var writes = new List<string>();
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier);
        standard.SetClipboardWriter(text => RecordCopyAsync("Route Manager", text));
        carrier.SetClipboardWriter(text => RecordCopyAsync("FC Routes", text));
        BoxelSearchViewModel boxel = await CreateConfiguredBoxelAsync(
            autoCopy: false,
            active: true,
            clipboardWriter: text => RecordCopyAsync("Boxel", text)
        );
        await boxel.UpdateCurrentSystemAsync("Praea Euq IL-P c5-0", new GalacticCoordinate(1, 2, 3));
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, boxel.Session);
        await coordinator.ReconcileAsync();
        var workspaceToggle = new CheckBox();
        var overlayToggle = new CheckBox();
        using IDisposable workspaceBinding = workspaceToggle.Bind(
            ToggleButton.IsCheckedProperty,
            new Binding(nameof(BoxelSearchViewModel.AutoCopy)) { Source = boxel, Mode = BindingMode.TwoWay }
        );
        using IDisposable overlayBinding = overlayToggle.Bind(
            ToggleButton.IsCheckedProperty,
            new Binding(nameof(BoxelSearchViewModel.AutoCopy)) { Source = boxel, Mode = BindingMode.TwoWay }
        );

        overlayToggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        await boxel.RefreshCurrentAsync();
        await coordinator.ClaimAsync(boxel.Session);
        Assert.True(workspaceToggle.IsChecked);
        Assert.True(overlayToggle.IsChecked);
        Assert.False(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);
        await AssertOwnerWritesAsync("Boxel:Praea Euq IL-P c5-0");

        await standard.SetAutoCopyAsync(true);
        await coordinator.ClaimAsync(standard);
        await WaitUntilAsync(() => workspaceToggle.IsChecked == false && overlayToggle.IsChecked == false);
        Assert.False(workspaceToggle.IsChecked);
        Assert.False(overlayToggle.IsChecked);
        Assert.True(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);
        await AssertOwnerWritesAsync("Route Manager:Achenar");

        await carrier.SetAutoCopyAsync(true);
        await coordinator.ClaimAsync(carrier);
        await WaitUntilAsync(() => workspaceToggle.IsChecked == false && overlayToggle.IsChecked == false);
        Assert.False(workspaceToggle.IsChecked);
        Assert.False(overlayToggle.IsChecked);
        Assert.False(standard.AutoCopy);
        Assert.True(carrier.AutoCopy);
        await AssertOwnerWritesAsync("FC Routes:Achenar");

        workspaceToggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        await boxel.RefreshCurrentAsync();
        await coordinator.ClaimAsync(boxel.Session);
        Assert.True(workspaceToggle.IsChecked);
        Assert.True(overlayToggle.IsChecked);
        Assert.False(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);
        await AssertOwnerWritesAsync("Boxel:Praea Euq IL-P c5-0");

        Task RecordCopyAsync(string source, string text)
        {
            writes.Add(source + ":" + text);
            return Task.CompletedTask;
        }

        async Task AssertOwnerWritesAsync(string expected)
        {
            var closed = new EliteStatus { GuiFocus = GuiFocus.NoFocus };
            await standard.UpdateStatusAsync(closed);
            await carrier.UpdateStatusAsync(closed);
            await boxel.UpdateStatusAsync(closed);
            writes.Clear();
            var open = new EliteStatus { GuiFocus = GuiFocus.GalaxyMap };
            await standard.UpdateStatusAsync(open);
            await carrier.UpdateStatusAsync(open);
            await boxel.UpdateStatusAsync(
                open,
                allowAutoCopy: !standard.ShouldAutoCopyNextHop && !carrier.ShouldAutoCopyNextHop
            );
            Assert.Equal(expected, Assert.Single(writes));
        }
    }

    [AvaloniaFact]
    public async Task EarlierBoxelNotificationCannotOverrideLaterRouteSelection()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateWorkspaceAsync(FollowRouteKind.FleetCarrier);
        await standard.SetAutoCopyAsync(false);
        await carrier.SetAutoCopyAsync(false);
        BoxelSearchViewModel boxel = await CreateConfiguredBoxelAsync(autoCopy: false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, boxel.Session);
        using var routeSaveEntered = new ManualResetEventSlim();
        var releaseRouteSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? enableRoute = null;
        standard.BeforeApplyingSavedAutoCopyPreferenceAsync = _ =>
        {
            routeSaveEntered.Set();
            return releaseRouteSave.Task;
        };
        boxel.Session.Changed += SelectRouteAfterBoxel;
        try
        {
            Task boxelChange = Task.Run(() => boxel.Session.ExecuteAsync(new SetBoxelAutoCopy(true)));
            // Hold this UI turn while the background notification queues its claim
            // and the newer route selection begins persisting on the producer thread.
            Assert.True(routeSaveEntered.Wait(TimeSpan.FromSeconds(5)));
            await boxelChange;
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => { },
                Avalonia.Threading.DispatcherPriority.Background
            );
            releaseRouteSave.TrySetResult();
            Assert.NotNull(enableRoute);
            Assert.True(await enableRoute);
            await WaitUntilAsync(() => !boxel.AutoCopy);
            await coordinator.ClaimAsync(standard);
            Assert.True(standard.AutoCopy);
            Assert.False(carrier.AutoCopy);
            Assert.False(boxel.AutoCopy);
        }
        finally
        {
            boxel.Session.Changed -= SelectRouteAfterBoxel;
            standard.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
            releaseRouteSave.TrySetResult();
            if (enableRoute is not null)
            {
                await enableRoute;
            }
        }

        void SelectRouteAfterBoxel(object? sender, BoxelSearchSessionChangedEventArgs args)
        {
            if (!args.Previous.Search.AutoCopy && args.Current.Search.AutoCopy && enableRoute is null)
            {
                enableRoute = standard.SetAutoCopyAsync(true);
            }
        }
    }

    [Fact]
    public async Task ReconcileClearsImplicitSelectionsWithoutSavedRoutes()
    {
        RouteWorkspaceViewModel standard = await CreateUnsavedWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateUnsavedWorkspaceAsync(FollowRouteKind.FleetCarrier);
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, CreateInactiveBoxel().Session);

        Assert.True(standard.AutoCopy);
        Assert.True(carrier.AutoCopy);

        await coordinator.ReconcileAsync();

        Assert.False(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);
        Assert.False(standard.IsDirty);
        Assert.False(carrier.IsDirty);
    }

    /// <summary>Recovered unsaved itineraries participate in exclusive next-hop clipboard ownership.</summary>
    [Fact]
    public async Task ReconcilePreservesAutoCopyForUnsavedRoutesAndPersistsTheOtherSelection()
    {
        RouteWorkspaceViewModel standard = await CreateUnsavedWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel carrier = await CreateUnsavedWorkspaceAsync(FollowRouteKind.FleetCarrier);
        await standard.ImportNamesAsync(["Sol", "Achenar"]);
        await carrier.ImportNamesAsync(["Sol", "Colonia"]);
        using var coordinator = new RouteAutoCopyCoordinator(standard, carrier, CreateInactiveBoxel().Session);

        await coordinator.ReconcileAsync();
        await carrier.FlushWorkspaceAsync();
        await carrier.RefreshAsync();
        Assert.True(standard.AutoCopy);
        Assert.False(carrier.AutoCopy);
        Assert.Equal(2, carrier.RouteCount);
        await coordinator.ClaimAsync(carrier);
        Assert.True(standard.AutoCopy);

        carrier.AutoCopy = true;
        await coordinator.ClaimAsync(carrier);
        await standard.FlushWorkspaceAsync();
        await standard.RefreshAsync();
        Assert.False(standard.AutoCopy);
        Assert.True(carrier.AutoCopy);
        Assert.False(standard.HasSavedRoute);
        Assert.False(carrier.HasSavedRoute);
    }

    [Fact]
    public async Task DelayedCarrierAutoCopyPersistenceDoesNotOverrideNewerCarrierSelection()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        RouteWorkspaceViewModel sc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Squadron
        );
        await standard.SetAutoCopyAsync(false);
        await fc.SetAutoCopyAsync(false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, CreateInactiveBoxel().Session, sc);
        await coordinator.ClaimAsync(sc);

        // User enables FC AutoCopy, then activates the SC route window before FC finishes persisting.
        fc.BeforeApplyingSavedAutoCopyPreferenceAsync = _ =>
        {
            sc.SelectCarrierAutoCopyTarget();
            return Task.CompletedTask;
        };
        try
        {
            Assert.True(await fc.SetAutoCopyAsync(true));
        }
        finally
        {
            fc.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
        }

        // Drain any in-flight coordinator work without changing the chosen preferred carrier.
        await coordinator.ReconcileAsync();

        Assert.True(fc.AutoCopy);
        Assert.True(sc.AutoCopy);
        Assert.True(coordinator.CanAutoCopyOnMapOpen(sc));
        Assert.False(coordinator.CanAutoCopyOnMapOpen(fc));
    }

    [Fact]
    public async Task DelayedCarrierAutoCopyPersistenceYieldsToNewerStandardRouteSelection()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        await standard.SetAutoCopyAsync(false);
        await fc.SetAutoCopyAsync(false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, CreateInactiveBoxel().Session);

        fc.BeforeApplyingSavedAutoCopyPreferenceAsync = _ =>
        {
            standard.AutoCopy = true;
            return Task.CompletedTask;
        };
        try
        {
            Assert.True(await fc.SetAutoCopyAsync(true));
        }
        finally
        {
            fc.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
        }

        await WaitUntilAsync(() => !fc.AutoCopy);
        Assert.True(standard.AutoCopy);
        Assert.False(fc.AutoCopy);
    }

    [Fact]
    public async Task BackgroundReconciliationDoesNotUndoPendingCarrierAutoCopySelection()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        await fc.SetAutoCopyAsync(false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, CreateInactiveBoxel().Session);
        await coordinator.ClaimAsync(standard);
        Assert.True(standard.AutoCopy);
        Assert.False(fc.AutoCopy);

        // Background journal reconciliation runs while FC's user-initiated enable is awaiting persistence.
        fc.BeforeApplyingSavedAutoCopyPreferenceAsync = async _ => await coordinator.ReconcileAsync();
        try
        {
            Assert.True(await fc.SetAutoCopyAsync(true));
        }
        finally
        {
            fc.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
        }

        await WaitUntilAsync(() => !standard.AutoCopy);
        await coordinator.ReconcileAsync();

        Assert.True(fc.AutoCopy);
        Assert.False(standard.AutoCopy);
        Assert.True(coordinator.CanAutoCopyOnMapOpen(fc));

        FollowRouteLoadResult standardSaved = await new FollowRouteStore(temporaryDirectory).LoadAsync("F123");
        FollowRouteLoadResult carrierSaved = await new FollowRouteStore(
            temporaryDirectory,
            FollowRouteKind.FleetCarrier
        )
            .ForCarrier(FollowRouteCarrierKind.Personal)
            .LoadAsync("F123");
        Assert.False(standardSaved.Route!.AutoCopy);
        Assert.True(carrierSaved.Route!.AutoCopy);
    }

    [Fact]
    public async Task ReconciledBoxelWinnerStillCleansUpSupersededDelayedCarrierEnable()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        RouteWorkspaceViewModel sc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Squadron
        );
        BoxelSearchViewModel boxel = await CreateConfiguredBoxelAsync(autoCopy: true);
        await standard.SetAutoCopyAsync(false);
        await fc.SetAutoCopyAsync(false);
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, boxel.Session, sc);

        var scDisableEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseScDisable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fcSaveEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFcSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        sc.BeforeApplyingSavedAutoCopyPreferenceAsync = async _ =>
        {
            scDisableEntered.TrySetResult();
            await releaseScDisable.Task;
        };
        fc.BeforeApplyingSavedAutoCopyPreferenceAsync = async _ =>
        {
            fcSaveEntered.TrySetResult();
            await releaseFcSave.Task;
        };

        try
        {
            // Hold a boxel claim inside SC's disable hook so the ownership gate is occupied.
            Task boxelClaim = coordinator.ClaimAsync(boxel.Session);
            await scDisableEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Start FC enable (S1) and pause it while FC is still false.
            Task<bool> fcEnable = fc.SetAutoCopyAsync(true);
            await fcSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Complete a newer Standard enable (S2), whose ownership claim queues behind the gate.
            Assert.True(await standard.SetAutoCopyAsync(true));

            // Start reconciliation while boxel is enabled; boxel becomes the reconciled active owner and disables Standard.
            Task reconcile = coordinator.ReconcileAsync();
            releaseScDisable.TrySetResult();
            await Task.WhenAll(boxelClaim, reconcile).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(boxel.AutoCopy);
            Assert.False(standard.AutoCopy);
            Assert.False(sc.AutoCopy);

            // Release FC (S1): rejected against S2, and cleanup must still see the reconciled boxel winner and disable FC.
            releaseFcSave.TrySetResult();
            Assert.True(await fcEnable.WaitAsync(TimeSpan.FromSeconds(5)));

            await WaitUntilAsync(() => !fc.AutoCopy);
            Assert.True(boxel.AutoCopy);
            Assert.False(standard.AutoCopy);
            Assert.False(fc.AutoCopy);
            Assert.False(sc.AutoCopy);

            FollowRouteLoadResult carrierSaved = await new FollowRouteStore(
                temporaryDirectory,
                FollowRouteKind.FleetCarrier
            )
                .ForCarrier(FollowRouteCarrierKind.Personal)
                .LoadAsync("F123");
            Assert.False(carrierSaved.Route!.AutoCopy);
        }
        finally
        {
            sc.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
            fc.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
            releaseScDisable.TrySetResult();
            releaseFcSave.TrySetResult();
        }
    }

    [Fact]
    public async Task ReconciliationDuringBoxelDisablePreservesStandardOwnerForStaleCarrierCleanup()
    {
        RouteWorkspaceViewModel standard = await CreateWorkspaceAsync(FollowRouteKind.Standard);
        RouteWorkspaceViewModel fc = await CreateWorkspaceAsync(
            FollowRouteKind.FleetCarrier,
            dedicatedCarrier: FollowRouteCarrierKind.Personal
        );
        BoxelSearchViewModel boxel = await CreateConfiguredBoxelAsync(autoCopy: true);
        await standard.SetAutoCopyAsync(false);
        await fc.SetAutoCopyAsync(false);

        var boxelDisableEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBoxelDisable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fcSaveEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFcSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var interceptingBoxel = new InterceptingBoxelSearchSession(
            boxel.Session,
            async action =>
            {
                if (action is SetBoxelAutoCopy { Enabled: false })
                {
                    boxelDisableEntered.TrySetResult();
                    await releaseBoxelDisable.Task;
                }
            }
        );
        using var coordinator = new RouteAutoCopyCoordinator(standard, fc, interceptingBoxel);

        fc.BeforeApplyingSavedAutoCopyPreferenceAsync = async _ =>
        {
            fcSaveEntered.TrySetResult();
            await releaseFcSave.Task;
        };

        try
        {
            // Pause an older FC enable (S1) before its saved preference is applied.
            Task<bool> fcEnable = fc.SetAutoCopyAsync(true);
            await fcSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Enable Standard (S2); its coordinator claim holds ownershipGate while awaiting boxel disable (boxel.Current.Search.AutoCopy is still true).
            Assert.True(await standard.SetAutoCopyAsync(true));
            await boxelDisableEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(interceptingBoxel.Current.Search.AutoCopy);

            // Start reconciliation while boxel is still published as true, then release the in-flight boxel disable.
            Task reconcile = coordinator.ReconcileAsync();
            releaseBoxelDisable.TrySetResult();
            await reconcile.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(interceptingBoxel.Current.Search.AutoCopy);
            Assert.True(standard.AutoCopy);

            // Releasing stale FC (S1) must reject S1 against S2 and clean up FC against the active Standard owner.
            releaseFcSave.TrySetResult();
            Assert.True(await fcEnable.WaitAsync(TimeSpan.FromSeconds(5)));

            await WaitUntilAsync(() => !fc.AutoCopy);
            Assert.True(standard.AutoCopy);
            Assert.False(fc.AutoCopy);
            Assert.False(interceptingBoxel.Current.Search.AutoCopy);

            FollowRouteLoadResult carrierSaved = await new FollowRouteStore(
                temporaryDirectory,
                FollowRouteKind.FleetCarrier
            )
                .ForCarrier(FollowRouteCarrierKind.Personal)
                .LoadAsync("F123");
            Assert.False(carrierSaved.Route!.AutoCopy);
        }
        finally
        {
            fc.BeforeApplyingSavedAutoCopyPreferenceAsync = null;
            releaseBoxelDisable.TrySetResult();
            releaseFcSave.TrySetResult();
        }
    }

    private async Task<RouteWorkspaceViewModel> CreateWorkspaceAsync(
        FollowRouteKind kind,
        bool isActive = true,
        FollowRouteCarrierKind? dedicatedCarrier = null
    )
    {
        var store = new FollowRouteStore(temporaryDirectory, kind);
        if (dedicatedCarrier is { } carrier)
        {
            store = store.ForCarrier(carrier);
        }
        string routeName = kind == FollowRouteKind.FleetCarrier ? "Carrier Route" : "Standard Route";
        if (dedicatedCarrier == FollowRouteCarrierKind.Squadron)
        {
            routeName = "Squadron Route";
        }
        await store.SaveAsAsync(
            (await store.CreateNewAsync("F123")) with
            {
                IsActive = isActive,
                AutoCopy = true,
                LastReachedIndex = 0,
                Hops =
                [
                    new FollowRouteHop("Sol", 1, null, null, false, false),
                    new FollowRouteHop("Achenar", 2, null, null, false, false),
                ],
            },
            routeName
        );
        var workspace = new RouteWorkspaceViewModel(
            new FollowRouteService(store),
            new RouteNameImporter(new EmptyResolver()),
            new EmptySpanshClient(),
            new RouteWorkspaceOptions(kind, DedicatedCarrier: dedicatedCarrier)
        );
        workspaces.Add(workspace);
        await workspace.UpdateContextAsync("F123", "Sol", 1, null);
        return workspace;
    }

    private async Task<RouteWorkspaceViewModel> CreateUnsavedWorkspaceAsync(FollowRouteKind kind)
    {
        var store = new FollowRouteStore(temporaryDirectory, kind);
        var workspace = new RouteWorkspaceViewModel(
            new FollowRouteService(store),
            new RouteNameImporter(new EmptyResolver()),
            new EmptySpanshClient(),
            kind
        );
        workspaces.Add(workspace);
        await workspace.UpdateContextAsync("F123", "Sol", 1, null);
        return workspace;
    }

    private BoxelSearchViewModel CreateInactiveBoxel(Func<string, Task>? clipboardWriter = null)
    {
        BoxelSearchViewModel viewModel = BoxelSearchViewModelTestFactory.Create(
            new CommanderProfileStore(temporaryDirectory),
            new LegacySystemDataReader(temporaryDirectory),
            new EmptyBoxelStore(temporaryDirectory),
            new EmptyBoxelResolver(),
            out BoxelSearchSession? session,
            clipboardWriter
        );
        sessions.Add(session);
        return viewModel;
    }

    private async Task<BoxelSearchViewModel> CreateConfiguredBoxelAsync(
        bool autoCopy,
        bool active = false,
        Func<string, Task>? clipboardWriter = null
    )
    {
        BoxelSearchViewModel boxel = CreateInactiveBoxel(clipboardWriter);
        var top = BoxelAddress.Parse("Praea Euq IL-P c5-0");
        await boxel.LoadProfileAsync(
            "F123",
            "Drew",
            true,
            new BoxelSearchSnapshot
            {
                Active = active,
                TopBoxel = top,
                Current = top,
                StartedOn = DateTimeOffset.Parse(
                    "2026-08-01T00:00:00Z",
                    global::System.Globalization.CultureInfo.InvariantCulture
                ),
                CurrentCount = 1,
                LowMassCode = 'c',
                AutoCopy = autoCopy,
            }
        );
        return boxel;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition() && !timeout.IsCancellationRequested)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        bool satisfied = await condition();
        while (!satisfied && !timeout.IsCancellationRequested)
        {
            await Task.Delay(10);
            satisfied = await condition();
        }

        Assert.True(satisfied);
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (BoxelSearchSession? session in sessions.AsEnumerable().Reverse())
        {
            await session.DisposeAsync();
        }

        foreach (RouteWorkspaceViewModel workspace in workspaces)
        {
            await workspace.FlushWorkspaceAsync();
        }

        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private sealed class EmptyResolver : IStarSystemResolver
    {
        public Task<IReadOnlyList<StarSystemReference>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default
        )
        {
            return Task.FromResult<IReadOnlyList<StarSystemReference>>([]);
        }
    }

    private sealed class EmptySpanshClient : ISpanshRouteClient
    {
        public Task<IReadOnlyList<FollowRouteHop>> GetRouteAsync(
            SpanshRouteReference route,
            CancellationToken cancellationToken = default
        )
        {
            return Task.FromResult<IReadOnlyList<FollowRouteHop>>([]);
        }
    }

    private sealed class EmptyBoxelResolver : IBoxelSystemResolver
    {
        public Task<IReadOnlyList<BoxelSystemObservation>> SearchAsync(
            BoxelAddress boxel,
            CancellationToken cancellationToken = default
        )
        {
            return Task.FromResult<IReadOnlyList<BoxelSystemObservation>>([]);
        }
    }

    private sealed class InterceptingBoxelSearchSession(
        IBoxelSearchSession inner,
        Func<IBoxelSearchAction, Task> beforeExecuteAsync
    ) : IBoxelSearchSession
    {
        public BoxelSearchSessionSnapshot Current => inner.Current;

        public event EventHandler<BoxelSearchSessionChangedEventArgs>? Changed
        {
            add => inner.Changed += value;
            remove => inner.Changed -= value;
        }

        public Task<BoxelSearchOutcome> SwitchProfileAsync(
            BoxelSearchProfile profile,
            CancellationToken cancellationToken = default
        ) => inner.SwitchProfileAsync(profile, cancellationToken);

        public Task<BoxelSearchOutcome> ClearProfileAsync(
            BoxelSearchMessageCode reason = BoxelSearchMessageCode.ProfileUnavailable,
            CancellationToken cancellationToken = default
        ) => inner.ClearProfileAsync(reason, cancellationToken);

        public Task<BoxelSearchOutcome> ApplyAsync(
            BoxelSearchUpdate update,
            CancellationToken cancellationToken = default
        ) => inner.ApplyAsync(update, cancellationToken);

        public async Task<BoxelSearchOutcome> ExecuteAsync(
            IBoxelSearchAction action,
            CancellationToken cancellationToken = default
        )
        {
            await beforeExecuteAsync(action);
            return await inner.ExecuteAsync(action, cancellationToken);
        }

        public Task<BoxelSearchLibrarySnapshot> GetLibraryAsync(CancellationToken cancellationToken = default) =>
            inner.GetLibraryAsync(cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
