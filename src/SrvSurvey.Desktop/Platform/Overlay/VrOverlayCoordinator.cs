using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Threading;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform.Overlay;

public sealed class VrOverlayCoordinator : IDisposable
{
    private const long DragUpdateIntervalMs = 32;
    private const long AutoEnableRetryMs = 2000;

    // SteamVR reports the pointer against where the panel was a few frames ago. Correcting the whole error
    // on every update repeats the same correction and flings the panel away; a quarter of it settles.
    private const double DragFollow = 0.25;

    /// <summary>A trigger press shorter than this picks a panel up until the next click.</summary>
    internal const long ClickMaxMs = 350;
    private const long DisconnectedProbeIntervalMs = 1_500;
    private readonly VrOverlayViewModel viewModel;
    private readonly OverlayWindowRegistry registry;
    private readonly IVrOverlayRuntime runtime;
    private readonly Func<string, bool> processDetector;
    private readonly Func<string?> modeProvider;
    private readonly Func<long> clock;
    private readonly OverlayDispatcherTimer timer;
    private readonly OverlayDispatcherTimer interactionTimer;
    private VrOverlayInputRouter? inputRouter;
    private VrControllerInputService? vrControllerInput;
    private bool lastVrShortcutsEnabled;
    private bool timerRunning;
    private long lastDisconnectedProbeMs;
    private readonly Dictionary<string, VrOverlaySurface> published = new(StringComparer.Ordinal);
    private readonly Queue<(VrOverlayPointerEvent Pointer, long PolledAt)> retainedPointerEvents = new();
    private readonly VrOverlayCalibrationSession calibrationSession = new();
    private IReadOnlyList<VrOverlaySurface> calibrationRegistrations = [];
    private string? activeDragPlotter;
    private double dragGrabNormX;
    private double dragGrabNormY;
    private double lastAppliedDragNormX;
    private double lastAppliedDragNormY;
    private long lastDragApplyMs;
    private bool appliedDragInCurrentPollBatch;
    private bool sawDragMoveSinceLastApply;
    private double pendingDragDepthWheel;
    private double dragPressedMs;
    private uint dragDevice;
    private Vector3 carriedPosition;
    private VrOverlayCalibration? carryStart;
    private float carryReach;
    private float lastOpenVrYawOffset;
    private bool synchronizing;
    private bool disposed;
    private bool interactionEnabledBeforeAdjustment;
    private bool adjustmentWantsInteraction;
    private long? lastAutoEnableMs;

    public VrOverlayCoordinator(
        VrOverlayViewModel viewModel,
        OverlayWindowRegistry? registry = null,
        IVrOverlayRuntime? runtime = null,
        Func<string, bool>? processDetector = null,
        Func<string?>? modeProvider = null,
        VrOverlayInputRouter? inputRouter = null,
        Func<long>? clock = null
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        this.registry = registry ?? OverlayWindowRegistry.Shared;
        this.runtime =
            runtime
            ?? new VrOverlayRuntimeRouter(
                () => viewModel.SelectedPlatformProfile.Id,
                edvrControllerInput: () => viewModel.EdvrControllerInput,
                isCustomRuntime: () => viewModel.IsCustomRuntime
            );
        this.processDetector = processDetector ?? IsProcessRunning;
        this.modeProvider = modeProvider ?? (() => null);
        this.inputRouter = inputRouter;
        this.clock = clock ?? (() => Environment.TickCount64);
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.CalibrationChanged += OnCalibrationChanged;
        viewModel.ConnectionCheckRequested += OnConnectionCheckRequested;
        viewModel.InteractionToggleRequested += OnInteractionToggleRequested;
        viewModel.PlaceInFrontRequested += OnPlaceInFrontRequested;
        this.registry.Changed += OnRegistryChanged;
        ShortcutCaptureSession.ActiveChanged += OnShortcutCaptureActiveChanged;
        timer = new OverlayDispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += OnTimerTick;
        interactionTimer = new OverlayDispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        interactionTimer.Tick += OnInteractionTimerTick;
        Synchronize();
    }

    public bool IsInteractionEnabled { get; private set; }

    public void SetVrControllerInput(VrControllerInputService? service)
    {
        if (ReferenceEquals(vrControllerInput, service))
        {
            return;
        }

        if (vrControllerInput is not null)
        {
            vrControllerInput.BindingsChanged -= OnVrControllerBindingsChanged;
            vrControllerInput.Cancel();
        }

        vrControllerInput = service;
        vrControllerInput?.BindingsChanged += OnVrControllerBindingsChanged;

        UpdateVrShortcutsPollingState();
    }

    public bool ToggleInteraction() => ToggleInteraction(reportFailure: true);

