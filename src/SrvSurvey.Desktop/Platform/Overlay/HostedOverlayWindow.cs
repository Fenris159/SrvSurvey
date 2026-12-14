using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace SrvSurvey.Desktop.Platform.Overlay;

internal sealed record PassiveOverlayWindowDefinition(
    string PlotterName,
    Func<OverlayPlatformCapabilities, Window> CreateWindow,
    Func<PixelRect, PixelSize, PixelPoint> FallbackPlacement,
    Action<OverlayPreparationResult>? ObservePreparation = null
)
{
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Runs before each poll; a reconciliation it requests replaces that poll's own pass.</summary>
    public Action? Tick { get; init; }

    /// <summary>When set alongside <see cref="Tick"/>, polls only while this predicate returns true or the panel is active.</summary>
    public Func<bool>? ShouldTick { get; init; }

    /// <summary>Runs before the window is created; returning false abandons this opening.</summary>
    public Func<bool>? BeginPresentation { get; init; }

    /// <summary>Runs once for every <see cref="BeginPresentation"/> call after its window is gone.</summary>
    public Action? EndPresentation { get; init; }

    /// <summary>Runs after overlay theme resources are applied and before the window is shown.</summary>
    public Action<Window>? ConfigureWindow { get; init; }

    /// <summary>Replaces standard sizing and placement while the window is eligible.</summary>
    public Func<HostedOverlayPlacement, PixelPoint>? Placement { get; init; }

    /// <summary>
    /// Replaces the default available/visible/foreground gate. Capability support is still required.
    /// </summary>
    public Func<GameWindowSnapshot, bool>? IsGameWindowEligible { get; init; }

    /// <summary>When false, the plotter name is only a host identity and need not be in the layout catalog.</summary>
    public bool RequiresLayoutCatalog { get; init; } = true;

    /// <summary>When false, skip theme, opacity, and registry registration so compositor hosts can remain unlisted.</summary>
    public bool ApplyLayoutTheme { get; init; } = true;

    /// <summary>Allows stream composition to retry click-through preparation on its next poll.</summary>
    public bool RetryPassivePreparationOnPoll { get; init; }
}

internal sealed class HostedOverlayPlacement
{
    private readonly LegacyOverlayLayout overlayLayout;
    private readonly PassiveOverlayWindowDefinition definition;

    internal HostedOverlayPlacement(
        Window window,
        Screen screen,
        PixelRect gameBounds,
        LegacyOverlayLayout overlayLayout,
        PassiveOverlayWindowDefinition definition
    )
    {
        Window = window;
        Screen = screen;
        GameBounds = gameBounds;
        this.overlayLayout = overlayLayout;
        this.definition = definition;
    }

    public Window Window { get; }

    public Screen Screen { get; }

    public PixelRect GameBounds { get; }

    /// <summary>Retains a coordinator's stricter safe area when growth anchoring follows custom placement.</summary>
    public PixelRect? VisibleBounds { get; set; }

    /// <summary>Applies layout-aware base dimensions before measuring a panel.</summary>
    public void SetBaseSize(double width, double height)
    {
        OverlayThemeResources.SetBaseSize(Window, overlayLayout, width, height);
    }

    public PixelSize PrepareSize()
    {
        PixelRect viewport = VisibleBounds ?? OverlayWindowPlacement.GetUsableBounds(GameBounds, Screen.WorkingArea);
        return OverlayWindowMetrics.PrepareForPlacement(
            Window,
            overlayLayout,
            definition.PlotterName,
            Screen.Scaling,
            viewport.Height,
            viewport.Width,
            applyScale: !definition.ApplyLayoutTheme
        );
    }

    public PixelPoint GetPosition(PixelSize size)
    {
        return TryGetLayoutPosition(size) ?? definition.FallbackPlacement(GameBounds, size);
    }

    public PixelPoint? TryGetLayoutPosition(PixelSize size)
    {
        return overlayLayout.GetPosition(definition.PlotterName, GameBounds, size);
    }
}

