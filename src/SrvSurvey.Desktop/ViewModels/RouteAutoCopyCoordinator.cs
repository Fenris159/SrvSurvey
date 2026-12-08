using Avalonia.Threading;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Desktop.ViewModels;

internal static class RouteAutoCopySequence
{
    private static long next;

    public static long Next() => Interlocked.Increment(ref next);
}

internal sealed class AutoCopySelectedEventArgs(long sequence) : EventArgs
{
    public long Sequence { get; } = sequence;
}

public sealed class RouteAutoCopyCoordinator : IDisposable
{
    private readonly RouteWorkspaceViewModel standardRoute;
    private readonly IReadOnlyList<RouteWorkspaceViewModel> carrierRoutes;
    private RouteWorkspaceViewModel? preferredCarrier;
    private readonly IBoxelSearchSession boxel;
    private readonly Lock claimLock = new();

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "The gate may still be released by an in-flight clipboard operation during disposal."
    )]
    private readonly SemaphoreSlim ownershipGate = new(1, 1);
    private long selectionVersion;
    private object? activeOwner;
    private long operationVersion;
    private bool disposed;

    public RouteAutoCopyCoordinator(
        RouteWorkspaceViewModel standardRoute,
        RouteWorkspaceViewModel fleetCarrierRoute,
        IBoxelSearchSession boxel,
        RouteWorkspaceViewModel? squadronCarrierRoute = null
    )
    {
        this.standardRoute = standardRoute;
        carrierRoutes = squadronCarrierRoute is null ? [fleetCarrierRoute] : [fleetCarrierRoute, squadronCarrierRoute];
        this.boxel = boxel;
        standardRoute.AutoCopySelected += OnRouteAutoCopySelected;
        foreach (RouteWorkspaceViewModel carrier in carrierRoutes)
        {
            carrier.AutoCopySelected += OnRouteAutoCopySelected;
        }
        boxel.Changed += OnBoxelChanged;
    }

    public Task ClaimAsync(RouteWorkspaceViewModel source)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!ReferenceEquals(source, standardRoute) && !carrierRoutes.Contains(source))
        {
            throw new ArgumentException("The route workspace is not managed by this coordinator.", nameof(source));
        }

        return ClaimAtSequenceAsync(source, RouteAutoCopySequence.Next());
    }

    public Task ClaimAsync(IBoxelSearchSession source) => ClaimAtSequenceAsync(source, null);

    public async Task ReconcileAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        long opVersion = BeginReconcileOperation();
        await ownershipGate.WaitAsync();
        try
        {
            if (disposed || !IsCurrentOperation(opVersion))
            {
                return;
            }

            if (boxel.Current.Search.AutoCopy)
            {
                SetActiveOwnerIfCurrent(opVersion, boxel);
                await DisableRoutesAsync([standardRoute, .. carrierRoutes], opVersion);
                return;
            }

            if (CanOwnAutoCopy(standardRoute))
            {
                SetActiveOwnerIfCurrent(opVersion, standardRoute);
                await DisableCompetingForRouteLockedAsync(standardRoute, opVersion);
                return;
            }

            RouteWorkspaceViewModel? carrier =
                preferredCarrier is not null && CanOwnAutoCopy(preferredCarrier)
                    ? preferredCarrier
                    : carrierRoutes.FirstOrDefault(CanOwnAutoCopy);
            if (carrier is not null)
            {
                SetActiveOwnerIfCurrent(opVersion, carrier);
                await DisableCompetingForRouteLockedAsync(carrier, opVersion);
                return;
            }

            SetActiveOwnerIfCurrent(opVersion, owner: null);
            await DisableRoutesAsync([standardRoute, .. carrierRoutes], opVersion);
        }
        finally
        {
            ownershipGate.Release();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        standardRoute.AutoCopySelected -= OnRouteAutoCopySelected;
        foreach (RouteWorkspaceViewModel carrier in carrierRoutes)
        {
            carrier.AutoCopySelected -= OnRouteAutoCopySelected;
        }
        boxel.Changed -= OnBoxelChanged;
    }

    /// <summary>One map opening writes one destination even when both carrier auto-copy settings are enabled.</summary>
    public bool CanAutoCopyOnMapOpen(RouteWorkspaceViewModel route) =>
        route.ShouldAutoCopyNextHop
        && (
            ReferenceEquals(route, standardRoute)
            || ReferenceEquals(
                route,
                preferredCarrier is { ShouldAutoCopyNextHop: true }
                    ? preferredCarrier
                    : carrierRoutes.FirstOrDefault(carrier => carrier.ShouldAutoCopyNextHop)
            )
        );

    private Task ClaimAtSequenceAsync(IBoxelSearchSession source, long? sequence)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!ReferenceEquals(source, boxel))
        {
            throw new ArgumentException("The boxel search is not managed by this coordinator.", nameof(source));
        }

        if (!CanOwnAutoCopy(source))
        {
            return Task.CompletedTask;
        }

        long version = sequence ?? RouteAutoCopySequence.Next();
        return TryAdvanceSelection(version, source, out long opVersion)
            ? ClaimBoxelAsync(source, opVersion)
            : Task.CompletedTask;
    }

    private Task ClaimAtSequenceAsync(RouteWorkspaceViewModel source, long sequence)
    {
        if (!CanOwnAutoCopy(source))
        {
            return Task.CompletedTask;
        }

        return TryAdvanceSelection(sequence, source, out long opVersion)
            ? ClaimRouteAsync(source, opVersion)
            : DisableIfSupersededAsync(source);
    }

    private async Task ClaimRouteAsync(RouteWorkspaceViewModel source, long opVersion)
    {
        await ownershipGate.WaitAsync();
        try
        {
            if (!IsCurrentOperation(opVersion) || !CanOwnAutoCopy(source))
            {
                return;
            }

            await DisableCompetingForRouteLockedAsync(source, opVersion);
        }
        finally
        {
            ownershipGate.Release();
        }
    }

    private async Task DisableCompetingForRouteLockedAsync(RouteWorkspaceViewModel source, long opVersion)
    {
        if (carrierRoutes.Contains(source))
        {
            preferredCarrier = source;
        }

        IEnumerable<RouteWorkspaceViewModel> competingRoutes = ReferenceEquals(source, standardRoute)
            ? carrierRoutes
            : [standardRoute];
        await DisableRoutesAsync(competingRoutes, opVersion);
        if (!IsCurrentOperation(opVersion))
        {
            return;
        }

        if (boxel.Current.Search.AutoCopy)
        {
            await boxel.ExecuteAsync(new SetBoxelAutoCopy(false));
        }
    }

    private async Task ClaimBoxelAsync(IBoxelSearchSession source, long opVersion)
    {
        await ownershipGate.WaitAsync();
        try
        {
            if (!IsCurrentOperation(opVersion) || !CanOwnAutoCopy(source))
            {
                return;
            }

            await DisableRoutesAsync([standardRoute, .. carrierRoutes], opVersion);
        }
        finally
        {
            ownershipGate.Release();
        }
    }

    private async Task DisableIfSupersededAsync(RouteWorkspaceViewModel source)
    {
        if (!IsMutuallyExclusiveWithActiveOwner(source))
        {
            return;
        }

        await ownershipGate.WaitAsync();
        try
        {
            if (!disposed && source.AutoCopy && IsMutuallyExclusiveWithActiveOwner(source))
            {
                await source.DisableAutoCopyForCompetingRouteAsync();
            }
        }
        finally
        {
            ownershipGate.Release();
        }
    }

    private async Task DisableRoutesAsync(IEnumerable<RouteWorkspaceViewModel> routes, long opVersion)
    {
        foreach (RouteWorkspaceViewModel route in routes)
        {
            if (!IsCurrentOperation(opVersion))
            {
                return;
            }
            if (route.AutoCopy)
            {
                await route.DisableAutoCopyForCompetingRouteAsync();
            }
        }
    }

    private async void OnRouteAutoCopySelected(object? sender, AutoCopySelectedEventArgs eventArgs)
    {
        if (disposed || sender is not RouteWorkspaceViewModel source || !CanOwnAutoCopy(source))
        {
            return;
        }

        await ClaimAfterPropertyChangeAsync(source, eventArgs.Sequence);
    }

    private async void OnBoxelChanged(object? sender, BoxelSearchSessionChangedEventArgs eventArgs)
    {
        if (
            disposed
            || !ReferenceEquals(sender, boxel)
            || eventArgs.Previous.Search.AutoCopy
            || !eventArgs.Current.Search.AutoCopy
        )
        {
            return;
        }

        // Preserve arrival order before UI dispatch; an older queued notification
        // must not supersede a route selection that started persisting afterward.
        long sequence = RouteAutoCopySequence.Next();
        if (Dispatcher.UIThread.CheckAccess())
        {
            await ClaimAfterPropertyChangeAsync(boxel, sequence);
            return;
        }

        Dispatcher.UIThread.Post(async () => await ClaimAfterPropertyChangeAsync(boxel, sequence));
    }

    internal async Task ClaimAfterPropertyChangeAsync(RouteWorkspaceViewModel source, long? sequence = null)
    {
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await ClaimAtSequenceAsync(source, sequence ?? RouteAutoCopySequence.Next());
        }
        catch (ObjectDisposedException) when (disposed)
        {
            // Disposal can race a PropertyChanged notification that was already
            // dispatched. Shutdown must not surface that expected race as an
            // unhandled exception on the UI synchronization context.
        }
    }

    internal async Task ClaimAfterPropertyChangeAsync(IBoxelSearchSession source, long? sequence = null)
    {
        try
        {
            await ClaimAtSequenceAsync(source, sequence);
        }
        catch (ObjectDisposedException) when (disposed)
        {
            // Disposal can race an already-dispatched property notification.
        }
    }

    private bool TryAdvanceSelection(long version, object? owner, out long opVersion)
    {
        lock (claimLock)
        {
            if (version <= selectionVersion)
            {
                opVersion = 0;
                return false;
            }

            selectionVersion = version;
            activeOwner = owner;
            opVersion = ++operationVersion;
            return true;
        }
    }

    private long BeginReconcileOperation()
    {
        lock (claimLock)
        {
            return ++operationVersion;
        }
    }

    private void SetActiveOwnerIfCurrent(long opVersion, object? owner)
    {
        lock (claimLock)
        {
            if (opVersion == operationVersion)
            {
                activeOwner = owner;
            }
        }
    }

    private bool IsCurrentOperation(long opVersion)
    {
        lock (claimLock)
        {
            return opVersion == operationVersion;
        }
    }

    private bool IsMutuallyExclusiveWithActiveOwner(RouteWorkspaceViewModel source)
    {
        object? owner;
        lock (claimLock)
        {
            owner = activeOwner;
        }

        if (ReferenceEquals(owner, source))
        {
            return false;
        }

        if (owner is RouteWorkspaceViewModel routeOwner)
        {
            bool bothCarriers = carrierRoutes.Contains(source) && carrierRoutes.Contains(routeOwner);
            return !bothCarriers && CanOwnAutoCopy(routeOwner);
        }

        if (owner is IBoxelSearchSession boxelOwner)
        {
            return CanOwnAutoCopy(boxelOwner);
        }

        return owner is null;
    }

    private static bool CanOwnAutoCopy(RouteWorkspaceViewModel route)
    {
        return route.HasRoute && route.AutoCopy;
    }

    private static bool CanOwnAutoCopy(IBoxelSearchSession boxelSearch)
    {
        return boxelSearch.Current.Search.AutoCopy;
    }
}