    private bool ToggleInteraction(bool reportFailure)
    {
        if (disposed || !viewModel.Enabled || !runtime.IsInitialized)
        {
            Trace.TraceInformation(
                $"vr_overlay_input;result=unavailable;route={viewModel.SelectedPlatformProfile.Id};initialized={runtime.IsInitialized}"
            );
            const string message = "Enable and connect VR overlays before turning on controller interaction.";
            viewModel.SetRuntimeStatus(message);
            if (viewModel.IsAdjusting)
            {
                viewModel.ReportInteractionStatus(message);
            }
            return false;
        }

        bool enabled = !IsInteractionEnabled;
        VrRuntimeResult result = runtime.SetInteractionEnabled(enabled);
        Trace.TraceInformation(
            $"vr_overlay_input;enabled={enabled};route={viewModel.SelectedPlatformProfile.Id};succeeded={result.Succeeded};status={result.Message}"
        );
        viewModel.SetRuntimeStatus(result.Message);
        if (!result.Succeeded)
        {
            if (viewModel.IsAdjusting && reportFailure)
            {
                viewModel.ReportInteractionStatus(result.Message);
            }

            return false;
        }

        IsInteractionEnabled = enabled;
        if (viewModel.IsAdjusting)
        {
            // Remember the last deliberate choice, so a dropped session comes back the same way.
            adjustmentWantsInteraction = enabled;
        }
        viewModel.SetInteractionState(enabled);
        if (enabled)
        {
            inputRouter ??= new VrOverlayInputRouter();
            UpdateVrShortcutsPollingState();
        }
        else
        {
            retainedPointerEvents.Clear();
            ClearDragState();
            inputRouter?.Reset();
            UpdateVrShortcutsPollingState();
        }

        Synchronize();
        viewModel.SetRuntimeStatus(result.Message);
        return true;
    }

    public bool ResetOrientation()
    {
        if (disposed || !viewModel.Enabled)
        {
            viewModel.SetRuntimeStatus("Enable VR overlays before resetting headset orientation.");
            return false;
        }

        VrRuntimeResult result = runtime.ResetOrientation();
        if (result.Succeeded)
        {
            if (carryStart is not null)
            {
                ClearDragState();
            }
            lastOpenVrYawOffset = 0f;
            if (runtime.TryGetHeadPose(out VrOverlayHeadPose? pose) && pose is not null)
            {
                lastOpenVrYawOffset = pose.OpenVrYawOffset;
            }
        }
        viewModel.SetRuntimeStatus(result.Message);
        return result.Succeeded;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        registry.SetVrPresentationActive(false);
        timerRunning = false;
        timer.Stop();
        timer.Tick -= OnTimerTick;
        interactionTimer.Stop();
        interactionTimer.Tick -= OnInteractionTimerTick;
        ShortcutCaptureSession.ActiveChanged -= OnShortcutCaptureActiveChanged;
        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        viewModel.CalibrationChanged -= OnCalibrationChanged;
        viewModel.ConnectionCheckRequested -= OnConnectionCheckRequested;
        viewModel.InteractionToggleRequested -= OnInteractionToggleRequested;
        viewModel.PlaceInFrontRequested -= OnPlaceInFrontRequested;
        registry.Changed -= OnRegistryChanged;
        retainedPointerEvents.Clear();
        ClearDragState();
        if (vrControllerInput is not null)
        {
            vrControllerInput.BindingsChanged -= OnVrControllerBindingsChanged;
            vrControllerInput.Cancel();
            vrControllerInput = null;
        }
        lastVrShortcutsEnabled = false;
        inputRouter?.Dispose();
        inputRouter = null;
        calibrationSession.Dispose();
        runtime.Dispose();
    }

    private void OnTimerTick(object? sender, EventArgs eventArgs)
    {
        Synchronize(fromTimerTick: true);
    }

    private void OnInteractionTimerTick(object? sender, EventArgs eventArgs)
    {
        PollInteractionEvents();
    }