internal enum OverlayHostHealth
{
    Healthy,
    Unsupported,
    PassivePreparationFailed,
    Faulted,
    Disposed,
}

internal enum OverlayHostPhase
{
    Hidden,
    Opening,
    Visible,
    Closing,
    Disposed,
}

internal sealed record OverlayHostDiagnostic(
    string PlotterName,
    OverlayHostPhase Phase,
    OverlayHostHealth Health,
    string Status,
    Exception? Exception = null
);

internal sealed record OverlayPresentationSessionDependencies(
    Func<IOverlayPlatformService> CreatePlatform,
    Func<IGameWindowTracker> CreateGameWindowTracker,
    Func<TimeSpan, IHostedOverlayTimer> CreateTimer,
    LegacyOverlayLayout OverlayLayout,
    Action<OverlayHostDiagnostic>? ReportDiagnostic = null,
    OverlayWindowRegistry? WindowRegistry = null
)
{
    /// <summary>Bounds combined panels to the game-sized canvas instead of the larger physical monitor.</summary>
    public bool ConstrainToGameBounds { get; init; }
}

internal interface IHostedOverlayTimer : IDisposable
{
    event EventHandler? Tick;

    void Start();

    void Stop();
}

internal sealed class DispatcherHostedOverlayTimer : IHostedOverlayTimer
{
    private readonly OverlayDispatcherTimer timer;

    public DispatcherHostedOverlayTimer(TimeSpan interval)
    {
        timer = new OverlayDispatcherTimer { Interval = interval };
    }

    public event EventHandler? Tick
    {
        add => timer.Tick += value;
        remove => timer.Tick -= value;
    }

    public void Start() => timer.Start();

    public void Stop() => timer.Stop();

    public void Dispose() => timer.Stop();
}

internal sealed class HostedOverlayWindow : IDisposable
{
    private readonly PassiveOverlayWindowDefinition definition;
    private readonly IOverlayPlatformService platform;
    private readonly IGameWindowTracker gameWindowTracker;
    private readonly LegacyOverlayLayout overlayLayout;
    private readonly IHostedOverlayTimer timer;
    private readonly Action<OverlayHostDiagnostic>? reportDiagnostic;
    private readonly OverlayWindowRegistry windowRegistry;
    private readonly bool constrainToGameBounds;
    private readonly Action<HostedOverlayWindow> removeFromSession;
    private readonly Lock reconciliationGate = new();
    private readonly OverlayContentPlacement contentPlacement = new();
    private readonly OffscreenLiveOverlayPresentation? offscreenPresentation;
    private bool contentPlacementReady;
    private Window? window;
    private GameWindowSnapshot gameWindow = GameWindowSnapshot.Unavailable;
    private volatile bool wantsWindow;
    private volatile bool disposed;
    private bool reconciliationPosted;
    private bool isReconciling;
    private bool reconcileAgain;
    private int reconciliationCount;
    private int failureResetRequested;
    private bool isPresenting;
    private bool isVisible;
    private bool preparationFailureReported;
    private bool timerRunning;
    private int placementRevision;
    private PlacementCacheKey? lastPlacementKey;

