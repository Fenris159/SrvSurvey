using System.Diagnostics;
using Avalonia;
using SharpHook.Data;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.Input;

/// <summary>A batch of buffered game keys and whether their display's press state must be reset.</summary>
internal sealed record GameKeyboardEventBatch(
    bool Reset,
    IReadOnlyList<UioHookEvent> Events,
    bool IsGameForeground = false
);

/// <summary>Follows a verified Gamescope bridge or discovers Elite's nested display without changing the application's DISPLAY.</summary>
internal sealed class GamescopeKeyboardInput : IKeyboardActivationSource
{
    private static readonly TimeSpan ActivePollInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan BridgeCheckInterval = TimeSpan.FromMilliseconds(950);
    private readonly Func<GamescopeGameWindowBridge?> readBridge;
    private readonly Func<string, IX11KeyboardRecord?> createRecord;
    private readonly string? desktopDisplay;
    private readonly Func<EliteKeyboardDisplay?> readDisplay;
    private readonly Func<string?> readFocusedDisplay;
    private readonly Func<string, IGameWindowTracker?> createTracker;
    private readonly KeyPressTracker keys = new(KeyboardInputSource.NestedDisplay, usesX11Events: true);
    private readonly Lock pollLifecycleLock = new();
    private CancellationTokenSource? pollCancellation;
    private IGameWindowTracker? nestedTracker;
    private GamescopeGameWindowBridge? bridge;
    private IX11KeyboardRecord? record;
    private long lastBridgeCheck;
    private IKeyboardActivationSink? sink;
    private Task pollTask = Task.CompletedTask;
    private bool disposed;
    private volatile bool enabled;
    private volatile bool gameForeground;

    /// <summary>Creates bridge/process discovery, focus tracking, and native event sources.</summary>
    public GamescopeKeyboardInput(
        Func<GamescopeGameWindowBridge?>? readBridge = null,
        Func<string, IX11KeyboardRecord?>? createRecord = null,
        string? desktopDisplay = null,
        Func<EliteKeyboardDisplay?>? readDisplay = null,
        Func<string, IGameWindowTracker?>? createTracker = null,
        Func<PixelRect?>? preferredMonitorBounds = null,
        Func<string?>? readFocusedDisplay = null
    )
    {
        this.readBridge = readBridge ?? (static () => null);
        this.readFocusedDisplay = readFocusedDisplay ?? GamescopeOverlaySession.ReadCurrentFocusedDisplay;
        this.createRecord = createRecord ?? X11KeyboardRecord.TryCreate;
        this.desktopDisplay = desktopDisplay ?? Environment.GetEnvironmentVariable("DISPLAY");
        this.readDisplay =
            readDisplay
            ?? (
                readBridge is null
                    ? () => EliteKeyboardDisplayDiscovery.ReadCurrent(preferredMonitorBounds?.Invoke())
                    : static () => null
            );
        this.createTracker = createTracker ?? X11GameWindowTracker.TryCreate;
    }

    public KeyboardInputSource Kind => KeyboardInputSource.NestedDisplay;

    public KeyboardSourceState State =>
        new(record is { HasFailed: false })
        {
            IsGameForeground = gameForeground,
            GameDisplay = bridge is { } current ? new GameDisplayConnection(current.Display, current.ProcessId) : null,
        };

    public void Attach(IKeyboardActivationSink sink) => this.sink = sink;

    /// <summary>Starts draining buffered game-display events when keyboard input is enabled.</summary>
    public void Start(GlobalInputSettings settings) => UpdatePollingState(settings.KeyboardEnabled);

    /// <summary>Starts or stops game-display polling when keyboard input enablement changes.</summary>
    public void Update(GlobalInputSettings settings) => UpdatePollingState(settings.KeyboardEnabled);

    public void ResetDetection() => keys.Clear();

    /// <summary>Stops polling before the native connections are closed.</summary>
    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? toCancel;
        Task pending;
        lock (pollLifecycleLock)
        {
            disposed = true;
            enabled = false;
            toCancel = pollCancellation;
            pollCancellation = null;
            pending = pollTask;
        }

        if (toCancel is not null)
        {
            await StopPollingAsync(pending, toCancel).ConfigureAwait(false);
        }
        else
        {
            await pending.ConfigureAwait(false);
        }