    internal void PollInteractionEvents()
    {
        if (disposed)
        {
            return;
        }

        PollVrControllerButtons();
        if (!IsInteractionEnabled)
        {
            return;
        }

        var registrations = registry
            .Snapshot()
            .Select(VrOverlaySurface.FromWindow)
            .Concat(calibrationRegistrations)
            .Where(registration => registration.IsVisible)
            .GroupBy(registration => registration.PlotterName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        appliedDragInCurrentPollBatch = false;
        while (retainedPointerEvents.Count > 0)
        {
            (VrOverlayPointerEvent pointer, long polledAt) = retainedPointerEvents.Dequeue();
            DispatchPointerEvent(registrations, pointer, polledAt);
        }

        appliedDragInCurrentPollBatch = false;
        long pollTime = clock();
        foreach (VrOverlayPointerEvent pointerEvent in runtime.PollPointerEvents())
        {
            if (!IsInteractionEnabled)
            {
                break;
            }
            DispatchPointerEvent(registrations, pointerEvent, pollTime);
        }
        CarryPanel();
    }

    private void DispatchPointerEvent(
        Dictionary<string, VrOverlaySurface> registrations,
        VrOverlayPointerEvent pointerEvent,
        long polledAt
    )
    {
        if (pointerEvent.Kind == VrOverlayPointerEventKind.Reset)
        {
            if (string.IsNullOrEmpty(pointerEvent.PlotterName))
            {
                ClearDragState();
                inputRouter?.Reset();
            }
            else
            {
                // A carried panel stays in the hand when the laser slips off it for a moment.
                if (
                    carryStart is null
                    && string.Equals(activeDragPlotter, pointerEvent.PlotterName, StringComparison.Ordinal)
                )
                {
                    ClearDragState();
                }
                inputRouter?.ResetPlotter(pointerEvent.PlotterName);
            }
            return;
        }

        if (registrations.TryGetValue(pointerEvent.PlotterName, out VrOverlaySurface? registration))
        {
            if (
                TryHandleCarryEvent(registration, pointerEvent)
                || TryHandleDragEvent(registration, pointerEvent, polledAt - pointerEvent.AgeMs)
            )
            {
                return;
            }

            inputRouter?.Dispatch(registration, pointerEvent);
        }
    }

    private bool TryHandleCarryEvent(VrOverlaySurface registration, VrOverlayPointerEvent pointerEvent)
    {
        if (carryStart is null)
        {
            return false;
        }

        switch (pointerEvent.Kind)
        {
            case VrOverlayPointerEventKind.LeftButtonDown:
                // Any click lets go. One on the controls still has to press its button.
                CarryPanel();
                ClearDragState();
                return CanHandleDragEvent(registration);
            case VrOverlayPointerEventKind.Wheel:
                carryReach += (float)(pointerEvent.WheelY * (double)viewModel.PositionIncrement / 10);
                return true;
            default:
                return true;
        }
    }

    private bool TryPickUp(VrOverlayPointerEvent release, double releasedMs)
    {
        // The app can be busy while SteamVR queues events, so their own age decides how long the press was.
        if (
            releasedMs - dragPressedMs >= ClickMaxMs
            || VrPlatformProfileCatalog.UsesSeatedDefaults(viewModel.SelectedPlatformProfile.Id)
        )
        {
            return false;
        }

        if (!runtime.TryStartCarry(release with { Device = dragDevice }))
        {
            viewModel.ReportAdjustmentStatus(
                "SteamVR could not pick up the panel. Hold the trigger to drag it instead."
            );
            return false;
        }

        carryStart = viewModel.GetCalibrationForAdjustment(release.PlotterName);
        carriedPosition = carryStart?.Position ?? default;
        carryReach = 0;
        return true;
    }

    private void CarryPanel()
    {
        if (
            carryStart is null
            || activeDragPlotter is null
            || viewModel.GetCalibrationForAdjustment(activeDragPlotter) is not { } current
        )
        {
            return;
        }

        if (current.Position != carriedPosition)
        {
            // Something else moved the panel: another mode, a reset, or its number fields. That wins.
            ClearDragState();
            return;
        }

        if (!runtime.TryGetCarryMovement(ref carryReach, out Vector3 movement))
        {
            return;
        }

        Vector3 position = VrOverlayTransform.ApplyMovement(carryStart, movement).Position;
        if (Vector3.Distance(position, current.Position) >= 0.01f)
        {
            viewModel.ApplyCalibrationEdit(current with { Position = position });
            carriedPosition = position;
        }
    }

    private bool TryHandleDragEvent(VrOverlaySurface registration, VrOverlayPointerEvent pointerEvent, double eventMs)
    {
        if (!CanHandleDragEvent(registration))
        {
            return false;
        }

        double width = registration.RenderSource.Bounds.Width;
        double height = registration.RenderSource.Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return true;
        }

        double normX = pointerEvent.X / width;
        double normY = pointerEvent.Y / height;
        bool isActiveTarget = string.Equals(activeDragPlotter, registration.PlotterName, StringComparison.Ordinal);
        switch (pointerEvent.Kind)
        {
            case VrOverlayPointerEventKind.LeftButtonDown:
                BeginDrag(registration.PlotterName, normX, normY);
                dragPressedMs = eventMs;
                dragDevice = pointerEvent.Device;
                return true;
            case VrOverlayPointerEventKind.Move when isActiveTarget:
                HandleDragMove(registration.PlotterName, normX, normY, width, height);
                return true;
            case VrOverlayPointerEventKind.Wheel when isActiveTarget:
                HandleDragDepth(registration.PlotterName, pointerEvent.WheelY);
                return true;
            case VrOverlayPointerEventKind.LeftButtonUp when isActiveTarget && TryPickUp(pointerEvent, eventMs):
                return true;
            case VrOverlayPointerEventKind.LeftButtonUp when isActiveTarget:
                HandleDragMove(registration.PlotterName, normX, normY, width, height, throttle: false);
                ClearDragState();
                return true;
            default:
                return true;
        }
    }

    private bool CanHandleDragEvent(VrOverlaySurface registration)
    {
        return viewModel.IsAdjusting
            && viewModel.IsDragModeEnabled
            && !string.Equals(
                registration.PlotterName,
                VrOverlayCalibrationSession.ControlsPlotterName,
                StringComparison.Ordinal
            )
            && calibrationSession.Owns(registration);
    }