    /// <summary>Initializes one panel host with its tracker, native platform, timer, and layout dependencies.</summary>
    public HostedOverlayWindow(
        PassiveOverlayWindowDefinition definition,
        OverlayPresentationSessionDependencies dependencies,
        Action<HostedOverlayWindow> removeFromSession
    )
    {
        this.definition = Validate(definition);
        ArgumentNullException.ThrowIfNull(dependencies);
        this.removeFromSession = removeFromSession ?? throw new ArgumentNullException(nameof(removeFromSession));
        ArgumentNullException.ThrowIfNull(dependencies.CreatePlatform);
        ArgumentNullException.ThrowIfNull(dependencies.CreateGameWindowTracker);
        ArgumentNullException.ThrowIfNull(dependencies.CreateTimer);
        ArgumentNullException.ThrowIfNull(dependencies.OverlayLayout);
        overlayLayout = dependencies.OverlayLayout;
        reportDiagnostic = dependencies.ReportDiagnostic;
        windowRegistry = dependencies.WindowRegistry ?? OverlayWindowRegistry.Shared;
        if (
            windowRegistry.UsesOffscreenVrPresentation
            && definition.RequiresLayoutCatalog
            && definition.ApplyLayoutTheme
        )
        {
            offscreenPresentation = new OffscreenLiveOverlayPresentation(windowRegistry);
        }
        constrainToGameBounds = dependencies.ConstrainToGameBounds;
        platform =
            dependencies.CreatePlatform()
            ?? throw new InvalidOperationException("The overlay platform factory returned null.");
        try
        {
            gameWindowTracker =
                dependencies.CreateGameWindowTracker()
                ?? throw new InvalidOperationException("The game-window tracker factory returned null.");
        }
        catch
        {
            TryDispose(platform);
            throw;
        }

        try
        {
            timer =
                dependencies.CreateTimer(definition.PollInterval)
                ?? throw new InvalidOperationException("The hosted overlay timer factory returned null.");
        }
        catch
        {
            TryDispose(gameWindowTracker);
            TryDispose(platform);
            throw;
        }

        try
        {
            timer.Tick += OnTimerTick;
            if (ShouldRunTimer())
            {
                timer.Start();
                timerRunning = true;
            }
        }
        catch
        {
            timerRunning = false;
            try
            {
                timer.Tick -= OnTimerTick;
            }
            catch
            {
                // Continue releasing every successfully acquired lease.
            }

            TryDispose(timer);
            TryDispose(gameWindowTracker);
            TryDispose(platform);
            throw;
        }
        windowRegistry.VrPresentationChanged += OnVrPresentationChanged;
        overlayLayout.Changed += OnOverlayLayoutChanged;
    }

    public event EventHandler? VisibilityChanged;

    public bool IsVisible => isVisible;

    public OverlayPlatformCapabilities Capabilities => platform.Capabilities;

    internal Window? CurrentWindow => offscreenPresentation?.Window ?? window;

    internal GameWindowSnapshot GameWindow => gameWindow;

    public OverlayHostHealth Health { get; private set; } = OverlayHostHealth.Healthy;

    public void Reconcile(bool wantsWindow)
    {
        if (disposed)
        {
            return;
        }

        this.wantsWindow = wantsWindow;
        if (definition.Placement is not null)
        {
            Interlocked.Increment(ref placementRevision);
        }
        if (!wantsWindow)
        {
            Interlocked.Exchange(ref failureResetRequested, 1);
        }
        if (Dispatcher.UIThread.CheckAccess())
        {
            ReconcileOnUiThread();
            return;
        }

        lock (reconciliationGate)
        {
            if (disposed || reconciliationPosted)
            {
                return;
            }

            reconciliationPosted = true;
        }

        Dispatcher.UIThread.Post(RunPostedReconciliation);
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed)
        {
            return;
        }