        CloseDisplay();
    }

    /// <summary>Reopens changed game displays and drains their buffered press/release events.</summary>
    internal GameKeyboardEventBatch ReadEvents(bool keyboardEnabled)
    {
        if (!keyboardEnabled)
        {
            bool reset = record is not null;
            CloseDisplay();
            return new GameKeyboardEventBatch(reset, []);
        }

        bool changed = RefreshBridge();
        IReadOnlyList<UioHookEvent> events = record?.ReadEvents() ?? [];
        if (record?.HasFailed == true)
        {
            DisposeRecord();
            return new GameKeyboardEventBatch(true, []);
        }
        return new GameKeyboardEventBatch(changed, events, nestedTracker?.GetSnapshot().IsForeground == true);
    }

    private void UpdatePollingState(bool shouldRun)
    {
        lock (pollLifecycleLock)
        {
            enabled = shouldRun;
            if (disposed)
            {
                return;
            }

            if (shouldRun)
            {
                if (pollCancellation is not null)
                {
                    return;
                }

                var cancellation = new CancellationTokenSource();
                pollCancellation = cancellation;
                Task previous = pollTask;
                pollTask = Task.Run(() => PollAsync(previous, cancellation.Token), CancellationToken.None);
                return;
            }

            if (pollCancellation is null)
            {
                return;
            }

            CancellationTokenSource toCancel = pollCancellation;
            pollCancellation = null;
            Task running = pollTask;
            pollTask = StopPollingAsync(running, toCancel);
        }
    }

    private static async Task StopPollingAsync(Task running, CancellationTokenSource cancellation)
    {
        try
        {
            await cancellation.CancelAsync().ConfigureAwait(false);
            await running.ConfigureAwait(false);
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private async Task PollAsync(Task previous, CancellationToken cancellationToken)
    {
        await previous.ConfigureAwait(false);
        bool failureReported = false;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                PollOnce(ref failureReported, cancellationToken);
                TimeSpan delay = record is not null ? ActivePollInterval : IdlePollInterval;
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The nested listener stops when disabled or before its native connections are disposed.
        }
        finally
        {
            CloseOnLoopExit();
        }
    }

    private void PollOnce(ref bool failureReported, CancellationToken cancellationToken)
    {
        try
        {
            Deliver(ReadEvents(enabled));
            failureReported = false;
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            keys.Clear();
            gameForeground = false;
            try
            {
                sink?.ReleaseSelection(KeyboardInputSource.NestedDisplay);
            }
            catch (Exception)
            {
                // A failing observer must not prevent the next poll from recovering.
            }

            if (!failureReported)
            {
                failureReported = true;
                Trace.TraceWarning("Game keyboard polling failed: {0}", exception.Message);
            }
        }
    }

    private void CloseOnLoopExit()
    {
        try
        {
            Deliver(ReadEvents(false));
        }
        catch (Exception)
        {
            CloseDisplay();
        }
    }

    /// <summary>Reports one batch with this display's own repeat, modifier, and foreground state.</summary>
    private void Deliver(GameKeyboardEventBatch batch)
    {
        if (sink is not { } target)
        {
            return;
        }

        if (batch.Reset)
        {
            keys.Clear();
            target.ReleaseSelection(KeyboardInputSource.NestedDisplay);
        }
        gameForeground = batch.IsGameForeground;
        KeyboardFocusEvidence evidence = batch.IsGameForeground
            ? KeyboardFocusEvidence.GameDisplayForeground
            : KeyboardFocusEvidence.DesktopWindow;
        foreach (UioHookEvent input in batch.Events)
        {
            if (input.Type != EventType.KeyPressed)
            {
                keys.Release(input.Keyboard.KeyCode, input.Time);
            }
            else if (enabled)
            {
                keys.Press(target, input.Keyboard.KeyCode, input.Mask, input.Time, evidence);
            }
        }
    }

    /// <summary>Checks game metadata once per second and opens only a distinct local game display.</summary>
    private bool RefreshBridge()
    {
        long now = Stopwatch.GetTimestamp();
        if (lastBridgeCheck != 0 && Stopwatch.GetElapsedTime(lastBridgeCheck, now) < BridgeCheckInterval)
        {
            return false;
        }
        GamescopeGameWindowBridge? current = ReadPreferredBridge(out bool discovered);
        lastBridgeCheck = now;
        if (current is not null && NormalizeDisplay(current.Display) == NormalizeDisplay(desktopDisplay))
        {
            current = null; // The desktop hook already listens on this server.
        }
        if (record is not null && bridge?.ProcessId == current?.ProcessId && bridge?.Display == current?.Display)
        {
            return false;
        }
        bool hadBridge = record is not null || bridge is not null;
        DisposeRecord();
        bridge = current;
        if (current is null)
        {
            return hadBridge;
        }
        record = createRecord(current.Display);
        if (record is not null && discovered)
        {
            nestedTracker = createTracker(current.Display);
        }
        if (record is not null)
        {
            Trace.TraceInformation("Global keyboard input: listening on Elite display {0}.", current.Display);
        }
        return true;
    }

    private GamescopeGameWindowBridge? ReadPreferredBridge(out bool discovered)
    {
        GamescopeGameWindowBridge? current = readBridge();
        string? focusedDisplay = readFocusedDisplay();
        discovered =
            current is null
            || (focusedDisplay is not null && NormalizeDisplay(current.Display) != NormalizeDisplay(focusedDisplay));
        if (!discovered)
        {
            return current;
        }
        EliteKeyboardDisplay? gameDisplay = readDisplay();
        return
            gameDisplay is not null
            && (focusedDisplay is null || NormalizeDisplay(gameDisplay.Display) == NormalizeDisplay(focusedDisplay))
            ? new GamescopeGameWindowBridge(gameDisplay.ProcessId, gameDisplay.Display, default)
            : null;
    }

    /// <summary>Recognizes the default screen suffix as the same X server.</summary>
    private static string? NormalizeDisplay(string? display) =>
        display?.EndsWith(".0", StringComparison.Ordinal) == true ? display[..^2] : display;

    /// <summary>Closes transient connections while allowing a later enable or game restart.</summary>
    private void CloseDisplay()
    {
        DisposeRecord();
        bridge = null;
        lastBridgeCheck = 0;
    }

    /// <summary>Releases the current recorder exactly once.</summary>
    private void DisposeRecord()
    {
        record?.Dispose();
        record = null;
        nestedTracker?.Dispose();
        nestedTracker = null;
    }
}

/// <summary>Owns a nonblocking XRecord stream on one transient X server.</summary>
internal interface IX11KeyboardRecord : IDisposable
{
    /// <summary>Reports a disconnected native stream.</summary>
    bool HasFailed { get; }

    /// <summary>Drains recorded key events, including keys pressed and released between reads.</summary>
    IReadOnlyList<UioHookEvent> ReadEvents();
}