    private void BeginDrag(string plotterName, double normX, double normY)
    {
        if (!string.Equals(viewModel.SelectedOverlayName, plotterName, StringComparison.Ordinal))
        {
            viewModel.SelectedOverlayName = plotterName;
        }

        activeDragPlotter = plotterName;
        dragGrabNormX = normX;
        dragGrabNormY = normY;
        lastAppliedDragNormX = normX;
        lastAppliedDragNormY = normY;
        lastDragApplyMs = 0;
        appliedDragInCurrentPollBatch = false;
        sawDragMoveSinceLastApply = false;
        pendingDragDepthWheel = 0;
    }

    private void HandleDragMove(
        string plotterName,
        double normX,
        double normY,
        double width,
        double height,
        bool throttle = true
    )
    {
        bool isSameCoordinate =
            Math.Abs(normX - lastAppliedDragNormX) < 1e-6 && Math.Abs(normY - lastAppliedDragNormY) < 1e-6;
        if (throttle)
        {
            // Drop repeated coordinates from the same poll batch while allowing a later poll to hit the same UV on a moved panel.
            if (appliedDragInCurrentPollBatch && isSameCoordinate)
            {
                return;
            }

            sawDragMoveSinceLastApply = true;
        }
        else if (isSameCoordinate && (appliedDragInCurrentPollBatch || !sawDragMoveSinceLastApply))
        {
            // SteamVR reuses the last Move coordinate on LeftButtonUp when the pointer did not move again.
            return;
        }

        long now = clock();
        if (throttle && lastDragApplyMs > 0 && now - lastDragApplyMs < DragUpdateIntervalMs)
        {
            return;
        }

        VrOverlayCalibration? current = viewModel.GetCalibrationForAdjustment(plotterName);
        if (current is null)
        {
            return;
        }

        double originX = appliedDragInCurrentPollBatch ? lastAppliedDragNormX : dragGrabNormX;
        double originY = appliedDragInCurrentPollBatch ? lastAppliedDragNormY : dragGrabNormY;
        bool usesLegacyOpenVr = !VrPlatformProfileCatalog.UsesSeatedDefaults(viewModel.SelectedPlatformProfile.Id);
        double follow = GetDragFollow(usesLegacyOpenVr);
        float deltaRight = (float)((normX - originX) * current.Scale * follow);
        float deltaUp = (float)((originY - normY) * current.Scale * (height / width) * follow);
        if (MathF.Abs(deltaRight) < 0.005f && MathF.Abs(deltaUp) < 0.005f)
        {
            return;
        }

        float openVrYawOffset = ResolveOpenVrYawOffset(usesLegacyOpenVr);
        VrOverlayCalibration moved = VrOverlayTransform.ApplyPlaneDrag(
            current,
            deltaRight,
            deltaUp,
            usesLegacyOpenVr,
            openVrYawOffset
        );
        lastDragApplyMs = now;
        lastAppliedDragNormX = normX;
        lastAppliedDragNormY = normY;
        appliedDragInCurrentPollBatch = true;
        sawDragMoveSinceLastApply = false;
        viewModel.ApplyCalibrationEdit(moved);
    }

    /// <summary>Only SteamVR answers late; OpenXR positions can be followed all the way.</summary>
    private static double GetDragFollow(bool usesLegacyOpenVr) => usesLegacyOpenVr ? DragFollow : 1;

    private void HandleDragDepth(string plotterName, double wheelY)
    {
        if (Math.Abs(wheelY) < 0.0001)
        {
            return;
        }

        if (Math.Abs(pendingDragDepthWheel) > 0.0001 && Math.Sign(wheelY) != Math.Sign(pendingDragDepthWheel))
        {
            pendingDragDepthWheel = 0;
        }

        pendingDragDepthWheel += wheelY;
        int steps = (int)Math.Truncate(pendingDragDepthWheel);
        if (steps == 0)
        {
            return;
        }

        pendingDragDepthWheel -= steps;
        VrOverlayCalibration? current = viewModel.GetCalibrationForAdjustment(plotterName);
        if (current is null)
        {
            return;
        }

        bool usesLegacyOpenVr = !VrPlatformProfileCatalog.UsesSeatedDefaults(viewModel.SelectedPlatformProfile.Id);
        float openVrYawOffset = ResolveOpenVrYawOffset(usesLegacyOpenVr);
        VrOverlayCalibration moved = VrOverlayTransform.ApplyDepthStep(
            current,
            steps * (float)viewModel.PositionIncrement,
            usesLegacyOpenVr,
            openVrYawOffset
        );
        viewModel.ApplyCalibrationEdit(moved);
    }

    private float ResolveOpenVrYawOffset(bool usesLegacyOpenVr)
    {
        if (!usesLegacyOpenVr)
        {
            return 0f;
        }

        if (runtime.TryGetHeadPose(out VrOverlayHeadPose? pose) && pose is not null)
        {
            lastOpenVrYawOffset = pose.OpenVrYawOffset;
        }

        return lastOpenVrYawOffset;
    }

    private void ClearDragState()
    {
        activeDragPlotter = null;
        carryStart = null;
        appliedDragInCurrentPollBatch = false;
        sawDragMoveSinceLastApply = false;
        pendingDragDepthWheel = 0;
    }