        disposed = true;
        timerRunning = false;
        lastPlacementKey = null;
        windowRegistry.VrPresentationChanged -= OnVrPresentationChanged;
        overlayLayout.Changed -= OnOverlayLayoutChanged;
        Exception? disposalFailure = null;
        Release(() => timer.Stop(), ref disposalFailure);
        Release(() => timer.Tick -= OnTimerTick, ref disposalFailure);
        Release(CloseWindow, ref disposalFailure);
        Release(() => offscreenPresentation?.Dispose(), ref disposalFailure);
        Release(() => timer.Dispose(), ref disposalFailure);
        Release(() => gameWindowTracker.Dispose(), ref disposalFailure);
        Release(() => platform.Dispose(), ref disposalFailure);
        Health = OverlayHostHealth.Disposed;
        removeFromSession(this);
        if (disposalFailure is not null)
        {
            ExceptionDispatchInfo.Capture(disposalFailure).Throw();
        }
    }

    /// <summary>Preserves the first shutdown failure while releasing every lease owned by this module.</summary>
    private static void Release(Action release, ref Exception? failure)
    {
        try
        {
            release();
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }
    }

    private static PassiveOverlayWindowDefinition Validate(PassiveOverlayWindowDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.PlotterName);
        ArgumentNullException.ThrowIfNull(definition.CreateWindow);
        ArgumentNullException.ThrowIfNull(definition.FallbackPlacement);
        if (definition.PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(definition),
                "A hosted overlay requires a positive polling interval."
            );
        }

        if (definition.RequiresLayoutCatalog)
        {
            _ = OverlayLayoutCatalog.GetRequired(definition.PlotterName);
        }

        return definition;
    }

    private static void TryDispose(IDisposable disposable)
    {
        try
        {
            disposable.Dispose();
        }
        catch
        {
            // Construction cleanup is best effort and preserves the root fault.
        }
    }

    private void OnTimerTick(object? sender, EventArgs eventArgs)
    {
        if (definition.RetryPassivePreparationOnPoll && Health == OverlayHostHealth.PassivePreparationFailed)
        {
            Health = OverlayHostHealth.Healthy;
        }

        int reconciliationsBeforeTick = reconciliationCount;
        definition.Tick?.Invoke();
        if (reconciliationCount == reconciliationsBeforeTick)
        {
            ReconcileOnUiThread();
        }
        else
        {
            UpdateTimerState();
        }
    }

    private void RunPostedReconciliation()
    {
        lock (reconciliationGate)
        {
            reconciliationPosted = false;
            if (disposed)
            {
                return;
            }
        }

        ReconcileOnUiThread();
    }

    private void ReconcileOnUiThread()
    {
        if (disposed)
        {
            return;
        }

        reconciliationCount = unchecked(reconciliationCount + 1);
        if (isReconciling)
        {
            reconcileAgain = true;
            return;
        }

        isReconciling = true;
        try
        {
            ReconcileSafely();
            if (reconcileAgain && !disposed)
            {
                reconcileAgain = false;
                ReconcileSafely();
            }
        }
        finally
        {
            isReconciling = false;
            reconcileAgain = false;
        }
    }

    private void ReconcileSafely()
    {
        try
        {
            ReconcileCore();
        }
        catch (Exception exception)
        {
            LatchFault(window is null ? OverlayHostPhase.Opening : OverlayHostPhase.Visible, exception);
        }
    }

    private bool HasActiveWindow =>
        offscreenPresentation is not null ? offscreenPresentation.Window is not null : window is not null;

    private bool HasActiveTick => definition.Tick is not null && (definition.ShouldTick?.Invoke() ?? true);

    private bool ShouldRunTimer()
    {
        if (disposed || Health == OverlayHostHealth.Faulted)
        {
            return false;
        }

        if (HasActiveTick)
        {
            return true;
        }

        if (
            Health == OverlayHostHealth.Unsupported
            || (Health == OverlayHostHealth.PassivePreparationFailed && !definition.RetryPassivePreparationOnPoll)
        )
        {
            return false;
        }

        return wantsWindow || HasActiveWindow;
    }

    private void UpdateTimerState()
    {
        bool shouldRun = ShouldRunTimer();
        if (shouldRun == timerRunning)
        {
            return;
        }

        if (shouldRun)
        {
            timer.Start();
            timerRunning = true;
        }
        else
        {
            timerRunning = false;
            timer.Stop();
        }
    }

    private void ReconcileCore()
    {
        if (Interlocked.Exchange(ref failureResetRequested, 0) != 0)
        {
            preparationFailureReported = false;
            if (Health is OverlayHostHealth.PassivePreparationFailed or OverlayHostHealth.Faulted)
            {
                Health = OverlayHostHealth.Healthy;
            }
        }

        if (
            disposed
            || Health
                is OverlayHostHealth.Unsupported
                    or OverlayHostHealth.PassivePreparationFailed
                    or OverlayHostHealth.Faulted
        )
        {
            UpdateTimerState();
            return;
        }

        if (!wantsWindow && !HasActiveWindow)
        {
            EndPresentation();
            SetVisible(false);
            UpdateTimerState();
            return;
        }

        gameWindow = gameWindowTracker.GetSnapshot();
        if (offscreenPresentation is not null)
        {
            ReconcileOffscreenPresentation();
            UpdateTimerState();
            return;
        }

        if (
            !platform.Capabilities.SupportsPassiveOverlay
            || !platform.Capabilities.SupportsClickThrough
            || !platform.Capabilities.SupportsGameWindowTracking
        )
        {
            Health = OverlayHostHealth.Unsupported;
            TryReportDiagnostic(
                new OverlayHostDiagnostic(
                    definition.PlotterName,
                    OverlayHostPhase.Hidden,
                    Health,
                    platform.Capabilities.StatusText
                )
            );
            CloseWindow();
            UpdateTimerState();
            return;
        }

        Health = OverlayHostHealth.Healthy;
        if (!wantsWindow || !IsGameWindowEligible(gameWindow))
        {
            CloseWindow();
            UpdateTimerState();
            return;
        }

        if (window is not null)
        {
            PositionWindow(window, gameWindow.ClientBounds);
            SetVisible(window.IsVisible);
            UpdateTimerState();
            return;
        }

        OpenWindow();
        UpdateTimerState();
    }

    /// <summary>Creates the panel and owns its presentation, measurement and screen-change subscriptions.</summary>
    private void OpenWindow()
    {
        if (!TryBeginPresentation())
        {
            return;
        }

        Window overlay =
            definition.CreateWindow(platform.Capabilities)
            ?? throw new InvalidOperationException($"The {definition.PlotterName} window factory returned null.");
        if (definition.ApplyLayoutTheme)
        {
            OverlayThemeResources.Apply(overlay, overlayLayout, definition.PlotterName, windowRegistry);
        }

        definition.ConfigureWindow?.Invoke(overlay);
        contentPlacementReady = false;
        lastPlacementKey = null;
        overlay.Opened += OnWindowOpened;
        overlay.Closed += OnWindowClosed;
        overlay.SizeChanged += OnWindowSizeChanged;
        overlay.Screens.Changed += OnScreensChanged;
        window = overlay;
        platform.PrepareWindowForShow(overlay);
        overlay.Show();
    }

    private bool TryBeginPresentation()
    {
        if (definition.BeginPresentation is { } beginPresentation)
        {
            bool proceed = beginPresentation();
            isPresenting = true;
            if (!proceed)
            {
                EndPresentation();
                return false;
            }
        }

        return true;
    }

    private void OnVrPresentationChanged(object? sender, EventArgs eventArgs) => ReconcileOnUiThread();

    private void OnOverlayLayoutChanged(object? sender, EventArgs eventArgs)
    {
        Interlocked.Increment(ref placementRevision);
    }

    private void ReconcileOffscreenPresentation()
    {
        if (
            !wantsWindow
            || !windowRegistry.IsVrPresentationActive
            || !windowRegistry.ShouldHost(definition.PlotterName)
        )
        {
            CloseWindow();
            return;
        }
        if (offscreenPresentation!.Window is null)
        {
            if (!TryBeginPresentation())
            {
                return;
            }
            offscreenPresentation.Open(definition, platform.Capabilities, overlayLayout);
        }
        SetVisible(offscreenPresentation.Refresh(overlayLayout, definition.PlotterName));
    }

    /// <summary>Prepares a shown panel and defers its growth anchor until initial layout is measured.</summary>
    private void OnWindowOpened(object? sender, EventArgs eventArgs)
    {
        if (sender is not Window opened || !ReferenceEquals(window, opened))
        {
            return;
        }

        PositionWindow(opened, gameWindow.ClientBounds);
        OverlayPreparationResult preparation = platform.PreparePassiveWindow(opened);
        definition.ObservePreparation?.Invoke(preparation);
        if (!preparation.IsClickThrough)
        {
            Health = OverlayHostHealth.PassivePreparationFailed;
            if (!preparationFailureReported)
            {
                preparationFailureReported = true;
                TryReportDiagnostic(
                    new OverlayHostDiagnostic(
                        definition.PlotterName,
                        OverlayHostPhase.Opening,
                        Health,
                        preparation.Status
                    )
                );
            }
            CloseWindow();
            return;
        }

        preparationFailureReported = false;
        SetVisible(opened.IsVisible);
        if (definition.RequiresLayoutCatalog)
        {
            // Loaded follows the initial measure/render pass, including deferred item templates.
            Dispatcher.UIThread.Post(() => CompleteInitialPlacement(opened), DispatcherPriority.Loaded);
        }
    }

    /// <summary>Seeds legacy positions from realized content without overwriting a retained corner after reopening.</summary>
    private void CompleteInitialPlacement(Window opened)
    {
        if (!disposed && ReferenceEquals(window, opened))
        {
            contentPlacementReady = true;
            lastPlacementKey = null;
            ReconcileOnUiThread();
        }
    }

    /// <summary>Releases a closed window while retaining its content corner for the next presentation.</summary>
    private void OnWindowClosed(object? sender, EventArgs eventArgs)
    {
        if (sender is not Window closed || !ReferenceEquals(window, closed))
        {
            return;
        }

        closed.SizeChanged -= OnWindowSizeChanged;
        closed.Screens.Changed -= OnScreensChanged;
        closed.Opened -= OnWindowOpened;
        closed.Closed -= OnWindowClosed;
        window = null;
        lastPlacementKey = null;
        EndPresentation();
        SetVisible(false);
        UpdateTimerState();
    }

    /// <summary>Repositions measured content immediately, using the existing reconciliation guard.</summary>
    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs eventArgs)
    {
        if (isVisible && ReferenceEquals(sender, window))
        {
            lastPlacementKey = null;
            // Bounds may still describe the previous layout during SizeChanged.
            // Reuse the posted reconciliation path after measurement completes.
            lock (reconciliationGate)
            {
                if (disposed || reconciliationPosted)
                {
                    return;
                }
                reconciliationPosted = true;
            }
            Dispatcher.UIThread.Post(RunPostedReconciliation);
        }
    }

    /// <summary>Reevaluates the corner after a monitor or scaling configuration change.</summary>
    private void OnScreensChanged(object? sender, EventArgs eventArgs)
    {
        contentPlacement.Reset();
        lastPlacementKey = null;
        ReconcileOnUiThread();
    }

    /// <summary>Evaluates whether the current game window permits this panel to be presented.</summary>
    private bool IsGameWindowEligible(GameWindowSnapshot snapshot)
    {
        return definition.IsGameWindowEligible?.Invoke(snapshot)
            ?? (snapshot.IsAvailable && snapshot.IsVisible && snapshot.IsForeground);
    }

    /// <summary>Updates automatic placement without fighting an active user drag.</summary>
    private void PositionWindow(Window target, PixelRect gameBounds)
    {
        if (ManagedOverlayWindowDragSession.IsDragging(target) || windowRegistry.IsCombinedDragging(target))
        {
            lastPlacementKey = null;
            return;
        }
        Screen? screen = target.Screens.ScreenFromBounds(gameBounds) ?? target.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        Control? presentationRoot = OverlayThemeResources.GetPresentationRoot(target);
        RegisteredOverlayWindow? registered = windowRegistry.TryGetRegistration(target);
        PlacementCacheKey cacheKey = CreatePlacementCacheKey(target, screen, gameBounds, presentationRoot, registered);
        if (
            lastPlacementKey == cacheKey
            && target.IsMeasureValid
            && target.IsArrangeValid
            && (presentationRoot is null || (presentationRoot.IsMeasureValid && presentationRoot.IsArrangeValid))
        )
        {
            return;
        }

        if (definition.ApplyLayoutTheme)
        {
            OverlayThemeResources.ApplyOpacity(target, overlayLayout, definition.PlotterName, screen.Scaling);
        }

        var placement = new HostedOverlayPlacement(target, screen, gameBounds, overlayLayout, definition);
        PixelPoint position = definition.Placement?.Invoke(placement) ?? placement.GetPosition(placement.PrepareSize());
        if (definition.RequiresLayoutCatalog && contentPlacementReady)
        {
            RegisteredOverlayWindow metricsTarget =
                registered ?? new RegisteredOverlayWindow(target, definition.PlotterName);
            PixelSize size = OverlayWindowMetrics.GetPixelSize(metricsTarget);
            PixelRect monitor = OverlayContentPlacement.GetMonitorBounds(target, position, size, gameBounds);
            PixelRect? viewport = constrainToGameBounds ? gameBounds : null;
            if (placement.VisibleBounds is { } safeBounds)
            {
                viewport = (viewport ?? monitor).Intersect(safeBounds);
            }
            position = contentPlacement.Resolve(
                position,
                size,
                monitor,
                gameBounds,
                overlayLayout.Placements.GetValueOrDefault(definition.PlotterName),
                viewport,
                followPlacementAnchors: presentationRoot is IOverlayPanelSizePolicy { FollowPlacementAnchors: true }
            );
        }
        if (target.Position != position)
        {
            target.Position = position;
        }

        lastPlacementKey = CreatePlacementCacheKey(target, screen, gameBounds, presentationRoot, registered);
    }

    private PlacementCacheKey CreatePlacementCacheKey(
        Window target,
        Screen screen,
        PixelRect gameBounds,
        Control? presentationRoot,
        RegisteredOverlayWindow? registered
    )
    {
        return new PlacementCacheKey(
            gameBounds,
            screen.Scaling,
            screen.WorkingArea,
            target.Bounds,
            presentationRoot?.Bounds ?? default,
            registered?.PresentationVisual?.Bounds ?? default,
            target.Position,
            OverlayThemeResources.GetPresentationScaling(target, screen.Scaling),
            Volatile.Read(ref placementRevision),
            contentPlacementReady
        );
    }

    /// <summary>Closes the current presentation and detaches its native lifecycle subscriptions.</summary>
    private void CloseWindow()
    {
        if (offscreenPresentation is not null)
        {
            offscreenPresentation.Close();
            EndPresentation();
            SetVisible(false);
            return;
        }
        Window? closing = window;
        if (closing is null)
        {
            EndPresentation();
            return;
        }

        window = null;
        lastPlacementKey = null;
        closing.Opened -= OnWindowOpened;
        closing.Closed -= OnWindowClosed;
        closing.SizeChanged -= OnWindowSizeChanged;
        closing.Screens.Changed -= OnScreensChanged;
        closing.Close();
        EndPresentation();
        SetVisible(false);
    }

    private void EndPresentation()
    {
        if (!isPresenting)
        {
            return;
        }

        isPresenting = false;
        definition.EndPresentation?.Invoke();
    }

    private void SetVisible(bool value)
    {
        if (isVisible == value)
        {
            return;
        }

        isVisible = value;
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LatchFault(OverlayHostPhase phase, Exception exception)
    {
        Health = OverlayHostHealth.Faulted;
        try
        {
            CloseWindow();
            UpdateTimerState();
        }
        catch
        {
            // Preserve the first lifecycle fault as the diagnostic cause.
        }

        TryReportDiagnostic(
            new OverlayHostDiagnostic(definition.PlotterName, phase, Health, exception.Message, exception)
        );
    }

    private void TryReportDiagnostic(OverlayHostDiagnostic diagnostic)
    {
        try
        {
            reportDiagnostic?.Invoke(diagnostic);
        }
        catch
        {
            // Diagnostics must not destabilize the lifecycle being reported.
        }
    }

    private readonly record struct PlacementCacheKey(
        PixelRect GameBounds,
        double ScreenScaling,
        PixelRect WorkingArea,
        Rect WindowBounds,
        Rect ContentBounds,
        Rect PresentationVisualBounds,
        PixelPoint WindowPosition,
        double RenderScaling,
        int LayoutRevision,
        bool ContentPlacementReady
    );
}
