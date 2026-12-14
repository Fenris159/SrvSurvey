using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class OverlayWindowRegistry
{
    private readonly ConditionalWeakTable<Window, Registration> registrations = [];
    private readonly List<WeakReference<Window>> windows = [];
    private readonly HashSet<string> userHiddenPlotters = new(StringComparer.Ordinal);
    private HashSet<string> vehicleExcludedPlotters = new(StringComparer.Ordinal);
    private bool galaxyMapContextActive;
    private bool editorSuppressed;
    private readonly HashSet<Window> combinedDragWindows = [];
    private bool manualSuppressed;
    private bool suitSuppressed;
    private bool sessionSuppressed;
    private OverlayPriorityFacts priorityFacts;
    private bool isReconciling;
    private bool reconcileAgain;

    public static OverlayWindowRegistry Shared { get; } = new();

    internal bool UsesOffscreenVrPresentation { get; private set; }

    internal bool IsVrPresentationActive { get; private set; }

    internal event EventHandler? VrPresentationChanged;

    internal void EnableOffscreenVrPresentation() => UsesOffscreenVrPresentation = true;

    internal void SetVrPresentationActive(bool active)
    {
        if (!UsesOffscreenVrPresentation || IsVrPresentationActive == active)
        {
            return;
        }

        Dispatcher.UIThread.VerifyAccess();
        IsVrPresentationActive = active;
        VrPresentationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reports accepted user gestures from native and combined presenters, excluding automatic placement.</summary>
    internal event Action<Window, PixelPoint>? UserPositionChanged;

    /// <summary>Publishes a pointer-driven panel position to its active placement session.</summary>
    internal void ReportUserPosition(Window window, PixelPoint position) =>
        UserPositionChanged?.Invoke(window, position);

    /// <summary>Prevents polling from repositioning a combined panel during a pointer gesture.</summary>
    internal void SetCombinedDragging(Window window, bool dragging)
    {
        if (dragging)
        {
            combinedDragWindows.Add(window);
        }
        else
        {
            combinedDragWindows.Remove(window);
        }
    }

    /// <summary>Indicates whether the combined presenter currently owns a panel gesture.</summary>
    internal bool IsCombinedDragging(Window window) => combinedDragWindows.Contains(window);

    public event EventHandler? Changed;

    /// <summary>Allows live panels and position-editor windows to share native attributes before their first map.</summary>
    internal event Action<Window>? WindowPreparing;

    /// <summary>Applies presentation policy without enrolling editor controls or previews in live visibility rules.</summary>
    internal void PrepareWindow(Window window)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(window);
        WindowPreparing?.Invoke(window);
    }

    /// <summary>Indicates whether galaxy-map visibility policy is active for registered live overlays.</summary>
    public bool IsGalaxyMapContextActive => galaxyMapContextActive;

    /// <summary>Registers a live panel before showing it; editor previews share native preparation but keep a separate lifecycle.</summary>
    public void Register(Window window, string plotterName, bool participatesInPlacement = true)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(window);
        ArgumentException.ThrowIfNullOrWhiteSpace(plotterName);
        OverlayLayoutDefinition definition = OverlayLayoutCatalog.GetRequired(plotterName);
        if (registrations.TryGetValue(window, out Registration? existing))
        {
            if (!string.Equals(existing.PlotterName, plotterName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{window.GetType().Name} is already registered as "
                        + $"'{existing.PlotterName}', not '{plotterName}'."
                );
            }

            return;
        }

        EventHandler opened = (_, _) => OnWindowOpened(window);
        EventHandler closed = (_, _) => Unregister(window);
        OverlayVisibilityFacts facts = CreateFacts(definition, requested: false);
        registrations.Add(
            window,
            new Registration(
                definition.Id,
                plotterName,
                opened,
                closed,
                facts,
                OverlayVisibilityPolicy.Evaluate(facts),
                participatesInPlacement
            )
        );
        windows.Add(new WeakReference<Window>(window));
        window.Opened += opened;
        window.Closed += closed;
        PrepareWindow(window);
        ReconcileAndNotify();
    }

    public void SetGalaxyMapContextActive(bool active)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (galaxyMapContextActive == active)
        {
            return;
        }

        galaxyMapContextActive = active;
        ReconcileAndNotify();
    }

    public bool IsUserVisible(string plotterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plotterName);
        _ = OverlayLayoutCatalog.GetRequired(plotterName);
        return !userHiddenPlotters.Contains(plotterName);
    }

    public void SetUserVisibility(string plotterName, bool visible)
    {
        VerifyAccessWhenWindowsAreRegistered();
        ArgumentException.ThrowIfNullOrWhiteSpace(plotterName);
        _ = OverlayLayoutCatalog.GetRequired(plotterName);
        bool changed = visible ? userHiddenPlotters.Remove(plotterName) : userHiddenPlotters.Add(plotterName);
        if (!changed)
        {
            return;
        }

        ReconcileAndNotify();
    }

    public void SetVehicleExcludedPlotters(IEnumerable<string> plotterNames)
    {
        VerifyAccessWhenWindowsAreRegistered();
        var next = plotterNames.ToHashSet(StringComparer.Ordinal);
        if (vehicleExcludedPlotters.SetEquals(next))
        {
            return;
        }

        vehicleExcludedPlotters = next;
        ReconcileAndNotify();
    }

    internal void SetEditorSuppressed(bool suppressed)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (editorSuppressed == suppressed)
        {
            return;
        }

        editorSuppressed = suppressed;
        ReconcileAndNotify();
    }

    internal void SetGlobalSuppression(bool manualSuppressed, bool suitSuppressed, bool sessionSuppressed)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (
            this.manualSuppressed == manualSuppressed
            && this.suitSuppressed == suitSuppressed
            && this.sessionSuppressed == sessionSuppressed
        )
        {
            return;
        }

        this.manualSuppressed = manualSuppressed;
        this.suitSuppressed = suitSuppressed;
        this.sessionSuppressed = sessionSuppressed;
        ReconcileAndNotify();
    }

    internal void SetPriorityFacts(OverlayPriorityFacts facts)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (priorityFacts == facts)
        {
            return;
        }

        priorityFacts = facts;
        ReconcileAndNotify();
    }

    /// <summary>Clears per-session visibility and suppression flags when tearing down or switching commander sessions.</summary>
    internal void ResetSessionState()
    {
        Dispatcher.UIThread.VerifyAccess();
        userHiddenPlotters.Clear();
        vehicleExcludedPlotters.Clear();
        combinedDragWindows.Clear();
        galaxyMapContextActive = false;
        editorSuppressed = false;
        manualSuppressed = false;
        suitSuppressed = false;
        sessionSuppressed = false;
        priorityFacts = default;
        SetVrPresentationActive(false);
        UsesOffscreenVrPresentation = false;
        ReconcileAndNotify();
    }

    public IReadOnlyList<RegisteredOverlayWindow> Snapshot()
    {
        var result = new List<RegisteredOverlayWindow>(windows.Count);
        for (int index = windows.Count - 1; index >= 0; index--)
        {
            if (
                !windows[index].TryGetTarget(out Window? window)
                || !registrations.TryGetValue(window, out Registration? registration)
            )
            {
                windows.RemoveAt(index);
                continue;
            }

            result.Add(
                new RegisteredOverlayWindow(
                    window,
                    registration.PlotterName,
                    registration.PresentationVisual,
                    registration.Presented,
                    registration.ParticipatesInPlacement
                )
            );
        }

        result.Reverse();
        return result;
    }

    internal RegisteredOverlayWindow? TryGetRegistration(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return registrations.TryGetValue(window, out Registration? registration)
            ? new RegisteredOverlayWindow(
                window,
                registration.PlotterName,
                registration.PresentationVisual,
                registration.Presented,
                registration.ParticipatesInPlacement
            )
            : null;
    }

    internal bool TryGetPlotterName(Window window, out string plotterName)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (registrations.TryGetValue(window, out Registration? registration))
        {
            plotterName = registration.PlotterName;
            return true;
        }

        plotterName = string.Empty;
        return false;
    }

    internal bool ShouldPresent(string plotterName)
    {
        OverlayLayoutDefinition definition = OverlayLayoutCatalog.GetRequired(plotterName);
        return OverlayVisibilityPolicy.Evaluate(CreateFacts(definition, requested: true)).ShouldPresent;
    }

    internal bool ShouldPresent(Window window) => GetDecision(window).ShouldPresent;

    internal bool ShouldHost(string plotterName)
    {
        OverlayLayoutDefinition definition = OverlayLayoutCatalog.GetRequired(plotterName);
        return OverlayVisibilityPolicy.Evaluate(CreateFacts(definition, requested: true)).ShouldHost;
    }

    internal OverlayVisibilityDecision GetDecision(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return registrations.TryGetValue(window, out Registration? registration)
            ? registration.Decision
            : throw new InvalidOperationException($"{window.GetType().Name} is not registered as an overlay.");
    }

    internal static bool ShouldPresentInContext(string plotterName, bool galaxyMapActive)
    {
        return !galaxyMapActive || OverlayLayoutCatalog.GetRequired(plotterName).ShowInGalaxyMap;
    }

    internal static bool ResolvePresentationVisibility(
        string plotterName,
        bool requestedVisibility,
        bool galaxyMapActive,
        bool userVisible = true
    )
    {
        return requestedVisibility && userVisible && ShouldPresentInContext(plotterName, galaxyMapActive);
    }

    internal void SetPresentationVisual(
        Window window,
        Visual? presentationVisual,
        Action<bool>? synchronizeVisibility = null
    )
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(window);
        if (!registrations.TryGetValue(window, out Registration? registration))
        {
            return;
        }

        registration.PresentationVisual = presentationVisual;
        registration.SynchronizeVisibility = synchronizeVisibility;
        registration.Facts = registration.Facts with { Requested = presentationVisual is not null };
        ReconcileAndNotify();
    }

    internal void SetPresentationVisible(Window window, bool visible)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(window);
        if (
            !registrations.TryGetValue(window, out Registration? registration)
            || registration.PresentationVisual is null
        )
        {
            return;
        }

        if (registration.Facts.Requested == visible)
        {
            return;
        }

        registration.Facts = registration.Facts with { Requested = visible };
        ReconcileAndNotify();
    }

    private void OnWindowOpened(Window window)
    {
        if (!registrations.TryGetValue(window, out Registration? registration))
        {
            return;
        }

        registration.Facts = registration.Facts with { Requested = true };
        ReconcileAndNotify();
    }

    private OverlayVisibilityFacts CreateFacts(OverlayLayoutDefinition definition, bool requested)
    {
        return new OverlayVisibilityFacts(
            Requested: requested,
            HostEligible: true,
            // Colonization availability pins manual display; its coordinator owns automatic visibility.
            UserEnabled: definition.Name == "PlotBuildCommodities" || IsUserVisible(definition.Name),
            GalaxyMapAllowed: !galaxyMapContextActive || definition.ShowInGalaxyMap,
            EditorSuppressed: editorSuppressed,
            ManualSuppressed: manualSuppressed,
            // Suit preferences hide other activities while combat panels keep their own visibility rules.
            SuitSuppressed: suitSuppressed && definition.Name is not ("PlotFootCombat" or "PlotMassacre"),
            SessionSuppressed: sessionSuppressed,
            PriorityObscured: OverlayPriorityRules.IsObscured(definition.Id, IsAnyPresented, priorityFacts),
            VehicleAllowed: !vehicleExcludedPlotters.Contains(definition.Name)
        );
    }

    private bool IsAnyPresented(OverlayId id)
    {
        return GetRegisteredWindows()
            .Any(window =>
                registrations.TryGetValue(window, out Registration? registration)
                && registration.Id == id
                && registration.Presented
            );
    }

    private void ReconcileAndNotify()
    {
        if (isReconciling)
        {
            reconcileAgain = true;
            return;
        }

        isReconciling = true;
        try
        {
            do
            {
                reconcileAgain = false;
                ReconcileCore();
            } while (reconcileAgain);
        }
        finally
        {
            isReconciling = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ReconcileCore()
    {
        var entries = new List<(Window Window, Registration Registration)>();
        foreach (Window window in GetRegisteredWindows())
        {
            if (registrations.TryGetValue(window, out Registration? registration))
            {
                // Hide clears Owner, including recursively hidden children. Snapshot every visible owner before hiding any.
                if (window.IsVisible)
                {
                    registration.PresentationOwner = window.Owner as Window;
                }
                entries.Add((window, registration));
            }
        }
        for (int pass = 0; pass <= entries.Count; pass++)
        {
            bool[] previousPresented = entries.Select(entry => entry.Registration.Presented).ToArray();
            foreach (Registration? registration in entries.Select(entry => entry.Registration))
            {
                OverlayLayoutDefinition definition = OverlayLayoutCatalog.GetRequired(registration.Id);
                registration.Facts = CreateFacts(definition, registration.Facts.Requested);
                registration.Decision = OverlayVisibilityPolicy.Evaluate(registration.Facts);
            }

            foreach (
                (Window Window, Registration Registration) entry in entries.Where(entry =>
                    !entry.Registration.Decision.ShouldPresent
                )
            )
            {
                ApplyVisibility(entry.Window, entry.Registration, visible: false);
            }

            foreach (
                (Window Window, Registration Registration) entry in entries.Where(entry =>
                    entry.Registration.Decision.ShouldPresent
                )
            )
            {
                ApplyVisibility(entry.Window, entry.Registration, visible: true);
            }

            if (entries.Select(entry => entry.Registration.Presented).SequenceEqual(previousPresented))
            {
                break;
            }
        }
    }

    private static void ApplyVisibility(Window window, Registration registration, bool visible)
    {
        if (registration.PresentationOwner is { PlatformImpl: null })
        {
            // Hidden children are detached by Avalonia, so an owner closing must still release its saved children.
            window.Close();
            registration.Presented = false;
            return;
        }

        if (registration.PresentationVisual is not null)
        {
            // An offscreen presenter must be attached and laid out before Changed observers
            // can publish a newly visible surface or route pointer events to it.
            registration.SynchronizeVisibility?.Invoke(visible);
            registration.PresentationVisible = visible;
            registration.Presented = visible;
            return;
        }

        if (window.IsVisible == visible)
        {
            registration.Presented = window.IsVisible;
            return;
        }

        try
        {
            if (visible)
            {
                if (registration.PresentationOwner is { } owner)
                {
                    window.Show(owner);
                }
                else
                {
                    window.Show();
                }
            }
            else
            {
                window.Hide();
            }
        }
        catch (InvalidOperationException)
        {
            // The owning coordinator closed the panel during reconciliation.
        }

        registration.Presented = window.IsVisible;
    }

    private List<Window> GetRegisteredWindows()
    {
        var result = new List<Window>(windows.Count);
        for (int index = windows.Count - 1; index >= 0; index--)
        {
            if (!windows[index].TryGetTarget(out Window? window) || !registrations.TryGetValue(window, out _))
            {
                windows.RemoveAt(index);
                continue;
            }

            result.Add(window);
        }

        return result;
    }

    private void VerifyAccessWhenWindowsAreRegistered()
    {
        if (windows.Count > 0)
        {
            Dispatcher.UIThread.VerifyAccess();
        }
    }

    private void Unregister(Window window)
    {
        combinedDragWindows.Remove(window);
        Dispatcher.UIThread.VerifyAccess();
        if (!registrations.TryGetValue(window, out Registration? registration))
        {
            return;
        }

        window.Opened -= registration.OpenedHandler;
        window.Closed -= registration.ClosedHandler;
        registrations.Remove(window);
        for (int index = windows.Count - 1; index >= 0; index--)
        {
            if (!windows[index].TryGetTarget(out Window? candidate) || ReferenceEquals(candidate, window))
            {
                windows.RemoveAt(index);
            }
        }

        ReconcileAndNotify();
    }

    private sealed class Registration(
        OverlayId id,
        string plotterName,
        EventHandler openedHandler,
        EventHandler closedHandler,
        OverlayVisibilityFacts facts,
        OverlayVisibilityDecision decision,
        bool participatesInPlacement
    )
    {
        public OverlayId Id { get; } = id;

        public string PlotterName { get; } = plotterName;

        public EventHandler OpenedHandler { get; } = openedHandler;

        public EventHandler ClosedHandler { get; } = closedHandler;

        public Visual? PresentationVisual { get; set; }

        public Action<bool>? SynchronizeVisibility { get; set; }

        public Window? PresentationOwner { get; set; }

        public bool PresentationVisible { get; set; }

        public bool Presented { get; set; }

        public bool ParticipatesInPlacement { get; } = participatesInPlacement;

        public OverlayVisibilityFacts Facts { get; set; } = facts;

        public OverlayVisibilityDecision Decision { get; set; } = decision;
    }
}

public sealed record RegisteredOverlayWindow(
    Window Window,
    string PlotterName,
    Visual? PresentationVisual = null,
    bool IsVisible = false,
    bool ParticipatesInPlacement = true
)
{
    public Visual RenderSource => PresentationVisual ?? Window;
}

internal static class OverlayWindowMetrics
{
    /// <summary>Measures the current shared presentation in physical pixels on its rendering surface before placement.</summary>
    public static PixelSize PrepareForPlacement(
        Window window,
        LegacyOverlayLayout layout,
        string plotterName,
        double targetScaling,
        int? viewportHeight = null,
        int? viewportWidth = null,
        bool applyScale = true
    )
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(plotterName);
        OverlayLayoutDefinition definition = OverlayLayoutCatalog.GetRequired(plotterName);
        double scaling = NormalizeScaling(OverlayThemeResources.GetPresentationScaling(window, targetScaling));
        int scaleIndex = layout.GetScaleIndex(plotterName);
        if (applyScale)
        {
            OverlayThemeResources.ApplyScale(window, scaleIndex, scaling);
        }
        double fallbackScale = scaling * OverlayScaleCatalog.GetRelativeScale(scaleIndex, scaling);
        int width = viewportWidth ?? window.Screens.ScreenFromWindow(window)?.WorkingArea.Width ?? 1920;
        OverlayThemeResources.ApplyPanelViewportWidth(
            OverlayThemeResources.GetPresentationRoot(window),
            Math.Max(1, width - 16) / Math.Max(0.01, fallbackScale)
        );
        if (OverlayThemeResources.GetPresentationRoot(window) is IOverlayPanelViewportAware panel)
        {
            int height = viewportHeight ?? window.Screens.ScreenFromWindow(window)?.WorkingArea.Height ?? 1080;
            panel.SetAvailableHeight(Math.Max(1, height - 16) / Math.Max(0.01, fallbackScale));
        }
        window.UpdateLayout();
        PixelSize fallback = ScalePixelSize(definition.PreviewSize, fallbackScale);
        return GetMeasuredPresentationSize(window, scaling) ?? GetPixelSize(window, fallback, scaling);
    }

    /// <summary>Reports the rendered panel footprint, falling back to host or catalog geometry until measured.</summary>
    public static PixelSize GetPixelSize(RegisteredOverlayWindow registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        double scaling = NormalizeScaling(
            OverlayThemeResources.GetPresentationScaling(registered.Window, registered.Window.RenderScaling)
        );
        PixelSize previewSize = OverlayLayoutCatalog.GetRequired(registered.PlotterName).PreviewSize;
        PixelSize fallback = ScalePixelSize(previewSize, scaling);
        return GetMeasuredPresentationSize(registered.Window, scaling)
            ?? GetPixelSize(registered.Window, fallback, scaling, registered.PresentationVisual);
    }

    /// <summary>Measures the shared panel's transformed footprint without native resize lag or transparent host padding.</summary>
    private static PixelSize? GetMeasuredPresentationSize(Window window, double scaling)
    {
        if (
            OverlayThemeResources.GetPresentationRoot(window) is not UserControl panel
            || panel.Bounds.Width <= 0
            || panel.Bounds.Height <= 0
            || TopLevel.GetTopLevel(panel) is not { } surface
        )
        {
            return null;
        }
        if (
            panel.TranslatePoint(default, surface) is not { } start
            || panel.TranslatePoint(new Point(panel.Bounds.Width, panel.Bounds.Height), surface) is not { } end
        )
        {
            return null;
        }
        return new PixelSize(
            Math.Max(1, (int)Math.Ceiling((end.X - start.X) * scaling)),
            Math.Max(1, (int)Math.Ceiling((end.Y - start.Y) * scaling))
        );
    }

    /// <summary>Converts a logical footprint to positive enclosing physical pixel dimensions.</summary>
    private static PixelSize ScalePixelSize(PixelSize size, double scaling) =>
        new(
            Math.Max(1, (int)Math.Ceiling(size.Width * scaling)),
            Math.Max(1, (int)Math.Ceiling(size.Height * scaling))
        );

    private static PixelSize GetPixelSize(
        Window window,
        PixelSize fallback,
        double scaling,
        Visual? presentation = null
    )
    {
        double logicalWidth =
            presentation is not null && presentation.Bounds.Width > 0 ? presentation.Bounds.Width : window.Bounds.Width;
        if (!(logicalWidth > 0))
        {
            logicalWidth = window.Width;
        }

        double logicalHeight =
            presentation is not null && presentation.Bounds.Height > 0
                ? presentation.Bounds.Height
                : window.Bounds.Height;
        if (!(logicalHeight > 0))
        {
            logicalHeight = window.Height;
        }

        int width =
            double.IsFinite(logicalWidth) && logicalWidth > 0
                ? (int)Math.Ceiling(logicalWidth * scaling)
                : fallback.Width;
        int height =
            double.IsFinite(logicalHeight) && logicalHeight > 0
                ? (int)Math.Ceiling(logicalHeight * scaling)
                : fallback.Height;
        return new PixelSize(Math.Max(width, 1), Math.Max(height, 1));
    }

    private static double NormalizeScaling(double scaling) => double.IsFinite(scaling) && scaling > 0 ? scaling : 1d;
}