    private void OnRegistryChanged(object? sender, EventArgs eventArgs)
    {
        if (!viewModel.Enabled)
        {
            return;
        }

        Synchronize();
    }

    private void OnShortcutCaptureActiveChanged(object? sender, EventArgs eventArgs) =>
        ScheduleShortcutsPollingStateUpdate();

    private void OnVrControllerBindingsChanged(object? sender, EventArgs eventArgs) =>
        ScheduleShortcutsPollingStateUpdate();

    private void ScheduleShortcutsPollingStateUpdate()
    {
        if (disposed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            UpdateVrShortcutsPollingState();
        }
        else
        {
            Dispatcher.UIThread.Post(UpdateVrShortcutsPollingState);
        }
    }

    private void OnCalibrationChanged(object? sender, EventArgs eventArgs)
    {
        Synchronize();
    }

    private void OnConnectionCheckRequested(object? sender, EventArgs eventArgs)
    {
        Synchronize();
    }

    private void OnInteractionToggleRequested(object? sender, EventArgs eventArgs) => ToggleInteraction();

    private void OnPlaceInFrontRequested(object? sender, EventArgs eventArgs)
    {
        if (viewModel.Enabled && runtime.IsInitialized && runtime.TryGetHeadPose(out VrOverlayHeadPose? pose))
        {
            viewModel.PlaceInFront(pose!);
        }
        else
        {
            viewModel.ReportAdjustmentStatus(
                "Connect the headset and wait for a tracked head pose before placing this panel. VDXR requires the matching OpenXR layer."
            );
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        UpdateAdjustmentInteraction(eventArgs.PropertyName);
        if (eventArgs.PropertyName == nameof(VrOverlayViewModel.SelectedPlatformProfile))
        {
            published.Clear();
            ShutdownRuntime();
            calibrationSession.Deactivate();
            calibrationRegistrations = [];
        }
        if (viewModel.IsChangingRoute || viewModel.IsApplyingCalibrationBatch)
        {
            return;
        }
        if (
            eventArgs.PropertyName
            is nameof(VrOverlayViewModel.IsAdjusting)
                or nameof(VrOverlayViewModel.SelectedOverlayName)
                or nameof(VrOverlayViewModel.SelectedCategory)
                or nameof(VrOverlayViewModel.IsDragModeEnabled)
                or nameof(VrOverlayViewModel.SelectedMode)
        )
        {
            if (
                !viewModel.IsAdjusting
                || !viewModel.IsDragModeEnabled
                || eventArgs.PropertyName
                    is nameof(VrOverlayViewModel.SelectedOverlayName)
                        or nameof(VrOverlayViewModel.SelectedCategory)
                        or nameof(VrOverlayViewModel.SelectedMode)
            )
            {
                ClearDragState();
            }
            inputRouter?.Reset();
        }

        if (
            (eventArgs.PropertyName == nameof(VrOverlayViewModel.Enabled) && !viewModel.Enabled)
            || eventArgs.PropertyName
                is nameof(VrOverlayViewModel.Scale)
                    or nameof(VrOverlayViewModel.PositionX)
                    or nameof(VrOverlayViewModel.PositionY)
                    or nameof(VrOverlayViewModel.PositionZ)
                    or nameof(VrOverlayViewModel.RotationPitch)
                    or nameof(VrOverlayViewModel.RotationYaw)
                    or nameof(VrOverlayViewModel.RotationRoll)
                    or nameof(VrOverlayViewModel.IsAdjusting)
                    or nameof(VrOverlayViewModel.SelectedCategory)
                    or nameof(VrOverlayViewModel.SelectedOverlayName)
                    or nameof(VrOverlayViewModel.SelectedMode)
        )
        {
            Synchronize();
        }
    }

    private void UpdateAdjustmentInteraction(string? propertyName)
    {
        if (propertyName == nameof(VrOverlayViewModel.EdvrControllerInput))
        {
            adjustmentWantsInteraction = false;
            if (IsInteractionEnabled)
            {
                ToggleInteraction();
            }
        }

        if (propertyName != nameof(VrOverlayViewModel.IsAdjusting))
        {
            return;
        }

        if (viewModel.IsAdjusting)
        {
            interactionEnabledBeforeAdjustment = IsInteractionEnabled;
            // SynchronizeCore turns it on once VR is connected.
            adjustmentWantsInteraction = true;
            lastAutoEnableMs = null;
        }
        else
        {
            adjustmentWantsInteraction = false;
            if (!interactionEnabledBeforeAdjustment && IsInteractionEnabled && !ToggleInteraction())
            {
                ShutdownRuntime();
            }
        }
    }

    private void Synchronize(bool fromTimerTick = false)
    {
        if (disposed || synchronizing)
        {
            return;
        }

        synchronizing = true;
        try
        {
            SynchronizeCore(fromTimerTick);
        }
        finally
        {
            synchronizing = false;
        }
    }

    private void SynchronizeCore(bool fromTimerTick)
    {
        UpdatePollingTimerState();
        string? runtimeMode = modeProvider();
        viewModel.SetCurrentRuntimeMode(runtimeMode);
        bool wasRuntimeInitialized = runtime.IsInitialized;
        bool ready = TryEnsureVrRuntimeReady(fromTimerTick);
        registry.SetVrPresentationActive(ready);
        if (!ready)
        {
            calibrationSession.Deactivate();
            calibrationRegistrations = [];
            return;
        }

        UpdateVrShortcutsPollingState();
        EnableWantedInteraction(justConnected: !wasRuntimeInitialized);

        IReadOnlyList<VrOverlaySurface> registrations = registry
            .Snapshot()
            .Select(VrOverlaySurface.FromWindow)
            .ToArray();
        VrOverlayHeadPose? pose = null;
        if (viewModel.IsAdjusting && inputRouter?.HasCapture != true && activeDragPlotter is null)
        {
            runtime.TryGetHeadPose(out pose);
        }
        int capacity = Math.Max(0, runtime.MaximumOverlays);
        calibrationRegistrations = calibrationSession.Refresh(viewModel, pose, capacity);
        // Reserve transport capacity for the calibration controls and selected sample.
        int liveCapacity = Math.Max(0, capacity - calibrationRegistrations.Count);
        registrations = registrations
            .Where(registration =>
                registration.IsVisible
                && !calibrationRegistrations.Any(sample => sample.PlotterName == registration.PlotterName)
                && viewModel.GetCalibration(registration.PlotterName, runtimeMode) is not null
            )
            .Take(liveCapacity)
            .Concat(calibrationRegistrations)
            .Take(capacity)
            .ToArray();

        PrepareReplacedSurfaceInput(registrations);
        runtime.SetFrontPanel(
            viewModel.IsAdjusting
                ? viewModel.SelectedOverlayName ?? VrOverlayCalibrationSession.ControlsPlotterName
                : null
        );
        (Dictionary<string, VrOverlaySurface> active, string? lastError) = PublishRegistrations(
            registrations,
            runtimeMode
        );
        RemoveStaleOverlays(active);
        VrRuntimeResult completion = runtime.CompleteFrame();
        if (!completion.Succeeded)
        {
            lastError = completion.Message;
        }
        published.Clear();
        foreach ((string name, VrOverlaySurface registration) in active)
        {
            published[name] = registration;
        }
        if (lastError is null)
        {
            string interactionStatus = IsInteractionEnabled
                ? " Controller-pointer interaction is on; use its shortcut again to restore click-through."
                : string.Empty;
            viewModel.SetConnectionStatus(
                VrOverlayConnectionState.Ready,
                $"Connected through {LocalizationCatalog.TranslateLabel(viewModel.SelectedPlatformProfile.DisplayName)}",
                $"{runtime.DisplayName} is active with {active.Count:N0} live overlays.{interactionStatus}"
            );
            if (
                viewModel.IsAdjusting
                && capacity == 1
                && viewModel.IsShowingInteractionStatus
                && !string.IsNullOrWhiteSpace(viewModel.SelectedOverlayName)
            )
            {
                viewModel.ReportInteractionStatus(
                    "The active VR runtime layer limit only fits the calibration controls. Turn off controller interaction or free a composition layer to preview the selected overlay."
                );
            }
        }
        else
        {
            viewModel.SetConnectionStatus(
                VrOverlayConnectionState.Error,
                "The VR runtime rejected an overlay",
                lastError
            );
        }
    }

    /// <summary>
    /// Adjusting needs the controllers. Input can become ready later than rendering, so a failure is tried again
    /// quietly. Runs before the panels are counted, because the pointer can take one of the runtime's layers.
    /// </summary>
    private void EnableWantedInteraction(bool justConnected)
    {
        if (!viewModel.IsAdjusting || !adjustmentWantsInteraction || IsInteractionEnabled)
        {
            return;
        }

        bool firstAttempt = justConnected || lastAutoEnableMs is null;
        long now = clock();
        if (!firstAttempt && now - lastAutoEnableMs < AutoEnableRetryMs)
        {
            return;
        }

        lastAutoEnableMs = now;
        ToggleInteraction(reportFailure: firstAttempt && viewModel.IsShowingInteractionStatus);
    }

    private void PrepareReplacedSurfaceInput(IReadOnlyList<VrOverlaySurface> registrations)
    {
        HashSet<string>? replacedPlotters = FindReplacedPlotters(registrations);
        if (replacedPlotters is null)
        {
            return;
        }

        if (activeDragPlotter is not null && replacedPlotters.Contains(activeDragPlotter))
        {
            ClearDragState();
        }

        foreach (string replaced in replacedPlotters)
        {
            inputRouter?.ResetPlotter(replaced);
            DiscardRetainedPointerEvents(replaced);
        }

        if (IsInteractionEnabled && runtime.IsInitialized)
        {
            RetainUnaffectedPendingPointerEvents(replacedPlotters);
        }

        // Retire each replaced surface before publishing its replacement so OpenXR runtimes
        // rotate its overlay ID even when the replacement keeps identical dimensions.
        foreach (string replaced in replacedPlotters)
        {
            runtime.RemoveOverlay(replaced);
        }
    }

    private HashSet<string>? FindReplacedPlotters(IReadOnlyList<VrOverlaySurface> registrations)
    {
        HashSet<string>? replacedPlotters = null;
        foreach (VrOverlaySurface registration in registrations)
        {
            if (
                published.TryGetValue(registration.PlotterName, out VrOverlaySurface? prior)
                && !IsSameSurface(prior, registration)
            )
            {
                replacedPlotters ??= new HashSet<string>(StringComparer.Ordinal);
                replacedPlotters.Add(registration.PlotterName);
            }
        }

        return replacedPlotters;
    }

    private void RetainUnaffectedPendingPointerEvents(HashSet<string> replacedPlotters)
    {
        long pollTime = clock();
        foreach (VrOverlayPointerEvent pendingEvent in runtime.PollPointerEvents())
        {
            if (replacedPlotters.Contains(pendingEvent.PlotterName))
            {
                continue;
            }

            retainedPointerEvents.Enqueue((pendingEvent, pollTime));
        }
    }

    private void DiscardRetainedPointerEvents(string plotterName)
    {
        int count = retainedPointerEvents.Count;
        for (int index = 0; index < count; index++)
        {
            (VrOverlayPointerEvent Pointer, long PolledAt) queued = retainedPointerEvents.Dequeue();
            if (!string.Equals(queued.Pointer.PlotterName, plotterName, StringComparison.Ordinal))
            {
                retainedPointerEvents.Enqueue(queued);
            }
        }
    }

    private static bool IsSameSurface(VrOverlaySurface prior, VrOverlaySurface current) =>
        ReferenceEquals(prior.Root, current.Root) && ReferenceEquals(prior.RenderSource, current.RenderSource);

    private (Dictionary<string, VrOverlaySurface> Active, string? LastError) PublishRegistrations(
        IReadOnlyList<VrOverlaySurface> registrations,
        string? runtimeMode
    )
    {
        var active = new Dictionary<string, VrOverlaySurface>(StringComparer.Ordinal);
        string? lastError = null;
        foreach (VrOverlaySurface registration in registrations)
        {
            if (TryPublishRegistration(registration, active, runtimeMode, out string? error) && error is not null)
            {
                lastError = error;
            }
        }

        return (active, lastError);
    }

    private void RemoveStaleOverlays(Dictionary<string, VrOverlaySurface> active)
    {
        foreach (string removed in published.Keys.Where(name => !active.ContainsKey(name)).ToArray())
        {
            if (string.Equals(activeDragPlotter, removed, StringComparison.Ordinal))
            {
                ClearDragState();
            }

            inputRouter?.ResetPlotter(removed);
            DiscardRetainedPointerEvents(removed);
            runtime.RemoveOverlay(removed);
        }
    }

    private void UpdatePollingTimerState()
    {
        bool shouldRun = !disposed && viewModel.Enabled;
        if (shouldRun == timerRunning)
        {
            return;
        }

        timerRunning = shouldRun;
        if (shouldRun)
        {
            timer.Start();
        }
        else
        {
            timer.Stop();
        }
    }

    private bool TryEnsureVrRuntimeReady(bool fromTimerTick)
    {
        if (!viewModel.Enabled)
        {
            lastDisconnectedProbeMs = 0;
            published.Clear();
            ShutdownRuntime();
            viewModel.SetConnectionStatus(
                VrOverlayConnectionState.Disabled,
                "VR overlays are off",
                "Choose a connection route, complete its pairing steps, then enable VR overlays."
            );
            return false;
        }

        if (fromTimerTick && !runtime.IsInitialized && ShouldDeferDisconnectedProbe())
        {
            return false;
        }

        if (viewModel.IsCustomRuntime && !processDetector(viewModel.RuntimeProcessName))
        {
            lastDisconnectedProbeMs = clock();
            published.Clear();
            ShutdownRuntime();
            viewModel.SetConnectionStatus(
                VrOverlayConnectionState.WaitingForRuntime,
                $"Waiting for {LocalizationCatalog.TranslateLabel(viewModel.SelectedPlatformProfile.DisplayName)}",
                $"Start the OpenVR runtime process '{viewModel.RuntimeProcessName}'."
            );
            return false;
        }

        VrRuntimeProbe probe = runtime.Probe();
        if (!probe.RuntimeAvailable)
        {
            lastDisconnectedProbeMs = clock();
            published.Clear();
            ShutdownRuntime();
            viewModel.SetConnectionStatus(
                VrOverlayConnectionState.WaitingForRuntime,
                "The selected VR transport is not available",
                probe.Message
            );
            return false;
        }

        if (!probe.HeadsetPresent)
        {
            lastDisconnectedProbeMs = clock();
            published.Clear();
            ResetInteractionLocally();
            if (runtime.IsInitialized)
            {
                runtime.Shutdown();
            }

            viewModel.SetConnectionStatus(
                VrOverlayConnectionState.WaitingForRuntime,
                "Waiting for the selected VR session",
                probe.Message
            );
            return false;
        }

        if (!runtime.IsInitialized)
        {
            viewModel.SetConnectionStatus(
                VrOverlayConnectionState.Connecting,
                "VR session detected",
                "Connecting SrvSurvey to the selected overlay transport."
            );
            VrRuntimeResult initialization = runtime.Initialize();
            if (!initialization.Succeeded)
            {
                lastDisconnectedProbeMs = clock();
                viewModel.SetConnectionStatus(
                    VrOverlayConnectionState.Error,
                    "VR connection failed",
                    initialization.Message
                );
                return false;
            }
        }

        lastDisconnectedProbeMs = 0;
        return true;
    }

    private bool ShouldDeferDisconnectedProbe()
    {
        if (lastDisconnectedProbeMs <= 0)
        {
            return false;
        }

        long now = clock();
        return now >= lastDisconnectedProbeMs && now - lastDisconnectedProbeMs < DisconnectedProbeIntervalMs;
    }

    private void PollVrControllerButtons()
    {
        if (vrControllerInput is null || !runtime.IsInitialized)
        {
            return;
        }

        bool wantsNativeShortcuts = vrControllerInput.NeedsVrShortcutPolling;
        if (wantsNativeShortcuts != lastVrShortcutsEnabled)
        {
            lastVrShortcutsEnabled = wantsNativeShortcuts;
            runtime.SetVrShortcutsEnabled(wantsNativeShortcuts);
            if (!wantsNativeShortcuts)
            {
                vrControllerInput.Cancel();
            }
        }

        if (!wantsNativeShortcuts)
        {
            if (!IsInteractionEnabled)
            {
                interactionTimer.Stop();
            }
            return;
        }

        foreach (VrControllerButtonEvent buttonEvent in runtime.PollControllerButtons())
        {
            if (disposed || vrControllerInput is null)
            {
                break;
            }

            vrControllerInput.ProcessButtonEvent(buttonEvent);
        }
    }

    private void UpdateVrShortcutsPollingState()
    {
        bool wantsNativeShortcuts =
            !disposed
            && runtime.IsInitialized
            && vrControllerInput is not null
            && vrControllerInput.NeedsVrShortcutPolling;
        if (wantsNativeShortcuts != lastVrShortcutsEnabled)
        {
            lastVrShortcutsEnabled = wantsNativeShortcuts;
            if (runtime.IsInitialized || !wantsNativeShortcuts)
            {
                runtime.SetVrShortcutsEnabled(wantsNativeShortcuts);
            }

            if (!wantsNativeShortcuts)
            {
                vrControllerInput?.Cancel();
            }
        }

        if (!disposed && runtime.IsInitialized && (IsInteractionEnabled || wantsNativeShortcuts))
        {
            interactionTimer.Start();
        }
        else
        {
            interactionTimer.Stop();
        }
    }

    private void ResetInteractionLocally()
    {
        IsInteractionEnabled = false;
        viewModel.SetInteractionState(false);
        lastVrShortcutsEnabled = false;
        vrControllerInput?.Cancel();
        interactionTimer.Stop();
        retainedPointerEvents.Clear();
        ClearDragState();
        inputRouter?.Reset();
    }

    private void ShutdownRuntime()
    {
        ResetInteractionLocally();
        lastOpenVrYawOffset = 0f;
        runtime.Shutdown();
    }

    private bool TryPublishRegistration(
        VrOverlaySurface registration,
        Dictionary<string, VrOverlaySurface> active,
        string? runtimeMode,
        out string? error
    )
    {
        error = null;
        if (!registration.IsVisible)
        {
            return false;
        }

        VrOverlayCalibration? calibration = ResolveRegistrationCalibration(registration, runtimeMode);
        if (calibration is null)
        {
            return false;
        }

        try
        {
            Visual renderSource = registration.RenderSource;
            VrOverlayFrame frame = VrOverlayFrameRenderer.Render(
                renderSource,
                renderSource.Bounds.Size,
                registration.Root.RenderScaling
            );
            VrRuntimeResult result = runtime.PublishOverlay(
                registration.PlotterName,
                frame,
                calibration,
                registration.Alpha
            );
            if (result.Succeeded)
            {
                active[registration.PlotterName] = registration;
                return false;
            }

            error = result.Message;
            return true;
        }
        catch (Exception exception)
            when (exception is IOException or InvalidDataException or InvalidOperationException or OverflowException)
        {
            error = $"Could not render {registration.PlotterName} for VR: " + exception.Message;
            return true;
        }
    }

    private VrOverlayCalibration? ResolveRegistrationCalibration(VrOverlaySurface registration, string? runtimeMode)
    {
        if (registration.PlotterName == VrOverlayCalibrationSession.ControlsPlotterName)
        {
            return calibrationSession.ControlsCalibration;
        }

        return calibrationSession.Owns(registration)
            ? viewModel.GetCalibrationForAdjustment(registration.PlotterName)
            : viewModel.GetCalibration(registration.PlotterName, runtimeMode);
    }

    private static bool IsProcessRunning(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        try
        {
            Process[] processes = Process.GetProcessesByName(processName);
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
